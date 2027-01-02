using Dalamud.Game.ClientState.Objects.SubKinds;
using ECommons.DalamudServices;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using PandorasBox.FeaturesSetup;
using Strings = PandorasBox.Resources.Features.Actions.ActionsStrings;

namespace PandorasBox.Features.Actions;

public unsafe class AutoChocoboStance : Feature<AutoChocoboStance.Configs> {
    public override string Name => Strings.AutoChocoboStance_Name;

    public override string Description => Strings.AutoChocoboStance_Description;

    public override FeatureType FeatureType => FeatureType.Actions;

    public override bool UseAutoConfig => true;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.AutoChocoboStance_FreeStanceBelowHp), "", 1, IntMin = 0, IntMax = 100, EditorSize = 300)]
        public int FreeStanceBelowHpPercent = 80;

        [FeatureConfigOption(nameof(Strings.AutoChocoboStance_HealerStanceBelowHp), "", 2, IntMin = 0, IntMax = 100, EditorSize = 300)]
        public int HealerStanceBelowHpPercent = 50;
    }

    // BuddyAction row ids, which CompanionInfo.ActiveCommand also holds.
    private enum ChocoboStance : byte {
        Free = 4,
        Attacker = 6,
        Healer = 7,
    }

    private static bool IsChocoboOut => Svc.Buddies.CompanionBuddy?.GameObject != null;

    private static ChocoboStance ActiveStance => (ChocoboStance)UIState.Instance()->Buddy.CompanionInfo.ActiveCommand;

    // CompanionInfo.Levels is ordered defender, attacker, healer. A stance is locked until its role has a level.
    private static bool IsAttackerUnlocked => UIState.Instance()->Buddy.CompanionInfo.Levels[1] > 0;

    private static bool IsHealerUnlocked => UIState.Instance()->Buddy.CompanionInfo.Levels[2] > 0;

    private static float HpPercent(IPlayerCharacter player) => player.CurrentHp * 100f / player.MaxHp;

    private ChocoboStance StanceForHp(float hpPercent) {
        if (hpPercent <= Config.HealerStanceBelowHpPercent && IsHealerUnlocked) return ChocoboStance.Healer;
        if (hpPercent <= Config.FreeStanceBelowHpPercent || !IsAttackerUnlocked) return ChocoboStance.Free;
        return ChocoboStance.Attacker;
    }

    private void RunFeature(IFramework framework) {
        if (LocalPlayer is not { IsDead: false, MaxHp: > 0 } player || !IsChocoboOut) return;

        var stance = StanceForHp(HpPercent(player));
        if (stance == ActiveStance || GetActionStatus(ActionType.BuddyAction, (uint)stance) != 0) return;

        if (EzThrottler.Throttle("AutoChocoboStance", 1000))
            UseAction(ActionType.BuddyAction, (uint)stance);
    }

    public override void Enable() {
        Svc.Framework.Update += RunFeature;
        base.Enable();
    }

    public override void DrawDebug() {
        DebugTools.Group("What it checks every frame");
        DebugTools.Check("Chocobo is out", IsChocoboOut);
        DebugTools.Check("Attacker Stance unlocked", IsAttackerUnlocked);
        DebugTools.Check("Healer Stance unlocked", IsHealerUnlocked);
        DebugTools.Value("Active stance", ActiveStance);
        if (LocalPlayer is { MaxHp: > 0 } player) {
            var hpPercent = HpPercent(player);
            DebugTools.Value("Wanted stance", $"{StanceForHp(hpPercent)} at {hpPercent:0}% HP");
        }
        DebugTools.Throttle("AutoChocoboStance");

        DebugTools.Group("Stances");
        DebugTools.Action(ActionType.BuddyAction, (uint)ChocoboStance.Attacker, label: "Attacker Stance");
        DebugTools.Action(ActionType.BuddyAction, (uint)ChocoboStance.Free, label: "Free Stance");
        DebugTools.Action(ActionType.BuddyAction, (uint)ChocoboStance.Healer, label: "Healer Stance");
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        base.Disable();
    }
}
