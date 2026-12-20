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
        // Now set in Settings for every search box; kept to carry over what was set here.
        public bool UseRegex = false;
        public bool SearchCategories = false;
        public bool CopiedSearchOptionsToSettings = false;

        [FeatureConfigOption("Stronger dimming (fade items that don't match further)")]
        public bool StrongerDimming = false;
    }

    public override bool UseAutoConfig => true;


    // How each window's slots line up with the items in them. The grids show slots in the player's sort order,
    // which ItemOrderModule maps back to where the items are stored.
    private static readonly InventoryWindow[] Windows = [
        new("Inventory", addon => {
            if (!VisitLayout(addon, InventoryLayout, Sorters->InventorySorter))
                VisitGrid("InventoryGrid", Sorters->InventorySorter, ((AddonInventory*)addon)->TabIndex);
        }, Layout: () => InventoryLayout,
            Tabs: addon => InventoryTabs(addon, FirstInventoryTabNodeId, pagesPerTab: 1, tabCount: 4)),
        new("InventoryLarge", addon => {
            if (VisitLayout(addon, InventoryLayout, Sorters->InventorySorter)) return;
            var firstPage = ((AddonInventoryLarge*)addon)->TabIndex * 2;
            VisitGrid("InventoryGrid0", Sorters->InventorySorter, firstPage);
            VisitGrid("InventoryGrid1", Sorters->InventorySorter, firstPage + 1);
        }, Layout: () => InventoryLayout,
            Tabs: addon => InventoryTabs(addon, FirstLargeInventoryTabNodeId, pagesPerTab: 2, tabCount: 2)),
        new("InventoryExpansion", addon => {
            if (VisitLayout(addon, InventoryLayout, Sorters->InventorySorter)) return;
            for (var page = 0; page < 4; page++)
                VisitGrid($"InventoryGrid{page}E", Sorters->InventorySorter, page);
        }, Layout: () => InventoryLayout),
        new("InventoryRetainer", addon => {
            if (!VisitLayout(addon, RetainerLayout, Sorters->GetActiveRetainerSorter()))
                VisitGrid("RetainerGrid", Sorters->GetActiveRetainerSorter(), ((AddonInventoryRetainer*)addon)->TabIndex);
        }, Layout: () => RetainerLayout, Tabs: addon => RetainerTabs(addon, pagesPerTab: 1, tabCount: 5)),
        new("InventoryRetainerLarge", addon => {
            if (VisitLayout(addon, RetainerLayout, Sorters->GetActiveRetainerSorter())) return;
            for (var page = 0; page < 5; page++)
                VisitGrid($"RetainerGrid{page}", Sorters->GetActiveRetainerSorter(), page);
        }, Layout: () => RetainerLayout, Tabs: addon => RetainerTabs(addon, pagesPerTab: 2, tabCount: 3)),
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

    // The bag tabs; the small window's fifth tab is crystals.
    private const uint FirstInventoryTabNodeId = 8;
    private const uint FirstLargeInventoryTabNodeId = 7;
    // In the order of ItemOrderModule's armoury sorters, main hand first.
    private const uint FirstArmouryTabNodeId = 7;

    /// <summary>A window tab and the run of sorted slots it shows.</summary>
    private readonly record struct TabContents(nint TabNode, nint Sorter, int FirstIndex, int Count);

    private static TabContents TabOf(AtkComponentRadioButton* tab, ItemOrderModuleSorter* sorter, int firstIndex, int count)
        => new(tab == null ? 0 : (nint)tab->OwnerNode, (nint)sorter, firstIndex, count);

    // Bag tabs only. Larger Inventory View changes the page size.
    private static List<TabContents> InventoryTabs(nint addon, uint firstTabNodeId, int pagesPerTab, int tabCount) {
        var window = (AtkUnitBase*)addon;
        return PageTabs(InventoryLayout, window, InventoryPages, pagesPerTab, tabCount, Sorters->InventorySorter,
            tab => (nint)window->GetNodeById(firstTabNodeId + (uint)tab));
    }

    // Item tabs only; the normal window's sixth tab is crystals. Larger Retainer Inventory View changes the page size.
    private static List<TabContents> RetainerTabs(nint addon, int pagesPerTab, int tabCount) {
        var windowTabs = ((RetainerWindow*)addon)->Tabs;
        return PageTabs(RetainerLayout, (AtkUnitBase*)addon, RetainerPages, pagesPerTab, tabCount, Sorters->GetActiveRetainerSorter(),
            tab => windowTabs[tab] == null ? 0 : (nint)windowTabs[tab]->OwnerNode);
    }

    private static List<TabContents> PageTabs(IInventoryLayout? layout, AtkUnitBase* window, int nativePages, int pagesPerTab, int tabCount,
        ItemOrderModuleSorter* sorter, Func<int, nint> tabNode) {
        var (slotsPerPage, pageCount) = layout is not null && layout.HasLaidOut(window)
            ? (layout.SlotsPerPage, layout.PageCount)
            : (SlotsPerPage, nativePages);

        var tabs = new List<TabContents>();
        for (var tab = 0; tab < tabCount && tab * pagesPerTab < pageCount; tab++) {
            var pages = Math.Min(pagesPerTab, pageCount - tab * pagesPerTab);
            tabs.Add(new TabContents(tabNode(tab), (nint)sorter, tab * pagesPerTab * slotsPerPage, pages * slotsPerPage));
        }
        return tabs;
    }

    private const int SlotsPerPage = 35;
    private const int InventoryPages = 4;
    private const int RetainerPages = 5;

    private static IInventoryLayout? InventoryLayout => InventoryLargerPages.Instance;
    private static IInventoryLayout? RetainerLayout => RetainerLargerPages.Instance;

    private static ItemOrderModule* Sorters => ItemOrderModule.Instance();

    // Set while a window's slots are being walked, so the window definitions above can stay one-liners.
    private static SlotVisitor? currentVisitor;

    private delegate void SlotVisitor(AtkResNode* slotNode, InventoryItem* item);

    private readonly List<InventorySearchBar> searchBars = [];

    // The game's own greying out of items that can't be used here: a faded, desaturated icon.
    private const string SetSlotDimmedSig = "80 A1 ?? ?? ?? ?? ?? 0F B6 C2 C0 E0 04";
    private const byte DimmedIconAlpha = 64;
    // With "Stronger dimming" on, slots that don't match fade further than the game's own grey-out.
    private const byte StronglyDimmedIconAlpha = 20;
    private static delegate* unmanaged<AtkComponentDragDrop*, byte, void> setSlotDimmed;

    public override void Enable() {
        // These options moved to Settings; one turned on here before then stays on there.
        if (!Config.CopiedSearchOptionsToSettings) {
            PandorasBox.Config.SearchUseRegex |= Config.UseRegex;
            PandorasBox.Config.SearchCategoriesAndJobs |= Config.SearchCategories;
            PandorasBox.Config.Save();
            Config.CopiedSearchOptionsToSettings = true;
            SaveConfig();
        }

        if (Svc.SigScanner.TryScanText(SetSlotDimmedSig, out var address))
            setSlotDimmed = (delegate* unmanaged<AtkComponentDragDrop*, byte, void>)address;
        else
            Svc.Log.Warning($"[{Name}] Couldn't find the slot dimming function; items that don't match won't be greyed out.");

        foreach (var window in Windows)
            searchBars.Add(new InventorySearchBar(window, () => Config));
        base.Enable();
    }

    public override void DrawDebug() {
        var stage = AtkStage.Instance();
        var focus = stage->GetFocus();
        DebugTools.Value("Focused node", focus == null ? "none" : DescribeNode(focus));
        var collisions = stage->AtkCollisionManager;
        var hoveredAddon = collisions == null ? null : collisions->IntersectingAddon;
        var hoveredNode = collisions == null ? null : (AtkResNode*)collisions->IntersectingCollisionNode;
        DebugTools.Value("Under the mouse", hoveredAddon == null ? "no window" : $"{hoveredAddon->NameString}, {(hoveredNode == null ? "no collision node" : DescribeNode(hoveredNode))}");
        foreach (var searchBar in searchBars) searchBar.DrawDebug();
    }

    private static string DescribeNode(AtkResNode* node)
        => $"node {node->NodeId} ({node->Type}) at {node->ScreenX:0},{node->ScreenY:0} {node->Width}x{node->Height}{(node->IsVisible() ? "" : ", hidden")}";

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

    // Larger Inventory View and Larger Retainer Inventory View lay windows out with their own page size and extra slots.
    private static bool VisitLayout(nint addon, IInventoryLayout? layout, ItemOrderModuleSorter* sorter) {
        if (layout is null || !layout.HasLaidOut((AtkUnitBase*)addon)) return false;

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

    private sealed record InventoryWindow(string AddonName, Action<nint> VisitSlots, Func<IInventoryLayout?>? Layout = null, Func<nint, List<TabContents>>? Tabs = null) {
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
        private bool needsPlacing;
        private uint lastUpdatedFrame;
        // Set when another feature laid the window out; it then makes the room and moves the footer.
        private IInventoryLayout? layout;
        private int layoutGeneration;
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

        public void DrawDebug() {
            if (searchBar is null) return;
            DebugTools.Value(window.AddonName, $"box {DescribeNode(searchBar.BoxCollisionNode)}, {(layout is null ? "own layout" : $"layout generation {layoutGeneration}")}{(needsPlacing ? ", waiting to be placed" : "")}");
        }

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
            WatchLayout(null);
            controller.Dispose();
            Remove(TryGetAddonByName<AtkUnitBase>(window.AddonName, out var addon) ? addon : null);
        }

        private void Update(AtkUnitBase* addon) {
            // Closing the window often only hides it, so the row is made again each time it's shown. If the window
            // isn't updated while hidden, a skipped frame shows it was, and the game has already put its size back.
            var frame = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance()->FrameCounter;
            var framesSinceUpdate = frame - lastUpdatedFrame;
            var wasHidden = framesSinceUpdate > 1;
            lastUpdatedFrame = frame;
            if (!addon->IsVisible) {
                if (searchBar is not null) Remove(addon);
                return;
            }
            if (wasHidden && searchBar is not null) {
                Svc.Log.Debug($"[Inventory Search Bar] {window.AddonName}: the window wasn't updated for {framesSinceUpdate} frames, so the row is made again.");
                Forget(addon, restoreWindow: false);
            }

            WatchLayout(window.Layout?.Invoke());

            // Laying the window out again gives back the room it kept for the row, so the row is placed again; the
            // same row is kept, so what's typed and the box's focus stay.
            if (layout is not null && (!layout.HasLaidOut(addon) || layout.LayoutGeneration != layoutGeneration)) {
                Svc.Log.Debug($"[Inventory Search Bar] {window.AddonName}: the layout changed (laid out: {layout.HasLaidOut(addon)}, generation {layoutGeneration} -> {layout.LayoutGeneration}).");
                layout = null;
                needsPlacing = searchBar is not null;
            }

            // The grids are separate windows that open after this one, so this waits until their slots are laid out.
            if ((searchBar is null || needsPlacing) && !TryAttach(addon)) return;

            if (layout is not null) FollowFooter(addon);
            UpdateTints(addon);
        }

        private bool TryAttach(AtkUnitBase* addon) {
            if (window.Layout?.Invoke() is { } windowLayout && windowLayout.WillLayOut(addon))
                return windowLayout.HasLaidOut(addon) && TryAttachToLayout(addon, windowLayout);

            // The layout was turned off; the row is added the window's own way instead.
            if (searchBar is null || layout is not null || needsPlacing) {
                var reason = window.Layout?.Invoke() is { } skipped ? $"the layout won't lay it out (laid out: {skipped.HasLaidOut(addon)}, generation {skipped.LayoutGeneration})" : "there's no layout";
                Svc.Log.Debug($"[Inventory Search Bar] {window.AddonName}: using the window's own layout, as {reason}.");
            }
            DetachFromLayout();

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
            if (text.Length > 0) searchBar.Text = text;
            return true;
        }

        private bool TryAttachToLayout(AtkUnitBase* addon, IInventoryLayout windowLayout) {
            var footer = windowLayout.FooterAnchor;
            if (footer == null) return CantPlace(windowLayout, "the layout has no footer to keep above");

            // Right after a tab change the game hasn't shown the tab's slots yet, so the layout's own edges come first.
            SlotArea slots;
            if (windowLayout.TryGetSlotArea(out var left, out var right, out var bottom)) slots = new SlotArea(left, right, bottom);
            else if (!TryGetSlotArea(addon, out slots)) return CantPlace(windowLayout, "no slots were found");

            var contentBottom = windowLayout.TryGetExtraContentBottom(out var extraBottom) ? MathF.Max(slots.Bottom, extraBottom) : slots.Bottom;
            var rowY = contentBottom + RowPadding;
            windowLayout.ReserveBottomSpace((int)MathF.Ceiling(MathF.Max(RowHeight, rowY + RowHeight - YInWindow(addon, footer))));

            layout = windowLayout;
            layoutGeneration = windowLayout.LayoutGeneration;
            rowOffsetFromFooter = rowY - YInWindow(addon, footer);
            needsPlacing = false;
            Svc.Log.Debug($"[Inventory Search Bar] {window.AddonName}: placed at {slots.Left:0},{rowY:0}, {slots.Right - slots.Left:0} wide, for layout generation {layoutGeneration}.");
            if (searchBar is not null) {
                searchBar.Place(new Vector2(slots.Left, rowY), slots.Right - slots.Left);
                return true;
            }
            searchBar = new SearchBarNodes(addon, new Vector2(slots.Left, rowY), slots.Right - slots.Left, (AtkTextNode*)footer, ApplySearch);
            if (text.Length > 0) searchBar.Text = text;
            return true;
        }

        private IInventoryLayout? watchedLayout;

        private void WatchLayout(IInventoryLayout? current) {
            if (current == watchedLayout) return;
            if (watchedLayout is not null) watchedLayout.LayingOut -= OnLayingOut;
            watchedLayout = current;
            if (current is not null) current.LayingOut += OnLayingOut;
        }

        // A window given room the row's own way, e.g. while it had the game's size, gives it back before it's laid
        // out, or the layout would take the room as the window's own. The row is kept and placed in the layout.
        private void OnLayingOut(nint addon) {
            if (addon != enlargedAddon) return;
            UndoOwnRoom((AtkUnitBase*)addon);
            needsPlacing = searchBar is not null;
        }

        private void UndoOwnRoom(AtkUnitBase* addon) {
            foreach (var node in movedNodes) ((AtkResNode*)node)->SetYFloat(((AtkResNode*)node)->Y - rowShift);
            foreach (var node in heightenedNodes) Heighten((AtkResNode*)node, -rowShift);
            Heighten(addon->RootNode, -rowShift);
            movedNodes.Clear();
            heightenedNodes.Clear();
            enlargedAddon = 0;
        }

        private int lastUnplacedGeneration = -1;

        private bool CantPlace(IInventoryLayout windowLayout, string reason) {
            if (windowLayout.LayoutGeneration != lastUnplacedGeneration)
                Svc.Log.Debug($"[Inventory Search Bar] {window.AddonName}: can't place the row yet for layout generation {windowLayout.LayoutGeneration}: {reason}.");
            lastUnplacedGeneration = windowLayout.LayoutGeneration;
            return false;
        }

        // The layout moves the footer when the crystals are shown or hidden; the row stays just above it.
        private void FollowFooter(AtkUnitBase* addon) {
            var footer = layout!.FooterAnchor;
            if (footer == null || searchBar is null) return;

            var rowY = YInWindow(addon, footer) + rowOffsetFromFooter;
            if (searchBar.Y != rowY) searchBar.Y = rowY;
        }

        // The layout has already undone the room it kept, so only the row itself goes.
        private void DetachFromLayout() {
            searchBar?.Dispose();
            searchBar = null;
            layout = null;
            needsPlacing = false;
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

            var settings = (text, PandorasBox.Config.SearchUseRegex, PandorasBox.Config.SearchCategoriesAndJobs);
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
            slot->AtkComponentIcon->OwnerNode->Color.A = getConfig().StrongerDimming ? StronglyDimmedIconAlpha : DimmedIconAlpha;
        }

        private static void Undim(AtkResNode* slotNode, NodeOwner owner) {
            if (!IsStillShown(slotNode, owner)) return;

            var slot = slotNode->GetAsAtkComponentDragDrop();
            if (slot != null && HasIcon(slot) && IsDimmed(slot)) setSlotDimmed(slot, 0);
        }

        private static bool HasIcon(AtkComponentDragDrop* slot) => slot->AtkComponentIcon != null && slot->AtkComponentIcon->OwnerNode != null;

        private static bool IsDimmed(AtkComponentDragDrop* slot) => slot->AtkComponentIcon->OwnerNode->Color.A is DimmedIconAlpha or StronglyDimmedIconAlpha;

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

        private void Remove(AtkUnitBase* addon) => Forget(addon, restoreWindow: true);

        private void Forget(AtkUnitBase* addon, bool restoreWindow) {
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

            if (layout is not null && addon != null && layout.HasLaidOut(addon) && layout.LayoutGeneration == layoutGeneration)
                layout.ReserveBottomSpace(0);
            layout = null;

            if (restoreWindow && addon != null && (nint)addon == enlargedAddon) UndoOwnRoom(addon);

            movedNodes.Clear();
            heightenedNodes.Clear();
            enlargedAddon = 0;
        }
    }
}
