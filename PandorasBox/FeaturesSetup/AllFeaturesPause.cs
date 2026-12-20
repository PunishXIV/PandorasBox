using ECommons.DalamudServices;
using PandorasBox.Features;
using System;
using System.Linq;
using static PandorasBox.PandorasBox;

namespace PandorasBox.FeaturesSetup;

/// <summary>Stops or restarts every feature at once, leaving which ones are turned on as they are.</summary>
internal static class AllFeaturesPause {
    public static void Set(bool isPaused) {
        Config.AllFeaturesPaused = isPaused;
        Config.Save();

        foreach (var feature in P.Features.Where(x => x.FeatureType != FeatureType.Commands)) {
            try {
                if (isPaused && feature.Enabled)
                    feature.Disable();
                else if (!isPaused && !feature.Enabled && IsTurnedOn(feature))
                    feature.Enable();
            }
            catch (Exception ex) {
                Svc.Log.Error(ex, $"Couldn't {(isPaused ? "pause" : "restart")} {feature.Name}");
            }
        }
    }

    private static bool IsTurnedOn(BaseFeature feature)
        => feature.Ready && !feature.FeatureDisabled && Config.EnabledFeatures.Contains(feature.GetType().Name);
}
