using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using ECommons;
using ECommons.DalamudServices;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using PandorasBox.Features;
using PandorasBox.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace PandorasBox.UI;

/// <summary>
///     Building blocks for the tools features draw on the Debug page (see <see cref="BaseFeature.DrawDebug"/>).
///     Every row says what it shows in words as well as colour, so nothing depends on colour alone.
/// </summary>
internal static class DebugTools {
    /// <summary>How far in the value column starts.</summary>
    private static float LabelWidth => Theme.Px(200f);

    /// <summary>A small accent heading with a hairline, to split a feature's tools into groups.</summary>
    public static void Group(string label) => Widgets.GroupLabel(label);

    /// <summary>Muted explanatory text.</summary>
    public static void Hint(string text) {
        using var _ = ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted);
        ImGui.TextWrapped(text);
    }

    /// <summary>Text in the warning colour, for things that will change game state or need care.</summary>
    public static void Warning(string text) {
        using var _ = ImRaii.PushColor(ImGuiCol.Text, Theme.Warning);
        ImGui.TextWrapped(text);
    }

    /// <summary>A muted label, leaving the cursor in the value column on the same row.</summary>
    public static void Label(string label) {
        ImGui.AlignTextToFramePadding();
        using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
            ImGui.TextUnformatted(label);
        var origin = ImGui.GetWindowPos().X - ImGui.GetScrollX();
        var start = ImGui.GetItemRectMin().X - origin;
        var end = ImGui.GetItemRectMax().X - origin;
        ImGui.SameLine(MathF.Max(start + LabelWidth, end + Theme.Px(Theme.Space.Sm)));
    }

    /// <summary>A label and its value on one row. Click the value to copy it.</summary>
    public static void Value(string label, object? value) {
        Label(label);
        var text = Format(value);
        // Wraps within the value column, so long lists stay readable
        ImGui.TextWrapped(text);
        if (ImGui.IsItemHovered()) {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SetTooltip("Click to copy");
            if (ImGui.IsItemClicked()) ImGui.SetClipboardText(text);
        }
    }

    /// <summary>Formats a value for display: null as "(none)", floats to two places, time spans in seconds.</summary>
    public static string Format(object? value) => value switch {
        null => "(none)",
        bool b => b ? "Yes" : "No",
        float f => f.ToString("0.##"),
        double d => d.ToString("0.##"),
        TimeSpan t => $"{t.TotalSeconds:0.0}s",
        DateTime dt => dt == DateTime.MinValue ? "never" : $"{dt:HH:mm:ss} ({(DateTime.Now - dt).TotalSeconds:0.0}s ago)",
        Vector3 v => $"{v.X:0.00}, {v.Y:0.00}, {v.Z:0.00}",
        string s when s.Length == 0 => "(empty)",
        System.Collections.IEnumerable e and not string => $"[{string.Join(", ", e.Cast<object?>().Select(Format))}]",
        _ => value.ToString() ?? "(none)",
    };

    /// <summary>
    ///     A pass/fail row: a tick or a cross (in green or red), the label, and an optional detail in muted
    ///     text. Returns <paramref name="ok"/> so a run of checks can be chained.
    /// </summary>
    public static bool Check(string label, bool ok, string? detail = null) {
        var glyph = (ok ? FontAwesomeIcon.Check : FontAwesomeIcon.Times).ToIconString();
        using (ImRaii.PushFont(UiBuilder.IconFont))
        using (ImRaii.PushColor(ImGuiCol.Text, ok ? Theme.Success : Theme.Danger)) {
            ImGui.AlignTextToFramePadding();
            // A fixed slot so the labels line up whichever glyph is shown
            var slot = ImGui.CalcTextSize(FontAwesomeIcon.Check.ToIconString()).X;
            var pos = ImGui.GetCursorPosX();
            ImGui.SetCursorPosX(pos + (slot - ImGui.CalcTextSize(glyph).X) / 2f);
            ImGui.TextUnformatted(glyph);
            ImGui.SameLine(pos + slot + Theme.Px(Theme.Space.Sm));
        }
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        if (!string.IsNullOrEmpty(detail)) {
            ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
            using (ImRaii.PushColor(ImGuiCol.Text, Theme.TextMuted))
                ImGui.TextWrapped(detail);
        }
        return ok;
    }

    /// <summary>A button. Returns true when clicked. Greyed out (and never true) while <paramref name="enabled"/> is false.</summary>
    public static bool Button(string label, bool enabled = true, string? tooltip = null) {
        bool clicked;
        using (ImRaii.Disabled(!enabled))
            clicked = ImGui.Button(label);
        if (tooltip != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(tooltip);
        return clicked && enabled;
    }

    /// <summary>A small button for a table cell or list row. <paramref name="id"/> keeps rows with the same label apart.</summary>
    public static bool SmallButton(string label, object id) {
        using var _ = ImRaii.PushId(id.ToString() ?? string.Empty);
        return ImGui.SmallButton(label);
    }

    /// <summary>Puts the next button on the same row as the last one.</summary>
    public static void SameLine() => ImGui.SameLine(0, Theme.Px(Theme.Space.Xs));

    /// <summary>Ends a row of items drawn with <see cref="SameLine"/>.</summary>
    public static void NewLine() => ImGui.NewLine();

    /// <summary>A labelled text input that fills the rest of the row. True when it changed.</summary>
    public static bool Input(string label, ref string value, int maxLength = 256) {
        Label(label);
        ImGui.SetNextItemWidth(MathF.Max(Theme.Px(120f), ImGui.GetContentRegionAvail().X));
        return ImGui.InputText($"###{label}", ref value, maxLength);
    }

    /// <summary>An on/off switch with its label. True when it changed.</summary>
    public static bool Toggle(string label, ref bool value) => Widgets.ToggleSwitchLabeled($"{label}###{label}", ref value);

    /// <summary>A labelled whole-number input.</summary>
    public static bool InputInt(string label, ref int value) {
        Label(label);
        ImGui.SetNextItemWidth(Theme.Px(160f));
        return ImGui.InputInt($"###{label}", ref value);
    }

    /// <summary>A labelled decimal input.</summary>
    public static bool InputFloat(string label, ref float value) {
        Label(label);
        ImGui.SetNextItemWidth(Theme.Px(160f));
        return ImGui.InputFloat($"###{label}", ref value, 0.1f, 1f, "%.1f");
    }

    /// <summary>A labelled drop-down over an enum's values.</summary>
    public static bool Enum<T>(string label, ref T value) where T : struct, System.Enum {
        Label(label);
        ImGui.SetNextItemWidth(Theme.Px(220f));
        var changed = false;
        using var combo = ImRaii.Combo($"###{label}", value.ToString());
        if (!combo) return false;
        foreach (var option in System.Enum.GetValues<T>()) {
            if (ImGui.Selectable(option.ToString(), option.Equals(value))) {
                value = option;
                changed = true;
            }
        }
        return changed;
    }

    #region Game state

    /// <summary>The name of an action, item, mount or similar, from the game's sheets.</summary>
    public static string ActionName(ActionType type, uint id) {
        var data = Svc.Data;
        return type switch {
            ActionType.Action when data.GetExcelSheet<Lumina.Excel.Sheets.Action>().TryGetRow(id, out var a) => a.Name.ExtractText(),
            ActionType.GeneralAction when data.GetExcelSheet<GeneralAction>().TryGetRow(id, out var g) => g.Name.ExtractText(),
            ActionType.Item => ItemName(id),
            ActionType.Mount when data.GetExcelSheet<Mount>().TryGetRow(id, out var m) => m.Singular.ExtractText(),
            ActionType.PetAction when data.GetExcelSheet<PetAction>().TryGetRow(id, out var p) => p.Name.ExtractText(),
            _ => $"{type} #{id}",
        };
    }

    /// <summary>The item's name, with "(HQ)" for an id carrying the high quality offset.</summary>
    public static string ItemName(uint id) {
        var hq = id >= 1_000_000;
        var baseId = hq ? id - 1_000_000 : id;
        var name = Svc.Data.GetExcelSheet<Item>().TryGetRow(baseId, out var item) ? item.Name.ExtractText() : $"Item #{baseId}";
        return hq ? $"{name} (HQ)" : name;
    }

    /// <summary>
    ///     What the game says about using an action right now: "Ready", or the reason it can't be used (its
    ///     status code is a log message).
    /// </summary>
    public static string ActionStatusText(uint status) {
        if (status == 0) return "Ready";
        return Svc.Data.GetExcelSheet<LogMessage>().TryGetRow(status, out var row) && row.Text.ExtractText() is { Length: > 0 } text
            ? $"{status}: {text}"
            : $"{status}";
    }

    /// <summary>
    ///     An action's row: whether it is ready, the game's reason if not, and a button that uses it exactly as
    ///     the feature would.
    /// </summary>
    public static unsafe void Action(ActionType type, uint id, uint extraParam = 0, string? label = null, bool usable = true) {
        var status = BaseFeature.GetActionStatus(type, id);
        Check(label ?? $"{ActionName(type, id)} ({type} {id})", status == 0, status == 0 ? "Ready" : ActionStatusText(status));
        if (!usable) return;
        ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
        using (ImRaii.PushId($"{type}{id}"))
            if (ImGui.SmallButton("Use"))
                BaseFeature.UseAction(type, id, extraParam: extraParam);
    }

    /// <summary>Whether the player has a status, and how long it has left.</summary>
    public static bool Status(uint statusId, string? label = null) {
        var status = BaseFeature.LocalPlayer?.StatusList.FirstOrDefault(x => x.StatusId == statusId);
        var has = status != null;
        label ??= Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Status>().TryGetRow(statusId, out var row) ? row.Name.ExtractText() : "Status";
        Check($"{label} (status {statusId})", has, has ? (status!.RemainingTime > 0 ? $"{status.RemainingTime:0.0}s left" : "no time limit") : "not active");
        return has;
    }

    /// <summary>A condition flag's current value.</summary>
    public static bool Condition(ConditionFlag flag, bool expected = true) {
        var value = Svc.Condition[flag];
        Check($"{flag} is {(expected ? "set" : "clear")}", value == expected, value ? "set" : "clear");
        return value == expected;
    }

    /// <summary>A named EzThrottler timer: whether it has run out and how long is left.</summary>
    public static void Throttle(string name) {
        var remaining = EzThrottler.GetRemainingTime(name);
        Check($"Throttle \"{name}\" ready", remaining <= 0, remaining > 0 ? $"{remaining}ms left" : "ready");
        ImGui.SameLine(0, Theme.Px(Theme.Space.Sm));
        using (ImRaii.PushId($"throttle{name}"))
            if (ImGui.SmallButton("Reset"))
                EzThrottler.Reset(name);
    }

    /// <summary>How many of an item the player carries, normal and high quality.</summary>
    public static unsafe void ItemCount(uint itemId, string? label = null) {
        var im = InventoryManager.Instance();
        var baseId = itemId >= 1_000_000 ? itemId - 1_000_000 : itemId;
        var nq = im->GetInventoryItemCount(baseId);
        var hq = im->GetInventoryItemCount(baseId, true);
        Value(label ?? $"{ItemName(baseId)} ({baseId})", $"{nq} NQ, {hq} HQ");
    }

    /// <summary>A game window's state: loaded, visible and ready. Returns it when it is loaded.</summary>
    public static unsafe AtkUnitBase* Addon(string name, int index = 1) {
        var addon = (AtkUnitBase*)Svc.GameGui.GetAddonByName(name, index).Address;
        var label = index > 1 ? $"{name} window #{index}" : $"{name} window";
        if (addon == null) {
            Check(label, false, "not open");
            return null;
        }
        Check(label, addon->IsVisible, $"{(addon->IsVisible ? "visible" : "hidden")}, {(GenericHelpers.IsAddonReady(addon) ? "ready" : "not ready")}, id {addon->Id}");
        return addon;
    }

    /// <summary>A short summary of a game object: its name, kind, ids and distance from the player.</summary>
    public static string Describe(IGameObject? obj) {
        if (obj == null) return "(none)";
        return $"{obj.Name.TextValue} [{obj.ObjectKind}] base {obj.BaseId}, id {obj.GameObjectId:X}, {GameObjectHelper.GetTargetDistance(obj):0.0}y";
    }

    #endregion

    #region Tables

    /// <summary>
    ///     A bordered, striped table with the given columns, sized to its rows up to <paramref name="maxRows"/>
    ///     (then it scrolls). Dispose to close. Check <c>Success</c> before drawing rows.
    /// </summary>
    public static ImRaii.TableDisposable Table(string id, int maxRows, params string[] columns) {
        var rowHeight = ImGui.GetTextLineHeightWithSpacing() + ImGui.GetStyle().CellPadding.Y * 2f;
        var height = rowHeight * (Math.Clamp(maxRows, 1, 12) + 1) + Theme.Px(4f);
        var table = ImRaii.Table(id, columns.Length,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable,
            new Vector2(0, height));
        if (table) {
            ImGui.TableSetupScrollFreeze(0, 1);
            foreach (var column in columns)
                ImGui.TableSetupColumn(column);
            ImGui.TableHeadersRow();
        }
        return table;
    }

    /// <summary>One table row, one cell per value.</summary>
    public static void Row(params object?[] cells) {
        ImGui.TableNextRow();
        foreach (var cell in cells) {
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(Format(cell));
        }
    }

    /// <summary>Starts a table row and moves to its first cell, for rows with buttons in them.</summary>
    public static void BeginRow() => ImGui.TableNextRow();

    /// <summary>Moves to the next cell of the current row.</summary>
    public static void Cell(object? value = null) {
        ImGui.TableNextColumn();
        if (value != null) ImGui.TextUnformatted(Format(value));
    }

    #endregion

    /// <summary>The nearby objects of the given kinds, nearest first, within <paramref name="range"/> yalms.</summary>
    public static List<IGameObject> Nearby(float range, params Dalamud.Game.ClientState.Objects.Enums.ObjectKind[] kinds) {
        if (BaseFeature.LocalPlayer == null) return [];
        return [.. Svc.Objects
            .Where(o => kinds.Length == 0 || kinds.Contains(o.ObjectKind))
            .Where(o => o.Address != BaseFeature.LocalPlayer.Address && GameObjectHelper.GetTargetDistance(o) <= range)
            .OrderBy(GameObjectHelper.GetTargetDistance)];
    }
}
