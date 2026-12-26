using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using ECommons;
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
using Strings = PandorasBox.Resources.Features.Targets.TargetsStrings;

namespace PandorasBox.Features.Targets;

public unsafe class AutoInteractGathering : Feature<AutoInteractGathering.Configs> {
    public override string Name => Strings.AutoInteractGathering_Name;
    public override string Description => Strings.AutoInteractGathering_Description;

    public override FeatureType FeatureType => FeatureType.Targeting;

    public override bool UseAutoConfig => true;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.SetDelaySeconds), FloatMin = 0.1f, FloatMax = 10f, EditorSize = 300, EnforcedLimit = true)]
        public float Throttle = 0.1f;

        [FeatureConfigOption(nameof(Strings.AutoInteractGathering_CooldownAfterGatheringSeconds), FloatMin = 0.1f, FloatMax = 10f, EditorSize = 300, EnforcedLimit = true)]
        public float Cooldown = 0.1f;

        [FeatureConfigOption(nameof(Strings.AutoInteractGathering_ExcludeTimedUnspoiledNodes), "", 1)]
        public bool ExcludeTimedUnspoiled = false;

        [FeatureConfigOption(nameof(Strings.AutoInteractGathering_ExcludeTimedEphemeralNodes), "", 2)]
        public bool ExcludeTimedEphermeral = false;

        [FeatureConfigOption(nameof(Strings.AutoInteractGathering_ExcludeTimedLegendaryNodes), "", 3)]
        public bool ExcludeTimedLegendary = false;

        [FeatureConfigOption(nameof(Strings.AutoInteractGathering_RequiredGPToInteract), IntMin = 0, IntMax = 1000, EditorSize = 300)]
        public int RequiredGP = 0;

        [FeatureConfigOption(nameof(Strings.AutoInteractGathering_ExcludeIslandNodes), "", 7)]
        public bool ExcludeIsland = false;

        [FeatureConfigOption(nameof(Strings.AutoInteractGathering_ExcludeMinerNodes), "", 4)]
        public bool ExcludeMiner = false;

        [FeatureConfigOption(nameof(Strings.AutoInteractGathering_ExcludeBotanistNodes), "", 5)]
        public bool ExcludeBotanist = false;

        [FeatureConfigOption(nameof(Strings.AutoInteractGathering_ExcludeSpearfishingNodes), "", 6)]
        public bool ExcludeFishing = false;

        [FeatureConfigOption(nameof(Strings.AutoInteractGathering_ZoneWhitelist), "TerritorySelection", 7)]
        public List<uint> ZoneWhitelist = [];

        [FeatureConfigOption(nameof(Strings.AutoInteractGathering_ExcludeNodesWithoutFullDurability), "", 8)]
        public bool ExcludePartiallyGathered = false;
    }

    public override void Enable() {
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

        if (LocalPlayer is null) return;
        if (LocalPlayer.IsCasting) return;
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
        var targetGp = Math.Min(Config.RequiredGP, LocalPlayer.MaxGp);

        string Folklore = "";

        if (gatheringPoint.GatheringSubCategory.IsValid && !gatheringPoint.GatheringSubCategory.Value.FolkloreBook.IsEmpty)
            Folklore = gatheringPoint.GatheringSubCategory.Value.FolkloreBook.ToString();

        if (Svc.Data.GetExcelSheet<GatheringPointTransient>().Any(x => x.RowId == nearestNode.BaseId && x.GatheringRarePopTimeTable.Value.RowId > 0 && gatheringPoint.GatheringSubCategory.Value.Item.RowId == 0) && Config.ExcludeTimedUnspoiled)
            return;
        if (Svc.Data.GetExcelSheet<GatheringPointTransient>().Any(x => x.RowId == nearestNode.BaseId && x.EphemeralStartTime != 65535) && Config.ExcludeTimedEphermeral)
            return;
        if (Svc.Data.GetExcelSheet<GatheringPointTransient>().Any(x => x.RowId == nearestNode.BaseId && x.GatheringRarePopTimeTable.Value.RowId > 0 && Folklore.Length > 0 && gatheringPoint.GatheringSubCategory.Value.Item.RowId != 0) && Config.ExcludeTimedLegendary)
            return;

        if (!Config.ExcludeMiner && job is 0 or 1 && LocalPlayer.ClassJob.RowId == 16 && LocalPlayer.CurrentGp >= targetGp && !TaskManager.IsBusy) {
            TaskManager.EnqueueDelay((int)(Config.Throttle * 1000));
            TaskManager.Enqueue(() => AutoMove.Set(false));
            TaskManager.EnqueueWithTimeout(() => { TargetSystem.Instance()->OpenObjectInteraction(baseObj); return true; }, 1000);
            return;
        }
        if (!Config.ExcludeBotanist && job is 2 or 3 && LocalPlayer.ClassJob.RowId == 17 && LocalPlayer.CurrentGp >= targetGp && !TaskManager.IsBusy) {
            TaskManager.EnqueueDelay((int)(Config.Throttle * 1000));
            TaskManager.Enqueue(() => AutoMove.Set(false));
            TaskManager.EnqueueWithTimeout(() => { TargetSystem.Instance()->OpenObjectInteraction(baseObj); return true; }, 1000);
            return;
        }
        if (!Config.ExcludeFishing && job is 4 or 5 && LocalPlayer.ClassJob.RowId == 18 && LocalPlayer.CurrentGp >= targetGp && !TaskManager.IsBusy) {
            TaskManager.EnqueueDelay((int)(Config.Throttle * 1000));
            TaskManager.Enqueue(() => AutoMove.Set(false));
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

    public override void DrawDebug() {
        DebugTools.Condition(ConditionFlag.Gathering, false);
        DebugTools.Condition(ConditionFlag.OccupiedInQuestEvent, false);
        DebugTools.Condition(ConditionFlag.Jumping, false);
        var player = LocalPlayer;
        DebugTools.Check("Not casting", player is { IsCasting: false });
        DebugTools.Check("Zone allowed", Config.ZoneWhitelist.Count == 0 || Config.ZoneWhitelist.Contains(Svc.ClientState.TerritoryType), Config.ZoneWhitelist.Count == 0 ? "no whitelist" : $"{Config.ZoneWhitelist.Count} zones whitelisted");
        DebugTools.Check("Island allows it", !(Config.ExcludeIsland && InIslandSanctuary()));
        if (player == null) return;
        var targetGp = Math.Min(Config.RequiredGP, player.MaxGp);
        DebugTools.Check("Enough GP", player.CurrentGp >= targetGp, $"{player.CurrentGp}, needs {targetGp}");

        var nodes = Svc.Objects.Where(x => x.ObjectKind is Dalamud.Game.ClientState.Objects.Enums.ObjectKind.GatheringPoint or Dalamud.Game.ClientState.Objects.Enums.ObjectKind.ReactionEventObject
            && Vector3.Distance(x.Position, player.Position) < 4 && GameObjectHelper.GetHeightDifference(x) <= 4 && x.IsTargetable)
            .OrderBy(GameObjectHelper.GetTargetDistance).ToList();
        DebugTools.Group("Nearest node within 4y");
        if (nodes.Count == 0) {
            DebugTools.Hint("None.");
            return;
        }
        var node = nodes[0];
        DebugTools.Value("Node", DebugTools.Describe(node));
        if (node.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.GatheringPoint && Svc.Data.GetExcelSheet<GatheringPoint>().TryGetRow(node.BaseId, out var point)) {
            var type = point.GatheringPointBase.Value.GatheringType.Value.RowId;
            var job = type switch { 0 or 1 => 16u, 2 or 3 => 17u, 4 or 5 => 18u, _ => 0u };
            DebugTools.Check("On the right job", player.ClassJob.RowId == job, $"needs job {job}, you are {player.ClassJob.RowId}");
            DebugTools.Check("Full durability", !IsPartiallyGathered(node));
            if (Svc.Data.GetExcelSheet<GatheringPointTransient>().TryGetRow(node.BaseId, out var transient)) {
                DebugTools.Value("Timed", transient.GatheringRarePopTimeTable.RowId > 0);
                DebugTools.Value("Ephemeral", transient.EphemeralStartTime != 65535);
            }
        }
        if (DebugTools.Button("Interact with it now"))
            TargetSystem.Instance()->OpenObjectInteraction((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)node.Address);
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        Svc.Condition.ConditionChange -= TriggerCooldown;
        Svc.Chat.LogMessage -= CheckIfLanding;
        base.Disable();
    }
}
