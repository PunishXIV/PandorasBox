using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Graphics;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Core.Enums;
using KamiToolKit.UI.Nodes;
using ContextMenu = KamiToolKit.UI.ContextMenu.ContextMenu;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using PandorasBox.UI;
using static ECommons.GenericHelpers;
using Strings = PandorasBox.Resources.Features.UI.UIStrings;

namespace PandorasBox.Features.UI;

public unsafe class Desynth : Feature<Desynth.Configs> {
    public override string Name => Strings.Desynth_Name;

    public override string Description => Strings.Desynth_Description;

    public override FeatureType FeatureType => FeatureType.UI;

    public enum QualityFilter {
        All,
        NormalQualityOnly,
        HighQualityOnly,
    }

    public class Configs : FeatureConfig {
        public QualityFilter Quality = QualityFilter.All;

        public bool SkipGearsetItems = true;

        public bool GuaranteeNqResults = false;

        // Item ids Desynth All never touches, whatever their quality.
        public HashSet<uint> BlockedItems = [];
    }

    private const string SelectorAddon = "SalvageItemSelector";
    private const byte RightMouseButtonId = 1;

    private AddonButton? button;

    internal bool Desynthing { get; private set; } = false;

    // Slots whose desynth didn't go through this run, so the loop moves on instead of retrying them forever.
    private readonly HashSet<(InventoryType, int)> failedSlots = [];
    private (InventoryType Inventory, int Slot, uint ItemId, int Quantity)? lastAttempt;

    private ContextMenu? contextMenu;
    private bool blockWindowOpen;

    private GameProgressWindow? progressWindow;
    private int desynthedCount;

    public override void Enable() {
        button?.Dispose();
        button = new AddonButton(SelectorAddon, addon => addon->GetNodeById(6), AddonButton.Placement.RightOfAnchor,
            label: () => IsMounted ? Strings.Desynth_DismountToDesynth : NeedsFallbackAbort ? Strings.Desynth_DesynthingClickToAbort : Strings.Desynth_DesynthAll,
            onClick: OnButtonClick,
            enabled: () => !IsMounted && (!Desynthing || NeedsFallbackAbort),
            pressThroughWhen: () => NeedsFallbackAbort,
            onUpdate: UpdateColumn);
        button.Enable();
        contextMenu = new ContextMenu();
        progressWindow = new GameProgressWindow(Strings.Desynth_DesynthAll, Strings.Desynth_EndDesynthesis, AbortDesynth);
        Svc.PluginInterface.UiBuilder.Draw += DrawBlockWindow;
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, SelectorAddon, OnSelectorSetup);
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, SelectorAddon, OnSelectorFinalize);
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PreReceiveEvent, SelectorAddon, OnSelectorReceiveEvent);
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, StackDialogAddon, HideStackDialog);
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PreDraw, StackDialogAddon, HideStackDialog);
        if (TryGetAddonByName<AtkUnitBase>(SelectorAddon, out var open))
            AttachColumn(open);
        base.Enable();
    }

    private void OnSelectorSetup(AddonEvent type, AddonArgs args) {
        AttachColumn((AtkUnitBase*)args.Addon.Address);
    }

    // The game is about to free the window and everything in it, so only our side needs cleaning up.
    private void OnSelectorFinalize(AddonEvent type, AddonArgs args) => DetachColumn(null);

    // The game treats a right click on a list row like a left click and starts a desynth, so those are stopped here
    // and answered with our context menu instead.
    private void OnSelectorReceiveEvent(AddonEvent type, AddonArgs args) {
        if (args is not AddonReceiveEventArgs eventArgs) return;

        var eventType = (AtkEventType)eventArgs.AtkEventType;
        if (eventType is not (AtkEventType.ListItemClick or AtkEventType.ListItemDoubleClick or AtkEventType.ListItemSelect)) return;

        var data = (AtkEventData*)eventArgs.AtkEventData;
        if (data == null || data->ListItemData.MouseButtonId != RightMouseButtonId) return;

        args.PreventOriginal();

        var index = data->ListItemData.SelectedIndex;
        Svc.Log.Debug($"[{Name}] swallowed right click on list item {index} ({eventType})");
        if (!Desynthing)
            OpenContextMenuOnRelease(GetListItemId(index), 120);
    }

    private static bool IsMounted => Svc.Condition[ConditionFlag.Mounted];

    // Stopping is normally done from the progress window's button; this one only takes over if that window isn't up.
    private bool NeedsFallbackAbort => Desynthing && progressWindow?.IsShown != true;

    private void OnButtonClick() {
        if (NeedsFallbackAbort)
            AbortDesynth();
        else
            StartDesynth();
    }

    internal void StartDesynth() {
        if (Desynthing) return;

        failedSlots.Clear();
        lastAttempt = null;
        desynthedCount = 0;
        shownStackProgress = -1;

        // Don't start a run that has nothing to do; say why instead.
        if (!TryGetAddonByName<AddonSalvageItemSelector>(SelectorAddon, out var addon)) return;
        if (!TryFindNextItem(addon, out _, out _)) {
            PrintModuleMessage(addon->ItemCount == 0
                ? Strings.Desynth_NoItemsInList
                : Strings.Desynth_AllItemsExcluded);
            return;
        }

        Desynthing = true;
        progressWindow?.ShowProgress(0, CountItemsLeft(addon), SelectedCategoryName(addon));
        TaskManager.Enqueue(YesAlready.Lock);
        TaskManager.Enqueue(TryDesynthAll);
    }

    private void AbortDesynth() {
        Desynthing = false;
        TaskManager.Abort();
        EndStackDesynth();
        TaskManager.Enqueue(YesAlready.Unlock);
        progressWindow?.ShowFinished(desynthedCount, Strings.Desynth_DesynthesisStopped);
    }

    private void StopDesynth(string status) {
        Desynthing = false;
        EndStackDesynth();
        YesAlready.Unlock();
        progressWindow?.ShowFinished(desynthedCount, status);
    }

    private void TryDesynthAll() {
        if (!TryGetAddonByName<AddonSalvageItemSelector>(SelectorAddon, out var addon)) {
            StopDesynth(Strings.Desynth_DesynthesisStopped);
            return;
        }

        // If the slot we just tried still holds exactly what it did, the desynth never happened.
        if (lastAttempt is { } last) {
            var previous = GetSlot(last.Inventory, last.Slot);
            if (previous != null && previous->ItemId == last.ItemId && previous->Quantity == last.Quantity)
                failedSlots.Add((last.Inventory, last.Slot));
            else
                desynthedCount += last.Quantity - QuantityLeft(last);
            lastAttempt = null;
        }

        if (!TryFindNextItem(addon, out var inventory, out var slot)) {
            StopDesynth(Strings.Desynth_DesynthesisComplete);
            return;
        }

        var item = GetSlot(inventory, slot);
        var itemId = item->ItemId;
        lastAttempt = (inventory, slot, itemId, item->Quantity);
        progressWindow?.ShowProgress(desynthedCount, desynthedCount + CountItemsLeft(addon), SelectedCategoryName(addon));

        TaskManager.Enqueue(() => DesynthItem(inventory, slot, itemId), "Desynthing");
        TaskManager.EnqueueWithTimeout(ConfirmDesynth, 2000, "Confirm Desynth");
        if (item->Quantity > 1)
            TaskManager.EnqueueWithTimeout(WaitForStackDesynth, item->Quantity * DesynthTimeoutMs, "Wait For Stack");
        else
            TaskManager.EnqueueWithTimeout(CloseResults, DesynthTimeoutMs, "Close Results");
        TaskManager.EnqueueWithTimeout(IsReadyForNextItem, MaxSettleMs, "Wait For Inventory", abortOnTimeout: false);
        TaskManager.Enqueue(TryDesynthAll, "Repeat Loop");
    }

    private static int QuantityLeft((InventoryType Inventory, int Slot, uint ItemId, int Quantity) attempt) {
        var item = GetSlot(attempt.Inventory, attempt.Slot);
        return item != null && item->ItemId == attempt.ItemId ? item->Quantity : 0;
    }

    private static InventoryItem* GetSlot(InventoryType inventory, int slot) {
        var container = InventoryManager.Instance()->GetInventoryContainer(inventory);
        if (container == null || slot < 0 || slot >= container->Size) return null;
        return container->GetInventorySlot(slot);
    }

    // The first item in the window's current list that the options allow.
    private bool TryFindNextItem(AddonSalvageItemSelector* addon, out InventoryType inventory, out int slot) {
        for (var i = 0; i < addon->ItemCount; i++) {
            var entry = addon->Items[i];
            if (failedSlots.Contains((entry.Inventory, entry.Slot))) continue;

            // The list can lag behind the inventory, so always check what is really in the slot.
            var item = GetSlot(entry.Inventory, entry.Slot);
            if (item == null || item->ItemId == 0 || !ShouldDesynth(item)) continue;

            inventory = entry.Inventory;
            slot = entry.Slot;
            return true;
        }

        inventory = default;
        slot = 0;
        return false;
    }

    // The dropdown's own label, e.g. "Inventory: Equipment", as the game shows it.
    private static string SelectedCategoryName(AddonSalvageItemSelector* addon) {
        var nodes = addon->UldManager;
        for (var i = 0; i < nodes.NodeListCount; i++) {
            var node = nodes.NodeList[i];
            if (node == null || (ushort)node->Type < 1000) continue;

            var component = ((AtkComponentNode*)node)->Component;
            if (component == null || component->GetComponentType() != ComponentType.DropDownList) continue;

            var dropDown = (AtkComponentDropDownList*)component;
            if (dropDown->Checkbox != null && dropDown->Checkbox->ButtonTextNode != null)
                return dropDown->Checkbox->ButtonTextNode->NodeText.ToString();
        }

        return string.Empty;
    }

    // How many more desynths the run has to do: every unit of every stack still allowed.
    private int CountItemsLeft(AddonSalvageItemSelector* addon) {
        var count = 0;
        for (var i = 0; i < addon->ItemCount; i++) {
            var entry = addon->Items[i];
            if (failedSlots.Contains((entry.Inventory, entry.Slot))) continue;

            var item = GetSlot(entry.Inventory, entry.Slot);
            if (item != null && item->ItemId != 0 && ShouldDesynth(item))
                count += item->Quantity;
        }

        return count;
    }

    private bool ShouldDesynth(InventoryItem* item) {
        if (Config.BlockedItems.Contains(item->ItemId)) return false;
        if (Config.SkipGearsetItems && IsInGearset(item)) return false;

        var isHq = item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality);
        return Config.Quality switch {
            QualityFilter.NormalQualityOnly => !isHq,
            QualityFilter.HighQualityOnly => isHq,
            _ => true,
        };
    }

    private const uint HqItemIdOffset = 1_000_000;
    private const int GearsetCount = 100;
    private const long GearsetCacheMs = 1000;

    // Every item id used by a gearset, HQ ones offset the way gearsets store them. Rebuilt at most once a second.
    private readonly HashSet<uint> gearsetItemIds = [];
    private long gearsetItemsBuiltAt = -1;

    // Matches by item and quality, not by the exact copy, so a spare of a gearset piece counts as in the gearset too.
    private bool IsInGearset(InventoryItem* item) {
        var now = System.Environment.TickCount64;
        if (gearsetItemsBuiltAt < 0 || now - gearsetItemsBuiltAt > GearsetCacheMs) {
            gearsetItemsBuiltAt = now;
            gearsetItemIds.Clear();

            var module = RaptureGearsetModule.Instance();
            for (var i = 0; i < GearsetCount; i++) {
                var gearset = module->GetGearset(i);
                if (gearset == null || !gearset->Flags.HasFlag(RaptureGearsetModule.GearsetFlag.Exists)) continue;

                foreach (ref var piece in gearset->Items) {
                    if (piece.ItemId != 0) gearsetItemIds.Add(piece.ItemId);
                }
            }
        }

        var id = item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) ? item->ItemId + HqItemIdOffset : item->ItemId;
        return gearsetItemIds.Contains(id);
    }

    // Condition row 39 is the desynth event handler's; the game refuses the desynth with "unable to execute command while
    // occupied" whenever a condition its Permission row forbids is active, not just Occupied.
    private static bool CanDesynthNow
        => Conditions.Instance()->HasPermission(Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Condition>().GetRow(39).Permission.RowId);

    private bool? DesynthItem(InventoryType inventory, int slot, uint itemId) {
        if (!CanDesynthNow) return false;
        if (!TryGetAddonByName<AtkUnitBase>(SelectorAddon, out var addon)) return null;

        // Make sure the slot still holds the item we picked, and that it's still allowed, before handing it to the game.
        var item = GetSlot(inventory, slot);
        if (item == null || item->ItemId != itemId || !ShouldDesynth(item)) return null;

        AgentSalvage.Instance()->SalvageItem(item, addon->Id);
        return true;
    }

    private const int DesynthTimeoutMs = 9000;

    private const int DesynthesizeEvent = 0;
    // The dialog's "Guarantee NQ item results." checkbox sends this with its state. The agent clears it after every
    // desynth, so it has to be sent again each time.
    private const int GuaranteeNqEvent = 15;

    private bool? ConfirmDesynth() {
        if (!CanDesynthNow) return false;
        if (!TryGetAddonByName<AtkUnitBase>("SalvageDialog", out var addon) || !addon->IsVisible) return false;
        if (Config.GuaranteeNqResults)
            ECommons.Automation.Callback.Fire(addon, false, GuaranteeNqEvent, true);

        // The game remembers this tick, so it's put back to stop a later manual desynth taking a whole stack.
        var options = (SalvageState*)AgentSalvage.Instance();
        var wasWholeStackTicked = options->DesynthWholeStack;
        options->DesynthWholeStack = true;
        ECommons.Automation.Callback.Fire(addon, false, DesynthesizeEvent, false);
        options->DesynthWholeStack = wasWholeStackTicked;
        return Svc.Condition[ConditionFlag.Occupied39];
    }

    private const string StackDialogAddon = "SalvageAutoDialog";
    private const int CloseStackDialogEvent = 1;
    private const int EndStackDesynthEvent = 11;

    // A stack shows its progress in its own window and never opens the results one.
    private bool? WaitForStackDesynth() {
        if (lastAttempt is not { } stack) return true;

        var quantityLeft = QuantityLeft(stack);
        ShowStackProgress(desynthedCount + stack.Quantity - quantityLeft);

        if (Svc.Condition[ConditionFlag.Occupied39]) return false;
        if (TryGetAddonByName<AddonSalvageAutoDialog>(StackDialogAddon, out var dialog)) {
            if (dialog->IsDesynthesizing) return false;
            ECommons.Automation.Callback.Fire((AtkUnitBase*)dialog, false, CloseStackDialogEvent);
            return true;
        }

        // The game closes the window itself only when the stack is interrupted, e.g. by its End Desynthesis button or moving.
        if (quantityLeft > 0) {
            desynthedCount += stack.Quantity - quantityLeft;
            lastAttempt = null;
            StopDesynth(Strings.Desynth_DesynthesisStopped);
            return null;
        }
        return true;
    }

    private int shownStackProgress = -1;

    private void ShowStackProgress(int done) {
        if (done == shownStackProgress) return;
        if (!TryGetAddonByName<AddonSalvageItemSelector>(SelectorAddon, out var selector)) return;

        shownStackProgress = done;
        progressWindow?.ShowProgress(done, done + CountItemsLeft(selector), SelectedCategoryName(selector));
    }

    // Lets the item in progress finish, then stops the game going on with the rest of the stack.
    private static void EndStackDesynth() {
        if (!TryGetAddonByName<AddonSalvageAutoDialog>(StackDialogAddon, out var dialog)) return;

        // A finished stack's window waits to be closed, and it's hidden, so it can't be left for the user.
        ECommons.Automation.Callback.Fire((AtkUnitBase*)dialog, false, dialog->IsDesynthesizing ? EndStackDesynthEvent : CloseStackDialogEvent);
    }

    // Our own progress window covers the run, so the game's is only shown for stacks desynthed by hand.
    private void HideStackDialog(AddonEvent type, AddonArgs args) {
        if (!Desynthing) return;

        var root = ((AtkUnitBase*)args.Addon.Address)->RootNode;
        if (root != null && root->IsVisible()) root->ToggleVisibility(false);
    }

    private const int MaxSettleMs = 500;

    // Until the list is rebuilt, its slots may already hold something else, such as what the last desynth gave.
    private bool? IsReadyForNextItem() {
        if (Svc.Condition[ConditionFlag.Occupied39]) return false;
        if (lastAttempt is { } last && QuantityLeft(last) == last.Quantity) return false;
        return !((SalvageState*)AgentSalvage.Instance())->IsListRebuildPending;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct SalvageState {
        private const uint ListRebuildPending = 1;

        [FieldOffset(0x2C)] private uint pendingUpdates;
        // ClientStructs calls this IsSalvageResultAddonOpen, but it's the dialog's "desynthesise entire stack" tick.
        [FieldOffset(0x441)] public bool DesynthWholeStack;

        public readonly bool IsListRebuildPending => (pendingUpdates & ListRebuildPending) != 0;
    }

    private bool? CloseResults() {
        if (Svc.Condition[ConditionFlag.Occupied]) return false;
        if (!TryGetAddonByName<AtkUnitBase>("SalvageResult", out var addon) || !addon->IsVisible) return false;
        addon->Close(true);
        return true;
    }

    private static string ItemName(uint itemId)
        => Svc.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var item) ? item.Name.ExtractText() : string.Format(Strings.Desynth_UnknownItem, itemId);

    private void SetBlocked(uint itemId, bool blocked) {
        var changed = blocked ? Config.BlockedItems.Add(itemId) : Config.BlockedItems.Remove(itemId);
        if (changed) SaveConfig(Config);
    }

    // The item in the given row of the desynthesis window's list, or 0.
    private static uint GetListItemId(int index) {
        if (!TryGetAddonByName<AddonSalvageItemSelector>(SelectorAddon, out var addon)) return 0;
        if (index < 0 || index >= addon->ItemCount) return 0;

        var entry = addon->Items[index];
        var item = GetSlot(entry.Inventory, entry.Slot);
        return item == null ? 0 : item->ItemId;
    }

    // The game closes a context menu on any mouse activity outside it, which includes the rest of the click that asked
    // for this one. So wait for the button to come back up, then a couple of frames more, before opening.
    private void OpenContextMenuOnRelease(uint itemId, int framesLeft) {
        if (framesLeft > 0 && IsRightMouseHeld())
            Svc.Framework.RunOnTick(() => OpenContextMenuOnRelease(itemId, framesLeft - 1), delayTicks: 1);
        else
            Svc.Framework.RunOnTick(() => OpenContextMenu(itemId), delayTicks: 2);
    }

    // Read from the game's own input state, which is what its windows react to.
    private static bool IsRightMouseHeld() {
        var framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        return framework != null && framework->CursorInputs.MouseButtonHeldFlags.HasFlag(MouseButtonFlags.RBUTTON);
    }

    private void OpenContextMenu(uint itemId) {
        if (itemId == 0 || contextMenu is null) return;
        if (!TryGetAddonByName<AtkUnitBase>(SelectorAddon, out var selector)) return;

        var name = ItemName(itemId);
        contextMenu.Clear();
        if (Config.BlockedItems.Contains(itemId))
            contextMenu.AddItem(string.Format(Strings.Desynth_UnblockFromDesynthAll, name), () => SetBlocked(itemId, false));
        else
            contextMenu.AddItem(string.Format(Strings.Desynth_BlockFromDesynthAll, name), () => SetBlocked(itemId, true));
        contextMenu.AddItem(Strings.Desynth_OpenDesynthAllBlockList, () => blockWindowOpen = true);

        // The menu is tied to whichever window the game last opened one for; make that the desynthesis window.
        var agent = AgentContext.Instance();
        Svc.Log.Debug($"[{Name}] opening context menu for {itemId}: owner {agent->OwnerAddon} -> {selector->Id}, openAtPosition {agent->OpenAtPosition}");
        agent->OwnerAddon = selector->Id;
        agent->OpenAtPosition = 0;
        contextMenu.Open();

        Svc.Framework.RunOnTick(() => {
            if (TryGetAddonByName<AtkUnitBase>("ContextMenu", out var menu))
                Svc.Log.Debug($"[{Name}] context menu after open: visible {menu->IsVisible}, at {menu->X},{menu->Y}, owner {AgentContext.Instance()->OwnerAddon}");
            else
                Svc.Log.Debug($"[{Name}] context menu after open: addon not found");
        }, delayTicks: 5);
    }

    #region "Will be desynthed" column

    private const ushort ColumnWidth = 40;
    private const uint HeaderContainerNodeId = 7;
    private const uint SeparatorNodeId = 11;
    private const uint ListNodeId = 12;
    private const uint WindowNodeId = 14;
    private const uint RowNameTextNodeId = 6;
    private const uint ListScrollBarNodeId = 5;
    private const uint FirstRowNodeId = 4;

    private static readonly ByteColor WontDesynthColour = new() { R = 0xEE, G = 0x55, B = 0x55, A = 0xFF };

    // The green tick the game shows on quest toasts.
    private const uint TickIconId = 60081;
    private const float TickSize = 20f;

    private sealed class RowMarker(nint renderer, TextNode node, IconImageNode tick) {
        public readonly nint Renderer = renderer;
        public readonly TextNode Node = node;
        public readonly IconImageNode Tick = tick;
        public bool? WillDesynth;
        public bool Shown = true;
    }

    private nint columnAddon;
    private TextNode? columnHeader;
    private readonly List<RowMarker> rowMarkers = [];

    // A row in the list is the template row or one of the copies the game makes of it.
    private static bool IsRowNode(AtkResNode* node)
        => (ushort)node->Type >= 1000 && (node->NodeId == FirstRowNodeId || node->NodeId is > 41000 and < 41100);

    // Adds a narrow column on the right of the list, widening the window to make room for it.
    private void AttachColumn(AtkUnitBase* addon) {
        if (addon == null || columnAddon != 0) return;

        var headerContainer = addon->GetNodeById(HeaderContainerNodeId);
        var listNode = addon->GetComponentNodeById(ListNodeId);
        if (headerContainer == null || listNode == null || listNode->Component == null) return;

        // The new column goes after whichever header is furthest right, which keeps it clear of columns added by other plugins.
        AtkResNode* lastHeader = null;
        for (var node = headerContainer->ChildNode; node != null; node = node->PrevSiblingNode) {
            if (node->Type == NodeType.Text && (lastHeader == null || node->X > lastHeader->X))
                lastHeader = node;
        }

        if (lastHeader == null) return;

        var columnX = lastHeader->X + lastHeader->Width;
        var lastHeaderText = (AtkTextNode*)lastHeader;

        columnHeader = new TextNode {
            String = Strings.Desynth_Auto,
            TextTooltip = Strings.Desynth_AutoColumnHelp,
            Position = new System.Numerics.Vector2(columnX, lastHeader->Y),
            Size = new System.Numerics.Vector2(ColumnWidth, lastHeader->Height),
            FontSize = lastHeaderText->FontSize,
            AlignmentType = AlignmentType.Center,
        };
        columnHeader.AttachNode(lastHeader, NodePosition.AfterTarget);
        var headerText = (AtkTextNode*)(AtkResNode*)columnHeader;
        headerText->TextColor = lastHeaderText->TextColor;
        headerText->EdgeColor = lastHeaderText->EdgeColor;

        var list = listNode->Component;
        for (var i = 0; i < list->UldManager.NodeListCount; i++) {
            var node = list->UldManager.NodeList[i];
            if (node == null || !IsRowNode(node)) continue;

            var renderer = ((AtkComponentNode*)node)->Component;
            if (renderer == null || renderer->UldManager.RootNode == null) continue;

            var nameText = renderer->GetTextNodeById(RowNameTextNodeId);
            if (nameText == null) continue;

            var marker = new TextNode {
                String = string.Empty,
                Position = new System.Numerics.Vector2(columnX, nameText->Y),
                Size = new System.Numerics.Vector2(ColumnWidth, nameText->Height),
                FontSize = 14,
                AlignmentType = AlignmentType.Center,
            };
            // Beside the row's root node, not inside it, so the mark still shows when another plugin hides the row's contents.
            marker.AttachNode(renderer->UldManager.RootNode, NodePosition.AfterTarget);

            var tick = new IconImageNode {
                IconId = TickIconId,
                Position = new System.Numerics.Vector2(columnX + (ColumnWidth - TickSize) / 2f, nameText->Y + (nameText->Height - TickSize) / 2f),
                Size = new System.Numerics.Vector2(TickSize, TickSize),
                FitTexture = true,
                IsVisible = false,
            };
            tick.AttachNode(renderer->UldManager.RootNode, NodePosition.AfterTarget);
            rowMarkers.Add(new RowMarker((nint)renderer, marker, tick));
        }

        ResizeForColumn(addon, ColumnWidth);
        columnAddon = (nint)addon;
        Svc.Log.Debug($"[{Name}] added desynth column at x {columnX} with {rowMarkers.Count} rows");
    }

    // Removes the column. Pass the window to also put its layout back; pass null when the window is going away anyway.
    private void DetachColumn(AtkUnitBase* addon) {
        if (columnAddon == 0) return;

        foreach (var marker in rowMarkers) {
            marker.Node.Dispose();
            marker.Tick.Dispose();
        }
        rowMarkers.Clear();
        columnHeader?.Dispose();
        columnHeader = null;

        if (addon != null && (nint)addon == columnAddon)
            ResizeForColumn(addon, -ColumnWidth);
        columnAddon = 0;
    }

    private static void Widen(AtkResNode* node, int delta) {
        if (node != null) node->SetWidth((ushort)(node->Width + delta));
    }

    private static void Shift(AtkResNode* node, int delta) {
        if (node != null) node->SetXFloat(node->X + delta);
    }

    // Makes the window, its frame and the list wider (or narrower again) by the given amount.
    private static void ResizeForColumn(AtkUnitBase* addon, int delta) {
        Widen(addon->GetNodeById(HeaderContainerNodeId), delta);
        Widen(addon->GetNodeById(SeparatorNodeId), delta);
        Widen(addon->RootNode, delta);

        var windowNode = addon->GetComponentNodeById(WindowNodeId);
        if (windowNode != null) {
            Widen(&windowNode->AtkResNode, delta);
            if (windowNode->Component != null) {
                // The frame's stretched pieces grow; the buttons in its top right corner move across.
                foreach (var id in (uint[])[2, 8, 9, 10, 11, 12, 13])
                    Widen(windowNode->Component->UldManager.SearchNodeById(id), delta);
                foreach (var id in (uint[])[5, 6, 7])
                    Shift(windowNode->Component->UldManager.SearchNodeById(id), delta);
            }
        }

        var listNode = addon->GetComponentNodeById(ListNodeId);
        if (listNode == null) return;

        Widen(&listNode->AtkResNode, delta);
        if (listNode->Component == null) return;

        var list = listNode->Component;
        for (var i = 0; i < list->UldManager.NodeListCount; i++) {
            var node = list->UldManager.NodeList[i];
            if (node == null) continue;

            if (node->NodeId == ListScrollBarNodeId)
                Shift(node, delta);
            else
                Widen(node, delta);
        }
    }

    // Runs every frame the window updates: each visible row shows whether Desynth All would take its item.
    private void UpdateColumn(AtkUnitBase* addon) {
        if (columnAddon == 0 || (nint)addon != columnAddon) return;

        var selector = (AddonSalvageItemSelector*)addon;
        foreach (var marker in rowMarkers) {
            var index = ((AtkComponentListItemRenderer*)marker.Renderer)->ListItemIndex;
            var shown = index >= 0 && index < selector->ItemCount;
            if (shown != marker.Shown) {
                marker.Shown = shown;
                marker.Node.IsVisible = shown && marker.WillDesynth == false;
                marker.Tick.IsVisible = shown && marker.WillDesynth == true;
            }

            if (!shown) continue;

            var entry = selector->Items[index];
            var item = GetSlot(entry.Inventory, entry.Slot);
            var willDesynth = item != null && item->ItemId != 0 && ShouldDesynth(item) && !failedSlots.Contains((entry.Inventory, entry.Slot));
            if (marker.WillDesynth == willDesynth) continue;

            marker.WillDesynth = willDesynth;
            marker.Tick.IsVisible = willDesynth;
            marker.Node.IsVisible = !willDesynth;
            // Emptied as well as hidden, so the cross can never show through behind the tick.
            marker.Node.String = willDesynth ? string.Empty : "×";
            ((AtkTextNode*)(AtkResNode*)marker.Node)->TextColor = WontDesynthColour;
        }
    }

    #endregion

    private void DrawBlockWindow() {
        if (!blockWindowOpen) return;

        using var font = Fonts.Body.Push();
        ImGui.SetNextWindowSize(new System.Numerics.Vector2(350, 300) * ImGuiHelpers.GlobalScale, ImGuiCond.FirstUseEver);
        if (ImGui.Begin($"{Strings.Desynth_DesynthAllBlockList}###PandoraDesynthBlockList", ref blockWindowOpen)) {
            ImGui.TextWrapped(Strings.Desynth_BlockListWindowHelp);
            ImGui.Separator();

            if (Config.BlockedItems.Count == 0)
                ImGui.TextDisabled(Strings.Desynth_NoItemsBlocked);

            uint? toRemove = null;
            foreach (var (itemId, name) in Config.BlockedItems.Select(id => (id, ItemName(id))).OrderBy(x => x.Item2)) {
                if (ImGui.SmallButton($"{Strings.Desynth_Remove}##{itemId}"))
                    toRemove = itemId;
                ImGui.SameLine();
                ImGui.TextUnformatted(name);
            }

            if (toRemove is { } removed)
                SetBlocked(removed, false);
        }

        ImGui.End();
    }

    protected override DrawConfigDelegate DrawConfigTree => (ref bool hasChanged) => {
        ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
        if (ImGui.BeginCombo(Strings.Desynth_ItemQualityToDesynth, QualityLabel(Config.Quality))) {
            foreach (var quality in System.Enum.GetValues<QualityFilter>()) {
                if (ImGui.Selectable(QualityLabel(quality), Config.Quality == quality)) {
                    Config.Quality = quality;
                    hasChanged = true;
                }
            }

            ImGui.EndCombo();
        }

        hasChanged |= ImGui.Checkbox(Strings.Desynth_SkipGearsetItems, ref Config.SkipGearsetItems);
        hasChanged |= ImGui.Checkbox(Strings.Desynth_GuaranteeNQItemResults, ref Config.GuaranteeNqResults);
        ImGuiComponents.HelpMarker(Strings.Desynth_GuaranteeNQHelp);

        if (ImGui.Button(string.Format(Strings.Desynth_OpenBlockList, Config.BlockedItems.Count)))
            blockWindowOpen = true;
        ImGui.TextWrapped(Strings.Desynth_BlockListSettingHelp);
    };

    private static string QualityLabel(QualityFilter quality) => quality switch {
        QualityFilter.NormalQualityOnly => Strings.Desynth_NormalQualityOnly,
        QualityFilter.HighQualityOnly => Strings.Desynth_HighQualityOnly,
        _ => Strings.Desynth_NormalAndHighQuality,
    };

    public override void DrawDebug() {
        DebugTools.Value("Desynthing", Desynthing);
        DebugTools.Value("Slots that failed this run", failedSlots.Count);
        DebugTools.Value("Last attempt", lastAttempt is { } a ? $"{DebugTools.ItemName(a.ItemId)} x{a.Quantity} in {a.Inventory} slot {a.Slot}" : "(none)");
        DebugTools.Value("Blocked items", Config.BlockedItems.Count == 0 ? "(none)" : string.Join(", ", Config.BlockedItems.Select(ItemName)));
        DebugTools.Value("Gearset pieces cached", gearsetItemIds.Count);
        DebugTools.Value("Guaranteeing NQ results", Config.GuaranteeNqResults);
        DebugTools.Value("List rows marked", rowMarkers.Count);
        DebugTools.Condition(ConditionFlag.Mounted, false);

        if (DebugTools.Button("Forget failed slots", failedSlots.Count > 0)) {
            failedSlots.Clear();
            lastAttempt = null;
        }
        DebugTools.SameLine();
        if (DebugTools.Button("Rebuild the gearset list")) gearsetItemsBuiltAt = -1;
        DebugTools.SameLine();
        if (DebugTools.Button("Stop", Desynthing || TaskManager.IsBusy)) {
            TaskManager.Abort();
            StopDesynth("Desynthesis stopped.");
        }

        DebugTools.Addon("SalvageDialog");
        DebugTools.Addon("SalvageResult");
        DebugTools.Addon(StackDialogAddon);
        DebugTools.Addon("RepairAuto");
        DebugTools.Addon(SelectorAddon);
        if (!TryGetAddonByName<AddonSalvageItemSelector>(SelectorAddon, out var addon)) return;
        DebugTools.Value("Next item", TryFindNextItem(addon, out var nextInventory, out var nextSlot) ? $"{nextInventory} slot {nextSlot}" : "(nothing left)");

        DebugTools.Group("The window's list");
        using var table = DebugTools.Table("###salvage", (int)addon->ItemCount, "Item", "Where", "Slot", "Will it desynth");
        if (!table) return;
        for (var i = 0; i < addon->ItemCount; i++) {
            var entry = addon->Items[i];
            var item = GetSlot(entry.Inventory, entry.Slot);
            string verdict;
            if (item == null || item->ItemId == 0) verdict = "No: slot is empty";
            else if (failedSlots.Contains((entry.Inventory, entry.Slot))) verdict = "No: failed this run";
            else if (Config.BlockedItems.Contains(item->ItemId)) verdict = "No: blocked";
            else if (Config.SkipGearsetItems && IsInGearset(item)) verdict = "No: in a gearset";
            else if (!ShouldDesynth(item)) verdict = "No: quality filter";
            else verdict = "Yes";
            DebugTools.Row(item != null && item->ItemId != 0 ? ItemName(item->ItemId) : "(empty)", entry.Inventory, entry.Slot, verdict);
        }
    }

    public override void Disable() {
        Svc.PluginInterface.UiBuilder.Draw -= DrawBlockWindow;
        contextMenu?.Dispose();
        contextMenu = null;
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, SelectorAddon, OnSelectorSetup);
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreFinalize, SelectorAddon, OnSelectorFinalize);
        DetachColumn(TryGetAddonByName<AtkUnitBase>(SelectorAddon, out var openSelector) ? openSelector : null);
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreReceiveEvent, SelectorAddon, OnSelectorReceiveEvent);
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, StackDialogAddon, HideStackDialog);
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreDraw, StackDialogAddon, HideStackDialog);
        blockWindowOpen = false;
        button?.Dispose();
        button = null;
        if (Desynthing) StopDesynth(Strings.Desynth_DesynthesisStopped);
        progressWindow?.Dispose();
        progressWindow = null;
        base.Disable();
    }
}
