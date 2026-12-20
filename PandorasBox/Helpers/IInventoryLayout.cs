using FFXIVClientStructs.FFXIV.Component.GUI;
using System;

namespace PandorasBox.Helpers;

public unsafe delegate void InventoryLayoutSlotVisitor(AtkResNode* slotNode, int sorterIndex);

/// <summary>A feature that lays out an inventory window's slots itself, for other features to fit in with.</summary>
public unsafe interface IInventoryLayout {
    /// <summary>Changes whenever a window is laid out again, which undoes anything reserved in it.</summary>
    int LayoutGeneration { get; }

    /// <summary>False when the window is left as the game made it, e.g. once laying it out has failed.</summary>
    bool WillLayOut(AtkUnitBase* window);

    bool HasLaidOut(AtkUnitBase* window);

    int SlotsPerPage { get; }

    int PageCount { get; }

    /// <summary>A node that leads the footer when it moves.</summary>
    AtkResNode* FooterAnchor { get; }

    /// <summary>
    /// The edges of the current tab's slots in the window's coordinates, for layouts that know them before the
    /// game has shown the tab. False to have them measured from the slots on screen.
    /// </summary>
    bool TryGetSlotArea(out float left, out float right, out float bottom);

    /// <summary>The bottom, in the window's coordinates, of content shown under the slots, such as crystals.</summary>
    bool TryGetExtraContentBottom(out float bottom);

    void ForEachSlot(InventoryLayoutSlotVisitor visit);

    /// <summary>
    /// Keeps <paramref name="height"/> free between the slots and the footer. It moves with the footer, and is
    /// given back when the window is laid out again.
    /// </summary>
    void ReserveBottomSpace(int height);

    /// <summary>Raised with a window's address just before it's laid out, while it's still as the game made it.</summary>
    event Action<nint> LayingOut { add { } remove { } }
}
