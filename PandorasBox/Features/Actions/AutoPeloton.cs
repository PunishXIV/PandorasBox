using Dalamud.Game.ClientState.Conditions;
using ECommons.DalamudServices;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using System.Linq;
using System.Text.RegularExpressions;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Strings = PandorasBox.Resources.Features.Actions.ActionsStrings;

namespace PandorasBox.Features;

public unsafe class AutoPeloton : Feature<AutoPeloton.Configs> {
    public override string Name => Strings.AutoPeloton_Name;

    public override string Description => Strings.AutoPeloton_Description;

    public override FeatureType FeatureType => FeatureType.Actions;

    public override bool UseAutoConfig => false;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.SetDelaySeconds), FloatMin = 0.1f, FloatMax = 10f, EditorSize = 300)]
        public float ThrottleF = 0.1f;

        [FeatureConfigOption(nameof(Strings.FunctionOnlyInADuty))]
        public bool OnlyInDuty = false;

        [FeatureConfigOption(nameof(Strings.UseWhilstWalkStatusIsToggled))]
        public bool RPWalk = false;

        [FeatureConfigOption(nameof(Strings.AutoPeloton_ExcludeUsingInHousingDistricts))]
        public bool ExcludeHousing = false;

        [FeatureConfigOption(nameof(Strings.AutoPeloton_AbortPendingPelotonUseDuringCountdown))]
        public bool AbortCooldown = false;
    }

    // Set while the feature is enabled, so other features can ask what it is about to do.
    private static AutoPeloton? active;

    public override void Enable() {
        Svc.Framework.Update += RunFeature;
        active = this;
        base.Enable();
    }

    /// <summary>
    /// True when this feature is enabled and is keeping Peloton up right now: either it is about to use
    /// it, or the Peloton it used is still running. Sprint should stay out of the way in both cases.
    /// </summary>
    public static bool IsHandlingMovementSpeed() => active != null && active.IsHandling();

    private bool IsHandling() {
        var player = LocalPlayer;
        if (player is null) return false;

        // The same conditions RunFeature and UsePeloton go by.
        if (IsRpWalking() && !Config.RPWalk) return false;
        if (Svc.Condition[ConditionFlag.InCombat]) return false;
        if (Config.OnlyInDuty && CurrentDutyId == 0) return false;
        if (Config.ExcludeHousing && new Regex("/hou/|/ind/").IsMatch(Svc.Data.GetExcelSheet<TerritoryType>().GetRow(Svc.ClientState.TerritoryType).Bg.ToString())) return false;
        if (Config.AbortCooldown && AgentCountDownSettingDialog.Instance()->TimeRemaining > 0) return false;

        if (player.StatusList.Any(x => x.StatusId == 1199)) return true;

        return GetActionStatus(ActionType.Action, 7557) == 0;
    }

    private void RunFeature(IFramework framework) {
        if (LocalPlayer == null) return;

        if (IsRpWalking() && !Config.RPWalk) return;
        if (Svc.Condition[ConditionFlag.InCombat]) return;
        if (LocalPlayer is null) return;
        var r = new Regex("/hou/|/ind/");
        if (r.IsMatch(Svc.Data.GetExcelSheet<TerritoryType>().GetRow(Svc.ClientState.TerritoryType).Bg.ToString()) && Config.ExcludeHousing) return;

        if (Config.AbortCooldown && AgentCountDownSettingDialog.Instance()->TimeRemaining > 0) {
            TaskManager.Abort();
            return;
        }

        var isPeletonReady = GetActionStatus(ActionType.Action, 7557) == 0;
        var hasPeletonBuff = LocalPlayer.StatusList.Any(x => x.StatusId is 1199 or 50);

        if (isPeletonReady && !hasPeletonBuff && IsMoving() && !TaskManager.IsBusy) {
            TaskManager.Enqueue(() => EzThrottler.Throttle("Pelotoning", (int)(Config.ThrottleF * 1000)));
            TaskManager.Enqueue(() => EzThrottler.Check("Pelotoning"));
            TaskManager.Enqueue(UsePeloton);
        }
    }

    private void UsePeloton() {
        if (IsRpWalking() && !Config.RPWalk) return;
        if (Svc.Condition[ConditionFlag.InCombat]) return;
        if (LocalPlayer is null) return;
        if (Config.OnlyInDuty && CurrentDutyId == 0) return;

        var isPeletonReady = GetActionStatus(ActionType.Action, 7557) == 0;
        var hasPeletonBuff = LocalPlayer.StatusList.Any(x => x.StatusId is 1199 or 50);

        if (isPeletonReady && !hasPeletonBuff && IsMoving()) {
            UseAction(ActionType.Action, 7557);
        }
    }

    public override void DrawDebug() {
        DebugTools.Check("Keeping Peloton up now (what Auto-Sprint asks)", IsHandling());
        DebugTools.Check("Walking allowed", !IsRpWalking() || Config.RPWalk, IsRpWalking() ? "walking" : "running");
        DebugTools.Condition(ConditionFlag.InCombat, false);
        DebugTools.Check("Duty allows it", !Config.OnlyInDuty || CurrentDutyId != 0, $"duty {CurrentDutyId}");
        var housing = new Regex("/hou/|/ind/").IsMatch(Svc.Data.GetExcelSheet<TerritoryType>().GetRow(Svc.ClientState.TerritoryType).Bg.ToString());
        DebugTools.Check("Zone allows it", !(Config.ExcludeHousing && housing), housing ? "housing" : "not housing");
        var countdown = AgentCountDownSettingDialog.Instance()->TimeRemaining;
        DebugTools.Check("No countdown holding it back", !(Config.AbortCooldown && countdown > 0), countdown > 0 ? $"{countdown:0.0}s on the countdown" : "no countdown");
        DebugTools.Check("Moving", IsMoving());
        DebugTools.Status(1199);
        DebugTools.Status(50);
        DebugTools.Action(ActionType.Action, 7557);
        DebugTools.Throttle("Pelotoning");
        if (DebugTools.Button("Run the use step now", tooltip: "Uses Peloton if the step's own checks pass, so keep moving."))
            UsePeloton();
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        if (active == this) active = null;
        base.Disable();
    }

    protected override DrawConfigDelegate DrawConfigTree => (ref bool hasChanged) => {
        ImGui.PushItemWidth(300);
        if (ImGui.SliderFloat(Strings.SetDelaySeconds, ref Config.ThrottleF, 0.1f, 10f, "%.1f")) hasChanged = true;
        if (ImGui.Checkbox(Strings.FunctionOnlyInADuty, ref Config.OnlyInDuty)) hasChanged = true;
        if (ImGui.Checkbox(Strings.UseWhilstWalkStatusIsToggled, ref Config.RPWalk)) hasChanged = true;
        if (ImGui.Checkbox(Strings.ExcludeHousingZones, ref Config.ExcludeHousing)) hasChanged = true;
        if (ImGui.Checkbox(Strings.AutoPeloton_AbortPendingPelotonUseDuringCountdown, ref Config.AbortCooldown)) hasChanged = true;
    };
}
