using ECommons.Automation;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PandorasBox.FeaturesSetup;
using System;
using static ECommons.GenericHelpers;

namespace PandorasBox.Features.UI;

internal class RefreshPF : Feature<RefreshPF.Configs> {
    public override string Name { get; } = "Automatically Refresh Party Finder";
    public override string Description { get; } = "Refreshes the Party Finder at set intervals";

    public class Configs : FeatureConfig {
        [FeatureConfigOption("Refresh Interval (seconds)", IntMin = 2, IntMax = 60, EditorSize = 300)]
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

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        base.Disable();
    }
}
