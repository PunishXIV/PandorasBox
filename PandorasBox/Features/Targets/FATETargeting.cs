using ECommons.DalamudServices;
using ECommons.GameFunctions;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using PandorasBox.FeaturesSetup;
using System.Linq;
using ECommons;
using FFXIVClientStructs.FFXIV.Client.Game;
using PandorasBox.Helpers;

namespace PandorasBox.Features.Targets;

internal class FATETargeting : Feature {
    public override string Name { get; } = "FATE Targeting Mode";
    public override string Description { get; } = "When in a FATE and able to participate (synced), automatically targets FATE associated enemies.";
    public override FeatureType FeatureType { get; } = FeatureType.Targeting;

    public override void Enable() {
        Svc.Framework.Update += Framework_Update;
        base.Enable();
    }

    private unsafe void Framework_Update(IFramework framework) {
        var fate = FateManager.Instance();
        if (fate != null && fate->CurrentFate != null && LocalPlayer?.Level < fate->FateDirector->FateLevel + 6) {
            var tar = Svc.Targets.Target;
            if (tar == null || tar.IsDead || tar.Struct()->FateId == 0 && tar.IsHostile()) {
                if (Svc.Objects.OrderBy(GameObjectHelper.GetTargetDistance).TryGetFirst(x => x.Struct()->FateId == fate->CurrentFate->FateId && x.IsHostile(), out var newTar)) {
                    Svc.Targets.Target = newTar;
                }
            }
        }
    }

    public override unsafe void DrawDebug() {
        var manager = FateManager.Instance();
        var fate = manager->CurrentFate;
        DebugTools.Check("In a FATE", fate != null, fate != null ? $"{fate->Name} (#{fate->FateId})" : null);
        if (fate == null) return;
        var level = manager->FateDirector != null ? manager->FateDirector->FateLevel : 0;
        DebugTools.Check("Low enough level to take part", LocalPlayer?.Level < level + 6, $"level {LocalPlayer?.Level}, FATE level {level}");
        var target = Svc.Targets.Target;
        DebugTools.Value("Target", DebugTools.Describe(target));
        DebugTools.Check("Target needs replacing", target == null || target.IsDead || target.Struct()->FateId == 0 && target.IsHostile());

        var enemies = Svc.Objects.Where(x => x.Struct()->FateId == fate->FateId && x.IsHostile()).OrderBy(GameObjectHelper.GetTargetDistance).ToList();
        DebugTools.Value("FATE enemies around", enemies.Count);
        DebugTools.Value("Nearest", DebugTools.Describe(enemies.FirstOrDefault()));
        DebugTools.Hint("The feature picks the nearest of these.");
        if (DebugTools.Button("Target the nearest", enemies.Count > 0))
            Svc.Targets.Target = enemies[0];
    }

    public override void Disable() {
        Svc.Framework.Update -= Framework_Update;
        base.Disable();
    }
}
