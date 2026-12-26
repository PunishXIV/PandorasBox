using Dalamud.Game.ClientState.Conditions;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using PandorasBox.FeaturesSetup;
using Strings = PandorasBox.Resources.Features.UI.UIStrings;

namespace PandorasBox.Features.UI;

public unsafe class CloseMapOnTeleport : Feature<CloseMapOnTeleport.Configs> {
    public override string Name => Strings.CloseMapOnTeleport_Name;

    public override string Description => Strings.CloseMapOnTeleport_Description;

    public override FeatureType FeatureType => FeatureType.UI;

    public override bool UseAutoConfig => true;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.CloseMapOnTeleport_SetDelaySeconds), FloatMin = 0f, FloatMax = 4f, EditorSize = 300, EnforcedLimit = true)]
        public float Delay = 0f;
    }

    private const uint TeleportActionId = 5;

    private bool wasCastingTeleport;

    public override void Enable() {
        Svc.Framework.Update += RunFeature;
        base.Enable();
    }

    private static bool IsCastingTeleport() {
        var player = LocalPlayer;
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

    public override void DrawDebug() {
        DebugTools.Check("Casting Teleport", IsCastingTeleport());
        DebugTools.Value("Was casting it last frame", wasCastingTeleport);
        var agent = AgentMap.Instance();
        DebugTools.Check("Map open", agent != null && agent->IsAgentActive());
        if (DebugTools.Button("Run the close step now", tooltip: "Leaves the map alone unless you are teleporting."))
            CloseMap();
        DebugTools.SameLine();
        if (DebugTools.Button("Close the map", agent != null && agent->IsAgentActive()))
            agent->Hide();
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        wasCastingTeleport = false;
        base.Disable();
    }
}
