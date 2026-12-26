using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.DalamudServices;
using Dalamud.Bindings.ImGui;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using System;
using System.Linq;
using System.Numerics;
using ECommons.GameFunctions;
using Strings = PandorasBox.Resources.Features.Targets.TargetsStrings;

namespace PandorasBox.Features.Targets;

public unsafe class ActionTargeting : Feature<ActionTargeting.Configs> {
    public override string Name => Strings.ActionTargeting_Name;

    public override string Description => Strings.ActionTargeting_Description;

    public override FeatureType FeatureType => FeatureType.Targeting;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.ActionTargeting_UnsetTargetOutOfConeAlways), "", 1)]
        public bool UnsetTargetRange = false;

        [FeatureConfigOption(nameof(Strings.ActionTargeting_UnsetTargetOutOfConeInCombat))]
        public bool UnsetTargetCombat = false;

        [FeatureConfigOption(nameof(Strings.MaxDistanceYalms), "", 2, FloatMin = 0.1f, FloatMax = 30f, FloatIncrements = 0.1f, EditorSize = 300)]
        public float MaxDistance = 3f;
    }

    public override bool UseAutoConfig => false;
    public override void Enable() {
        Svc.Framework.Update += RunFeature;
        base.Enable();
    }

    private void RunFeature(IFramework framework) {
        TargetEnemy();
    }

    public unsafe void TargetEnemy() {
        var st = Svc.Targets.SoftTarget; //Store the current soft target
        if (NearestConeTarget() != null)
            Svc.Targets.Target = NearestConeTarget();
        else if (Config.UnsetTargetRange && Svc.Targets.Target != null && Svc.Targets.Target is IBattleNpc)
            Svc.Targets.Target = null;
        else if (Config.UnsetTargetCombat && Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat] && Svc.Targets.Target != null && Svc.Targets.Target is IBattleNpc)
            Svc.Targets.Target = null;
        Svc.Targets.SoftTarget = st; //Restore the soft target to what it was before because SE are weird
    }

    public bool CanConeAoe() {
        var playerObj = LocalPlayer;
        if (playerObj is null)
            return false;

        return Svc.Objects.Any(o => o.ObjectKind == ObjectKind.BattleNpc &&
                                o.Struct()->BattleNpcSubKind == FFXIVClientStructs.FFXIV.Client.Game.Object.BattleNpcSubKind.Combatant &&
                                o.IsTargetable &&
                                PointInCone(o.Position - playerObj.Position, playerObj.Rotation, 0 + o.HitboxRadius / 2) &&
                                PointInCircle(o.Position - playerObj.Position, Config.MaxDistance + o.HitboxRadius));
    }

    public IGameObject? NearestConeTarget() {
        if (CanConeAoe()) {
            var playerObj = LocalPlayer!;

            var target = Svc.Objects.OrderBy(GameObjectHelper.GetTargetDistance).First(o => o.ObjectKind == ObjectKind.BattleNpc &&
                                            o.Struct()->BattleNpcSubKind == FFXIVClientStructs.FFXIV.Client.Game.Object.BattleNpcSubKind.Combatant &&
                                            o.IsTargetable &&
                                            PointInCone(o.Position - playerObj.Position, playerObj.Rotation, 0 + o.HitboxRadius / 2) &&
                                            PointInCircle(o.Position - playerObj.Position, Config.MaxDistance + o.HitboxRadius));

            return target;
        }

        return null;
    }

    public static bool PointInCone(Vector3 offsetFromOrigin, Vector3 direction, float halfAngle) {
        return Vector3.Dot(Vector3.Normalize(offsetFromOrigin), direction) >= MathF.Cos(halfAngle);
    }
    public static bool PointInCone(Vector3 offsetFromOrigin, float direction, float halfAngle) {
        return PointInCone(offsetFromOrigin, DirectionToVec3(direction), halfAngle);
    }

    public static Vector3 DirectionToVec3(float direction) {
        return new(MathF.Sin(direction), 0, MathF.Cos(direction));
    }

    public static bool PointInCircle(Vector3 offsetFromOrigin, float radius) {
        return offsetFromOrigin.LengthSquared() <= radius * radius;
    }

    public override void DrawDebug() {
        DebugTools.Check("An enemy is in the cone", CanConeAoe());
        DebugTools.Value("Would target", DebugTools.Describe(NearestConeTarget()));
        DebugTools.Value("Current target", DebugTools.Describe(Svc.Targets.Target));
        if (DebugTools.Button("Run the targeting now")) TargetEnemy();

        var player = LocalPlayer;
        if (player == null) return;
        var range = Config.MaxDistance + 10f;
        DebugTools.Group($"Enemies within {range:0}y");
        var enemies = Svc.Objects.Where(o => o.ObjectKind == ObjectKind.BattleNpc
            && o.Struct()->BattleNpcSubKind == FFXIVClientStructs.FFXIV.Client.Game.Object.BattleNpcSubKind.Combatant
            && o.IsTargetable && GameObjectHelper.GetTargetDistance(o) <= range)
            .OrderBy(GameObjectHelper.GetTargetDistance).ToList();
        if (enemies.Count == 0) {
            DebugTools.Hint("None.");
            return;
        }
        using var table = DebugTools.Table("###enemies", enemies.Count, "Enemy", "Distance", "In the cone", "In range");
        if (!table) return;
        foreach (var o in enemies)
            DebugTools.Row(o.Name.TextValue, $"{GameObjectHelper.GetTargetDistance(o):0.0}y",
                PointInCone(o.Position - player.Position, player.Rotation, o.HitboxRadius / 2),
                PointInCircle(o.Position - player.Position, Config.MaxDistance + o.HitboxRadius));
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        base.Disable();
    }

    protected override DrawConfigDelegate DrawConfigTree => (ref bool hasChanged) => {
        ImGui.PushItemWidth(300);
        if (ImGui.SliderFloat(Strings.MaxDistanceYalms, ref Config.MaxDistance, 0.1f, 30f, "%.1f")) hasChanged = true;

        if (ImGui.RadioButton(Strings.ActionTargeting_DontUnsetTarget, !Config.UnsetTargetRange && !Config.UnsetTargetCombat)) {
            Config.UnsetTargetRange = false;
            Config.UnsetTargetCombat = false;
            hasChanged = true;
        }
        if (ImGui.RadioButton(Strings.ActionTargeting_UnsetTargetOutOfConeAlways, Config.UnsetTargetRange)) {
            Config.UnsetTargetRange = true;
            Config.UnsetTargetCombat = false;
            hasChanged = true;
        }
        if (ImGui.RadioButton(Strings.ActionTargeting_UnsetTargetOutOfConeInCombat, Config.UnsetTargetCombat)) {
            Config.UnsetTargetRange = false;
            Config.UnsetTargetCombat = true;
            hasChanged = true;
        }
    };
}
