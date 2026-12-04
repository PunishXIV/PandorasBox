using Dalamud.Game.ClientState.Conditions;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using PandorasBox.FeaturesSetup;

namespace PandorasBox.Features.UI;

public unsafe class CloseMapOnTeleport : Feature {
    public override string Name => "Close Map When Teleporting";

    public override string Description => "Closes the map window when you start casting Teleport.";

    public override FeatureType FeatureType => FeatureType.UI;

    public override bool UseAutoConfig => true;

    public class Configs : FeatureConfig {
        [FeatureConfigOption("Set delay (seconds)", FloatMin = 0f, FloatMax = 4f, EditorSize = 300, EnforcedLimit = true)]
        public float Delay = 0f;
    }

    public Configs Config { get; private set; } = null!;

    private const uint TeleportActionId = 5;

    private bool wasCastingTeleport;

    public override void Enable() {
        Config = LoadConfig<Configs>() ?? new Configs();
        Svc.Framework.Update += RunFeature;
        base.Enable();
    }

    private static bool IsCastingTeleport() {
        var player = Svc.Objects.LocalPlayer;
        return player is { IsCasting: true, CastActionId: TeleportActionId } && player.CastActionType == (byte)ActionType.Action;
    }

    private void RunFeature(IFramework framework) {
        var casting = IsCastingTeleport();
        var started = casting && !wasCastingTeleport;
        wasCastingTeleport = casting;

        if (!started) return;

        TaskManager.Abort();
        TaskManager.EnqueueDelay((int)(Config.Delay * 1000));
        TaskManager.Enqueue(CloseMap);
    }

    private static void CloseMap() {
        // A cast that was cancelled during the delay leaves the map alone.
        if (!IsCastingTeleport() && !Svc.Condition[ConditionFlag.BetweenAreas] && !Svc.Condition[ConditionFlag.BetweenAreas51])
            return;

        var agent = AgentMap.Instance();
        if (agent != null && agent->IsAgentActive())
            agent->Hide();
    }

    public override void Disable() {
        SaveConfig(Config);
        Svc.Framework.Update -= RunFeature;
        wasCastingTeleport = false;
        base.Disable();
    }
}
