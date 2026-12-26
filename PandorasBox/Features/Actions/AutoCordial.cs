using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using System.Collections.Generic;
using System.Linq;
using Strings = PandorasBox.Resources.Features.Actions.ActionsStrings;

namespace PandorasBox.Features.Actions;

public unsafe class AutoCordial : Feature<AutoCordial.Configs> {
    public override string Name => Strings.AutoCordial_Name;

    public override string Description => Strings.AutoCordial_Description;

    public override FeatureType FeatureType => FeatureType.Actions;

    public override bool UseAutoConfig => true;

    internal static readonly List<uint> cordialRowIDs = [12669, 6141, 16911];

    internal static (string Name, uint Id, bool CanBeHQ, ushort NQGP, ushort HQGP)[] rawCordialsData = [];
    internal static (string Name, uint Id, ushort GP)[] cordials = [];

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.AutoCordial_GPThreshold), "", 1, IntMin = 0, IntMax = 1000, EditorSize = 300)]
        public int Threshold = 1000;

        [FeatureConfigOption(nameof(Strings.AutoCordial_InvertPriorityWateredRegularHi), "", 2)]
        public bool InvertPriority = false;

        [FeatureConfigOption(nameof(Strings.AutoCordial_PreventOvercap), "", 3)]
        public bool PreventOvercap = true;

        [FeatureConfigOption(nameof(Strings.AutoCordial_UseOnFisher), "", 4)]
        public bool UseOnFisher = false;
    }

    private static bool WillOvercap(int gp_recovery) {
        return ((int)LocalPlayer!.CurrentGp + gp_recovery) > (int)LocalPlayer.MaxGp;
    }

    private void RunFeature(IFramework framework) {
        if (LocalPlayer is null) return;
        if (LocalPlayer.ClassJob.Value.RowId is not (16 or 17 or 18)) return;
        if (LocalPlayer.ClassJob.Value.RowId == 18 && !Config.UseOnFisher) return;
        if (LocalPlayer.CurrentGp >= Config.Threshold) return;

        var im = InventoryManager.Instance();
        var inv1 = im->GetInventoryContainer(InventoryType.Inventory1);
        var inv2 = im->GetInventoryContainer(InventoryType.Inventory2);
        var inv3 = im->GetInventoryContainer(InventoryType.Inventory3);
        var inv4 = im->GetInventoryContainer(InventoryType.Inventory4);

        InventoryContainer*[] container = [inv1, inv2, inv3, inv4];

        foreach (var cordial in Config.InvertPriority ? cordials.Reverse() : cordials) {
            foreach (var cont in container) {
                for (var j = 0; j < cont->Size; j++) {
                    if (cont->GetInventorySlot(j)->ItemId == (cordial.Id >= 1000000 ? cordial.Id - 1_000_000 : cordial.Id)) {
                        if (GetActionStatus(ActionType.Item, cordial.Id) == 0) {
                            if (!Config.PreventOvercap || Config.PreventOvercap && !WillOvercap(cordial.GP)) {
                                UseAction(ActionType.Item, cordial.Id, extraParam: 65535);
                                return;
                            }
                        }
                    }
                }
            }
        }
    }

    public override void Enable() {

        rawCordialsData = [.. Svc.Data.GetExcelSheet<Item>()
            .Where(row => cordialRowIDs.Any(num => num == row.RowId))
            .Select(row => (
                Name: row.Name.ToString(),
                Id: row.RowId,
                CanBeHQ: row.CanBeHq,
                NQGP: row.ItemAction.Value.Data[0],
                HQGP: row.ItemAction.Value.DataHQ[0]
            ))];

        cordials = [.. rawCordialsData
            .SelectMany((cordial, index) => cordial.CanBeHQ
                ? new[]
                {
                    (Name: cordial.Name, Id: cordial.Id + 1_000_000, GP: cordial.HQGP),
                    (Name: cordial.Name, Id: cordial.Id, GP: cordial.NQGP)
                }
                :
                [
                    (Name: cordial.Name, Id: cordial.Id, GP: cordial.NQGP)
                ]).OrderByDescending(cordial => cordial.GP)];

        Svc.Framework.Update += RunFeature;
        base.Enable();
    }

    public override void DrawDebug() {
        var player = LocalPlayer;
        var job = player?.ClassJob.RowId;
        DebugTools.Check("On a gatherer it covers", job is 16 or 17 || job == 18 && Config.UseOnFisher, $"job {job}");
        DebugTools.Check("GP below the threshold", player != null && player.CurrentGp < Config.Threshold, $"{player?.CurrentGp}/{player?.MaxGp}, threshold {Config.Threshold}");
        if (DebugTools.Button("Run one check now"))
            RunFeature(Svc.Framework);

        DebugTools.Group(Config.InvertPriority ? "Cordials, in the order tried (inverted)" : "Cordials, in the order tried");
        if (cordials.Length == 0) {
            DebugTools.Hint("The list is built when the feature is enabled.");
            return;
        }
        using var table = DebugTools.Table("###cordials", cordials.Length, "Cordial", "Id", "GP", "Carried", "Would overcap", "Status");
        if (!table) return;
        foreach (var c in Config.InvertPriority ? Enumerable.Reverse(cordials) : cordials) {
            var hq = c.Id >= 1_000_000;
            var count = InventoryManager.Instance()->GetInventoryItemCount(hq ? c.Id - 1_000_000 : c.Id, hq);
            DebugTools.Row(DebugTools.ItemName(c.Id), c.Id, c.GP, count, player != null && WillOvercap(c.GP), DebugTools.ActionStatusText(GetActionStatus(ActionType.Item, c.Id)));
        }
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        base.Disable();
    }
}
