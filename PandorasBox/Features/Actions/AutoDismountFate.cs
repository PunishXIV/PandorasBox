using Dalamud.Game.ClientState.Conditions;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using Strings = PandorasBox.Resources.Features.Actions.ActionsStrings;

namespace PandorasBox.Features.Actions;

public unsafe class AutoDismountFate : Feature<AutoDismountFate.Configs> {
    public override string Name => Strings.AutoDismountFate_Name;

    public override string Description => Strings.AutoDismountFate_Description;

    public override FeatureType FeatureType => FeatureType.Actions;

    public override bool UseAutoConfig => true;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.SetDelaySeconds), FloatMin = 0f, FloatMax = 10f, EditorSize = 300, EnforcedLimit = true)]
        public float Delay = 0f;

        [FeatureConfigOption(nameof(Strings.AutoDismountFate_DontDismountWhileFlying), "", 1)]
        public bool ExcludeFlying = false;

        [FeatureConfigOption(nameof(Strings.AutoDismountFate_OnlyDismountOnceEligible), "", 2)]
        public bool OnlyWhenSynced = false;
    }

    private const uint DismountAction = 23;
    private const int AttemptWindowMs = 3000;

    private ushort lastFateId;

    public override void Enable() {
        Svc.Framework.Update += RunFeature;
        base.Enable();
    }

    private void RunFeature(IFramework framework) {
        var fateId = GetJoinedFateId();
        var entered = fateId != 0 && fateId != lastFateId;
        lastFateId = fateId;

        if (!entered) return;
        if (!Svc.Condition[ConditionFlag.Mounted]) return;

        TaskManager.Abort();
        TaskManager.EnqueueDelay((int)(Config.Delay * 1000));
        TaskManager.EnqueueWithTimeout(TryDismount, AttemptWindowMs);
    }

    // The FATE the player is in. With the sync option on, it only counts once they can take part:
    // either they are within its level range and need no sync, or they have synced down to it. For
    // someone over the range, that puts the dismount at the moment of syncing rather than on entry.
    private ushort GetJoinedFateId() {
        var manager = FateManager.Instance();
        var fate = manager->CurrentFate;
        if (fate == null) return 0;

        if (Config.OnlyWhenSynced) {
            var needsSync = LocalPlayer is { } player && player.Level > fate->MaxLevel;
            if (needsSync && manager->SyncedFateId != fate->FateId) return 0;
        }

        return fate->FateId;
    }

    // Done once off the mount, or once there is no longer a reason to get off.
    private bool? TryDismount() {
        if (!Svc.Condition[ConditionFlag.Mounted]) return true;
        if (GetJoinedFateId() == 0) return true;
        if (Config.ExcludeFlying && Svc.Condition[ConditionFlag.InFlight]) return true;

        if (GetActionStatus(ActionType.GeneralAction, DismountAction) == 0)
            UseAction(ActionType.GeneralAction, DismountAction);

        return false;
    }

    public override void DrawDebug() {
        var manager = FateManager.Instance();
        var fate = manager->CurrentFate;
        DebugTools.Check("In a FATE", fate != null, fate != null ? $"{fate->Name} (#{fate->FateId}), levels {fate->Level} to {fate->MaxLevel}" : null);
        DebugTools.Value("Synced to FATE", manager->SyncedFateId);
        DebugTools.Value("FATE counted as joined", GetJoinedFateId());
        DebugTools.Value("Last FATE seen", lastFateId);
        DebugTools.Condition(ConditionFlag.Mounted);
        DebugTools.Condition(ConditionFlag.InFlight, false);
        DebugTools.Action(ActionType.GeneralAction, DismountAction);
        if (DebugTools.Button("Run the dismount step now"))
            TryDismount();
        DebugTools.SameLine();
        if (DebugTools.Button("Forget the last FATE", tooltip: "Being in that FATE then counts as entering it again."))
            lastFateId = 0;
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        lastFateId = 0;
        base.Disable();
    }
}
