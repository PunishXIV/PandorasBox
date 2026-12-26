using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using PandorasBox.Features;
using PandorasBox.FeaturesSetup;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Strings = PandorasBox.Resources.General.GeneralStrings;

namespace PandorasBox.UI;

/// <summary>
///     A quick-jump palette (Ctrl+K): one search box across the tabs, features and commands,
///     where picking a result takes you straight to it. Arrow keys and Enter work too.
/// </summary>
internal static class CommandPalette {
    private const string PopupId = "##PandoraCommandPalette";

    private readonly record struct Result(string Label, string Tag, Action Go);

    private static bool _openRequested;
    private static bool _focusInput;
    private static string _query = string.Empty;
    private static string? _builtFor;
    private static List<Result> _results = [];
    private static int _selected;
    private static bool _scrollToSelected;

    public static void Open() => _openRequested = true;

    /// <summary>Draw the palette if it is open. Call every frame from inside the main window.</summary>
    public static void Draw(MainWindow window, Vector2 windowPos, Vector2 windowSize) {
        if (_openRequested) {
            _openRequested = false;
            _query = string.Empty;
            _builtFor = null;
            _selected = 0;
            _focusInput = true;
            ImGui.OpenPopup(PopupId);
        }

        var width = Math.Min(Theme.Px(520f), windowSize.X - Theme.Px(48f));
        ImGui.SetNextWindowPos(new Vector2(windowPos.X + windowSize.X / 2f, windowPos.Y + Theme.Px(90f)),
            ImGuiCond.Always, new Vector2(0.5f, 0f));
        ImGui.SetNextWindowSize(new Vector2(width, 0f));

        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Theme.Px(Theme.Radius.Lg));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.Px(Theme.Space.Md)));
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.BorderStrong);
        var open = ImGui.BeginPopup(PopupId,
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.AlwaysAutoResize);
        try {
            if (open) DrawContents(window);
        }
        finally {
            if (open) ImGui.EndPopup();
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(2);
        }
    }

    private static void DrawContents(MainWindow window) {
        Widgets.SearchBox("##paletteInput", Strings.CommandPalette_JumpToATabFeatureOrCommand, ref _query,
            ImGui.GetContentRegionAvail().X, maxLength: 60, focus: _focusInput);
        _focusInput = false;

        if (_builtFor != _query) {
            _builtFor = _query;
            _results = Search(window, _query.Trim());
            _selected = 0;
        }

        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));

        if (_results.Count == 0) {
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
            ImGui.TextUnformatted(Strings.CommandPalette_NothingFound);
            ImGui.PopStyleColor();
            return;
        }

        if (ImGui.IsKeyPressed(ImGuiKey.DownArrow)) {
            _selected = Math.Min(_results.Count - 1, _selected + 1);
            _scrollToSelected = true;
        }
        if (ImGui.IsKeyPressed(ImGuiKey.UpArrow)) {
            _selected = Math.Max(0, _selected - 1);
            _scrollToSelected = true;
        }

        Result? picked = null;
        if (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false))
            picked = _results[_selected];

        var rowHeight = Theme.LineRow(34f);
        var listHeight = Math.Min(_results.Count * rowHeight, Theme.Px(320f));
        using (var list = ImRaii.Child("##paletteResults", new Vector2(0, listHeight), false)) {
            if (list) {
                var draw = ImGui.GetWindowDrawList();
                for (var i = 0; i < _results.Count; i++) {
                    var pos = ImGui.GetCursorScreenPos();
                    var size = new Vector2(ImGui.GetContentRegionAvail().X, rowHeight);

                    if (ImGui.InvisibleButton($"##paletteRow{i}", size))
                        picked = _results[i];
                    if (ImGui.IsItemHovered() && ImGui.GetIO().MouseDelta != Vector2.Zero)
                        _selected = i;

                    if (i == _selected) {
                        draw.AddRectFilled(pos, pos + size, Theme.U32(Theme.AccentSoft), Theme.Px(Theme.Radius.Sm));
                        if (_scrollToSelected) {
                            ImGui.SetScrollHereY();
                            _scrollToSelected = false;
                        }
                    }

                    var textY = pos.Y + (rowHeight - ImGui.GetTextLineHeight()) / 2f;
                    draw.AddText(new Vector2(pos.X + Theme.Px(10f), textY), Theme.U32(Theme.Text), _results[i].Label);

                    var tag = _results[i].Tag;
                    var tagWidth = ImGui.CalcTextSize(tag).X;
                    draw.AddText(new Vector2(pos.X + size.X - tagWidth - Theme.Px(10f), textY),
                        Theme.U32(Theme.TextFaint), tag);
                }
            }
        }

        if (picked is { } result) {
            result.Go();
            ImGui.CloseCurrentPopup();
        }
    }

    private static OpenWindow TabFor(FeatureType type) => type switch {
        FeatureType.Actions => OpenWindow.Actions,
        FeatureType.UI => OpenWindow.UI,
        FeatureType.Targeting => OpenWindow.Targets,
        FeatureType.ChatFeature => OpenWindow.Chat,
        FeatureType.Commands => OpenWindow.Commands,
        _ => OpenWindow.Other,
    };

    private static List<Result> Search(MainWindow window, string query) {
        var results = new List<Result>();

        bool Matches(string text) => query.Length == 0 || text.Contains(query, StringComparison.OrdinalIgnoreCase);
        IEnumerable<T> Ranked<T>(IEnumerable<T> items, Func<T, string> text) => items
            .Where(x => Matches(text(x)))
            .OrderBy(x => text(x).StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 0 : 1);

        // Tabs are always offered, so an empty box lists them
        var tabs = Enum.GetValues<OpenWindow>().Where(t => t != OpenWindow.None
#if !DEBUG
            && t != OpenWindow.Debug
#endif
        );
        foreach (var tab in Ranked(tabs, DisplayNames.Of))
            results.Add(new Result(DisplayNames.Of(tab), Strings.CommandPalette_Tab, () => window.GoTo(tab)));

        if (query.Length < 2) return results;

        foreach (var feature in Ranked(P.Features.Where(x => x.FeatureType != FeatureType.Commands), f => f.Name).Take(8)) {
            var captured = feature;
            results.Add(new Result(feature.Name, string.Format(Strings.CommandPalette_Feature, DisplayNames.Of(feature.FeatureType)),
                () => window.GoTo(TabFor(captured.FeatureType), captured.Name)));
        }

        foreach (var cmd in Ranked(P.Features.OfType<CommandFeature>().Where(c => !c.Disabled), c => c.Name + " " + c.Command).Take(4)) {
            var captured = cmd;
            results.Add(new Result(cmd.Name, string.Format(Strings.CommandPalette_Command, cmd.Command),
                () => window.GoTo(OpenWindow.Commands, captured.Name)));
        }

        return results;
    }
}
