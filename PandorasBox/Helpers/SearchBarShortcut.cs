using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using ECommons.Interop;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Collections.Generic;

namespace PandorasBox.Helpers;

/// <summary>While turned on in Settings, the chosen keybind (Ctrl+F to start with) moves the cursor into the search box of the game window under the mouse, or else the focused one.</summary>
internal static unsafe class SearchBarShortcut {
    private static readonly List<(SearchBarNodes SearchBar, nint Addon)> searchBars = [];
    private static bool wasChordDown;

    public static void Register(SearchBarNodes searchBar, AtkUnitBase* addon) {
        if (searchBars.Count == 0) Svc.Framework.Update += OnUpdate;
        searchBars.Add((searchBar, (nint)addon));
    }

    public static void Unregister(SearchBarNodes searchBar) {
        searchBars.RemoveAll(entry => entry.SearchBar == searchBar);
        if (searchBars.Count == 0) Svc.Framework.Update -= OnUpdate;
    }

    private static void OnUpdate(IFramework framework) {
        // Read from the operating system: the game can bind the same keys itself and take it before the window sees it.
        // Checked every frame so a held chord only counts once.
        if (!WasChordPressed() || !PandorasBox.Config.SearchBarShortcutEnabled) return;
        if (ImGui.GetIO().WantTextInput) return;

        var target = FindTarget();
        if (target.SearchBar is not null) target.SearchBar.Focus((AtkUnitBase*)target.Addon);
    }

    private static bool WasChordPressed() {
        var isDown = WindowFunctions.ApplicationIsActivated() && PandorasBox.Config.SearchBarShortcut.IsHeld();
        var wasPressed = isDown && !wasChordDown;
        wasChordDown = isDown;
        return wasPressed;
    }

    private static (SearchBarNodes? SearchBar, nint Addon) FindTarget() {
        var collisions = AtkStage.Instance()->AtkCollisionManager;
        var hoveredAddon = collisions == null ? 0 : (nint)collisions->IntersectingAddon;
        var focusedAddon = (nint)RaptureAtkUnitManager.Instance()->AtkUnitManager.FocusedAddon;

        (SearchBarNodes? SearchBar, nint Addon) fallback = default;
        foreach (var entry in searchBars) {
            if (!IsShown(entry)) continue;
            if (entry.Addon == hoveredAddon) return entry;
            if (entry.Addon == focusedAddon || fallback.SearchBar is null) fallback = entry;
        }
        return fallback;
    }

    private static bool IsShown((SearchBarNodes SearchBar, nint Addon) entry)
        => entry.SearchBar.IsVisible && ((AtkUnitBase*)entry.Addon)->IsVisible;
}
