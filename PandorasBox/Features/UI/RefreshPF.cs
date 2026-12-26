using ECommons.Automation;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PandorasBox.FeaturesSetup;
using System;
using static ECommons.GenericHelpers;
using Strings = PandorasBox.Resources.Features.UI.UIStrings;

namespace PandorasBox.Features.UI;

internal class RefreshPF : Feature<RefreshPF.Configs> {
    public override string Name => Strings.RefreshPF_Name;
    public override string Description => Strings.RefreshPF_Description;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.RefreshPF_RefreshIntervalSeconds), IntMin = 2, IntMax = 60, EditorSize = 300)]
        public int Refresh = 10;
    }

    public override bool UseAutoConfig => true;

    public override FeatureType FeatureType => FeatureType.UI;

    private long ThrottleTime = Environment.TickCount64;

    public override void Enable() {
        Svc.Framework.Update += RunFeature;
        base.Enable();
    }

    private unsafe void RunFeature(IFramework framework) {
        if (TryGetAddonByName<AtkUnitBase>("LookingForGroup", out var addon) && addon is not null && addon->IsVisible) {
            var refreshBtn = addon->UldManager.SearchNodeById(47)->GetAsAtkComponentButton();

            if (Environment.TickCount64 >= ThrottleTime) {
                ThrottleTime = Environment.TickCount64 + Config.Refresh * 1000;
                Callback.Fire(addon, true, 17);

            }
        }
    }

    public override unsafe void DrawDebug() {
        var addon = DebugTools.Addon("LookingForGroup");
        DebugTools.Value("Next refresh in", $"{Math.Max(0, ThrottleTime - Environment.TickCount64) / 1000f:0.0}s");
        if (DebugTools.Button("Refresh now", addon != null && addon->IsVisible))
            Callback.Fire(addon, true, 17);
        DebugTools.SameLine();
        if (DebugTools.Button("Refresh on the next frame", tooltip: "Restarts the timer at zero."))
            ThrottleTime = Environment.TickCount64;
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        base.Disable();
    }
}
