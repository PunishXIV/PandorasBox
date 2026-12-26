using ECommons.Automation;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using System.Linq;
using Strings = PandorasBox.Resources.Features.Other.OtherStrings;

namespace PandorasBox.Features.Other;

public unsafe class AutoSyncFate : Feature<AutoSyncFate.Configs> {
    public override string Name => Strings.AutoSyncFate_Name;

    public override string Description => Strings.AutoSyncFate_Description;

    public override FeatureType FeatureType => FeatureType.Other;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.AutoSyncFate_ExcludeARealmRebornZones), "", 1)]
        public bool ExcludeARR = false;

        [FeatureConfigOption(nameof(Strings.AutoSyncFate_ExcludeHeavenswardZones), "", 2)]
        public bool ExcludeHW = false;

        [FeatureConfigOption(nameof(Strings.AutoSyncFate_ExcludeStormbloodZones), "", 3)]
        public bool ExcludeSB = false;

        [FeatureConfigOption(nameof(Strings.AutoSyncFate_ExcludeShadowbringersZones), "", 4)]
        public bool ExcludeShB = false;

        [FeatureConfigOption(nameof(Strings.AutoSyncFate_ExcludeEndwalkerZones), "", 5)]
        public bool ExcludeEW = false;

        [FeatureConfigOption(nameof(Strings.AutoSyncFate_DontTriggerWhenInCombat), "", 6)]
        public bool ExcludeCombat = false;
    }

    public override bool UseAutoConfig => true;

    public ushort FateID {
        get; set {
            if (field != value) {
                SyncFate(value);
            }
            field = value;
        }
    }

    public byte FateMaxLevel;
    public override void Enable() {
        Svc.Framework.Update += CheckFates;
        base.Enable();
    }

    public void SyncFate(ushort value) {
        if (value != 0) {
            var zone = Svc.Data.GetExcelSheet<TerritoryType>().First(x => x.RowId == Svc.ClientState.TerritoryType);
            if (zone.ExVersion.RowId == 0 && Config.ExcludeARR) return;
            if (zone.ExVersion.RowId == 1 && Config.ExcludeHW) return;
            if (zone.ExVersion.RowId == 2 && Config.ExcludeSB) return;
            if (zone.ExVersion.RowId == 3 && Config.ExcludeShB) return;
            if (zone.ExVersion.RowId == 4 && Config.ExcludeEW) return;
            if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat] && Config.ExcludeCombat) return;
            // lsync does not work for DoH/DoL, so exclude them
            if (LocalPlayer?.ClassJob.Value.ClassJobCategory is { RowId: 32 or 33 }) return;

            if (LocalPlayer?.Level > FateMaxLevel)
                Chat.SendMessage("/lsync");
        }
    }
    private void CheckFates(IFramework framework) {
        if (FateManager.Instance()->CurrentFate != null) {
            FateMaxLevel = FateManager.Instance()->CurrentFate->MaxLevel;
            FateID = FateManager.Instance()->CurrentFate->FateId;
        }
        else {
            FateID = 0;
        }
    }

    public override void DrawDebug() {
        var fate = FateManager.Instance()->CurrentFate;
        DebugTools.Check("In a FATE", fate != null, fate != null ? $"{fate->Name} (#{fate->FateId}), max level {fate->MaxLevel}" : null);
        DebugTools.Value("FATE it is tracking", FateID);
        DebugTools.Value("Its max level", FateMaxLevel);
        DebugTools.Check("Overlevelled", LocalPlayer?.Level > FateMaxLevel, $"level {LocalPlayer?.Level}");
        if (Svc.Data.GetExcelSheet<TerritoryType>().TryGetRow(Svc.ClientState.TerritoryType, out var zone)) {
            var excluded = zone.ExVersion.RowId switch {
                0 => Config.ExcludeARR,
                1 => Config.ExcludeHW,
                2 => Config.ExcludeSB,
                3 => Config.ExcludeShB,
                4 => Config.ExcludeEW,
                _ => false,
            };
            DebugTools.Check("Zone's expansion not left out", !excluded, zone.ExVersion.Value.Name.ToString());
        }
        DebugTools.Check("Combat allows it", !(Config.ExcludeCombat && Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat]));
        DebugTools.Check("Not a crafter or gatherer", LocalPlayer?.ClassJob.Value.ClassJobCategory.RowId is not (32 or 33));
        if (DebugTools.Button("Run the sync step now", FateID != 0)) SyncFate(FateID);
        DebugTools.SameLine();
        if (DebugTools.Button("Send /lsync")) Chat.SendMessage("/lsync");
    }

    public override void Disable() {
        Svc.Framework.Update -= CheckFates;
        base.Disable();
    }
}
