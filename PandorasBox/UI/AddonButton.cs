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
    private readonly float minWidth;

    private TextButtonNode? button;
    private string? currentLabel;
    private float labelWidth;
    private float labelHeight;
    private bool mouseWasDown;
    private bool pressHandled;
    private long ignoreNativeClicksUntil;
    private long lastClickAt;

    private const int NavigationLinkDelayFrames = 5;
    private const int NavigationRetryFrames = 20;
    private bool navigationFailureLogged;
    private readonly bool focusOnOpen;
    private bool focusedOnOpen;
    private const int NavigationAttemptsBeforeHidden = 3;
    private int navigationAttempts;
    private bool navigationLinked;
    private int framesUntilNavigationLink;

    // The control the button was linked to for controller navigation, and what that control led to before.
    private nint linkedNeighbour;
    private Direction linkedDirection;
    private byte linkedPreviousIndex;
    private bool linkedNeighbourWasUnnumbered;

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
    /// <param name="focusOnOpen">Whether the controller cursor starts on the button when the window opens.</param>
    /// <param name="minWidth">The narrowest the button gets, e.g. to line it up with another; it still grows to fit a longer label.</param>
    public AddonButton(string addonName, AnchorSelector anchor, Placement placement, Func<string> label, Action onClick, Func<bool>? enabled = null, AddonHandler? onUpdate = null, Vector2? cornerMargin = null, AnchorSelector? leftEdge = null, bool keepAnchorVisible = false, Func<bool>? pressThroughWhen = null, bool focusOnOpen = false, float minWidth = 0f) {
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
        this.focusOnOpen = focusOnOpen;
        this.minWidth = minWidth;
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

        // Linked a few frames later, once the game has finished laying the window out. Any earlier link belonged
        // to a window that may be gone by now, so it is forgotten rather than undone.
        linkedNeighbour = 0;
        navigationLinked = false;
        navigationFailureLogged = false;
        navigationAttempts = 0;
        focusedOnOpen = false;
        framesUntilNavigationLink = NavigationLinkDelayFrames;
    }

    private const ushort FirstComponentNodeType = 1000;

    private static AtkComponentBase* ComponentOf(AtkResNode* node)
        => node != null && (ushort)node->Type >= FirstComponentNodeType ? ((AtkComponentNode*)node)->Component : null;

    private enum Direction { Left, Right, Up, Down }

    private static ref byte NeighbourIn(AtkCursorNavigationInfo* info, Direction direction) {
        switch (direction) {
            case Direction.Left: return ref info->LeftIndex;
            case Direction.Right: return ref info->RightIndex;
            case Direction.Up: return ref info->UpIndex;
            default: return ref info->DownIndex;
        }
    }

    private static Direction Opposite(Direction direction) => direction switch {
        Direction.Left => Direction.Right,
        Direction.Right => Direction.Left,
        Direction.Up => Direction.Down,
        _ => Direction.Up,
    };

    private static bool IsNavigable(AtkComponentBase* component) {
        var info = &component->CursorNavigationInfo;
        return (info->Index | info->UpIndex | info->DownIndex | info->LeftIndex | info->RightIndex) != 0;
    }

    private static bool IsShown(AtkResNode* node) => HiddenBy(node) == null;

    // The node itself or the nearest ancestor that is switched off, or null if it is showing.
    private static AtkResNode* HiddenBy(AtkResNode* node) {
        for (; node != null; node = node->ParentNode) {
            if (!node->IsVisible()) return node;
        }

        return null;
    }

    private static (Vector2 Min, Vector2 Max) BoundsOf(AtkResNode* node) {
        var min = AtkResNodeHelper.GetNodePosition(node);
        return (min, min + new Vector2(node->Width, node->Height) * AtkResNodeHelper.GetNodeScale(node));
    }

    // Controller navigation moves between a window's controls by number: each control has its own number and the
    // number of its neighbour in each direction. The button is given a number of its own and slotted in next to an
    // existing control, so it can be reached and left again with the d-pad:
    //  - placed to the right of a control, it becomes that control's right-hand neighbour;
    //  - anywhere else, it joins whichever of the window's controls is nearest, on the side it sits on.
    // Whatever that control used to lead to in that direction is now reached by carrying on past the button.
    // Controls the cursor can meaningfully sit on, for windows that carry no navigation numbers at all.
    private static bool IsInteractive(AtkComponentBase* component) => component->GetComponentType() is
        ComponentType.Button or ComponentType.CheckBox or ComponentType.RadioButton or ComponentType.List or
        ComponentType.TreeList or ComponentType.DropDownList or ComponentType.DragDrop or ComponentType.HoldButton;

    private void LinkNavigation(AtkUnitBase* addon, AtkResNode* target) {
        navigationLinked = true;
        if (button is null) return;

        var buttonComponent = ComponentOf(button);
        if (buttonComponent == null) return;

        var (buttonMin, buttonMax) = BoundsOf(button);
        var usedNumbers = new bool[byte.MaxValue + 1];
        int controls = 0, shown = 0;
        var seen = new System.Text.StringBuilder();

        // The nearest control that already takes part in navigation, and failing that the nearest one that could.
        AtkComponentBase* numbered = null, unnumbered = null;
        Direction numberedDirection = default, unnumberedDirection = default;
        float numberedDistance = float.MaxValue, unnumberedDistance = float.MaxValue;
        AtkComponentBase* hidden = null;
        Direction hiddenDirection = default;
        var hiddenDistance = float.MaxValue;

        for (var i = 0; i < addon->UldManager.NodeListCount; i++) {
            var node = addon->UldManager.NodeList[i];
            var component = ComponentOf(node);
            if (component == null || component == buttonComponent) continue;
            controls++;
            var hiddenBy = HiddenBy(node);
            seen.Append($" {component->GetComponentType()}#{node->NodeId}{(hiddenBy == null ? "" : $"(hidden by node {hiddenBy->NodeId})")}");

            usedNumbers[component->CursorNavigationInfo.Index] = true;

            var isShown = hiddenBy == null;
            if (isShown) shown++;

            var navigable = IsNavigable(component);
            if (!navigable && !IsInteractive(component)) continue;

            // How far apart the two are along each axis; zero where they overlap.
            var (min, max) = BoundsOf(node);
            var gapX = MathF.Max(0f, MathF.Max(min.X - buttonMax.X, buttonMin.X - max.X));
            var gapY = MathF.Max(0f, MathF.Max(min.Y - buttonMax.Y, buttonMin.Y - max.Y));
            var distance = gapX * gapX + gapY * gapY;

            Direction side;
            if (gapY > gapX || (gapX == 0f && gapY == 0f && MathF.Abs(buttonMin.Y - min.Y) > MathF.Abs(buttonMin.X - min.X)))
                side = buttonMin.Y >= min.Y ? Direction.Down : Direction.Up;
            else
                side = buttonMin.X >= min.X ? Direction.Right : Direction.Left;

            if (!isShown) {
                // Only used once the window has had time to settle and still shows nothing else to link to.
                if (distance < hiddenDistance) {
                    hidden = component;
                    hiddenDirection = side;
                    hiddenDistance = distance;
                }
            }
            else if (navigable && distance < numberedDistance) {
                numbered = component;
                numberedDirection = side;
                numberedDistance = distance;
            }
            else if (!navigable && distance < unnumberedDistance) {
                unnumbered = component;
                unnumberedDirection = side;
                unnumberedDistance = distance;
            }
        }

        var anchorComponent = ComponentOf(target);
        var besideAnchor = placement is Placement.RightOfAnchor && anchorComponent != null;

        var neighbour = besideAnchor ? anchorComponent : numbered != null ? numbered : unnumbered;
        var direction = besideAnchor ? Direction.Right : numbered != null ? numberedDirection : unnumberedDirection;

        // Some lists report as hidden even while the window is in use; after a few tries, link to one anyway.
        if (neighbour == null && navigationAttempts >= NavigationAttemptsBeforeHidden) {
            neighbour = hidden;
            direction = hiddenDirection;
        }

        navigationAttempts++;

        if (neighbour == null) {
            // The window may still be filling in (a list that is hidden until it has items, say), so keep trying.
            if (!navigationFailureLogged)
                Svc.Log.Debug($"[AddonButton:{addonName}] no controller navigation yet: nothing to link the button to; will keep trying. Controls:{seen}");
            navigationFailureLogged = true;
            navigationLinked = false;
            framesUntilNavigationLink = NavigationRetryFrames;
            return;
        }

        // A window with no numbers at all has to have its control numbered too, or the button couldn't lead back to it.
        var neighbourInfo = &neighbour->CursorNavigationInfo;
        linkedNeighbourWasUnnumbered = !IsNavigable(neighbour);
        if (linkedNeighbourWasUnnumbered)
            neighbourInfo->Index = TakeFreeNumber(usedNumbers);

        // Same cursor style as the neighbour, with the neighbour behind it and the neighbour's old target ahead.
        var previous = NeighbourIn(neighbourInfo, direction);
        var info = *neighbourInfo;
        info.Index = TakeFreeNumber(usedNumbers);
        if (!besideAnchor)
            info.UpIndex = info.DownIndex = info.LeftIndex = info.RightIndex = 0;
        NeighbourIn(&info, Opposite(direction)) = neighbourInfo->Index;
        NeighbourIn(&info, direction) = previous;
        buttonComponent->CursorNavigationInfo = info;

        NeighbourIn(neighbourInfo, direction) = info.Index;
        linkedNeighbour = (nint)neighbour;
        linkedDirection = direction;
        linkedPreviousIndex = previous;
        Svc.Log.Debug($"[AddonButton:{addonName}] controller navigation: {neighbour->GetComponentType()} {neighbourInfo->Index}{(linkedNeighbourWasUnnumbered ? " (newly numbered)" : "")} -> {direction} -> button {info.Index} (was {previous}; {controls} controls, {shown} shown)");
    }

    // The lowest number no control in the window is using. 0 and 255 are left alone, as windows use them for "none".
    private static byte TakeFreeNumber(bool[] used) {
        for (var number = 1; number < byte.MaxValue; number++) {
            if (used[number]) continue;
            used[number] = true;
            return (byte)number;
        }

        return 0;
    }

    /// <summary>Puts the controller cursor on the button, if its window is open.</summary>
    public void Focus() {
        if (ECommons.GenericHelpers.TryGetAddonByName<AtkUnitBase>(addonName, out var addon))
            FocusButton(addon);
    }

    private void FocusButton(AtkUnitBase* addon) {
        if (button is null) return;

        AtkResNode* collision = button.CollisionNode;
        var focused = addon->SetFocusNode(collision, true);
        Svc.Log.Debug($"[AddonButton:{addonName}] moved the controller cursor to the button: {focused}");
    }

    // Gives the neighbouring control its old link back. Only call while the window is still alive.
    private void UnlinkNavigation() {
        if (linkedNeighbour == 0) return;

        var info = &((AtkComponentBase*)linkedNeighbour)->CursorNavigationInfo;
        NeighbourIn(info, linkedDirection) = linkedPreviousIndex;
        if (linkedNeighbourWasUnnumbered)
            info->Index = 0;
        linkedNeighbour = 0;
    }

    private void Update(AtkUnitBase* addon) {
        onUpdate?.Invoke(addon);

        if (button is null) {
            Attach(addon);
            return;
        }

        var target = anchor(addon);
        if (target != null) {
            Refresh(addon, target);
            if (!navigationLinked && --framesUntilNavigationLink <= 0) {
                LinkNavigation(addon, target);
                if (focusOnOpen && !focusedOnOpen) {
                    focusedOnOpen = true;
                    FocusButton(addon);
                }
            }
        }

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
        var textWidth = MathF.Max(labelWidth, minWidth);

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
        UnlinkNavigation();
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
