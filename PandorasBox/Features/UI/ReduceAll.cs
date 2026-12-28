using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using ECommons.DalamudServices;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using PandorasBox.UI;
using static ECommons.GenericHelpers;
using Strings = PandorasBox.Resources.Features.UI.UIStrings;

namespace PandorasBox.Features.UI;

public unsafe class ReduceAll : Feature {
    public override string Name => Strings.ReduceAll_Name;

    public override string Description => Strings.ReduceAll_Description;

    public override FeatureType FeatureType => FeatureType.UI;

    private const string SelectorAddon = "PurifyItemSelector";

    // PurifyItemSelector's nodes. The button takes the place of the column header row.
    private const uint HeaderRowNodeId = 2;
    private const uint SeparatorNodeId = 5;
    private const uint ListNodeId = 6;
    private const uint NoItemsTextNodeId = 7;
    private const uint WindowNodeId = 8;
    // The window frame's pieces that stretch with its height.
    private static readonly uint[] WindowFrameStretchedNodeIds = [9, 10, 11, 13];

    // The header row is 16 tall; this brings the button up to the game's usual 28.
    private const int ExtraButtonHeight = 12;

    private AddonButton? button;
    private nint enlargedAddon;

    internal bool Reducing;

    private GameProgressWindow? progressWindow;
    private int reducedCount;
    private int totalToReduce;

    public override void Enable() {
        button?.Dispose();
        button = new AddonButton(SelectorAddon, addon => addon->GetNodeById(HeaderRowNodeId), AddonButton.Placement.ReplaceAnchor,
            label: () => IsMounted ? Strings.ReduceAll_DismountToReduce : NeedsFallbackAbort ? Strings.ReduceAll_ReducingClickToAbort : Strings.ReduceAll_ReduceAll,
            onClick: ToggleReduce,
            enabled: () => !IsMounted && (!Reducing || NeedsFallbackAbort),
            onUpdate: AbortIfHidden,
            pressThroughWhen: () => NeedsFallbackAbort);
        button.Enable();
        progressWindow = new GameProgressWindow(Strings.ReduceAll_ReduceAll, Strings.ReduceAll_EndReduction, StopReducing);
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, SelectorAddon, OnSelectorSetup);
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, SelectorAddon, OnSelectorFinalize);
        if (TryGetAddonByName<AtkUnitBase>(SelectorAddon, out var openAddon) && openAddon->IsReady)
            MakeRoomForButton(openAddon);
        base.Enable();
    }

    private void OnSelectorSetup(AddonEvent type, AddonArgs args) => MakeRoomForButton((AtkUnitBase*)args.Addon.Address);

    private void OnSelectorFinalize(AddonEvent type, AddonArgs args) {
        if (args.Addon.Address == enlargedAddon) enlargedAddon = 0;
    }

    private void MakeRoomForButton(AtkUnitBase* addon) {
        if (enlargedAddon == (nint)addon) return;
        Resize(addon, ExtraButtonHeight);
        enlargedAddon = (nint)addon;
    }

    private void RestoreLayout() {
        if (enlargedAddon == 0) return;
        if (TryGetAddonByName<AtkUnitBase>(SelectorAddon, out var addon) && (nint)addon == enlargedAddon)
            Resize(addon, -ExtraButtonHeight);
        enlargedAddon = 0;
    }

    // Makes the header row taller by moving everything under it down and growing the window to match.
    private static void Resize(AtkUnitBase* addon, int delta) {
        Heighten(addon->GetNodeById(HeaderRowNodeId), delta);
        foreach (var id in (uint[])[SeparatorNodeId, ListNodeId, NoItemsTextNodeId]) {
            var node = addon->GetNodeById(id);
            if (node != null) node->SetYFloat(node->Y + delta);
        }

        Heighten(addon->RootNode, delta);
        var windowNode = addon->GetComponentNodeById(WindowNodeId);
        if (windowNode == null) return;

        Heighten(&windowNode->AtkResNode, delta);
        if (windowNode->Component == null) return;

        foreach (var id in WindowFrameStretchedNodeIds)
            Heighten(windowNode->Component->UldManager.SearchNodeById(id), delta);
    }

    private static void Heighten(AtkResNode* node, int delta) {
        if (node != null) node->SetHeight((ushort)(node->Height + delta));
    }

    // Stopping is normally done from the progress window's button; this one only takes over if that window isn't up.
    private bool NeedsFallbackAbort => Reducing && progressWindow?.IsShown != true;

    private static bool IsMounted => Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Mounted];

    private void AbortIfHidden(AtkUnitBase* addon) {
        if (addon->IsVisible)
            return;

        if (Reducing) progressWindow?.ShowFinished(reducedCount, Strings.ReduceAll_AetherialReductionStopped);
        Reducing = false;
        TaskManager.Abort();
        TaskManager.Enqueue(YesAlready.Unlock);
    }

    private void ToggleReduce() {
        if (!Reducing)
            StartReducing();
        else
            StopReducing();
    }

    internal void StartReducing() {
        if (Reducing) return;

        // Don't start a run that has nothing to do; say so instead.
        if (!TryGetAddonByName<AtkUnitBase>("PurifyItemSelector", out var addon)) return;
        if (GetItemCount(addon) == 0) {
            PrintModuleMessage(Strings.ReduceAll_NoItemsInList);
            return;
        }

        reducedCount = 0;
        totalToReduce = GetItemCount(addon);
        progressWindow?.ShowProgress(0, totalToReduce, Strings.ReduceAll_AetherialReduction);
        Reducing = true;
        TaskManager.Enqueue(YesAlready.Lock);
        TaskManager.Enqueue(TryReduceAll);
        TaskManager.Enqueue(YesAlready.Unlock);
    }

    private void StopReducing() {
        Reducing = false;
        TaskManager.Abort();
        TaskManager.Enqueue(YesAlready.Unlock);
        progressWindow?.ShowFinished(reducedCount, Strings.ReduceAll_AetherialReductionStopped);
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
            TaskManager.Enqueue(() => {
                Reducing = false;
                progressWindow?.ShowFinished(reducedCount, Strings.ReduceAll_AetherialReductionComplete);
            });
        }
    }

    private bool? ConfirmDialog() {
        if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied39]) return false;
        if (TryGetAddonByName<AtkUnitBase>("PurifyResult", out var addon)) {
            addon->Close(true);
            reducedCount++;
            if (reducedCount < totalToReduce)
                progressWindow?.ShowProgress(reducedCount, totalToReduce, Strings.ReduceAll_AetherialReduction);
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
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, SelectorAddon, OnSelectorSetup);
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreFinalize, SelectorAddon, OnSelectorFinalize);
        RestoreLayout();
        button?.Dispose();
        button = null;
        if (Reducing) StopReducing();
        progressWindow?.Dispose();
        progressWindow = null;
        base.Disable();
    }
}
