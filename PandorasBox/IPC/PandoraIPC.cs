using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using ECommons.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PandorasBox.Features;
using PandorasBox.FeaturesSetup;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Strings = PandorasBox.Resources.General.GeneralStrings;

namespace PandorasBox.IPC;

internal static class PandoraIPC {
    // Feature Description: Non-internal IPCs use the feature's Name property to identify features, while
    // internal IPCs use the class name of the feature
    // e.g Non-internal: "Auto-Summon Chocobo", Internal: "AutoChocobo"
    // Config IPCs share this distinction as well, except both versions use the config property name as its argument and not the display name
    // e.g Non-internal: ("Auto-Summon Chocobo", "UseInCombat"), Internal: ("AutoChocobo", "UseInCombat")
    // GetFeatures / GetConfigs list the names those calls accept, in the matching form.

    internal record PauseInfo(DateTime Until, string PausedBy);
    private static readonly Dictionary<BaseFeature, PauseInfo> PausedUntil = [];

    /// <summary>Features paused over IPC, when each will be turned back on and which plugin paused it.</summary>
    internal static IReadOnlyDictionary<BaseFeature, PauseInfo> PausedFeatures => PausedUntil;

    internal record StateChange(bool Enabled, string ChangedBy);
    private static readonly Dictionary<BaseFeature, StateChange> IpcStateChanges = [];

    /// <summary>Features another plugin has turned on or off, against what the user has saved, and which plugin did it.</summary>
    internal static IReadOnlyDictionary<BaseFeature, StateChange> FeatureStateChanges => IpcStateChanges;

    private static bool IsSavedAsEnabled(BaseFeature feature) => Config.EnabledFeatures.Contains(feature.GetType().Name);

    private static void SetEnabledByIpc(BaseFeature feature, bool state) {
        // An explicit on/off replaces any pause, so the feature isn't flipped back when the pause would have ended.
        PausedUntil.Remove(feature);
        if (state != feature.Enabled) {
            if (state)
                feature.Enable();
            else
                feature.Disable();
        }

        if (feature.Enabled != IsSavedAsEnabled(feature))
            IpcStateChanges[feature] = new(feature.Enabled, CallingPluginName() ?? Strings.PandoraIPC_AnotherPlugin);
        else
            IpcStateChanges.Remove(feature);
    }

    /// <summary>Ends a pause early, turning the feature straight back on.</summary>
    internal static void CancelPause(BaseFeature feature) {
        if (PausedUntil.Remove(feature) && !feature.Enabled) feature.Enable();
    }

    /// <summary>Puts a feature another plugin turned on or off back to what the user has saved.</summary>
    internal static void UndoStateChange(BaseFeature feature) {
        if (!IpcStateChanges.Remove(feature)) return;
        var saved = IsSavedAsEnabled(feature);
        if (saved && !feature.Enabled) feature.Enable();
        else if (!saved && feature.Enabled) feature.Disable();
    }

    private static void ForgetUndoneStateChanges(IFramework framework) {
        if (IpcStateChanges.Count == 0) return;
        // Once the feature matches what's saved again (the user toggled it, or it was set back), there's nothing to show.
        foreach (var feature in IpcStateChanges.Keys.Where(x => !PausedUntil.ContainsKey(x) && x.Enabled == IsSavedAsEnabled(x)).ToList())
            IpcStateChanges.Remove(feature);
    }

    /// <summary>
    /// The display name of the plugin making the current IPC call, or null if it can't be told. IPC calls run
    /// synchronously, so the caller is still on the stack, and Dalamud loads every plugin in its own load context.
    /// </summary>
    private static string? CallingPluginName() {
        var ownContext = AssemblyLoadContext.GetLoadContext(typeof(PandoraIPC).Assembly);
        var plugins = Svc.PluginInterface.InstalledPlugins.Where(x => x.IsLoaded).ToList();
        var checkedContexts = new List<AssemblyLoadContext>();
        foreach (var frame in new StackTrace().GetFrames()) {
            var assembly = frame.GetMethod()?.DeclaringType?.Assembly;
            if (assembly == null) continue;
            var context = AssemblyLoadContext.GetLoadContext(assembly);
            if (context == null || context == ownContext || context == AssemblyLoadContext.Default || checkedContexts.Contains(context)) continue;
            checkedContexts.Add(context);

            // Dalamud's own code can sit in a context of its own, so keep going until one holds a plugin. The frame
            // may also be a shared library such as ECommons; the plugin's own DLL is named after its InternalName.
            var assemblyNames = context.Assemblies.Select(x => x.GetName().Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var plugin = plugins.FirstOrDefault(x => assemblyNames.Contains(x.InternalName));
            if (plugin != null) return plugin.Name;
        }

        Svc.Log.Debug($"[IPC] Couldn't tell which plugin called. Load contexts on the stack: {string.Join("; ", checkedContexts.Select(c => $"{c.Name} [{string.Join(", ", c.Assemblies.Select(a => a.GetName().Name))}]"))}");
        return null;
    }

    private record ConfigOverride(object? SavedValue, object? IpcValue, BaseFeature Feature, string ChangedBy);
    private static readonly ConditionalWeakTable<FeatureConfig, Dictionary<string, ConfigOverride>> ConfigOverrides = new();

    internal record ConfigChange(BaseFeature Feature, FeatureConfig Config, string Setting, string DisplayName, bool Enabled, string ChangedBy);
    private static readonly List<ConfigChange> ActiveConfigChanges = [];

    /// <summary>Settings another plugin has changed from what the user saved, and which plugin did it. Refreshed every frame.</summary>
    internal static IReadOnlyList<ConfigChange> ConfigChanges => ActiveConfigChanges;

    private static void SetConfigWithoutSaving(BaseFeature feature, FeatureConfig config, string configPropName, bool state) {
        var overrides = ConfigOverrides.GetOrCreateValue(config);
        var savedValue = overrides.TryGetValue(configPropName, out var existing) ? existing.SavedValue : config.GetFoP(configPropName);
        config.SetFoP(configPropName, state);
        overrides[configPropName] = new(savedValue, state, feature, CallingPluginName() ?? Strings.PandoraIPC_AnotherPlugin);
    }

    /// <summary>Puts one setting another plugin changed back to what the user has saved.</summary>
    internal static void UndoConfigChange(FeatureConfig config, string setting) {
        if (!ConfigOverrides.TryGetValue(config, out var overrides) || !overrides.Remove(setting, out var change)) return;
        config.SetFoP(setting, change.SavedValue);
    }

    private static void RefreshConfigChanges(IFramework framework) {
        ActiveConfigChanges.Clear();
        foreach (var (config, overrides) in ConfigOverrides) {
            foreach (var (name, change) in overrides.ToList()) {
                // Gone once the user changes it, it's set back to what's saved, or the feature reloads its settings.
                if (!Equals(config.GetFoP(name), change.IpcValue) || Equals(change.SavedValue, change.IpcValue) || ConfigOf(change.Feature) != config) {
                    overrides.Remove(name);
                    continue;
                }
                ActiveConfigChanges.Add(new(change.Feature, config, name, SettingDisplayName(change.Feature, config, name), change.IpcValue is true, change.ChangedBy));
            }
        }
    }

    private static FeatureConfig? ConfigOf(BaseFeature feature) =>
        feature.GetType().GetProperties().FirstOrDefault(x => x.PropertyType.IsSubclassOf(typeof(FeatureConfig)))?.GetValue(feature) as FeatureConfig;

    /// <summary>The label the settings UI shows for a setting, or its code name if it has none.</summary>
    private static string SettingDisplayName(BaseFeature feature, FeatureConfig config, string setting) {
        var option = config.GetType().GetField(setting)?.GetCustomAttribute<FeatureConfigOptionAttribute>();
        return option is null ? setting : feature.OptionName(option);
    }

    /// <summary>The config as JSON for saving, with values set over IPC swapped back to what the user had.</summary>
    internal static string SerializeWithoutIpcChanges(FeatureConfig config) {
        if (!ConfigOverrides.TryGetValue(config, out var overrides) || overrides.Count == 0)
            return JsonConvert.SerializeObject(config, Formatting.Indented);

        var json = JObject.FromObject(config);
        foreach (var (name, change) in overrides.ToList()) {
            // The user has changed it since, so their value is the one to keep.
            if (!Equals(config.GetFoP(name), change.IpcValue)) {
                overrides.Remove(name);
                continue;
            }
            json[name] = change.SavedValue is null ? JValue.CreateNull() : JToken.FromObject(change.SavedValue);
        }
        return json.ToString(Formatting.Indented);
    }

    /// <summary>Settings IPC has changed on this config, with the value the user had saved.</summary>
    internal static IEnumerable<(string Name, object? SavedValue, object? IpcValue)> DebugIpcChanges(FeatureConfig config) =>
        ConfigOverrides.TryGetValue(config, out var overrides)
            ? overrides.Select(x => (x.Key, x.Value.SavedValue, x.Value.IpcValue)).ToList()
            : [];

    /// <summary>Puts every setting IPC changed back to the user's saved value.</summary>
    internal static void DebugRevertIpcChanges(FeatureConfig config) {
        if (!ConfigOverrides.TryGetValue(config, out var overrides)) return;
        foreach (var (name, change) in overrides)
            config.SetFoP(name, change.SavedValue);
        overrides.Clear();
    }

    internal static void Init() {
        Svc.Framework.Update += ResumeFinishedPauses;
        Svc.Framework.Update += ForgetUndoneStateChanges;
        Svc.Framework.Update += RefreshConfigChanges;

        Svc.PluginInterface.GetIpcProvider<string, bool?>("PandorasBox.GetFeatureEnabled").RegisterFunc(GetFeatureEnabled);
        Svc.PluginInterface.GetIpcProvider<string, bool, object>("PandorasBox.SetFeatureEnabled").RegisterAction(SetFeatureEnabled);

        Svc.PluginInterface.GetIpcProvider<string, string, bool?>("PandorasBox.GetConfigEnabled").RegisterFunc(GetConfigEnabled);
        Svc.PluginInterface.GetIpcProvider<string, string, bool, object>("PandorasBox.SetConfigEnabled").RegisterAction(SetConfigEnabled);

        Svc.PluginInterface.GetIpcProvider<string, int, object>("PandorasBox.PauseFeature").RegisterAction(PauseFeature);

        Svc.PluginInterface.GetIpcProvider<string, bool?>("PandorasBox.GetFeatureEnabledInternal").RegisterFunc(GetFeatureEnabledInternal);
        Svc.PluginInterface.GetIpcProvider<string, bool, object>("PandorasBox.SetFeatureEnabledInternal").RegisterAction(SetFeatureEnabledInternal);

        Svc.PluginInterface.GetIpcProvider<string, string, bool?>("PandorasBox.GetConfigEnabledInternal").RegisterFunc(GetConfigEnabledInternal);
        Svc.PluginInterface.GetIpcProvider<string, string, bool, object>("PandorasBox.SetConfigEnabledInternal").RegisterAction(SetConfigEnabledInternal);

        Svc.PluginInterface.GetIpcProvider<string, int, object>("PandorasBox.PauseFeatureInternal").RegisterAction(PauseFeatureInternal);

        Svc.PluginInterface.GetIpcProvider<List<string>>("PandorasBox.GetFeatures").RegisterFunc(GetFeatures);
        Svc.PluginInterface.GetIpcProvider<List<string>>("PandorasBox.GetFeaturesInternal").RegisterFunc(GetFeaturesInternal);
        Svc.PluginInterface.GetIpcProvider<string, List<string>?>("PandorasBox.GetConfigs").RegisterFunc(GetConfigs);
        Svc.PluginInterface.GetIpcProvider<string, List<string>?>("PandorasBox.GetConfigsInternal").RegisterFunc(GetConfigsInternal);
    }

    internal static void Dispose() {
        Svc.Framework.Update -= ResumeFinishedPauses;
        Svc.Framework.Update -= ForgetUndoneStateChanges;
        Svc.Framework.Update -= RefreshConfigChanges;
        ActiveConfigChanges.Clear();
        PausedUntil.Clear();
        IpcStateChanges.Clear();

        Svc.PluginInterface.GetIpcProvider<string, bool?>("PandorasBox.GetFeatureEnabled").UnregisterFunc();
        Svc.PluginInterface.GetIpcProvider<string, bool, object>("PandorasBox.SetFeatureEnabled").UnregisterAction();

        Svc.PluginInterface.GetIpcProvider<string, string, bool?>("PandorasBox.GetConfigEnabled").UnregisterFunc();
        Svc.PluginInterface.GetIpcProvider<string, string, bool, object>("PandorasBox.SetConfigEnabled").UnregisterAction();

        Svc.PluginInterface.GetIpcProvider<string, int, object>("PandorasBox.PauseFeature").UnregisterAction();

        Svc.PluginInterface.GetIpcProvider<string, bool?>("PandorasBox.GetFeatureEnabledInternal").UnregisterFunc();
        Svc.PluginInterface.GetIpcProvider<string, bool, object>("PandorasBox.SetFeatureEnabledInternal").UnregisterAction();

        Svc.PluginInterface.GetIpcProvider<string, string, bool?>("PandorasBox.GetConfigEnabledInternal").UnregisterFunc();
        Svc.PluginInterface.GetIpcProvider<string, string, bool, object>("PandorasBox.SetConfigEnabledInternal").UnregisterAction();

        Svc.PluginInterface.GetIpcProvider<string, int, object>("PandorasBox.PauseFeatureInternal").UnregisterAction();

        Svc.PluginInterface.GetIpcProvider<List<string>>("PandorasBox.GetFeatures").UnregisterFunc();
        Svc.PluginInterface.GetIpcProvider<List<string>>("PandorasBox.GetFeaturesInternal").UnregisterFunc();
        Svc.PluginInterface.GetIpcProvider<string, List<string>?>("PandorasBox.GetConfigs").UnregisterFunc();
        Svc.PluginInterface.GetIpcProvider<string, List<string>?>("PandorasBox.GetConfigsInternal").UnregisterFunc();
    }

    private static void SetConfigEnabled(string featureName, string configPropName, bool state) {
        foreach (var feature in P.Features) {
            if (feature.EnglishName == featureName) {
                var config = feature.GetType().GetProperties().FirstOrDefault(x => x.PropertyType.IsSubclassOf(typeof(FeatureConfig)))?.GetValue(feature);

                if (config == null) return;

                var prop = config.GetFoP(configPropName);

                if (prop == null) return;

                SetConfigWithoutSaving(feature, (FeatureConfig)config, configPropName, state);
            }
        }
    }

    private static bool? GetConfigEnabled(string featureName, string configPropName) {
        foreach (var feature in P.Features) {
            if (feature.EnglishName == featureName) {
                var config = feature.GetType().GetProperties().FirstOrDefault(x => x.PropertyType.IsSubclassOf(typeof(FeatureConfig)))?.GetValue(feature);

                if (config == null) return null;

                var prop = config.GetFoP(configPropName);

                if (prop == null) return null;

                return (bool?)prop;
            }
        }

        return null;
    }

    private static void SetFeatureEnabled(string featureName, bool state) {
        foreach (var feature in P.Features) {
            if (feature.EnglishName == featureName) {
                SetEnabledByIpc(feature, state);
            }
        }
    }

    // Command features are left out: they're always on, so there's nothing for another plugin to toggle.
    private static IEnumerable<BaseFeature> ToggleableFeatures => P.Features.Where(x => x.FeatureType != FeatureType.Commands);

    private static List<string> GetFeatures() => ToggleableFeatures.Select(x => x.EnglishName).ToList();

    private static List<string> GetFeaturesInternal() => ToggleableFeatures.Select(x => x.GetType().Name).ToList();

    private static List<string>? GetConfigs(string featureName) => OnOffSettingNames(P.Features.FirstOrDefault(x => x.EnglishName == featureName));

    private static List<string>? GetConfigsInternal(string internalName) => OnOffSettingNames(P.Features.FirstOrDefault(x => x.GetType().Name == internalName));

    /// <summary>The on/off settings, the only kind Get/SetConfigEnabled handle. Null for an unknown feature.</summary>
    private static List<string>? OnOffSettingNames(BaseFeature? feature) {
        if (feature == null) return null;
        var config = feature.GetType().GetProperties().FirstOrDefault(x => x.PropertyType.IsSubclassOf(typeof(FeatureConfig)))?.GetValue(feature);
        if (config == null) return [];

        var type = config.GetType();
        return type.GetFields(BindingFlags.Public | BindingFlags.Instance).Where(x => x.FieldType == typeof(bool)).Select(x => x.Name)
            .Concat(type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(x => x.PropertyType == typeof(bool) && x.CanWrite).Select(x => x.Name))
            .ToList();
    }

    private static bool? GetFeatureEnabled(string featureName) {
        foreach (var feature in P.Features) {
            if (feature.EnglishName == featureName) {
                return feature.Enabled;
            }
        }

        return null;
    }

    private static void PauseFeature(string featureName, int pauseMS) =>
        Pause(P.Features.FirstOrDefault(x => x.EnglishName == featureName), pauseMS);

    private static void SetConfigEnabledInternal(string internalName, string configPropName, bool state) {
        foreach (var feature in P.Features) {
            if (feature.GetType().Name == internalName) {
                var config = feature.GetType().GetProperties().FirstOrDefault(x => x.PropertyType.IsSubclassOf(typeof(FeatureConfig)))?.GetValue(feature);

                if (config == null) return;

                var prop = config.GetFoP(configPropName);

                if (prop == null) return;

                SetConfigWithoutSaving(feature, (FeatureConfig)config, configPropName, state);
            }
        }
    }

    private static bool? GetConfigEnabledInternal(string internalName, string configPropName) {
        foreach (var feature in P.Features) {
            if (feature.GetType().Name == internalName) {
                var config = feature.GetType().GetProperties().FirstOrDefault(x => x.PropertyType.IsSubclassOf(typeof(FeatureConfig)))?.GetValue(feature);

                if (config == null) return null;

                var prop = config.GetFoP(configPropName);

                if (prop == null) return null;

                return (bool?)prop;
            }
        }

        return null;
    }

    private static void SetFeatureEnabledInternal(string internalName, bool state) {
        foreach (var feature in P.Features) {
            if (feature.GetType().Name == internalName) {
                SetEnabledByIpc(feature, state);
            }
        }
    }

    private static bool? GetFeatureEnabledInternal(string internalName) {
        foreach (var feature in P.Features) {
            if (feature.GetType().Name == internalName) {
                return feature.Enabled;
            }
        }

        return null;
    }

    private static void PauseFeatureInternal(string internalName, int pauseMS) =>
        Pause(P.Features.FirstOrDefault(x => x.GetType().Name == internalName), pauseMS);

    private static void Pause(BaseFeature? feature, int pauseMS) {
        if (feature is not { Enabled: true }) return;
        feature.Disable();
        PausedUntil[feature] = new(DateTime.Now.AddMilliseconds(pauseMS), CallingPluginName() ?? Strings.PandoraIPC_AnotherPlugin);
    }

    private static void ResumeFinishedPauses(IFramework framework) {
        if (PausedUntil.Count == 0) return;
        // A feature the user turned back on during its pause no longer counts as paused.
        foreach (var feature in PausedUntil.Where(x => x.Value.Until <= DateTime.Now || x.Key.Enabled).Select(x => x.Key).ToList()) {
            PausedUntil.Remove(feature);
            if (!feature.Enabled && !Config.AllFeaturesPaused) feature.Enable();
        }
    }
}
