using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using ECommons;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Newtonsoft.Json;
using PandorasBox.Features;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using PandorasBox.IPC;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;

namespace PandorasBox.UI;

/// <summary>
///     The Debug page (debug builds only). A list down the left picks the plugin overview or a feature. Each
///     feature gets the same panels (state, task queue, hooks, settings) and then its own tools from
///     <see cref="BaseFeature.DrawDebug"/>.
/// </summary>
internal static class DebugTab {
    /// <summary>The key of the selected feature, or null for the overview.</summary>
    private static string? selected;
    private static string filter = string.Empty;

    public static void Draw() {
        Widgets.PageHeader(FontAwesomeIcon.Bug, "Debug", "Live state and hands-on tools for the plugin and every feature.");

        var height = ImGui.GetContentRegionAvail().Y;
        var listWidth = Theme.Px(240f);

        using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(Theme.Px(Theme.Space.Xs), 0)))
        using (var table = ImRaii.Table("###DebugLayout", 2, ImGuiTableFlags.NoSavedSettings)) {
            if (!table) return;
            ImGui.TableSetupColumn("###DebugList", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize, listWidth);
            ImGui.TableSetupColumn("###DebugBody", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableNextColumn();

            using (var list = ImRaii.Child("###DebugFeatureList", new Vector2(0, height), false))
                if (list) DrawList();

            ImGui.TableNextColumn();
            using var body = ImRaii.Child("###DebugBody", new Vector2(0, height), false);
            if (!body) return;

            var feature = selected == null ? null : P.Features.FirstOrDefault(x => x.Key == selected);
            try {
                if (feature == null)
                    DrawOverview();
                else
                    DrawFeature(feature);
            }
            catch (Exception ex) {
                Svc.Log.Error(ex, "[Debug] Drawing the debug page failed");
                using (ImRaii.PushColor(ImGuiCol.Text, Theme.Danger))
                    ImGui.TextWrapped($"Drawing this page failed: {ex.Message}");
                DebugTools.Hint(ex.StackTrace ?? string.Empty);
            }
        }
    }

    #region Feature list

    private static void DrawList() {
        Widgets.SearchBox("###DebugFilter", "Filter features...", ref filter, ImGui.GetContentRegionAvail().X);
        ImGui.Spacing();

        if (ListItem("###debugOverview", FontAwesomeIcon.TachometerAlt, "Overview", selected == null))
            selected = null;

        foreach (var group in P.Features.GroupBy(x => x.FeatureType).OrderBy(x => x.Key.ToString())) {
            var features = group.Where(f => filter.Length == 0
                || f.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                || f.Key.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToList();
            if (features.Count == 0) continue;

            Widgets.GroupLabel(TypeLabel(group.Key));
            foreach (var feature in features) {
                if (ListItem($"###debug{feature.Key}", StateIcon(feature), feature.Name, selected == feature.Key, StateColour(feature), StateText(feature)))
                    selected = feature.Key;
            }
        }
    }

    private static string TypeLabel(FeatureType type) => type switch {
        FeatureType.Targeting => "Targets",
        FeatureType.ChatFeature => "Chat",
        _ => type.ToString(),
    };

    // Each state has its own shape as well as its own colour.
    private static FontAwesomeIcon StateIcon(BaseFeature f) =>
        f.FeatureDisabled || f is CommandFeature { Disabled: true } ? FontAwesomeIcon.Ban
        : f.Enabled ? FontAwesomeIcon.ToggleOn
        : FontAwesomeIcon.ToggleOff;

    private static string StateText(BaseFeature f) =>
        f.FeatureDisabled || f is CommandFeature { Disabled: true } ? "Unavailable" : f.Enabled ? "Enabled" : "Disabled";

    private static Vector4 StateColour(BaseFeature f) =>
        f.FeatureDisabled || f is CommandFeature { Disabled: true } ? Theme.Danger : f.Enabled ? Theme.Success : Theme.TextFaint;

    /// <summary>A compact list row: a state icon, the name, a hover tint and a soft accent fill when selected.</summary>
    private static bool ListItem(string id, FontAwesomeIcon icon, string label, bool isSelected, Vector4? stateColour = null, string? state = null) {
        var height = Theme.LineRow(28f);
        var width = ImGui.GetContentRegionAvail().X;
        var pos = ImGui.GetCursorScreenPos();

        var clicked = ImGui.InvisibleButton(id, new Vector2(width, height));
        var hovered = ImGui.IsItemHovered();
        var focused = Widgets.HasNavFocus();
        if (hovered) {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            if (state != null) ImGui.SetTooltip($"{label}: {state}");
        }

        var hoverT = Anim.ForItem(Anim.Hover, hovered);
        var selT = Anim.ForItem(Anim.Selected, isSelected);
        var draw = ImGui.GetWindowDrawList();
        var rounding = Theme.Px(Theme.Radius.Sm);
        if (hoverT * (1f - selT) > 0.01f)
            draw.AddRectFilled(pos, pos + new Vector2(width, height), Theme.U32(Theme.SurfaceHover with { W = hoverT * (1f - selT) }), rounding);
        if (selT > 0.01f)
            draw.AddRectFilled(pos, pos + new Vector2(width, height), Theme.U32(Theme.AccentSoft with { W = Theme.AccentSoft.W * selT }), rounding);

        var text = Theme.Lerp(Theme.Lerp(Theme.TextMuted, Theme.Text, hoverT), Theme.Accent, selT);
        var iconColour = stateColour is { } c ? Theme.Lerp(c, Theme.Accent, selT) : text;

        var slot = Theme.Px(20f);
        var padX = Theme.Px(Theme.Space.Sm);
        using (ImRaii.PushFont(UiBuilder.IconFont)) {
            var glyph = icon.ToIconString();
            var g = ImGui.CalcTextSize(glyph);
            draw.AddText(pos + new Vector2(padX + (slot - g.X) / 2f, (height - g.Y) / 2f), Theme.U32(iconColour), glyph);
        }

        // Long names are cut off at the row's edge rather than running past it
        var textPos = pos + new Vector2(padX + slot + Theme.Px(Theme.Space.Xs), (height - ImGui.GetTextLineHeight()) / 2f);
        draw.PushClipRect(pos, pos + new Vector2(width - padX, height), true);
        draw.AddText(textPos, Theme.U32(text), label);
        draw.PopClipRect();

        if (focused) Widgets.FocusRing(pos, pos + new Vector2(width, height), rounding);
        return clicked;
    }

    #endregion

    #region Overview

    private static string addonName = string.Empty;

    private static unsafe void DrawOverview() {
        using (Widgets.Card("debugPlayer")) {
            Widgets.SectionHeader(FontAwesomeIcon.User, "Player");
            var player = BaseFeature.LocalPlayer;
            DebugTools.Check("Logged in", Svc.ClientState.IsLoggedIn);
            DebugTools.Check("Player object available", player != null);
            if (player != null) {
                DebugTools.Value("Name", player.Name.TextValue);
                DebugTools.Value("Job", $"{Player.Job} ({player.ClassJob.RowId}), level {player.Level}");
                DebugTools.Value("HP / MP / GP / CP", $"{player.CurrentHp}/{player.MaxHp}, {player.CurrentMp}/{player.MaxMp}, {player.CurrentGp}/{player.MaxGp}, {player.CurrentCp}/{player.MaxCp}");
                DebugTools.Value("Position", player.Position);
                DebugTools.Value("Moving / casting", $"{DebugTools.Format(Player.IsMoving)} / {DebugTools.Format(player.IsCasting)}");
                DebugTools.Value("Statuses", string.Join(", ", player.StatusList.Where(x => x.StatusId != 0).Select(x => $"{x.StatusId} {x.GameData.Value.Name.ExtractText()}")));
            }
            DebugTools.Value("Territory", $"{Svc.ClientState.TerritoryType} {Player.Territory.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText()}");
            DebugTools.Value("Intended use", Player.TerritoryIntendedUseEnum);
            DebugTools.Value("Duty (content finder id)", BaseFeature.CurrentDutyId);
            DebugTools.Check("In a sanctuary", BaseFeature.InSanctuary);
            DebugTools.Check("In PvP", Svc.ClientState.IsPvP);
            DebugTools.Value("Party size", Svc.Party.Length);
            DebugTools.Value("Target", DebugTools.Describe(Svc.Targets.Target));
            DebugTools.Value("Soft target", DebugTools.Describe(Svc.Targets.SoftTarget));
        }

        using (Widgets.Card("debugConditions")) {
            Widgets.SectionHeader(FontAwesomeIcon.ListUl, "Conditions currently set");
            var set = Enum.GetValues<ConditionFlag>().Distinct().Where(x => Svc.Condition[x]).ToList();
            if (set.Count == 0) DebugTools.Hint("None.");
            else ImGui.TextWrapped(string.Join(", ", set.Select(x => $"{x} ({(int)x})")));
        }

        using (Widgets.Card("debugFeatures")) {
            Widgets.SectionHeader(FontAwesomeIcon.Cubes, "Features");
            var all = P.Features.ToList();
            DebugTools.Value("Loaded", all.Count);
            DebugTools.Value("Enabled", all.Count(x => x.Enabled));
            DebugTools.Value("Unavailable", all.Count(x => x.FeatureDisabled));
            DebugTools.Value("With their own tools", all.Count(x => x.HasDebugTools));

            DebugTools.Group("Busy task queues");
            var busy = all.Where(x => x.DebugTaskManager?.IsBusy == true).ToList();
            if (busy.Count == 0) DebugTools.Hint("No feature has anything queued.");
            foreach (var feature in busy) {
                var tm = feature.DebugTaskManager;
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted($"{feature.Name}: {tm.NumQueuedTasks} queued, running \"{tm.CurrentTask?.Name ?? "?"}\"");
                ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                using (ImRaii.PushId(feature.Key)) {
                    if (ImGui.SmallButton("Open")) selected = feature.Key;
                    ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
                    if (ImGui.SmallButton("Abort")) tm.Abort();
                }
            }
            if (busy.Count > 1 && DebugTools.Button("Abort all"))
                busy.ForEach(x => x.DebugTaskManager.Abort());
        }

        using (Widgets.Card("debugPlugins")) {
            Widgets.SectionHeader(FontAwesomeIcon.Plug, "Other plugins");
            DebugTools.Value("YesAlready version", YesAlready.Version);
            DebugTools.Check("YesAlready running", YesAlready.IsEnabled(), YesAlready.Reenable ? "paused by Pandora, will be resumed" : null);
            if (DebugTools.Button("Pause YesAlready")) YesAlready.Lock();
            DebugTools.SameLine();
            if (DebugTools.Button("Resume YesAlready")) YesAlready.Unlock();
            DebugTools.Check("Teleporter available (IPC)", TeleporterIPC.IsEnabled());
            DebugTools.Group("Auto-move");
            if (DebugTools.Button("Start auto-move")) AutoMove.Set(true);
            DebugTools.SameLine();
            if (DebugTools.Button("Stop auto-move")) AutoMove.Set(false);
        }

        using (Widgets.Card("debugPandoraIpc")) {
            Widgets.SectionHeader(FontAwesomeIcon.ExchangeAlt, "Pandora's IPC");
            DebugTools.Hint("Whether each endpoint other plugins call is registered. Open a feature to call them on it.");
            foreach (var suffix in new[] { "", "Internal" }) {
                DebugTools.Check($"GetFeatureEnabled{suffix}", Svc.PluginInterface.GetIpcSubscriber<string, bool?>($"PandorasBox.GetFeatureEnabled{suffix}").HasFunction);
                DebugTools.Check($"SetFeatureEnabled{suffix}", Svc.PluginInterface.GetIpcSubscriber<string, bool, object>($"PandorasBox.SetFeatureEnabled{suffix}").HasAction);
                DebugTools.Check($"GetConfigEnabled{suffix}", Svc.PluginInterface.GetIpcSubscriber<string, string, bool?>($"PandorasBox.GetConfigEnabled{suffix}").HasFunction);
                DebugTools.Check($"SetConfigEnabled{suffix}", Svc.PluginInterface.GetIpcSubscriber<string, string, bool, object>($"PandorasBox.SetConfigEnabled{suffix}").HasAction);
                DebugTools.Check($"PauseFeature{suffix}", Svc.PluginInterface.GetIpcSubscriber<string, int, object>($"PandorasBox.PauseFeature{suffix}").HasAction);
                DebugTools.Check($"GetFeatures{suffix}", Svc.PluginInterface.GetIpcSubscriber<List<string>>($"PandorasBox.GetFeatures{suffix}").HasFunction);
                DebugTools.Check($"GetConfigs{suffix}", Svc.PluginInterface.GetIpcSubscriber<string, List<string>?>($"PandorasBox.GetConfigs{suffix}").HasFunction);
            }
        }

        using (Widgets.Card("debugAddon")) {
            Widgets.SectionHeader(FontAwesomeIcon.WindowRestore, "Window inspector");
            DebugTools.Hint("Type a game window's name (for example SelectYesno) to see its state and values.");
            DebugTools.Input("Window name", ref addonName, 64);
            if (addonName.Length > 0) {
                var addon = DebugTools.Addon(addonName);
                if (addon != null) DrawAtkValues(addon);
            }
        }
    }

    /// <summary>A table of a window's AtkValues, which are what callbacks and most features read.</summary>
    internal static unsafe void DrawAtkValues(AtkUnitBase* addon) {
        DebugTools.Value("Values", addon->AtkValuesCount);
        DebugTools.Value("Position / scale", $"{addon->X}, {addon->Y} @ {addon->Scale:0.00}");
        using var table = DebugTools.Table("###atkValues", addon->AtkValuesCount, "#", "Type", "Value");
        if (!table) return;
        for (var i = 0; i < addon->AtkValuesCount; i++) {
            var v = addon->AtkValues[i];
            object? value = v.Type switch {
                AtkValueType.Int => v.Int,
                AtkValueType.UInt => v.UInt,
                AtkValueType.Bool => v.Byte != 0,
                AtkValueType.Float => v.Float,
                AtkValueType.String or AtkValueType.ConstString or AtkValueType.ManagedString => v.String.ToString(),
                _ => $"(0x{(nint)v.Pointer:X})",
            };
            DebugTools.Row(i, v.Type, value);
        }
    }

    #endregion

    #region Feature page

    private static string commandArgs = string.Empty;

    private static void DrawFeature(BaseFeature feature) {
        DrawState(feature);
        if (feature is CommandFeature command) DrawCommand(command);
        DrawTasks(feature);
        DrawHooks(feature);
        DrawConfig(feature);
        DrawIpc(feature);

        using (Widgets.Card($"debugTools{feature.Key}")) {
            Widgets.SectionHeader(FontAwesomeIcon.Tools, "Feature tools");
            if (!feature.Enabled)
                DebugTools.Warning("The feature is off. These tools still work, but nothing it subscribes to (frame updates, chat, windows) is running.");
            if (feature.HasDebugTools) {
                using (ImRaii.PushId(feature.Key))
                    feature.DrawDebug();
            }
            else {
                DebugTools.Hint("This feature has no tools of its own.");
            }
        }
    }

    private static void DrawState(BaseFeature feature) {
        using var card = Widgets.Card($"debugState{feature.Key}");
        ImGui.AlignTextToFramePadding();
        using (Fonts.Title.Push())
            ImGui.TextUnformatted(feature.Name);
        ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + Theme.Px(4f));
        Widgets.Badge(StateText(feature), StateColour(feature));
        ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
        Widgets.Badge(TypeLabel(feature.FeatureType), Theme.Info);

        DebugTools.Hint(feature.Description);
        if (feature.FeatureDisabled)
            DebugTools.Warning($"Unavailable: {(string.IsNullOrWhiteSpace(feature.DisabledReason) ? "no reason given" : feature.DisabledReason)}");

        DebugTools.Value("Class", feature.GetType().FullName);
        DebugTools.Value("Key", feature.Key);
        DebugTools.Check("Ready (set up)", feature.Ready);
        DebugTools.Check("Saved as enabled", Config.EnabledFeatures.Contains(feature.GetType().Name));
        if (feature.DebugUsesAfkTimer)
            DebugTools.Value("Idle for (resets on movement or combat)", feature.DebugAfkElapsed);

        ImGui.Spacing();
        var unavailable = feature.FeatureDisabled;
        if (!feature.Enabled) {
            if (DebugTools.Button("Enable", !unavailable, "Turns the feature on without saving that choice."))
                Run(feature, "enable", feature.Enable);
        }
        else {
            if (DebugTools.Button("Disable", tooltip: "Turns the feature off without saving that choice."))
                Run(feature, "disable", feature.Disable);
            DebugTools.SameLine();
            if (DebugTools.Button("Restart", tooltip: "Off and on again: drops its queue and re-subscribes everything."))
                Run(feature, "restart", () => { feature.Disable(); feature.Enable(); });
        }
        if (feature.FeatureType != FeatureType.Commands) {
            DebugTools.SameLine();
            if (DebugTools.Button("Show settings page"))
                P.MainWindow.GoTo(PageFor(feature.FeatureType), feature.Name);
        }
    }

    private static OpenWindow PageFor(FeatureType type) => type switch {
        FeatureType.Actions => OpenWindow.Actions,
        FeatureType.UI => OpenWindow.UI,
        FeatureType.Targeting => OpenWindow.Targets,
        FeatureType.ChatFeature => OpenWindow.Chat,
        FeatureType.Commands => OpenWindow.Commands,
        _ => OpenWindow.Other,
    };

    private static void Run(BaseFeature feature, string what, System.Action action) {
        try {
            action();
        }
        catch (Exception ex) {
            Svc.Log.Error(ex, $"[Debug] Could not {what} {feature.Name}");
        }
    }

    private static void DrawCommand(CommandFeature command) {
        using var card = Widgets.Card($"debugCommand{command.Key}");
        Widgets.SectionHeader(FontAwesomeIcon.Terminal, "Command");
        foreach (var name in new[] { command.Command }.Concat(command.Alias))
            DebugTools.Check(name, Svc.Commands.Commands.ContainsKey(name), Svc.Commands.Commands.ContainsKey(name) ? "registered" : "not registered");
        if (command.Parameters.Count > 0)
            DebugTools.Value("Parameters", string.Join(" ", command.Parameters));

        DebugTools.Input("Arguments", ref commandArgs);
        if (DebugTools.Button($"Run {command.Command} {commandArgs}".TrimEnd(), !command.Disabled))
            Svc.Commands.ProcessCommand($"{command.Command} {commandArgs}".TrimEnd());
    }

    private static void DrawTasks(BaseFeature feature) {
        var tm = feature.DebugTaskManager;
        if (tm == null) return;
        using var card = Widgets.Card($"debugTasks{feature.Key}");
        Widgets.SectionHeader(FontAwesomeIcon.Stream, "Task queue");
        DebugTools.Check("Busy", tm.IsBusy, tm.IsBusy ? $"{tm.NumQueuedTasks} queued" : "idle");
        if (tm.CurrentTask != null) {
            DebugTools.Value("Running", tm.CurrentTask.Name ?? "(unnamed)");
            DebugTools.Value("Time left before it times out", $"{tm.RemainingTimeMS}ms");
        }
        if (tm.Tasks.Count > 0)
            DebugTools.Value("Next up", string.Join(" > ", tm.Tasks.Take(8).Select(x => x.Name ?? "(unnamed)")) + (tm.Tasks.Count > 8 ? " ..." : ""));

        var step = tm.StepMode;
        if (Widgets.ToggleSwitchLabeled("Step mode (run one task per click)###stepMode", ref step))
            tm.StepMode = step;
        if (DebugTools.Button("Step", step && tm.IsBusy)) tm.Step();
        DebugTools.SameLine();
        if (DebugTools.Button("Skip current", tm.CurrentTask != null)) tm.AbortCurrent();
        DebugTools.SameLine();
        if (DebugTools.Button("Abort all", tm.IsBusy)) tm.Abort();
    }

    private static void DrawHooks(BaseFeature feature) {
        var hooks = feature.GetType()
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(f => f.FieldType.Name.Contains("Hook"))
            .Select(f => (f.Name, Value: f.GetValue(feature)))
            .Concat(feature.GetType().GetProperties(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                // Only hook-typed properties are read, so no other getter runs (and loads or computes anything)
                .Where(p => p.GetIndexParameters().Length == 0 && p.PropertyType.Name.Contains("Hook"))
                .Select(p => (p.Name, Value: p.GetValue(feature))))
            .Where(x => x.Value != null)
            .DistinctBy(x => x.Value)
            .ToList();
        if (hooks.Count == 0) return;

        using var card = Widgets.Card($"debugHooks{feature.Key}");
        Widgets.SectionHeader(FontAwesomeIcon.Link, "Hooks");
        foreach (var (name, hook) in hooks) {
            var type = hook!.GetType();
            var enabled = type.GetProperty("IsEnabled")?.GetValue(hook) as bool?;
            var address = type.GetProperty("Address")?.GetValue(hook) as nint?;
            DebugTools.Check(name, enabled == true, $"{(enabled == true ? "enabled" : "disabled")}{(address is { } a ? $" at 0x{a:X}" : "")}");
        }
    }

    private static void DrawConfig(BaseFeature feature) {
        var config = feature.DebugConfig;
        if (config == null) return;

        using var card = Widgets.Card($"debugConfig{feature.Key}");
        Widgets.SectionHeader(FontAwesomeIcon.Cog, "Settings");
        DebugTools.Hint("Edits here apply straight away and are saved to disk.");

        var changed = false;
        foreach (var field in config.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public)) {
            using var id = ImRaii.PushId(field.Name);
            changed |= DrawField(config, field);
        }
        if (changed) feature.DebugSaveConfig();

        ImGui.Spacing();
        if (DebugTools.Button("Save")) feature.DebugSaveConfig();
        DebugTools.SameLine();
        if (DebugTools.Button("Reload from disk", tooltip: "Throws away anything not yet saved.")) feature.DebugReloadConfig();
        DebugTools.SameLine();
        if (DebugTools.Button("Reset to defaults", ImGui.GetIO().KeyCtrl, "Hold Ctrl to reset. Saved straight away.")) {
            if (feature.DebugResetConfig()) feature.DebugSaveConfig();
        }
        DebugTools.SameLine();
        if (DebugTools.Button("Copy as JSON")) ImGui.SetClipboardText(JsonConvert.SerializeObject(config, Formatting.Indented));
        DebugTools.SameLine();
        var path = feature.DebugConfigPath;
        if (DebugTools.Button("Open folder", Directory.Exists(Path.GetDirectoryName(path))))
            Process.Start(new ProcessStartInfo { FileName = Path.GetDirectoryName(path)!, UseShellExecute = true });
        DebugTools.Value("File", File.Exists(path) ? path : $"{path} (not written yet)");
    }

    private static bool ipcByInternalName;
    private static int ipcPauseMs = 5000;

    /// <summary>Calls Pandora's IPC on this feature through the same gates another plugin would use.</summary>
    private static void DrawIpc(BaseFeature feature) {
        if (feature.FeatureType == FeatureType.Commands) return;

        using var card = Widgets.Card($"debugIpc{feature.Key}");
        Widgets.SectionHeader(FontAwesomeIcon.ExchangeAlt, "IPC");
        DebugTools.Hint("Calls go through Pandora's IPC as another plugin's would. Nothing changed here is saved.");

        DebugTools.Toggle("Use the Internal endpoints", ref ipcByInternalName);
        var suffix = ipcByInternalName ? "Internal" : "";
        var featureArg = ipcByInternalName ? feature.GetType().Name : feature.Name;
        DebugTools.Value("Feature argument", featureArg);
        var gates = Svc.PluginInterface;
        DebugTools.Value($"Listed by GetFeatures{suffix}", TryIpc(() => gates.GetIpcSubscriber<List<string>>($"PandorasBox.GetFeatures{suffix}").InvokeFunc().Contains(featureArg)));
        DebugTools.Value($"GetConfigs{suffix}", TryIpc(() => gates.GetIpcSubscriber<string, List<string>?>($"PandorasBox.GetConfigs{suffix}").InvokeFunc(featureArg)));

        DebugTools.Group("Feature");
        DebugTools.Value($"GetFeatureEnabled{suffix}", TryIpc(() => gates.GetIpcSubscriber<string, bool?>($"PandorasBox.GetFeatureEnabled{suffix}").InvokeFunc(featureArg)));
        if (DebugTools.Button("Enable"))
            TryIpc(() => gates.GetIpcSubscriber<string, bool, object>($"PandorasBox.SetFeatureEnabled{suffix}").InvokeAction(featureArg, true));
        DebugTools.SameLine();
        if (DebugTools.Button("Disable"))
            TryIpc(() => gates.GetIpcSubscriber<string, bool, object>($"PandorasBox.SetFeatureEnabled{suffix}").InvokeAction(featureArg, false));
        DebugTools.InputInt("Pause for (ms)", ref ipcPauseMs);
        DebugTools.SameLine();
        if (DebugTools.Button("Pause", feature.Enabled && ipcPauseMs > 0, "Only pauses a feature that is on."))
            TryIpc(() => gates.GetIpcSubscriber<string, int, object>($"PandorasBox.PauseFeature{suffix}").InvokeAction(featureArg, ipcPauseMs));

        var config = feature.DebugConfig;
        if (config == null) return;

        DebugTools.Group("Settings (on/off only)");
        var toggles = config.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public).Where(f => f.FieldType == typeof(bool)).ToList();
        if (toggles.Count == 0) {
            DebugTools.Hint("This feature has no on/off settings for IPC to change.");
            return;
        }

        var ipcChanges = PandoraIPC.DebugIpcChanges(config).ToDictionary(x => x.Name);
        using (var table = DebugTools.Table("###ipcConfig", toggles.Count, "Setting", $"GetConfigEnabled{suffix}", "Will be saved as", "Set over IPC")) {
            if (table) {
                foreach (var field in toggles) {
                    DebugTools.BeginRow();
                    DebugTools.Cell(field.Name);
                    DebugTools.Cell(TryIpc(() => gates.GetIpcSubscriber<string, string, bool?>($"PandorasBox.GetConfigEnabled{suffix}").InvokeFunc(featureArg, field.Name)));
                    DebugTools.Cell(ipcChanges.TryGetValue(field.Name, out var change) ? $"{DebugTools.Format(change.SavedValue)} (IPC set {DebugTools.Format(change.IpcValue)})" : field.GetValue(config));
                    DebugTools.Cell();
                    if (DebugTools.SmallButton("On", field.Name))
                        TryIpc(() => gates.GetIpcSubscriber<string, string, bool, object>($"PandorasBox.SetConfigEnabled{suffix}").InvokeAction(featureArg, field.Name, true));
                    ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
                    if (DebugTools.SmallButton("Off", field.Name))
                        TryIpc(() => gates.GetIpcSubscriber<string, string, bool, object>($"PandorasBox.SetConfigEnabled{suffix}").InvokeAction(featureArg, field.Name, false));
                }
            }
        }

        if (DebugTools.Button("Undo IPC changes", ipcChanges.Count > 0, "Puts the settings IPC changed back to the saved values."))
            PandoraIPC.DebugRevertIpcChanges(config);
        DebugTools.SameLine();
        if (DebugTools.Button("Save now", tooltip: "Saves as the settings UI would. IPC changes should not reach the file."))
            feature.DebugSaveConfig();
    }

    private static object? TryIpc(Func<object?> call) {
        try {
            return call();
        }
        catch (Exception ex) {
            Svc.Log.Error(ex, "[Debug] IPC call failed");
            return $"failed: {ex.Message}";
        }
    }

    private static void TryIpc(System.Action call) => TryIpc(() => { call(); return null; });

    /// <summary>One settings field, editable when it is a simple value. True when it was changed.</summary>
    private static bool DrawField(object config, FieldInfo field) {
        var value = field.GetValue(config);
        var label = field.Name;
        switch (value) {
            case bool b: {
                if (!Widgets.ToggleSwitchLabeled($"{label}###{label}", ref b)) return false;
                field.SetValue(config, b);
                return true;
            }
            case int i: {
                if (!DebugTools.InputInt(label, ref i)) return false;
                field.SetValue(config, i);
                return true;
            }
            case uint u: {
                var i = (int)u;
                if (!DebugTools.InputInt(label, ref i)) return false;
                field.SetValue(config, (uint)Math.Max(0, i));
                return true;
            }
            case float f: {
                if (!DebugTools.InputFloat(label, ref f)) return false;
                field.SetValue(config, f);
                return true;
            }
            case string s: {
                if (!DebugTools.Input(label, ref s)) return false;
                field.SetValue(config, s);
                return true;
            }
            case Enum e: {
                var names = Enum.GetNames(e.GetType());
                var index = Array.IndexOf(names, e.ToString());
                DebugTools.Label(label);
                ImGui.SetNextItemWidth(Theme.Px(220f));
                if (!ImGui.Combo($"###{label}", ref index, names, names.Length)) return false;
                field.SetValue(config, Enum.Parse(e.GetType(), names[index]));
                return true;
            }
            case IEnumerable items and not string: {
                var count = items.Cast<object?>().Count();
                DebugTools.Value(label, $"{count} item{(count == 1 ? "" : "s")}: {DebugTools.Format(items)}");
                return false;
            }
            default:
                DebugTools.Value(label, value);
                return false;
        }
    }

    #endregion
}
