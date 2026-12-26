using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Party;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.System.String;
using PandorasBox.FeaturesSetup;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using ECommons.ExcelServices;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Strings = PandorasBox.Resources.Features.UI.UIStrings;

namespace PandorasBox.Features.UI;

public unsafe class AutoVoteMvp : Feature<AutoVoteMvp.Configs> {
    public override string Name => Strings.AutoVoteMvp_Name;
    public override string Description => Strings.AutoVoteMvp_Description;
    public override FeatureType FeatureType => FeatureType.UI;

    public override bool UseAutoConfig => false;
    private List<uint> DeadPlayers { get; set; } = [];
    private Dictionary<uint, int> DeathTracker { get; set; } = [];

    // The commendation windows are only pickers: both end in the same call with the chosen player's
    // content id. The duty's director holds who can be voted for, so neither window has to be open.
    private const string VoteSig = "48 89 5C 24 ?? 57 48 83 EC 20 48 8B F9 E8 ?? ?? ?? ?? 48 8B C8 E8 ?? ?? ?? ?? 48 8B D8 48 85 C0 74 ?? 48 8B C8";
    private const string GetCandidatesSig = "48 89 5C 24 ?? 57 48 83 EC 20 8B DA 48 8B F9 E8 ?? ?? ?? ?? 48 8B C8 E8 ?? ?? ?? ?? 48 85 C0 75";
    private const int MaxCandidates = 7;

    // Does nothing unless voting is open and the content id is one of the director's candidates.
    private delegate* unmanaged<ulong, byte> vote;
    // Fills the buffer with the content ids that can still be voted for. Empty once a vote has been cast.
    private delegate* unmanaged<ulong*, uint, uint> getCandidates;

    public class Configs : FeatureConfig {
        public int Priority = 0;
        public bool HideChat = false;
        public bool ExcludeDeaths = false;
        public int HowManyDeaths = 1;
        public bool ResetOnWipe = false;
    }

    public override void Enable() {

        if (Svc.SigScanner.TryScanText(VoteSig, out var votePtr) && Svc.SigScanner.TryScanText(GetCandidatesSig, out var candidatesPtr)) {
            vote = (delegate* unmanaged<ulong, byte>)votePtr;
            getCandidates = (delegate* unmanaged<ulong*, uint, uint>)candidatesPtr;
        }
        else {
            vote = null;
            getCandidates = null;
            Svc.Log.Error($"[{Name}] Could not find the commendation functions, so no commendations will be given.");
        }

        Svc.Framework.Update += FrameworkUpdate;
        base.Enable();
    }

    private string? debugPick;

    public override void DrawDebug() {
        DebugTools.Check("Commendation functions found", vote != null && getCandidates != null, vote == null ? "looked up when the feature is enabled" : null);
        if (getCandidates != null) {
            var candidates = GetCandidates();
            DebugTools.Value("Players you can still commend", candidates.Count);
            if (candidates.Count > 0) {
                using var table = DebugTools.Table("###candidates", candidates.Count, "Player", "Role", "Deaths", "Content id");
                if (table) {
                    foreach (var id in candidates) {
                        var member = Svc.Party.FirstOrDefault(pm => pm.ContentId == id);
                        var deaths = member != null && DeathTracker.TryGetValue(member.EntityId, out var d) ? d : 0;
                        DebugTools.Row(member?.Name.TextValue ?? "(left the party)", member?.ClassJob.Value.Role, deaths, id);
                    }
                }
            }
            if (DebugTools.Button("Pick someone (no vote)", candidates.Count > 0))
                debugPick = ChoosePlayer(candidates)?.Name.TextValue ?? "(nobody eligible)";
            DebugTools.SameLine();
            if (DebugTools.Button("Vote now", candidates.Count > 0 && vote != null))
                TryVote();
            if (debugPick != null) DebugTools.Value("Picked", debugPick);
        }

        DebugTools.Group("Deaths counted");
        if (DeathTracker.Count == 0) DebugTools.Hint("None.");
        foreach (var (entityId, deaths) in DeathTracker) {
            var name = Svc.Party.FirstOrDefault(pm => pm.EntityId == entityId)?.Name.TextValue ?? $"{entityId:X}";
            DebugTools.Value(name, $"{deaths}{(DeadPlayers.Contains(entityId) ? ", dead now" : "")}");
        }
        if (DebugTools.Button("Clear the death counts", DeathTracker.Count > 0)) {
            DeathTracker.Clear();
            DeadPlayers.Clear();
        }

        DebugTools.Group("Commendation list window");
        var agent = (AgentContentsMvp*)UIModule.Instance()->GetAgentModule()->GetAgentByInternalId(AgentId.ContentsMvp);
        if (agent == null || agent->Candidates == null) {
            DebugTools.Hint("Not open.");
            return;
        }
        using var list = DebugTools.Table("###agentCandidates", (int)agent->CandidateCount, "Name", "Job", "In party", "Selectable", "Content id");
        if (!list) return;
        for (var i = 0; i < agent->CandidateCount; i++) {
            var c = agent->Candidates[i];
            DebugTools.Row(c.Name.ToString(), (Job)c.ClassJobId, c.IsInParty, c.IsSelectable, c.ContentId);
        }
    }

    public override void Disable() {
        Svc.Framework.Update -= FrameworkUpdate;
        base.Disable();
    }

    private void FrameworkUpdate(IFramework framework) {
        if (Player.Object == null) return;
        if (Svc.ClientState.IsPvP) return;
        CheckForDeadPartyMembers();

        if (!EzThrottler.Throttle("AutoVoteMvp", 500)) return;
        try {
            TryVote();
        }
        catch (Exception e) {
            Svc.Log.Error(e, "Failed to vote!");
        }
    }

    private void CheckForDeadPartyMembers() {
        if (!Svc.Party.Any()) {
            DeathTracker.Clear();
            DeadPlayers.Clear();
            return;
        }

        if (Config.ResetOnWipe && Svc.Party.All(x => x.GameObject?.IsDead == true))
            DeathTracker.Clear();

        foreach (var pm in Svc.Party.Where(pm => pm.GameObject != null && pm.EntityId != LocalPlayer?.GameObjectId)) {
            if (pm.GameObject?.IsDead ?? false) {
                if (DeadPlayers.Contains(pm.EntityId)) continue;
                DeadPlayers.Add(pm.EntityId);
                if (DeathTracker.ContainsKey(pm.EntityId))
                    DeathTracker[pm.EntityId] += 1;
                else
                    DeathTracker.TryAdd(pm.EntityId, 1);
            }
            else
                DeadPlayers.Remove(pm.EntityId);
        }
    }

    private void TryVote() {
        if (vote == null || getCandidates == null) return;

        var candidates = GetCandidates();
        if (candidates.Count == 0) return;

        var voteTarget = ChoosePlayer(candidates);
        if (voteTarget == null) return;

        var contentId = voteTarget.ContentId;
        vote(contentId);

        // A vote that went through clears the director's candidates; if they are still there it wasn't
        // accepted yet (voting not open), and the next pass tries again.
        if (GetCandidates().Count != 0) return;

        Svc.Log.Debug($"Commended {voteTarget.Name.TextValue}");
        if (!Config.HideChat) {
            var payload = PandoraPayload.Payloads.ToList();
            payload.AddRange(
            [
                new TextPayload(Strings.AutoVoteMvp_CommendGivenTo),
                voteTarget.ClassJob.Value.Role switch
                {
                    1 => new IconPayload(BitmapFontIcon.Tank),
                    4 => new IconPayload(BitmapFontIcon.Healer),
                    _ => new IconPayload(BitmapFontIcon.DPS),
                },
                new PlayerPayload(voteTarget.Name.TextValue, voteTarget.World.RowId),
            ]);
            Svc.Chat.Print(new SeString(payload));
        }
    }

    private List<ulong> GetCandidates() {
        var buffer = stackalloc ulong[MaxCandidates];
        var count = Math.Min(getCandidates(buffer, MaxCandidates), MaxCandidates);
        var candidates = new List<ulong>((int)count);
        for (var i = 0; i < count; i++) {
            if (buffer[i] != 0)
                candidates.Add(buffer[i]);
        }
        return candidates;
    }

    private IPartyMember? ChoosePlayer(List<ulong> candidates) {
        // The director's candidates can include players who have since left; like the game's own
        // windows, only offer the ones still in the party.
        var list = Svc.Party
            .Where(pm => pm.EntityId != LocalPlayer?.EntityId && candidates.Contains(pm.ContentId))
            .ToList();

        if (Config.ExcludeDeaths)
            list.RemoveAll(pm => DeathTracker.TryGetValue(pm.EntityId, out var deaths) && deaths >= Config.HowManyDeaths);

        if (list.Count == 0) return null;

        var tanks = list.Where(i => i.ClassJob.Value.Role == 1).ToList();
        var healer = list.Where(i => i.ClassJob.Value.Role == 4).ToList();
        var dps = list.Where(i => i.ClassJob.Value.Role is 2 or 3).ToList();

        // First role with anyone in it wins; anyone left over (no combat role) is the last resort.
        List<IPartyMember>[] order = Config.Priority switch {
            0 => [tanks, healer, dps, list],
            1 => [healer, tanks, dps, list],
            2 => [dps, tanks, healer, list],
            _ => [list],
        };

        return RandomPick(order.First(x => x.Count > 0));
    }

    private static T RandomPick<T>(List<T> list)
        => list[Random.Shared.Next(list.Count)];

    protected override DrawConfigDelegate DrawConfigTree => (ref bool _) => {
        bool hasChanged = false;
        if (ImGui.RadioButton(Strings.AutoVoteMvp_PrioritizeTankVote, Config.Priority == 0)) {
            Config.Priority = 0;
            hasChanged = true;
        }

        if (ImGui.RadioButton(Strings.AutoVoteMvp_PrioritizeHealerVote, Config.Priority == 1)) {
            Config.Priority = 1;
            hasChanged = true;
        }

        if (ImGui.RadioButton(Strings.AutoVoteMvp_PrioritizeDPSVote, Config.Priority == 2)) {
            Config.Priority = 2;
            hasChanged = true;
        }

        if (ImGui.RadioButton(Strings.AutoVoteMvp_NoPriority, Config.Priority == 3)) {
            Config.Priority = 3;
            hasChanged = true;
        }

        if (ImGui.Checkbox(Strings.AutoVoteMvp_HideChatMessage, ref Config.HideChat))
            hasChanged = true;

        if (ImGui.Checkbox(Strings.AutoVoteMvp_ExcludePartyMembersThatDie, ref Config.ExcludeDeaths))
            hasChanged = true;

        if (Config.ExcludeDeaths) {
            if (ImGui.DragInt(Strings.AutoVoteMvp_HowManyTimes, ref Config.HowManyDeaths, 0.01f, 1, 100)) hasChanged = true;
            if (ImGui.Checkbox(Strings.AutoVoteMvp_ResetDeathTrackerOnWipe, ref Config.ResetOnWipe)) hasChanged = true;
        }

        if (hasChanged)
            SaveConfig(Config);
    };
}

// The list window's agent. Voting no longer goes through it; the debug tab still reads it.
[StructLayout(LayoutKind.Explicit, Size = 0x38)]
public unsafe partial struct AgentContentsMvp {
    [FieldOffset(0x28)] public CommendationCandidate* Candidates;
    [FieldOffset(0x30)] public uint CandidateCount;
}

/// <summary>A candidate snapshot shared by the list and portrait commendation agents.</summary>
[StructLayout(LayoutKind.Explicit, Size = 0x78)]
public struct CommendationCandidate {
    [FieldOffset(0x00)] public Utf8String Name;
    [FieldOffset(0x68)] public ulong ContentId;
    [FieldOffset(0x70)] public uint ClassJobId;
    [FieldOffset(0x74)] public bool IsInParty;
    [FieldOffset(0x75)] public bool IsSelectable;
}
