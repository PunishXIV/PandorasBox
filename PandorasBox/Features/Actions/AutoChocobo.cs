using PandorasBox.FeaturesSetup;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Dalamud.Game.ClientState.Conditions;
using Strings = PandorasBox.Resources.Features.Actions.ActionsStrings;

namespace PandorasBox.Features.Actions;

public unsafe class AutoChocobo : Feature<AutoChocobo.Configs> {
    public override string Name => Strings.AutoChocobo_Name;

    public override string Description => Strings.AutoChocobo_Description;

    public override FeatureType FeatureType => FeatureType.Actions;

    public override bool UseAutoConfig => true;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.AutoChocobo_SetTimeLeftToResummonSeconds), IntMin = 0, IntMax = 600, EditorSize = 300)]
        public int RemainingTimeLimit = 0;

        [FeatureConfigOption(nameof(Strings.AutoChocobo_UseWhilstInAParty))]
        public bool UseInParty = true;

        [FeatureConfigOption(nameof(Strings.AutoChocobo_UseWhilstInCombat))]
        public bool UseInCombat = false;

        [FeatureConfigOption(nameof(Strings.AutoChocobo_PreventUseAfter5MinutesIdle))]
        public bool AfkCheck = true;
    }

    private void RunFeature(IFramework framework) {
        if (!Svc.Condition[ConditionFlag.NormalConditions] || Svc.Condition[ConditionFlag.Casting] || IsMoving()) return;
        if (Svc.Condition[ConditionFlag.InCombat] && !Config.UseInCombat) return;
        if (Svc.Party.Length > 1 && !Config.UseInParty) return;
        if (IsAFK() && Config.AfkCheck) return;

        if (UIState.Instance()->Buddy.CompanionInfo.TimeLeft <= Config.RemainingTimeLimit) {
            if (GetActionStatus(ActionType.Item, 4868) != 0) return;
            UseAction(ActionType.Item, 4868, extraParam: 65535);
        }
    }

    public override void Enable() {
        UseAFKTimer = true;
        Svc.Framework.Update += RunFeature;
        base.Enable();
    }

    public override void DrawDebug() {
        DebugTools.Group("What it checks every frame");
        DebugTools.Condition(ConditionFlag.NormalConditions);
        DebugTools.Condition(ConditionFlag.Casting, false);
        DebugTools.Check("Standing still", !IsMoving());
        var inCombat = Svc.Condition[ConditionFlag.InCombat];
        DebugTools.Check("Combat allows it", !inCombat || Config.UseInCombat, inCombat ? "in combat" : "out of combat");
        DebugTools.Check("Party allows it", Svc.Party.Length <= 1 || Config.UseInParty, $"party of {Svc.Party.Length}");
        DebugTools.Check("Not held back by the AFK timer", !(IsAFK() && Config.AfkCheck), $"timer at {AFKTimer.Elapsed.TotalSeconds:0}s");
        var timeLeft = UIState.Instance()->Buddy.CompanionInfo.TimeLeft;
        DebugTools.Check("Chocobo time at or below the limit", timeLeft <= Config.RemainingTimeLimit, $"{timeLeft:0}s left, limit {Config.RemainingTimeLimit}s");

        DebugTools.Group("Gysahl Greens");
        DebugTools.ItemCount(4868);
        DebugTools.Action(ActionType.Item, 4868, 65535, "Summon with Gysahl Greens");
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        base.Disable();
    }
}
