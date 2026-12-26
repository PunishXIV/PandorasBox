using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.DutyState;
using ECommons.DalamudServices;
using ECommons.GameFunctions;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using PandorasBox.FeaturesSetup;
using Strings = PandorasBox.Resources.Features.Actions.ActionsStrings;

namespace PandorasBox.Features.Actions;

public unsafe class AutoTankStance : Feature<AutoTankStance.Configs> {
    public override string Name => Strings.AutoTankStance_Name;
    public override string Description => Strings.AutoTankStance_Description;
    public override FeatureType FeatureType => FeatureType.Actions;

    public List<uint> Stances { get; set; } = [79, 91, 743, 1833];
    public uint MainTank = 0;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.SetDelaySeconds), FloatMin = 0.1f, FloatMax = 10f, EditorSize = 300, EnforcedLimit = true)]
        public float Throttle = 0.1f;

        [FeatureConfigOption(nameof(Strings.AutoTankStance_ActivateAtPartySizeOrLess), IntMin = 1, IntMax = 8, EditorSize = 300)]
        public int MaxParty = 1;

        [FeatureConfigOption(nameof(Strings.FunctionOnlyInADuty), "", 1)]
        public bool OnlyInDuty = false;

        [FeatureConfigOption(nameof(Strings.AutoTankStance_ActivateIfMainTankDies), "", 2)]
        public bool ActivateOnDeath = false;

        [FeatureConfigOption(nameof(Strings.AutoTankStance_OnlyIfNoOtherTankHasStance), "", 3)]
        public bool NoOtherTanks = false;

        [FeatureConfigOption(nameof(Strings.AutoTankStance_ActivateWhenSyncedToAFate), "", 4)]
        public bool ActivateInFate = false;
    }

    public override bool UseAutoConfig => true;

    public override void Enable() {
        Svc.ClientState.ClassJobChanged += OnClassChange;
        Svc.ClientState.LevelChanged += OnLevelChange;
        Svc.DutyState.DutyStarted += OnDutyStart;
        Svc.Framework.Update += CheckParty;
        base.Enable();
    }

    private void OnLevelChange(uint classJobId, uint level) {
        if (HasStance()) return;
        if (Config.ActivateInFate && FateManager.Instance()->CurrentFate != null)
            TaskManager!.Enqueue(EnableStance, "FateSync");
    }

    private void OnDutyStart(IDutyStateEventArgs args) {
        if (HasStance()) return;
        if (CurrentDutyId == 0) {
            TaskManager!.Abort();
            return;
        }
        TaskManager!.Enqueue(() => Player.Available);
        TaskManager!.Enqueue(() => Svc.DutyState.IsDutyStarted);
        TaskManager!.Enqueue(EnableStance, "TankStanceDungeonEnabled");
    }

    private void OnClassChange(uint classJobId) {
        if (HasStance(classJobId)) return;
        TaskManager!.Enqueue(EnableStance, "JobChange");
    }

    private void CheckParty(IFramework framework) {
        if (Svc.Party.Length == 0 || Svc.Party.Any(x => x == null) || LocalPlayer == null || Svc.Condition[ConditionFlag.BetweenAreas]) return;
        if (Config.ActivateOnDeath && Svc.Party.Any(x => x != null && x.EntityId != LocalPlayer?.GameObjectId && x.Statuses.Any(y => Stances.Any(z => y.StatusId == z))))
            MainTank = Svc.Party.First(x => x != null && x.EntityId != LocalPlayer.GameObjectId && x.Statuses.Any(y => Stances.Any(z => y.StatusId == z))).EntityId;
        else
            MainTank = 0;

        if (Svc.Party.Any(x => x.EntityId == MainTank)) {
            if (MainTank != 0 && Svc.Party.First(x => x.EntityId == MainTank).GameObject!.IsDead && !LocalPlayer.StatusList.Any(x => Stances.Any(y => x.StatusId == y))) {
                EnableStance();
                TaskManager!.Enqueue(TaskManager.Abort);
            }
        }
    }

    private static bool HasStance(uint classJobId = 0) {
        if (!Player.Available) return false;
        ushort stance = (classJobId == 0 ? LocalPlayer?.ClassJob.RowId : classJobId) switch {
            1 or 19 => 79,
            3 or 21 => 91,
            32 => 743,
            37 => 1833,
            _ => 0
        };

        if (stance == 0) return true;
        if (LocalPlayer!.StatusList.Any(x => x.StatusId == stance)) return true;
        return false;
    }

    private bool EnableStance() {
        if (LocalPlayer?.GetRole() is not CombatRole.Tank) return true;
        if (Config.OnlyInDuty && !IsInDuty()) return true;

        if (Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.OccupiedInCutSceneEvent]) return false;
        TaskManager!.EnqueueDelay((int)(Config.Throttle * 1000));
        TaskManager.Enqueue(() => {
            if (Svc.Party.Length > Config.MaxParty) return true;
            if (Config.NoOtherTanks && Svc.Party.Any(x => x.EntityId != LocalPlayer!.GameObjectId && x.Statuses.Any(y => Stances.Any(z => y.StatusId == z)))) return true;

            uint action = LocalPlayer!.ClassJob.RowId switch {
                1 or 19 => 28,
                3 or 21 => 48,
                32 => 3629,
                37 => 16142,
                _ => throw new System.NotImplementedException()
            };

            if (HasStance()) return true;

            if (GetActionStatus(ActionType.Action, action) == 0) {
                UseAction(ActionType.Action, action);
                return true;
            }

            return false;
        });

        return true;
    }

    public override void DrawDebug() {
        DebugTools.Check("On a tank", LocalPlayer?.GetRole() is CombatRole.Tank, $"job {LocalPlayer?.ClassJob.RowId}");
        DebugTools.Check("Stance already on", HasStance());
        DebugTools.Check("Party small enough", Svc.Party.Length <= Config.MaxParty, $"{Svc.Party.Length}, most allowed {Config.MaxParty}");
        DebugTools.Check("Duty allows it", !Config.OnlyInDuty || IsInDuty(), $"duty {CurrentDutyId}");
        DebugTools.Check("In a FATE", FateManager.Instance()->CurrentFate != null);
        var others = Svc.Party.Where(x => x.EntityId != LocalPlayer?.GameObjectId && x.Statuses.Any(y => Stances.Contains(y.StatusId))).Select(x => x.Name.TextValue).ToList();
        DebugTools.Value("Other tanks with a stance", others);
        DebugTools.Value("Main tank being watched", MainTank == 0 ? "(none)" : Svc.Party.FirstOrDefault(x => x.EntityId == MainTank)?.Name.TextValue ?? $"{MainTank:X}");
        if (DebugTools.Button("Queue the stance now"))
            EnableStance();
    }

    public override void Disable() {
        Svc.ClientState.ClassJobChanged -= OnClassChange;
        Svc.ClientState.LevelChanged -= OnLevelChange;
        Svc.DutyState.DutyStarted -= OnDutyStart;
        Svc.Framework.Update -= CheckParty;
        base.Disable();
    }
}
