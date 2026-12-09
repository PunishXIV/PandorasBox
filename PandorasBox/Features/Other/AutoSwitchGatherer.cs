using ECommons.Automation;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using System.Linq;

namespace PandorasBox.Features.Other;

public unsafe class AutoSwitchGatherer : Feature<AutoSwitchGatherer.Configs> {
    public override string Name => "Switch Gatherers Automatically";

    public override string Description => "Switches to the appropriate gathering job when approaching a gathering spot and you have both Triangulate & Prospect active. Must have a gearset for the job to switch to.";

    public override FeatureType FeatureType => FeatureType.Other;

    public class Configs : FeatureConfig {
        [FeatureConfigOption("Set delay (seconds)", FloatMin = 0.1f, FloatMax = 10f, EditorSize = 300, EnforcedLimit = true)]
        public float Throttle = 0.1f;
    }

    public override bool UseAutoConfig => true;

    public override void Enable() {
        Svc.Framework.Update += RunFeature;
        base.Enable();
    }

    private void RunFeature(IFramework framework) {
        if (LocalPlayer == null) return;

        var nearbyNodes = Svc.Objects.Where(x => x.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.GatheringPoint && GameObjectHelper.GetTargetDistance(x) <= 10).ToList();
        if (nearbyNodes.Count == 0)
            return;

        var nearestNode = nearbyNodes.OrderBy(GameObjectHelper.GetTargetDistance).First();
        var baseObj = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)nearestNode.Address;

        if (!baseObj->GetIsTargetable())
            return;

        var gatheringPoint = Svc.Data.GetExcelSheet<GatheringPoint>().First(x => x.RowId == nearestNode.BaseId);
        var job = gatheringPoint.GatheringPointBase.Value.GatheringType.Value.RowId;

        if (LocalPlayer.StatusList.Count(x => x.StatusId is 217 or 225) != 2 && job is 0 or 1 or 2 or 3)
            return;

        if (job is 0 or 1 && LocalPlayer.ClassJob.RowId != 16 && !TaskManager.IsBusy) {
            TaskManager.EnqueueDelay((int)(Config.Throttle * 1000));
            TaskManager.Enqueue(() => SwitchJobGearset(16));
        }
        if (job is 2 or 3 && LocalPlayer.ClassJob.RowId != 17 && !TaskManager.IsBusy) {
            TaskManager.EnqueueDelay((int)(Config.Throttle * 1000));
            TaskManager.Enqueue(() => SwitchJobGearset(17));
        }
        if (job is 4 or 5 && LocalPlayer.ClassJob.RowId != 18 && !TaskManager.IsBusy) {
            TaskManager.EnqueueDelay((int)(Config.Throttle * 1000));
            TaskManager.Enqueue(() => SwitchJobGearset(18));
        }
    }

    private static unsafe bool SwitchJobGearset(uint cjID) {
        if (LocalPlayer?.ClassJob.RowId == cjID) return true;
        var gs = GetGearsetForClassJob(cjID);
        if (gs is null) return true;

        Chat.SendMessage($"/gearset change {gs.Value + 1}");

        return true;
    }

    private static unsafe byte? GetGearsetForClassJob(uint cjId) {
        var gearsetModule = RaptureGearsetModule.Instance();
        for (var i = 0; i < 100; i++) {
            var gearset = gearsetModule->GetGearset(i);
            if (gearset == null) continue;
            if (!gearset->Flags.HasFlag(RaptureGearsetModule.GearsetFlag.Exists)) continue;
            if (gearset->Id != i) continue;
            if (gearset->ClassJob == cjId) return gearset->Id;
        }
        return null;
    }

    public override void DrawDebug() {
        var nodes = DebugTools.Nearby(10, Dalamud.Game.ClientState.Objects.Enums.ObjectKind.GatheringPoint);
        DebugTools.Value("Gathering points within 10y", nodes.Count);
        if (nodes.Count > 0) {
            var nearest = nodes[0];
            DebugTools.Value("Nearest", DebugTools.Describe(nearest));
            DebugTools.Check("Targetable", ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)nearest.Address)->GetIsTargetable());
            if (Svc.Data.GetExcelSheet<GatheringPoint>().TryGetRow(nearest.BaseId, out var point)) {
                var type = point.GatheringPointBase.Value.GatheringType.Value.RowId;
                DebugTools.Value("Gathering type", type);
                DebugTools.Value("Needs", type switch { 0 or 1 => "Miner", 2 or 3 => "Botanist", 4 or 5 => "Fisher", _ => "(not handled)" });
            }
        }
        DebugTools.Status(217);
        DebugTools.Status(225);
        DebugTools.Check("Both searches active (needed for Miner and Botanist nodes)", LocalPlayer?.StatusList.Count(x => x.StatusId is 217 or 225) == 2);

        DebugTools.Group("Gearsets it would switch to");
        foreach (var (job, name) in new[] { (16u, "Miner"), (17u, "Botanist"), (18u, "Fisher") }) {
            var gearset = GetGearsetForClassJob(job);
            DebugTools.Check(name, gearset != null, gearset != null ? $"gearset {gearset + 1}" : "no gearset");
            DebugTools.SameLine();
            if (DebugTools.SmallButton("Switch", job)) SwitchJobGearset(job);
        }
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        base.Disable();
    }
}
