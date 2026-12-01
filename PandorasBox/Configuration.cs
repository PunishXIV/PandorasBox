using Dalamud.Configuration;
using Dalamud.Plugin;
using System;
using System.Collections.Generic;

namespace PandorasBox;

[Serializable]
public class Configuration : IPluginConfiguration {
    public int Version { get; set; } = 0;

    public List<string> EnabledFeatures = [];

    public System.Numerics.Vector4 AccentColor = new(1f, 0.451f, 0.345f, 1f); // coral #FF7358

    [NonSerialized]
    private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pluginInterface) {
        this.pluginInterface = pluginInterface;
    }

    public void Save() {
        pluginInterface!.SavePluginConfig(this);
    }
}
