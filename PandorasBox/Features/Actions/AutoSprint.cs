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

namespace PandorasBox.Features.Actions;

public unsafe class AutoSprint : Feature {
    public override string Name => "Auto-Sprint in Sanctuaries";

    public override string Description => "Automatically uses sprint when in an area you are gaining rested experience, such as cities.";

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
        var player = Svc.Objects.LocalPlayer;
        if (player == null) return false;

        // Also covers Auto-Peloton being about to put Peloton up, so Sprint doesn't get in just before it.
        if (Config.SkipWithPelotonActive && (player.StatusList.Any(x => x.StatusId == PelotonStatusId) || AutoPeloton.IsHandlingMovementSpeed()))
            return true;

        // Archer, Bard, Machinist, Dancer.
        return Config.SkipWithPelotonAvailable && player.ClassJob.RowId is 5 or 23 or 31 or 38 && player.Level >= PelotonLevel;
    }

    private bool JogTakesPriority() =>
        Config.SkipWithJogActive && Svc.Objects.LocalPlayer?.StatusList.Any(x => x.StatusId == JogStatusId) == true;

    public Configs Config { get; private set; } = null!;

    public override void Enable() {
        Config = LoadConfig<Configs>() ?? new Configs();
        Svc.Framework.Update += RunFeature;
        base.Enable();
    }

    private void RunFeature(IFramework framework) {
        if (Svc.Objects.LocalPlayer == null) return;

        if (!TerritoryInfo.Instance()->InSanctuary || InIslandSanctuary())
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

        var am = ActionManager.Instance();
        var isSprintReady = am->GetActionStatus(ActionType.GeneralAction, 4) == 0;
        var hasSprintBuff = Svc.Objects.LocalPlayer?.StatusList.Any(x => x.StatusId == 50);

        if (isSprintReady && IsMoving() && !TaskManager.IsBusy) {
            TaskManager.Enqueue(() => EzThrottler.Throttle("Sprinting", (int)(Config.ThrottleF * 1000)));
            TaskManager.Enqueue(() => EzThrottler.Check("Sprinting"));
            TaskManager.Enqueue(UseSprint);
        }
    }

    private void UseSprint() {
        var am = ActionManager.Instance();
        var isSprintReady = am->GetActionStatus(ActionType.GeneralAction, 4) == 0;
        var hasSprintBuff = Svc.Objects.LocalPlayer?.StatusList.Any(x => x.StatusId == 50);

        if (isSprintReady && IsMoving() && !PelotonTakesPriority() && !JogTakesPriority()) {
            am->UseAction(ActionType.GeneralAction, 4);
        }
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        SaveConfig(Config);
        base.Disable();
    }

    protected override DrawConfigDelegate DrawConfigTree => (ref bool hasChanged) => {
        ImGui.PushItemWidth(300);
        if (ImGui.SliderFloat("Set Delay (seconds)", ref Config.ThrottleF, 0.1f, 10f, "%.1f")) hasChanged = true;
        if (ImGui.Checkbox("Use whilst walk status is toggled", ref Config.RPWalk)) hasChanged = true;
        if (ImGui.Checkbox("Exclude Housing Zones", ref Config.ExcludeHousing)) hasChanged = true;
        if (ImGui.Checkbox("Don't use while Peloton is active", ref Config.SkipWithPelotonActive)) hasChanged = true;
        if (ImGui.Checkbox("Don't use on jobs that have Peloton", ref Config.SkipWithPelotonAvailable)) hasChanged = true;
        if (ImGui.Checkbox("Don't use while Jog is active", ref Config.SkipWithJogActive)) hasChanged = true;
    };
}
