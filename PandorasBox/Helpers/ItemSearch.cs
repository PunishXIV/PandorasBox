using ECommons.DalamudServices;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace PandorasBox.Helpers;

/// <summary>What's typed in a search box, matched against item names and, if enabled, their categories.</summary>
internal sealed class ItemSearch {
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(50);

    private readonly Regex? pattern;
    private readonly Dictionary<uint, bool> resultsByItemId = [];

    public (string Text, bool UseRegex, bool SearchCategories) Settings { get; }

    public ItemSearch((string Text, bool UseRegex, bool SearchCategories) settings) {
        Settings = settings;
        // A half-typed pattern such as "(" falls back to a plain search instead of hiding everything.
        if (settings.UseRegex) {
            try { pattern = new Regex(settings.Text, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout); }
            catch (ArgumentException) { }
        }
    }

    /// <param name="fallbackName">Used when the id isn't a normal item, e.g. an event item.</param>
    public bool Matches(uint itemId, string fallbackName = "") {
        if (fallbackName.Length == 0 && resultsByItemId.TryGetValue(itemId, out var cached)) return cached;

        var matches = MatchesUncached(itemId, fallbackName);
        if (fallbackName.Length == 0) resultsByItemId[itemId] = matches;
        return matches;
    }

    private bool MatchesUncached(uint itemId, string fallbackName) {
        var item = Svc.Data.GetExcelSheet<Item>().GetRowOrDefault(itemId);
        if (TextMatches(item?.Name.ExtractText() ?? fallbackName)) return true;

        if (!Settings.SearchCategories || item is not { } found) return false;
        if (found.ItemUICategory.ValueNullable is { } uiCategory && TextMatches(uiCategory.Name.ExtractText())) return true;
        // Mounts, minions and the like are filed under "Other" or "Miscellany", so they're found by what using them unlocks.
        if (found.ItemAction.ValueNullable is { } action && UnlockKinds.TryGetValue(action.Action.RowId, out var unlockKind) && TextMatches(unlockKind)) return true;

        return found.ClassJobCategory.RowId != 0 && Array.Exists(JobTerms(found.ClassJobCategory.RowId), TextMatches);
    }

    // Keyed by ItemAction.Action.
    private static readonly Dictionary<uint, string> UnlockKinds = new() {
        [853] = "Minion",
        [1013] = "Barding",
        [1322] = "Mount",
        [3357] = "Triple Triad Card",
        [20086] = "Fashion Accessory",
        [25183] = "Orchestrion Roll",
        [29459] = "Framer's Kit",
        [37312] = "Facewear",
    };

    private static readonly Dictionary<uint, string[]> JobTermsByClassJobCategory = [];

    // The category's own name (e.g. "Disciple of the Hand") plus the name and abbreviation of every job in it.
    private static string[] JobTerms(uint classJobCategoryId) {
        if (JobTermsByClassJobCategory.TryGetValue(classJobCategoryId, out var cached)) return cached;

        var terms = new List<string>();
        if (Svc.Data.GetExcelSheet<RawRow>(name: "ClassJobCategory").TryGetRow(classJobCategoryId, out var category)) {
            terms.Add(category.ReadStringColumn(0).ExtractText());
            // Column 0 is the name; after it there's one flag per ClassJob, in row order.
            foreach (var job in Svc.Data.GetExcelSheet<ClassJob>()) {
                var column = (int)job.RowId + 1;
                if (column >= category.Columns.Count || category.ReadColumn(column) is not true) continue;

                terms.Add(job.Name.ExtractText());
                terms.Add(job.Abbreviation.ExtractText());
            }
        }

        return JobTermsByClassJobCategory[classJobCategoryId] = [.. terms.Where(term => term.Length > 0)];
    }

    // Words that a search would otherwise find inside an unrelated phrase, e.g. "mount" in wall-mounted furnishings.
    private static readonly Dictionary<string, string> IgnoredPhrasesBySearch = new(StringComparer.CurrentCultureIgnoreCase) {
        ["mount"] = "wall-mounted",
    };

    private bool TextMatches(string value) {
        value = value.Replace("­", null);
        if (pattern is null) {
            if (IgnoredPhrasesBySearch.TryGetValue(Settings.Text, out var ignoredPhrase))
                value = value.Replace(ignoredPhrase, null, StringComparison.CurrentCultureIgnoreCase);
            return value.Contains(Settings.Text, StringComparison.CurrentCultureIgnoreCase);
        }

        try { return pattern.IsMatch(value); }
        catch (RegexMatchTimeoutException) { return false; }
    }
}
