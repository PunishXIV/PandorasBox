using PandorasBox.Helpers;
using Dalamud.Hooking;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using PandorasBox.FeaturesSetup;
using System.Runtime.InteropServices;
using Strings = PandorasBox.Resources.Features.UI.UIStrings;

namespace PandorasBox.Features.UI;

public unsafe class PartyFinderShowMore : Feature {
    public override string Name => Strings.PartyFinderShowMore_Name;

    public override string Description => Strings.PartyFinderShowMore_Description;

    public override FeatureType FeatureType => FeatureType.UI;

    private delegate char PartyFinderDelegate(AgentLookingForGroup* a1, int a2);
    private Hook<PartyFinderDelegate> partyFinderHook = null!;

    private char PartyFinderDetour(AgentLookingForGroup* a1, int a2) {
        Marshal.WriteInt16((nint)a1 + 1152, 100);
        return partyFinderHook.Original(a1, a2);
    }

    public override void Enable() {
        partyFinderHook ??= GameHooks.FromSignature<PartyFinderDelegate>("48 89 5c 24 ?? 55 56 57 48 ?? ?? ?? ?? ?? ?? ?? 48 ?? ?? ?? ?? ?? ?? 48 ?? ?? ?? ?? ?? ?? 48 ?? ?? 48 89 85 ?? ?? ?? ?? 48 ?? ?? 0f", PartyFinderDetour);
        partyFinderHook?.Enable();
        base.Enable();
    }

    public override void DrawDebug() {
        var agent = AgentLookingForGroup.Instance();
        DebugTools.Check("Party Finder agent found", agent != null);
        if (agent != null)
            DebugTools.Value("Listing limit the agent holds (offset 1152)", Marshal.ReadInt16((nint)agent + 1152));
        DebugTools.Addon("LookingForGroup");
    }

    public override void Disable() {
        partyFinderHook?.Disable();
        base.Disable();
    }

    public override void Dispose() {
        partyFinderHook?.Dispose();
        base.Dispose();
    }
}
