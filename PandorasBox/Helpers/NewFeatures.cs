using PandorasBox.Features;
using PandorasBox.FeaturesSetup;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace PandorasBox.Helpers;

/// <summary>
/// Works out which features this user hasn't had before, and which have gained options, by remembering
/// every feature and option they have been shown. Nothing has to be flagged by hand when one is added,
/// and a change that adds no option (a bug fix) doesn't mark anything.
/// </summary>
internal static class NewFeatures {
    // Added in the same release as this tracking. Without these, the first run would record everything
    // as already known and nothing from that release would be marked.
    private static readonly string[] FeaturesAddedWithTracking = ["CloseMapOnTeleport", "AutoConsumables", "AutoDismountFate"];

    private static readonly Dictionary<string, string[]> OptionsAddedWithTracking = new() {
        ["AutoSprint"] = ["SkipWithPelotonActive", "SkipWithPelotonAvailable", "SkipWithJogActive"],
        ["TurboController"] = ["CrossHotbarOnly"],
        ["AutoMotif"] = ["UseInHousing"],
        ["AutoMount"] = ["AfterNpc", "AfterObject", "OnMove"],
        ["AutoInteractGathering"] = ["ExcludePartiallyGathered"],
    };

    private static readonly HashSet<string> newKeys = [];
    private static readonly HashSet<string> updatedKeys = [];

    public static bool Any => newKeys.Count > 0 || updatedKeys.Count > 0;

    public static void Init(IEnumerable<BaseFeature> features) {
        var all = features.ToList();
        newKeys.Clear();
        updatedKeys.Clear();
        var changed = false;

        if (Config.KnownFeatures == null) {
            // First run with tracking: everything already there is known.
            Config.KnownFeatures = [.. all.Select(x => x.Key).Except(FeaturesAddedWithTracking)];
            changed = true;
        }

        if (Config.KnownOptions == null) {
            Config.KnownOptions = [];
            foreach (var feature in all) {
                var options = GetOptions(feature);
                if (OptionsAddedWithTracking.TryGetValue(feature.Key, out var added))
                    options.ExceptWith(added);
                Config.KnownOptions[feature.Key] = options;
            }
            changed = true;
        }

        foreach (var feature in all) {
            // Commands have their own page with no place to show or dismiss a marker.
            var isCommand = feature.FeatureType == FeatureType.Commands;

            if (!Config.KnownFeatures.Contains(feature.Key)) {
                if (isCommand) {
                    Config.KnownFeatures.Add(feature.Key);
                    changed = true;
                }
                else {
                    newKeys.Add(feature.Key);
                }
            }

            var options = GetOptions(feature);
            if (!Config.KnownOptions.TryGetValue(feature.Key, out var known)) {
                // First sight of this feature: it is new rather than updated, so all of its options
                // are known from the start.
                Config.KnownOptions[feature.Key] = options;
                changed = true;
            }
            else if (!options.IsSubsetOf(known)) {
                if (isCommand || newKeys.Contains(feature.Key)) {
                    Config.KnownOptions[feature.Key] = options;
                    changed = true;
                }
                else {
                    updatedKeys.Add(feature.Key);
                }
            }
        }

        if (changed) Config.Save();
    }

    // The names of the feature's settings: the public fields of its nested config class.
    private static HashSet<string> GetOptions(BaseFeature feature) {
        var configType = feature.GetType()
            .GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .FirstOrDefault(x => typeof(FeatureConfig).IsAssignableFrom(x));

        return configType == null
            ? []
            : [.. configType.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(x => x.Name)];
    }

    public static bool IsNew(BaseFeature feature) => newKeys.Contains(feature.Key);

    public static bool IsUpdated(BaseFeature feature) => updatedKeys.Contains(feature.Key);

    public static bool IsNewOrUpdated(BaseFeature feature) => IsNew(feature) || IsUpdated(feature);

    public static void MarkSeen(BaseFeature feature) {
        if (!newKeys.Remove(feature.Key)) return;

        Config.KnownFeatures ??= [];
        Config.KnownFeatures.Add(feature.Key);
        Config.Save();
    }

    public static void MarkOptionsSeen(BaseFeature feature) {
        if (!updatedKeys.Remove(feature.Key)) return;

        Config.KnownOptions ??= [];
        Config.KnownOptions[feature.Key] = GetOptions(feature);
        Config.Save();
    }
}
