using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using ECommons.DalamudServices;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Strings = PandorasBox.Resources.Features.Actions.ActionsStrings;

namespace PandorasBox.Features.Actions;

public unsafe class AutoConsumables : Feature<AutoConsumables.Configs> {
    public override string Name => Strings.AutoConsumables_Name;

    public override string Description => Strings.AutoConsumables_Description;

    public override FeatureType FeatureType => FeatureType.Actions;

    public override bool UseAutoConfig => false;

    public class Configs : FeatureConfig {
        public uint CombatFood = 0;
        public uint CrafterFood = 0;
        public uint GathererFood = 0;

        public bool UseEngineeringManuals = false;
        public bool UseSurvivalManuals = false;

        // Manuals the user has unticked. Stored this way round so every manual starts out allowed.
        public HashSet<uint> DisabledManuals = [];

        public bool UseInCombat = false;
    }

    private const uint WellFedStatus = 48;
    private const uint CraftersGraceStatus = 45;
    private const uint GatherersGraceStatus = 46;
    private const uint MealCategory = 46;
    private const uint HqOffset = 1_000_000;

    // Best first.
    private static readonly uint[] EngineeringManuals = [26554, 12667, 4634, 4632];
    private static readonly uint[] SurvivalManuals = [26553, 12668, 4635, 4633];

    private const double InputWindowSeconds = 5;
    private const int RetryMs = 3000;

    private DateTime lastInput = DateTime.MinValue;

    // One entry per quality. Id is what gets saved and used: the item id, plus the high quality offset.
    private record struct Food(uint Id, uint ItemId, bool Hq, string Name, uint ItemLevel, string Label);

    private static readonly string HqIcon = SeIconChar.HighQuality.ToIconString();

    private static string BuildLabel(Item item, bool hq) {
        var name = hq ? $"{item.Name.ExtractText()} {HqIcon}" : item.Name.ExtractText();
        var stats = GetFoodStats(item, hq);
        return stats.Length > 0 ? string.Format(Strings.AutoConsumables_FoodWithStats, name, item.LevelItem.RowId, stats) : string.Format(Strings.AutoConsumables_FoodWithItemLevel, name, item.LevelItem.RowId);
    }

    private static List<Food>? foods;

    // By item level, then by name, with the normal quality entry above the high quality one.
    private static List<Food> Foods => foods ??= [.. Svc.Data.GetExcelSheet<Item>()
        .Where(x => x.ItemUICategory.RowId == MealCategory && x.ItemAction.RowId != 0 && x.ItemAction.Value.Data[0] == WellFedStatus)
        .SelectMany(x => x.CanBeHq ? new[] { false, true } : [false], (x, hq) => new Food(hq ? x.RowId + HqOffset : x.RowId, x.RowId, hq, x.Name.ExtractText(), x.LevelItem.RowId, BuildLabel(x, hq)))
        .OrderBy(x => x.ItemLevel)
        .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(x => x.Hq)];

    // The most each stat can go up by.
    private static string GetFoodStats(Item item, bool hq) {
        if (!Svc.Data.GetExcelSheet<ItemFood>().TryGetRow(item.ItemAction.Value.Data[1], out var itemFood))
            return string.Empty;

        var stats = new List<string>();
        foreach (var param in itemFood.Params) {
            if (param.BaseParam.RowId == 0) continue;

            var statName = param.BaseParam.Value.Name.ExtractText();
            var value = hq ? param.ValueHQ : param.Value;
            var max = hq ? param.MaxHQ : param.Max;
            stats.Add(param.IsRelative ? $"{statName} +{max}" : $"{statName} +{value}");
        }

        return string.Join(", ", stats);
    }

    public override void Enable() {
        Svc.Framework.Update += RunFeature;
        base.Enable();
    }

    private enum JobGroup { Combat, Crafter, Gatherer }

    private static JobGroup GetJobGroup(uint job) => job switch {
        >= 8 and <= 15 => JobGroup.Crafter,
        >= 16 and <= 18 => JobGroup.Gatherer,
        _ => JobGroup.Combat,
    };

    // Sticks run from -99 to 99; a worn stick can rest slightly off centre.
    private static bool StickMoved(int value) => Math.Abs(value) > 15;

    // Any key, mouse button, wheel, stick or controller button. Moving the mouse alone doesn't count.
    private static bool HasInputThisFrame() {
        var framework = Framework.Instance();
        if (framework == null) return false;

        var pad = &framework->GamepadInputs;
        if (pad->Buttons != 0 || pad->ButtonsPressed != 0) return true;
        if (StickMoved(pad->LeftStickX) || StickMoved(pad->LeftStickY) || StickMoved(pad->RightStickX) || StickMoved(pad->RightStickY)) return true;

        var cursor = &framework->CursorInputs;
        if (cursor->MouseWheel != 0 || cursor->MouseButtonHeldFlags != 0 || cursor->MouseButtonPressedFlags != 0) return true;

        foreach (var key in framework->KeyboardInputs.KeyState) {
            if (key != KeyStateFlags.None) return true;
        }

        return false;
    }

    private void RunFeature(IFramework framework) {
        if (HasInputThisFrame())
            lastInput = DateTime.Now;

        if ((DateTime.Now - lastInput).TotalSeconds > InputWindowSeconds) return;

        var player = LocalPlayer;
        if (player is null || player.IsDead || player.IsCasting) return;
        if (Svc.ClientState.IsPvP) return;
        if (Svc.Condition[ConditionFlag.InCombat] && !Config.UseInCombat) return;
        if (Svc.Condition[ConditionFlag.Mounted] || Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51]) return;
        if (!EzThrottler.Check("AutoConsumables")) return;

        var group = GetJobGroup(player.ClassJob.RowId);

        var food = group switch {
            JobGroup.Crafter => Config.CrafterFood,
            JobGroup.Gatherer => Config.GathererFood,
            _ => Config.CombatFood,
        };

        if (food != 0 && !HasStatus(WellFedStatus) && TryUse(food))
            return;

        if (group == JobGroup.Crafter && Config.UseEngineeringManuals && !HasStatus(CraftersGraceStatus) && EngineeringManuals.Any(TryUseManual))
            return;

        if (group == JobGroup.Gatherer && Config.UseSurvivalManuals && !HasStatus(GatherersGraceStatus))
            _ = SurvivalManuals.Any(TryUseManual);
    }

    private bool TryUseManual(uint itemId) => !Config.DisabledManuals.Contains(itemId) && TryUse(itemId);

    private const float RefreshBelowSeconds = 10;

    // False once the effect is missing or about to run out, so it gets refreshed just before it drops.
    private static bool HasStatus(uint statusId) => LocalPlayer!.StatusList.Any(x => x.StatusId == statusId && x.RemainingTime >= RefreshBelowSeconds);

    // Takes an item id with the high quality offset added for high quality. Only that quality is used.
    private static bool TryUse(uint id) {
        var hq = id >= HqOffset;
        var itemId = hq ? id - HqOffset : id;

        if (InventoryManager.Instance()->GetInventoryItemCount(itemId, hq) <= 0) return false;

        if (GetActionStatus(ActionType.Item, id) != 0) return false;

        // The effect takes a moment to show up, so hold off before looking again.
        EzThrottler.Throttle("AutoConsumables", RetryMs, true);
        UseAction(ActionType.Item, id, extraParam: 65535);
        return true;
    }

    public override void DrawDebug() {
        var since = DateTime.Now - lastInput;
        DebugTools.Check("An input in the last 5 seconds", since.TotalSeconds <= InputWindowSeconds, lastInput == DateTime.MinValue ? "none seen yet" : $"{since.TotalSeconds:0.0}s ago");
        var player = LocalPlayer;
        DebugTools.Check("Alive and not casting", player is { IsDead: false, IsCasting: false });
        DebugTools.Check("Not in PvP", !Svc.ClientState.IsPvP);
        DebugTools.Check("Combat allows it", !Svc.Condition[ConditionFlag.InCombat] || Config.UseInCombat);
        DebugTools.Condition(ConditionFlag.Mounted, false);
        DebugTools.Condition(ConditionFlag.BetweenAreas, false);
        DebugTools.Throttle("AutoConsumables");
        if (DebugTools.Button("Run one check now", tooltip: "Counts as an input, so the 5 second window is open.")) {
            lastInput = DateTime.Now;
            RunFeature(Svc.Framework);
        }
        if (player is null) return;

        var group = GetJobGroup(player.ClassJob.RowId);
        DebugTools.Value("Job group", group);
        var food = group switch {
            JobGroup.Crafter => Config.CrafterFood,
            JobGroup.Gatherer => Config.GathererFood,
            _ => Config.CombatFood,
        };

        DebugTools.Group("Food");
        DebugTools.Value("Food for this job", food == 0 ? "(none)" : DebugTools.ItemName(food));
        if (food != 0) {
            DebugTools.ItemCount(food);
            DebugTools.Value("Use status", DebugTools.ActionStatusText(GetActionStatus(ActionType.Item, food)));
        }
        DebugTools.Status(WellFedStatus);
        DebugTools.Check("Well Fed needs refreshing (under 10s or missing)", !HasStatus(WellFedStatus));
        DebugTools.Value("Foods known", Foods.Count);

        DebugTools.Group("Manuals");
        DebugTools.Status(CraftersGraceStatus);
        DebugTools.Status(GatherersGraceStatus);
        using var table = DebugTools.Table("###manuals", EngineeringManuals.Length + SurvivalManuals.Length, "Manual", "Allowed", "Carried", "Status");
        if (!table) return;
        foreach (var id in EngineeringManuals.Concat(SurvivalManuals))
            DebugTools.Row(DebugTools.ItemName(id), !Config.DisabledManuals.Contains(id), InventoryManager.Instance()->GetInventoryItemCount(id), DebugTools.ActionStatusText(GetActionStatus(ActionType.Item, id)));
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        base.Disable();
    }

    private static string foodFilter = string.Empty;
    private static bool onlyInInventory = true;

    private const int MaxVisibleRows = 12;
    private static readonly Dictionary<string, int> shownCounts = [];

    private static bool DrawFoodCombo(string label, ref uint selected) {
        var changed = false;
        var current = selected;
        var currentFood = Foods.FirstOrDefault(x => x.Id == current);
        var preview = currentFood.Id == 0 ? Strings.AutoConsumables_None : currentFood.Label;

        // Left to itself the popup eases towards its new size over several frames as the search narrows
        // the list. Giving it an exact size, worked out from how many entries the last frame drew, makes
        // it follow the list straight away.
        var style = ImGui.GetStyle();
        var rows = 1 + Math.Min(shownCounts.GetValueOrDefault(label, MaxVisibleRows), MaxVisibleRows);
        var height = style.WindowPadding.Y * 2
            + ImGui.GetFrameHeightWithSpacing() * 2
            + style.ItemSpacing.Y + 1
            + rows * ImGui.GetTextLineHeightWithSpacing();
        var size = new Vector2(Math.Max(ImGui.CalcItemWidth(), 600 * ImGuiHelpers.GlobalScale), height);
        ImGui.SetNextWindowSizeConstraints(size, size);

        using var combo = ImRaii.Combo(label, preview);
        if (!combo) return false;

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##Filter", Strings.AutoConsumables_Search, ref foodFilter, 64);
        ImGui.Checkbox(Strings.AutoConsumables_OnlyShowFoodInMyInventory, ref onlyInInventory);
        ImGui.Separator();

        if (ImGui.Selectable(Strings.AutoConsumables_None, selected == 0)) {
            selected = 0;
            changed = true;
        }

        var inventory = InventoryManager.Instance();
        var shown = 0;
        foreach (var food in Foods) {
            var (id, name) = (food.Id, food.Name);
            if (foodFilter.Length > 0 && !name.Contains(foodFilter, StringComparison.OrdinalIgnoreCase)) continue;
            if (onlyInInventory && id != selected && inventory->GetInventoryItemCount(food.ItemId, food.Hq) <= 0) continue;

            shown++;
            if (ImGui.Selectable($"{food.Label}##{id}", selected == id)) {
                selected = id;
                changed = true;
            }
        }

        shownCounts[label] = shown;

        return changed;
    }

    // Listed best first, which is also the order they are tried in.
    private bool DrawManualChoices(uint[] manuals) {
        var changed = false;
        using var _ = ImRaii.PushIndent();

        foreach (var itemId in manuals) {
            var name = Svc.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var item) ? item.Name.ExtractText() : string.Format(Strings.AutoConsumables_UnknownItem, itemId);
            var allowed = !Config.DisabledManuals.Contains(itemId);
            if (!ImGui.Checkbox($"{name}##{itemId}", ref allowed)) continue;

            if (allowed)
                Config.DisabledManuals.Remove(itemId);
            else
                Config.DisabledManuals.Add(itemId);
            changed = true;
        }

        return changed;
    }

    protected override DrawConfigDelegate DrawConfigTree => (ref bool hasChanged) => {
        using (ImRaii.PushColor(ImGuiCol.Text, global::PandorasBox.UI.Theme.Readable(ImGuiColors.DalamudYellow)))
            ImGui.TextWrapped(Strings.AutoConsumables_OtherPluginsWarning);

        ImGui.PushItemWidth(300);
        hasChanged |= DrawFoodCombo(Strings.AutoConsumables_FoodForCombatJobs, ref Config.CombatFood);
        hasChanged |= DrawFoodCombo(Strings.AutoConsumables_FoodForCrafters, ref Config.CrafterFood);
        hasChanged |= DrawFoodCombo(Strings.AutoConsumables_FoodForGatherers, ref Config.GathererFood);
        ImGui.PopItemWidth();

        hasChanged |= ImGui.Checkbox(Strings.AutoConsumables_UseEngineeringManualsOnCrafters, ref Config.UseEngineeringManuals);
        if (Config.UseEngineeringManuals)
            hasChanged |= DrawManualChoices(EngineeringManuals);

        hasChanged |= ImGui.Checkbox(Strings.AutoConsumables_UseSurvivalManualsOnGatherers, ref Config.UseSurvivalManuals);
        if (Config.UseSurvivalManuals)
            hasChanged |= DrawManualChoices(SurvivalManuals);
        hasChanged |= ImGui.Checkbox(Strings.AutoConsumables_AlsoUseInCombat, ref Config.UseInCombat);
    };
}
