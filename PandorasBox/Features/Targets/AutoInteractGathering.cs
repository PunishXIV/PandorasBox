using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using ECommons;
using ECommons.Automation;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.MJI;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace PandorasBox.Features.Targets;

public unsafe class AutoInteractGathering : Feature {
    public override string Name => "Auto-interact with Gathering Nodes";
    public override string Description => "Interacts with gathering nodes when close enough and on the correct job.";

    public override FeatureType FeatureType => FeatureType.Targeting;

    public override bool UseAutoConfig => true;

    public class Configs : FeatureConfig {
        [FeatureConfigOption("Set delay (seconds)", FloatMin = 0.1f, FloatMax = 10f, EditorSize = 300, EnforcedLimit = true)]
        public float Throttle = 0.1f;

        [FeatureConfigOption("Cooldown after gathering (seconds)", FloatMin = 0.1f, FloatMax = 10f, EditorSize = 300, EnforcedLimit = true)]
        public float Cooldown = 0.1f;

        [FeatureConfigOption("Exclude Timed Unspoiled Nodes", "", 1)]
        public bool ExcludeTimedUnspoiled = false;

        [FeatureConfigOption("Exclude Timed Ephemeral Nodes", "", 2)]
        public bool ExcludeTimedEphermeral = false;

        [FeatureConfigOption("Exclude Timed Legendary Nodes", "", 3)]
        public bool ExcludeTimedLegendary = false;

        [FeatureConfigOption("Required GP to Interact (>=)", IntMin = 0, IntMax = 1000, EditorSize = 300)]
        public int RequiredGP = 0;

        [FeatureConfigOption("Exclude Island Nodes", "", 7)]
        public bool ExcludeIsland = false;

        [FeatureConfigOption("Exclude Miner Nodes", "", 4)]
        public bool ExcludeMiner = false;

        [FeatureConfigOption("Exclude Botanist Nodes", "", 5)]
        public bool ExcludeBotanist = false;

        [FeatureConfigOption("Exclude Spearfishing Nodes", "", 6)]
        public bool ExcludeFishing = false;

        [FeatureConfigOption("Zone Whitelist", "TerritorySelection", 7)]
        public List<uint> ZoneWhitelist = [];

        [FeatureConfigOption("Exclude Nodes Without Full Durability", "", 8)]
        public bool ExcludePartiallyGathered = false;
    }

    public Configs Config { get; private set; } = null!;

    public override void Enable() {
        Config = LoadConfig<Configs>() ?? new Configs();
        Svc.Framework.Update += RunFeature;
        Svc.Condition.ConditionChange += TriggerCooldown;
        Svc.Chat.LogMessage += CheckIfLanding;
        base.Enable();
    }

    private const uint LandingLogMessage = 7777;

    private void CheckIfLanding(ILogMessage message) {
        if (message.LogMessageId == LandingLogMessage) {
            TaskManager.Abort();
            TaskManager.EnqueueDelay(2000);
        }
    }

    private void TriggerCooldown(ConditionFlag flag, bool value) {
        if (flag == ConditionFlag.Gathering && !value)
            TaskManager.EnqueueDelay((int)(Config.Cooldown * 1000));
    }

    private void RunFeature(IFramework framework) {
        if (Svc.Condition[ConditionFlag.Gathering] || Svc.Condition[ConditionFlag.OccupiedInQuestEvent])
            return;

        if (Svc.Objects.LocalPlayer is null) return;
        if (Svc.Objects.LocalPlayer.IsCasting) return;
        if (Svc.Condition[ConditionFlag.Jumping]) return;
        if (Config.ZoneWhitelist.Count > 0 && !Config.ZoneWhitelist.Contains(Player.Territory.RowId)) return;

        var nearbyNodes = Svc.Objects.Where(x => (x.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.GatheringPoint || x.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.ReactionEventObject) && Vector3.Distance(x.Position, Player.Object!.Position) < 4 && GameObjectHelper.GetHeightDifference(x) <= 4 && x.IsTargetable).ToList();
        if (nearbyNodes.Count == 0)
            return;

        var nearestNode = nearbyNodes.OrderBy(GameObjectHelper.GetTargetDistance).First();
        var baseObj = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)nearestNode.Address;

        if (!nearestNode.IsTargetable)
            return;

        if (Config.ExcludeIsland && InIslandSanctuary()) {
            return;
        }

        if (nearestNode.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.ReactionEventObject && InIslandSanctuary() && MJIManager.Instance()->CurrentMode == 1) {
            if (!TaskManager.IsBusy) {
                TaskManager.EnqueueDelay((int)(Config.Throttle * 1000));
                TaskManager.EnqueueWithTimeout(() => { TargetSystem.Instance()->OpenObjectInteraction(baseObj); return true; }, 1000);
            }
            return;
        }

        if (Config.ExcludePartiallyGathered && IsPartiallyGathered(nearestNode))
            return;

        var gatheringPoint = Svc.Data.GetExcelSheet<GatheringPoint>().First(x => x.RowId == nearestNode.BaseId);
        var job = gatheringPoint.GatheringPointBase.Value.GatheringType.Value.RowId;
        var targetGp = Math.Min(Config.RequiredGP, Svc.Objects.LocalPlayer.MaxGp);

        string Folklore = "";

        if (gatheringPoint.GatheringSubCategory.IsValid && !gatheringPoint.GatheringSubCategory.Value.FolkloreBook.IsEmpty)
            Folklore = gatheringPoint.GatheringSubCategory.Value.FolkloreBook.ToString();

        if (Svc.Data.GetExcelSheet<GatheringPointTransient>().Any(x => x.RowId == nearestNode.BaseId && x.GatheringRarePopTimeTable.Value.RowId > 0 && gatheringPoint.GatheringSubCategory.Value.Item.RowId == 0) && Config.ExcludeTimedUnspoiled)
            return;
        if (Svc.Data.GetExcelSheet<GatheringPointTransient>().Any(x => x.RowId == nearestNode.BaseId && x.EphemeralStartTime != 65535) && Config.ExcludeTimedEphermeral)
            return;
        if (Svc.Data.GetExcelSheet<GatheringPointTransient>().Any(x => x.RowId == nearestNode.BaseId && x.GatheringRarePopTimeTable.Value.RowId > 0 && Folklore.Length > 0 && gatheringPoint.GatheringSubCategory.Value.Item.RowId != 0) && Config.ExcludeTimedLegendary)
            return;

        if (!Config.ExcludeMiner && job is 0 or 1 && Svc.Objects.LocalPlayer.ClassJob.RowId == 16 && Svc.Objects.LocalPlayer.CurrentGp >= targetGp && !TaskManager.IsBusy) {
            TaskManager.EnqueueDelay((int)(Config.Throttle * 1000));
            TaskManager.Enqueue(() => { Chat.SendMessage("/automove off"); });
            TaskManager.EnqueueWithTimeout(() => { TargetSystem.Instance()->OpenObjectInteraction(baseObj); return true; }, 1000);
            return;
        }
        if (!Config.ExcludeBotanist && job is 2 or 3 && Svc.Objects.LocalPlayer.ClassJob.RowId == 17 && Svc.Objects.LocalPlayer.CurrentGp >= targetGp && !TaskManager.IsBusy) {
            TaskManager.EnqueueDelay((int)(Config.Throttle * 1000));
            TaskManager.Enqueue(() => { Chat.SendMessage("/automove off"); });
            TaskManager.EnqueueWithTimeout(() => { TargetSystem.Instance()->OpenObjectInteraction(baseObj); return true; }, 1000);
            return;
        }
        if (!Config.ExcludeFishing && job is 4 or 5 && Svc.Objects.LocalPlayer.ClassJob.RowId == 18 && Svc.Objects.LocalPlayer.CurrentGp >= targetGp && !TaskManager.IsBusy) {
            TaskManager.EnqueueDelay((int)(Config.Throttle * 1000));
            TaskManager.Enqueue(() => { Chat.SendMessage("/automove off"); });
            TaskManager.EnqueueWithTimeout(() => { TargetSystem.Instance()->OpenObjectInteraction(baseObj); return true; }, 1000);
            return;
        }
    }

    // The same remaining/max pair the game uses to fill a node's bar on the target bar and nameplate,
    // so it is kept up to date without the gathering window being open.
    private static bool IsPartiallyGathered(Dalamud.Game.ClientState.Objects.Types.IGameObject node) {
        if (node.ObjectKind != Dalamud.Game.ClientState.Objects.Enums.ObjectKind.GatheringPoint)
            return false;

        var impl = ((GatheringPointObject*)node.Address)->Impl;
        if (impl == null || impl->EventHandler == null)
            return false;

        var handler = impl->EventHandler;
        return handler->RemainingCount < handler->Count;
    }

    public override void Disable() {
        SaveConfig(Config);
        Svc.Framework.Update -= RunFeature;
        Svc.Condition.ConditionChange -= TriggerCooldown;
        Svc.Chat.LogMessage -= CheckIfLanding;
        base.Disable();
    }
}
