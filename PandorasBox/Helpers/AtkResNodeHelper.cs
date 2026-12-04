using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using System.Numerics;

namespace PandorasBox.Helpers;

internal static class AtkResNodeHelper {

    public static unsafe bool GetAtkUnitBase(this nint ptr, out AtkUnitBase* atkUnitBase) {
        if (ptr == IntPtr.Zero) { atkUnitBase = null; return false; }

        atkUnitBase = (AtkUnitBase*)ptr;
        return true;
    }

    // KamiToolKit gives every node it creates an id from here upwards.
    private const uint CustomNodeIdBase = 100_000_000;

    /// <summary>
    /// The addon's node at <paramref name="index"/> in its node list, counting only the game's own nodes.
    /// Nodes we add are listed alongside them, which shifts plain <c>NodeList[index]</c> lookups.
    /// </summary>
    public static unsafe AtkResNode* GetNativeNode(AtkUnitBase* addon, int index) {
        var nodes = addon->UldManager.NodeList;
        if (nodes == null)
            return null;

        var nativeIndex = 0;
        for (var i = 0; i < addon->UldManager.NodeListCount; i++) {
            var node = nodes[i];
            if (node == null || node->NodeId >= CustomNodeIdBase)
                continue;

            if (nativeIndex++ == index)
                return node;
        }

        return null;
    }

    public static unsafe Vector2 GetNodePosition(AtkResNode* node) {
        var pos = new Vector2(node->X, node->Y);
        var par = node->ParentNode;
        while (par != null) {
            pos *= new Vector2(par->ScaleX, par->ScaleY);
            pos += new Vector2(par->X, par->Y);
            par = par->ParentNode;
        }

        return pos;
    }

    /// <summary>
    /// The left and right extent of a node in the same space as <see cref="GetNodePosition"/>, taking the
    /// node's own rotation and scale into account (so a horizontal line rotated upright reports where it is drawn).
    /// </summary>
    public static unsafe (float Left, float Right) GetNodeHorizontalBounds(AtkResNode* node) {
        var origin = new Vector2(node->OriginX, node->OriginY);
        var scale = new Vector2(node->ScaleX, node->ScaleY);
        var (sin, cos) = MathF.SinCos(node->Rotation);

        var parent = node->ParentNode;
        var parentPosition = parent != null ? GetNodePosition(parent) : Vector2.Zero;
        var parentScale = parent != null ? GetNodeScale(parent) : Vector2.One;

        var left = float.MaxValue;
        var right = float.MinValue;
        Span<Vector2> corners = [Vector2.Zero, new(node->Width, 0), new(0, node->Height), new(node->Width, node->Height)];
        foreach (var corner in corners) {
            // Scale and rotate about the node's origin, then move into the parent's space.
            var offset = (corner - origin) * scale;
            var localX = node->X + origin.X + offset.X * cos - offset.Y * sin;
            var x = localX * parentScale.X + parentPosition.X;
            left = MathF.Min(left, x);
            right = MathF.Max(right, x);
        }

        return (left, right);
    }

    public static unsafe Vector2 GetNodeScale(AtkResNode* node) {
        if (node == null) return new Vector2(1, 1);
        var scale = new Vector2(node->ScaleX, node->ScaleY);
        while (node->ParentNode != null) {
            node = node->ParentNode;
            scale *= new Vector2(node->ScaleX, node->ScaleY);
        }

        return scale;
    }
}
