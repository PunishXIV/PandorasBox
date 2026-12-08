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

    public UI.UiSpacing UiSpacing = UI.UiSpacing.Comfortable;

    [NonSerialized]
    private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pluginInterface) {
        this.pluginInterface = pluginInterface;
    }

    public void Save() {
        pluginInterface!.SavePluginConfig(this);
    }
}
