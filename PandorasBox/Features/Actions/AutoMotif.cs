using ECommons.DalamudServices;
using ECommons.EzHookManager;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;

namespace PandorasBox.Features.Actions;

internal class AutoMotif : Feature<AutoMotif.Configs> {
    public override string Name => "Auto-Motif (Out of Combat)";
    public override string Description => "Automatically draws motifs when outside of combat and not in a sanctuary.";
    public override FeatureType FeatureType => FeatureType.Actions;

    // The Creature, Weapon and Landscape Motif buttons. The game turns each into the motif it would
    // draw next (its adjusted action).
    private const uint FirstMotifButton = 34689;
    private const uint LastMotifButton = 34691;

    // What those buttons turn into: Pom, Wing, Claw, Maw, Hammer and Starry Sky Motif.
    private const uint FirstMotifAction = 34664;
    private const uint LastMotifAction = 34669;

    public override bool UseAutoConfig => true;

    public class Configs : FeatureConfig {
        [FeatureConfigOption("Also use in housing zones")]
        public bool UseInHousing = false;
    }

    // Housing wards and the insides of houses, apartments and private chambers.
    private static bool InHousingZone() =>
        Svc.Data.GetExcelSheet<TerritoryType>().TryGetRow(Svc.ClientState.TerritoryType, out var territory)
        && (territory.Bg.ToString().Contains("/hou/") || territory.Bg.ToString().Contains("/ind/"));

    public override void Enable() {
        Svc.Framework.Update += CheckMotifs;
        Events.OnJobChanged += DelayStart;
        if (SendActionHook is null) EzSignatureHelper.Initialize(this);
        else SendActionHook?.Enable();
        base.Enable();
    }

    private void DelayStart(uint? jobId) {
        EzThrottler.Throttle("PCTMotifs", 3000);
    }

    public override void SendActionDetour(ulong targetObjectId, byte actionType, uint actionId, ushort sequence, long a5, long a6, long a7, long a8, long a9) {
        EzThrottler.Reset("PCTMotifs");
        base.SendActionDetour(targetObjectId, actionType, actionId, sequence, a5, a6, a7, a8, a9);
    }

    private unsafe void CheckMotifs(IFramework framework) {
        if (LocalPlayer is null) return;
        if (LocalPlayer.ClassJob.RowId != 42) return;
        if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat]) return;
        if (InSanctuary && !(Config.UseInHousing && InHousingZone())) return;

        if (EzThrottler.Throttle("PCTMotifs", 1500)) {
            for (var button = FirstMotifButton; button <= LastMotifButton; button++)
                TryDraw(button);
        }
    }

    // Motifs are instant out of combat. If the game says this one would need a cast, combat is starting
    // (or something else has changed), and drawing now would lock the player into a hard cast.
    private static unsafe void TryDraw(uint button) {
        var am = ActionManager.Instance();

        // While its canvas is already painted the button doesn't point at a motif.
        var motif = am->GetAdjustedActionId(button);
        if (motif is < FirstMotifAction or > LastMotifAction) return;

        if (GetActionStatus(ActionType.Action, motif) != 0) return;
        if (ActionManager.GetAdjustedCastTime(ActionType.Action, motif) != 0) return;

        UseAction(ActionType.Action, motif);
    }

    public override unsafe void DrawDebug() {
        DebugTools.Check("On Pictomancer", LocalPlayer?.ClassJob.RowId == 42, $"job {LocalPlayer?.ClassJob.RowId}");
        DebugTools.Condition(Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat, false);
        var housing = InHousingZone();
        DebugTools.Check("Allowed here", !InSanctuary || Config.UseInHousing && housing, InSanctuary ? housing ? "housing sanctuary" : "sanctuary" : "not a sanctuary");
        DebugTools.Throttle("PCTMotifs");

        var am = ActionManager.Instance();
        using (var table = DebugTools.Table("###motifs", 3, "Button", "Would draw", "Status", "Cast time")) {
            if (table) {
                for (var button = FirstMotifButton; button <= LastMotifButton; button++) {
                    var motif = am->GetAdjustedActionId(button);
                    var isMotif = motif is >= FirstMotifAction and <= LastMotifAction;
                    DebugTools.Row(DebugTools.ActionName(ActionType.Action, button),
                        isMotif ? DebugTools.ActionName(ActionType.Action, motif) : "(canvas already painted)",
                        DebugTools.ActionStatusText(GetActionStatus(ActionType.Action, motif)),
                        $"{ActionManager.GetAdjustedCastTime(ActionType.Action, motif)}ms");
                }
            }
        }
        if (DebugTools.Button("Draw now", tooltip: "Draws each motif that is instant right now, as the frame check would."))
            for (var button = FirstMotifButton; button <= LastMotifButton; button++)
                TryDraw(button);
    }

    public override void Disable() {
        Svc.Framework.Update -= CheckMotifs;
        Events.OnJobChanged -= DelayStart;
        SendActionHook?.Disable();
        base.Disable();
    }
}
