using ECommons.DalamudServices;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.MJI;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using System.Linq;
using System.Text.RegularExpressions;
using Strings = PandorasBox.Resources.Features.Actions.ActionsStrings;

namespace PandorasBox.Features.Actions;

public unsafe class AutoSprint : Feature<AutoSprint.Configs> {
    public override string Name => Strings.AutoSprint_Name;

    public override string Description => Strings.AutoSprint_Description;

    public override FeatureType FeatureType => FeatureType.Actions;

    public override bool UseAutoConfig => false;

    public class Configs : FeatureConfig {
        public float ThrottleF = 0.1f;
        public bool RPWalk = false;
        public bool ExcludeHousing = false;
        public bool SkipWithPelotonActive = false;
        public bool SkipWithPelotonAvailable = false;
        public bool SkipWithJogActive = false;
    }

    private const uint JogStatusId = 4209;

    private const uint PelotonStatusId = 1199;
    private const int PelotonLevel = 20;

    // Auto-Peloton handling things here, or, depending on the options, Peloton being up or the current
    // job being able to put it up.
    private bool PelotonTakesPriority() {
        var player = LocalPlayer;
        if (player == null) return false;

        // Also covers Auto-Peloton being about to put Peloton up, so Sprint doesn't get in just before it.
        if (Config.SkipWithPelotonActive && (player.StatusList.Any(x => x.StatusId == PelotonStatusId) || AutoPeloton.IsHandlingMovementSpeed()))
            return true;

        // Archer, Bard, Machinist, Dancer.
        return Config.SkipWithPelotonAvailable && player.ClassJob.RowId is 5 or 23 or 31 or 38 && player.Level >= PelotonLevel;
    }

    private bool JogTakesPriority() =>
        Config.SkipWithJogActive && LocalPlayer?.StatusList.Any(x => x.StatusId == JogStatusId) == true;

    public override void Enable() {
        Svc.Framework.Update += RunFeature;
        base.Enable();
    }

    private void RunFeature(IFramework framework) {
        if (LocalPlayer == null) return;

        if (!InSanctuary || InIslandSanctuary())
            return;

        if (Config.ExcludeHousing) {
            var r = new Regex("/hou/|/ind/");
            var loc = Svc.Data.GetExcelSheet<TerritoryType>().GetRow(Svc.ClientState.TerritoryType).Bg.ToString();
            if (r.IsMatch(loc)) return;
        }

        if (IsRpWalking() && !Config.RPWalk)
            return;

        if (PelotonTakesPriority() || JogTakesPriority())
            return;

        var isSprintReady = GetActionStatus(ActionType.GeneralAction, 4) == 0;
        var hasSprintBuff = LocalPlayer?.StatusList.Any(x => x.StatusId == 50);

        if (isSprintReady && IsMoving() && !TaskManager.IsBusy) {
            TaskManager.Enqueue(() => EzThrottler.Throttle("Sprinting", (int)(Config.ThrottleF * 1000)));
            TaskManager.Enqueue(() => EzThrottler.Check("Sprinting"));
            TaskManager.Enqueue(UseSprint);
        }
    }

    private void UseSprint() {
        var isSprintReady = GetActionStatus(ActionType.GeneralAction, 4) == 0;
        var hasSprintBuff = LocalPlayer?.StatusList.Any(x => x.StatusId == 50);

        if (isSprintReady && IsMoving() && !PelotonTakesPriority() && !JogTakesPriority()) {
            UseAction(ActionType.GeneralAction, 4);
        }
    }

    public override void DrawDebug() {
        DebugTools.Check("In a sanctuary (not the island)", InSanctuary && !InIslandSanctuary());
        var housing = new Regex("/hou/|/ind/").IsMatch(Svc.Data.GetExcelSheet<TerritoryType>().GetRow(Svc.ClientState.TerritoryType).Bg.ToString());
        DebugTools.Check("Zone allows it", !(Config.ExcludeHousing && housing), housing ? "housing" : "not housing");
        DebugTools.Check("Walking allowed", !IsRpWalking() || Config.RPWalk, IsRpWalking() ? "walking" : "running");
        DebugTools.Check("Peloton not taking priority", !PelotonTakesPriority(), AutoPeloton.IsHandlingMovementSpeed() ? "Auto-Peloton is handling it" : null);
        DebugTools.Check("Jog not taking priority", !JogTakesPriority());
        DebugTools.Check("Moving", IsMoving());
        DebugTools.Status(50);
        DebugTools.Status(PelotonStatusId);
        DebugTools.Status(JogStatusId);
        DebugTools.Action(ActionType.GeneralAction, 4);
        DebugTools.Throttle("Sprinting");
        if (DebugTools.Button("Run the use step now", tooltip: "Uses Sprint if the step's own checks pass, so keep moving."))
            UseSprint();
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        base.Disable();
    }

    protected override DrawConfigDelegate DrawConfigTree => (ref bool hasChanged) => {
        ImGui.PushItemWidth(300);
        if (ImGui.SliderFloat(Strings.SetDelaySeconds, ref Config.ThrottleF, 0.1f, 10f, "%.1f")) hasChanged = true;
        if (ImGui.Checkbox(Strings.UseWhilstWalkStatusIsToggled, ref Config.RPWalk)) hasChanged = true;
        if (ImGui.Checkbox(Strings.ExcludeHousingZones, ref Config.ExcludeHousing)) hasChanged = true;
        if (ImGui.Checkbox(Strings.AutoSprint_DontUseWhilePelotonIsActive, ref Config.SkipWithPelotonActive)) hasChanged = true;
        if (ImGui.Checkbox(Strings.AutoSprint_DontUseOnJobsThatHavePeloton, ref Config.SkipWithPelotonAvailable)) hasChanged = true;
        if (ImGui.Checkbox(Strings.AutoSprint_DontUseWhileJogIsActive, ref Config.SkipWithJogActive)) hasChanged = true;
    };
}
