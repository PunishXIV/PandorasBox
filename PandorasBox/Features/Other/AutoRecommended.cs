using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using Strings = PandorasBox.Resources.Features.Other.OtherStrings;

namespace PandorasBox.Features.Other;

public unsafe class AutoRecommended : Feature<AutoRecommended.Configs> {
    public override string Name => Strings.AutoRecommended_Name;

    public override string Description => Strings.AutoRecommended_Description;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.AutoRecommended_UpdateGearset))]
        public bool UpdateGearset = false;
    }

    public override FeatureType FeatureType => FeatureType.Other;

    public override bool UseAutoConfig => true;

    public override void Enable() {
        Events.OnJobChanged += AutoEquip;
        base.Enable();
    }

    private void AutoEquip(uint? jobId) {
        if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat]) return;
        if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas]) return;
        var mod = RecommendEquipModule.Instance();
        //TaskManager.Abort();
        TaskManager!.EnqueueDelay(500);
        TaskManager.EnqueueWithTimeout(() => mod->SetupForClassJob((byte)LocalPlayer!.ClassJob.RowId), 500);
        TaskManager.EnqueueWithTimeout(() => mod->EquipRecommendedGear(), 500);

        if (Config.UpdateGearset) {
            var id = RaptureGearsetModule.Instance()->CurrentGearsetIndex;
            TaskManager.EnqueueDelay(1000);
            TaskManager.Enqueue(() => RaptureGearsetModule.Instance()->UpdateGearset(id));
        }
    }

    public override void DrawDebug() {
        DebugTools.Value("Job", LocalPlayer?.ClassJob.RowId);
        DebugTools.Value("Current gearset", RaptureGearsetModule.Instance()->CurrentGearsetIndex + 1);
        DebugTools.Condition(Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat, false);
        DebugTools.Condition(Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas, false);
        if (DebugTools.Button("Equip recommended gear now", LocalPlayer != null, Config.UpdateGearset ? "Also updates the current gearset." : null))
            AutoEquip(LocalPlayer?.ClassJob.RowId);
    }

    public override void Disable() {
        Events.OnJobChanged -= AutoEquip;
        base.Disable();
    }
}
