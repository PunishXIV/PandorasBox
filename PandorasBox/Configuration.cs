using Dalamud.Configuration;
using Dalamud.Plugin;
using System;
using System.Collections.Generic;

namespace PandorasBox;

[Serializable]
public class Configuration : IPluginConfiguration {
    public int Version { get; set; } = 0;

    public List<string> EnabledFeatures = [];

    // Every feature the user has been shown; anything not in here is marked as new. Null until the
    // first run that tracks it.
    public HashSet<string>? KnownFeatures;

    // The settings each feature had when the user last saw it; a feature with settings not in here
    // is marked as updated. Null until the first run that tracks it.
    public Dictionary<string, HashSet<string>>? KnownOptions;

    public System.Numerics.Vector4 AccentColor = new(1f, 0.451f, 0.345f, 1f); // coral #FF7358

    public bool LightMode = false;

    // Dalamud's code for the language, or null to use the one Dalamud is set to.
    public string? Language;

    public UI.UiSpacing UiSpacing = UI.UiSpacing.Comfortable;

    // Moves the cursor into the search box of a game window that one of the features added it to.
    public bool SearchBarShortcutEnabled = true;
    public Helpers.KeyChord SearchBarShortcut = new();

    // Shared by every feature's search box.
    public bool SearchUseRegex = false;
    public bool SearchCategoriesAndJobs = false;

    // Stops every feature without changing which ones are turned on.
    public bool AllFeaturesPaused = false;

    // Accessibility
    public bool HighContrast = false;
    public float HighContrastIntensity = 1f;
    public bool LargerControls = false;

    [NonSerialized]
    private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pluginInterface) {
        this.pluginInterface = pluginInterface;
    }

    public void Save() {
        pluginInterface!.SavePluginConfig(this);
    }
}
