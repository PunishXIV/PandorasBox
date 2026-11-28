using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Party;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using ECommons;
using ECommons.DalamudServices;
using ECommons.GameFunctions;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PandorasBox.FeaturesSetup;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace PandorasBox.Features.UI;

public class AutoVoteMvp : Feature {
    public override string Name => "Auto-Commendation after Duty";
    public override string Description => "Automatically give a commendation to a random player in your party at the end of a duty.";
    public override FeatureType FeatureType => FeatureType.UI;

    public override bool UseAutoConfig => false;
    private List<uint> DeadPlayers { get; set; } = [];
    private Dictionary<uint, int> DeathTracker { get; set; } = [];

    public class Configs : FeatureConfig {
        public int Priority = 0;
        public bool HideChat = false;
        public bool ExcludeDeaths = false;
        public int HowManyDeaths = 1;
        public bool ResetOnWipe = false;
    }

    public Configs Config { get; private set; } = null!;

    public override unsafe void Enable() {
        Config = LoadConfig<Configs>() ?? new Configs();
        Svc.Framework.Update += FrameworkUpdate;
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "BannerMIP", OnBannerSetup);
        base.Enable();
    }

    public override void Disable() {
        SaveConfig(Config);
        Svc.Framework.Update -= FrameworkUpdate;
        Svc.AddonLifecycle.UnregisterListener(OnBannerSetup);
        base.Disable();
    }

    private unsafe void FrameworkUpdate(IFramework framework) {
        if (Player.Object == null) return;
        if (Svc.ClientState.IsPvP) return;
        CheckForDeadPartyMembers();
    }

    private unsafe void OnBannerSetup(AddonEvent type, AddonArgs args) {
        if (Svc.ClientState.IsPvP) return;
        var atk = (AtkUnitBase*)args.Addon.Address;
        try {
            if (ChoosePlayer(atk) is not -1 and var playerIndex)
                VoteBanner((AtkUnitBase*)args.Addon.Address, playerIndex);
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

        foreach (var pm in Svc.Party.Where(pm => pm.GameObject != null && pm.EntityId != Svc.Objects.LocalPlayer?.GameObjectId)) {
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

    private unsafe int ChoosePlayer(AtkUnitBase* bannerWindow) {
        var agentList = GetCandidatesFromAgent().ToList();
        List<IPlayerCharacter> list = [];

        foreach (var obj in Svc.Objects.OfType<IPlayerCharacter>()) {
            if (obj.Struct()->ContentId == 0) continue;
            if (agentList.Any(x => x != 0 && x == obj.Struct()->ContentId))
                list.Add(obj);
        }

        if (!list.Any()) return -1;

        if (Config.ExcludeDeaths) {
            foreach (var deadPlayers in DeathTracker) {
                if (deadPlayers.Value >= Config.HowManyDeaths) {
                    list.RemoveAll(x => x.EntityId == deadPlayers.Key);
                }
            }
        }

        var tanks = list.Where(i => i.ClassJob.Value.Role == 1);
        var healer = list.Where(i => i.ClassJob.Value.Role == 4);
        var dps = list.Where(i => i.ClassJob.Value.Role is 2 or 3);

        IPlayerCharacter voteTarget = null;
        switch (Config.Priority) {
            //tank
            case 0:
                if (tanks.Any()) voteTarget = RandomPick(tanks);
                else if (healer.Any()) voteTarget = RandomPick(healer);
                else voteTarget = RandomPick(dps);
                break;
            //Healer
            case 1:
                if (healer.Any()) voteTarget = RandomPick(healer);
                else if (tanks.Any()) voteTarget = RandomPick(tanks);
                else voteTarget = RandomPick(dps);
                break;
            //DPS
            case 2:
                if (dps.Any()) voteTarget = RandomPick(dps);
                else if (tanks.Any()) voteTarget = RandomPick(tanks);
                else voteTarget = RandomPick(healer);
                break;
            //No Priority
            case 3:
                voteTarget = RandomPick(list);
                break;
        }

        if (voteTarget == null) return -1;

        var indexInAgent = agentList.IndexOf(voteTarget.Struct()->ContentId);
        Svc.Log.Debug($"Voting for {voteTarget.Name.TextValue} at index {indexInAgent}");

        return indexInAgent;

        //for (int i = 22; i <= 22 + 7; i++) {
        //    if (bannerWindow->AtkValues[i].Type != AtkValueType.String) continue;
        //    var name = bannerWindow->AtkValues[i].String.ToString();
        //    if (name == voteTarget.Name.TextValue) {
        //        if (!Config.HideChat) {
        //            var payload = PandoraPayload.Payloads.ToList();
        //            payload.AddRange(
        //            [
        //                new TextPayload("Commend given to "),
        //                voteTarget.ClassJob.Value!.Role switch
        //                {
        //                    1 => new IconPayload(BitmapFontIcon.Tank),
        //                    4 => new IconPayload(BitmapFontIcon.Healer),
        //                    _ => new IconPayload(BitmapFontIcon.DPS),
        //                },
        //                new PlayerPayload(voteTarget.Name.TextValue, voteTarget.HomeWorld.Value.RowId),
        //            ]);
        //            Svc.Chat.Print(new SeString(payload));
        //        }

                
        //        Svc.Log.Debug($"Commed {name} at index {i} | {bannerWindow->AtkValues[i - 14].UInt} | {indexInAgent}");
        //        return (int)bannerWindow->AtkValues[i - 14].UInt;
        //    }
        //}

        //return -1;
    }

    private unsafe List<ulong> GetCandidatesFromAgent() {
        AgentContentsMvp* agent = (AgentContentsMvp*)UIModule.Instance()->GetAgentModule()->GetAgentByInternalId(AgentId.ContentsMvp);
        if (agent == null || agent->Candidates == null) return [];
        var candidates = new List<ulong>();
        var infoProxy = InfoProxyPartyMember.Instance()->CharDataSpan.ToArray();
        for (var i = 0; i < agent->CandidateCount; i++) {
            var com = agent->Candidates[i];
            if (com.ContentId == 0) continue;
            if (!com.IsSelectable) continue;
            if (!com.IsInParty) continue;
            InfoProxyCommonList.CharacterData? partyMember = infoProxy.Any(x => x.ContentId == com.ContentId) ? infoProxy.First(x => x.ContentId == com.ContentId) : null;
            if (partyMember == null) continue;
            candidates.Add(partyMember?.ContentId ?? 0);
        }
        return candidates;
    }

    private static unsafe int GetPartySlotIndex(uint GameObjectId, AgentHUD* hud) {
        var list = hud->PartyMembers;
        for (var i = 0; i < hud->PartyMemberCount; i++) {
            if (list[i].Object->GetGameObjectId() == GameObjectId) {
                return i;
            }
        }

        return 0;
    }

    private static T RandomPick<T>(IEnumerable<T> list)
        => list.ElementAt(new Random().Next(list.Count() - 1));

    private static unsafe void VoteBanner(AtkUnitBase* bannerWindow, int index) {
        if (index == -1) return;
        var atkValues = stackalloc AtkValue[2];
        atkValues[0].SetInt(12);
        atkValues[1].SetInt(index);
        bannerWindow->FireCallback(2, atkValues);
    }

    protected override DrawConfigDelegate DrawConfigTree => (ref bool _) => {
        bool hasChanged = false;
        if (ImGui.RadioButton("Prioritize Tank Vote", Config.Priority == 0)) {
            Config.Priority = 0;
            hasChanged = true;
        }

        if (ImGui.RadioButton("Prioritize Healer Vote", Config.Priority == 1)) {
            Config.Priority = 1;
            hasChanged = true;
        }

        if (ImGui.RadioButton("Prioritize DPS Vote", Config.Priority == 2)) {
            Config.Priority = 2;
            hasChanged = true;
        }

        if (ImGui.RadioButton("No Priority", Config.Priority == 3)) {
            Config.Priority = 3;
            hasChanged = true;
        }

        if (ImGui.Checkbox("Hide Chat Message", ref Config.HideChat))
            hasChanged = true;

        if (ImGui.Checkbox("Exclude Party Members That Die", ref Config.ExcludeDeaths))
            hasChanged = true;

        if (Config.ExcludeDeaths) {
            if (ImGui.DragInt("How Many Times?", ref Config.HowManyDeaths, 0.01f, 1, 100)) hasChanged = true;
            if (ImGui.Checkbox("Reset Death Tracker on Wipe", ref Config.ResetOnWipe)) hasChanged = true;
        }

        if (hasChanged)
            SaveConfig(Config);
    };
}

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
