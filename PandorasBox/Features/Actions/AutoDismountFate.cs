using Dalamud.Game.ClientState.Conditions;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;

namespace PandorasBox.Features.Actions;

public unsafe class AutoDismountFate : Feature {
    public override string Name => "Auto-Dismount when Joining a FATE";

    public override string Description => "Dismounts as soon as you enter a FATE's area.";

    public override FeatureType FeatureType => FeatureType.Actions;

    public override bool UseAutoConfig => true;

    public class Configs : FeatureConfig {
        [FeatureConfigOption("Set delay (seconds)", FloatMin = 0f, FloatMax = 10f, EditorSize = 300, EnforcedLimit = true)]
        public float Delay = 0f;

        [FeatureConfigOption("Don't dismount while flying", "", 1)]
        public bool ExcludeFlying = false;

        [FeatureConfigOption("Only dismount once eligible for the FATE (level synced if over its level range)", "", 2)]
        public bool OnlyWhenSynced = false;
    }

    public Configs Config { get; private set; } = null!;

    private const uint DismountAction = 23;
    private const int AttemptWindowMs = 3000;

    private ushort lastFateId;

    public override void Enable() {
        Config = LoadConfig<Configs>() ?? new Configs();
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
            var needsSync = Svc.Objects.LocalPlayer is { } player && player.Level > fate->MaxLevel;
            if (needsSync && manager->SyncedFateId != fate->FateId) return 0;
        }

        return fate->FateId;
    }

    // Done once off the mount, or once there is no longer a reason to get off.
    private bool? TryDismount() {
        if (!Svc.Condition[ConditionFlag.Mounted]) return true;
        if (GetJoinedFateId() == 0) return true;
        if (Config.ExcludeFlying && Svc.Condition[ConditionFlag.InFlight]) return true;

        var am = ActionManager.Instance();
        if (am->GetActionStatus(ActionType.GeneralAction, DismountAction) == 0)
            am->UseAction(ActionType.GeneralAction, DismountAction);

        return false;
    }

    public override void Disable() {
        SaveConfig(Config);
        Svc.Framework.Update -= RunFeature;
        lastFateId = 0;
        base.Disable();
    }
}
