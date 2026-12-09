using ECommons.DalamudServices;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using PandorasBox.UI;
using static ECommons.GenericHelpers;

namespace PandorasBox.Features.UI;

public unsafe class ReduceAll : Feature {
    public override string Name => "Reduce All Items";

    public override string Description => "Adds a button to Aetherial Reduction to process all items.";

    public override FeatureType FeatureType => FeatureType.UI;

    private AddonButton? button;

    internal bool Reducing;
    public override void Enable() {
        button?.Dispose();
        button = new AddonButton("PurifyItemSelector", addon => addon->GetNodeById(2), AddonButton.Placement.ReplaceAnchor,
            label: () => IsMounted ? "Dismount to Reduce" : Reducing ? "Reducing.\nClick to abort." : "Reduce All",
            onClick: ToggleReduce,
            enabled: () => !IsMounted,
            onUpdate: AbortIfHidden,
            pressThroughWhen: () => Reducing);
        button.Enable();
        base.Enable();
    }

    private static bool IsMounted => Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Mounted];

    private void AbortIfHidden(AtkUnitBase* addon) {
        if (addon->IsVisible)
            return;

        Reducing = false;
        TaskManager.Abort();
        TaskManager.Enqueue(YesAlready.Unlock);
    }

    private void ToggleReduce() {
        if (!Reducing) {
            // Don't start a run that has nothing to do; say so instead.
            if (!TryGetAddonByName<AtkUnitBase>("PurifyItemSelector", out var addon)) return;
            if (GetItemCount(addon) == 0) {
                PrintModuleMessage("There are no items in this list to reduce.");
                return;
            }

            Reducing = true;
            TaskManager.Enqueue(YesAlready.Lock);
            TaskManager.Enqueue(TryReduceAll);
            TaskManager.Enqueue(YesAlready.Unlock);
        }
        else {
            Reducing = false;
            TaskManager.Abort();
            TaskManager.Enqueue(YesAlready.Unlock);
        }
    }

    // How many items the window's list is offering.
    private static int GetItemCount(AtkUnitBase* addon) {
        var listNode = AtkResNodeHelper.GetNativeNode(addon, 3);
        var list = listNode != null ? listNode->GetAsAtkComponentList() : null;
        return list != null ? list->ListLength : 0;
    }

    private void TryReduceAll() {
        if (TryGetAddonByName<AtkUnitBase>("PurifyItemSelector", out var addon)) {
            var length = GetItemCount(addon);

            for (var i = 1; i <= length; i++) {
                TaskManager.InsertMulti([new(() => SelectFirstItem(addon)), new(ConfirmDialog)]);
            }
            // Enqueued, not inserted: an inserted task would run before the items above and clear the flag
            // while the reduction is still going, turning the abort click into a second start.
            TaskManager.Enqueue(() => { Reducing = false; });
        }
    }

    private bool? ConfirmDialog() {
        if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied39]) return false;
        if (TryGetAddonByName<AtkUnitBase>("PurifyResult", out var addon)) {
            addon->Close(true);
            return true;
        }

        return false;
    }

    private bool? SelectFirstItem(AtkUnitBase* addon) {
        if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied39]) return false;
        TaskManager.InsertMulti([new(() => EzThrottler.Throttle("Generating", 1000)), new(() => EzThrottler.Check("Generating"))]);

        var values = stackalloc AtkValue[2];
        values[0] = new() {
            Type = AtkValueType.Int,
            Int = 12,
        };
        values[1] = new() {
            Type = AtkValueType.UInt,
            UInt = 0,
        };

        addon->FireCallback(2, values);

        return true;
    }

    public override void DrawDebug() {
        DebugTools.Value("Reducing", Reducing);
        var addon = DebugTools.Addon("PurifyItemSelector");
        if (addon != null) DebugTools.Value("Items in the list", GetItemCount(addon));
        DebugTools.Addon("PurifyResult");
        DebugTools.Condition(Dalamud.Game.ClientState.Conditions.ConditionFlag.Mounted, false);
        DebugTools.Condition(Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied39, false);
        DebugTools.Throttle("Generating");
        if (DebugTools.Button("Stop and clear the Reducing flag", Reducing || TaskManager.IsBusy)) {
            Reducing = false;
            TaskManager.Abort();
            YesAlready.Unlock();
        }
    }

    public override void Disable() {
        button?.Dispose();
        button = null;
        base.Disable();
    }
}
