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

    public override void PreDraw() {
        Theme.PushForWindow();
        base.PreDraw();
    }

    public override void PostDraw() {
        Theme.PopForWindow();
        base.PostDraw();
    }

    /// <summary>The sidebar pages in display order. Debug only shows in debug builds.</summary>
    private static IEnumerable<OpenWindow> NavEntries() {
        foreach (var window in Enum.GetValues<OpenWindow>()) {
            if (window == OpenWindow.None) continue;
#if !DEBUG
            if (window == OpenWindow.Debug) continue;
#endif
            yield return window;
        }
    }

    /// <summary>
    ///     A fixed width that fits the longest page name, so nothing is cut off and the column never
    ///     needs resizing.
    /// </summary>
    private static float SidebarWidth() {
        var longest = 0f;
        foreach (var window in NavEntries())
            longest = MathF.Max(longest, ImGui.CalcTextSize($"{window}").X);

        // panel padding + row padding + icon slot + gap + label + row padding + panel padding
        var width = Theme.Px(Theme.Space.Sm) * 2f + Theme.Px(Theme.Space.Md) * 2f + Theme.Px(22f) + Theme.Px(Theme.Space.Sm) + longest;
        return Math.Clamp(width, Theme.Px(170f), Theme.Px(300f));
    }

    /// <summary>The sidebar's own surface: a darker rounded panel with a border and a faint top highlight.</summary>
    private static void DrawSidebarPanel() {
        var min = ImGui.GetWindowPos();
        var max = min + ImGui.GetWindowSize();
        var rounding = Theme.Px(Theme.Radius.Lg);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(min, max, Theme.U32(Theme.Sidebar), rounding);

        // A soft wash of the accent behind the header. It fades in from nothing at the top edge and
        // back out below, so there is no hard line and nothing shows past the rounded corners.
        var washPeak = min.Y + MathF.Min(Theme.Px(56f), (max.Y - min.Y) / 3f);
        var washEnd = min.Y + MathF.Min(Theme.Px(170f), max.Y - min.Y);
        var washClear = Theme.U32(Theme.Accent with { W = 0f });
        var washFull = Theme.U32(Theme.Accent with { W = 0.08f });
        draw.AddRectFilledMultiColor(
            new Vector2(min.X + 1f, min.Y + 1f), new Vector2(max.X - 1f, washPeak),
            washClear, washClear, washFull, washFull);
        draw.AddRectFilledMultiColor(
            new Vector2(min.X + 1f, washPeak), new Vector2(max.X - 1f, washEnd),
            washFull, washFull, washClear, washClear);

        draw.AddRect(min, max, Theme.U32(Theme.Border), rounding, ImDrawFlags.None, 1f);
        Widgets.TopHighlight(draw, min, max, rounding);
    }

    private static bool logoHovered;

    /// <summary>The logo on a soft accent halo, with the plugin name and version beneath it.</summary>
    private static void DrawSidebarHeader() {
        var size = Theme.Row(92f) * Theme.RowScale; // shrinks faster than rows: it is only decoration
        var avail = ImGui.GetContentRegionAvail().X;
        // Room above the logo for the halo, which would otherwise be clipped by the top of the panel
        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xl)));
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail - size) / 2f));

        var pos = ImGui.GetCursorScreenPos();
        var centre = pos + new Vector2(size / 2f);
        var glow = Anim.Ease(ImGui.GetID("###PandoraLogoGlow"), logoHovered ? 1f : 0f, 10f);

        // Halo: two offset stacks of translucent discs, one per gradient end, growing on hover
        var draw = ImGui.GetWindowDrawList();
        const int layers = 10;
        var offset = size * 0.10f;
        // Never let a disc reach the panel's edges: a clipped halo shows as a hard line
        var room = MathF.Min(centre.Y - offset - ImGui.GetWindowPos().Y, MathF.Min(centre.X - offset - ImGui.GetWindowPos().X, ImGui.GetWindowPos().X + ImGui.GetWindowSize().X - centre.X - offset)) - Theme.Px(2f);
        var baseRadius = size * 0.18f;
        var reach = MathF.Max(0f, MathF.Min(size * (0.34f + 0.08f * glow), room - baseRadius));
        for (var i = layers; i >= 1; i--) {
            var radius = reach * i / layers + baseRadius;
            var alpha = (0.022f + 0.014f * glow) * (1f - (i - 1f) / layers * 0.5f);
            draw.AddCircleFilled(centre + new Vector2(-offset, -offset), radius, Theme.U32(Theme.AccentFrom with { W = alpha }), 48);
            draw.AddCircleFilled(centre + new Vector2(offset, offset), radius, Theme.U32(Theme.AccentTo with { W = alpha }), 48);
        }

        var imagePath = Path.Combine(Svc.PluginInterface.AssemblyLocation.DirectoryName!, "pandora.png");
        if (ThreadLoadImageHandler.TryGetTextureWrap(imagePath, out var logo)) {
            ImGui.Image(AccentLogo.Get(logo).Handle, new Vector2(size));
            logoHovered = ImGui.IsItemHovered();
        }
        else {
            ImGui.Dummy(new Vector2(size));
            logoHovered = false;
        }

        // Name, then the version as a badge, both centred
        const string name = "Pandora's Box";
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail - ImGui.CalcTextSize(name).X) / 2f));
        ImGui.TextUnformatted(name);

        var version = $"v{P.GetType().Assembly.GetName().Version}";
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail - Widgets.BadgeWidth(version)) / 2f));
        Widgets.Badge(version);
        ImGui.Dummy(new Vector2(0, Theme.Px(Theme.Space.Xs)));
    }

    /// <summary>
    ///     A row of preset accent colours; clicking one recolours the whole theme. A light/dark toggle
    ///     and the UI spacing button end the row.
    /// </summary>
    private static void DrawAccentSwatches() {
        var size = Theme.Px(14f);
        var gap = Theme.Px(Theme.Space.Xs);
        var modeGap = Theme.Px(Theme.Space.Sm);
        var total = Theme.AccentPresets.Length * size + (Theme.AccentPresets.Length - 1) * gap + (modeGap + size) * 2f;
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
            if (Widgets.HasNavFocus())
                Widgets.FocusRing(pos, pos + new Vector2(size), size / 2f);
            if (i < Theme.AccentPresets.Length - 1) ImGui.SameLine(0, gap);
        }

        ImGui.SameLine(0, modeGap);
        if (IconToggle("###themeMode", Config.LightMode ? FontAwesomeIcon.Moon : FontAwesomeIcon.Sun, size,
                Config.LightMode ? "Switch to the dark theme" : "Switch to the light theme")) {
            Config.LightMode = !Config.LightMode;
            Config.Save();
        }

        ImGui.SameLine(0, modeGap);
        if (IconToggle("###uiSpacing", FontAwesomeIcon.TextHeight, size, $"UI spacing: {Config.UiSpacing}"))
            ImGui.OpenPopup("###uiSpacingPopup");
        DrawSpacingPopup();

        ImGui.Spacing();
    }

    /// <summary>A small icon button in muted text colour that turns to full text colour on hover.</summary>
    private static bool IconToggle(string id, FontAwesomeIcon icon, float size, string tooltip) {
        var pos = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton(id, new Vector2(size, size));
        var hovered = ImGui.IsItemHovered();
        var focused = Widgets.HasNavFocus();
        if (hovered || focused)
            ImGui.SetTooltip(tooltip);
        if (hovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        var glyph = icon.ToIconString();
        using (ImRaii.PushFont(UiBuilder.IconFont)) {
            var fontSize = ImGui.GetFontSize() * 0.85f;
            var glyphSize = ImGui.CalcTextSize(glyph) * 0.85f;
            var colour = hovered || focused ? Theme.Text : Theme.TextMuted;
            ImGui.GetWindowDrawList().AddText(UiBuilder.IconFont, fontSize, pos + (new Vector2(size) - glyphSize) / 2f, Theme.U32(colour), glyph);
        }
        if (focused)
            Widgets.FocusRing(pos, pos + new Vector2(size), Theme.Px(Theme.Radius.Sm));
        return clicked;
    }

    private static void DrawSpacingPopup() {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.Px(Theme.Space.Md)));
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.Border);
        if (ImGui.BeginPopup("###uiSpacingPopup")) {
            Widgets.GroupLabel("UI spacing");
            foreach (var spacing in Enum.GetValues<UiSpacing>()) {
                if (Widgets.Chip($"###spacing{spacing}", $"{spacing}", Config.UiSpacing == spacing)) {
                    Config.UiSpacing = spacing;
                    Config.Save();
                }
                ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));
            }
            ImGui.NewLine();
            ImGui.PushStyleColor(ImGuiCol.Text, Theme.TextMuted);
            ImGui.TextUnformatted("How tightly the window is laid out. Compact and Dense\nshrink gaps, padding and rows to fit more on screen.");
            ImGui.PopStyleColor();
            ImGui.EndPopup();
        }
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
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
        Theme.TitleBarAccent();

        HandleShortcuts();

        var region = ImGui.GetContentRegionAvail();
        var topLeftSideHeight = region.Y;

        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(Theme.Px(5f), 0));
        if (ImGui.BeginTable("$PandorasBoxTableContainer", 2, ImGuiTableFlags.NoSavedSettings)) {
            try {
                ImGui.TableSetupColumn("###LeftColumn", ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoResize, SidebarWidth());
                ImGui.TableSetupColumn("###RightColumn", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableNextColumn();

                var regionSize = ImGui.GetContentRegionAvail();
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.Px(Theme.Space.Sm)));
                if (ImGui.BeginChild("###PandoraLeft", regionSize with { Y = topLeftSideHeight }, false,
                        ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.AlwaysUseWindowPadding)) {
                    DrawSidebarPanel();
                    DrawSidebarHeader();
                    Theme.GradientDivider();

                    // The nav list scrolls on its own, so the accent swatches stay pinned to the bottom
                    var footerHeight = Theme.Px(14f) + ImGui.GetStyle().ItemSpacing.Y * 4f + Theme.Px(1f);
                    using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero))
                    using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(0, Theme.Px(2f))))
                    using (var navChild = ImRaii.Child("###PandoraNav", new Vector2(0, -footerHeight), false)) {
                        var navWidth = ImGui.GetContentRegionAvail().X;
                        foreach (var window in NavEntries()) {
                            if (Widgets.NavItem($"###nav{window}", IconFor(window), $"{window}", OpenWindow == window, navWidth))
                                OpenWindow = window;
                        }
                        Widgets.DrawNavIndicator();
                    }

                    // A hairline above the swatches, fading out towards both edges
                    {
                        var p = ImGui.GetCursorScreenPos();
                        var w = ImGui.GetContentRegionAvail().X;
                        var edge = Theme.U32(Theme.BorderStrong with { W = 0f });
                        var mid = Theme.U32(Theme.BorderStrong);
                        var dl = ImGui.GetWindowDrawList();
                        dl.AddRectFilledMultiColor(p, p + new Vector2(w / 2f, Theme.Px(1f)), edge, mid, mid, edge);
                        dl.AddRectFilledMultiColor(p + new Vector2(w / 2f, 0), p + new Vector2(w, Theme.Px(1f)), mid, edge, edge, mid);
                        ImGui.Dummy(new Vector2(w, Theme.Px(1f)));
                    }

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
                                Widgets.PageHeader(IconFor(OpenWindow.About), "About");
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
                                Widgets.PageHeader(IconFor(OpenWindow.Debug), "Debug");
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
        ImGui.PopStyleVar();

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
        Widgets.PageHeader(IconFor(OpenWindow.Commands), "Commands");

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
        if (searching)
            Widgets.PageHeader(FontAwesomeIcon.Search, "Search Results");
        else
            Widgets.PageHeader(IconFor(OpenWindow), $"{OpenWindow}");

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
