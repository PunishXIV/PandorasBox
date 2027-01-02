using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.Automation.NeoTaskManager;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Lumina.Excel.Sheets;
using MappingTheRealm.Ipc;
using PandorasBox.Features.UI;
using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Strings = PandorasBox.Resources.Features.Commands.CommandsStrings;

namespace PandorasBox.Features.Commands;

// Talks to an appraiser in reach, or has MappingTheRealm travel to the nearest one first.
public unsafe class TradeCollectablesCommand : WindowRunCommand<TradeAllCollectibles> {
    public override string Name => Strings.TradeCollectablesCommand_Name;
    public override string Command { get; set; } = "/pcollectables";
    public override string Description => Strings.TradeCollectablesCommand_Description;
    protected override string AddonName => "CollectablesShop";
    private string cannotOpenWindowMessage = Strings.TradeCollectablesCommand_NeedsMappingTheRealm;
    protected override string CannotOpenWindowMessage => cannotOpenWindowMessage;
    protected override void StartRun(TradeAllCollectibles feature) => feature.StartTrading();

    // Travel can cross zones and wait on teleports.
    protected override TaskManagerConfiguration WaitForWindowConfiguration => new(timeLimitMS: (int)TimeSpan.FromMinutes(10).TotalMilliseconds);

    // The scrip turn-in. The sheet's other rows are materials exchanges that share the same window.
    private const uint ScripTurnInShopId = 3866626;

    // Appraisers reach the shop through their CustomTalk's SpecialLinks rather than linking to it themselves.
    private static readonly Lazy<Appraiser[]> Appraisers = new(() => [.. Svc.Data.GetExcelSheet<ENpcBase>()
        .Select(npc => npc.ENpcData.Select(data => FindAppraiser(npc.RowId, data)).FirstOrDefault(a => a != null))
        .OfType<Appraiser>()]);

    // UnlockQuest is 0 when nothing has to be done first.
    private sealed record Appraiser(uint NpcId, uint UnlockQuest) {
        public bool IsUnlocked => UnlockQuest == 0 || QuestManager.IsQuestComplete(UnlockQuest);
    }

    private static Appraiser? FindAppraiser(uint npcId, Lumina.Excel.RowRef data) {
        if (data.TryGetValue<CustomTalk>(out var talk)) {
            return talk.SpecialLinks.Is<CollectablesShop>() && talk.SpecialLinks.RowId == ScripTurnInShopId
                ? new Appraiser(npcId, UnlockQuestFor(npcId, talk))
                : null;
        }

        return data.Is<CollectablesShop>() && data.RowId == ScripTurnInShopId ? new Appraiser(npcId, 0) : null;
    }

    // The talk script pairs NPC_<place> with the PREQUEST_<place> quest that unlocks that appraiser.
    // An appraiser without its own quest needs the first one, which unlocks collectables as a whole.
    private static uint UnlockQuestFor(uint npcId, CustomTalk talk) {
        var lines = talk.Script.Select(line => (Instruction: line.ScriptInstruction.ToString(), line.ScriptArg)).ToList();
        var prequests = lines.Where(line => line.Instruction.StartsWith("PREQUEST_")).ToList();
        if (prequests.Count == 0) return 0;

        var own = prequests.FirstOrDefault(line => line.Instruction == $"PREQUEST_{lines.FirstOrDefault(npc => npc.Instruction.StartsWith("NPC_") && npc.ScriptArg == npcId).Instruction?["NPC_".Length..]}");
        return own.Instruction != null ? own.ScriptArg : prequests[0].ScriptArg;
    }

    private static uint[] UnlockedAppraiserIds => [.. Appraisers.Value.Where(a => a.IsUnlocked).Select(a => a.NpcId)];

    private MappingTheRealmIpc? mappingTheRealm;
    private Task? travel;
    private long? interactedAt;

    private static IGameObject? AppraiserInReach() {
        if (Svc.Objects.LocalPlayer is not { } player) return null;
        return Svc.Objects
            .Where(o => o.ObjectKind == ObjectKind.EventNpc && o.IsTargetable && Appraisers.Value.Any(a => a.NpcId == o.BaseId))
            // Roughly how far away the game still lets you talk to an NPC.
            .Where(o => Vector3.Distance(player.Position, o.Position) <= 7f)
            .MinBy(o => Vector3.Distance(player.Position, o.Position));
    }

    protected override bool TryOpenWindow() {
        interactedAt = null;
        if (AppraiserInReach() != null) {
            travel = Task.CompletedTask;
            return true;
        }

        var unlocked = UnlockedAppraiserIds;
        if (unlocked.Length == 0) {
            cannotOpenWindowMessage = Strings.TradeCollectablesCommand_NoAppraiserUnlocked;
            return false;
        }

        mappingTheRealm ??= new MappingTheRealmIpc(Svc.PluginInterface);
        if (!mappingTheRealm.IsAvailable || !mappingTheRealm.IsReady) {
            cannotOpenWindowMessage = Strings.TradeCollectablesCommand_NeedsMappingTheRealm;
            return false;
        }

        travel = mappingTheRealm.PathToNearestEnpcAsync(unlocked, options: new() { UseMount = true, UseFlight = true, UseAetherytes = true, UseAethernet = true, UseWarps = true, PreferCheapest = false, MinimumPaidTravelSavingsSeconds = 0, MinimumGilReserve = 0 });
        return true;
    }

    protected override bool? CheckWindowOpening() {
        if (IsWindowReady) return true;
        if (travel is not { IsCompleted: true }) return false;

        if (!travel.IsCompletedSuccessfully) {
            var failure = mappingTheRealm?.GetLastRouteFailure().Message;
            Svc.Chat.PrintError(string.Format(Strings.TradeCollectablesCommand_TravelFailed, string.IsNullOrEmpty(failure) ? travel.Exception?.InnerException?.Message : failure));
            return null;
        }

        if (interactedAt == null) {
            if (AppraiserInReach() is not { } appraiser) {
                Svc.Chat.PrintError(Strings.TradeCollectablesCommand_NoAppraiserInReach);
                return null;
            }

            TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)appraiser.Address);
            interactedAt = Environment.TickCount64;
            return false;
        }

        // The window should be up moments after talking; don't wait out the travel timeout if it never comes.
        return Environment.TickCount64 - interactedAt < 10_000 ? false : null;
    }

    public override void DrawDebug() {
        base.DrawDebug();
        mappingTheRealm ??= new MappingTheRealmIpc(Svc.PluginInterface);
        DebugTools.Check("MappingTheRealm available", mappingTheRealm.IsAvailable);
        DebugTools.Value("Appraisers unlocked", $"{UnlockedAppraiserIds.Length} of {Appraisers.Value.Length}");
        DebugTools.Value("Appraiser in reach", DebugTools.Describe(AppraiserInReach()));
        if (travel != null) DebugTools.Value("Travel", travel.Status);
    }
}
