using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Utility;
using ECommons;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using Strings = PandorasBox.Resources.Features.UI.UIStrings;

namespace PandorasBox.Features.UI;

internal unsafe class FCChestQuickDeposit : Feature<FCChestQuickDeposit.Configs> {
    public override string Name => Strings.FCChestQuickDeposit_Name;
    public override string Description => Strings.FCChestQuickDeposit_Description;
    public override FeatureType FeatureType => FeatureType.UI;

    public override bool UseAutoConfig => true;
    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.FCChestQuickDeposit_CtrlPlusRightClickShortcut))]
        public bool UseShortcut = false;
    }

    private static SeString DepositString => new SeString().Append(new TextPayload(Strings.FCChestQuickDeposit_DepositIntoFCChest));
    private static SeString WithdrawString => new SeString().Append(new TextPayload(Strings.FCChestQuickDeposit_WithdrawFromFCChest));

    // Moving crystals in/out of the FC chest opens an InputNumeric prompt; this is the amount to auto-fill.
    private int? pendingCrystalAmount;
    private DateTime pendingCrystalTime;

    public override void Enable() {
        Svc.ContextMenu.OnMenuOpened += AddInventoryItem;
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "InputNumeric", OnInputNumeric);
        base.Enable();
    }

    private void SetPendingCrystalAmount(int amount) {
        pendingCrystalAmount = amount;
        pendingCrystalTime = DateTime.Now;
    }

    private void OnInputNumeric(AddonEvent type, AddonArgs args) {
        if (pendingCrystalAmount is not { } amount) return;
        pendingCrystalAmount = null;
        if ((DateTime.Now - pendingCrystalTime).TotalSeconds > 3) return;

        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon == null) return;

        // Clamp to the prompt's maximum if it exposes one.
        if (addon->AtkValuesCount > 3) {
            var maxValue = addon->AtkValues[3];
            var max = maxValue.Type switch {
                AtkValueType.Int => maxValue.Int,
                AtkValueType.UInt => (int)maxValue.UInt,
                _ => 0
            };
            if (max > 0) amount = Math.Min(amount, max);
        }

        Svc.Log.Debug($"[{Name}] Auto-filling crystal amount: {amount}");
        ECommons.Automation.Callback.Fire(addon, true, amount);
    }

    private void AddInventoryItem(IMenuOpenedArgs args) {
        if (args.AddonName == "ArmouryBoard") return;

        // Right-clicking an item inside the FC chest opens a Default menu with no slot info,
        // so work out the item from the hovered item and find it in the visible chest container.
        if (args.AddonName == "FreeCompanyChest" && args.MenuType == ContextMenuType.Default) {
            AddWithdrawItem(args);
            return;
        }

        if (args.MenuType != ContextMenuType.Inventory) return;
        var target = (args.Target as MenuTargetInventory)?.TargetItem;
        if (target == null) return;
        var invItem = target.Value;

        var item = CheckInventoryItem(invItem.ItemId, invItem.IsHq, invItem.Quantity);
        if (item == null) return;

        if (ShortcutPressed && GenericHelpers.TryGetAddonByName<AtkUnitBase>("FreeCompanyChest", out var addon)) {
            DepositItem(invItem.ItemId, addon, invItem.IsHq, invItem.Quantity);
            CloseContextMenu();
            return;
        }

        args.AddMenuItem(item);
    }

    private unsafe MenuItem? CheckInventoryItem(uint ItemId, bool itemHq, int itemAmount) {

        if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("FreeCompanyChest", out var addon)) {
            if (!addon->IsVisible) return null;
            if (ItemId >= 1_000_000) ItemId -= 1_000_000;

            if (!IsCrystal(ItemId)) {
                if (addon->UldManager.NodeList[4]->IsVisible()) return null;
                if (addon->UldManager.NodeList[7]->IsVisible()) return null;
            }

            if (Svc.Data.GetExcelSheet<Item>()!.FindFirst(x => x.RowId == ItemId, out var sheetItem)) {
                if (sheetItem.IsUntradable) return null;
                var menu = new MenuItem {
                    Prefix = Dalamud.Game.Text.SeIconChar.BoxedLetterP,
                    Name = DepositString
                };
                menu.OnClicked += _ => DepositItem(ItemId, addon, itemHq, itemAmount);
                return menu;
            }
        }

        return null;
    }

    // Shards (2-7), crystals (8-13) and clusters (14-19)
    private static bool IsCrystal(uint itemId) => itemId is >= 2 and <= 19;

    private unsafe void DepositCrystal(uint itemId) {
        var invManager = InventoryManager.Instance();
        var source = invManager->GetInventoryContainer(InventoryType.Crystals);
        var dest = invManager->GetInventoryContainer(InventoryType.FreeCompanyCrystals);
        if (source == null || dest == null || !source->IsLoaded || !dest->IsLoaded) return;

        short sourceSlot = -1;
        var amount = 0;
        for (var i = 0; i < source->Size; i++) {
            var item = source->GetInventorySlot(i);
            if (item->ItemId == itemId && item->Quantity > 0) {
                sourceSlot = item->Slot;
                amount = item->Quantity;
                break;
            }
        }
        if (sourceSlot == -1) return;

        var destSlot = FindCrystalSlot(InventoryType.FreeCompanyCrystals, itemId);
        if (destSlot == -1) return;

        try {
            SetPendingCrystalAmount(amount);
            AgentFreeCompanyChest.Instance()->MoveItemInChest(InventoryType.Crystals, (uint)sourceSlot, InventoryType.FreeCompanyCrystals, (uint)destSlot);
        }
        catch (Exception ex) {
            ex.Log();
        }
    }

    private unsafe void AddWithdrawItem(IMenuOpenedArgs args) {
        if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("FreeCompanyChest", out var chest) || !chest->IsVisible) return;

        var hovered = Svc.GameGui.HoveredItem;
        if (hovered == 0 || hovered >= 2_000_000) return;
        var hq = hovered >= 1_000_000;
        var itemId = (uint)(hovered % 500_000);

        // Crystals only live in the crystal container; everything else is on the selected page.
        var container = IsCrystal(itemId) ? InventoryType.FreeCompanyCrystals : GetCurrentFCPage(chest);
        var slot = FindChestSlot(container, itemId, hq, out var quantity);
        if (slot == -1) {
            Svc.Log.Debug($"[{Name}] Couldn't find hovered item {hovered} in {container}.");
            return;
        }

        if (ShortcutPressed) {
            WithdrawItem(container, slot, itemId, hq, quantity);
            CloseContextMenu();
            return;
        }

        var withdraw = new MenuItem {
            Prefix = Dalamud.Game.Text.SeIconChar.BoxedLetterP,
            Name = WithdrawString
        };
        withdraw.OnClicked += _ => WithdrawItem(container, slot, itemId, hq, quantity);
        args.AddMenuItem(withdraw);
    }

    private bool ShortcutPressed => Config.UseShortcut && ImGui.GetIO().KeyCtrl;

    // The game still opens its own menu when the shortcut is used, so close it on the next frame.
    private static void CloseContextMenu() {
        Svc.Framework.RunOnTick(() => {
            if (GenericHelpers.TryGetAddonByName<AtkUnitBase>("ContextMenu", out var menu) && menu->IsVisible)
                menu->Close(true);
        }, delayTicks: 1);
    }

    private static unsafe InventoryType GetCurrentFCPage(AtkUnitBase* addon) {
        var page = InventoryType.FreeCompanyPage1;
        for (int i = 101; i >= 97; i--) {
            var radioButton = addon->UldManager.NodeList[i];
            if (!radioButton->IsVisible()) continue;

            if (radioButton->GetAsAtkComponentNode()->Component->UldManager.NodeList[2]->IsVisible()) {
                page = i switch {
                    101 => InventoryType.FreeCompanyPage1,
                    100 => InventoryType.FreeCompanyPage2,
                    99 => InventoryType.FreeCompanyPage3,
                    98 => InventoryType.FreeCompanyPage4,
                    97 => InventoryType.FreeCompanyPage5,
                    _ => throw new NotImplementedException()
                };
            }
        }
        return page;
    }

    private static unsafe short FindChestSlot(InventoryType containerType, uint itemId, bool hq, out int quantity) {
        quantity = 0;
        var container = InventoryManager.Instance()->GetInventoryContainer(containerType);
        if (container == null || !container->IsLoaded) return -1;

        for (var i = 0; i < container->Size; i++) {
            var item = container->GetInventorySlot(i);
            if (item->ItemId != itemId) continue;
            if (item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) != hq) continue;
            quantity = item->Quantity;
            return item->Slot;
        }
        return -1;
    }

    private unsafe void WithdrawItem(InventoryType sourceContainer, short sourceSlot, uint itemId, bool itemHq, int quantity) {
        if (itemId >= 1_000_000) itemId -= 1_000_000;

        InventoryType destContainer;
        short destSlot;
        if (IsCrystal(itemId)) {
            destContainer = InventoryType.Crystals;
            destSlot = FindCrystalSlot(InventoryType.Crystals, itemId);
            var bag = InventoryManager.Instance()->GetInventoryContainer(InventoryType.Crystals);
            if (destSlot == -1 || bag == null || !Svc.Data.GetExcelSheet<Item>()!.TryGetRow(itemId, out var crystalRow)) return;

            // Only withdraw what fits in the crystal bag.
            var held = bag->GetInventorySlot(destSlot)->Quantity;
            var amount = Math.Min(quantity, (int)crystalRow.StackSize - held);
            if (amount <= 0) {
                Svc.Log.Debug($"[{Name}] Crystal bag full for item {itemId}.");
                return;
            }
            SetPendingCrystalAmount(amount);
        }
        else {
            destContainer = FindPlayerInventorySlot(itemId, itemHq, quantity, out destSlot);
        }

        if (destSlot == -1) {
            Svc.Log.Debug($"[{Name}] No free inventory slot to withdraw item {itemId}.");
            return;
        }

        Svc.Log.Debug($"[{Name}] Withdraw: {sourceContainer}[{sourceSlot}] -> {destContainer}[{destSlot}] (item={itemId}, qty={quantity})");
        try {
            AgentFreeCompanyChest.Instance()->MoveItemInChest(sourceContainer, (uint)sourceSlot, destContainer, (uint)destSlot);
        }
        catch (Exception ex) {
            ex.Log();
        }
    }

    private static unsafe short FindCrystalSlot(InventoryType containerType, uint itemId) {
        var container = InventoryManager.Instance()->GetInventoryContainer(containerType);
        if (container == null || !container->IsLoaded) return -1;

        for (var i = 0; i < container->Size; i++) {
            var item = container->GetInventorySlot(i);
            if (item->ItemId == itemId) return item->Slot;
        }

        // Crystal containers have a fixed slot per element/grade.
        return (short)(itemId - 2);
    }

    private unsafe InventoryType FindPlayerInventorySlot(uint itemId, bool itemHq, int quantity, out short slot) {
        var invManager = InventoryManager.Instance();
        var inventories = new[] { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 };

        if (Svc.Data.GetExcelSheet<Item>()!.TryGetRow(itemId, out var sheetItem) && sheetItem.StackSize > 1) {
            foreach (var inv in inventories) {
                var container = invManager->GetInventoryContainer(inv);
                for (var i = 0; i < container->Size; i++) {
                    var item = container->GetInventorySlot(i);
                    if (item->ItemId != itemId) continue;
                    if (item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) != itemHq) continue;
                    if (item->Quantity + quantity <= sheetItem.StackSize) {
                        slot = item->Slot;
                        return inv;
                    }
                }
            }
        }

        foreach (var inv in inventories) {
            var container = invManager->GetInventoryContainer(inv);
            for (var i = 0; i < container->Size; i++) {
                var item = container->GetInventorySlot(i);
                if (item->ItemId == 0) {
                    slot = item->Slot;
                    return inv;
                }
            }
        }

        slot = -1;
        return InventoryType.Inventory1;
    }

    private unsafe void DepositItem(uint ItemId, AtkUnitBase* addon, bool itemHq, int itemAmount) {
        if (ItemId >= 1_000_000) ItemId -= 1_000_000;
        if (IsCrystal(ItemId)) {
            DepositCrystal(ItemId);
            return;
        }

        uint FCPage = (uint)GetCurrentFCPage(addon);

        var invManager = InventoryManager.Instance();
        InventoryType? sourceInventory = GetInventoryItemPage(ItemId, itemHq, itemAmount, out short slot);
        short destSlot = CheckFCChestSlots(FCPage, ItemId, itemAmount, itemHq);
        if (sourceInventory != null && destSlot != -1) {
            try {
                AgentFreeCompanyChest.Instance()->MoveItemInChest((InventoryType)sourceInventory, (uint)slot, (InventoryType)FCPage, (uint)destSlot);
            }
            catch (Exception ex) {
                ex.Log();
            }
        }
    }

    private unsafe short CheckFCChestSlots(uint fCPage, uint ItemId, int stack, bool itemHq) {
        var invManager = InventoryManager.Instance();
        InventoryType fcPage = (InventoryType)fCPage;

        var container = invManager->GetInventoryContainer(fcPage);

        if (Svc.Data.GetExcelSheet<Item>()!.FindFirst(x => x.RowId == ItemId, out var sheetItem)) {
            for (var i = 0; i < container->Size; i++) {
                var item = container->GetInventorySlot(i);
                if (item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) && !itemHq || !item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) && itemHq) continue;

                if (item->ItemId == ItemId && (item->Quantity + stack) <= sheetItem.StackSize) {
                    return item->Slot;
                }
            }

            for (var i = 0; i < container->Size; i++) {
                var item = container->GetInventorySlot(i);

                if (item->ItemId == 0) {
                    return item->Slot;
                }
            }
        }

        return -1;
    }

    private unsafe InventoryType? GetInventoryItemPage(uint ItemId, bool itemHq, int itemAmount, out short slot) {
        var invManager = InventoryManager.Instance();

        var inventories = new List<InventoryType>
        {
            InventoryType.Inventory1,
            InventoryType.Inventory2,
            InventoryType.Inventory3,
            InventoryType.Inventory4,
        };

        foreach (var inv in inventories) {
            var container = invManager->GetInventoryContainer(inv);
            for (var i = 0; i < container->Size; i++) {
                var item = container->GetInventorySlot(i);

                if (item->ItemId == ItemId && item->Quantity == itemAmount) {
                    if (itemHq && item->Flags == InventoryItem.ItemFlags.HighQuality || !itemHq && item->Flags != InventoryItem.ItemFlags.HighQuality) {
                        slot = item->Slot;
                        return inv;
                    }
                }
            }
        }

        slot = -1;
        return null;
    }

    private string debugItem = string.Empty;

    public override void DrawDebug() {
        var open = GenericHelpers.TryGetAddonByName<AtkUnitBase>("FreeCompanyChest", out var addon) && addon->IsVisible;
        DebugTools.Addon("FreeCompanyChest");
        InventoryType? page = null;
        if (open) {
            page = GetCurrentFCPage(addon);
            DebugTools.Value("Page shown", page);
            if (addon->UldManager.NodeListCount > 7)
                DebugTools.Check("On an item tab (not crystals or gil)", !addon->UldManager.NodeList[4]->IsVisible() && !addon->UldManager.NodeList[7]->IsVisible());
        }
        DebugTools.Check("Ctrl shortcut held", ShortcutPressed, Config.UseShortcut ? null : "the shortcut option is off");
        DebugTools.Value("Amount waiting for the number prompt", pendingCrystalAmount is { } amount ? $"{amount}, set {pendingCrystalTime:HH:mm:ss}" : "(none)");
        DebugTools.Addon("InputNumeric");

        DebugTools.Group("Find an item");
        DebugTools.Input("Item id", ref debugItem, 16);
        if (!uint.TryParse(debugItem, out var id) || id == 0) return;
        DebugTools.Value("Item", DebugTools.ItemName(id));
        DebugTools.Value("Crystal", IsCrystal(id));
        DebugTools.ItemCount(id, "Carried");
        if (page is { } shown) {
            var slot = FindChestSlot(shown, id, false, out var quantity);
            DebugTools.Value("On this chest page (NQ)", slot < 0 ? "not there" : $"slot {slot}, {quantity}");
            slot = FindChestSlot(shown, id, true, out quantity);
            DebugTools.Value("On this chest page (HQ)", slot < 0 ? "not there" : $"slot {slot}, {quantity}");
        }
    }

    public override void Disable() {
        Svc.ContextMenu.OnMenuOpened -= AddInventoryItem;
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, "InputNumeric", OnInputNumeric);
        base.Disable();
    }

    public const int SatisfactionSupplyItemIdx = 0x54;
    public const int SatisfactionSupplyItem1Id = 0x80 + 1 * 0x3C;
    public const int SatisfactionSupplyItem2Id = 0x80 + 2 * 0x3C;
    public const int ContentsInfoDetailContextItemId = 0x17CC;
    public const int RecipeNoteContextItemId = 0x398;
    public const int AgentItemContextItemId = 0x28;
    public const int GatheringNoteContextItemId = 0xA0;
    public const int ItemSearchContextItemId = 0x1740;
    public const int ChatLogContextItemId = 0x948;

    public const int SubmarinePartsMenuContextItemId = 0x54;
    public const int ShopExchangeItemContextItemId = 0x54;
    public const int ShopContextMenuItemId = 0x54;
    public const int ShopExchangeCurrencyContextItemId = 0x54;
    public const int HWDSupplyContextItemId = 0x38C;
    public const int GrandCompanySupplyListContextItemId = 0x54;
    public const int GrandCompanyExchangeContextItemId = 0x54;

    private uint? GetGameObjectItemId(IMenuOpenedArgs args) {
        var item = args.AddonName switch {
            null => HandleNulls(),
            "Shop" => GetObjectItemId("Shop", ShopContextMenuItemId),
            "GrandCompanySupplyList" => GetObjectItemId("GrandCompanySupplyList", GrandCompanySupplyListContextItemId),
            "GrandCompanyExchange" => GetObjectItemId("GrandCompanyExchange", GrandCompanyExchangeContextItemId),
            "ShopExchangeCurrency" => GetObjectItemId("ShopExchangeCurrency", ShopExchangeCurrencyContextItemId),
            "SubmarinePartsMenu" => GetObjectItemId("SubmarinePartsMenu", SubmarinePartsMenuContextItemId),
            "ShopExchangeItem" => GetObjectItemId("ShopExchangeItem", ShopExchangeItemContextItemId),
            "ContentsInfoDetail" => GetObjectItemId("ContentsInfo", ContentsInfoDetailContextItemId),
            "RecipeNote" => GetObjectItemId("RecipeNote", RecipeNoteContextItemId),
            "RecipeTree" => GetObjectItemId(AgentById(AgentId.RecipeItemContext), AgentItemContextItemId),
            "RecipeMaterialList" => GetObjectItemId(AgentById(AgentId.RecipeItemContext), AgentItemContextItemId),
            "RecipeProductList" => GetObjectItemId(AgentById(AgentId.RecipeItemContext), AgentItemContextItemId),
            "GatheringNote" => GetObjectItemId("GatheringNote", GatheringNoteContextItemId),
            "ItemSearch" => GetObjectItemId(args.AgentPtr, ItemSearchContextItemId),
            "ChatLog" => GetObjectItemId("ChatLog", ChatLogContextItemId),
            _ => null,
        };
        if (item == null) {
            var guiHoveredItem = Svc.GameGui.HoveredItem;
            if (guiHoveredItem is >= 2000000 or 0) return null;
            item = (uint)guiHoveredItem % 500_000;
        }

        return item;
    }

    private static uint GetObjectItemId(uint itemId) => ItemUtil.GetBaseId(itemId).ItemId;

    private unsafe uint? GetObjectItemId(IntPtr agent, int offset)
        => agent != IntPtr.Zero ? GetObjectItemId(*(uint*)(agent + offset)) : null;

    private uint? GetObjectItemId(string name, int offset)
        => GetObjectItemId(Svc.GameGui.FindAgentInterface(name), offset);

    private unsafe uint? HandleSatisfactionSupply() {
        var agent = Svc.GameGui.FindAgentInterface("SatisfactionSupply");
        if (agent == IntPtr.Zero)
            return null;

        var itemIdx = *(byte*)(agent + SatisfactionSupplyItemIdx);
        return itemIdx switch {
            1 => GetObjectItemId(*(uint*)(agent + SatisfactionSupplyItem1Id)),
            2 => GetObjectItemId(*(uint*)(agent + SatisfactionSupplyItem2Id)),
            _ => null,
        };
    }
    private unsafe uint? HandleHWDSupply() {
        var agent = Svc.GameGui.FindAgentInterface("HWDSupply");
        if (agent == IntPtr.Zero)
            return null;

        return GetObjectItemId(*(uint*)(agent + HWDSupplyContextItemId));
    }

    private uint? HandleNulls() {
        var itemId = HandleSatisfactionSupply() ?? HandleHWDSupply();
        return itemId;
    }

    private unsafe IntPtr AgentById(AgentId id) {
        var uiModule = (UIModule*)Svc.GameGui.GetUIModule().Address;
        var agents = uiModule->GetAgentModule();
        var agent = agents->GetAgentByInternalId(id);
        return (IntPtr)agent;
    }
}
