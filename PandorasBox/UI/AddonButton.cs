using Dalamud.Bindings.ImGui;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Core.Enums;
using KamiToolKit.Services.Controllers;
using KamiToolKit.UI.Nodes.Components;
using PandorasBox.Helpers;
using System;
using System.Linq;
using System.Numerics;

namespace PandorasBox.UI;

/// <summary>
/// A native game button added to an existing addon, placed against one of the addon's own nodes.
/// </summary>
internal sealed unsafe class AddonButton : IDisposable {
    public delegate AtkResNode* AnchorSelector(AtkUnitBase* addon);
    public delegate void AddonHandler(AtkUnitBase* addon);

    public enum Placement {
        /// <summary>Just to the right of the anchor, vertically centred on it.</summary>
        RightOfAnchor,

        /// <summary>In the anchor's place, at the anchor's size. The anchor is hidden while the button exists unless told otherwise.</summary>
        ReplaceAnchor,

        /// <summary>Inside the anchor, in its bottom left corner. Use the addon's root node to sit in the window's corner.</summary>
        InsideBottomLeft,
    }

    private const float ButtonHeight = 28f;
    private const float LabelPadding = 36f;
    private const float Gap = 12f;
    private const float LineHeight = 14f;
    private const float MultiLinePadding = 16f;
    private const long NativeClickSuppressMs = 250;
    private const long ClickDebounceMs = 400;
    private static readonly Vector2 DefaultCornerMargin = new(16f, 8f);

    private readonly string addonName;
    private readonly AddonController controller;
    private readonly AnchorSelector anchor;
    private readonly Placement placement;
    private readonly Func<string> label;
    private readonly Action onClick;
    private readonly Func<bool>? enabled;
    private readonly AddonHandler? onUpdate;
    private readonly Vector2 cornerMargin;
    private readonly AnchorSelector? leftEdge;
    private readonly bool hideAnchor;
    private readonly Func<bool>? pressThroughWhen;

    private TextButtonNode? button;
    private string? currentLabel;
    private float labelWidth;
    private float labelHeight;
    private bool mouseWasDown;
    private bool pressHandled;
    private long ignoreNativeClicksUntil;
    private long lastClickAt;

    /// <param name="addonName">The addon to add the button to.</param>
    /// <param name="anchor">Picks the node the button is placed against. May return null if it isn't there yet.</param>
    /// <param name="placement">Where the button goes relative to the anchor.</param>
    /// <param name="label">The button text, checked every frame. May contain line breaks; the button grows taller to fit them.</param>
    /// <param name="onClick">Called when the button is clicked.</param>
    /// <param name="enabled">Whether the button can be clicked, checked every frame. Always enabled if null.</param>
    /// <param name="onUpdate">Called every frame the addon updates, before the button is refreshed.</param>
    /// <param name="cornerMargin">For <see cref="Placement.InsideBottomLeft"/>, the distance in from the anchor's left and bottom edges.</param>
    /// <param name="leftEdge">For <see cref="Placement.ReplaceAnchor"/>, a node the button is moved across to, starting just right of where that node is drawn instead of where the anchor was. The button is never parented to it, so a rotated node is fine.</param>
    /// <param name="keepAnchorVisible">For <see cref="Placement.ReplaceAnchor"/>, leaves the anchor showing. Use with <paramref name="leftEdge"/>, where the button borrows the anchor's size and row but sits elsewhere.</param>
    /// <param name="pressThroughWhen">
    /// While this returns true, a left mouse press over the button counts as a click straight away, even if the game
    /// isn't delivering input to the addon (for example while one of its confirmation or result windows is up).
    /// Meant for aborting a running task; it ignores other game windows drawn over the button, so don't use it for anything destructive.
    /// </param>
    public AddonButton(string addonName, AnchorSelector anchor, Placement placement, Func<string> label, Action onClick, Func<bool>? enabled = null, AddonHandler? onUpdate = null, Vector2? cornerMargin = null, AnchorSelector? leftEdge = null, bool keepAnchorVisible = false, Func<bool>? pressThroughWhen = null) {
        this.addonName = addonName;
        this.anchor = anchor;
        this.placement = placement;
        this.label = label;
        this.onClick = onClick;
        this.enabled = enabled;
        this.onUpdate = onUpdate;
        this.cornerMargin = cornerMargin ?? DefaultCornerMargin;
        this.leftEdge = leftEdge;
        this.pressThroughWhen = pressThroughWhen;
        hideAnchor = placement is Placement.ReplaceAnchor && !keepAnchorVisible;

        controller = new AddonController {
            AddonName = addonName,
            OnSetup = Attach,
            OnFinalize = Detach,
            OnUpdate = Update,
        };
    }

    public void Enable() => controller.Enable();

    public void Dispose() => controller.Dispose();

    private void Attach(AtkUnitBase* addon) {
        Remove();

        var target = anchor(addon);
        if (target == null)
            return;

        button = new TextButtonNode { OnClick = OnNativeClick };
        button.LabelNode.AddTextFlags(TextFlags.MultiLine);
        button.AttachNode(target, placement is Placement.InsideBottomLeft ? NodePosition.AsLastChild : NodePosition.AfterTarget);
        Refresh(addon, target);
    }

    private void Update(AtkUnitBase* addon) {
        onUpdate?.Invoke(addon);

        if (button is null) {
            Attach(addon);
            return;
        }

        var target = anchor(addon);
        if (target != null)
            Refresh(addon, target);

        PollPress(addon);
    }

    private void OnNativeClick() {
        // The press that produced this click was already acted on by PollPress.
        if (Environment.TickCount64 < ignoreNativeClicksUntil) {
            Svc.Log.Debug($"[AddonButton:{addonName}] ignored the game's click for a press that was already handled");
            return;
        }

        HandleClick("game click");
    }

    // Every click goes through here, so one physical click can never toggle the button twice.
    private void HandleClick(string source) {
        var now = Environment.TickCount64;
        if (now - lastClickAt < ClickDebounceMs) {
            Svc.Log.Debug($"[AddonButton:{addonName}] ignored {source}, {now - lastClickAt}ms after the previous click");
            return;
        }

        lastClickAt = now;
        Svc.Log.Debug($"[AddonButton:{addonName}] {source} on \"{currentLabel?.Replace('\n', ' ')}\"");
        onClick();
    }

    private void PollPress(AtkUnitBase* addon) {
        var down = ImGui.IsMouseDown(ImGuiMouseButton.Left);
        var pressed = down && !mouseWasDown;
        mouseWasDown = down;

        // Keep ignoring the game's own click until shortly after the handled press is released.
        if (pressHandled) {
            ignoreNativeClicksUntil = Environment.TickCount64 + NativeClickSuppressMs;
            pressHandled = down;
        }

        if (!pressed || button is null || pressThroughWhen?.Invoke() != true)
            return;

        if (!addon->IsVisible || !button.IsVisible || !button.IsEnabled || ImGui.GetIO().WantCaptureMouse)
            return;

        AtkResNode* node = button;
        var topLeft = new Vector2(node->ScreenX, node->ScreenY);
        var bottomRight = topLeft + button.Size * AtkResNodeHelper.GetNodeScale(node);
        var mouse = ImGui.GetMousePos() - ImGuiHelpers.MainViewport.Pos;
        if (mouse.X < topLeft.X || mouse.Y < topLeft.Y || mouse.X > bottomRight.X || mouse.Y > bottomRight.Y)
            return;

        pressHandled = true;
        ignoreNativeClicksUntil = Environment.TickCount64 + NativeClickSuppressMs;
        HandleClick("mouse press");
    }

    private void Refresh(AtkUnitBase* addon, AtkResNode* target) {
        if (button is null)
            return;

        if (hideAnchor && target->IsVisible())
            target->ToggleVisibility(false);

        var text = label();
        if (text != currentLabel) {
            currentLabel = text;
            button.String = text;

            // Sized to the longest line, and tall enough for every line when there is more than one.
            var lines = text.Split('\n');
            labelWidth = lines.Max(line => button.LabelNode.GetTextDrawSize(line).X) + LabelPadding;
            labelHeight = lines.Length > 1 ? lines.Length * LineHeight + MultiLinePadding : 0f;
        }

        // Every frame, not just when the label changes: the game can move the anchor after the addon is set up.
        Layout(addon, target);

        button.IsEnabled = enabled?.Invoke() ?? true;
    }

    private void Layout(AtkUnitBase* addon, AtkResNode* target) {
        var anchorSize = new Vector2(target->Width * target->ScaleX, target->Height * target->ScaleY);
        var textWidth = labelWidth;

        switch (placement) {
            case Placement.ReplaceAnchor:
                // Never narrower than the label; grows evenly either side of the node it replaces.
                var width = MathF.Max(anchorSize.X, textWidth);
                var x = target->X - (width - anchorSize.X) / 2f;

                var edge = leftEdge is null ? null : leftEdge(addon);
                if (edge != null && target->ParentNode != null) {
                    // The edge node may live under a different parent, so go through addon space to get
                    // its X in the button's own parent space.
                    var parent = target->ParentNode;
                    var edgeRight = (AtkResNodeHelper.GetNodeHorizontalBounds(edge).Right - AtkResNodeHelper.GetNodePosition(parent).X) / AtkResNodeHelper.GetNodeScale(parent).X;
                    x = edgeRight + Gap;
                }

                // Extra height for a multi-line label is shared above and below, keeping the button centred on its row.
                var height = MathF.Max(anchorSize.Y, labelHeight);
                SetBounds(new Vector2(x, target->Y - (height - anchorSize.Y) / 2f), new Vector2(width, height));
                break;

            case Placement.InsideBottomLeft:
                // A child of the anchor, so the position is in the anchor's own unscaled space.
                var cornerHeight = MathF.Max(ButtonHeight, labelHeight);
                SetBounds(new Vector2(cornerMargin.X, target->Height - cornerHeight - cornerMargin.Y), new Vector2(textWidth, cornerHeight));
                break;

            default:
                var sideHeight = MathF.Max(ButtonHeight, labelHeight);
                SetBounds(new Vector2(target->X + anchorSize.X + Gap, target->Y + (anchorSize.Y - sideHeight) / 2f), new Vector2(textWidth, sideHeight));
                break;
        }
    }

    private void SetBounds(Vector2 position, Vector2 size) {
        if (button!.Size != size)
            button.Size = size;

        if (button.Position != position)
            button.Position = position;
    }

    private void Detach(AtkUnitBase* addon) {
        Remove();

        if (!hideAnchor)
            return;

        var target = anchor(addon);
        if (target != null)
            target->ToggleVisibility(true);
    }

    private void Remove() {
        button?.Dispose();
        button = null;
        currentLabel = null;
    }
}
