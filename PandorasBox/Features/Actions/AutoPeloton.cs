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

namespace PandorasBox.Features;

public unsafe class AutoPeloton : Feature {
    public override string Name => "Auto-Peloton";

    public override string Description => "Uses Peloton automatically outside of combat. (Physical Ranged only)";

    public override FeatureType FeatureType => FeatureType.Actions;

    public override bool UseAutoConfig => false;

    public class Configs : FeatureConfig {
        [FeatureConfigOption("Set delay (seconds)", FloatMin = 0.1f, FloatMax = 10f, EditorSize = 300)]
        public float ThrottleF = 0.1f;

        [FeatureConfigOption("Function only in a duty")]
        public bool OnlyInDuty = false;

        [FeatureConfigOption("Use whilst walk status is toggled")]
        public bool RPWalk = false;

        [FeatureConfigOption("Exclude using in housing districts")]
        public bool ExcludeHousing = false;

        [FeatureConfigOption("Abort pending Peloton use during countdown")]
        public bool AbortCooldown = false;
    }

    public Configs Config { get; private set; } = null!;

    // Set while the feature is enabled, so other features can ask what it is about to do.
    private static AutoPeloton? active;

    public override void Enable() {
        Config = LoadConfig<Configs>() ?? new Configs();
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
        var player = Svc.Objects.LocalPlayer;
        if (player is null) return false;

        // The same conditions RunFeature and UsePeloton go by.
        if (IsRpWalking() && !Config.RPWalk) return false;
        if (Svc.Condition[ConditionFlag.InCombat]) return false;
        if (Config.OnlyInDuty && GameMain.Instance()->CurrentContentFinderConditionId == 0) return false;
        if (Config.ExcludeHousing && new Regex("/hou/|/ind/").IsMatch(Svc.Data.GetExcelSheet<TerritoryType>().GetRow(Svc.ClientState.TerritoryType).Bg.ToString())) return false;
        if (Config.AbortCooldown && AgentCountDownSettingDialog.Instance()->TimeRemaining > 0) return false;

        if (player.StatusList.Any(x => x.StatusId == 1199)) return true;

        return ActionManager.Instance()->GetActionStatus(ActionType.Action, 7557) == 0;
    }

    private void RunFeature(IFramework framework) {
        if (Svc.Objects.LocalPlayer == null) return;

        if (IsRpWalking() && !Config.RPWalk) return;
        if (Svc.Condition[ConditionFlag.InCombat]) return;
        if (Svc.Objects.LocalPlayer is null) return;
        var r = new Regex("/hou/|/ind/");
        if (r.IsMatch(Svc.Data.GetExcelSheet<TerritoryType>().GetRow(Svc.ClientState.TerritoryType).Bg.ToString()) && Config.ExcludeHousing) return;

        if (Config.AbortCooldown && AgentCountDownSettingDialog.Instance()->TimeRemaining > 0) {
            TaskManager.Abort();
            return;
        }

        var am = ActionManager.Instance();
        var isPeletonReady = am->GetActionStatus(ActionType.Action, 7557) == 0;
        var hasPeletonBuff = Svc.Objects.LocalPlayer.StatusList.Any(x => x.StatusId is 1199 or 50);

        if (isPeletonReady && !hasPeletonBuff && IsMoving() && !TaskManager.IsBusy) {
            TaskManager.Enqueue(() => EzThrottler.Throttle("Pelotoning", (int)(Config.ThrottleF * 1000)));
            TaskManager.Enqueue(() => EzThrottler.Check("Pelotoning"));
            TaskManager.Enqueue(UsePeloton);
        }
    }

    private void UsePeloton() {
        if (IsRpWalking() && !Config.RPWalk) return;
        if (Svc.Condition[ConditionFlag.InCombat]) return;
        if (Svc.Objects.LocalPlayer is null) return;
        if (Config.OnlyInDuty && GameMain.Instance()->CurrentContentFinderConditionId == 0) return;

        var am = ActionManager.Instance();
        var isPeletonReady = am->GetActionStatus(ActionType.Action, 7557) == 0;
        var hasPeletonBuff = Svc.Objects.LocalPlayer.StatusList.Any(x => x.StatusId is 1199 or 50);

        if (isPeletonReady && !hasPeletonBuff && IsMoving()) {
            am->UseAction(ActionType.Action, 7557);
        }
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        if (active == this) active = null;
        SaveConfig(Config);
        base.Disable();
    }

    protected override DrawConfigDelegate DrawConfigTree => (ref bool hasChanged) => {
        ImGui.PushItemWidth(300);
        if (ImGui.SliderFloat("Set Delay (seconds)", ref Config.ThrottleF, 0.1f, 10f, "%.1f")) hasChanged = true;
        if (ImGui.Checkbox("Function only in a duty", ref Config.OnlyInDuty)) hasChanged = true;
        if (ImGui.Checkbox("Use whilst walk status is toggled", ref Config.RPWalk)) hasChanged = true;
        if (ImGui.Checkbox("Exclude Housing Zones", ref Config.ExcludeHousing)) hasChanged = true;
        if (ImGui.Checkbox($"Abort pending Peloton use during countdown", ref Config.AbortCooldown)) hasChanged = true;
    };
}
