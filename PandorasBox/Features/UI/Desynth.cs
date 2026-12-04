using System;
using System.Collections.Generic;
using Dalamud.Hooking;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using PandorasBox.UI;
using static ECommons.GenericHelpers;

namespace PandorasBox.Features.UI;

public unsafe class Desynth : Feature {
    public override string Name => "Desynth All";

    public override string Description => "Adds a button to the desynthesis window to desynth all from the current dropdown. (Disclaimer: Pandora takes no responsibility for the loss of any Ultimate weapons or other rare items. Please use responsibly.)";

    private delegate IntPtr UpdateItemDelegate(IntPtr a1, ulong index, IntPtr a3, ulong a4);
    private Hook<AddonSalvageItemSelector.Delegates.PopulateSalvageItemListItem> updateItemHook = null!;

    private Dictionary<int, Item> ListItems { get; set; } = [];
    public override FeatureType FeatureType => FeatureType.UI;

    private AddonButton? button;

    private bool Desynthing { get; set; } = false;
    public override void Enable() {
        button?.Dispose();
        button = new AddonButton("SalvageItemSelector", addon => addon->GetNodeById(6), AddonButton.Placement.RightOfAnchor,
            label: () => IsMounted ? "Dismount to Desynth" : Desynthing ? "Desynthing.\nClick to Abort." : "Desynth All",
            onClick: ToggleDesynth,
            enabled: () => !IsMounted,
            pressThroughWhen: () => Desynthing);
        button.Enable();
        updateItemHook ??= Svc.Hook.HookFromAddress<AddonSalvageItemSelector.Delegates.PopulateSalvageItemListItem>((nint)AddonSalvageItemSelector.MemberFunctionPointers.PopulateSalvageItemListItem, UpdateItemDetour);
        updateItemHook?.Enable();
        base.Enable();
    }

    private void UpdateItemDetour(AddonSalvageItemSelector* thisPtr, int index, AtkResNode** nodeList, AtkComponentListItemRenderer* listItemRenderer) {
        if (TryGetAddonByName<AddonSalvageItemSelector>("SalvageItemSelector", out var addon)) {
            if (index > addon->ItemCount) {
                updateItemHook.Original(thisPtr, index, nodeList, listItemRenderer);
                return;
            }

            var salvageItem = addon->Items[index];
            var item = InventoryManager.Instance()->GetInventoryContainer(salvageItem.Inventory)->GetInventorySlot(salvageItem.Slot);
            var itemData = Svc.Data.Excel.GetSheet<Item>().GetRow(item->ItemId);

            if (ListItems.ContainsKey(index))
                ListItems[index] = itemData;
            else
                ListItems.TryAdd(index, itemData);
        }
        updateItemHook.Original(thisPtr, index, nodeList, listItemRenderer);
    }

    private static bool IsMounted => Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Mounted];

    private void ToggleDesynth() {
        if (!Desynthing) {
            Desynthing = true;
            TaskManager.Enqueue(YesAlready.Lock);
            TaskManager.Enqueue(TryDesynthAll);
        }
        else {
            Desynthing = false;
            TaskManager.Abort();
            TaskManager.Enqueue(YesAlready.Unlock);
        }
    }

    private void TryDesynthAll() {
        if (TryGetAddonByName<AddonSalvageItemSelector>("SalvageItemSelector", out var addon)) {
            if (addon->ItemCount > 0) {
                TaskManager.Enqueue(DesynthFirst, "Desynthing");
                TaskManager.EnqueueWithTimeout(ConfirmDesynth, 2000, "Confirm Desynth");
                TaskManager.EnqueueWithTimeout(CloseResults, 9000, "Close Results");
                TaskManager.EnqueueDelay(500);
                TaskManager.Enqueue(TryDesynthAll, "Repeat Loop");
            }
            else {
                Desynthing = false;
                YesAlready.Unlock();
            }
        }
    }

    private bool? CloseResults() {
        if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied]) return false;
        if (!TryGetAddonByName<AtkUnitBase>("SalvageResult", out var addon) || !addon->IsVisible) return false;
        addon->Close(true);
        return true;
    }

    private bool? ConfirmDesynth() {
        if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied]) return false;
        if (!TryGetAddonByName<AtkUnitBase>("SalvageDialog", out var addon) || !addon->IsVisible) return false;
        ECommons.Automation.Callback.Fire(addon, false, 0, false);
        return Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied39];
    }

    private static bool? DesynthFirst() {
        if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied]) return false;
        if (!TryGetAddonByName<AtkUnitBase>("SalvageItemSelector", out var addon)) return null;
        ECommons.Automation.Callback.Fire(addon, false, 12, 0);
        return true;
    }

    public override void Disable() {
        button?.Dispose();
        button = null;
        updateItemHook?.Disable();
        base.Disable();
    }

    public override void Dispose() => updateItemHook?.Dispose();
}
