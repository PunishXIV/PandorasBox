using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Services.Controllers;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using System;
using System.Collections.Generic;
using System.Numerics;
using static ECommons.GenericHelpers;

namespace PandorasBox.Features.UI;

public unsafe class InventorySearch : Feature<InventorySearch.Configs> {
    public override string Name => "Inventory Search Bar";

    public override string Description => "Adds a search box to the inventory, chocobo saddlebag, retainer inventory and armoury chest. Items that don't match are greyed out. Optional regex and category or job matching.";

    public override FeatureType FeatureType => FeatureType.UI;

    public class Configs : FeatureConfig {
        [FeatureConfigOption("Use regular expressions")]
        public bool UseRegex = false;

        [FeatureConfigOption("Also search categories and jobs")]
        public bool SearchCategories = false;
    }

    public override bool UseAutoConfig => true;

    // How each window's slots line up with the items in them. The grids show slots in the player's sort order,
    // which ItemOrderModule maps back to where the items are stored.
    private static readonly InventoryWindow[] Windows = [
        new("Inventory", addon => VisitGrid("InventoryGrid", Sorters->InventorySorter, ((AddonInventory*)addon)->TabIndex),
            Tabs: addon => PageTabs(addon, FirstInventoryTabNodeId, Sorters->InventorySorter, tabCount: 4, slotsPerTab: SlotsPerPage)),
        new("InventoryLarge", addon => {
            var firstPage = ((AddonInventoryLarge*)addon)->TabIndex * 2;
            VisitGrid("InventoryGrid0", Sorters->InventorySorter, firstPage);
            VisitGrid("InventoryGrid1", Sorters->InventorySorter, firstPage + 1);
        }, Tabs: addon => PageTabs(addon, FirstLargeInventoryTabNodeId, Sorters->InventorySorter, tabCount: 2, slotsPerTab: 2 * SlotsPerPage)),
        new("InventoryExpansion", _ => {
            for (var page = 0; page < 4; page++)
                VisitGrid($"InventoryGrid{page}E", Sorters->InventorySorter, page);
        }),
        new("InventoryRetainer", addon => {
            if (!VisitRetainerLayout(addon))
                VisitGrid("RetainerGrid", Sorters->GetActiveRetainerSorter(), ((AddonInventoryRetainer*)addon)->TabIndex);
        }, IsRetainerWindow: true, Tabs: addon => RetainerTabs(addon, pagesPerTab: 1, tabCount: 5)),
        new("InventoryRetainerLarge", addon => {
            if (VisitRetainerLayout(addon)) return;
            for (var page = 0; page < 5; page++)
                VisitGrid($"RetainerGrid{page}", Sorters->GetActiveRetainerSorter(), page);
        }, IsRetainerWindow: true, Tabs: addon => RetainerTabs(addon, pagesPerTab: 2, tabCount: 3)),
        new("InventoryBuddy", addon => {
            var saddlebag = (AddonInventoryBuddy*)addon;
            var sorter = saddlebag->TabIndex == 0 ? Sorters->SaddleBagSorter : Sorters->PremiumSaddleBagSorter;
            for (var i = 0; i < saddlebag->Slots.Length; i++)
                VisitSlot(saddlebag->Slots[i], sorter, i);
        }, Tabs: addon => {
            var saddlebag = (AddonInventoryBuddy*)addon;
            return [
                TabOf(saddlebag->Tabs[0].Value, Sorters->SaddleBagSorter, 0, saddlebag->Slots.Length),
                TabOf(saddlebag->Tabs[1].Value, Sorters->PremiumSaddleBagSorter, 0, saddlebag->Slots.Length),
            ];
        }),
        new("ArmouryBoard", addon => {
            var armoury = (AddonArmouryBoard*)addon;
            if (armoury->TabIndex < 0 || armoury->TabIndex >= Sorters->ArmourySorter.Length) return;

            var sorter = Sorters->ArmourySorter[armoury->TabIndex].Value;
            for (var i = 0; i < armoury->Slots.Length; i++)
                VisitSlot(armoury->Slots[i], sorter, i);
        }, Tabs: addon => {
            var tabs = new List<TabContents>();
            for (var i = 0; i < Sorters->ArmourySorter.Length; i++)
                tabs.Add(new TabContents((nint)((AtkUnitBase*)addon)->GetNodeById(FirstArmouryTabNodeId + (uint)i), (nint)Sorters->ArmourySorter[i].Value, 0, ((AddonArmouryBoard*)addon)->Slots.Length));
            return tabs;
        }),
    ];

    // The bag tabs; the small window's fifth tab is key items.
    private const uint FirstInventoryTabNodeId = 8;
    private const uint FirstLargeInventoryTabNodeId = 7;
    // In the order of ItemOrderModule's armoury sorters, main hand first.
    private const uint FirstArmouryTabNodeId = 7;

    /// <summary>A window tab and the run of sorted slots it shows.</summary>
    private readonly record struct TabContents(nint TabNode, nint Sorter, int FirstIndex, int Count);

    private static TabContents TabOf(AtkComponentRadioButton* tab, ItemOrderModuleSorter* sorter, int firstIndex, int count)
        => new(tab == null ? 0 : (nint)tab->OwnerNode, (nint)sorter, firstIndex, count);

    private static List<TabContents> PageTabs(nint addon, uint firstTabNodeId, ItemOrderModuleSorter* sorter, int tabCount, int slotsPerTab) {
        var tabs = new List<TabContents>();
        for (var i = 0; i < tabCount; i++)
            tabs.Add(new TabContents((nint)((AtkUnitBase*)addon)->GetNodeById(firstTabNodeId + (uint)i), (nint)sorter, i * slotsPerTab, slotsPerTab));
        return tabs;
    }

    // Item tabs only; the normal window's sixth tab is crystals. Larger Retainer Inventory View changes the page size.
    private static List<TabContents> RetainerTabs(nint addon, int pagesPerTab, int tabCount) {
        var (slotsPerPage, pageCount) = RetainerLargerPages.Instance is { } layout && layout.HasLaidOut((AtkUnitBase*)addon)
            ? (layout.SlotsPerPage, layout.PageCount)
            : (SlotsPerPage, RetainerPages);

        var sorter = Sorters->GetActiveRetainerSorter();
        var windowTabs = ((RetainerWindow*)addon)->Tabs;
        var tabs = new List<TabContents>();
        for (var tab = 0; tab < tabCount && tab * pagesPerTab < pageCount; tab++) {
            var pages = Math.Min(pagesPerTab, pageCount - tab * pagesPerTab);
            tabs.Add(TabOf(windowTabs[tab], sorter, tab * pagesPerTab * slotsPerPage, pages * slotsPerPage));
        }
        return tabs;
    }

    private const int SlotsPerPage = 35;
    private const int RetainerPages = 5;

    private static ItemOrderModule* Sorters => ItemOrderModule.Instance();

    // Set while a window's slots are being walked, so the window definitions above can stay one-liners.
    private static SlotVisitor? currentVisitor;

    private delegate void SlotVisitor(AtkResNode* slotNode, InventoryItem* item);

    private readonly List<InventorySearchBar> searchBars = [];

    // The game's own greying out of items that can't be used here: a faded, desaturated icon.
    private const string SetSlotDimmedSig = "80 A1 ?? ?? ?? ?? ?? 0F B6 C2 C0 E0 04";
    private const byte DimmedIconAlpha = 64;
    private static delegate* unmanaged<AtkComponentDragDrop*, byte, void> setSlotDimmed;

    public override void Enable() {
        if (Svc.SigScanner.TryScanText(SetSlotDimmedSig, out var address))
            setSlotDimmed = (delegate* unmanaged<AtkComponentDragDrop*, byte, void>)address;
        else
            Svc.Log.Warning($"[{Name}] Couldn't find the slot dimming function; items that don't match won't be greyed out.");

        foreach (var window in Windows)
            searchBars.Add(new InventorySearchBar(window, () => Config));
        base.Enable();
    }

    public override void Disable() {
        foreach (var searchBar in searchBars) searchBar.Dispose();
        searchBars.Clear();
        base.Disable();
    }

    private static void VisitGrid(string gridAddonName, ItemOrderModuleSorter* sorter, int page) {
        if (!TryGetAddonByName<AddonInventoryGrid>(gridAddonName, out var grid) || !grid->AtkUnitBase.IsVisible) return;

        for (var i = 0; i < grid->Slots.Length; i++)
            VisitSlot(grid->Slots[i], sorter, page * SlotsPerPage + i);
    }

    // Larger Retainer Inventory View lays the retainer windows out with its own page size and extra slots.
    private static bool VisitRetainerLayout(nint addon) {
        if (RetainerLargerPages.Instance is not { } layout || !layout.HasLaidOut((AtkUnitBase*)addon)) return false;

        var sorter = Sorters->GetActiveRetainerSorter();
        layout.ForEachSlot((slotNode, sorterIndex) => currentVisitor?.Invoke(slotNode, GetItemShownAt(sorter, sorterIndex)));
        return true;
    }

    private static void VisitSlot(AtkComponentDragDrop* slot, ItemOrderModuleSorter* sorter, int displayIndex) {
        if (slot == null || slot->OwnerNode == null || currentVisitor is null) return;

        var node = &slot->OwnerNode->AtkResNode;
        if (node->IsVisible()) currentVisitor(node, GetItemShownAt(sorter, displayIndex));
    }

    // The item shown in a window's slot, or null when the sort order doesn't cover it.
    private static InventoryItem* GetItemShownAt(ItemOrderModuleSorter* sorter, int displayIndex) {
        if (sorter == null || displayIndex < 0 || displayIndex >= sorter->Items.LongCount) return null;

        var storedAt = sorter->Items[displayIndex].Value;
        if (storedAt == null) return null;

        var container = InventoryManager.Instance()->GetInventoryContainer(sorter->InventoryType + storedAt->Page);
        return container == null ? null : container->GetInventorySlot(storedAt->Slot);
    }

    private sealed record InventoryWindow(string AddonName, Action<nint> VisitSlots, bool IsRetainerWindow = false, Func<nint, List<TabContents>>? Tabs = null) {
        public void ForEachSlot(AtkUnitBase* addon, SlotVisitor visitor) {
            if (Sorters == null) return;

            currentVisitor = visitor;
            try {
                VisitSlots((nint)addon);
            }
            finally {
                currentVisitor = null;
            }
        }
    }

    /// <summary>
    /// A search row added under a window's item slots. Slots whose items don't match are greyed out; the game
    /// draws them, so nothing is hidden or moved and dragging items keeps working.
    /// </summary>
    private sealed class InventorySearchBar : IDisposable {
        private const float RowPadding = 4f;
        private const int RowHeight = (int)(RowPadding + SearchBarNodes.BoxHeight + RowPadding);
        private static readonly (short Red, short Green, short Blue) TabWithMatchesGlow = (90, 60, -20);
        // Other tabs' items aren't drawn, so they're checked a few times a second rather than every frame.
        private const int FramesBetweenTabChecks = 10;

        private readonly InventoryWindow window;
        private readonly Func<Configs> getConfig;
        private readonly AddonController controller;

        private SearchBarNodes? searchBar;
        // Set when Larger Retainer Inventory View laid the window out; it then makes the room and moves the footer.
        private RetainerLargerPages? retainerLayout;
        private int retainerLayoutGeneration;
        private float rowOffsetFromFooter;
        private nint enlargedAddon;
        private int rowShift;
        private readonly List<nint> movedNodes = [];
        private readonly List<nint> heightenedNodes = [];
        private readonly Dictionary<nint, TintedNode> tintedNodes = [];
        private readonly HashSet<nint> nodesTintedThisFrame = [];
        private readonly Dictionary<nint, NodeOwner> dimmedSlots = [];
        private readonly HashSet<nint> slotsDimmedThisFrame = [];
        private readonly List<nint> tabsWithMatches = [];
        private int framesUntilTabCheck;

        private string text = string.Empty;
        private ItemSearch? search;

        private readonly record struct NodeOwner(nint Addon, string AddonName);
        private readonly record struct TintedNode(NodeOwner Owner, short AddRed, short AddGreen, short AddBlue);

        public InventorySearchBar(InventoryWindow window, Func<Configs> getConfig) {
            this.window = window;
            this.getConfig = getConfig;
            controller = new AddonController {
                AddonName = window.AddonName,
                OnUpdate = Update,
                OnFinalize = Remove,
            };
            controller.Enable();
        }

        public void Dispose() {
            controller.Dispose();
            Remove(TryGetAddonByName<AtkUnitBase>(window.AddonName, out var addon) ? addon : null);
        }

        private void Update(AtkUnitBase* addon) {
            // Laying the window out again gives back the room it kept for the row, so the row is added again.
            if (retainerLayout is not null && (!retainerLayout.HasLaidOut(addon) || retainerLayout.LayoutGeneration != retainerLayoutGeneration))
                DetachFromRetainerLayout();

            // The grids are separate windows that open after this one, so this waits until their slots are laid out.
            if (searchBar is null && !TryAttach(addon)) return;

            if (retainerLayout is not null) FollowFooter(addon);
            UpdateTints(addon);
        }

        private bool TryAttach(AtkUnitBase* addon) {
            if (window.IsRetainerWindow && RetainerLargerPages.Instance is { } layout && layout.WillLayOut(addon))
                return layout.HasLaidOut(addon) && TryAttachToRetainerLayout(addon, layout);

            if (!TryGetSlotArea(addon, out var slots)) return false;

            var rowY = slots.Bottom + RowPadding;
            var (footer, frames) = SplitAroundSlots(addon, slots);

            // The footer moves as one, far enough to clear the row; some of it (e.g. the slot count) starts a little above the slots' bottom edge.
            var footerTop = float.MaxValue;
            foreach (var node in footer) footerTop = MathF.Min(footerTop, YInWindow(addon, (AtkResNode*)node));
            rowShift = (int)MathF.Ceiling(MathF.Max(RowHeight, rowY + RowHeight - footerTop));

            foreach (var node in footer) ((AtkResNode*)node)->SetYFloat(((AtkResNode*)node)->Y + rowShift);
            foreach (var node in frames) Heighten((AtkResNode*)node, rowShift);
            Heighten(addon->RootNode, rowShift);
            movedNodes.AddRange(footer);
            heightenedNodes.AddRange(frames);
            enlargedAddon = (nint)addon;

            searchBar = new SearchBarNodes(addon, new Vector2(slots.Left, rowY), slots.Right - slots.Left, FirstTextNode(movedNodes), ApplySearch);
            return true;
        }

        private bool TryAttachToRetainerLayout(AtkUnitBase* addon, RetainerLargerPages layout) {
            var footer = layout.FooterAnchor;
            if (footer == null || !TryGetSlotArea(addon, out var slots)) return false;

            var contentBottom = layout.TryGetCrystalsBottom(out var crystalsBottom) ? MathF.Max(slots.Bottom, crystalsBottom) : slots.Bottom;
            var rowY = contentBottom + RowPadding;
            layout.ReserveBottomSpace((int)MathF.Ceiling(MathF.Max(RowHeight, rowY + RowHeight - YInWindow(addon, footer))));

            retainerLayout = layout;
            retainerLayoutGeneration = layout.LayoutGeneration;
            rowOffsetFromFooter = rowY - YInWindow(addon, footer);
            searchBar = new SearchBarNodes(addon, new Vector2(slots.Left, rowY), slots.Right - slots.Left, (AtkTextNode*)footer, ApplySearch);
            return true;
        }

        // The layout moves the footer when the crystals are shown or hidden; the row stays just above it.
        private void FollowFooter(AtkUnitBase* addon) {
            var footer = retainerLayout!.FooterAnchor;
            if (footer == null || searchBar is null) return;

            var rowY = YInWindow(addon, footer) + rowOffsetFromFooter;
            if (searchBar.Y != rowY) searchBar.Y = rowY;
        }

        // The layout has already undone the room it kept, so only the row itself goes.
        private void DetachFromRetainerLayout() {
            searchBar?.Dispose();
            searchBar = null;
            retainerLayout = null;
        }

        private readonly record struct SlotArea(float Left, float Right, float Bottom);

        // The edges of the window's visible slots, in the window's own coordinates.
        private bool TryGetSlotArea(AtkUnitBase* addon, out SlotArea area) {
            var (minX, maxX, maxY) = (float.MaxValue, float.MinValue, float.MinValue);
            window.ForEachSlot(addon, (slotNode, _) => {
                var position = AtkResNodeHelper.GetNodePosition(slotNode);
                var size = new Vector2(slotNode->Width, slotNode->Height) * AtkResNodeHelper.GetNodeScale(slotNode);
                minX = MathF.Min(minX, position.X);
                maxX = MathF.Max(maxX, position.X + size.X);
                maxY = MathF.Max(maxY, position.Y + size.Y);
            });

            var root = addon->RootNode;
            area = default;
            if (minX > maxX || root == null || root->ScaleX <= 0 || root->ScaleY <= 0) return false;

            area = new SlotArea(
                (minX - root->X) / root->ScaleX, (maxX - root->X) / root->ScaleX, (maxY - root->Y) / root->ScaleY);
            return true;
        }

        // The footer is what sits under the slots, give or take a row; frames and backgrounds, including those of a
        // lower grid in a two-row window, start further up and reach past the slots' bottom.
        private static (List<nint> Footer, List<nint> Frames) SplitAroundSlots(AtkUnitBase* addon, SlotArea slots) {
            var footer = new List<nint>();
            var frames = new List<nint>();
            Split(&addon->UldManager, addon->RootNode);

            var windowNode = addon->WindowNode;
            if (windowNode != null && windowNode->Component != null)
                Split(&windowNode->Component->UldManager, &windowNode->AtkResNode);

            return (footer, frames);

            void Split(AtkUldManager* uldManager, AtkResNode* parent) {
                for (var i = 0; i < uldManager->NodeListCount; i++) {
                    var node = uldManager->NodeList[i];
                    if (node == null || node->ParentNode != parent) continue;

                    var top = YInWindow(addon, node);
                    if (top + node->Height <= slots.Bottom) continue;

                    if (top >= slots.Bottom - RowHeight) footer.Add((nint)node);
                    else frames.Add((nint)node);
                }
            }
        }

        private static float YInWindow(AtkUnitBase* addon, AtkResNode* node) {
            var y = 0f;
            for (; node != null && node != addon->RootNode; node = node->ParentNode) y += node->Y;
            return y;
        }

        private static void Heighten(AtkResNode* node, int delta) => node->SetHeight((ushort)Math.Max(node->Height + delta, 0));

        private static AtkTextNode* FirstTextNode(List<nint> nodes) {
            foreach (var node in nodes)
                if (((AtkResNode*)node)->Type == NodeType.Text) return (AtkTextNode*)node;
            return null;
        }

        private void ApplySearch(string newText) {
            text = newText.Trim();
        }

        private ItemSearch? CurrentSearch() {
            if (text.Length == 0) return null;

            var config = getConfig();
            var settings = (text, config.UseRegex, config.SearchCategories);
            if (search?.Settings != settings) search = new ItemSearch(settings);
            return search;
        }

        // Greys out the shown slots that don't match and lights up the tabs holding matches.
        private void UpdateTints(AtkUnitBase* addon) {
            var currentSearch = CurrentSearch();
            nodesTintedThisFrame.Clear();
            slotsDimmedThisFrame.Clear();

            if (currentSearch is not null) {
                window.ForEachSlot(addon, (slotNode, item) => {
                    // Slots whose item can't be worked out are left alone rather than guessed at.
                    if (item == null || IsMatch(item, currentSearch)) return;
                    Dim(slotNode);
                });

                if (--framesUntilTabCheck <= 0) {
                    framesUntilTabCheck = FramesBetweenTabChecks;
                    FindTabsWithMatches(addon, currentSearch);
                }
                foreach (var tab in tabsWithMatches) Tint((AtkResNode*)tab, TabWithMatchesGlow);
            }
            else {
                tabsWithMatches.Clear();
                framesUntilTabCheck = 0;
            }

            // Nodes that are no longer tinted, or no longer shown, get their colour back.
            foreach (var (node, tinted) in tintedNodes) {
                if (nodesTintedThisFrame.Contains(node)) continue;
                RestoreColour((AtkResNode*)node, tinted);
                tintedNodes.Remove(node);
            }

            foreach (var (node, owner) in dimmedSlots) {
                if (slotsDimmedThisFrame.Contains(node)) continue;
                Undim((AtkResNode*)node, owner);
                dimmedSlots.Remove(node);
            }
        }

        // The game redraws a slot undimmed when its contents change, so this runs every frame.
        private void Dim(AtkResNode* slotNode) {
            var slot = slotNode->GetAsAtkComponentDragDrop();
            if (slot == null || setSlotDimmed == null || !HasIcon(slot)) return;

            var key = (nint)slotNode;
            if (!dimmedSlots.ContainsKey(key)) {
                // Already greyed out by the game, e.g. an item that can't be sold; that's left to the game to undo.
                if (IsDimmed(slot)) return;
                dimmedSlots[key] = OwnerOf(slotNode);
            }

            slotsDimmedThisFrame.Add(key);
            if (!IsDimmed(slot)) setSlotDimmed(slot, 1);
        }

        private static void Undim(AtkResNode* slotNode, NodeOwner owner) {
            if (!IsStillShown(slotNode, owner)) return;

            var slot = slotNode->GetAsAtkComponentDragDrop();
            if (slot != null && HasIcon(slot) && IsDimmed(slot)) setSlotDimmed(slot, 0);
        }

        private static bool HasIcon(AtkComponentDragDrop* slot) => slot->AtkComponentIcon != null && slot->AtkComponentIcon->OwnerNode != null;

        private static bool IsDimmed(AtkComponentDragDrop* slot) => slot->AtkComponentIcon->OwnerNode->Color.A == DimmedIconAlpha;

        private static bool IsMatch(InventoryItem* item, ItemSearch search) => !item->IsEmpty() && search.Matches(item->GetBaseItemId());

        private void FindTabsWithMatches(AtkUnitBase* addon, ItemSearch currentSearch) {
            tabsWithMatches.Clear();
            if (window.Tabs is null || Sorters == null) return;

            foreach (var tab in window.Tabs((nint)addon)) {
                var tabNode = (AtkResNode*)tab.TabNode;
                if (tabNode == null || !tabNode->IsVisible()) continue;

                for (var index = tab.FirstIndex; index < tab.FirstIndex + tab.Count; index++) {
                    var item = GetItemShownAt((ItemOrderModuleSorter*)tab.Sorter, index);
                    if (item == null || !IsMatch(item, currentSearch)) continue;

                    tabsWithMatches.Add(tab.TabNode);
                    break;
                }
            }
        }

        private void Tint(AtkResNode* node, (short Red, short Green, short Blue) tint) {
            var key = (nint)node;
            if (!tintedNodes.ContainsKey(key))
                tintedNodes[key] = new TintedNode(OwnerOf(node), node->AddRed, node->AddGreen, node->AddBlue);

            nodesTintedThisFrame.Add(key);
            node->AddRed = tint.Red;
            node->AddGreen = tint.Green;
            node->AddBlue = tint.Blue;
        }

        // A grid window can close before this one, and Larger Retainer Inventory View removes slots it added,
        // so a node is only written to while it's still one of its open window's nodes.
        private static bool IsStillShown(AtkResNode* node, NodeOwner owner) {
            if (owner.AddonName.Length == 0) return false;
            if (!TryGetAddonByName<AtkUnitBase>(owner.AddonName, out var addon) || (nint)addon != owner.Addon) return false;
            return IsNodeOf(addon, node);
        }

        private static void RestoreColour(AtkResNode* node, TintedNode tinted) {
            if (!IsStillShown(node, tinted.Owner)) return;

            node->AddRed = tinted.AddRed;
            node->AddGreen = tinted.AddGreen;
            node->AddBlue = tinted.AddBlue;
        }

        private static NodeOwner OwnerOf(AtkResNode* node) {
            var owner = FindOwningAddon(node);
            return new NodeOwner((nint)owner, owner == null ? string.Empty : owner->NameString);
        }

        private static bool IsNodeOf(AtkUnitBase* addon, AtkResNode* node) {
            for (var i = 0; i < addon->UldManager.NodeListCount; i++)
                if (addon->UldManager.NodeList[i] == node) return true;
            return false;
        }

        private static AtkUnitBase* FindOwningAddon(AtkResNode* node) {
            while (node->ParentNode != null) node = node->ParentNode;

            var units = AtkStage.Instance()->RaptureAtkUnitManager->AtkUnitManager.AllLoadedUnitsList;
            for (var i = 0; i < units.Count; i++) {
                var unit = units.Entries[i].Value;
                if (unit != null && unit->RootNode == node) return unit;
            }

            return null;
        }

        private void Remove(AtkUnitBase* addon) {
            foreach (var (node, tinted) in tintedNodes)
                RestoreColour((AtkResNode*)node, tinted);
            tintedNodes.Clear();
            foreach (var (node, owner) in dimmedSlots)
                Undim((AtkResNode*)node, owner);
            dimmedSlots.Clear();
            tabsWithMatches.Clear();

            searchBar?.Dispose();
            searchBar = null;
            text = string.Empty;
            search = null;

            if (retainerLayout is not null && addon != null && retainerLayout.HasLaidOut(addon) && retainerLayout.LayoutGeneration == retainerLayoutGeneration)
                retainerLayout.ReserveBottomSpace(0);
            retainerLayout = null;

            if (addon != null && (nint)addon == enlargedAddon) {
                foreach (var node in movedNodes) ((AtkResNode*)node)->SetYFloat(((AtkResNode*)node)->Y - rowShift);
                foreach (var node in heightenedNodes) Heighten((AtkResNode*)node, -rowShift);
                Heighten(addon->RootNode, -rowShift);
            }

            movedNodes.Clear();
            heightenedNodes.Clear();
            enlargedAddon = 0;
        }
    }
}
