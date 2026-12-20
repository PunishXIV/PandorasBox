using FFXIVClientStructs.FFXIV.Component.GUI;

namespace PandorasBox.Helpers;

internal static unsafe class AtkInputReferences {
    /// <summary>Clears the game's input pointers into a node or its children, so freeing it can't leave them dangling.</summary>
    // The game remembers the collision node under the mouse and sends it MouseOut next frame; freed, that crashes.
    public static void Forget(AtkResNode* node) {
        var stage = AtkStage.Instance();
        if (stage == null || node == null) return;

        var collision = stage->AtkCollisionManager;
        if (collision != null && IsWithin((AtkResNode*)collision->IntersectingCollisionNode, node))
            collision->IntersectingCollisionNode = null;

        var input = stage->AtkInputManager;
        if (input == null) return;
        foreach (ref var saved in input->SavedMouseClicksCollisionNodes) {
            if (IsWithin((AtkResNode*)saved.Value, node)) saved = null;
        }
    }

    private static bool IsWithin(AtkResNode* candidate, AtkResNode* root) {
        if (candidate == null) return false;
        for (var current = candidate; current != null; current = current->ParentNode) {
            if (current == root) return true;
        }

        if ((ushort)root->Type < 1000) return false;
        var component = ((AtkComponentNode*)root)->Component;
        if (component == null) return false;
        var nodes = component->UldManager.NodeList;
        for (var i = 0; i < component->UldManager.NodeListCount; i++) {
            if (nodes[i] == candidate) return true;
        }
        return false;
    }
}
