using Dalamud.Game.ClientState.Conditions;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using Strings = PandorasBox.Resources.Features.Actions.ActionsStrings;

namespace PandorasBox.Features.Actions;

public unsafe class AutoFairy : Feature<AutoFairy.Configs> {
    public override string Name => Strings.AutoFairy_Name;

    public override string Description => Strings.AutoFairy_Description;

    public override FeatureType FeatureType => FeatureType.Actions;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.SetDelaySeconds), FloatMin = 0.1f, FloatMax = 10f, EditorSize = 300)]
        public float ThrottleF = 0.1f;

        [FeatureConfigOption(nameof(Strings.AutoFairy_TriggerAtDutyStart))]
        public bool DutyStart = false;

        [FeatureConfigOption(nameof(Strings.AutoFairy_TriggerOnRespawn))]
        public bool OnRespawn = false;

        [FeatureConfigOption(nameof(Strings.AutoFairy_TriggerOnJobChange))]
        public bool OnJobChange = true;
    }

    public override bool UseAutoConfig => true;

    public override void Enable() {
        Events.OnJobChanged += RunFeature;
        Svc.ClientState.TerritoryChanged += CheckForDuty;
        Svc.Condition.ConditionChange += CheckIfRespawned;
        base.Enable();
    }

    private void CheckForDuty(uint obj) {
        if (!Config.DutyStart) return;

        if (CurrentDutyId == 0) return;

        TaskManager.Enqueue(() => !Svc.Condition[ConditionFlag.BetweenAreas]);
        TaskManager.Enqueue(() => GetActionStatus(ActionType.Action, 7) == 0);
        TaskManager.EnqueueDelay((int)(Config.ThrottleF * 1000));
        TaskManager.EnqueueWithTimeout(() => TrySummon(LocalPlayer?.ClassJob.RowId), 5000);
    }

    private void RunFeature(uint? jobId) {
        if (!Config.OnJobChange) return;

        if (Svc.Condition[ConditionFlag.BetweenAreas]) return;
        if (jobId is 26 or 27 or 28) {
            TaskManager.EnqueueDelay((int)(Config.ThrottleF * 1000));
            TaskManager.EnqueueWithTimeout(() => TrySummon(jobId), 5000);
        }
    }

    private void CheckIfRespawned(ConditionFlag flag, bool value) {
        if (!Config.OnRespawn) return;

        if (flag == ConditionFlag.Unconscious && !value && !Svc.Condition[ConditionFlag.InCombat]) {
            TaskManager.Enqueue(() => !Svc.Condition[ConditionFlag.Unconscious], "CheckConditionUnconscious");
            TaskManager.Enqueue(() => !Svc.Condition[ConditionFlag.BetweenAreas], "CheckConditionBetweenAreas");
            TaskManager.Enqueue(() => GetActionStatus(ActionType.Action, 7) == 0);
            TaskManager.EnqueueDelay(2500);
            TaskManager.EnqueueDelay((int)(Config.ThrottleF * 1000));
            TaskManager.EnqueueWithTimeout(() => TrySummon(LocalPlayer?.ClassJob.RowId), 5000);
        }
    }

    public bool TrySummon(uint? jobId) {
        if (Svc.Buddies.PetBuddy != null) return true;

        if (jobId is 26 or 27) {
            if (GetActionStatus(ActionType.Action, 25798) != 0) return false;

            UseAction(ActionType.Action, 25798);
        }
        if (jobId is 28) {
            if (GetActionStatus(ActionType.Action, 17215) != 0) return false;

            UseAction(ActionType.Action, 17215);
            return true;
        }
        return true;
    }
    public override void DrawDebug() {
        var job = LocalPlayer?.ClassJob.RowId;
        var petJob = job is 26 or 27 or 28;
        DebugTools.Check("On Arcanist, Scholar or Summoner", petJob, $"job {job}");
        DebugTools.Check("Pet already out", Svc.Buddies.PetBuddy != null, Svc.Buddies.PetBuddy?.GameObject?.Name.TextValue);
        DebugTools.Value("Duty", CurrentDutyId);
        DebugTools.Action(ActionType.Action, 25798);
        DebugTools.Action(ActionType.Action, 17215);
        DebugTools.Action(ActionType.Action, 7, label: "Auto-attack ready (the duty and respawn triggers wait for this)", usable: false);

        DebugTools.Group("Run it by hand");
        if (DebugTools.Button("Summon now", petJob))
            TrySummon(job);
        DebugTools.SameLine();
        if (DebugTools.Button("Simulate a job change", tooltip: "Does nothing while \"Trigger on Job Change\" is off."))
            RunFeature(job);
        DebugTools.SameLine();
        if (DebugTools.Button("Simulate a duty start", tooltip: "Does nothing outside a duty or while \"Trigger at Duty Start\" is off."))
            CheckForDuty(Svc.ClientState.TerritoryType);
    }

    public override void Disable() {
        Events.OnJobChanged -= RunFeature;
        Svc.Condition.ConditionChange -= CheckIfRespawned;
        base.Disable();
    }
}
