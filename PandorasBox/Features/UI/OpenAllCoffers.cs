using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using System.Collections.Generic;
using Strings = PandorasBox.Resources.Features.UI.UIStrings;

namespace PandorasBox.Features.UI;

public class OpenAllCoffers : Feature {
    public override string Name => Strings.OpenAllCoffers_Name;

    public override string Description => Strings.OpenAllCoffers_Description;

    public override FeatureType FeatureType => FeatureType.UI;

    private static SeString OpenString => new SeString(PandoraPayload.Payloads.ToArray()).Append(new TextPayload(Strings.OpenAllCoffers_OpenAll));

    public override void Enable() {
        Svc.ContextMenu.OnMenuOpened += AddInventoryItem;
        base.Enable();
    }

    private void AddInventoryItem(IMenuOpenedArgs args) {
        if (args.MenuType != ContextMenuType.Inventory) return;
        var argItem = ((MenuTargetInventory)args.Target).TargetItem!.Value;
        var item = CheckInventoryItem(argItem.ItemId);
        if (item != null)
            args.AddMenuItem(item);
    }

    // Stacking items that are opened from the inventory, such as coffers.
    internal static bool CanOpenAll(uint itemId) =>
        Svc.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var sheetItem)
        && sheetItem.StackSize > 1
        && sheetItem.ItemAction.RowId is 388 or 367 or 2462;

    private MenuItem? CheckInventoryItem(uint ItemId) {
        if (!CanOpenAll(ItemId)) return null;

        var menuItem = new MenuItem {
            Name = OpenString
        };
        menuItem.OnClicked += _ => OpenAll(ItemId);
        return menuItem;
    }

    internal void OpenAll(uint itemId) => TaskManager.Enqueue(() => OpenItem(itemId));

    private unsafe bool? OpenItem(uint ItemId) {
        var invId = AgentModule.Instance()->GetAgentByInternalId(AgentId.Inventory)->GetAddonId();

        if (IsMoving()) {
            return null;
        }

        if (!IsInventoryFree()) {
            return null;
        }

        if (InventoryManager.Instance()->GetInventoryItemCount(ItemId) == 0) {
            return true;
        }

        TaskManager.Enqueue(() => !Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Casting]);
        TaskManager.Enqueue(() => GetActionStatus(ActionType.Item, ItemId, LocalPlayer!.GameObjectId) == 0);
        TaskManager.Enqueue(() => ActionManager.Instance()->AnimationLock == 0);
        TaskManager.Enqueue(() => OpenItem(ItemId));

        AgentInventoryContext.Instance()->UseItem(ItemId);

        return true;
    }

    public override unsafe void DrawDebug() {
        DebugTools.Value("Free inventory slots", GetInventoryFreeSlotCount());
        DebugTools.Check("Standing still", !IsMoving());

        var im = InventoryManager.Instance();
        var openable = new SortedSet<uint>();
        foreach (var type in new[] { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 }) {
            var container = im->GetInventoryContainer(type);
            for (var i = 0; i < container->Size; i++) {
                var id = container->GetInventorySlot(i)->ItemId;
                if (id != 0 && CanOpenAll(id)) openable.Add(id);
            }
        }
        DebugTools.Group("Items that get the Open All option");
        if (openable.Count == 0) {
            DebugTools.Hint("None in your inventory.");
            return;
        }
        using var table = DebugTools.Table("###openable", openable.Count, "Item", "Carried", "");
        if (!table) return;
        foreach (var id in openable) {
            DebugTools.BeginRow();
            DebugTools.Cell(DebugTools.ItemName(id));
            DebugTools.Cell(im->GetInventoryItemCount(id));
            DebugTools.Cell();
            if (DebugTools.SmallButton("Open all", id)) TaskManager.Enqueue(() => OpenItem(id));
        }
    }

    public override void Disable() {
        Svc.ContextMenu.OnMenuOpened -= AddInventoryItem;
        base.Disable();
    }
}
