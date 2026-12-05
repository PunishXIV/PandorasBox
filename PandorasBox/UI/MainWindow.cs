using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.ImGuiMethods;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using PandorasBox.Helpers;
using PandorasBox.Features;
using PandorasBox.Features.ChatFeature;
using PandorasBox.Features.UI;
using PandorasBox.FeaturesSetup;
using PandorasBox.IPC;
using PunishLib.ImGuiMethods;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using ThreadLoadImageHandler = ECommons.ImGuiMethods.ThreadLoadImageHandler;

namespace PandorasBox.UI;

internal class MainWindow : Window {
    public OpenWindow OpenWindow { get; private set; } = OpenWindow.Actions;

    /// <summary>Jumps to a tab, optionally filling the search box (clearing the Enabled-only filter).</summary>
    public void GoTo(OpenWindow tab, string search = "") {
        OpenWindow = tab;
        searchString = search;
        enabledOnly = false;
    }

    public MainWindow() : base($"{P.Name} {P.GetType().Assembly.GetName().Version}###PandorasBox") {
        SizeConstraints = new WindowSizeConstraints {
            MinimumSize = new Vector2(375, 330),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue)
        };
        Flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        RespectCloseHotkey = false;

#if DEBUG
        IsOpen = true;
#endif
    }

    public static void Dispose() {
        AccentLogo.Dispose();

    }

    private Theme.Scope? themeScope;

    public override void PreDraw() {
        if (themeScope == null)
            themeScope = Theme.Apply();
        base.PreDraw();
    }

    public override void PostDraw() {
        themeScope?.Dispose();
        themeScope = null;
        base.PostDraw();
    }

    private static void DrawAccentSwatches() {
        var size = Theme.Px(14f);
        var gap = Theme.Px(Theme.Space.Xs);
        var total = Theme.AccentPresets.Length * size + (Theme.AccentPresets.Length - 1) * gap;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (ImGui.GetContentRegionAvail().X - total) / 2f));
        var dl = ImGui.GetWindowDrawList();
        for (var i = 0; i < Theme.AccentPresets.Length; i++) {
            var colour = Theme.AccentPresets[i];
            var pos = ImGui.GetCursorScreenPos();
            if (ImGui.InvisibleButton($"###accent{i}", new Vector2(size, size))) {
                Config.AccentColor = colour;
                Config.Save();
            }
            var selected = Config.AccentColor == colour;
            var c = ImGui.IsItemHovered() ? Vector4.Lerp(colour, Vector4.One, 0.17f) : colour;
            dl.AddCircleFilled(pos + new Vector2(size / 2f), size / 2f, Theme.U32(c));
            if (selected)
                dl.AddCircle(pos + new Vector2(size / 2f), size / 2f + Theme.Px(2f), Theme.U32(Theme.Text), 0, Theme.Px(1.5f));
            if (i < Theme.AccentPresets.Length - 1) ImGui.SameLine(0, gap);
        }
        ImGui.Spacing();
    }

    private string searchString = string.Empty;
    private static FontAwesomeIcon IconFor(OpenWindow tab) => tab switch {
        OpenWindow.Actions => FontAwesomeIcon.Bolt,
        OpenWindow.UI => FontAwesomeIcon.WindowMaximize,
        OpenWindow.Targets => FontAwesomeIcon.Crosshairs,
        OpenWindow.Chat => FontAwesomeIcon.Comments,
        OpenWindow.Other => FontAwesomeIcon.Cubes,
        OpenWindow.Commands => FontAwesomeIcon.Terminal,
        OpenWindow.About => FontAwesomeIcon.InfoCircle,
        OpenWindow.Debug => FontAwesomeIcon.Bug,
        _ => FontAwesomeIcon.Circle,
    };

    private static readonly Dictionary<string, bool> OsChordWasDown = [];

    /// <summary>
    ///     Ctrl+K opens the palette, Ctrl+F focuses the search box. Each is read through ImGui and
    ///     through the operating system's key state: Ctrl+K and Ctrl+F are common game keybinds,
    ///     and the game (or another plugin) can claim them before ImGui sees them.
    /// </summary>
    private static void HandleShortcuts() {
        var io = ImGui.GetIO();

        // Read the OS state every frame: the edge detection needs that, whether or not we act on it
        var osPalette = OsChordPressed("palette", 0x4B);
        var osCtrlF = OsChordPressed("ctrl+f", 0x46);

        var focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        var hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.RootAndChildWindows);
        if (!focused && !hovered) return;

        // Ctrl+K works even while typing in a field (Ctrl+key isn't typing)
        if ((io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.K, false)) || osPalette) {
            CommandPalette.Open();
            return;
        }

        if (io.WantTextInput) return;

        if ((io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.F, false)) || osCtrlF)
            Widgets.RequestSearchFocus();
    }

    /// <summary>
    ///     True on the frame Ctrl+<paramref name="virtualKey"/> goes down (with no Alt or Shift),
    ///     according to the operating system, and only while the game is the foreground window.
    /// </summary>
    private static bool OsChordPressed(string name, int virtualKey) {
        const int vkShift = 0x10, vkControl = 0x11, vkMenu = 0x12;

        var down = ECommons.Interop.WindowFunctions.ApplicationIsActivated()
            && ECommons.GenericHelpers.IsKeyPressed(virtualKey)
            && ECommons.GenericHelpers.IsKeyPressed(vkControl)
            && !ECommons.GenericHelpers.IsKeyPressed(vkMenu)
            && !ECommons.GenericHelpers.IsKeyPressed(vkShift);

        OsChordWasDown.TryGetValue(name, out var wasDown);
        OsChordWasDown[name] = down;
        return down && !wasDown;
    }

    private bool enabledOnly;
    private bool newOnly;
    private const string NewChipLabel = "New & updated";
    private bool hornybonk;

    private bool Matches(BaseFeature feature) =>
        feature.Description.Contains(searchString, StringComparison.CurrentCultureIgnoreCase) ||
        feature.Name.Contains(searchString, StringComparison.CurrentCultureIgnoreCase);

    private BaseFeature[] Filter(IEnumerable<BaseFeature> features) {
        // The chip goes away with the last new or updated feature, so its filter has to go with it.
        if (!NewFeatures.Any) newOnly = false;

        if (enabledOnly) features = features.Where(x => x.Enabled);
        if (newOnly) features = features.Where(NewFeatures.IsNewOrUpdated);
        return [.. features];
    }

    /// <summary>Search box with a hint, plus an "Enabled only" filter chip.</summary>
    private void DrawTopBar(bool showEnabledChip = true) {
        var gap = Theme.Px(Theme.Space.Sm);
        var showNewChip = showEnabledChip && NewFeatures.Any;
        var chipWidth = showEnabledChip ? ImGui.CalcTextSize("Enabled only").X + Theme.Px(Theme.Space.Md) * 2f : 0f;
        if (showNewChip) chipWidth += ImGui.CalcTextSize(NewChipLabel).X + Theme.Px(Theme.Space.Md) * 2f + gap;
        var width = MathF.Max(Theme.Px(80f), ImGui.GetContentRegionAvail().X - chipWidth - gap - ImGui.GetStyle().ScrollbarSize);

        if (Widgets.SearchBox("###FeatureSearch", "Search features... (Ctrl+F)", ref searchString, width, 500)) {
            if (searchString.Equals("ERP", StringComparison.CurrentCultureIgnoreCase) && !hornybonk) {
                hornybonk = true;
                Util.OpenLink("https://www.youtube.com/watch?v=oO-gc3Lh-oI");
            }
            else {
                hornybonk = false;
            }
        }
        if (showEnabledChip) {
            ImGui.SameLine(0, gap);
            if (Widgets.Chip("###EnabledOnly", "Enabled only", enabledOnly))
                enabledOnly = !enabledOnly;
        }
        if (showNewChip) {
            ImGui.SameLine(0, gap);
            if (Widgets.Chip("###NewOnly", NewChipLabel, newOnly))
                newOnly = !newOnly;
        }

        ImGui.Spacing();
    }

    public override void Draw() {
        // Accent gradient line along the bottom edge of the title bar
        {
            var winPos = ImGui.GetWindowPos();
            var winSize = ImGui.GetWindowSize();
            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(winPos, winPos + winSize, false);
            var y = winPos.Y + ImGui.GetFrameHeight();
            var from = Theme.U32(Theme.AccentFrom);
            var to = Theme.U32(Theme.AccentTo);
            draw.AddRectFilledMultiColor(new Vector2(winPos.X, y), new Vector2(winPos.X + winSize.X, y + Theme.Px(2f)), from, to, to, from);
            draw.PopClipRect();
        }

        HandleShortcuts();

        var region = ImGui.GetContentRegionAvail();
        var itemSpacing = ImGui.GetStyle().ItemSpacing;

        var topLeftSideHeight = region.Y;

        if (ImGui.BeginTable("$PandorasBoxTableContainer", 2, ImGuiTableFlags.Resizable)) {
            try {
                ImGui.TableSetupColumn($"###LeftColumn", ImGuiTableColumnFlags.WidthFixed, ImGui.GetWindowWidth() / 2);
                ImGui.TableNextColumn();

                var regionSize = ImGui.GetContentRegionAvail();
                ImGui.PushStyleVar(ImGuiStyleVar.SelectableTextAlign, new Vector2(0.5f, 0.5f));
                if (ImGui.BeginChild($"###PandoraLeft", regionSize with { Y = topLeftSideHeight }, false, ImGuiWindowFlags.NoDecoration)) {
                    var imagePath = Path.Combine(Svc.PluginInterface.AssemblyLocation.DirectoryName!, "pandora.png");

                    if (ThreadLoadImageHandler.TryGetTextureWrap(imagePath, out var logo)) {
                        ImGuiEx.LineCentered("###Logo", () => { ImGui.Image(AccentLogo.Get(logo).Handle, new(125f.Scale(), 125f.Scale())); });

                    }

                    ImGui.Spacing();
                    Theme.GradientDivider();

                    foreach (var window in Enum.GetValues(typeof(OpenWindow))) {
                        if ((OpenWindow)window == OpenWindow.None) continue;

#if !DEBUG
                        if ((OpenWindow)window == OpenWindow.Debug) continue;
#endif

                        if (Widgets.NavItem($"###nav{window}", IconFor((OpenWindow)window), $"{window}", OpenWindow == (OpenWindow)window, ImGui.GetContentRegionAvail().X)) {
                            OpenWindow = (OpenWindow)window;
                        }
                    }

                    Widgets.DrawNavIndicator();

                    ImGui.Spacing();
                    DrawAccentSwatches();
                }
                ImGui.EndChild();
                ImGui.PopStyleVar();
                ImGui.TableNextColumn();
                if (ImGui.BeginChild($"###PandoraRight", Vector2.Zero, false, ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoCollapse)) {
                    var hasFeatures = OpenWindow is not (OpenWindow.About or OpenWindow.Debug or OpenWindow.None);
                    if (hasFeatures)
                        DrawTopBar(showEnabledChip: OpenWindow != OpenWindow.Commands);

                    var searching = searchString.Length > 0 && OpenWindow != OpenWindow.Commands;
                    if (searching) {
                        DrawFeatures(Filter(P.Features.Where(x => x.FeatureType != FeatureType.Commands && Matches(x))));
                    }
                    else {
                        switch (OpenWindow) {
                            case OpenWindow.Actions:
                                DrawFeatures(Filter(P.Features.Where(x => x.FeatureType == FeatureType.Actions)));
                                break;
                            case OpenWindow.UI:
                                DrawFeatures(Filter(P.Features.Where(x => x.FeatureType == FeatureType.UI)));
                                break;
                            case OpenWindow.Other:
                                DrawFeatures(Filter(P.Features.Where(x => x.FeatureType == FeatureType.Other)));
                                break;
                            case OpenWindow.Targets:
                                DrawFeatures(Filter(P.Features.Where(x => x.FeatureType == FeatureType.Targeting)));
                                break;
                            case OpenWindow.Chat:
                                DrawFeatures(Filter(P.Features.Where(x => x.FeatureType == FeatureType.ChatFeature)));
                                break;
                            case OpenWindow.Commands:
                                DrawCommands([.. P.Features.Where(x => x.FeatureType == FeatureType.Commands)]);
                                break;
                            case OpenWindow.About:
                                ImGuiEx.LineCentered("featureHeaderAbout", () => ImGui.Text("About"));
                                Theme.GradientDivider();
                                // The About content is drawn by a library component, so it can't be
                                // restyled directly; a card gives it the same surface as the rest.
                                // No side padding: PunishLib centres its lines from the window's left
                                // edge, ignoring padding, so any would put them off centre. The top
                                // and bottom space is added by hand instead.
                                using (Widgets.Card("about", 0f)) {
                                    ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Lg)));
                                    AboutTab.Draw("Pandora's Box");
                                    ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Lg)));
                                }
                                break;
                            case OpenWindow.Debug:
                                ImGuiEx.LineCentered("featureHeaderDebug", () => ImGui.Text("Debug"));
                                Theme.GradientDivider();
                                DebugTabDraw();
                                break;
                        }
                    }
                }
                ImGui.EndChild();
            }
            catch (Exception ex) {
                ex.Log();
                ImGui.EndTable();
            }
            ImGui.EndTable();
        }

        Widgets.ClearSearchFocusRequest();
        CommandPalette.Draw(this, ImGui.GetWindowPos(), ImGui.GetWindowSize());
    }

    private unsafe void DebugTabDraw() {
        try {
            AgentContentsMvp* agent = (AgentContentsMvp*)UIModule.Instance()->GetAgentModule()->GetAgentByInternalId(AgentId.ContentsMvp);
            if (agent == null) {
                ImGui.Text("AgentContentsMvp is null");
                return;
            }

            ImGui.Text($"{agent->CandidateCount} candidates found");

            if (agent->Candidates == null) {
                ImGui.Text("Candidates is null");
                return;
            }

            for (var i = 0; i < agent->CandidateCount; i++) {
                var com = agent->Candidates[i];
                ImGui.Text($"ID: {com.ContentId} | Name: {com.Name.ToString()} | Job: {(Job)com.ClassJobId} | InParty: {com.IsInParty} | Selectable: {com.IsSelectable}");
            }
        }
        catch (Exception ex) {
            ImGui.Text($"Error: {ex}");
        }
    }

    private void DrawCommands(BaseFeature[] features) {
        if (features == null || features.Length == 0) return;
        ImGuiEx.LineCentered($"featureHeader{features.First().FeatureType}", () => ImGui.Text($"{features.First().FeatureType}"));
        Theme.GradientDivider();

        var query = searchString;
        var shown = 0;
        foreach (var feature in features.Cast<CommandFeature>()) {
            if (feature.Disabled) continue;
            if (query.Length > 0 && !(feature.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || feature.Command.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || feature.Description.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || feature.Alias.Any(a => a.Contains(query, StringComparison.CurrentCultureIgnoreCase))))
                continue;
            shown++;

            using var card = Widgets.Card($"cmd{feature.Key}");
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(feature.Name);
            ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
            Widgets.Badge(feature.Command);
            // Click the command badge area to copy it
            if (ImGui.IsItemHovered()) {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                ImGui.SetTooltip("Click to copy");
                if (ImGui.IsItemClicked()) ImGui.SetClipboardText(feature.Command);
            }

            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
            ImGui.TextWrapped($"{feature.Description}");
            ImGui.PopStyleColor();

            if (feature.Parameters.Count > 0) {
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextFaint);
                ImGui.TextUnformatted("Parameters");
                ImGui.PopStyleColor();
                foreach (var parameter in feature.Parameters) {
                    ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
                    Widgets.Badge(parameter, Theme.Info);
                }
            }

            if (feature.Alias.Length > 0) {
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextFaint);
                ImGui.TextWrapped($"Aliases: {string.Join(", ", feature.Alias)}");
                ImGui.PopStyleColor();
            }
        }

        if (shown == 0) {
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
            ImGui.TextWrapped("No commands match your search.");
            ImGui.PopStyleColor();
        }
    }

    private readonly HashSet<string> collapsedCards = [];

    private void DrawFeatures(IEnumerable<BaseFeature> features) {
        var list = features as BaseFeature[] ?? [.. features];
        if (list.Length == 0) {
            ImGui.Spacing();
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
            ImGui.TextWrapped(searchString.Length > 0 || enabledOnly ? "No features match your filters." : "Nothing here yet.");
            ImGui.PopStyleColor();
            return;
        }

        var searching = searchString.Length > 0;
        ImGuiEx.LineCentered($"featureHeader{list[0].FeatureType}", () => ImGui.Text(searching ? "Search Results" : $"{list[0].FeatureType}"));
        Theme.GradientDivider();

        foreach (var feature in list) {
            using var card = Widgets.Card(feature.Key);
            var disabled = feature.FeatureDisabled || feature.GetType() == typeof(AutoTPCoords) && !TeleporterIPC.IsEnabled();
            var rowStart = ImGui.GetCursorPosX();
            var rowRight = rowStart + ImGui.GetContentRegionAvail().X;

            // Header row: toggle, name, then badges and a chevron aligned right
            using (ImRaii.Disabled(disabled)) {
                var enabled = feature.Enabled;
                if (Widgets.ToggleSwitch($"###{feature.Name}", ref enabled)) {
                    if (enabled) {
                        try {
                            feature.Enable();
                            if (feature.Enabled) {
                                Config.EnabledFeatures.Add(feature.GetType().Name);
                                Widgets.FlashCard(feature.Key);
                                NewFeatures.MarkSeen(feature);
                            }
                        }
                        catch (Exception ex) {
                            Svc.Log.Error(ex, $"Failed to enabled {feature.Name}");
                        }
                    }
                    else {
                        try {
                            feature.Disable();
                            Config.EnabledFeatures.RemoveAll(x => x == feature.GetType().Name);
                        }
                        catch (Exception ex) {
                            Svc.Log.Error(ex, $"Failed to enabled {feature.Name}");
                        }
                    }
                    Config.Save();
                }
            }

            ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
            var rowY = ImGui.GetCursorPosY();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(feature.LocalizedName);

            var isNew = NewFeatures.IsNew(feature);
            if (isNew || NewFeatures.IsUpdated(feature)) {
                ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
                ImGui.SetCursorPosY(rowY + (ImGui.GetFrameHeight() - ImGui.GetTextLineHeight() - Theme.Px(4f)) / 2f);
                if (isNew)
                    Widgets.Badge("New");
                else
                    Widgets.Badge("Updated", Theme.Info);
                if (ImGui.IsItemHovered()) {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    ImGui.SetTooltip(isNew ? "Added since you last updated. Click to dismiss." : "Has new settings since you last updated. Click to dismiss.");
                    if (ImGui.IsItemClicked()) {
                        if (isNew) NewFeatures.MarkSeen(feature); else NewFeatures.MarkOptionsSeen(feature);
                    }
                }

                // Puts the row back on its own line height, so what follows lines up as it would
                // without the badge.
                ImGui.SameLine(0, 0);
                ImGui.SetCursorPosY(rowY);
                ImGui.Dummy(new Vector2(0, ImGui.GetFrameHeight()));
            }

            var status = feature.FeatureDisabled ? ("Unavailable", Theme.Danger)
                : feature.Enabled ? ("Enabled", Theme.Success)
                : ("Disabled", Theme.TextMuted);
            var gap = Theme.Px(Theme.Space.Xs);
            var showCategory = searching;
            var showChevron = feature.Enabled && feature.HasConfigUI && !disabled;

            var badgesWidth = Widgets.BadgeWidth(status.Item1)
                + (showCategory ? Widgets.BadgeWidth(feature.FeatureType.ToString()) + gap : 0f)
                + (showChevron ? ImGui.GetFrameHeight() + gap : 0f);
            ImGui.SameLine(MathF.Max(ImGui.GetCursorPosX(), rowRight - badgesWidth));
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (ImGui.GetFrameHeight() - ImGui.GetTextLineHeight() - Theme.Px(4f)) / 2f);
            if (showCategory) {
                Widgets.Badge(feature.FeatureType.ToString(), Theme.Info);
                ImGui.SameLine(0, gap);
            }
            Widgets.Badge(status.Item1, status.Item2);

            var open = !collapsedCards.Contains(feature.Key);
            if (showChevron) {
                ImGui.SameLine(0, gap);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() - (ImGui.GetFrameHeight() - ImGui.GetTextLineHeight() - Theme.Px(4f)) / 2f);
                if (Widgets.ChevronButton($"###chev{feature.Key}", ref open)) {
                    if (open) collapsedCards.Remove(feature.Key); else collapsedCards.Add(feature.Key);
                }
            }

            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
            ImGui.TextWrapped($"{feature.Description}");
            ImGui.PopStyleColor();

            if (feature.FeatureDisabled) {
                // A flat, red-tinted inset card, like conflicting combos in WrathCombo
                ImGui.Spacing();
                using (Widgets.Card($"disabled{feature.Key}", Theme.Space.Sm,
                           Theme.Danger with { W = 0.10f }, Theme.Danger with { W = 0.40f }, raised: false)) {
                    ImGui.PushStyleColor(ImGuiCol.Text, Theme.Danger);
                    ImGui.TextWrapped("Disabled");
                    ImGui.PopStyleColor();
                    ImGui.Indent();
                    ImGui.PushStyleColor(ImGuiCol.Text, Theme.Danger);
                    ImGui.TextWrapped(string.IsNullOrWhiteSpace(feature.DisabledReason) ? "No reason given." : feature.DisabledReason);
                    ImGui.PopStyleColor();
                    ImGui.Unindent();
                }
            }

            if (showChevron && open) {
                ImGui.Spacing();
                ImGui.Separator();
                ImGui.Spacing();
                ImGui.BeginGroup();
                feature.DrawConfigBody();
                ImGui.EndGroup();
            }

            Widgets.DrawToggleFlash(feature.Key);
        }
    }
}

public enum OpenWindow {
    None,
    Actions,
    UI,
    Targets,
    Chat,
    Other,
    Commands,
    About,
    Debug,
}
