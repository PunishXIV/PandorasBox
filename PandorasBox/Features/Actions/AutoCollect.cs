using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using PandorasBox.FeaturesSetup;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Strings = PandorasBox.Resources.Features.Actions.ActionsStrings;

namespace PandorasBox.Features.Actions;

public unsafe class AutoCollect : Feature<AutoCollect.Configs> {
    public override string Name => Strings.AutoCollect_Name;

    public override string Description => Strings.AutoCollect_Description;

    public override FeatureType FeatureType => FeatureType.Actions;

    public override bool UseAutoConfig => true;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.SetDelaySeconds), FloatMin = 0.1f, FloatMax = 10f, EditorSize = 300)]
        public float ThrottleF = 0.1f;
    }

    private void ActivateBuff(uint? jobValue) {
        if (jobValue is null) return;
        if (jobValue is not 18) return;
        if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas]) return;
        TaskManager.EnqueueDelay((int)(Config.ThrottleF * 1000));
        if (LocalPlayer?.StatusList.Count(x => x.StatusId == 805) == 1)
            return;
        if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Gathering]) {
            TaskManager.Abort();
            return;
        }

        if (jobValue == 18 && GetActionStatus(ActionType.Action, 4101) == 0) {
            TaskManager.Enqueue(() => UseAction(ActionType.Action, 4101));
            return;
        }
    }

    public override void Enable() {
        Events.OnJobChanged += ActivateBuff;
        base.Enable();
    }

    public override void DrawDebug() {
        DebugTools.Check("On Fisher", LocalPlayer?.ClassJob.RowId == 18, $"job {LocalPlayer?.ClassJob.RowId}");
        DebugTools.Status(805);
        DebugTools.Condition(ConditionFlag.Gathering, false);
        DebugTools.Condition(ConditionFlag.BetweenAreas, false);
        DebugTools.Action(ActionType.Action, 4101);
        if (DebugTools.Button("Run the job-change handler now"))
            ActivateBuff(LocalPlayer?.ClassJob.RowId);
    }

    public override void Disable() {
        Events.OnJobChanged -= ActivateBuff;
        base.Disable();
    }
}
