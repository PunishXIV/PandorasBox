using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Events;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Core.Enums;
using KamiToolKit.UI.Events;
using KamiToolKit.UI.Nodes.Simplified;
using System;
using System.Numerics;

namespace PandorasBox.Helpers;

/// <summary>A resize grip like the chat log's, in a game window's bottom-right corner, reporting drags.</summary>
internal sealed unsafe class WindowResizeCorner : IDisposable {
    private const float Size = 18f;
    private const float Inset = 6f;
    private const float LabelScale = 1.8f;
    private static readonly Vector2 LabelPadding = new(14f, 8f);
    private const uint LabelBackground = 0xD0000000;
    private const uint LabelText = 0xFFFFFFFF;
    private static readonly Vector2 IdleTexture = new(32f, 34f);
    private static readonly Vector2 HoveredTexture = new(4f, 34f);

    private readonly SimpleComponentNode corner;
    private readonly SimpleImageNode image;
    private readonly AtkUnitBase* addon;
    private string? sizeLabel;
    private readonly ViewportEventListener dragListener;
    private readonly Action onDragStart;
    private readonly Action<Vector2> onDrag;
    private readonly Action onDragEnd;
    private Vector2 dragStart;
    private bool hovered;

    public bool IsDragging { get; private set; }

    /// <param name="onDrag">Given how far the mouse has moved since the drag began, in screen pixels.</param>
    public WindowResizeCorner(AtkUnitBase* addon, Action onDragStart, Action<Vector2> onDrag, Action onDragEnd) {
        this.onDragStart = onDragStart;
        this.onDrag = onDrag;
        this.onDragEnd = onDragEnd;

        corner = new SimpleComponentNode { Size = new Vector2(Size, Size) };
        image = new SimpleImageNode {
            TexturePath = "ui/uld/ChatLog.tex",
            TextureCoordinates = IdleTexture,
            TextureSize = new Vector2(18f, 18f),
            Size = new Vector2(Size - 2f, Size - 2f),
            Position = new Vector2(1f, 1f),
            WrapMode = WrapMode.Tile,
            ImageNodeFlags = (ImageNodeFlags)2, // flipped to face the bottom-right corner
        };
        image.AttachNode(corner, NodePosition.AsLastChild);

        // Shows the size the window will take when the drag ends.
        this.addon = addon;
        corner.AttachNode(addon->RootNode, NodePosition.AsLastChild);

        corner.CollisionNode.AddEvent(AtkEventType.MouseOver, () => SetHovered(true));
        corner.CollisionNode.AddEvent(AtkEventType.MouseOut, () => SetHovered(false));
        corner.CollisionNode.AddEvent(AtkEventType.MouseDown, (AtkEventListener* _, AtkEventType _, int _, AtkEvent* atkEvent, AtkEventData* data) => BeginDrag(atkEvent, data));

        // Mouse moves and the release are followed anywhere on screen while dragging.
        dragListener = new ViewportEventListener((AtkEventListener* _, AtkEventType type, int _, AtkEvent* atkEvent, AtkEventData* data) => OnDragEvent(type, atkEvent, data));
        FollowWindowCorner(addon);
        Svc.PluginInterface.UiBuilder.Draw += DrawSizeLabel;
    }

    public void FollowWindowCorner(AtkUnitBase* addon) {
        var root = addon->RootNode;
        if (root == null) return;
        var position = new Vector2(root->Width - Inset - Size, root->Height - Inset - Size);
        if (corner.Position != position) corner.Position = position;
    }

    /// <param name="size">The window's size at the end of the drag, in its own unscaled units.</param>
    /// <summary>Shown over the middle of the window until the drag ends.</summary>
    public void ShowSizeLabel(string label) => sizeLabel = label;

    // The window's grids are windows of their own drawn over it, so the label goes over the whole game UI instead.
    private void DrawSizeLabel() {
        var root = addon->RootNode;
        if (sizeLabel is null || root == null) return;

        var scale = addon->Scale > 0 ? addon->Scale : 1f;
        var centre = new Vector2(root->ScreenX, root->ScreenY) + new Vector2(root->Width, root->Height) * scale / 2f;
        using var labelFont = UI.Fonts.Body.Push();
        var font = ImGui.GetFont();
        var fontSize = ImGui.GetFontSize() * LabelScale;
        var textSize = ImGui.CalcTextSize(sizeLabel) * LabelScale;
        var textPosition = centre - textSize / 2f;

        var drawList = ImGui.GetForegroundDrawList();
        drawList.AddRectFilled(textPosition - LabelPadding, textPosition + textSize + LabelPadding, LabelBackground, LabelPadding.Y);
        drawList.AddText(font, fontSize, textPosition, LabelText, sizeLabel);
    }

    private void SetHovered(bool value) {
        hovered = value;
        image.TextureCoordinates = value || IsDragging ? HoveredTexture : IdleTexture;
        if (value) Svc.AddonEventManager.SetCursor(AddonCursorType.ResizeNWSR);
        else if (!IsDragging) Svc.AddonEventManager.ResetCursor();
    }

    private void BeginDrag(AtkEvent* atkEvent, AtkEventData* data) {
        if (IsDragging) return;
        IsDragging = true;
        dragStart = new Vector2(data->MouseData.PosX, data->MouseData.PosY);
        dragListener.AddEvent(AtkEventType.MouseMove, corner);
        dragListener.AddEvent(AtkEventType.MouseUp, corner);
        atkEvent->SetEventIsHandled();
        onDragStart();
    }

    private void OnDragEvent(AtkEventType type, AtkEvent* atkEvent, AtkEventData* data) {
        if (!IsDragging) return;
        if (type == AtkEventType.MouseMove) {
            Svc.AddonEventManager.SetCursor(AddonCursorType.ResizeNWSR);
            onDrag(new Vector2(data->MouseData.PosX, data->MouseData.PosY) - dragStart);
            atkEvent->SetEventIsHandled();
        }
        else if (type == AtkEventType.MouseUp) {
            EndDrag();
        }
    }

    private void EndDrag() {
        if (!IsDragging) return;
        IsDragging = false;
        dragListener.RemoveEvent(AtkEventType.MouseMove);
        dragListener.RemoveEvent(AtkEventType.MouseUp);
        SetHovered(hovered);
        sizeLabel = null;
        onDragEnd();
    }

    public void Dispose() {
        if (IsDragging) {
            IsDragging = false;
            dragListener.RemoveEvent(AtkEventType.MouseMove);
            dragListener.RemoveEvent(AtkEventType.MouseUp);
            onDragEnd();
        }
        if (hovered) Svc.AddonEventManager.ResetCursor();
        Svc.PluginInterface.UiBuilder.Draw -= DrawSizeLabel;
        dragListener.Dispose();
        AtkInputReferences.Forget(corner);
        image.Dispose();
        corner.Dispose();
    }
}
