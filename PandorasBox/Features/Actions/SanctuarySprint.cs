using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.MJI;
using PandorasBox.FeaturesSetup;
using System.Linq;

namespace PandorasBox.Features;

public unsafe class SanctuarySprint : Feature<SanctuarySprint.Configs> {
    public override string Name => "Auto-Sprint on Island Sanctuary";

    public override string Description => "Automatically uses Isle Sprint.";

    public override FeatureType FeatureType => FeatureType.Actions;

    public override bool UseAutoConfig => true;

    public class Configs : FeatureConfig {
        [FeatureConfigOption("Use whilst walk status is toggled", "", 1)]
        public bool RPWalk = false;
    }

    public override void Enable() {
        Svc.Framework.Update += RunFeature;
        base.Enable();
    }

    public override void DrawDebug() {
        DebugTools.Check("On Island Sanctuary", InIslandSanctuary(), $"territory {Svc.ClientState.TerritoryType}");
        DebugTools.Check("Walking allowed", !IsRpWalking() || Config.RPWalk, IsRpWalking() ? "walking" : "running");
        DebugTools.Check("Moving", IsMoving());
        DebugTools.Status(50);
        DebugTools.Action(ActionType.Action, 31314);
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        base.Disable();
    }

    private void RunFeature(IFramework framework) {
        if (!InIslandSanctuary())
            return;

        if (IsRpWalking() && !Config.RPWalk)
            return;

        var isSprintReady = GetActionStatus(ActionType.Action, 31314) == 0;
        var hasBuff = LocalPlayer!.StatusList.Any(x => x.StatusId == 50 && x.RemainingTime >= 1f);

        if (isSprintReady && !hasBuff && IsMoving())
            UseAction(ActionType.Action, 31314);

    }
}
