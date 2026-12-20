using Dalamud.Hooking;
using Dalamud.Memory;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Services.Controllers;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using static ECommons.GenericHelpers;

namespace PandorasBox.Features.UI;

public unsafe class TitleSearch : Feature {
    public override string Name => "Title Search";

    public override string Description => "Adds a search box to the title selection window, listing only titles whose name contains what's typed.";

    public override FeatureType FeatureType => FeatureType.UI;

    private const string AddonName = "CharacterTitle";
    private const uint ListNodeId = 13;
    private const uint LabelColourTextNodeId = 4;
    private const float RowPadding = 4f;
    private const int RowHeight = (int)(RowPadding + SearchBarNodes.BoxHeight + RowPadding);
    private static readonly uint[] WindowFrameStretchedNodeIds = [8, 9, 10, 12];

    private const string SendListSig = "40 53 55 B8 38 1A 00 00";
    private const string SortListSig = "48 89 5C 24 ?? 57 48 83 EC 40 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 44 24 ?? 48 8B D9 48 63 FA";
    private const string ClearListSig = "48 89 5C 24 ?? 48 89 6C 24 ?? 56 48 83 EC 20 48 8B 41 ?? 33 DB";

    private delegate void ClearListDelegate(AgentCharacterTitle* agent);

    private delegate* unmanaged<AgentCharacterTitle*, void> sendList;
    private delegate* unmanaged<AgentCharacterTitle*, int, void> sortList;
    private Hook<ClearListDelegate>? clearListHook;

    private AddonController? controller;
    private SearchBarNodes? searchBar;
    private nint enlargedAddon;
    private string searchText = string.Empty;
    private bool refocusAfterRefresh;

    // Hidden titles stay in the agent's list past its end, so they're freed with the rest and come back on restore.
    private TitleEntry** filteredListBegin;
    private TitleEntry** fullListEnd;

    public override void Enable() {
        try {
            sendList = (delegate* unmanaged<AgentCharacterTitle*, void>)Svc.SigScanner.ScanText(SendListSig);
            sortList = (delegate* unmanaged<AgentCharacterTitle*, int, void>)Svc.SigScanner.ScanText(SortListSig);
            clearListHook ??= GameHooks.FromSignature<ClearListDelegate>(ClearListSig, ClearListDetour);
        }
        catch (Exception ex) {
            Svc.Log.Error(ex, $"[{Name}] Couldn't find the game functions this needs; it may need updating for this patch.");
            FeatureDisabled = true;
            DisabledReason = "Game functions not found for this patch.";
            return;
        }

        clearListHook.Enable();
        controller = new AddonController {
            AddonName = AddonName,
            OnSetup = Attach,
            OnUpdate = Update,
            OnRefresh = RefocusAfterRefresh,
            OnFinalize = Remove,
        };
        controller.Enable();
        base.Enable();
    }

    public override void Disable() {
        controller?.Dispose();
        controller = null;
        Remove(TryGetAddonByName<AtkUnitBase>(AddonName, out var addon) ? addon : null);
        clearListHook?.Disable();
        base.Disable();
    }

    public override void Dispose() {
        clearListHook?.Dispose();
        base.Dispose();
    }

    private static AgentCharacterTitle* GetAgent()
        => (AgentCharacterTitle*)AgentModule.Instance()->GetAgentByInternalId(AgentId.CharacterTitle);

    private static bool IsOpen(AgentCharacterTitle* agent) => ((AgentInterface*)agent)->IsAgentActive();

    private void ClearListDetour(AgentCharacterTitle* agent) {
        RestoreFullList(agent);
        clearListHook!.Original(agent);
    }

    private void Attach(AtkUnitBase* addon) {
        Remove(addon);

        var list = addon->GetNodeById(ListNodeId);
        if (list == null) return;

        var rowY = list->Y;
        Resize(addon, rowY, RowHeight);
        enlargedAddon = (nint)addon;

        searchBar = new SearchBarNodes(addon, new Vector2(list->X, rowY + RowPadding), list->Width,
            addon->GetTextNodeById(LabelColourTextNodeId), ApplySearch);
    }

    private void Update(AtkUnitBase* addon) {
        if (searchBar is null) {
            Attach(addon);
            return;
        }

        // Titles are only filtered once the window has finished loading them, so a search typed earlier waits.
        if (searchText.Length > 0 && filteredListBegin == null) ApplyFilter();
    }

    private void Remove(AtkUnitBase* addon) {
        searchBar?.Dispose();
        searchBar = null;
        refocusAfterRefresh = false;

        if (searchText.Length > 0) {
            searchText = string.Empty;
            var agent = GetAgent();
            if (agent != null && RestoreFullList(agent) && IsOpen(agent)) sendList(agent);
        }

        if (addon != null && (nint)addon == enlargedAddon) {
            var list = addon->GetNodeById(ListNodeId);
            if (list != null) Resize(addon, list->Y - RowHeight, -RowHeight);
        }
        enlargedAddon = 0;
    }

    private void ApplySearch(string text) {
        text = text.Trim();
        if (text == searchText) return;

        searchText = text;
        refocusAfterRefresh = true;
        var agent = GetAgent();
        if (agent == null) return;

        if (searchText.Length == 0) {
            if (RestoreFullList(agent)) sendList(agent);
            return;
        }

        RestoreFullList(agent);
        ApplyFilter();
    }

    private void ApplyFilter() {
        var agent = GetAgent();
        if (agent == null || !IsOpen(agent) || !agent->HasLoadedTitles || agent->ListBegin == null) return;

        // Closing the window empties the list a frame before the window goes.
        var count = agent->ListEnd - agent->ListBegin;
        if (count <= 1) return;
        // The first row is "None", which is always listed.
        var kept = Math.Min(count, 1);
        for (var i = kept; i < count; i++) {
            var entry = agent->ListBegin[i];
            if (entry == null || !ReadName(entry->Name).Contains(searchText, StringComparison.CurrentCultureIgnoreCase)) continue;

            for (var j = i; j > kept; j--) agent->ListBegin[j] = agent->ListBegin[j - 1];
            agent->ListBegin[kept++] = entry;
        }

        filteredListBegin = agent->ListBegin;
        fullListEnd = agent->ListEnd;
        agent->ListEnd = agent->ListBegin + kept;
        agent->Page = 0;
        sendList(agent);
    }

    /// <returns>Whether the list had been filtered.</returns>
    private bool RestoreFullList(AgentCharacterTitle* agent) {
        if (filteredListBegin == null) return false;

        var filtered = agent->ListBegin == filteredListBegin;
        if (filtered) {
            agent->ListEnd = fullListEnd;
            // Sorting leaves out "None", so it can't be given a list without it.
            if (agent->ListEnd - agent->ListBegin > 1) sortList(agent, agent->SortMode);
        }
        filteredListBegin = null;
        fullListEnd = null;
        return filtered;
    }

    private static string ReadName(in Utf8String name)
        => name.StringPtr.Value == null ? string.Empty : MemoryHelper.ReadSeStringNullTerminated((nint)name.StringPtr.Value).TextValue;

    // Rebuilding the list moves the window's focus onto it, which would end typing after one key.
    private void RefocusAfterRefresh(AtkUnitBase* addon) {
        if (!refocusAfterRefresh || searchBar is null) return;

        refocusAfterRefresh = false;
        searchBar.Focus(addon);
    }

    // Opens up a row at rowY by moving everything from there down and making the window taller.
    private static void Resize(AtkUnitBase* addon, float rowY, int delta) {
        // The window frame sits at the top, so only what's under the row moves.
        for (var node = addon->RootNode->ChildNode; node != null; node = node->PrevSiblingNode)
            if (node->Y >= rowY) node->SetYFloat(node->Y + delta);

        Heighten(addon->RootNode, delta);
        for (var node = addon->RootNode->ChildNode; node != null; node = node->PrevSiblingNode) {
            if ((ushort)node->Type < 1000) continue;
            var component = ((AtkComponentNode*)node)->Component;
            if (component == null || component->GetComponentType() != ComponentType.Window) continue;

            Heighten(node, delta);
            foreach (var id in WindowFrameStretchedNodeIds)
                Heighten(component->UldManager.SearchNodeById(id), delta);
        }
    }

    private static void Heighten(AtkResNode* node, int delta) {
        if (node != null) node->SetHeight((ushort)(node->Height + delta));
    }

    public override void DrawDebug() {
        var agent = GetAgent();
        if (agent == null) return;

        DebugTools.Value("Titles loaded", agent->HasLoadedTitles.ToString());
        DebugTools.Value("Titles listed", agent->ListBegin == null ? "0" : (agent->ListEnd - agent->ListBegin).ToString());
        DebugTools.Value("Hidden by search", filteredListBegin == null ? "0" : (fullListEnd - agent->ListEnd).ToString());
        DebugTools.Value("Page", agent->Page.ToString());
        DebugTools.Value("Sort", agent->SortMode.ToString());

        if (!TryGetAddonByName<AtkUnitBase>(AddonName, out var addon)) return;
        for (var node = addon->RootNode->ChildNode; node != null; node = node->PrevSiblingNode)
            DebugTools.Value($"Node {node->NodeId}", $"{node->Type} at {node->X},{node->Y} size {node->Width}x{node->Height}{(node->IsVisible() ? "" : " hidden")}");
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct AgentCharacterTitle {
        [FieldOffset(0x28)] public TitleEntry** ListBegin;
        [FieldOffset(0x30)] public TitleEntry** ListEnd;
        // Achievement details are still being filled in while this is 0 or more.
        [FieldOffset(0x40)] public int AchievementLoadRow;
        [FieldOffset(0x44)] public int LoadState;
        [FieldOffset(0x50)] public int Page;
        [FieldOffset(0x54)] public int SortMode;

        public readonly bool HasLoadedTitles => LoadState == 0 && AchievementLoadRow < 0;
    }

    [StructLayout(LayoutKind.Explicit, Size = 0x148)]
    private struct TitleEntry {
        [FieldOffset(0x00)] public ushort TitleId;
        [FieldOffset(0x10)] public Utf8String Name;
    }
}
