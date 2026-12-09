using PandorasBox.FeaturesSetup;

namespace PandorasBox.Features;

public abstract class Feature : BaseFeature {

}

/// <summary>
/// A feature with saved settings. The settings are loaded the first time they are read and saved when the
/// feature is disabled, so features only declare the settings class itself.
/// </summary>
public abstract class Feature<TConfig> : Feature where TConfig : FeatureConfig, new() {
    private TConfig? loadedConfig;

    public TConfig Config {
        get => loadedConfig ??= LoadConfig<TConfig>() ?? new TConfig();
        protected set => loadedConfig = value;
    }

    /// <summary>Saves the settings now. Use after changing them from code; the settings UI saves on its own.</summary>
    protected void SaveConfig() => SaveConfig(Config);

    public override void Disable() {
        // Nothing to save if the settings were never read.
        if (loadedConfig is not null) SaveConfig(loadedConfig);
        base.Disable();
    }

    internal override bool DebugReloadConfig() {
        loadedConfig = LoadConfig<TConfig>() ?? new TConfig();
        return true;
    }

    internal override bool DebugResetConfig() {
        loadedConfig = new TConfig();
        return true;
    }
}
