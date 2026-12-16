using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Arrays;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Core.Enums;
using KamiToolKit.UI.Nodes.Components;
using PandorasBox.FeaturesSetup;
using PandorasBox.UI;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ChildAddonInfo = FFXIVClientStructs.FFXIV.Component.GUI.AtkAddonControl.ChildAddonInfo;
using GameInventoryType = FFXIVClientStructs.FFXIV.Client.Game.InventoryType;

namespace PandorasBox.Features.UI;

// A retainer's 175 slots as inventories of 35-175 slots in 5-15 columns, in both retainer windows.
// The (container 52+page, slot) -> sorter index translator is hooked for the new size. The fill only
// writes a 140-slot window, so it runs twice (sorter rotated by 140) into a 175-slot cache. Extra slots
// are KamiToolKit drag-drop nodes wired to the grid like the native ones.
public unsafe class RetainerLargerPages : Feature<RetainerLargerPages.Configs> {
    // Saved as numbers; don't renumber.
    public enum CrystalSide { Below = 0, Right = 1, Above = 2, Left = 3 }

    public class Configs : FeatureConfig {
        public int SlotsPerInventory = 45;
        public int Columns = NativeColumns;

        // Expanded window only.
        public int CrystalInventory = 4;
        public CrystalSide CrystalPosition = CrystalSide.Right;
    }

    private const int MaxColumns = 15;

    private static readonly (CrystalSide Side, string Label)[] SideChoices = [
        (CrystalSide.Above, "Above"),
        (CrystalSide.Below, "Below"),
        (CrystalSide.Left, "Left"),
        (CrystalSide.Right, "Right"),
    ];

    protected override DrawConfigDelegate DrawConfigTree => (ref bool hasChanged) => {
        // Apply on release, not on every step of a drag.
        ImGui.PushItemWidth(300);
        var slots = Math.Clamp(Config.SlotsPerInventory, NativeSlotsPerPage, TotalSlots);
        if (ImGui.SliderInt("Slots per inventory", ref slots, NativeSlotsPerPage, TotalSlots))
            Config.SlotsPerInventory = slots;
        if (ImGui.IsItemDeactivatedAfterEdit()) hasChanged = true;

        var columns = Math.Clamp(Config.Columns, NativeColumns, MaxColumns);
        if (ImGui.SliderInt("Columns", ref columns, NativeColumns, MaxColumns))
            Config.Columns = columns;
        if (ImGui.IsItemDeactivatedAfterEdit()) hasChanged = true;
        ImGui.PopItemWidth();

        var pages = PagesFor(slots);
        var lastPageSlots = TotalSlots - (pages - 1) * slots;
        var shape = pages == 1 ? $"1 inventory of {slots}"
            : lastPageSlots == slots ? $"{pages} inventories of {slots}"
            : $"{pages} inventories: {pages - 1} of {slots} and 1 of {lastPageSlots}";
        ImGui.TextUnformatted($"{shape}, {RowsFor(slots, columns)} rows of {columns}");

        ImGui.Spacing();
        ImGui.TextUnformatted("Crystals in the expanded retainer inventory");

        ImGui.TextUnformatted("Next to inventory");
        var chosenInventory = Math.Clamp(Config.CrystalInventory, 1, pages);
        for (var inventory = 1; inventory <= pages; inventory++) {
            ImGui.SameLine();
            if (Widgets.Chip($"###CrystalInventory{inventory}", $"{inventory}", chosenInventory == inventory)) {
                Config.CrystalInventory = inventory;
                hasChanged = true;
            }
        }

        ImGui.TextUnformatted("On its");
        foreach (var (side, label) in SideChoices) {
            ImGui.SameLine();
            if (Widgets.Chip($"###CrystalSide{side}", label, Config.CrystalPosition == side)) {
                Config.CrystalPosition = side;
                hasChanged = true;
            }
        }
    };

    protected override void ConfigChanged() {
        base.ConfigChanged();
        // Repatched on the next frame.
        if (Active) Unpatch(restoreLayout: true);
    }

    public override string Name => "Larger Retainer Inventory View";

    public override string Description => "Shows a retainer's 175 inventory slots in inventories of the size and number of columns you choose, instead of 5 inventories of 35, in both the normal and the expanded retainer inventory. Works best with the expanded retainer inventory view.";

    public override FeatureType FeatureType => FeatureType.UI;

    private const int NativeSlotsPerPage = 35;
    private const int NativeColumns = 5;
    private const int NativeRows = NativeSlotsPerPage / NativeColumns;
    private const int NativePages = 5;
    private const int TotalSlots = 175;
    private const int FirstRetainerUiContainer = 52;

    // The game's item arrays only hold this many slots at a time.
    private const int ArrayWindow = 140;
    private const int ItemArrayIntCount = 1 + ArrayWindow * 6; // header + 6-int entries
    private const int NameBufferSize = 256;

    // Normal window: tabs 0-4 are the item pages, tab 5 is crystals.
    private const int NormalCrystalTab = 5;

    // Expanded window: tab t shows grids 2t and 2t+1; tab 2 shows grid 4 and the crystals.
    private const int LargeGridCount = 5;
    private const int LargeGridsPerTab = 2;
    private const int LargeTabCount = 3;
    private const int LargeNativeCrystalTab = 2;

    private const int NumberArrayInventoryRetainer = 34;
    private const int StringArrayInventoryRetainer = 31;

    // A click with this button fires the grid's own callback instead of the item click handler.
    private const int GridCallbackMouseButton = 5;
    private const int GridSlotClickCallback = 3;
    private const uint ItemClickHandler = 30;
    private const int GridModeDimsGlamourItems = 1;

    private const int CrystalGap = 8;

    private static int PagesFor(int slotsPerPage) => (TotalSlots + slotsPerPage - 1) / slotsPerPage;
    private static int RowsFor(int slots, int columns) => (slots + columns - 1) / columns;

    private delegate byte UiSlotToStorageDelegate(nint agent, int* inventoryType, short* slot, int page, int pageSlot);
    private const string UiSlotToStorageSig = "48 89 5C 24 ?? 48 89 74 24 ?? 57 48 83 EC 20 48 8B 49 ?? 41 8B F9 49 8B D8 48 8B F2 48 8B 01 FF 90 ?? ?? ?? ?? 48 8B C8";

    private delegate void FillItemArraysDelegate(nint agent, NumberArrayData* numbers, StringArrayData* strings);
    private const string FillItemArraysSig = "4C 89 44 24 ?? 48 89 54 24 ?? 48 89 4C 24 ?? 53 55 56 57 41 54 41 55 41 56 41 57 48 81 EC A8 00 00 00";

    private delegate void GridRequestedUpdateDelegate(AtkUnitBase* grid, NumberArrayData** numbers, StringArrayData** strings);
    private const string GridRequestedUpdateSig = "4C 8B DC 49 89 4B ?? 57 41 54 48 81 EC 88 00 00 00";

    private delegate void GridReceiveEventDelegate(AtkUnitBase* grid, AtkEventType type, int param, AtkEvent* atkEvent, AtkEventData* data);
    private const string GridReceiveEventSig = "40 53 55 56 57 41 56 48 81 EC 90 00 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 ?? ?? ?? ?? 48 8B 9C 24";

    private const string SetSlotDimmedSig = "80 A1 ?? ?? ?? ?? ?? 0F B6 C2 C0 E0 04";
    private const string SetQuantityTextSig = "48 89 5C 24 ?? 48 89 74 24 ?? 57 48 83 EC 20 49 8B D8 0F B6 F2";
    private const string SetIconDyesSig = "48 85 C9 74 ?? 48 89 5C 24 ?? 48 89 74 24 ?? 57 48 83 EC 20 8B FA";

    private const string ShowChildSig = "48 89 5C 24 ?? 48 89 7C 24 ?? 41 54 41 56 41 57 48 83 EC 20 48 8B 79";
    private delegate* unmanaged<AtkAddonControl*, int, byte, byte, void> showChild;

    private void ShowChild(AtkAddonControl* control, ChildAddonInfo* child, bool hideOthers) {
        if (child != null && child->AtkUnitBase != null)
            showChild(control, child->AtkUnitBase->Id, (byte)(hideOthers ? 1 : 0), 0);
    }

    // AgentRetainer: opens InventoryRetainer or InventoryRetainerLarge, by UI config option 310.
    private const string OpenRetainerInventorySig = "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 41 56 41 57 48 81 EC E0 00 00 00 48 8B 05";
    private delegate* unmanaged<AgentInterface*, void> openRetainerInventory;

    // AgentInventory.Open; AgentRetainer.Show calls it as (4, 5, addon id, 0) to open the inventory beside its window.
    private const string OpenInventoryBesideSig = "48 89 5C 24 ?? 48 89 6C 24 ?? 56 57 41 54 41 56 41 57 48 83 EC 70 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 44 24 ?? 41 BE 04 00 00 00";
    private delegate* unmanaged<AgentInterface*, int, int, uint, byte, void> openInventoryBeside;

    private TextButtonNode? expandButton;
    private bool switchToExpanded;

    private delegate* unmanaged<AtkComponentDragDrop*, byte, void> setSlotDimmed;
    private delegate* unmanaged<uint, byte, AtkTextNode*, byte> setQuantityText;
    private delegate* unmanaged<AtkComponentIcon*, uint, uint, void> setIconDyes;

    private Hook<UiSlotToStorageDelegate>? uiSlotHook;
    private Hook<FillItemArraysDelegate>? fillHook;
    private Hook<GridRequestedUpdateDelegate>? gridUpdateHook;
    private Hook<GridReceiveEventDelegate>? gridEventHook;
    private Hook<AddonInventoryRetainer.Delegates.SetTab>? setTabHook;
    private Hook<AddonInventoryRetainerLarge.Delegates.SetTab>? setTabLargeHook;

    private static readonly AtkEventType[] SlotEvents = [AtkEventType.DragDropInsert, AtkEventType.DragDropClick, AtkEventType.DragDropBegin];
    private static readonly AtkEventType[] KamiSlotEvents = [AtkEventType.DragDropBegin, AtkEventType.DragDropInsert, AtkEventType.DragDropDiscard, AtkEventType.DragDropClick];
    private static readonly string[] WatchedAddons = ["InventoryRetainer", "InventoryRetainerLarge", "RetainerGrid", "RetainerGrid0", "RetainerGrid1", "RetainerGrid2", "RetainerGrid3", "RetainerGrid4"];

    private enum WindowKind { Normal, Large }

    private sealed class PatchedGrid {
        public nint Grid;
        public int Index;
        public readonly List<DragDropNode> Nodes = [];
        public bool Wired;
    }

    private int slotsPerPage = 45;
    private int columns = NativeColumns;
    private int pageCount = 4;
    private int rows = 9;
    private int lastRows = 8;
    private int extraWidth;
    private float slotRowPitch;
    private float slotColumnPitch;

    private WindowKind patchedWindowKind;
    private AtkUnitBase* patchedWindow;
    private readonly List<nint> hiddenGrids = [];
    private readonly List<PatchedGrid> grids = [];
    private readonly List<(nint Node, float X, float Y, ushort Width, ushort Height, bool Visible)> savedNodes = [];
    private nint lastFailedWindow;
    private string lastPatchError = "";
    private int cachedFills;

    private RetainerItemEntry* slotCache;
    private readonly nint[] nameCache = new nint[TotalSlots];

    private readonly (short X, short Y)[] gridPositions = new (short, short)[LargeGridCount];
    private int itemTabs;
    private int freedTabHeight; // the grids and crystals move up by it
    private ChildAddonInfo* crystalEntry;
    private (short X, short Y) crystalSavedPosition;
    private float crystalContentTop;
    private float crystalContentLeft;
    private float crystalContentBottom;
    private float crystalContentRight;
    private ushort crystalHeight; // gap plus contents, less any free rows
    private ushort crystalWidth;
    private ushort crystalSideHeight;
    private ushort crystalExtraWidth;
    private float slotHeight;
    private float slotWidth;
    private float slotOffsetX;
    private int crystalAnchorGrid;
    private CrystalSide crystalSide;
    private bool crystalShown;

    // Recorded so the window can be resized again by any amount.
    private readonly List<(nint Node, bool Stretch)> bottomOps = [];
    private readonly List<(nint Node, bool Stretch)> rightOps = [];
    private bool recordingBottom;

    private bool Active => patchedWindow != null;

    // The game passes an empty string, not null, as a tooltip's item name when it has none.
    private static readonly nint EmptyString = AllocEmptyString();

    private static nint AllocEmptyString() {
        var emptyString = Marshal.AllocHGlobal(1);
        *(byte*)emptyString = 0;
        return emptyString;
    }

    public override void Enable() {
        try {
            setSlotDimmed = (delegate* unmanaged<AtkComponentDragDrop*, byte, void>)Svc.SigScanner.ScanText(SetSlotDimmedSig);
            setQuantityText = (delegate* unmanaged<uint, byte, AtkTextNode*, byte>)Svc.SigScanner.ScanText(SetQuantityTextSig);
            setIconDyes = (delegate* unmanaged<AtkComponentIcon*, uint, uint, void>)Svc.SigScanner.ScanText(SetIconDyesSig);
            showChild = (delegate* unmanaged<AtkAddonControl*, int, byte, byte, void>)Svc.SigScanner.ScanText(ShowChildSig);
            openRetainerInventory = (delegate* unmanaged<AgentInterface*, void>)Svc.SigScanner.ScanText(OpenRetainerInventorySig);
            openInventoryBeside = (delegate* unmanaged<AgentInterface*, int, int, uint, byte, void>)Svc.SigScanner.ScanText(OpenInventoryBesideSig);

            uiSlotHook ??= Svc.Hook.HookFromSignature<UiSlotToStorageDelegate>(UiSlotToStorageSig, UiSlotToStorageDetour);
            fillHook ??= Svc.Hook.HookFromSignature<FillItemArraysDelegate>(FillItemArraysSig, FillItemArraysDetour);
            gridUpdateHook ??= Svc.Hook.HookFromSignature<GridRequestedUpdateDelegate>(GridRequestedUpdateSig, GridRequestedUpdateDetour);
            gridEventHook ??= Svc.Hook.HookFromSignature<GridReceiveEventDelegate>(GridReceiveEventSig, GridReceiveEventDetour);
            setTabHook ??= Svc.Hook.HookFromAddress<AddonInventoryRetainer.Delegates.SetTab>(AddonInventoryRetainer.MemberFunctionPointers.SetTab, SetTabDetour);
            setTabLargeHook ??= Svc.Hook.HookFromAddress<AddonInventoryRetainerLarge.Delegates.SetTab>(AddonInventoryRetainerLarge.MemberFunctionPointers.SetTab, SetTabLargeDetour);
        }
        catch (Exception ex) {
            Svc.Log.Error(ex, $"[{Name}] Couldn't find the game functions this needs; it may need updating for this patch.");
            FeatureDisabled = true;
            DisabledReason = "Game functions not found for this patch.";
            return;
        }

        if (slotCache == null) {
            slotCache = (RetainerItemEntry*)Marshal.AllocHGlobal(TotalSlots * sizeof(RetainerItemEntry));
            for (var i = 0; i < TotalSlots; i++)
                nameCache[i] = Marshal.AllocHGlobal(NameBufferSize);
        }
        ClearCache();

        Instance = this;
        uiSlotHook.Enable();
        fillHook.Enable();
        gridUpdateHook.Enable();
        gridEventHook.Enable();
        setTabHook.Enable();
        setTabLargeHook.Enable();

        Svc.Framework.Update += OnUpdate;
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, WatchedAddons, OnPreFinalize);
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostRequestedUpdate, "InventoryRetainerLarge", OnLargeRequestedUpdate);
        base.Enable();
    }

    public override void Disable() {
        if (Instance == this) Instance = null;
        Svc.Framework.Update -= OnUpdate;
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreFinalize, WatchedAddons, OnPreFinalize);
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostRequestedUpdate, "InventoryRetainerLarge", OnLargeRequestedUpdate);
        Unpatch(restoreLayout: true);
        uiSlotHook?.Disable();
        fillHook?.Disable();
        gridUpdateHook?.Disable();
        gridEventHook?.Disable();
        setTabHook?.Disable();
        setTabLargeHook?.Disable();
        base.Disable();
    }

    public override void Dispose() {
        uiSlotHook?.Dispose();
        fillHook?.Dispose();
        gridUpdateHook?.Dispose();
        gridEventHook?.Dispose();
        setTabHook?.Dispose();
        setTabLargeHook?.Dispose();

        if (slotCache != null) {
            Marshal.FreeHGlobal((nint)slotCache);
            slotCache = null;
            for (var i = 0; i < TotalSlots; i++) {
                if (nameCache[i] != 0) Marshal.FreeHGlobal(nameCache[i]);
                nameCache[i] = 0;
            }
        }
        base.Dispose();
    }

    private void ClearCache() {
        if (slotCache == null) return;
        new Span<RetainerItemEntry>(slotCache, TotalSlots).Clear();
        foreach (var name in nameCache)
            if (name != 0) *(byte*)name = 0;
    }

    #region Finding and patching the window

    private void OnUpdate(IFramework framework) {
        if (switchToExpanded) {
            switchToExpanded = false;
            SwitchToExpanded();
            return;
        }

        if (Active) {
            // The game re-shows these on tab change.
            foreach (var gridAddress in hiddenGrids) {
                var grid = (AtkUnitBase*)gridAddress;
                if (grid->RootNode != null && grid->RootNode->IsVisible())
                    grid->RootNode->ToggleVisibility(false);
            }
            return;
        }

        if (!TryFindWindow("InventoryRetainer", WindowKind.Normal))
            TryFindWindow("InventoryRetainerLarge", WindowKind.Large);
    }

    private bool TryFindWindow(string name, WindowKind windowKind) {
        var window = (AtkUnitBase*)Svc.GameGui.GetAddonByName(name).Address;
        if (window == null || !window->IsReady || !window->IsVisible) return false;
        if ((nint)window == lastFailedWindow) return true;

        var foundGrids = windowKind == WindowKind.Normal ? NormalGrids(window) : LargeGrids(window);
        if (foundGrids == null) {
            if (++framesWithoutGrids == FramesBeforeGridWarning)
                Svc.Log.Warning($"[{Name}] {name} is open but its grids weren't found or aren't ready: {DescribeGrids(window, windowKind)}");
            return true;
        }
        framesWithoutGrids = 0;

        if (!Patch(window, windowKind, foundGrids)) {
            Svc.Log.Warning($"[{Name}] Couldn't patch {name}: {lastPatchError}");
            lastFailedWindow = (nint)window;
            Unpatch(restoreLayout: true);
        }
        return true;
    }

    private const int FramesBeforeGridWarning = 120;
    private int framesWithoutGrids;

    private static string DescribeGrids(AtkUnitBase* window, WindowKind windowKind) {
        var parts = new List<string>();
        var count = windowKind == WindowKind.Normal ? 1 : LargeGridCount;
        for (var i = 0; i < count; i++) {
            var entry = windowKind == WindowKind.Normal ? AsRetainerWindow(window)->NormalItemGrid : GridEntry(window, i);
            var grid = entry == null ? null : entry->AtkUnitBase;
            parts.Add(grid == null ? $"#{i}: none" : $"#{i}: {grid->NameString} ready={grid->IsReady}");
        }
        return string.Join(", ", parts);
    }

    private static AtkUnitBase* GridFromEntry(ChildAddonInfo* entry, string expectedName) {
        var grid = entry == null ? null : entry->AtkUnitBase;
        if (grid == null || grid->NameString != expectedName || !grid->IsReady) return null;
        return grid;
    }

    private static List<nint>? NormalGrids(AtkUnitBase* window) {
        var grid = GridFromEntry(AsRetainerWindow(window)->NormalItemGrid, "RetainerGrid");
        return grid == null ? null : [(nint)grid];
    }

    private static List<nint>? LargeGrids(AtkUnitBase* window) {
        var list = new List<nint>();
        for (var i = 0; i < LargeGridCount; i++) {
            var grid = GridFromEntry(GridEntry(window, i), $"RetainerGrid{i}");
            if (grid == null) return null;
            list.Add((nint)grid);
        }
        return list;
    }

    private static RetainerWindow* AsRetainerWindow(AtkUnitBase* window) => (RetainerWindow*)window;
    private static RetainerGrid* AsRetainerGrid(AtkUnitBase* grid) => (RetainerGrid*)grid;

    private static AtkComponentDragDrop* NativeSlot(AtkUnitBase* grid, int index) => AsRetainerGrid(grid)->Slots[index];

    private static ChildAddonInfo* GridEntry(AtkUnitBase* window, int index) => AsRetainerWindow(window)->LargeGrids[index];

    private bool Patch(AtkUnitBase* window, WindowKind windowKind, List<nint> foundGrids) {
        lastPatchError = "";
        patchedWindowKind = windowKind;

        slotsPerPage = Math.Clamp(Config.SlotsPerInventory, NativeSlotsPerPage, TotalSlots);
        columns = Math.Clamp(Config.Columns, NativeColumns, MaxColumns);
        pageCount = PagesFor(slotsPerPage);
        rows = RowsFor(slotsPerPage, columns);
        lastRows = RowsFor(TotalSlots - (pageCount - 1) * slotsPerPage, columns);

        var measureGrid = (AtkUnitBase*)foundGrids[0];
        var first = NativeSlot(measureGrid, 0);
        var second = NativeSlot(measureGrid, 1);
        var nextRow = NativeSlot(measureGrid, NativeColumns);
        if (first == null || second == null || nextRow == null || first->OwnerNode == null || second->OwnerNode == null || nextRow->OwnerNode == null) {
            lastPatchError = "the grid's slot nodes weren't found.";
            return false;
        }

        var firstNode = (AtkResNode*)first->OwnerNode;
        var columnPitch = second->OwnerNode->AtkResNode.X - firstNode->X;
        var rowPitch = nextRow->OwnerNode->AtkResNode.Y - firstNode->Y;
        if (columnPitch <= 0 || rowPitch <= 0) {
            lastPatchError = $"unexpected slot layout (column pitch {columnPitch}, row pitch {rowPitch}).";
            return false;
        }
        slotRowPitch = rowPitch;
        slotColumnPitch = columnPitch;
        slotHeight = firstNode->Height;
        slotWidth = firstNode->Width;
        slotOffsetX = LocalX(firstNode, measureGrid->RootNode);

        // Negative with fewer than 7 rows.
        var extraHeight = (int)MathF.Round(rowPitch * (rows - NativeRows));
        extraWidth = (int)MathF.Round(columnPitch * (columns - NativeColumns));

        var nativeBottomScreenY = firstNode->ScreenY + ((NativeRows - 1) * rowPitch + firstNode->Height) * measureGrid->Scale;
        var lastRowTopScreenY = firstNode->ScreenY + (NativeRows - 1) * rowPitch * measureGrid->Scale;

        if (windowKind == WindowKind.Large) {
            for (var gridIndex = 0; gridIndex < LargeGridCount; gridIndex++) {
                var gridEntry = GridEntry(window, gridIndex);
                gridPositions[gridIndex] = gridEntry == null ? default : (gridEntry->PositionX, gridEntry->PositionY);
            }
        }
        var gridsRight = GridsRight(window, windowKind, foundGrids);

        ClearCache();

        var itemGrids = windowKind == WindowKind.Normal ? 1 : Math.Min(pageCount, LargeGridCount);
        for (var gridIndex = 0; gridIndex < itemGrids; gridIndex++) {
            var grid = (AtkUnitBase*)foundGrids[gridIndex];
            var patched = new PatchedGrid { Grid = (nint)grid, Index = gridIndex };
            grids.Add(patched);
            if (!LayOutSlots(grid, patched)) return false;

            // Also bounds hit-testing.
            ResizeNode(grid->RootNode, extraWidth, extraHeight);
            if (grid->WindowCollisionNode != null)
                ResizeNode((AtkResNode*)grid->WindowCollisionNode, extraWidth, extraHeight);
        }

        recordingBottom = true;
        try {
            if (!GrowWindow(window, nativeBottomScreenY, lastRowTopScreenY, extraHeight)) return false;
        }
        finally {
            recordingBottom = false;
        }

        var tabs = AsRetainerWindow(window)->Tabs;
        if (windowKind == WindowKind.Normal) {
            if (pageCount < NativePages && tabs[pageCount] != null && tabs[NormalCrystalTab] != null && tabs[pageCount]->OwnerNode != null && tabs[NormalCrystalTab]->OwnerNode != null) {
                var firstHidden = (AtkResNode*)tabs[pageCount]->OwnerNode;
                var (hiddenX, hiddenY) = (firstHidden->X, firstHidden->Y);
                for (var tabIndex = pageCount; tabIndex < NativePages; tabIndex++) {
                    if (tabs[tabIndex] == null || tabs[tabIndex]->OwnerNode == null) continue;
                    var tab = (AtkResNode*)tabs[tabIndex]->OwnerNode;
                    SaveNode(tab);
                    tab->ToggleVisibility(false);
                }
                MoveNode((AtkResNode*)tabs[NormalCrystalTab]->OwnerNode, hiddenX, hiddenY);
            }
        }
        else {
            PatchLargeTabs(window, foundGrids, tabs);
        }

        // The expanded window can also shrink, when no tab has a right-hand inventory.
        var permanentWidth = windowKind == WindowKind.Normal
            ? extraWidth
            : (int)MathF.Round(LargeSlotsRight() - gridsRight);
        PlanWidening(window, gridsRight);
        ShiftRight(permanentWidth);

        patchedWindow = window;

        if (windowKind == WindowKind.Large) {
            var large = (AddonInventoryRetainerLarge*)window;
            if (large->TabIndex >= itemTabs)
                setTabLargeHook!.Original(large, itemTabs - 1);
            ApplyLargeTabLayout();
        }
        else {
            var normal = (AddonInventoryRetainer*)window;
            if (normal->TabIndex >= pageCount && normal->TabIndex < NativePages)
                setTabHook!.Original(normal, pageCount - 1);
            AddExpandButton(window);
        }

        RefreshPatchedGrids();
        LayoutGeneration++;
        Svc.Log.Information($"[{Name}] Patched {window->NameString}: {pageCount} inventories of {slotsPerPage} in {columns} columns, {grids.Count} grid(s), pitch {columnPitch}x{rowPitch}, {(extraWidth >= 0 ? "+" : "")}{extraWidth}x{(extraHeight >= 0 ? "+" : "")}{extraHeight}px per grid.");
        return true;
    }

    private void PatchLargeTabs(AtkUnitBase* window, List<nint> foundGrids, AtkComponentRadioButton** tabs) {
        itemTabs = (Math.Min(pageCount, LargeGridCount) + LargeGridsPerTab - 1) / LargeGridsPerTab;
        freedTabHeight = 0;

        for (var gridIndex = pageCount; gridIndex < LargeGridCount; gridIndex++) {
            var grid = (AtkUnitBase*)foundGrids[gridIndex];
            hiddenGrids.Add((nint)grid);
            if (grid->RootNode != null) grid->RootNode->ToggleVisibility(false);
        }

        var entry = AsRetainerWindow(window)->LargeCrystalGrid;
        var crystalGrid = entry == null ? null : entry->AtkUnitBase;
        if (crystalGrid == null || crystalGrid->RootNode == null) {
            Svc.Log.Warning($"[{Name}] The expanded window's crystal grid wasn't found; leaving the crystals on their own tab.");
            itemTabs = LargeTabCount;
            return;
        }

        // A lone tab switches nothing, so hide it as well.
        for (var tabIndex = itemTabs == 1 ? 0 : itemTabs; tabIndex < LargeTabCount; tabIndex++) {
            if (tabs[tabIndex] == null || tabs[tabIndex]->OwnerNode == null) continue;
            var tab = (AtkResNode*)tabs[tabIndex]->OwnerNode;
            SaveNode(tab);
            tab->ToggleVisibility(false);
        }
        if (itemTabs == 1) CloseTabSpace(window, (AtkUnitBase*)foundGrids[0], tabs[0]);

        crystalEntry = entry;
        crystalSavedPosition = (entry->PositionX, entry->PositionY);
        // Grid windows are much taller than their contents.
        var (top, bottom, left, right) = ContentBounds(crystalGrid);
        crystalContentTop = top;
        crystalContentLeft = left;
        crystalContentBottom = bottom;
        crystalContentRight = right;
        crystalAnchorGrid = Math.Clamp(Config.CrystalInventory, 1, Math.Min(pageCount, LargeGridCount)) - 1;
        crystalSide = Config.CrystalPosition;

        var freeRows = rows - (crystalAnchorGrid == pageCount - 1 ? lastRows : rows);
        crystalHeight = (ushort)Math.Max(0, MathF.Round(CrystalGap + bottom - top - freeRows * slotRowPitch));
        crystalWidth = (ushort)Math.Max(0, MathF.Round(CrystalGap + right - left));
        // Few rows shrink the window, so crystals at the side can overhang the grids.
        var gridSlotsHeight = (rows - 1) * slotRowPitch + slotHeight;
        crystalSideHeight = (ushort)Math.Max(0, MathF.Round(bottom - top - gridSlotsHeight));

        var tabRight = CrystalX() + crystalContentRight;
        var anchorTab = crystalAnchorGrid / LargeGridsPerTab;
        for (var gridIndex = anchorTab * LargeGridsPerTab; gridIndex < (anchorTab + 1) * LargeGridsPerTab && gridIndex < pageCount; gridIndex++)
            tabRight = Math.Max(tabRight, SlotsRight(gridIndex) + CrystalShiftX(gridIndex));
        crystalExtraWidth = (ushort)Math.Max(0, MathF.Round(tabRight - LargeSlotsRight()));

        Svc.Log.Debug($"[{Name}] Crystal grid: window {crystalGrid->RootNode->Width}x{crystalGrid->RootNode->Height}, contents X {left:0.#}-{right:0.#} Y {top:0.#}-{bottom:0.#}; {crystalSide} of inventory {crystalAnchorGrid + 1}, extra {crystalExtraWidth}x{CrystalExtraHeight}");
    }

    // Moves the slots up to where the tab's top was, taking along what sits between, and shortens the window.
    private void CloseTabSpace(AtkUnitBase* window, AtkUnitBase* grid, AtkComponentRadioButton* tab) {
        var root = window->RootNode;
        var first = NativeSlot(grid, 0);
        if (root == null || tab == null || tab->OwnerNode == null || grid->RootNode == null || first == null || first->OwnerNode == null) return;
        var tabNode = (AtkResNode*)tab->OwnerNode;
        var tabTop = LocalY(tabNode, root);
        var slotsTop = gridPositions[0].Y + LocalY((AtkResNode*)first->OwnerNode, grid->RootNode);
        freedTabHeight = (int)MathF.Round(slotsTop - tabTop);
        if (freedTabHeight <= 0) {
            freedTabHeight = 0;
            return;
        }

        foreach (var childAddress in Children(root)) {
            var child = (AtkResNode*)childAddress;
            if (child == (AtkResNode*)window->WindowNode || child == (AtkResNode*)window->WindowCollisionNode) continue;
            if (child->Y < tabTop - 1 || child->Y >= slotsTop) continue;
            var stretched = bottomOps.Contains(((nint)child, true));
            MoveNode(child, child->X, child->Y - freedTabHeight);
            // ShiftBottom below shortens it, but its bottom should only move by freedTabHeight.
            if (stretched) GrowNode(child, freedTabHeight);
        }
        ShiftBottom(-freedTabHeight);
    }

    // Expanded window; excludes any shift aside for the crystals.
    private float SlotsRight(int gridIndex)
        => gridPositions[gridIndex].X + gridIndex % LargeGridsPerTab * extraWidth + slotOffsetX + (columns - 1) * slotColumnPitch + slotWidth;

    private float SlotsLeft(int gridIndex) => gridPositions[gridIndex].X + gridIndex % LargeGridsPerTab * extraWidth + slotOffsetX;

    private float LargeSlotsRight() {
        var right = 0f;
        for (var gridIndex = 0; gridIndex < Math.Min(pageCount, LargeGridCount); gridIndex++)
            right = Math.Max(right, SlotsRight(gridIndex));
        return right;
    }

    private int CrystalShiftX(int gridIndex) {
        if (gridIndex / LargeGridsPerTab != crystalAnchorGrid / LargeGridsPerTab) return 0;
        var column = gridIndex % LargeGridsPerTab;
        var anchorColumn = crystalAnchorGrid % LargeGridsPerTab;
        return (crystalSide == CrystalSide.Left && column >= anchorColumn) || (crystalSide == CrystalSide.Right && column > anchorColumn) ? crystalWidth : 0;
    }

    private float CrystalX() {
        var slotsLeft = SlotsLeft(crystalAnchorGrid);
        var slotsRight = SlotsRight(crystalAnchorGrid);
        return crystalSide switch {
            CrystalSide.Right => slotsRight + CrystalGap - crystalContentLeft,
            CrystalSide.Left => slotsLeft - crystalContentLeft,
            // Align with the window's nearer edge.
            _ => crystalAnchorGrid % LargeGridsPerTab == 0 ? slotsLeft - crystalContentLeft : slotsRight - crystalContentRight,
        };
    }

    private ushort CrystalExtraHeight => crystalSide is CrystalSide.Right or CrystalSide.Left ? crystalSideHeight : crystalHeight;

    private float GridsRight(AtkUnitBase* window, WindowKind windowKind, List<nint> foundGrids) {
        var entry = windowKind == WindowKind.Normal
            ? AsRetainerWindow(window)->NormalItemGrid
            : GridEntry(window, LargeGridsPerTab - 1);
        var grid = windowKind == WindowKind.Normal ? (AtkUnitBase*)foundGrids[0] : (AtkUnitBase*)foundGrids[LargeGridsPerTab - 1];
        var first = grid == null ? null : NativeSlot(grid, 0);
        if (entry == null || grid == null || grid->RootNode == null || first == null || first->OwnerNode == null)
            return window->RootNode == null ? 0 : window->RootNode->Width - 20;
        var firstSlot = (AtkResNode*)first->OwnerNode;
        return entry->PositionX + LocalX(firstSlot, grid->RootNode) + (NativeColumns - 1) * slotColumnPitch + firstSlot->Width;
    }

    private bool LayOutSlots(AtkUnitBase* grid, PatchedGrid patched) {
        var first = NativeSlot(grid, 0);
        if (first == null || first->OwnerNode == null || first->OwnerNode->AtkResNode.ParentNode == null) {
            lastPatchError = $"grid {patched.Index + 1}'s slot nodes weren't found.";
            return false;
        }
        var firstNode = (AtkResNode*)first->OwnerNode;
        var (originX, originY) = (firstNode->X, firstNode->Y);
        Vector2 SlotPosition(int i) => new(originX + i % columns * slotColumnPitch, originY + i / columns * slotRowPitch);

        // Saved even when unmoved, so visibility is restored.
        for (var i = 0; i < NativeSlotsPerPage; i++) {
            var slot = NativeSlot(grid, i);
            if (slot == null || slot->OwnerNode == null) continue;
            var node = (AtkResNode*)slot->OwnerNode;
            var position = SlotPosition(i);
            SaveNode(node);
            node->SetPositionFloat(position.X, position.Y);
        }

        patched.Wired = true;
        for (var slotIndex = NativeSlotsPerPage; slotIndex < slotsPerPage; slotIndex++) {
            var node = new DragDropNode {
                Size = new Vector2(firstNode->Width, firstNode->Height),
                Position = SlotPosition(slotIndex),
                NodeId = (uint)(1000 + slotIndex),
            };
            node.AttachNode(firstNode->ParentNode, NodePosition.AsLastChild);
            foreach (var type in KamiSlotEvents)
                node.RemoveEvent(type);

            var component = node.Component;
            component->AcceptedType = first->AcceptedType;
            component->InputMode = first->InputMode;
            component->Flags = first->Flags | DragDropFlag.Locked;
            component->AtkDragDropInterface.DragDropType = first->AtkDragDropInterface.DragDropType;
            component->AtkDragDropInterface.DragDropReferenceIndex = (short)slotIndex;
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

    private bool GrowWindow(AtkUnitBase* window, float nativeBottomScreenY, float lastRowTopScreenY, int extraHeight) {
        var root = window->RootNode;
        if (root == null) {
            lastPatchError = "the window's root node wasn't found.";
            return false;
        }

        var oldHeight = root->Height;
        var scale = window->Scale;
        var threshold = nativeBottomScreenY - 1;

        foreach (var childAddress in Children(root)) {
            var child = (AtkResNode*)childAddress;
            if (child == (AtkResNode*)window->WindowNode || child == (AtkResNode*)window->WindowCollisionNode) continue;
            var bottom = child->ScreenY + child->Height * scale;
            // Must start above the last row, or the slot count label gets stretched.
            if (child->ScreenY < lastRowTopScreenY && bottom >= nativeBottomScreenY - 4)
                GrowNode(child, extraHeight);
        }

        // Footer labels sit in containers that start above the grids, so check every node; skip ones whose parent moves.
        var uld = &window->UldManager;
        for (var i = 0; i < uld->NodeListCount; i++) {
            var node = uld->NodeList[i];
            if (node == null || node == root) continue;
            if (node == (AtkResNode*)window->WindowNode || node == (AtkResNode*)window->WindowCollisionNode) continue;
            if (node->ScreenY < threshold) continue;

            var parent = node->ParentNode;
            if (parent != null && parent != root && parent->ScreenY >= threshold) continue;
            if (IsInside(node, (AtkResNode*)window->WindowNode)) continue;

            MoveNode(node, node->X, node->Y + extraHeight);
        }

        MoveFooter(window, lastRowTopScreenY, extraHeight);

        GrowNode(root, extraHeight);
        if (window->WindowCollisionNode != null)
            GrowNode((AtkResNode*)window->WindowCollisionNode, extraHeight);
        if (window->WindowNode != null)
            GrowWindowFrame(window, oldHeight, extraHeight);
        return true;
    }

    // Normal window: next to the footer button.
    private void AddExpandButton(AtkUnitBase* window) {
        var footerButton = AsRetainerWindow(window)->FooterButton;
        if (footerButton == null || footerButton->OwnerNode == null || footerButton->OwnerNode->AtkResNode.ParentNode == null) return;
        var anchorNode = (AtkResNode*)footerButton->OwnerNode;

        expandButton = new TextButtonNode {
            String = "Expand",
            Size = new Vector2(80, anchorNode->Height),
            Position = new Vector2(anchorNode->X + anchorNode->Width + 4, anchorNode->Y),
            TextTooltip = "Switch to the expanded retainer inventory (also changes the game's own setting for it)",
            OnClick = () => switchToExpanded = true,
        };
        expandButton.AttachNode(anchorNode->ParentNode, NodePosition.AsLastChild);
        window->UldManager.UpdateDrawNodeList();
    }

    // The game only picks the window size when it opens the window, so set it and reopen. Close(false)
    // skips the close callback, which would end the retainer session.
    private void SwitchToExpanded() {
        var window = patchedWindow;
        var agent = AgentModule.Instance()->GetAgentByInternalId(AgentId.Retainer);
        if (window == null || patchedWindowKind != WindowKind.Normal || agent == null || agent->AddonId != window->Id) return;

        Svc.GameConfig.Set(Dalamud.Game.Config.UiConfigOption.ItemInventryRetainerWindowSizeType, 1u);
        window->Close(false);
        openRetainerInventory(agent);

        var inventory = AgentModule.Instance()->GetAgentByInternalId(AgentId.Inventory);
        if (inventory != null && agent->AddonId != 0)
            openInventoryBeside(inventory, 4, 5, agent->AddonId, 0);
    }

    private void Unpatch(bool restoreLayout) {
        var window = patchedWindow;

        if (expandButton != null) {
            expandButton.Dispose();
            expandButton = null;
            if (window != null && restoreLayout) window->UldManager.UpdateDrawNodeList();
        }

        if (patchedWindowKind == WindowKind.Large && window != null && restoreLayout) {
            if (crystalEntry != null) {
                crystalEntry->PositionX = crystalSavedPosition.X;
                crystalEntry->PositionY = crystalSavedPosition.Y;
            }
            for (var gridIndex = 0; gridIndex < LargeGridCount; gridIndex++) {
                var gridEntry = GridEntry(window, gridIndex);
                if (gridEntry == null) continue;
                gridEntry->PositionX = gridPositions[gridIndex].X;
                gridEntry->PositionY = gridPositions[gridIndex].Y;
            }
        }

        foreach (var patched in grids) {
            var grid = (AtkUnitBase*)patched.Grid;
            for (var i = 0; i < patched.Nodes.Count; i++) {
                var node = patched.Nodes[i];
                var owner = (AtkResNode*)node.Component->OwnerNode;
                node.Component->DetachTooltip();
                ReleaseIcon(node.Component->AtkComponentIcon);
                if (patched.Wired && owner != null) {
                    foreach (var type in SlotEvents)
                        owner->RemoveEvent(type, (uint)(NativeSlotsPerPage + i), (AtkEventListener*)grid, false);
                }
                node.Dispose();
            }
            if (patched.Nodes.Count > 0) grid->UldManager.UpdateDrawNodeList();
        }

        if (restoreLayout) {
            foreach (var saved in savedNodes) {
                var node = (AtkResNode*)saved.Node;
                node->SetPositionFloat(saved.X, saved.Y);
                node->SetWidth(saved.Width);
                node->SetHeight(saved.Height);
                node->ToggleVisibility(saved.Visible);
            }
        }
        savedNodes.Clear();

        var redraw = new List<nint>();
        foreach (var patched in grids) redraw.Add(patched.Grid);
        var wasHidden = new List<nint>(hiddenGrids);
        var wasLarge = patchedWindowKind == WindowKind.Large;
        grids.Clear();
        hiddenGrids.Clear();
        crystalEntry = null;
        freedTabHeight = 0;
        crystalShown = false;
        bottomOps.Clear();
        rightOps.Clear();
        reservedBottomSpace = 0;
        patchedWindow = null;

        if (!restoreLayout || window == null) return;

        if (wasLarge) {
            // Let the game show and hide the tab's children.
            var large = (AddonInventoryRetainerLarge*)window;
            var tab = large->TabIndex;
            large->TabIndex = -1;
            setTabLargeHook!.Original(large, tab);
            foreach (var gridAddress in wasHidden) {
                var grid = (AtkUnitBase*)gridAddress;
                for (var gridIndex = 0; gridIndex < LargeGridCount; gridIndex++) {
                    var gridEntry = GridEntry(window, gridIndex);
                    if (gridEntry != null && gridEntry->AtkUnitBase == grid && grid->RootNode != null)
                        grid->RootNode->ToggleVisibility(gridIndex / LargeGridsPerTab == tab);
                }
            }
        }

        RefreshGrids(redraw);
    }

    // The icon's Texture points at its child image node's asset, which KamiToolKit frees before calling the
    // icon's Deinitialize, which then releases it again. Release it now, while it's valid, and clear it.
    private static void ReleaseIcon(AtkComponentIcon* icon) {
        if (icon == null) return;
        icon->UnloadIcon();
        icon->Texture = null;
    }

    private void OnPreFinalize(AddonEvent type, AddonArgs args) {
        var addon = (nint)args.Addon.Address;
        if (addon == lastFailedWindow) lastFailedWindow = 0;
        if (!Active) return;

        var isPatchedAddon = addon == (nint)patchedWindow || hiddenGrids.Contains(addon);
        foreach (var patched in grids)
            isPatchedAddon |= addon == patched.Grid;

        if (isPatchedAddon) {
            // The game frees these nodes next; nothing to restore.
            savedNodes.Clear();
            Unpatch(restoreLayout: false);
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

    private void GrowNode(AtkResNode* node, int extraHeight) {
        SaveNode(node);
        node->SetHeight((ushort)Math.Max(0, node->Height + extraHeight));
        if (recordingBottom) bottomOps.Add(((nint)node, true));
    }

    private void ResizeNode(AtkResNode* node, int extraWidth, int extraHeight) {
        if (node == null) return;
        SaveNode(node);
        node->SetWidth((ushort)Math.Max(0, node->Width + extraWidth));
        node->SetHeight((ushort)Math.Max(0, node->Height + extraHeight));
    }

    private void ShiftBottom(int amount) {
        if (amount == 0) return;
        foreach (var (nodeAddress, stretch) in bottomOps) {
            var node = (AtkResNode*)nodeAddress;
            if (stretch) node->SetHeight((ushort)Math.Max(0, node->Height + amount));
            else node->SetPositionFloat(node->X, node->Y + amount);
        }
    }

    // Top-level nodes right of the grids move, ones reaching the edge stretch. Applied by ShiftRight.
    private void PlanWidening(AtkUnitBase* window, float gridsRight) {
        rightOps.Clear();
        var root = window->RootNode;
        if (root == null) return;
        var oldWidth = root->Width;
        if (gridsRight <= 0) gridsRight = oldWidth - 20;

        foreach (var childAddress in Children(root)) {
            var child = (AtkResNode*)childAddress;
            if (child == (AtkResNode*)window->WindowNode || child == (AtkResNode*)window->WindowCollisionNode) continue;
            if (child->Width == 0) continue;
            var left = child->X;
            var right = left + child->Width;
            if (left >= gridsRight - 1) PlanRight(child, false);
            else if (right >= gridsRight - 4) PlanRight(child, true);
        }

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

    private void ApplyLargeTabLayout() {
        if (!Active || patchedWindowKind != WindowKind.Large) return;
        var window = patchedWindow;
        var tab = ((AddonInventoryRetainerLarge*)window)->TabIndex;
        var show = crystalEntry != null && tab == crystalAnchorGrid / LargeGridsPerTab;
        for (var gridIndex = 0; gridIndex < LargeGridCount; gridIndex++) {
            var gridEntry = GridEntry(window, gridIndex);
            if (gridEntry == null) continue;
            gridEntry->PositionX = (short)(gridPositions[gridIndex].X + gridIndex % LargeGridsPerTab * extraWidth);
            gridEntry->PositionY = (short)(gridPositions[gridIndex].Y - freedTabHeight);
            if (!show) continue;
            gridEntry->PositionX += (short)CrystalShiftX(gridIndex);
            if (crystalSide == CrystalSide.Above && gridIndex == crystalAnchorGrid)
                gridEntry->PositionY += (short)CrystalFullHeight;
        }

        if (crystalEntry == null) return;
        var control = &((AddonInventoryRetainerLarge*)window)->AddonControl;

        if (show) {
            var entry = GridEntry(window, crystalAnchorGrid);
            var grid = entry == null ? null : entry->AtkUnitBase;
            var first = grid == null ? null : NativeSlot(grid, 0);
            if (grid != null && grid->RootNode != null && first != null && first->OwnerNode != null) {
                var firstSlot = (AtkResNode*)first->OwnerNode;
                var anchorRows = crystalAnchorGrid == pageCount - 1 ? lastRows : rows;
                var slotsTop = gridPositions[crystalAnchorGrid].Y - freedTabHeight + LocalY(firstSlot, grid->RootNode);
                var slotsBottom = slotsTop + (anchorRows - 1) * slotRowPitch + firstSlot->Height;
                var y = crystalSide == CrystalSide.Below ? slotsBottom + CrystalGap - crystalContentTop : slotsTop - crystalContentTop;
                crystalEntry->PositionX = (short)MathF.Round(CrystalX());
                crystalEntry->PositionY = (short)MathF.Round(y);
            }
            ShowChild(control, crystalEntry, hideOthers: false);
            RedrawCrystals();
        }
        else if (tab == LargeNativeCrystalTab) {
            // With 5 inventories the crystals' tab is back; show only inventory 5 there.
            ShowChild(control, GridEntry(window, LargeGridCount - 1), hideOthers: true);
        }

        if (show != crystalShown) {
            var sign = show ? 1 : -1;
            ShiftRight(sign * crystalExtraWidth);
            ShiftBottom(sign * CrystalExtraHeight);
            crystalShown = show;
        }
    }

    private ushort CrystalFullHeight => (ushort)Math.Max(0, MathF.Round(CrystalGap + crystalContentBottom - crystalContentTop));

    private static float LocalX(AtkResNode* node, AtkResNode* root) {
        var x = 0f;
        for (var current = node; current != null && current != root; current = current->ParentNode)
            x += current->X;
        return x;
    }

    // Screen positions aren't set until the addon has been drawn.
    private static float LocalY(AtkResNode* node, AtkResNode* root) {
        var y = 0f;
        for (var current = node; current != null && current != root; current = current->ParentNode)
            y += current->Y;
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

    // The window doesn't redraw the crystals off their own tab.
    private void RedrawCrystals() {
        var grid = crystalEntry == null ? null : crystalEntry->AtkUnitBase;
        if (grid == null || !grid->IsReady) return;
        var stage = AtkStage.Instance();
        grid->OnRequestedUpdate(stage->GetNumberArrayData(), stage->GetStringArrayData());
    }

    private void OnLargeRequestedUpdate(AddonEvent type, AddonArgs args) {
        if (Active && crystalShown && (nint)args.Addon.Address == (nint)patchedWindow)
            RedrawCrystals();
    }

    private void GrowWindowFrame(AtkUnitBase* window, ushort oldHeight, int extraHeight) {
        var windowNode = window->WindowNode;
        GrowNode((AtkResNode*)windowNode, extraHeight);
        var component = windowNode->Component;
        if (component == null) return;

        var uld = &component->UldManager;
        for (var i = 0; i < uld->NodeListCount; i++) {
            var node = uld->NodeList[i];
            if (node == null || node == (AtkResNode*)window->WindowCollisionNode) continue;
            if (node->Height >= oldHeight - 40 && node->Y <= 20)
                GrowNode(node, extraHeight);
            else if (node->Y >= oldHeight / 2f)
                MoveNode(node, node->X, node->Y + extraHeight);
        }
    }

    // Labels level with the last row, which GrowWindow's rule misses.
    private void MoveFooter(AtkUnitBase* window, float lastRowTopScreenY, int extraHeight) {
        var scale = window->Scale;
        var retainerWindow = AsRetainerWindow(window);
        var footerButton = retainerWindow->FooterButton;
        var footerNodes = new[] {
            (AtkResNode*)retainerWindow->UsedSlotsText,
            (AtkResNode*)retainerWindow->GilText,
            footerButton == null || footerButton->OwnerNode == null ? null : (AtkResNode*)footerButton->OwnerNode,
        };
        foreach (var node in footerNodes) {
            if (node == null) continue;

            var bottom = node->ScreenY + node->Height * scale;
            if (HasMoved(node) || bottom <= lastRowTopScreenY) continue;
            MoveNode(node, node->X, node->Y + extraHeight);
        }
    }

    private bool HasMoved(AtkResNode* node) {
        for (var current = node; current != null; current = current->ParentNode) {
            foreach (var saved in savedNodes) {
                if (saved.Node != (nint)current) continue;
                if (current->Y != saved.Y) return true;
            }
        }
        return false;
    }

    private static bool IsInside(AtkResNode* node, AtkResNode* ancestor) {
        if (ancestor == null) return false;
        for (var parent = node->ParentNode; parent != null; parent = parent->ParentNode)
            if (parent == ancestor) return true;
        return false;
    }

    private static List<nint> Children(AtkResNode* parent) {
        var children = new List<nint>();
        for (var child = parent->ChildNode; child != null; child = child->PrevSiblingNode)
            children.Add((nint)child);
        for (var child = parent->ChildNode == null ? null : parent->ChildNode->NextSiblingNode; child != null; child = child->NextSiblingNode)
            children.Add((nint)child);
        return children;
    }

    private void RefreshPatchedGrids() {
        var list = new List<nint>();
        foreach (var patched in grids) list.Add(patched.Grid);
        RefreshGrids(list);
    }

    private void RefreshGrids(List<nint> gridList) {
        var agent = (nint)AgentModule.Instance()->GetAgentByInternalId(AgentId.Retainer);
        var numbers = AtkStage.Instance()->GetNumberArrayData();
        var strings = AtkStage.Instance()->GetStringArrayData();
        if (agent == 0 || numbers == null || strings == null) return;

        FillItemArraysDetour(agent, numbers[NumberArrayInventoryRetainer], strings[StringArrayInventoryRetainer]);
        foreach (var grid in gridList)
            GridRequestedUpdateDetour((AtkUnitBase*)grid, numbers, strings);
    }

    #endregion

    #region For other features

    // Set while enabled; other features use it to fit in with this one's layout.
    internal static RetainerLargerPages? Instance { get; private set; }

    internal delegate void SlotVisitor(AtkResNode* slotNode, int sorterIndex);

    private int reservedBottomSpace;

    /// <summary>Changes whenever a window is laid out again, which undoes anything reserved in it.</summary>
    internal int LayoutGeneration { get; private set; }

    /// <summary>False once laying out the window has failed, so it's left as the game made it.</summary>
    internal bool WillLayOut(AtkUnitBase* window) => (nint)window != lastFailedWindow;

    internal bool HasLaidOut(AtkUnitBase* window) => Active && patchedWindow == window;

    internal int SlotsPerPage => slotsPerPage;

    internal int PageCount => pageCount;

    /// <summary>The slot count text, which leads the footer when it moves.</summary>
    internal AtkResNode* FooterAnchor => Active ? (AtkResNode*)AsRetainerWindow(patchedWindow)->UsedSlotsText : null;

    /// <summary>The bottom of the crystals in the window's coordinates, when they're shown with the inventories.</summary>
    internal bool TryGetCrystalsBottom(out float bottom) {
        bottom = Active && crystalShown && crystalEntry != null ? crystalEntry->PositionY + crystalContentBottom : 0;
        return Active && crystalShown && crystalEntry != null;
    }

    internal void ForEachSlot(SlotVisitor visit) {
        if (!Active) return;

        foreach (var patched in grids) {
            var grid = (AtkUnitBase*)patched.Grid;
            var page = PageOf(patched);
            if (page < 0 || !grid->IsVisible || grid->RootNode == null || !grid->RootNode->IsVisible()) continue;

            for (var slotIndex = 0; slotIndex < slotsPerPage; slotIndex++) {
                var slot = slotIndex < NativeSlotsPerPage
                    ? NativeSlot(grid, slotIndex)
                    : slotIndex - NativeSlotsPerPage < patched.Nodes.Count ? patched.Nodes[slotIndex - NativeSlotsPerPage].Component : null;
                if (slot == null || slot->OwnerNode == null) continue;

                var node = (AtkResNode*)slot->OwnerNode;
                if (node->IsVisible()) visit(node, page * slotsPerPage + slotIndex);
            }
        }
    }

    /// <summary>
    /// Keeps <paramref name="height"/> free between the inventories and the footer. It moves with the footer as
    /// tabs change, and is given back when the window is laid out again.
    /// </summary>
    internal void ReserveBottomSpace(int height) {
        if (!Active || height == reservedBottomSpace) return;

        ShiftBottom(height - reservedBottomSpace);
        reservedBottomSpace = height;
    }

    #endregion

    #region Hooks

    private PatchedGrid? FindPatchedGrid(AtkUnitBase* grid) {
        foreach (var patched in grids)
            if (patched.Grid == (nint)grid) return patched;
        return null;
    }

    private int PageOf(PatchedGrid patched) {
        if (patchedWindowKind == WindowKind.Normal) {
            var page = AsRetainerGrid((AtkUnitBase*)patched.Grid)->Page;
            return page >= 0 && page < pageCount ? page : -1;
        }
        return patched.Index;
    }

    private static ItemOrderModuleSorter* RetainerSorter() {
        var module = ItemOrderModule.Instance();
        return module == null ? null : module->GetActiveRetainerSorter();
    }

    private byte UiSlotToStorageDetour(nint agent, int* inventoryType, short* slot, int page, int pageSlot) {
        if (!Active)
            return uiSlotHook!.Original(agent, inventoryType, slot, page, pageSlot);

        var sorter = RetainerSorter();
        if (sorter == null) return 0;

        *inventoryType = (int)GameInventoryType.Invalid;
        if (page < 0 || page >= pageCount || pageSlot < 0 || pageSlot >= slotsPerPage) return 0;

        var index = page * slotsPerPage + pageSlot;
        if (index >= sorter->Items.LongCount) return 0;

        var entry = sorter->Items[index].Value;
        if (entry == null) return 0;

        *inventoryType = (int)sorter->InventoryType + entry->Page;
        *slot = (short)entry->Slot;
        return 1;
    }

    // Filling again with the sorter rotated by 140 covers all 175 slots; the second fill leaves the
    // arrays as the game expects them.
    private void FillItemArraysDetour(nint agent, NumberArrayData* numbers, StringArrayData* strings) {
        var sorter = Active ? RetainerSorter() : null;
        if (sorter == null || slotCache == null || numbers == null || strings == null
            || sorter->Items.LongCount != TotalSlots || numbers->AtkArrayData.Size < ItemArrayIntCount) {
            fillHook!.Original(agent, numbers, strings);
            return;
        }

        Rotate(sorter, ArrayWindow);
        try {
            fillHook!.Original(agent, numbers, strings);
        }
        finally {
            Rotate(sorter, TotalSlots - ArrayWindow);
        }
        CacheFill(numbers, strings, ArrayWindow);

        fillHook!.Original(agent, numbers, strings);
        CacheFill(numbers, strings, 0);
        cachedFills++;
    }

    private static InventoryRetainerNumberArray* AsItemArray(NumberArrayData* numbers) => (InventoryRetainerNumberArray*)numbers->IntArray;

    private static RetainerItemEntry* ItemEntries(NumberArrayData* numbers)
        => (RetainerItemEntry*)Unsafe.AsPointer(ref AsItemArray(numbers)->Items[0]);

    private void CacheFill(NumberArrayData* numbers, StringArrayData* strings, int rotation) {
        var entries = ItemEntries(numbers);
        var start = AsItemArray(numbers)->FirstTabIndex * NativeSlotsPerPage;
        for (var entryIndex = 0; entryIndex < ArrayWindow && start + entryIndex < TotalSlots; entryIndex++) {
            var index = (rotation + start + entryIndex) % TotalSlots;
            slotCache[index] = entries[entryIndex];

            var target = (byte*)nameCache[index];
            var source = entryIndex < strings->AtkArrayData.Size ? strings->StringArray[entryIndex].Value : null;
            var length = 0;
            if (source != null)
                while (length < NameBufferSize - 1 && source[length] != 0) length++;
            if (length > 0) Buffer.MemoryCopy(source, target, NameBufferSize, length);
            target[length] = 0;
        }
    }

    private static void Rotate(ItemOrderModuleSorter* sorter, int by) {
        var count = (int)sorter->Items.LongCount;
        if (count == 0 || by % count == 0) return;
        var items = (nint*)sorter->Items.First;
        var copy = new nint[count];
        for (var i = 0; i < count; i++)
            copy[i] = items[(i + by) % count];
        for (var i = 0; i < count; i++)
            items[i] = copy[i];
    }

    private void SetTabDetour(AddonInventoryRetainer* window, int tab) {
        if (!Active || (AtkUnitBase*)window != patchedWindow) {
            setTabHook!.Original(window, tab);
            return;
        }

        if (tab >= pageCount && tab < NativePages)
            tab = window->TabIndex == NormalCrystalTab ? pageCount - 1 : NormalCrystalTab;

        setTabHook!.Original(window, tab);
        RefreshPatchedGrids();
    }

    private void SetTabLargeDetour(AddonInventoryRetainerLarge* window, int tab) {
        var isPatchedWindow = Active && (AtkUnitBase*)window == patchedWindow;

        if (isPatchedWindow && tab >= itemTabs)
            tab = window->TabIndex == itemTabs - 1 ? 0 : itemTabs - 1;

        setTabLargeHook!.Original(window, tab);
        if (!isPatchedWindow) return;

        foreach (var gridAddress in hiddenGrids) {
            var grid = (AtkUnitBase*)gridAddress;
            if (grid->RootNode != null) grid->RootNode->ToggleVisibility(false);
        }
        ApplyLargeTabLayout();
        RefreshPatchedGrids();
    }

    private void GridRequestedUpdateDetour(AtkUnitBase* grid, NumberArrayData** numbers, StringArrayData** strings) {
        if (!Active) {
            gridUpdateHook!.Original(grid, numbers, strings);
            return;
        }

        var patched = FindPatchedGrid(grid);
        if (patched == null) {
            if (!hiddenGrids.Contains((nint)grid)) gridUpdateHook!.Original(grid, numbers, strings);
            return;
        }

        var page = PageOf(patched);
        if (page < 0 || slotCache == null) return;
        var dimsGlamourItems = AsRetainerGrid(grid)->Mode == GridModeDimsGlamourItems;

        var draggedSlot = -1;
        var dragging = AtkStage.Instance()->DragDropManager.DragDropS;
        if (AtkStage.Instance()->DragDropManager.IsDragging && dragging != null) {
            var payload = dragging->AtkDragDropInterface.GetPayloadContainer();
            if (payload != null && payload->Int1 == FirstRetainerUiContainer + page)
                draggedSlot = payload->Int2;
        }

        for (var i = 0; i < slotsPerPage; i++) {
            DragDropNode? extra = null;
            AtkComponentDragDrop* slot;
            if (i < NativeSlotsPerPage) slot = NativeSlot(grid, i);
            else {
                if (i - NativeSlotsPerPage >= patched.Nodes.Count) continue;
                extra = patched.Nodes[i - NativeSlotsPerPage];
                slot = extra.Component;
            }
            if (slot == null) continue;

            var index = page * slotsPerPage + i;
            var exists = index < TotalSlots;
            if (extra != null) extra.IsVisible = exists;
            else if (slot->OwnerNode != null) ((AtkResNode*)slot->OwnerNode)->ToggleVisibility(exists);
            if (!exists) continue;

            DrawSlot(grid, slot, extra, page, i, &slotCache[index], dimsGlamourItems, i == draggedSlot, (byte*)nameCache[index]);
        }
    }

    // The game's texture loader must not touch KamiToolKit nodes, or disposing them releases its texture.
    private void DrawSlot(AtkUnitBase* grid, AtkComponentDragDrop* slot, DragDropNode? extra, int page, int index, RetainerItemEntry* entry, bool dimsGlamourItems, bool beingDragged, byte* name) {
        setSlotDimmed(slot, (byte)(entry->IsDimmed ? 1 : 0));
        slot->Flags = entry->IsDimmed ? slot->Flags | DragDropFlag.Locked : slot->Flags & ~DragDropFlag.Locked;
        if (dimsGlamourItems && entry->MirageFlag != 0)
            setSlotDimmed(slot, 1);

        slot->AtkDragDropInterface.DragDropReferenceIndex = (short)(page * slotsPerPage + index);

        var dragDropInterface = &slot->AtkDragDropInterface;
        var icon = slot->AtkComponentIcon;
        var iconNode = icon == null ? null : (AtkResNode*)icon->OwnerNode;

        if (entry->IconId > 0) {
            // Same calls as the game's grid update.
            dragDropInterface->GetPayloadContainer();
            dragDropInterface->GetComponentNode();
            dragDropInterface->DragDropType = DragDropType.Item;
            if (extra != null) {
                extra.IconId = (uint)entry->IconId;
                extra.IconNode.IsVisible = !beingDragged;
            }
            else {
                slot->LoadIcon((uint)entry->IconId);
                if (iconNode != null) iconNode->ToggleVisibility(!beingDragged);
            }
            slot->Flags &= ~DragDropFlag.Locked;

            var tooltipArgs = new AtkTooltipManager.AtkTooltipArgs();
            tooltipArgs.Ctor();
            tooltipArgs.TextArgs.Text = name == null || *name == 0 ? (byte*)EmptyString : name;
            tooltipArgs.ItemArgs.Kind = FFXIVClientStructs.FFXIV.Client.Enums.DetailKind.InventoryItem;
            tooltipArgs.ItemArgs.InventoryType = (GameInventoryType)(FirstRetainerUiContainer + page);
            tooltipArgs.ItemArgs.Slot = (short)index;
            slot->AttachTooltip(AtkTooltipType.Text | AtkTooltipType.Item, grid->Id, &tooltipArgs);

            if (extra != null) {
                extra.QuantityString = entry->Quantity > 1 ? entry->Quantity.ToString() : string.Empty;
            }
            else if (icon != null) {
                setQuantityText(entry->Quantity, entry->ItemType, icon->QuantityText);
                setIconDyes(icon, entry->Dye1, entry->Dye2);
            }
        }
        else {
            dragDropInterface->Cancel();
            if (extra != null) {
                extra.IconId = 0;
                extra.QuantityString = string.Empty;
            }
            else {
                slot->LoadIcon(0);
                if (iconNode != null) iconNode->ToggleVisibility(false);
            }
            slot->DetachTooltip();
            slot->Flags |= DragDropFlag.Locked;
        }
    }

    private void GridReceiveEventDetour(AtkUnitBase* grid, AtkEventType type, int param, AtkEvent* atkEvent, AtkEventData* data) {
        var patched = Active ? FindPatchedGrid(grid) : null;
        if (patched == null) {
            gridEventHook!.Original(grid, type, param, atkEvent, data);
            return;
        }

        var page = PageOf(patched);
        switch (type) {
            case AtkEventType.DragDropClick:
                // The game uses reference index % 35.
                if (page >= 0) HandleSlotClick(grid, page, param, data);
                return;

            case AtkEventType.DragDropBegin:
                if (page >= 0) BeginDrag(grid, page, param, type, atkEvent, data);
                return;

            default:
                gridEventHook!.Original(grid, type, param, atkEvent, data);
                return;
        }
    }

    // The game reads the preview's dyes from its 35-slot array layout; point it at entry 0 holding this
    // slot's dyes, then fix the payloads.
    private void BeginDrag(AtkUnitBase* grid, int page, int param, AtkEventType type, AtkEvent* atkEvent, AtkEventData* data) {
        var numbers = AtkStage.Instance()->GetNumberArrayData()[NumberArrayInventoryRetainer];
        var entries = numbers == null ? null : ItemEntries(numbers);
        var retainerGrid = AsRetainerGrid(grid);
        var index = page * slotsPerPage + param;
        var savedPage = retainerGrid->Page;
        uint savedDye1 = 0, savedDye2 = 0;
        var swapsFirstEntryDyes = entries != null && slotCache != null && index < TotalSlots;
        if (swapsFirstEntryDyes) {
            savedDye1 = entries[0].Dye1;
            savedDye2 = entries[0].Dye2;
            entries[0].Dye1 = slotCache[index].Dye1;
            entries[0].Dye2 = slotCache[index].Dye2;
            retainerGrid->Page = AsItemArray(numbers)->FirstTabIndex;
        }
        try {
            gridEventHook!.Original(grid, type, entries == null ? param : 0, atkEvent, data);
        }
        finally {
            retainerGrid->Page = savedPage;
            if (swapsFirstEntryDyes) {
                entries[0].Dye1 = savedDye1;
                entries[0].Dye2 = savedDye2;
            }
        }

        var dragDrop = atkEvent->Node == null ? null : atkEvent->Node->GetAsAtkComponentDragDrop();
        var payload = dragDrop == null ? null : dragDrop->AtkDragDropInterface.GetPayloadContainer();
        if (payload != null) {
            payload->Int1 = FirstRetainerUiContainer + page;
            payload->Int2 = param;
        }
        // The preview copied the payload before it was fixed.
        var preview = AtkStage.Instance()->DragDropManager.DragDropS;
        var previewPayload = preview == null ? null : preview->AtkDragDropInterface.GetPayloadContainer();
        if (previewPayload != null) {
            previewPayload->Int1 = FirstRetainerUiContainer + page;
            previewPayload->Int2 = param;
        }
    }

    private static void HandleSlotClick(AtkUnitBase* grid, int page, int slot, AtkEventData* data) {
        var dragDropInterface = data->DragDropData.DragDropInterface;
        if (dragDropInterface != null) {
            var component = (AtkComponentDragDrop*)dragDropInterface->GetComponent();
            if ((component->Flags & DragDropFlag.Locked) != 0) return;
        }

        var container = (uint)(FirstRetainerUiContainer + page);

        if (data->DragDropData.MouseButtonId == GridCallbackMouseButton) {
            const int callbackValueCount = 4;
            var callbackValues = stackalloc AtkValue[callbackValueCount];
            for (var i = 0; i < callbackValueCount; i++) callbackValues[i] = default;
            callbackValues[0].Type = AtkValueType.Int;
            callbackValues[0].Int = GridSlotClickCallback;
            callbackValues[1].Type = AtkValueType.UInt;
            callbackValues[1].UInt = grid->Id;
            callbackValues[2].Type = AtkValueType.UInt;
            callbackValues[2].UInt = container;
            callbackValues[3].Type = AtkValueType.UInt;
            callbackValues[3].UInt = (uint)slot;
            grid->FireCallback(callbackValueCount, callbackValues, true);
            return;
        }

        const int handlerArgCount = 5;
        var handlerArgs = stackalloc AtkValue[handlerArgCount];
        for (var i = 0; i < handlerArgCount; i++) handlerArgs[i] = default;
        handlerArgs[0].Type = AtkValueType.UInt;
        handlerArgs[0].UInt = container;
        handlerArgs[1].Type = AtkValueType.UInt;
        handlerArgs[1].UInt = (uint)slot;
        handlerArgs[2].Type = AtkValueType.UInt;
        handlerArgs[2].UInt = (uint)((byte)data->DragDropData.MouseModifier & 1);
        handlerArgs[3].Type = AtkValueType.UInt;
        handlerArgs[3].UInt = grid->HostId != 0 ? grid->HostId : grid->Id;

        AtkValue result;
        AtkStage.Instance()->AtkExternalInterface->CallHandler(&result, ItemClickHandler, handlerArgCount, handlerArgs);
        result.Dtor();
    }

    #endregion

    public override void DrawDebug() {
        DebugTools.Check("Hooks created", uiSlotHook != null && fillHook != null && gridUpdateHook != null && gridEventHook != null && setTabHook != null && setTabLargeHook != null);
        DebugTools.Check("Retainer window patched", Active, lastPatchError.Length > 0 ? lastPatchError : null);
        DebugTools.Value("Window", Active ? patchedWindow->NameString : "-");
        DebugTools.Value("Layout", Active ? $"{pageCount} x {slotsPerPage} slots, {columns} columns, {rows} rows (last {lastRows})" : "-");
        DebugTools.Value("Patched grids", grids.Count);
        DebugTools.Value("Hidden grids", hiddenGrids.Count);
        DebugTools.Value("Cached array fills", cachedFills);
        var sorter = RetainerSorter();
        DebugTools.Value("Retainer order list entries", sorter == null ? "no retainer open" : sorter->Items.LongCount);
        DebugTools.Addon("InventoryRetainer");
        DebugTools.Addon("InventoryRetainerLarge");
    }
}

// InventoryRetainer and InventoryRetainerLarge share the fields up to the tabs.
[StructLayout(LayoutKind.Explicit)]
public unsafe struct RetainerWindow {
    [FieldOffset(0x240)] public AtkTextNode* UsedSlotsText;
    [FieldOffset(0x248)] public AtkTextNode* GilText;
    [FieldOffset(0x250)] public AtkComponentButton* FooterButton;
    [FieldOffset(0x258)] private nint firstTab; // 6 normal, 3 expanded

    [FieldOffset(0x2E8)] public ChildAddonInfo* NormalItemGrid;
    [FieldOffset(0x2D0)] private nint firstLargeGrid; // 5
    [FieldOffset(0x2F8)] public ChildAddonInfo* LargeCrystalGrid;

    public AtkComponentRadioButton** Tabs => (AtkComponentRadioButton**)Unsafe.AsPointer(ref firstTab);
    public ChildAddonInfo** LargeGrids => (ChildAddonInfo**)Unsafe.AsPointer(ref firstLargeGrid);
}

[StructLayout(LayoutKind.Explicit)]
public unsafe struct RetainerGrid {
    [FieldOffset(0x238)] private nint firstSlot; // 35
    [FieldOffset(0x350)] public int Page;
    [FieldOffset(0x354)] public int Mode; // from the window's setup values

    public AtkComponentDragDrop** Slots => (AtkComponentDragDrop**)Unsafe.AsPointer(ref firstSlot);
}

// One item in InventoryRetainerNumberArray; ClientStructs' InventoryItemNumberArray lacks the dimmed byte.
[StructLayout(LayoutKind.Explicit, Size = 0x18)]
public struct RetainerItemEntry {
    [FieldOffset(0x00)] public int IconId;
    [FieldOffset(0x0A)] public ushort Quantity;
    [FieldOffset(0x0C)] public byte ItemType;
    [FieldOffset(0x0D)] private byte dimmed;
    [FieldOffset(0x0F)] public byte MirageFlag;
    [FieldOffset(0x10)] public uint Dye1;
    [FieldOffset(0x14)] public uint Dye2;

    public readonly bool IsDimmed => dimmed != 0;
}
