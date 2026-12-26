using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using PandorasBox.FeaturesSetup;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Strings = PandorasBox.Resources.Features.Actions.ActionsStrings;

namespace PandorasBox.Features.Actions;

public unsafe class AutoProspectTriangulate : Feature<AutoProspectTriangulate.Configs> {
    public override string Name => Strings.AutoProspectTriangulate_Name;

    public override string Description => Strings.AutoProspectTriangulate_Description;

    public override FeatureType FeatureType => FeatureType.Actions;

    public override bool UseAutoConfig => true;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.SetDelaySeconds), FloatMin = 0.1f, FloatMax = 10f, EditorSize = 300)]
        public float ThrottleF = 0.1f;

        [FeatureConfigOption(nameof(Strings.AutoProspectTriangulate_IncludeTruthOfMountainsForests), "", 1)]
        public bool AddTruth = false;
    }

    private void ActivateBuff(uint? jobValue) {
        if (jobValue is null) return;
        if (jobValue is not (16 or 17)) return;
        if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas]) return;
        TaskManager.EnqueueDelay((int)(Config.ThrottleF * 1000));
        if (LocalPlayer?.StatusList.Count(x => x.StatusId is 217 or 225) == 2)
            return;
        if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Gathering]) {
            TaskManager.Abort();
            return;
        }

        if (jobValue == 16 && GetActionStatus(ActionType.Action, 210) == 0) {
            TaskManager.Enqueue(() => UseAction(ActionType.Action, 210));
            if (Config.AddTruth && GetActionStatus(ActionType.Action, 221) == 0) {
                TaskManager.Enqueue(() => UseAction(ActionType.Action, 221));
            }
            return;
        }
        if (jobValue == 17 && GetActionStatus(ActionType.Action, 227) == 0) {
            TaskManager.Enqueue(() => UseAction(ActionType.Action, 227));
            if (Config.AddTruth && GetActionStatus(ActionType.Action, 238) == 0) {
                TaskManager.Enqueue(() => UseAction(ActionType.Action, 238));
            }
            return;
        }
    }

    public override void Enable() {
        Events.OnJobChanged += ActivateBuff;
        base.Enable();
    }

    public override void DrawDebug() {
        DebugTools.Check("On Miner or Botanist", LocalPlayer?.ClassJob.RowId is 16 or 17, $"job {LocalPlayer?.ClassJob.RowId}");
        DebugTools.Status(225);
        DebugTools.Status(217);
        DebugTools.Condition(ConditionFlag.Gathering, false);
        DebugTools.Condition(ConditionFlag.BetweenAreas, false);
        foreach (var action in new uint[] { 210, 221, 227, 238 })
            DebugTools.Action(ActionType.Action, action);
        if (DebugTools.Button("Run the job-change handler now"))
            ActivateBuff(LocalPlayer?.ClassJob.RowId);
    }

    public override void Disable() {
        Events.OnJobChanged -= ActivateBuff;
        base.Disable();
    }
}
