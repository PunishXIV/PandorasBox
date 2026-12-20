using Dalamud.Bindings.ImGui;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Core.Enums;
using KamiToolKit.UI.Nodes.Components;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using PandorasBox.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using ChildAddonInfo = FFXIVClientStructs.FFXIV.Component.GUI.AtkAddonControl.ChildAddonInfo;
using CrystalSide = PandorasBox.Features.UI.RetainerLargerPages.CrystalSide;
using GameInventoryType = FFXIVClientStructs.FFXIV.Client.Game.InventoryType;

namespace PandorasBox.Features.UI;

// The player's 140 slots as inventories of 35-140 slots in 5-20 columns, in the normal, large and expanded
// inventory windows alike. The grids read every slot from one 140-entry array and handle clicks and drags as
// (grid page, slot), so each shown slot is drawn and handled by the game as the native slot with the same sorter
// index. Extra slots are KamiToolKit drag-drop nodes wired to the grid like the native ones.
public unsafe class InventoryLargerPages : Feature<InventoryLargerPages.Configs>, IInventoryLayout {
    public class Configs : FeatureConfig {
        public int SlotsPerInventory = NativeSlotsPerPage;
        public int Columns = 7;
        public int CrystalInventory = 4;
        public CrystalSide CrystalPosition = CrystalSide.Right;
        public bool CombineKeyItems;
        public bool CrystalsWithKeyItems;
        public bool LockSize;
    }

    public override string Name => "Larger Inventory View";

    public override string Description => "Lays out your 140 inventory slots in as many columns as you like, and optionally in fewer, larger inventories, in the normal, large and expanded inventory windows.";

    public override FeatureType FeatureType => FeatureType.UI;

    private enum WindowKind { Normal, Large, Expanded }

    private sealed record WindowSpec(WindowKind Kind, string AddonName, int GridCount, uint[] BagTabNodeIds, uint[] OtherTabNodeIds, int CrystalOnlyTab) {
        public bool HasKeyItems => Kind != WindowKind.Normal;
        public bool HasCrystalsOnKeyItemTab => Kind == WindowKind.Expanded;
    }

    // The normal window's fifth tab is crystals; the large window's third and fourth are key items and crystals; the
    // expanded window's second is key items and crystals.
    private static readonly WindowSpec[] Windows = [
        new(WindowKind.Normal, "Inventory", GridCount: 1, BagTabNodeIds: [8, 9, 10, 11], OtherTabNodeIds: [12], CrystalOnlyTab: 4),
        new(WindowKind.Large, "InventoryLarge", GridCount: 2, BagTabNodeIds: [7, 8], OtherTabNodeIds: [9, 10], CrystalOnlyTab: -1),
        new(WindowKind.Expanded, "InventoryExpansion", GridCount: 4, BagTabNodeIds: [7], OtherTabNodeIds: [8], CrystalOnlyTab: -1),
    ];

    private static readonly (CrystalSide Side, string Label)[] SideChoices = [
        (CrystalSide.Above, "Above"),
        (CrystalSide.Below, "Below"),
        (CrystalSide.Left, "Left"),
        (CrystalSide.Right, "Right"),
    ];

    private const int CrystalGap = 8;

    private const int NativeSlotsPerPage = 35;
    private const int NativeColumns = 5;
    private const int NativeRows = NativeSlotsPerPage / NativeColumns;
    private const int TotalSlots = 140;
    private const int MaxColumns = 20;
    private const int FirstInventoryUiContainer = 48;

    private const int NumberArrayInventory = 8;
    private const int StringArrayInventory = 7;
    private const int IntsPerItemEntry = 6;

    // Grid modes in which the game also dims items that are part of a glamour.
    private static readonly HashSet<int> ModesDimmingGlamourItems = [1, 2, 3, 5, .. Enumerable.Range(8, 21), 30, 31, 32, 33, 34];

    private static int PagesFor(int slotsPerPage) => (TotalSlots + slotsPerPage - 1) / slotsPerPage;
    private static int RowsFor(int slots, int columns) => (slots + columns - 1) / columns;

    // A grid shows every gridCount-th inventory, so only one holding the short last inventory alone is smaller.
    private static int RowsInGrid(int gridIndex, int gridCount, int slots, int columns)
        => SlotsInGrid(gridIndex, gridCount, slots) is var most && most == 0 ? 0 : RowsFor(most, columns);

    private static int ColumnsInGrid(int gridIndex, int gridCount, int slots, int columns)
        => Math.Min(columns, SlotsInGrid(gridIndex, gridCount, slots));

    private static int SlotsInGrid(int gridIndex, int gridCount, int slots) {
        var most = 0;
        for (var page = gridIndex; page < PagesFor(slots); page += gridCount)
            most = Math.Max(most, Math.Min(slots, TotalSlots - page * slots));
        return most;
    }

    private float SlotsWidth(int columnCount) => (columnCount - 1) * slotColumnPitch + slotSize.X;

    private (int Slots, int Columns) Clamped()
        => (Math.Clamp(Config.SlotsPerInventory, NativeSlotsPerPage, TotalSlots), Math.Clamp(Config.Columns, NativeColumns, MaxColumns));

    protected override DrawConfigDelegate DrawConfigTree => (ref bool hasChanged) => {
        var (slots, columns) = Clamped();

        // Applied on release, not on every step of a drag.
        ImGui.PushItemWidth(300);
        if (ImGui.SliderInt("Columns", ref columns, NativeColumns, MaxColumns)) Config.Columns = columns;
        if (ImGui.IsItemDeactivatedAfterEdit()) hasChanged = true;
        if (ImGui.SliderInt("Slots per inventory", ref slots, NativeSlotsPerPage, TotalSlots)) Config.SlotsPerInventory = slots;
        if (ImGui.IsItemDeactivatedAfterEdit()) hasChanged = true;
        ImGui.PopItemWidth();

        ImGui.TextUnformatted(DescribeLayout(slots, columns));
        if (Widgets.ToggleSwitchLabeled("Keep the crystals beside the key items, on their tab (expanded window, key items not under the bags)", ref Config.CrystalsWithKeyItems, wrap: true))
            hasChanged = true;
        DrawCrystalChoices(Config, PagesFor(slots), ref hasChanged);
        if (Widgets.ToggleSwitchLabeled("Show key items under the bags, without their own tab (large and expanded windows)", ref Config.CombineKeyItems, wrap: true))
            hasChanged = true;
        if (Widgets.ToggleSwitchLabeled("Lock the window size (no resizing by dragging its corner; also from right-clicking the window)", ref Config.LockSize, wrap: true))
            hasChanged = true;
    };

    private static void DrawCrystalChoices(Configs layout, int pages, ref bool hasChanged) {
        ImGui.TextUnformatted("Crystals next to inventory");
        var chosenInventory = Math.Clamp(layout.CrystalInventory, 1, pages);
        for (var inventory = 1; inventory <= pages; inventory++) {
            ImGui.SameLine();
            if (Widgets.Chip($"###CrystalInventory{inventory}", $"{inventory}", chosenInventory == inventory)) {
                layout.CrystalInventory = inventory;
                hasChanged = true;
            }
        }

        ImGui.TextUnformatted("On its");
        foreach (var (side, label) in SideChoices) {
            ImGui.SameLine();
            if (Widgets.Chip($"###CrystalSide{side}", label, layout.CrystalPosition == side)) {
                layout.CrystalPosition = side;
                hasChanged = true;
            }
        }
    }

    private static string DescribeLayout(int slots, int columns) {
        var pages = PagesFor(slots);
        var lastPageSlots = TotalSlots - (pages - 1) * slots;
        var shape = pages == 1 ? $"1 inventory of {slots}"
            : lastPageSlots == slots ? $"{pages} inventories of {slots}"
            : $"{pages} inventories: {pages - 1} of {slots} and 1 of {lastPageSlots}";
        return $"{shape}, {RowsFor(slots, columns)} rows of {columns}";
    }

    protected override void ConfigChanged() {
        base.ConfigChanged();
        // Laid out again on the next frame.
        if (Active) Unpatch(restoreLayout: true);
        lastFailedWindow = 0;
    }

    private delegate void GridRequestedUpdateDelegate(AddonInventoryGrid* grid, NumberArrayData** numbers, StringArrayData** strings);
    private const string GridRequestedUpdateSig = "48 89 4C 24 ?? 56 57 48 83 EC 78 49 8B 40 ?? 48 8B F1 48 8B 7A ??";

    private delegate void GridReceiveEventDelegate(AddonInventoryGrid* grid, AtkEventType type, int param, AtkEvent* atkEvent, AtkEventData* data);
    private const string GridReceiveEventSig = "4C 8B DC 55 57 41 54 41 55 41 57 49 8D 6B ?? 48 81 EC C0 00 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 45";

    private const string SetSlotDimmedSig = "80 A1 ?? ?? ?? ?? ?? 0F B6 C2 C0 E0 04";
    private delegate* unmanaged<AtkComponentDragDrop*, byte, void> setSlotDimmed;

    private const string ShowChildSig = "48 89 5C 24 ?? 48 89 7C 24 ?? 41 54 41 56 41 57 48 83 EC 20 48 8B 79";
    private delegate* unmanaged<AtkAddonControl*, int, byte, byte, void> showChild;

    private Hook<GridRequestedUpdateDelegate>? gridUpdateHook;
    private Hook<GridReceiveEventDelegate>? gridEventHook;
    private Hook<AddonInventory.Delegates.SetTab>? setTabHook;
    private Hook<AddonInventoryLarge.Delegates.SetTab>? setTabLargeHook;

    // The grid passes these on as (container, slot), so they're remapped to the slot that was used.
    private static readonly AtkEventType[] RemappedSlotEvents = [AtkEventType.DragDropBegin, AtkEventType.DragDropInsert, AtkEventType.DragDropClick];
    private static readonly AtkEventType[] SlotEvents = [AtkEventType.DragDropInsert, AtkEventType.DragDropClick, AtkEventType.DragDropBegin];
    private static readonly AtkEventType[] KamiSlotEvents = [AtkEventType.DragDropBegin, AtkEventType.DragDropInsert, AtkEventType.DragDropDiscard, AtkEventType.DragDropClick];

    private static readonly string[] WindowNames = Windows.Select(spec => spec.AddonName).ToArray();

    private static readonly string[] WatchedAddons = [
        "Inventory", "InventoryLarge", "InventoryExpansion",
        "InventoryGrid", "InventoryGrid0", "InventoryGrid1", "InventoryGrid0E", "InventoryGrid1E", "InventoryGrid2E", "InventoryGrid3E",
        "InventoryEventGrid0", "InventoryEventGrid1", "InventoryEventGrid2", "InventoryEventGrid0E", "InventoryEventGrid1E", "InventoryEventGrid2E",
    ];

    private sealed class PatchedGrid {
        public nint Grid;
        public nint Entry;
        public int Index;
        public readonly nint[] NativeSlots = new nint[NativeSlotsPerPage];
        public readonly List<DragDropNode> Nodes = [];
        public bool Wired;
        // Set while an event is passed on as another page's slot; the page shown stays this one.
        public int PageDuringEvent = -1;

        public AddonInventoryGrid* Addon => (AddonInventoryGrid*)Grid;

        public int ShownPage => PageDuringEvent >= 0 ? PageDuringEvent : ((InventoryGrid*)Grid)->Page;

        public AtkComponentDragDrop* SlotAt(int pageSlot)
            => pageSlot < NativeSlotsPerPage ? (AtkComponentDragDrop*)NativeSlots[pageSlot]
                : pageSlot - NativeSlotsPerPage < Nodes.Count ? Nodes[pageSlot - NativeSlotsPerPage].Component : null;
    }

    private WindowSpec? patchedSpec;
    private AtkUnitBase* patchedWindow;
    private int slotsPerPage = NativeSlotsPerPage;
    private int columns = NativeColumns;
    private int pageCount = TotalSlots / NativeSlotsPerPage;
    private int rows = NativeRows;
    private int gridsInUse;
    private float slotRowPitch;
    private float slotColumnPitch;
    private int extraWidth;
    private int extraHeight;
    private int lastTab = -1;

    private readonly List<PatchedGrid> grids = [];
    private readonly List<(nint Node, float X, float Y, ushort Width, ushort Height, bool Visible)> savedNodes = [];
    private readonly List<(nint Entry, short X, short Y)> savedEntries = [];
    private readonly HashSet<nint> hiddenByLayout = [];
    // Grids the layout hid while another tab was open; shown again once their own tab is, as the game won't.
    private readonly List<(nint Grid, int Index, nint Window, WindowSpec Spec)> gridsToShowOnTheirTab = [];
    private nint lastFailedWindow;
    private string lastPatchError = "";
    private int framesWithoutGrids;
    private const int FramesBeforeGridWarning = 120;

    // Where each used grid was laid out, by its column and row among the grids.
    private readonly List<(nint Entry, int Column, int Row, float X, float Y)> gridCells = [];
    private Vector2 slotOffset;
    private Vector2 slotSize;

    // The crystals are a window of their own, shown with the chosen inventory instead of on their tab.
    private sealed record CrystalPlan(int Tab, Vector2 Position, Vector2[] GridShifts, int ExtraWidth, int ExtraHeight, float ContentBottom, (float Left, float Right, float Bottom) SlotArea);

    private ChildAddonInfo* crystalEntry;
    private CrystalPlan? crystalPlan;
    private bool crystalsShown;
    private (int Width, int Height) appliedExtraSize;
    private bool crystalsHiddenByLayout;
    private AtkResNode* footerAnchor;
    private readonly List<nint> footerContent = [];
    private float footerShownTop;
    private (float Left, float Right, float Bottom) bagSlotArea;

    // Key items are grids of their own, shown on their own tab in the bags' place; they take the same columns.
    private sealed class KeyItemGrid {
        public nint Entry;
        public nint Grid;
        public readonly List<(nint Node, Vector2 Position)> Slots = [];
        // Up to the last key item, when shown with the bags; -1 until the grid is set up.
        public int ShownSlots = -1;
        public Vector2 Origin;
        public Vector2 SlotSize;
    }

    private readonly List<KeyItemGrid> keyItemGrids = [];
    private bool combinedKeyItems;
    private List<float> keyItemColumnsX = [];
    private float combinedKeyItemsBottom;

    // Recorded so the footer can be moved again by any amount.
    private readonly List<(nint Node, bool Stretch)> bottomOps = [];
    private readonly List<(nint Node, bool Stretch)> rightOps = [];
    private bool recordingBottom;
    private int reservedBottomSpace;

    private bool Active => patchedWindow != null;

    // The game passes an empty string, not null, as a tooltip's item name when it has none.
    private static readonly nint EmptyString = AllocEmptyString();

    private static nint AllocEmptyString() {
        var emptyString = Marshal.AllocHGlobal(1);
        *(byte*)emptyString = 0;
        return emptyString;
    }

    internal static InventoryLargerPages? Instance { get; private set; }

    public override void Enable() {
        try {
            setSlotDimmed = (delegate* unmanaged<AtkComponentDragDrop*, byte, void>)Svc.SigScanner.ScanText(SetSlotDimmedSig);
            showChild = (delegate* unmanaged<AtkAddonControl*, int, byte, byte, void>)Svc.SigScanner.ScanText(ShowChildSig);
            gridUpdateHook ??= GameHooks.FromSignature<GridRequestedUpdateDelegate>(GridRequestedUpdateSig, GridRequestedUpdateDetour);
            gridEventHook ??= GameHooks.FromSignature<GridReceiveEventDelegate>(GridReceiveEventSig, GridReceiveEventDetour);
            setTabHook ??= GameHooks.FromAddress<AddonInventory.Delegates.SetTab>(AddonInventory.MemberFunctionPointers.SetTab, SetTabDetour);
            setTabLargeHook ??= GameHooks.FromAddress<AddonInventoryLarge.Delegates.SetTab>(AddonInventoryLarge.MemberFunctionPointers.SetTab, SetTabLargeDetour);
        }
        catch (Exception ex) {
            Svc.Log.Error(ex, $"[{Name}] Couldn't find the game functions this needs; it may need updating for this patch.");
            FeatureDisabled = true;
            DisabledReason = "Game functions not found for this patch.";
            return;
        }

        Instance = this;
        Svc.ContextMenu.OnMenuOpened += AddSizeLockToMenu;
        gridUpdateHook.Enable();
        gridEventHook.Enable();
        setTabHook.Enable();
        setTabLargeHook.Enable();

        Svc.Framework.Update += OnUpdate;
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, WatchedAddons, OnPreFinalize);
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostRequestedUpdate, WindowNames, OnWindowRequestedUpdate);
        base.Enable();
    }

    public override void Disable() {
        if (Instance == this) Instance = null;
        RemoveResizeCorner();
        Svc.ContextMenu.OnMenuOpened -= AddSizeLockToMenu;
        Svc.Framework.Update -= OnUpdate;
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreFinalize, WatchedAddons, OnPreFinalize);
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostRequestedUpdate, WindowNames, OnWindowRequestedUpdate);
        Unpatch(restoreLayout: true);
        gridUpdateHook?.Disable();
        gridEventHook?.Disable();
        setTabHook?.Disable();
        setTabLargeHook?.Disable();
        base.Disable();
    }

    public override void Dispose() {
        gridUpdateHook?.Dispose();
        gridEventHook?.Dispose();
        setTabHook?.Dispose();
        setTabLargeHook?.Dispose();
        base.Dispose();
    }

    #region Finding and patching the window

    private void OnUpdate(IFramework framework) {
        UpdateResizeCorner();
        ShowGridsOnTheirTab();

        // Laid out again in the same frame, so a resize doesn't flash the game's own layout.
        if (relayoutRequested) {
            relayoutRequested = false;
            if (Active) Unpatch(restoreLayout: true, keepSlotNodes: true);
        }

        // Closing the window often only hides it, and showing it again puts back the game's size and click area,
        // so it's laid out afresh each time it's shown.
        if (Active && !patchedWindow->IsVisible) {
            Unpatch(restoreLayout: true);
            return;
        }

        if (Active) {
            KeepWindowOnScreen();
            HideUnusedGrids();
            LayOutKeyItemSlots();
            FollowTab();
            KeepCrystalsOnTheirTab();
            if (combinedKeyItems) ShowCombinedKeyItems();
            ShowSlotCount(patchedWindow, patchedSpec);
            RelayOutIfFooterLineShows();
            return;
        }

        foreach (var spec in Windows)
            if (TryFindWindow(spec)) return;
        DisposeSpareSlotNodes();
    }

    #region Resizing by dragging the window's corner

    private WindowResizeCorner? resizeCorner;
    private nint resizeCornerWindow;
    private (int Columns, int Slots) resizeStart;

    // What the window was laid out from, so the size of another layout can be worked out without applying it.
    private sealed record LayoutGeometry(
        nint Window, WindowSpec Spec, List<(short X, short Y)> NativeGridPositions, List<short> AllX, List<short> AllY,
        float GridsTop, (float Top, float Bottom, float Left, float Right)? CrystalBounds);

    private LayoutGeometry? geometry;
    private (float Top, float Bottom, float Left, float Right)? crystalBounds;
    private const float NativeSlotPitch = 46f;

    private void UpdateResizeCorner() {
        AtkUnitBase* shown = null;
        foreach (var spec in Windows) {
            var window = (AtkUnitBase*)Svc.GameGui.GetAddonByName(spec.AddonName).Address;
            if (window == null || !window->IsReady || !window->IsVisible || window->RootNode == null) continue;
            shown = window;
            break;
        }

        if ((nint)shown != resizeCornerWindow) {
            RemoveResizeCorner();
            if (shown == null) return;
            resizeCornerWindow = (nint)shown;
        }
        if (shown == null) return;

        if (Config.LockSize) {
            resizeCorner?.Dispose();
            resizeCorner = null;
            return;
        }
        resizeCorner ??= new WindowResizeCorner(shown, BeginResize, Resize, EndResize);
        resizeCorner.FollowWindowCorner(shown);
    }

    private void RemoveResizeCorner() {
        resizeCorner?.Dispose();
        resizeCorner = null;
        resizeCornerWindow = 0;
    }

    #region Locking the size from the window's context menu

    // The game's own window menu, from right-clicking the title bar, is told apart from item and other menus the
    // way Simple Tweaks' window lock does it: no object target, and the window manager's handler behind it.
    private const ulong NoTargetObjectId = 0xE0000000;

    private void AddSizeLockToMenu(IMenuOpenedArgs args) {
        if (args is not { MenuType: ContextMenuType.Default, Target: MenuTargetDefault { TargetObjectId: NoTargetObjectId } }) return;
        if (!Windows.Any(spec => spec.AddonName == args.AddonName)) return;
        var windowMenuHandler = (nint)(&RaptureAtkUnitManager.Instance()->WindowContextMenuHandler);
        if (args.EventInterfaces.All(eventInterface => eventInterface != windowMenuHandler)) return;

        var item = new MenuItem {
            Prefix = Dalamud.Game.Text.SeIconChar.BoxedLetterP,
            Name = Config.LockSize ? "Unlock Window Size" : "Lock Window Size",
        };
        item.OnClicked += _ => {
            Config.LockSize = !Config.LockSize;
            SaveConfig();
        };
        args.AddMenuItem(item);
    }

    #endregion

    private void BeginResize() {
        var (slots, columns) = Clamped();
        resizeStart = (columns, slots);
        var root = ((AtkUnitBase*)resizeCornerWindow)->RootNode;
        resizeStartSize = root == null ? Vector2.Zero : new Vector2(root->Width, root->Height);
    }

    private Vector2 resizeStartSize;
    private bool relayoutRequested;

    // The layout whose window would end nearest the mouse is used, so the corner follows the mouse.
    private void Resize(Vector2 mouseDelta) {
        var window = (AtkUnitBase*)resizeCornerWindow;
        if (window == null || window->RootNode == null) return;
        var scale = window->Scale > 0 ? window->Scale : 1f;
        var wantedSize = resizeStartSize + mouseDelta / scale;

        // Sizes are worked out from where the drag began, not from the layout just applied, so they don't shift
        // under the mouse. The current layout is listed first, so another of the same size doesn't replace it.
        var current = Clamped();
        var currentDistance = Vector2.Distance(resizeStartSize + PredictedGrowth(window, current.Slots, current.Columns), wantedSize);
        var (bestSlots, bestColumns, bestDistance) = (current.Slots, current.Columns, currentDistance);
        foreach (var (slots, columnCount) in ResizeChoices()) {
            var distance = Vector2.Distance(resizeStartSize + PredictedGrowth(window, slots, columnCount), wantedSize);
            if (distance < bestDistance - 0.5f) (bestSlots, bestColumns, bestDistance) = (slots, columnCount, distance);
        }

        // Layouts of nearly the same size can be arranged quite differently, so it only changes for a clearly closer one.
        if (bestDistance > currentDistance - SwitchMargin) (bestSlots, bestColumns) = current;
        resizeCorner?.ShowSizeLabel($"{bestColumns} columns, {bestSlots} slots each");
        if ((bestSlots, bestColumns) == current) return;
        Config.SlotsPerInventory = bestSlots;
        Config.Columns = bestColumns;
        relayoutRequested = true;
        lastFailedWindow = 0;
    }

    // The current layout, and whole rows of each column count.
    private IEnumerable<(int Slots, int Columns)> ResizeChoices() {
        var current = Clamped();
        var seen = new HashSet<(int, int)> { current };
        yield return current;
        for (var columnCount = NativeColumns; columnCount <= MaxColumns; columnCount++)
            for (var rowCount = 1; rowCount <= RowsFor(TotalSlots, columnCount); rowCount++) {
                var choice = (Math.Clamp(rowCount * columnCount, NativeSlotsPerPage, TotalSlots), columnCount);
                if (seen.Add(choice)) yield return choice;
            }
    }

    private float SwitchMargin => (slotColumnPitch > 0 ? slotColumnPitch : NativeSlotPitch) / 2f;

    // In the window's own units, from the layout the drag began with.
    private Vector2 PredictedGrowth(AtkUnitBase* window, int slots, int columnCount) {
        if (geometry != null && geometry.Window == (nint)window)
            return ContentExtent(window, slots, columnCount) - ContentExtent(window, resizeStart.Slots, resizeStart.Columns);
        var columnPitch = slotColumnPitch > 0 ? slotColumnPitch : NativeSlotPitch;
        var rowPitch = slotRowPitch > 0 ? slotRowPitch : NativeSlotPitch;
        return new Vector2((columnCount - resizeStart.Columns) * columnPitch, (RowsFor(slots, columnCount) - RowsFor(resizeStart.Slots, resizeStart.Columns)) * rowPitch);
    }

    // The right and bottom edges of the slots and crystals a layout would have, worked out the way Patch and
    // PlanCrystals place them; everything else in the window keeps its distance from these edges.
    private Vector2 ContentExtent(AtkUnitBase* window, int slots, int columnCount) {
        var (_, spec, nativePositions, allX, allY, gridsTop, crystalBounds) = geometry!;
        var rowCount = RowsFor(slots, columnCount);
        var pages = PagesFor(slots);
        var used = Math.Min(spec.GridCount, pages);
        var widening = slotColumnPitch * (columnCount - NativeColumns);
        var heightening = slotRowPitch * (rowCount - NativeRows);
        var gridStepX = allX.Count > 1 ? allX[1] - allX[0] : 0;
        var gridStepY = allY.Count > 1 ? allY[1] - allY[0] : 0;
        var cells = nativePositions.Take(used).Select((position, gridIndex) => {
            var (column, row) = (allX.IndexOf(position.X), allY.IndexOf(position.Y));
            var top = gridsTop + row * (gridStepY + heightening) + slotOffset.Y;
            var left = allX[0] + column * (gridStepX + widening) + slotOffset.X;
            return (Column: column, Row: row,
                Left: left,
                Right: left + SlotsWidth(ColumnsInGrid(gridIndex, spec.GridCount, slots, columnCount)),
                Top: top,
                Bottom: top + (RowsInGrid(gridIndex, spec.GridCount, slots, columnCount) - 1) * slotRowPitch + slotSize.Y);
        }).ToList();
        var right = cells.Max(cell => cell.Right);
        var bottom = cells.Max(cell => cell.Bottom);

        var anchorPage = Math.Clamp(Config.CrystalInventory, 1, pages) - 1;
        var crystalTab = spec.Kind == WindowKind.Expanded ? 0 : anchorPage / spec.GridCount;
        if (crystalBounds is not var (top, contentBottom, left, contentRight) || anchorPage % spec.GridCount >= cells.Count || crystalTab != CurrentTab(window))
            return new Vector2(right, bottom);

        var anchor = cells[anchorPage % spec.GridCount];
        var crystalsWidth = CrystalGap + contentRight - left;
        var crystalsHeight = contentBottom - top;
        var anchorRows = RowsFor(Math.Min(slots, TotalSlots - anchorPage * slots), columnCount);
        var anchorBottom = anchor.Top + (anchorRows - 1) * slotRowPitch + slotSize.Y;
        var bottomOfColumn = cells.Where(cell => cell.Column == anchor.Column).Max(cell => cell.Bottom);
        switch (Config.CrystalPosition) {
            case CrystalSide.Right or CrystalSide.Left:
                return new Vector2(right + crystalsWidth, MathF.Max(bottom, anchor.Top + crystalsHeight));
            case CrystalSide.Above:
                return new Vector2(right, MathF.Max(bottom, bottomOfColumn + CrystalGap + crystalsHeight));
            default:
                var crystalsBottom = anchorBottom + CrystalGap + crystalsHeight;
                var below = cells.Where(cell => cell.Column == anchor.Column && cell.Row > anchor.Row).ToList();
                var shift = below.Count == 0 ? 0 : MathF.Max(0, crystalsBottom + CrystalGap - below.Min(cell => cell.Top));
                return new Vector2(right, MathF.Max(MathF.Max(bottom, crystalsBottom), bottomOfColumn + shift));
        }
    }

    private void EndResize() {
        if ((resizeStart.Slots, resizeStart.Columns) != Clamped()) SaveConfig();
        framesUntilOnScreenCheck = 2;
    }

    // The game keeps a window on screen only when it's moved, so one that grew past the edge would jump on the next
    // move; it's moved in once the new size has been drawn.
    private int framesUntilOnScreenCheck;

    // While the corner is dragged the window is laid out every few frames, so it's only checked once the drag ends.
    private void KeepWindowOnScreen() {
        if (resizeCorner is { IsDragging: true } || framesUntilOnScreenCheck <= 0 || --framesUntilOnScreenCheck > 0) return;
        short noMoveX = 0, noMoveY = 0;
        patchedWindow->MoveDelta(&noMoveX, &noMoveY);
    }

    #endregion

    // The game draws a grid when its tab changes, but only from its own 35-slot page.
    private void FollowTab() {
        var tab = CurrentTab(patchedWindow);
        if (tab == lastTab) return;
        // The expanded window's tabs can still be cycled with a controller.
        if (combinedKeyItems && patchedSpec is { Kind: WindowKind.Expanded } && tab != 0) {
            ((AddonInventoryExpansion*)patchedWindow)->SetTab(0, false);
            tab = CurrentTab(patchedWindow);
        }
        lastTab = tab;
        RefreshPatchedGrids();
        ApplyTabLayout();
    }

    private bool TryFindWindow(WindowSpec spec) {
        var window = (AtkUnitBase*)Svc.GameGui.GetAddonByName(spec.AddonName).Address;
        if (window == null || !window->IsReady || !window->IsVisible) return false;
        if ((nint)window == lastFailedWindow) return true;

        var entries = GridEntries(window, spec.Kind);
        if (entries == null) {
            if (++framesWithoutGrids == FramesBeforeGridWarning)
                Svc.Log.Warning($"[{Name}] {spec.AddonName} is open but its grids weren't found or aren't ready.");
            return true;
        }
        framesWithoutGrids = 0;

        LayingOut?.Invoke((nint)window);
        Svc.Log.Debug($"[{Name}] {spec.AddonName} is {window->RootNode->Width}x{window->RootNode->Height} before it's laid out.");
        if (!Patch(window, spec, entries)) {
            Svc.Log.Warning($"[{Name}] Couldn't lay out {spec.AddonName}: {lastPatchError}");
            lastFailedWindow = (nint)window;
            Unpatch(restoreLayout: true);
        }
        return true;
    }

    // Null until every grid exists and is ready.
    private static List<nint>? GridEntries(AtkUnitBase* window, WindowKind kind) {
        var entries = new List<nint>();
        switch (kind) {
            case WindowKind.Normal:
                entries.Add((nint)((InventoryWindowChildren*)window)->Grid);
                break;
            case WindowKind.Large:
                entries.Add((nint)((LargeInventoryWindowChildren*)window)->Grid0);
                entries.Add((nint)((LargeInventoryWindowChildren*)window)->Grid1);
                break;
            case WindowKind.Expanded:
                foreach (var entry in ((AddonInventoryExpansion*)window)->GridChildInfo)
                    entries.Add((nint)entry.Value);
                break;
        }

        foreach (var entry in entries) {
            var grid = entry == 0 ? null : ((ChildAddonInfo*)entry)->AtkUnitBase;
            if (grid == null || !grid->IsReady || grid->RootNode == null) return null;
        }
        return entries;
    }

    private static ChildAddonInfo* CrystalEntry(AtkUnitBase* window, WindowKind kind) => kind switch {
        WindowKind.Normal => ((InventoryWindowChildren*)window)->Crystals,
        WindowKind.Large => ((LargeInventoryWindowChildren*)window)->Crystals,
        _ => ((AddonInventoryExpansion*)window)->CrystalGridChildInfo,
    };

    private static int CurrentTab(AtkUnitBase* window) => window->NameString switch {
        "Inventory" => ((AddonInventory*)window)->TabIndex,
        "InventoryLarge" => ((AddonInventoryLarge*)window)->TabIndex,
        "InventoryExpansion" => ((AddonInventoryExpansion*)window)->TabIndex,
        _ => -1,
    };

    private bool Patch(AtkUnitBase* window, WindowSpec spec, List<nint> entries) {
        lastPatchError = "";
        patchedSpec = spec;
        (slotsPerPage, columns) = Clamped();
        pageCount = PagesFor(slotsPerPage);
        rows = RowsFor(slotsPerPage, columns);
        gridsInUse = Math.Min(spec.GridCount, pageCount);

        var firstEntry = (ChildAddonInfo*)entries[0];
        var measureGrid = (InventoryGrid*)firstEntry->AtkUnitBase;
        var first = measureGrid->Slots[0];
        var second = measureGrid->Slots[1];
        var nextRow = measureGrid->Slots[NativeColumns];
        if (first == null || second == null || nextRow == null || first->OwnerNode == null || second->OwnerNode == null || nextRow->OwnerNode == null) {
            lastPatchError = "the grid's slot nodes weren't found.";
            return false;
        }

        var firstNode = (AtkResNode*)first->OwnerNode;
        slotColumnPitch = second->OwnerNode->AtkResNode.X - firstNode->X;
        slotRowPitch = nextRow->OwnerNode->AtkResNode.Y - firstNode->Y;
        if (slotColumnPitch <= 0 || slotRowPitch <= 0) {
            lastPatchError = $"unexpected slot layout (column pitch {slotColumnPitch}, row pitch {slotRowPitch}).";
            return false;
        }

        slotOffset = new Vector2(LocalX(firstNode, measureGrid->AtkUnitBase.RootNode), LocalY(firstNode, measureGrid->AtkUnitBase.RootNode));
        slotSize = new Vector2(firstNode->Width, firstNode->Height);
        extraWidth = (int)MathF.Round(slotColumnPitch * (columns - NativeColumns));
        extraHeight = (int)MathF.Round(slotRowPitch * (rows - NativeRows));

        // Grids side by side or one above the other keep their spacing; ones holding no page are hidden.
        var allX = entries.Select(entry => ((ChildAddonInfo*)entry)->PositionX).Distinct().Order().ToList();
        var allY = entries.Select(entry => ((ChildAddonInfo*)entry)->PositionY).Distinct().Order().ToList();
        var nativePositions = entries.Select(entry => (((ChildAddonInfo*)entry)->PositionX, ((ChildAddonInfo*)entry)->PositionY)).ToList();
        var usedX = entries.Take(gridsInUse).Select(entry => ((ChildAddonInfo*)entry)->PositionX).Distinct().Count();
        var gridStepX = allX.Count > 1 ? allX[1] - allX[0] : 0;
        var gridStepY = allY.Count > 1 ? allY[1] - allY[0] : 0;

        // With key items under the bags and every bag on one tab, the lone tab goes and the slots take its place.
        combinedKeyItems = spec.HasKeyItems && Config.CombineKeyItems;
        var tabBar = combinedKeyItems && TabsNeeded(spec) == 1 ? TabBar(window, spec) : null;
        var freedTabHeight = tabBar == null ? 0 : (int)MathF.Max(0, MathF.Round(allY[0] + slotOffset.Y - LocalY(tabBar, window->RootNode)));
        if (tabBar != null) {
            SaveNode(tabBar);
            tabBar->ToggleVisibility(false);
        }
        var gridsTop = allY[0] - freedTabHeight;

        var nativeSlotsRight = allX[^1] + slotOffset.X + (NativeColumns - 1) * slotColumnPitch + slotSize.X;
        var nativeSlotsBottom = allY[^1] + slotOffset.Y + (NativeRows - 1) * slotRowPitch + slotSize.Y;
        var nativeLastRowTop = allY[^1] + slotOffset.Y + (NativeRows - 1) * slotRowPitch;
        var slotsRight = entries.Take(gridsInUse).Select((entry, gridIndex) =>
            allX[0] + allX.IndexOf(((ChildAddonInfo*)entry)->PositionX) * (gridStepX + extraWidth) + slotOffset.X
            + SlotsWidth(ColumnsInGrid(gridIndex, spec.GridCount, slotsPerPage, columns))).Max();
        var slotsBottom = entries.Take(gridsInUse).Select((entry, gridIndex) =>
            gridsTop + allY.IndexOf(((ChildAddonInfo*)entry)->PositionY) * (gridStepY + extraHeight) + slotOffset.Y
            + (RowsInGrid(gridIndex, spec.GridCount, slotsPerPage, columns) - 1) * slotRowPitch + slotSize.Y).Max();
        bagSlotArea = (allX[0] + slotOffset.X, slotsRight, slotsBottom);
        var windowExtraWidth = (int)MathF.Round(slotsRight - nativeSlotsRight);
        var windowExtraHeight = (int)MathF.Round(slotsBottom - nativeSlotsBottom);

        for (var gridIndex = 0; gridIndex < entries.Count; gridIndex++) {
            var entry = (ChildAddonInfo*)entries[gridIndex];
            var grid = entry->AtkUnitBase;
            var patched = new PatchedGrid { Grid = (nint)grid, Entry = (nint)entry, Index = gridIndex };
            for (var i = 0; i < NativeSlotsPerPage; i++) patched.NativeSlots[i] = (nint)((InventoryGrid*)grid)->Slots[i];
            grids.Add(patched);
            if (gridIndex >= gridsInUse) {
                savedEntries.Add(((nint)entry, entry->PositionX, entry->PositionY));
                MoveOffscreen(entry);
                continue;
            }

            savedEntries.Add(((nint)entry, entry->PositionX, entry->PositionY));
            var (column, row) = (allX.IndexOf(entry->PositionX), allY.IndexOf(entry->PositionY));
            entry->PositionX = (short)(allX[0] + column * (gridStepX + extraWidth));
            entry->PositionY = (short)(gridsTop + row * (gridStepY + extraHeight));
            gridCells.Add(((nint)entry, column, row, entry->PositionX, entry->PositionY));

            if (!LayOutSlots(patched)) return false;

            ResizeNode(grid->RootNode, extraWidth, extraHeight);
            FitClickArea(grid, slotOffset.X + (columns - 1) * slotColumnPitch + slotSize.X, slotOffset.Y + (rows - 1) * slotRowPitch + slotSize.Y);
        }

        recordingBottom = true;
        try {
            if (!GrowWindow(window, nativeLastRowTop, nativeSlotsBottom, windowExtraHeight)) return false;
        }
        finally {
            recordingBottom = false;
        }
        ShowSlotCount(window, spec);
        CloseEmptyFooterLines(window);

        crystalBounds = null;
        var crystalsWithKeyItems = Config.CrystalsWithKeyItems && spec.HasCrystalsOnKeyItemTab && !combinedKeyItems;
        crystalPlan = crystalsWithKeyItems ? null : PlanCrystals(window, spec);
        // Key items fill whole rows, so they only go in grid columns as wide as that.
        var gridColumnsX = Enumerable.Range(0, usedX).Select(column => (float)(allX[0] + column * (gridStepX + extraWidth)))
            .Where(x => x + slotOffset.X + SlotsWidth(columns) <= slotsRight + 0.5f).ToList();
        keyItemColumnsX = gridColumnsX;
        var keyItemsRight = PlaceKeyItemGrids(window, spec, nativePositions, gridColumnsX, allY[0], slotsBottom - allY[0]);
        if (crystalsWithKeyItems) crystalPlan = PlanCrystalsBesideKeyItems(window, spec, keyItemsRight, allY[0] + slotOffset.Y);
        geometry = new LayoutGeometry((nint)window, spec, nativePositions, allX, allY, gridsTop, crystalBounds);
        LayOutTabs(window, spec);
        PlanWidening(window, nativeSlotsRight);
        ShiftRight(windowExtraWidth);

        patchedWindow = window;
        lastTab = CurrentTab(window);
        LayOutKeyItemSlots();
        HideUnusedGrids();
        RefreshPatchedGrids();
        ApplyTabLayout();
        LayoutGeneration++;
        framesUntilOnScreenCheck = 2;
        Svc.Log.Information($"[{Name}] Laid out {spec.AddonName}: {pageCount} inventories of {slotsPerPage} in {columns} columns, {gridsInUse} of {entries.Count} grid(s), {(windowExtraWidth >= 0 ? "+" : "")}{windowExtraWidth}x{(windowExtraHeight >= 0 ? "+" : "")}{windowExtraHeight}px, now {window->RootNode->Width}x{window->RootNode->Height}; crystals {(crystalsShown ? $"shown, bottom {crystalEntry->PositionY + crystalPlan!.ContentBottom:0}" : "not shown")}, slots end at {bagSlotArea.Bottom:0}.");
        return true;
    }

    private bool LayOutSlots(PatchedGrid patched) {
        var grid = (AtkUnitBase*)patched.Grid;
        var first = (AtkComponentDragDrop*)patched.NativeSlots[0];
        if (first == null || first->OwnerNode == null || first->OwnerNode->AtkResNode.ParentNode == null) {
            lastPatchError = $"grid {patched.Index + 1}'s slot nodes weren't found.";
            return false;
        }
        var firstNode = (AtkResNode*)first->OwnerNode;
        var (originX, originY) = (firstNode->X, firstNode->Y);
        Vector2 SlotPosition(int i) => new(originX + i % columns * slotColumnPitch, originY + i / columns * slotRowPitch);

        // Saved even when unmoved, so visibility is restored.
        for (var i = 0; i < NativeSlotsPerPage; i++) {
            var slot = (AtkComponentDragDrop*)patched.NativeSlots[i];
            if (slot == null || slot->OwnerNode == null) continue;
            var node = (AtkResNode*)slot->OwnerNode;
            var position = SlotPosition(i);
            SaveNode(node);
            node->SetPositionFloat(position.X, position.Y);
        }

        patched.Wired = true;
        spareSlotNodes.TryGetValue(patched.Grid, out var spares);
        for (var slotIndex = NativeSlotsPerPage; slotIndex < slotsPerPage; slotIndex++) {
            var node = TakeSpareSlotNode(spares) ?? CreateSlotNode(firstNode);
            node.Size = new Vector2(firstNode->Width, firstNode->Height);
            node.Position = SlotPosition(slotIndex);
            node.NodeId = (uint)(1000 + slotIndex);
            node.IsVisible = true;

            var component = node.Component;
            component->AcceptedType = first->AcceptedType;
            component->InputMode = first->InputMode;
            component->Flags = first->Flags | DragDropFlag.Locked;
            component->AtkDragDropInterface.DragDropType = first->AtkDragDropInterface.DragDropType;
            component->AtkDragDropInterface.DragDropSoundEffectSuppression = first->AtkDragDropInterface.DragDropSoundEffectSuppression;

            // Drags need NodeFlags Enabled (0x20), which KamiToolKit doesn't set.
            var owner = (AtkResNode*)component->OwnerNode;
            owner->NodeFlags = firstNode->NodeFlags;

            // KamiToolKit's handler drops mouse-downs unless Clickable; restore the game's (the vtable is per node).
            ((AtkComponentBase*)component)->VirtualTable->ReceiveEvent = ((AtkComponentBase*)first)->VirtualTable->ReceiveEvent;
            foreach (var type in SlotEvents)
                owner->AddEvent(type, (uint)slotIndex, (AtkEventListener*)grid, owner, false);

            patched.Nodes.Add(node);
        }

        // Hit-testing only covers nodes in the node lists.
        grid->UldManager.UpdateDrawNodeList();
        return true;
    }

    private static DragDropNode CreateSlotNode(AtkResNode* firstNode) {
        var node = new DragDropNode();
        node.AttachNode(firstNode->ParentNode, NodePosition.AsLastChild);
        foreach (var type in KamiSlotEvents)
            node.RemoveEvent(type);
        return node;
    }

    private static DragDropNode? TakeSpareSlotNode(List<DragDropNode>? spares) {
        if (spares is not { Count: > 0 }) return null;
        var node = spares[^1];
        spares.RemoveAt(spares.Count - 1);
        return node;
    }

    // Kept hidden through a resize's relayouts, since making a page's worth of slot nodes takes tens of milliseconds.
    private readonly Dictionary<nint, List<DragDropNode>> spareSlotNodes = [];

    private static void DisposeSlotNode(DragDropNode node) {
        ReleaseIcon(node.Component->AtkComponentIcon);
        AtkInputReferences.Forget((AtkResNode*)node.Component->OwnerNode);
        node.Dispose();
    }

    private void DisposeSpareSlotNodes() {
        foreach (var spares in spareSlotNodes.Values)
            foreach (var node in spares) DisposeSlotNode(node);
        spareSlotNodes.Clear();
    }

    // Nodes from the last native row down move with the footer; ones starting higher that reach the slots' bottom stretch.
    private bool GrowWindow(AtkUnitBase* window, float lastRowTop, float slotsBottom, int amount) {
        var root = window->RootNode;
        if (root == null) {
            lastPatchError = "the window's root node wasn't found.";
            return false;
        }

        var oldHeight = root->Height;
        foreach (var childAddress in Children(root)) {
            var child = (AtkResNode*)childAddress;
            if (IsWindowFrame(window, child)) continue;
            var top = child->Y;
            var bottom = top + child->Height;
            if (top >= lastRowTop) MoveNode(child, child->X, child->Y + amount);
            else if (bottom >= slotsBottom - 4) GrowNode(child, amount);
        }

        // Footer labels can sit in containers that start above the slots.
        var uld = &window->UldManager;
        for (var i = 0; i < uld->NodeListCount; i++) {
            var node = uld->NodeList[i];
            if (node == null || node == root || node->ParentNode == root || node->ParentNode == null || IsWindowFrame(window, node) || IsAddedByPlugin(node)) continue;
            if (IsInside(node, (AtkResNode*)window->WindowNode) || LocalY(node, root) < lastRowTop) continue;
            if (LocalY(node->ParentNode, root) >= lastRowTop || HasMovedAncestor(node)) continue;

            MoveNode(node, node->X, node->Y + amount);
        }

        GrowNode(root, amount);
        if (window->WindowCollisionNode != null)
            GrowNode((AtkResNode*)window->WindowCollisionNode, amount);
        if (window->WindowNode != null)
            GrowWindowFrame(window, oldHeight, amount);
        return true;
    }

    private static bool IsWindowFrame(AtkUnitBase* window, AtkResNode* node)
        => node == (AtkResNode*)window->WindowNode || node == (AtkResNode*)window->WindowCollisionNode;

    // Footer lines with nothing shown take no room, and the footer keeps close under the slots; the expanded window
    // leaves a wide gap there.
    private const int MaxFooterGap = 8;

    private void CloseEmptyFooterLines(AtkUnitBase* window) {
        var root = window->RootNode;
        footerContent.Clear();
        var uld = &window->UldManager;
        for (var i = 0; i < uld->NodeListCount; i++) {
            var node = uld->NodeList[i];
            if (node == null || IsWindowFrame(window, node) || IsInside(node, (AtkResNode*)window->WindowNode) || IsAddedByPlugin(node)) continue;
            if (node->Type is not (NodeType.Text or NodeType.Image) && (ushort)node->Type < 1000) continue;
            if (!bottomOps.Contains(((nint)node, false)) && !HasMovedAncestor(node)) continue;
            // The expanded window's own placeholder slots under the grids move too, but aren't footer.
            if (LocalY(node, root) < bagSlotArea.Bottom - 4) continue;
            footerContent.Add((nint)node);
        }
        if (footerContent.Count == 0) return;

        var firstLineTop = footerContent.Min(node => LocalY((AtkResNode*)node, root));
        var targetTop = bagSlotArea.Bottom + Math.Clamp(firstLineTop - bagSlotArea.Bottom, 0, MaxFooterGap);
        var shownTop = ShownFooterTop(root);
        footerAnchor = TopmostShownFooterText(root);
        if (shownTop > targetTop) ShiftBottom((int)MathF.Round(targetTop - shownTop));
        footerShownTop = ShownFooterTop(root);
    }

    // The expanded window only shows its slot count after a tab change, and not on the key items tab; it's always wanted.
    private static void ShowSlotCount(AtkUnitBase* window, WindowSpec? spec) {
        if (spec is not { Kind: WindowKind.Expanded }) return;

        var slotCount = ((AddonInventoryExpansion*)window)->SlotCountText;
        if (slotCount == null || slotCount->NodeText.IsEmpty || slotCount->AtkResNode.IsVisible()) return;
        slotCount->AtkResNode.ToggleVisibility(true);
    }

    private float ShownFooterTop(AtkResNode* root) {
        var top = float.MaxValue;
        foreach (var node in footerContent)
            if (IsShown((AtkResNode*)node, root)) top = MathF.Min(top, LocalY((AtkResNode*)node, root));
        return top;
    }

    // The search bar takes its colours from it and keeps above it.
    private AtkResNode* TopmostShownFooterText(AtkResNode* root) {
        AtkResNode* topmost = null, topmostShown = null;
        foreach (var nodeAddress in footerContent) {
            var node = (AtkResNode*)nodeAddress;
            if (node->Type != NodeType.Text) continue;
            if (topmost == null || LocalY(node, root) < LocalY(topmost, root)) topmost = node;
            if (IsShown(node, root) && (topmostShown == null || LocalY(node, root) < LocalY(topmostShown, root))) topmostShown = node;
        }
        return topmostShown != null ? topmostShown : topmost;
    }

    // The target inventory header is faded out by its timeline rather than hidden.
    private static bool IsShown(AtkResNode* node, AtkResNode* root) {
        for (var current = node; current != null && current != root; current = current->ParentNode)
            if (!current->IsVisible() || current->Color.A == 0) return false;
        return node->Type != NodeType.Text || !((AtkTextNode*)node)->NodeText.IsEmpty;
    }

    // A line that was empty when laid out and now shows, like the slot count after a tab change, needs its room back.
    private void RelayOutIfFooterLineShows() {
        if (footerContent.Count == 0 || patchedWindow->RootNode == null) return;
        if (ShownFooterTop(patchedWindow->RootNode) < footerShownTop - 1) Unpatch(restoreLayout: true);
    }

    private bool HasMovedAncestor(AtkResNode* node) {
        for (var parent = node->ParentNode; parent != null; parent = parent->ParentNode)
            if (bottomOps.Contains(((nint)parent, false))) return true;
        return false;
    }

    private void GrowWindowFrame(AtkUnitBase* window, ushort oldHeight, int amount) {
        var windowNode = window->WindowNode;
        GrowNode((AtkResNode*)windowNode, amount);
        var component = windowNode->Component;
        if (component == null) return;

        var uld = &component->UldManager;
        for (var i = 0; i < uld->NodeListCount; i++) {
            var node = uld->NodeList[i];
            if (node == null || node == (AtkResNode*)window->WindowCollisionNode) continue;
            if (node->Height >= oldHeight - 40 && node->Y <= 20) GrowNode(node, amount);
            else if (node->Y >= oldHeight / 2f) MoveNode(node, node->X, node->Y + amount);
        }
    }

    private CrystalPlan? PlanCrystals(AtkUnitBase* window, WindowSpec spec) {
        var entry = CrystalEntry(window, spec.Kind);
        var crystals = entry == null ? null : entry->AtkUnitBase;
        if (crystals == null || crystals->RootNode == null) return null;

        var settings = Config;
        var anchorPage = Math.Clamp(settings.CrystalInventory, 1, pageCount) - 1;
        var anchorGrid = anchorPage % spec.GridCount;
        if (anchorGrid >= gridCells.Count) return null;
        var anchor = gridCells[anchorGrid];

        // Grid windows are much taller than their contents.
        var (top, bottom, left, right) = ContentBounds(crystals);
        crystalBounds = (top, bottom, left, right);
        var width = CrystalGap + right - left;
        var height = CrystalGap + bottom - top;
        float GridWidth(int gridIndex) => SlotsWidth(ColumnsInGrid(gridIndex, spec.GridCount, slotsPerPage, columns));
        var anchorLeft = anchor.X + slotOffset.X;
        var anchorTop = anchor.Y + slotOffset.Y;
        var anchorRight = anchorLeft + GridWidth(anchorGrid);
        var anchorBottom = anchorTop + (RowsOnPage(anchorPage) - 1) * slotRowPitch + slotSize.Y;
        // Above or below, line up with the window's nearer edge.
        var alignedX = anchor.Column == 0 ? anchorLeft - left : anchorRight - right;

        var shifts = new Vector2[gridCells.Count];
        void ShiftGrids(Func<(nint Entry, int Column, int Row, float X, float Y), bool> moves, Vector2 shift) {
            for (var i = 0; i < gridCells.Count; i++)
                if (moves(gridCells[i])) shifts[i] = shift;
        }

        // Beside an inventory, the crystals go at the window's edge in its row, so they don't split the inventories.
        var gridsLeft = gridCells.Min(cell => cell.X) + slotOffset.X;
        var gridsRight = gridCells.Select((cell, gridIndex) => cell.X + slotOffset.X + GridWidth(gridIndex)).Max();
        Vector2 position;
        switch (settings.CrystalPosition) {
            case CrystalSide.Right:
                position = new Vector2(gridsRight + CrystalGap - left, anchorTop - top);
                break;
            case CrystalSide.Left:
                position = new Vector2(gridsLeft - left, anchorTop - top);
                ShiftGrids(_ => true, new Vector2(width, 0));
                break;
            case CrystalSide.Above:
                position = new Vector2(alignedX, anchorTop - top);
                ShiftGrids(cell => cell.Column == anchor.Column && cell.Row >= anchor.Row, new Vector2(0, height));
                break;
            default:
                position = new Vector2(alignedX, anchorBottom + CrystalGap - top);
                var below = gridCells.Where(cell => cell.Column == anchor.Column && cell.Row > anchor.Row).ToList();
                if (below.Count > 0) {
                    var crystalsBottom = position.Y + bottom;
                    var shift = MathF.Max(0, crystalsBottom + CrystalGap - (below.Min(cell => cell.Y) + slotOffset.Y));
                    ShiftGrids(cell => cell.Column == anchor.Column && cell.Row > anchor.Row, new Vector2(0, shift));
                }
                break;
        }

        var areaLeft = position.X + left;
        var areaRight = position.X + right;
        var areaBottom = position.Y + bottom;
        for (var i = 0; i < gridCells.Count; i++) {
            var cellLeft = gridCells[i].X + slotOffset.X + shifts[i].X;
            areaLeft = MathF.Min(areaLeft, cellLeft);
            areaRight = MathF.Max(areaRight, cellLeft + GridWidth(i));
            var slotsHeight = (RowsInGrid(i, spec.GridCount, slotsPerPage, columns) - 1) * slotRowPitch + slotSize.Y;
            areaBottom = MathF.Max(areaBottom, gridCells[i].Y + slotOffset.Y + shifts[i].Y + slotsHeight);
        }

        crystalEntry = entry;
        savedEntries.Add(((nint)entry, entry->PositionX, entry->PositionY));
        var tab = spec.Kind == WindowKind.Expanded ? 0 : anchorPage / spec.GridCount;
        var extraWidth = (int)MathF.Max(0, MathF.Round(areaRight - bagSlotArea.Right));
        var extraHeight = (int)MathF.Max(0, MathF.Round(areaBottom - bagSlotArea.Bottom));
        Svc.Log.Debug($"[{Name}] Crystals: contents X {left:0.#}-{right:0.#} Y {top:0.#}-{bottom:0.#}; {settings.CrystalPosition} of inventory {anchorPage + 1} on tab {tab}, extra {extraWidth}x{extraHeight}");
        return new CrystalPlan(tab, position, shifts, extraWidth, extraHeight, bottom, (areaLeft, areaRight, areaBottom));
    }

    private int RowsOnPage(int page) => RowsFor(Math.Min(slotsPerPage, TotalSlots - page * slotsPerPage), columns);

    // The window grows by the crystals only on the tab showing them, and by combined key items on every tab.
    private void ApplyTabLayout() {
        if (!Active) return;
        var plan = crystalEntry == null ? null : crystalPlan;
        var showCrystals = plan != null && CurrentTab(patchedWindow) == plan.Tab;

        for (var i = 0; i < gridCells.Count; i++) {
            var (entry, _, _, x, y) = gridCells[i];
            var shift = showCrystals ? plan!.GridShifts[i] : Vector2.Zero;
            ((ChildAddonInfo*)entry)->PositionX = (short)MathF.Round(x + shift.X);
            ((ChildAddonInfo*)entry)->PositionY = (short)MathF.Round(y + shift.Y);
        }

        if (showCrystals) {
            crystalEntry->PositionX = (short)MathF.Round(plan!.Position.X);
            crystalEntry->PositionY = (short)MathF.Round(plan.Position.Y);
            ShowCrystals();
        }

        var extraSize = showCrystals ? (plan!.ExtraWidth, plan.ExtraHeight) : (0, 0);
        if (combinedKeyItems) {
            var contentBottom = showCrystals ? plan!.SlotArea.Bottom : bagSlotArea.Bottom;
            combinedKeyItemsBottom = PlaceCombinedKeyItems(contentBottom);
            ShowCombinedKeyItems();
            extraSize.Item2 = (int)MathF.Max(0, MathF.Round(combinedKeyItemsBottom - bagSlotArea.Bottom));
        }

        if (showCrystals == crystalsShown && extraSize == appliedExtraSize) return;
        ShiftRight(extraSize.Item1 - appliedExtraSize.Width);
        ShiftBottom(extraSize.Item2 - appliedExtraSize.Height);
        appliedExtraSize = extraSize;
        crystalsShown = showCrystals;

        // The search bar reserves its space again for the new size.
        ShiftBottom(-reservedBottomSpace);
        reservedBottomSpace = 0;
        LayoutGeneration++;
    }

    // Under the bags and any crystals there, in the bags' grid columns; grids without key items take no room.
    private float PlaceCombinedKeyItems(float contentBottom) {
        var slotsTop = contentBottom + CrystalGap;
        var gridColumns = Math.Max(1, keyItemColumnsX.Count);
        var columnBottoms = Enumerable.Repeat(slotsTop, gridColumns).ToArray();
        var gridsShown = 0;

        foreach (var keyItems in keyItemGrids) {
            var rowsShown = RowsFor(Math.Max(0, keyItems.ShownSlots), columns);
            if (rowsShown == 0) {
                MoveOffscreen((ChildAddonInfo*)keyItems.Entry);
                continue;
            }

            var column = gridsShown++ % gridColumns;
            var entry = (ChildAddonInfo*)keyItems.Entry;
            if (keyItemColumnsX.Count > 0) entry->PositionX = (short)MathF.Round(keyItemColumnsX[column]);
            entry->PositionY = (short)MathF.Round(columnBottoms[column] - slotOffset.Y);
            columnBottoms[column] += rowsShown * slotRowPitch;
        }

        return gridsShown == 0 ? contentBottom : columnBottoms.Max() - (slotRowPitch - slotSize.Y);
    }

    // The window only shows them on their own tab, and doesn't redraw them on another.
    private void ShowCombinedKeyItems() {
        if (!patchedWindow->IsVisible) return;
        foreach (var keyItems in keyItemGrids) {
            var entry = (ChildAddonInfo*)keyItems.Entry;
            if (entry->AtkUnitBase == null || (entry->Flags1 & ChildShownFlag) != 0) continue;
            showChild(AddonControl(patchedWindow), ((ChildAddonIds*)entry)->ChildId, 0, 0);
            RedrawChild(entry);
        }
    }

    private void ShowCrystals() {
        var crystals = crystalEntry->AtkUnitBase;
        if (crystals == null) return;
        // The window shows and hides its children by these flags, not the child's own visibility.
        if ((crystalEntry->Flags1 & ChildShownFlag) == 0)
            showChild(AddonControl(patchedWindow), ((ChildAddonIds*)crystalEntry)->ChildId, 0, 0);
        if (crystals->RootNode != null && !crystals->RootNode->IsVisible()) crystals->RootNode->ToggleVisibility(true);
        crystalsHiddenByLayout = false;
        RedrawCrystals();
    }

    private const byte ChildShownFlag = 2;

    // Keeps the crystals with their inventory; the game shows them again on their native tab.
    private void KeepCrystalsOnTheirTab() {
        if (crystalPlan == null || crystalEntry == null) return;
        if (crystalsShown) {
            if ((crystalEntry->Flags1 & ChildShownFlag) == 0 && patchedWindow->IsVisible) ShowCrystals();
            return;
        }
        MoveOffscreen(crystalEntry);
        var crystals = crystalEntry->AtkUnitBase;
        if (crystals == null || crystals->RootNode == null || !crystals->RootNode->IsVisible()) return;
        crystals->RootNode->ToggleVisibility(false);
        crystalsHiddenByLayout = true;
    }

    // The window doesn't redraw the crystals off their own tab.
    private void RedrawCrystals() => RedrawChild(crystalEntry);

    private static void RedrawChild(ChildAddonInfo* entry) {
        var child = entry == null ? null : entry->AtkUnitBase;
        if (child == null || !child->IsReady) return;
        var stage = AtkStage.Instance();
        child->OnRequestedUpdate(stage->GetNumberArrayData(), stage->GetStringArrayData());
    }

    private void OnWindowRequestedUpdate(AddonEvent type, AddonArgs args) {
        if (!Active || (nint)args.Addon.Address != (nint)patchedWindow) return;
        if (crystalsShown) RedrawCrystals();
        if (combinedKeyItems)
            foreach (var keyItems in keyItemGrids) RedrawChild((ChildAddonInfo*)keyItems.Entry);
    }

    private static AtkAddonControl* AddonControl(AtkUnitBase* window) => window->NameString switch {
        "Inventory" => &((AddonInventory*)window)->AddonControl,
        "InventoryLarge" => &((AddonInventoryLarge*)window)->AddonControl,
        _ => &((AddonInventoryExpansion*)window)->AddonControl,
    };

    private static List<nint> KeyItemEntries(AtkUnitBase* window, WindowKind kind) {
        var entries = new List<nint>();
        if (kind == WindowKind.Large) {
            var children = (LargeInventoryWindowChildren*)window;
            entries.AddRange([(nint)children->KeyItemGrid0, (nint)children->KeyItemGrid1, (nint)children->KeyItemGrid2]);
        }
        else if (kind == WindowKind.Expanded) {
            foreach (var entry in ((AddonInventoryExpansion*)window)->EventGridChildInfo)
                entries.Add((nint)entry.Value);
        }
        return entries.Where(entry => entry != 0).ToList();
    }

    // Key item grids that sit where bag grids did flow down the laid-out grid columns, so they fit the same window.
    // Any other, like the one on the large window's crystal tab, keeps its place.
    /// <returns>The right edge of the slots of the grids moved, or the bags' left edge if none were.</returns>
    private float PlaceKeyItemGrids(AtkUnitBase* window, WindowSpec spec, List<(short X, short Y)> nativeBagPositions, List<float> gridColumnsX, float top, float areaHeight) {
        var bagPositions = nativeBagPositions.ToHashSet();
        var keyItemEntries = KeyItemEntries(window, spec.Kind);
        var gridHeight = RowsFor(NativeSlotsPerPage, columns) * slotRowPitch;
        var slotsWidth = (columns - 1) * slotColumnPitch + slotSize.X;
        var (column, y) = (0, 0f);
        var slotsRight = bagSlotArea.Left;

        foreach (var address in keyItemEntries.OrderBy(entry => ((ChildAddonInfo*)entry)->PositionY).ThenBy(entry => ((ChildAddonInfo*)entry)->PositionX)) {
            var entry = (ChildAddonInfo*)address;
            keyItemGrids.Add(new KeyItemGrid { Entry = address });
            if (combinedKeyItems) {
                savedEntries.Add((address, entry->PositionX, entry->PositionY));
                continue;
            }
            if (!bagPositions.Contains((entry->PositionX, entry->PositionY))) continue;

            if (y > 0 && y + gridHeight > areaHeight + 1 && column + 1 < gridColumnsX.Count) (column, y) = (column + 1, 0f);
            savedEntries.Add((address, entry->PositionX, entry->PositionY));
            entry->PositionX = (short)MathF.Round(gridColumnsX[column]);
            entry->PositionY = (short)MathF.Round(top + y);
            y += gridHeight;
            slotsRight = MathF.Max(slotsRight, entry->PositionX + slotOffset.X + slotsWidth);
        }
        return slotsRight;
    }

    // On the key item tab, at the right of the key items and level with their top.
    private CrystalPlan? PlanCrystalsBesideKeyItems(AtkUnitBase* window, WindowSpec spec, float keyItemsRight, float keyItemsTop) {
        var entry = CrystalEntry(window, spec.Kind);
        var crystals = entry == null ? null : entry->AtkUnitBase;
        if (crystals == null || crystals->RootNode == null) return null;

        var (top, bottom, left, right) = ContentBounds(crystals);
        crystalBounds = (top, bottom, left, right);
        var position = new Vector2(keyItemsRight + CrystalGap - left, keyItemsTop - top);
        var areaRight = MathF.Max(bagSlotArea.Right, position.X + right);
        var areaBottom = MathF.Max(bagSlotArea.Bottom, position.Y + bottom);

        crystalEntry = entry;
        savedEntries.Add(((nint)entry, entry->PositionX, entry->PositionY));
        var keyItemTab = spec.BagTabNodeIds.Length;
        var extraWidth = (int)MathF.Max(0, MathF.Round(areaRight - bagSlotArea.Right));
        var extraHeight = (int)MathF.Max(0, MathF.Round(areaBottom - bagSlotArea.Bottom));
        return new CrystalPlan(keyItemTab, position, new Vector2[gridCells.Count], extraWidth, extraHeight, bottom, (bagSlotArea.Left, areaRight, areaBottom));
    }

    // The key item grids are set up when their tab is first shown, and their slots are put in the chosen columns
    // then; the game can also put them back, so they're checked every frame.
    private void LayOutKeyItemSlots() {
        foreach (var keyItems in keyItemGrids) {
            var grid = ((ChildAddonInfo*)keyItems.Entry)->AtkUnitBase;
            if (grid == null || !grid->IsReady || grid->RootNode == null) continue;

            if (keyItems.Grid != (nint)grid) {
                keyItems.Grid = (nint)grid;
                keyItems.Slots.Clear();
                keyItems.ShownSlots = -1;
                PlanKeyItemSlots(grid, keyItems);
            }

            foreach (var (nodeAddress, position) in keyItems.Slots) {
                var node = (AtkResNode*)nodeAddress;
                if (node->X != position.X || node->Y != position.Y) node->SetPositionFloat(position.X, position.Y);
            }
        }

        if (combinedKeyItems) HideEmptyKeyItemSlots();
    }

    // The key item grids are far bigger than anyone fills, so with the bags they only show up to their last item.
    private void HideEmptyKeyItemSlots() {
        var changed = false;
        foreach (var keyItems in keyItemGrids) {
            var grid = (AtkUnitBase*)keyItems.Grid;
            if (grid == null || grid->RootNode == null || keyItems.Slots.Count == 0) continue;

            var shownSlots = keyItems.Slots.FindLastIndex(slot => HoldsItem((AtkResNode*)slot.Node)) + 1;
            if (shownSlots != keyItems.ShownSlots) {
                keyItems.ShownSlots = shownSlots;
                FitKeyItemClickArea(grid, keyItems, shownSlots);
                changed = true;
            }

            for (var i = 0; i < keyItems.Slots.Count; i++) {
                var node = (AtkResNode*)keyItems.Slots[i].Node;
                if (node->IsVisible() != i < shownSlots) node->ToggleVisibility(i < shownSlots);
            }
            if (grid->RootNode->IsVisible() != shownSlots > 0) grid->RootNode->ToggleVisibility(shownSlots > 0);
        }

        if (changed) ApplyTabLayout();
    }

    private static bool HoldsItem(AtkResNode* slotNode) {
        var slot = slotNode->GetAsAtkComponentDragDrop();
        return slot != null && slot->AtkComponentIcon != null && slot->AtkComponentIcon->IconId > 0;
    }

    private void PlanKeyItemSlots(AtkUnitBase* grid, KeyItemGrid keyItems) {
        var slots = new List<nint>();
        for (var i = 0; i < grid->UldManager.NodeListCount; i++) {
            var node = grid->UldManager.NodeList[i];
            if (node != null && (ushort)node->Type >= 1000 && node->GetAsAtkComponentDragDrop() != null) slots.Add((nint)node);
        }
        if (slots.Count == 0) return;

        var ordered = slots.OrderBy(node => ((AtkResNode*)node)->Y).ThenBy(node => ((AtkResNode*)node)->X).ToList();
        var nativeColumns = ordered.Select(node => ((AtkResNode*)node)->X).Distinct().Count();
        var nativeRows = ordered.Select(node => ((AtkResNode*)node)->Y).Distinct().Count();
        var originX = ordered.Min(node => ((AtkResNode*)node)->X);
        var originY = ordered.Min(node => ((AtkResNode*)node)->Y);

        for (var i = 0; i < ordered.Count; i++) {
            var node = (AtkResNode*)ordered[i];
            SaveNode(node);
            keyItems.Slots.Add((ordered[i], new Vector2(originX + i % columns * slotColumnPitch, originY + i / columns * slotRowPitch)));
        }

        // Also bounds hit-testing.
        var width = (int)MathF.Round((columns - nativeColumns) * slotColumnPitch);
        var height = (int)MathF.Round((RowsFor(ordered.Count, columns) - nativeRows) * slotRowPitch);
        ResizeNode(grid->RootNode, width, height);
        // In the grid window's coordinates, which its click area uses.
        var slotParent = ((AtkResNode*)ordered[0])->ParentNode;
        keyItems.Origin = new Vector2(originX + LocalX(slotParent, grid->RootNode), originY + LocalY(slotParent, grid->RootNode));
        keyItems.SlotSize = new Vector2(((AtkResNode*)ordered[0])->Width, ((AtkResNode*)ordered[0])->Height);
        FitKeyItemClickArea(grid, keyItems, ordered.Count);
    }

    private void FitKeyItemClickArea(AtkUnitBase* grid, KeyItemGrid keyItems, int slotsShown) {
        var rowsShown = RowsFor(slotsShown, columns);
        var right = keyItems.Origin.X + (columns - 1) * slotColumnPitch + keyItems.SlotSize.X;
        var bottom = rowsShown == 0 ? keyItems.Origin.Y : keyItems.Origin.Y + (rowsShown - 1) * slotRowPitch + keyItems.SlotSize.Y;
        FitClickArea(grid, right, bottom);
    }

    // A grid's click area reaches well past its slots, and would take clicks meant for what's below or beside it,
    // like the search bar; it's made to end with the slots shown.
    private void FitClickArea(AtkUnitBase* grid, float slotsRight, float slotsBottom) {
        var collision = (AtkResNode*)grid->WindowCollisionNode;
        if (collision == null) return;
        SaveNode(collision);
        var left = LocalX(collision, grid->RootNode);
        var top = LocalY(collision, grid->RootNode);
        collision->SetWidth((ushort)MathF.Max(0, MathF.Ceiling(slotsRight - left)));
        collision->SetHeight((ushort)MathF.Max(0, MathF.Ceiling(slotsBottom - top)));
    }

    private int TabsNeeded(WindowSpec spec) => (pageCount + spec.GridCount - 1) / spec.GridCount;

    private static AtkResNode* TabBar(AtkUnitBase* window, WindowSpec spec) {
        var firstTab = spec.BagTabNodeIds.Length == 0 ? null : window->GetNodeById(spec.BagTabNodeIds[0]);
        return firstTab == null || firstTab->ParentNode == window->RootNode ? null : firstTab->ParentNode;
    }

    // Bag tabs past the last page are hidden, and the tabs after them close up.
    private void LayOutTabs(AtkUnitBase* window, WindowSpec spec) {
        if (spec.BagTabNodeIds.Length == 0) return;

        var tabsNeeded = TabsNeeded(spec);
        var allTabs = spec.BagTabNodeIds.Concat(spec.OtherTabNodeIds).Select(id => (nint)window->GetNodeById(id)).ToList();
        var positions = allTabs.Select(tab => tab == 0 ? Vector2.Zero : new Vector2(((AtkResNode*)tab)->X, ((AtkResNode*)tab)->Y)).ToList();

        for (var i = tabsNeeded; i < spec.BagTabNodeIds.Length; i++) {
            var tab = (AtkResNode*)allTabs[i];
            if (tab == null) continue;
            SaveNode(tab);
            tab->ToggleVisibility(false);
        }

        for (var i = 0; i < spec.OtherTabNodeIds.Length; i++) {
            var tab = (AtkResNode*)allTabs[spec.BagTabNodeIds.Length + i];
            var position = positions[tabsNeeded + i];
            if (tab != null) MoveNode(tab, position.X, position.Y);
        }

        if (HidesCrystalTab(spec) && allTabs[spec.CrystalOnlyTab] is var crystalTab and not 0) {
            SaveNode((AtkResNode*)crystalTab);
            ((AtkResNode*)crystalTab)->ToggleVisibility(false);
        }

        // Combined key items take their tabs with them; the crystals go with an inventory.
        if (combinedKeyItems) {
            for (var i = spec.BagTabNodeIds.Length; i < allTabs.Count; i++) {
                var tab = (AtkResNode*)allTabs[i];
                if (tab == null) continue;
                SaveNode(tab);
                tab->ToggleVisibility(false);
            }
        }

        var tabIndex = CurrentTab(window);
        if (tabIndex >= tabsNeeded && tabIndex < spec.BagTabNodeIds.Length)
            SetTabWithoutRedirect(window, spec.Kind, tabsNeeded - 1);
        else if (HidesCrystalTab(spec) && tabIndex == spec.CrystalOnlyTab)
            SetTabWithoutRedirect(window, spec.Kind, crystalPlan!.Tab);
        else if (combinedKeyItems && tabIndex >= spec.BagTabNodeIds.Length)
            SetTabWithoutRedirect(window, spec.Kind, crystalPlan?.Tab ?? 0);
    }

    private bool HidesCrystalTab(WindowSpec spec) => crystalPlan != null && spec.CrystalOnlyTab >= 0;

    private void SetTabWithoutRedirect(AtkUnitBase* window, WindowKind kind, int tab) {
        if (kind == WindowKind.Normal) setTabHook!.Original((AddonInventory*)window, tab);
        else if (kind == WindowKind.Large) setTabLargeHook!.Original((AddonInventoryLarge*)window, tab);
        else ((AddonInventoryExpansion*)window)->SetTab(tab, false);
    }

    // The game shows a tab's grids again on tab change, including ones past the last page.
    private void HideUnusedGrids() {
        foreach (var patched in grids) {
            var grid = (AtkUnitBase*)patched.Grid;
            var unused = patched.Index >= gridsInUse || patched.ShownPage >= pageCount;
            if (!unused || grid->RootNode == null) continue;

            MoveOffscreen((ChildAddonInfo*)patched.Entry);
            if (!grid->RootNode->IsVisible()) continue;
            grid->RootNode->ToggleVisibility(false);
            hiddenByLayout.Add(patched.Grid);
        }
    }

    // A grid window with its nodes hidden still takes clicks meant for what's under it, like the search bar.
    private const short OffscreenPosition = -10000;

    private static void MoveOffscreen(ChildAddonInfo* entry) {
        if (entry == null) return;
        entry->PositionX = OffscreenPosition;
        entry->PositionY = OffscreenPosition;
    }

    // Top-level nodes right of the slots move, ones reaching that edge stretch. Applied by ShiftRight.
    private void PlanWidening(AtkUnitBase* window, float slotsRight) {
        rightOps.Clear();
        var root = window->RootNode;
        if (root == null) return;
        var oldWidth = root->Width;

        foreach (var childAddress in Children(root)) {
            var child = (AtkResNode*)childAddress;
            if (IsWindowFrame(window, child) || child->Width == 0) continue;
            var left = child->X;
            var right = left + child->Width;
            if (left >= slotsRight - 1) PlanRight(child, false);
            else if (right >= slotsRight - 4) PlanRight(child, true);
        }

        PlanRightAlignedText(window, slotsRight);
        PlanRight(root, true);
        if (window->WindowCollisionNode != null) PlanRight((AtkResNode*)window->WindowCollisionNode, true);

        var windowNode = window->WindowNode;
        if (windowNode == null) return;
        PlanRight((AtkResNode*)windowNode, true);
        if (windowNode->Component == null) return;
        var uld = &windowNode->Component->UldManager;
        for (var i = 0; i < uld->NodeListCount; i++) {
            var node = uld->NodeList[i];
            if (node == null || node == (AtkResNode*)window->WindowCollisionNode) continue;
            if (node->Width >= oldWidth - 40 && node->X <= 20) PlanRight(node, true);
            else if (node->X >= oldWidth / 2f) PlanRight(node, false); // the close button and right-edge pieces
        }
    }

    // Labels at the right edge, like the gil amount, move with it, also inside containers that stretch.
    private void PlanRightAlignedText(AtkUnitBase* window, float slotsRight) {
        var root = window->RootNode;
        var uld = &window->UldManager;
        for (var i = 0; i < uld->NodeListCount; i++) {
            var node = uld->NodeList[i];
            if (node == null || node->Type != NodeType.Text || IsInside(node, (AtkResNode*)window->WindowNode) || IsAddedByPlugin(node)) continue;
            var left = LocalX(node, root);
            if (left < root->Width / 2f || left + node->Width < slotsRight - 8 || HasRightMovedAncestor(node)) continue;

            rightOps.RemoveAll(op => op.Node == (nint)node);
            PlanRight(node, false);
        }
    }

    private bool HasRightMovedAncestor(AtkResNode* node) {
        for (var parent = node->ParentNode; parent != null; parent = parent->ParentNode)
            if (rightOps.Contains(((nint)parent, false))) return true;
        return false;
    }

    private void PlanRight(AtkResNode* node, bool stretch) {
        foreach (var (nodeAddress, _) in rightOps)
            if (nodeAddress == (nint)node) return;
        SaveNode(node);
        rightOps.Add(((nint)node, stretch));
    }

    private void ShiftRight(int amount) {
        if (amount == 0) return;
        foreach (var (nodeAddress, stretch) in rightOps) {
            var node = (AtkResNode*)nodeAddress;
            if (stretch) node->SetWidth((ushort)Math.Max(0, node->Width + amount));
            else node->SetPositionFloat(node->X + amount, node->Y);
        }
    }

    private void ShiftBottom(int amount) {
        if (amount == 0) return;
        foreach (var (nodeAddress, stretch) in bottomOps) {
            var node = (AtkResNode*)nodeAddress;
            if (stretch) node->SetHeight((ushort)Math.Max(0, node->Height + amount));
            else node->SetPositionFloat(node->X, node->Y + amount);
        }
    }

    private void Unpatch(bool restoreLayout, bool keepSlotNodes = false) {
        var window = patchedWindow;
        var spec = patchedSpec;
        if (!keepSlotNodes) DisposeSpareSlotNodes();

        foreach (var patched in grids) {
            var grid = (AtkUnitBase*)patched.Grid;
            // Ones past the last item were hidden, and the game never shows them again.
            foreach (var slot in patched.NativeSlots) {
                var owner = slot == 0 ? null : (AtkResNode*)((AtkComponentDragDrop*)slot)->OwnerNode;
                if (owner != null && !owner->IsVisible()) owner->ToggleVisibility(true);
            }
            for (var i = 0; i < patched.Nodes.Count; i++) {
                var node = patched.Nodes[i];
                var owner = (AtkResNode*)node.Component->OwnerNode;
                node.Component->DetachTooltip();
                if (patched.Wired && owner != null) {
                    foreach (var type in SlotEvents)
                        owner->RemoveEvent(type, (uint)(NativeSlotsPerPage + i), (AtkEventListener*)grid, false);
                }
                if (keepSlotNodes) {
                    node.IsVisible = false;
                    if (!spareSlotNodes.TryGetValue(patched.Grid, out var spares)) spareSlotNodes[patched.Grid] = spares = [];
                    spares.Add(node);
                }
                else DisposeSlotNode(node);
            }
            if (patched.Nodes.Count > 0 && restoreLayout) grid->UldManager.UpdateDrawNodeList();
        }

        if (restoreLayout) {
            foreach (var (entry, x, y) in Enumerable.Reverse(savedEntries)) {
                ((ChildAddonInfo*)entry)->PositionX = x;
                ((ChildAddonInfo*)entry)->PositionY = y;
            }
            foreach (var saved in savedNodes) {
                var node = (AtkResNode*)saved.Node;
                // The root's position is the window's, which can have been moved since.
                if (window == null || node != window->RootNode) node->SetPositionFloat(saved.X, saved.Y);
                node->SetWidth(saved.Width);
                node->SetHeight(saved.Height);
                node->ToggleVisibility(saved.Visible);
            }
        }

        var redraw = grids.Select(patched => patched.Grid).ToList();
        var wereHidden = hiddenByLayout.ToList();
        var crystals = crystalEntry == null ? null : crystalEntry->AtkUnitBase;
        if (restoreLayout && crystalsHiddenByLayout && crystals != null && crystals->RootNode != null)
            crystals->RootNode->ToggleVisibility(true);
        savedNodes.Clear();
        savedEntries.Clear();
        grids.Clear();
        hiddenByLayout.Clear();
        bottomOps.Clear();
        rightOps.Clear();
        reservedBottomSpace = 0;
        crystalEntry = null;
        crystalPlan = null;
        crystalsShown = false;
        appliedExtraSize = (0, 0);
        combinedKeyItems = false;
        crystalsHiddenByLayout = false;
        gridCells.Clear();
        keyItemGrids.Clear();
        footerAnchor = null;
        footerContent.Clear();
        patchedWindow = null;
        patchedSpec = null;
        lastTab = -1;

        if (!restoreLayout || window == null || spec == null) return;

        // Let the game show the tab's grids again.
        var tab = CurrentTab(window);
        if (spec.Kind == WindowKind.Expanded) {
            ((AddonInventoryExpansion*)window)->SetTab(tab, true);
        }
        else if (tab >= 0) {
            if (spec.Kind == WindowKind.Normal) ((AddonInventory*)window)->TabIndex = -1;
            else ((AddonInventoryLarge*)window)->TabIndex = -1;
            SetTabWithoutRedirect(window, spec.Kind, tab);
        }
        foreach (var gridAddress in wereHidden) {
            var grid = (AtkUnitBase*)gridAddress;
            if (grid->RootNode == null || grid->RootNode->IsVisible()) continue;
            var gridIndex = redraw.IndexOf(gridAddress);
            if (IsOnCurrentTab(spec, tab, gridIndex)) grid->RootNode->ToggleVisibility(true);
            else gridsToShowOnTheirTab.Add((gridAddress, gridIndex, (nint)window, spec));
        }

        RefreshGrids(redraw);
    }

    private void ShowGridsOnTheirTab() {
        for (var i = gridsToShowOnTheirTab.Count - 1; i >= 0; i--) {
            var (gridAddress, gridIndex, windowAddress, spec) = gridsToShowOnTheirTab[i];
            var window = (AtkUnitBase*)windowAddress;
            if (!window->IsVisible || !IsOnCurrentTab(spec, CurrentTab(window), gridIndex)) continue;

            gridsToShowOnTheirTab.RemoveAt(i);
            var grid = (AtkUnitBase*)gridAddress;
            // A grid the new layout doesn't use stays hidden.
            if (hiddenByLayout.Contains(gridAddress) || grid->RootNode == null || grid->RootNode->IsVisible()) continue;
            grid->RootNode->ToggleVisibility(true);
            RefreshGrids([gridAddress]);
        }
    }

    private static bool IsOnCurrentTab(WindowSpec spec, int tab, int gridIndex)
        => gridIndex >= 0 && (spec.Kind == WindowKind.Expanded ? tab == 0 : tab < spec.BagTabNodeIds.Length);

    // The icon's Texture points at its child image node's asset, which KamiToolKit frees before calling the
    // icon's Deinitialize, which then releases it again. Release it now, while it's valid, and clear it.
    private static void ReleaseIcon(AtkComponentIcon* icon) {
        if (icon == null) return;
        icon->UnloadIcon();
        icon->Texture = null;
    }

    private void OnPreFinalize(AddonEvent type, AddonArgs args) {
        var addon = (nint)args.Addon.Address;
        if (addon == resizeCornerWindow) RemoveResizeCorner();
        if (addon == lastFailedWindow) lastFailedWindow = 0;
        gridsToShowOnTheirTab.RemoveAll(pending => pending.Grid == addon || pending.Window == addon);
        if (spareSlotNodes.ContainsKey(addon)) DisposeSpareSlotNodes();
        if (!Active) return;

        if (addon == (nint)patchedWindow || grids.Any(patched => patched.Grid == addon)) {
            // The game frees these nodes next; nothing to restore.
            savedNodes.Clear();
            Unpatch(restoreLayout: false);
            return;
        }

        // A key item grid can close on its own; its nodes go with it and are planned again if it reopens.
        foreach (var keyItems in keyItemGrids) {
            if (keyItems.Grid != addon) continue;
            var freedNodes = keyItems.Slots.Select(slot => slot.Node).ToHashSet();
            savedNodes.RemoveAll(saved => freedNodes.Contains(saved.Node));
            var grid = (AtkUnitBase*)addon;
            savedNodes.RemoveAll(saved => saved.Node == (nint)grid->RootNode || saved.Node == (nint)grid->WindowCollisionNode);
            keyItems.Slots.Clear();
            keyItems.ShownSlots = -1;
            keyItems.Grid = 0;
        }
    }

    private void SaveNode(AtkResNode* node) {
        foreach (var saved in savedNodes)
            if (saved.Node == (nint)node) return;
        savedNodes.Add(((nint)node, node->X, node->Y, node->Width, node->Height, node->IsVisible()));
    }

    private void MoveNode(AtkResNode* node, float x, float y) {
        SaveNode(node);
        node->SetPositionFloat(x, y);
        if (recordingBottom) bottomOps.Add(((nint)node, false));
    }

    private void GrowNode(AtkResNode* node, int amount) {
        SaveNode(node);
        node->SetHeight((ushort)Math.Max(0, node->Height + amount));
        if (recordingBottom) bottomOps.Add(((nint)node, true));
    }

    private void ResizeNode(AtkResNode* node, int width, int height) {
        if (node == null) return;
        SaveNode(node);
        node->SetWidth((ushort)Math.Max(0, node->Width + width));
        node->SetHeight((ushort)Math.Max(0, node->Height + height));
    }

    private static float LocalX(AtkResNode* node, AtkResNode* root) {
        var x = 0f;
        for (var current = node; current != null && current != root; current = current->ParentNode) x += current->X;
        return x;
    }

    // Screen positions aren't set until the addon has been drawn.
    private static float LocalY(AtkResNode* node, AtkResNode* root) {
        var y = 0f;
        for (var current = node; current != null && current != root; current = current->ParentNode) y += current->Y;
        return y;
    }

    // Visible nodes, leaving out the root, collision nodes and backgrounds.
    private static (float Top, float Bottom, float Left, float Right) ContentBounds(AtkUnitBase* addon) {
        var root = addon->RootNode;
        float top = float.MaxValue, bottom = 0, left = float.MaxValue, right = 0;
        var uld = &addon->UldManager;
        for (var i = 0; i < uld->NodeListCount; i++) {
            var node = uld->NodeList[i];
            if (node == null || node == root || node->Type == NodeType.Collision || node->Height == 0) continue;
            if (node->Height >= root->Height * 0.9f) continue;
            var visible = true;
            for (var current = node; current != null && current != root; current = current->ParentNode)
                visible &= current->IsVisible();
            if (!visible) continue;

            var y = LocalY(node, root);
            top = Math.Min(top, y);
            bottom = Math.Max(bottom, y + node->Height);
            var x = LocalX(node, root);
            left = Math.Min(left, x);
            right = Math.Max(right, x + node->Width);
        }
        return top == float.MaxValue ? (0, root->Height, 0, root->Width) : (top, bottom, left, right);
    }

    private static bool IsInside(AtkResNode* node, AtkResNode* ancestor) {
        if (ancestor == null) return false;
        for (var parent = node->ParentNode; parent != null; parent = parent->ParentNode)
            if (parent == ancestor) return true;
        return false;
    }

    // Leaves out nodes plugins added, like the search bar, which place themselves.
    private static List<nint> Children(AtkResNode* parent) {
        var children = new List<nint>();
        for (var child = parent->ChildNode; child != null; child = child->PrevSiblingNode)
            if (!IsAddedByPlugin(child)) children.Add((nint)child);
        for (var child = parent->ChildNode == null ? null : parent->ChildNode->NextSiblingNode; child != null; child = child->NextSiblingNode)
            if (!IsAddedByPlugin(child)) children.Add((nint)child);
        return children;
    }

    private const uint FirstKamiToolKitNodeId = 100_000_000;

    private static bool IsAddedByPlugin(AtkResNode* node) {
        for (var current = node; current != null; current = current->ParentNode)
            if (current->NodeId >= FirstKamiToolKitNodeId) return true;
        return false;
    }

    private void RefreshPatchedGrids() => RefreshGrids(grids.Select(patched => patched.Grid).ToList());

    private void RefreshGrids(List<nint> gridList) {
        var numbers = AtkStage.Instance()->GetNumberArrayData();
        var strings = AtkStage.Instance()->GetStringArrayData();
        if (numbers == null || strings == null) return;

        foreach (var grid in gridList) {
            var addon = (AtkUnitBase*)grid;
            if (addon->IsReady) GridRequestedUpdateDetour((AddonInventoryGrid*)grid, numbers, strings);
        }
    }

    #endregion

    #region For other features

    public int LayoutGeneration { get; private set; }

    public event Action<nint>? LayingOut;

    public bool WillLayOut(AtkUnitBase* window) {
        if (window == null || (nint)window == lastFailedWindow) return false;
        var name = window->NameString;
        var spec = Windows.FirstOrDefault(spec => spec.AddonName == name);
        return spec != null;
    }

    public bool HasLaidOut(AtkUnitBase* window) => Active && patchedWindow == window;

    public int SlotsPerPage => slotsPerPage;

    public int PageCount => pageCount;

    public AtkResNode* FooterAnchor => Active ? footerAnchor : null;

    public bool TryGetSlotArea(out float left, out float right, out float bottom) {
        (left, right, bottom) = crystalsShown && crystalPlan != null ? crystalPlan.SlotArea : bagSlotArea;
        return Active;
    }

    public bool TryGetExtraContentBottom(out float bottom) {
        var crystalsBottom = Active && crystalsShown && crystalPlan != null && crystalEntry != null ? crystalEntry->PositionY + crystalPlan.ContentBottom : 0;
        var keyItemsBottom = Active && combinedKeyItems ? combinedKeyItemsBottom : 0;
        bottom = MathF.Max(crystalsBottom, keyItemsBottom);
        return bottom > 0;
    }

    public void ForEachSlot(InventoryLayoutSlotVisitor visit) {
        if (!Active) return;

        foreach (var patched in grids) {
            var grid = (AtkUnitBase*)patched.Grid;
            var page = patched.ShownPage;
            if (patched.Index >= gridsInUse || page < 0 || page >= pageCount || !grid->IsVisible || grid->RootNode == null || !grid->RootNode->IsVisible()) continue;

            for (var pageSlot = 0; pageSlot < slotsPerPage; pageSlot++) {
                var slot = patched.SlotAt(pageSlot);
                if (slot == null || slot->OwnerNode == null) continue;

                var node = (AtkResNode*)slot->OwnerNode;
                if (node->IsVisible()) visit(node, page * slotsPerPage + pageSlot);
            }
        }
    }

    public void ReserveBottomSpace(int height) {
        if (!Active || height == reservedBottomSpace) return;

        ShiftBottom(height - reservedBottomSpace);
        reservedBottomSpace = height;
    }

    #endregion

    #region Hooks

    private PatchedGrid? FindPatchedGrid(AddonInventoryGrid* grid) {
        foreach (var patched in grids)
            if (patched.Grid == (nint)grid && patched.Index < gridsInUse) return patched;
        return null;
    }

    private void SetTabDetour(AddonInventory* window, int tab) {
        setTabHook!.Original(window, RedirectHiddenTab((AtkUnitBase*)window, window->TabIndex, tab));
        if (Active && (AtkUnitBase*)window == patchedWindow) FollowTab();
    }

    private void SetTabLargeDetour(AddonInventoryLarge* window, int tab) {
        setTabLargeHook!.Original(window, RedirectHiddenTab((AtkUnitBase*)window, window->TabIndex, tab));
        if (Active && (AtkUnitBase*)window == patchedWindow) FollowTab();
    }

    // Cycling tabs with a keyboard or controller skips the hidden bag tabs, whichever way it goes.
    private int RedirectHiddenTab(AtkUnitBase* window, int currentTab, int tab) {
        if (!Active || window != patchedWindow || patchedSpec is not { } spec) return tab;

        var tabsNeeded = (pageCount + spec.GridCount - 1) / spec.GridCount;
        var hiddenBagTab = tab >= tabsNeeded && tab < spec.BagTabNodeIds.Length;
        var hiddenCrystalTab = HidesCrystalTab(spec) && tab == spec.CrystalOnlyTab;
        var hiddenKeyItemTab = combinedKeyItems && tab >= spec.BagTabNodeIds.Length;
        if (!hiddenBagTab && !hiddenCrystalTab && !hiddenKeyItemTab) return tab;

        // The crystals' tab is the last, so with it hidden only bag tabs are left.
        var otherTabsShown = combinedKeyItems ? 0 : spec.OtherTabNodeIds.Length - (HidesCrystalTab(spec) ? 1 : 0);
        if (otherTabsShown == 0) return currentTab == tabsNeeded - 1 ? 0 : tabsNeeded - 1;
        return currentTab == spec.BagTabNodeIds.Length ? tabsNeeded - 1 : spec.BagTabNodeIds.Length;
    }

    // The game draws a grid's 35 slots from its page of the item array. Each shown slot is drawn by the game as the
    // native slot holding the same item; slots past the native ones are KamiToolKit nodes, which the game's icon
    // and text functions mustn't touch, so they're drawn here.
    private void GridRequestedUpdateDetour(AddonInventoryGrid* grid, NumberArrayData** numbers, StringArrayData** strings) {
        var patched = Active ? FindPatchedGrid(grid) : null;
        if (patched == null) {
            gridUpdateHook!.Original(grid, numbers, strings);
            return;
        }

        var page = patched.ShownPage;
        if (page < 0 || page >= pageCount) return;

        var inventoryGrid = (InventoryGrid*)grid;
        var savedPage = inventoryGrid->Page;
        var savedSlots = stackalloc nint[NativeSlotsPerPage];
        for (var i = 0; i < NativeSlotsPerPage; i++) savedSlots[i] = (nint)inventoryGrid->Slots[i];

        try {
            for (var nativePage = 0; nativePage < TotalSlots / NativeSlotsPerPage; nativePage++) {
                var drawsAny = false;
                for (var i = 0; i < NativeSlotsPerPage; i++) inventoryGrid->Slots[i] = null;
                for (var pageSlot = 0; pageSlot < NativeSlotsPerPage; pageSlot++) {
                    var sorterIndex = page * slotsPerPage + pageSlot;
                    if (sorterIndex >= TotalSlots || sorterIndex / NativeSlotsPerPage != nativePage) continue;
                    inventoryGrid->Slots[sorterIndex % NativeSlotsPerPage] = (AtkComponentDragDrop*)patched.NativeSlots[pageSlot];
                    drawsAny = true;
                }
                if (!drawsAny) continue;

                inventoryGrid->Page = nativePage;
                gridUpdateHook!.Original(grid, numbers, strings);
            }
        }
        finally {
            inventoryGrid->Page = savedPage;
            for (var i = 0; i < NativeSlotsPerPage; i++) inventoryGrid->Slots[i] = (AtkComponentDragDrop*)savedSlots[i];
        }

        // Native slots past the last item hold nothing.
        for (var pageSlot = 0; pageSlot < NativeSlotsPerPage; pageSlot++) {
            var slot = (AtkComponentDragDrop*)patched.NativeSlots[pageSlot];
            if (slot != null && slot->OwnerNode != null)
                ((AtkResNode*)slot->OwnerNode)->ToggleVisibility(page * slotsPerPage + pageSlot < TotalSlots);
        }

        DrawExtraSlots(patched, page, numbers[NumberArrayInventory], strings[StringArrayInventory]);
    }

    private void DrawExtraSlots(PatchedGrid patched, int page, NumberArrayData* numbers, StringArrayData* strings) {
        if (numbers == null || strings == null || numbers->AtkArrayData.Size < TotalSlots * IntsPerItemEntry) return;

        var entries = (InventoryItemEntry*)numbers->IntArray;
        var dimsGlamourItems = ModesDimmingGlamourItems.Contains(((InventoryGrid*)patched.Grid)->Mode);
        var draggedIndex = DraggedSorterIndex();

        for (var extraIndex = 0; extraIndex < patched.Nodes.Count; extraIndex++) {
            var node = patched.Nodes[extraIndex];
            var sorterIndex = page * slotsPerPage + NativeSlotsPerPage + extraIndex;
            node.IsVisible = sorterIndex < TotalSlots;
            if (sorterIndex >= TotalSlots) continue;

            var name = sorterIndex < strings->AtkArrayData.Size ? strings->StringArray[sorterIndex].Value : null;
            DrawExtraSlot(patched, node, sorterIndex, &entries[sorterIndex], dimsGlamourItems, sorterIndex == draggedIndex, name);
        }
    }

    private static int DraggedSorterIndex() {
        var dragDrop = AtkStage.Instance()->DragDropManager;
        if (!dragDrop.IsDragging || dragDrop.DragDropS == null) return -1;

        var payload = dragDrop.DragDropS->AtkDragDropInterface.GetPayloadContainer();
        if (payload == null) return -1;
        var page = payload->Int1 - FirstInventoryUiContainer;
        return page is >= 0 and < TotalSlots / NativeSlotsPerPage ? page * NativeSlotsPerPage + payload->Int2 : -1;
    }

    private void DrawExtraSlot(PatchedGrid patched, DragDropNode extra, int sorterIndex, InventoryItemEntry* entry, bool dimsGlamourItems, bool beingDragged, byte* name) {
        var slot = extra.Component;
        setSlotDimmed(slot, (byte)(entry->IsDimmed ? 1 : 0));
        slot->Flags = entry->IsDimmed ? slot->Flags | DragDropFlag.Locked : slot->Flags & ~DragDropFlag.Locked;
        if (dimsGlamourItems && entry->MirageFlag != 0)
            setSlotDimmed(slot, 1);

        var dragDropInterface = &slot->AtkDragDropInterface;
        dragDropInterface->DragDropReferenceIndex = (short)sorterIndex;

        if (entry->IconId > 0) {
            // Same calls as the game's grid update.
            dragDropInterface->GetPayloadContainer();
            dragDropInterface->GetComponentNode();
            dragDropInterface->DragDropType = DragDropType.Item;
            extra.IconId = (uint)entry->IconId;
            extra.IconNode.IsVisible = !beingDragged;
            slot->Flags &= ~DragDropFlag.Locked;

            var tooltipArgs = new AtkTooltipManager.AtkTooltipArgs();
            tooltipArgs.Ctor();
            tooltipArgs.TextArgs.Text = name == null || *name == 0 ? (byte*)EmptyString : name;
            tooltipArgs.ItemArgs.Kind = FFXIVClientStructs.FFXIV.Client.Enums.DetailKind.InventoryItem;
            tooltipArgs.ItemArgs.InventoryType = (GameInventoryType)(FirstInventoryUiContainer + sorterIndex / NativeSlotsPerPage);
            tooltipArgs.ItemArgs.Slot = (short)(sorterIndex % NativeSlotsPerPage);
            slot->AttachTooltip(AtkTooltipType.Text | AtkTooltipType.Item, ((AtkUnitBase*)patched.Grid)->Id, &tooltipArgs);

            extra.QuantityString = entry->Quantity > 1 ? entry->Quantity.ToString() : string.Empty;
        }
        else {
            dragDropInterface->Cancel();
            extra.IconId = 0;
            extra.QuantityString = string.Empty;
            slot->DetachTooltip();
            slot->Flags |= DragDropFlag.Locked;
        }
    }

    // Clicks, drags and drops reach the game as the native slot with the same sorter index: its page and its slot
    // on that page, with that slot standing in for the one used so the drag preview shows the right item.
    private void GridReceiveEventDetour(AddonInventoryGrid* grid, AtkEventType type, int param, AtkEvent* atkEvent, AtkEventData* data) {
        var patched = Active && Array.IndexOf(RemappedSlotEvents, type) >= 0 ? FindPatchedGrid(grid) : null;
        if (patched == null) {
            gridEventHook!.Original(grid, type, param, atkEvent, data);
            return;
        }

        var page = patched.ShownPage;
        var sorterIndex = page * slotsPerPage + param;
        var slot = param >= 0 && param < slotsPerPage ? patched.SlotAt(param) : null;
        if (page < 0 || page >= pageCount || sorterIndex >= TotalSlots || slot == null) return;

        var inventoryGrid = (InventoryGrid*)grid;
        var nativeSlot = sorterIndex % NativeSlotsPerPage;
        var savedPage = inventoryGrid->Page;
        var savedSlot = inventoryGrid->Slots[nativeSlot];
        patched.PageDuringEvent = page;
        inventoryGrid->Page = sorterIndex / NativeSlotsPerPage;
        inventoryGrid->Slots[nativeSlot] = slot;
        try {
            gridEventHook!.Original(grid, type, nativeSlot, atkEvent, data);
        }
        finally {
            inventoryGrid->Slots[nativeSlot] = savedSlot;
            inventoryGrid->Page = savedPage;
            patched.PageDuringEvent = -1;
        }
    }

    #endregion

    public override void DrawDebug() {
        DebugTools.Check("Hooks created", gridUpdateHook != null && gridEventHook != null && setTabHook != null && setTabLargeHook != null);
        DebugTools.Check("Inventory window laid out", Active, lastPatchError.Length > 0 ? lastPatchError : null);
        DebugTools.Value("Window", Active ? patchedWindow->NameString : "-");
        DebugTools.Value("Layout", Active ? $"{pageCount} x {slotsPerPage} slots, {columns} columns, {rows} rows, {gridsInUse} grid(s) in use" : "-");
        DebugTools.Value("Footer anchor", footerAnchor == null ? "none" : $"node {footerAnchor->NodeId}");
        if (Active && patchedWindow->RootNode != null) {
            var root = patchedWindow->RootNode;
            DebugTools.Value("Window height", $"{root->Height}, slots end at {bagSlotArea.Bottom:0}, footer shows from {footerShownTop:0}, {reservedBottomSpace} kept for other features");
            foreach (var node in footerContent)
                DebugTools.Value($"Footer node {((AtkResNode*)node)->NodeId}", $"{((AtkResNode*)node)->Type} at {LocalY((AtkResNode*)node, root):0}, {(IsShown((AtkResNode*)node, root) ? "shown" : "empty or hidden")}");
        }
        DebugTools.Value("Crystals", crystalPlan == null ? "on their own tab" : $"tab {crystalPlan.Tab}, {(crystalsShown ? "shown" : "hidden")}, +{crystalPlan.ExtraWidth}x+{crystalPlan.ExtraHeight}px");
        DebugTools.Addon("Inventory");
        DebugTools.Addon("InventoryLarge");
        DebugTools.Addon("InventoryExpansion");
    }
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct InventoryWindowChildren {
    [FieldOffset(0x320)] public ChildAddonInfo* Grid;
    [FieldOffset(0x328)] public ChildAddonInfo* Crystals;
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct LargeInventoryWindowChildren {
    [FieldOffset(0x308)] public ChildAddonInfo* Grid0;
    [FieldOffset(0x310)] public ChildAddonInfo* Grid1;
    [FieldOffset(0x318)] public ChildAddonInfo* KeyItemGrid0;
    [FieldOffset(0x320)] public ChildAddonInfo* KeyItemGrid1;
    [FieldOffset(0x328)] public ChildAddonInfo* KeyItemGrid2;
    [FieldOffset(0x330)] public ChildAddonInfo* Crystals;
}

[StructLayout(LayoutKind.Explicit)]
internal struct ChildAddonIds {
    [FieldOffset(0x2C)] public int ChildId; // what the window's show-child call is given
}

// AddonInventoryGrid with the fields its update reads; ClientStructs only has the slots.
[StructLayout(LayoutKind.Explicit)]
internal unsafe struct InventoryGrid {
    [FieldOffset(0x000)] public AtkUnitBase AtkUnitBase;
    [FieldOffset(0x238)] private nint firstSlot; // 35
    [FieldOffset(0x350)] public int Page;
    [FieldOffset(0x354)] public int Mode; // from the window's setup values

    public AtkComponentDragDrop** Slots => (AtkComponentDragDrop**)System.Runtime.CompilerServices.Unsafe.AsPointer(ref firstSlot);
}

// One slot in the inventory number array (8): six ints per slot, all 140 slots in sort order.
[StructLayout(LayoutKind.Explicit, Size = 0x18)]
internal struct InventoryItemEntry {
    [FieldOffset(0x00)] public int IconId;
    [FieldOffset(0x0A)] public ushort Quantity;
    [FieldOffset(0x0D)] private byte dimmed;
    [FieldOffset(0x0F)] public byte MirageFlag;

    public readonly bool IsDimmed => dimmed != 0;
}
