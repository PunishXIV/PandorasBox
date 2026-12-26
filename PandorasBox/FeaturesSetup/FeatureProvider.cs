using ECommons.DalamudServices;
using PandorasBox.FeaturesSetup;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace PandorasBox.Features;

public class FeatureProvider(Assembly assembly) : IDisposable {
    public bool Disposed { get; protected set; } = false;

    public List<BaseFeature> Features { get; } = [];

    public Assembly Assembly { get; init; } = assembly;

    public virtual void LoadFeatures() {
        foreach (var t in Assembly.GetTypes().Where(x => x.IsSubclassOf(typeof(Feature)) && !x.IsAbstract)) {
            try {
                var feature = (Feature)Activator.CreateInstance(t)!;
                feature.InterfaceSetup(P, Svc.PluginInterface, Config, this);
                feature.Setup();
                if (feature.Ready && Config.EnabledFeatures.Contains(t.Name) && !Config.AllFeaturesPaused || feature.FeatureType == FeatureType.Commands) {
                    if (!feature.FeatureDisabled)
                        feature.Enable();
                }

                Features.Add(feature);
            }
            catch (Exception ex) {
                Svc.Log.Error(ex, $"Feature not loaded: {t.Name}");
            }
        }
    }

    /// <summary>Turns every running feature off and on again.</summary>
    public void RestartFeatures() {
        foreach (var feature in Features.Where(x => x.Enabled || x.FeatureType == FeatureType.Commands)) {
            try {
                feature.Disable();
                feature.Enable();
            }
            catch (Exception ex) {
                Svc.Log.Error(ex, $"Couldn't restart {feature.EnglishName}");
            }
        }
    }

    public void UnloadFeatures() {
        foreach (var t in Features) {
            if (t.Enabled || t.FeatureType == FeatureType.Commands) {
                try {
                    t.Disable();
                }
                catch (Exception ex) {
                    Svc.Log.Error(ex, $"Cannot disable {t.Name}");
                }
            }
        }
        Features.Clear();
    }

    public void Dispose() {
        GC.SuppressFinalize(this);
        UnloadFeatures();
        Disposed = true;
    }
}
