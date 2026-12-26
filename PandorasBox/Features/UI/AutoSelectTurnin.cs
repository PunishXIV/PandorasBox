using ECommons.Automation;
using ECommons.DalamudServices;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PandorasBox.FeaturesSetup;
using System;
using System.Collections.Generic;
using static ECommons.GenericHelpers;
using Strings = PandorasBox.Resources.Features.UI.UIStrings;

namespace PandorasBox.Features.UI;

public unsafe class AutoSelectTurnin : Feature<AutoSelectTurnin.Configs> {
    public override string Name => Strings.AutoSelectTurnin_Name;

    public override string Description => Strings.AutoSelectTurnin_Description;

    public override FeatureType FeatureType => FeatureType.UI;

    private List<int> SlotsFilled { get; set; } = [];

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.AutoSelectTurnin_AutomaticallyConfirm))]
        public bool AutoConfirm = false;
    }

    public override bool UseAutoConfig => true;

    public override void Enable() {
        Svc.Framework.Update += RunFeature;
        base.Enable();
    }

    private void RunFeature(IFramework framework) {
        if (TryGetAddonByName<AddonRequest>("Request", out var addon)) {
            for (var i = 1; i <= addon->EntryCount; i++) {
                if (SlotsFilled.Contains(addon->EntryCount)) ConfirmOrAbort(addon);
                if (SlotsFilled.Contains(i)) return;
                var val = i;
                TaskManager.EnqueueDelay(10);
                TaskManager.Enqueue(() => TryClickItem(addon, val));
            }
        }
        else {
            SlotsFilled.Clear();
            TaskManager.Abort();
        }
    }

    private bool? TryClickItem(AddonRequest* addon, int i) {
        if (SlotsFilled.Contains(i)) return true;

        if (!TryGetAddonByName<AtkUnitBase>("ContextIconMenu", out var contextMenu) || !contextMenu->IsVisible) {
            var slot = i - 1;
            var unk = 44 * i + (i - 1);

            Callback.Fire(&addon->AtkUnitBase, false, 2, slot, 0, 0);

            return false;
        }
        else {
            Callback.Fire(contextMenu, false, 0, 0, 1021003, 0, 0);
            Svc.Log.Debug($"Filled slot {i}");
            SlotsFilled.Add(i);
            return true;
        }
    }

    private bool? ConfirmOrAbort(AddonRequest* addon) {
        if (!Config.AutoConfirm) {
            TaskManager.Abort();
            return true;
        }
        else {
            if (addon->HandOverButton != null && addon->HandOverButton->IsEnabled) {
                new AddonMaster.Request((IntPtr)addon).HandOver();
                return true;
            }
            return false;
        }
    }

    public override void DrawDebug() {
        DebugTools.Value("Slots filled", SlotsFilled.Count == 0 ? "(none)" : string.Join(", ", SlotsFilled));
        if (TryGetAddonByName<AddonRequest>("Request", out var addon)) {
            DebugTools.Addon("Request");
            DebugTools.Value("Slots to fill", addon->EntryCount);
            DebugTools.Check("Hand Over enabled", addon->HandOverButton != null && addon->HandOverButton->IsEnabled);
            if (DebugTools.Button("Run the hand-over step now", tooltip: Config.AutoConfirm ? null : "With Automatically Confirm off this only stops the queue."))
                ConfirmOrAbort(addon);
        }
        else {
            DebugTools.Addon("Request");
        }
        DebugTools.Addon("ContextIconMenu");
        if (DebugTools.Button("Forget the filled slots", SlotsFilled.Count > 0)) SlotsFilled.Clear();
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        SlotsFilled.Clear();
        base.Disable();
    }
}
