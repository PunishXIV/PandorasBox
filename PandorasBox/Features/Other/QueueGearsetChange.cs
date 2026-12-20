using PandorasBox.Helpers;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using PandorasBox.FeaturesSetup;

namespace PandorasBox.Features.Other;

internal unsafe class QueueGearsetChange : Feature<QueueGearsetChange.Configs> {
    public override string Name => "Queue Blocked Gearset Changes";

    public override string Description => "If a gearset can't be equipped yet (in combat, casting, or during the short job change lockout after combat), it's remembered and equipped as soon as it's allowed. Changing zone clears the queue.";

    public override FeatureType FeatureType => FeatureType.Other;

    public override bool UseAutoConfig => true;

    public class Configs : FeatureConfig {
        // In combat, nothing is queued and anything already queued is dropped.
        [FeatureConfigOption("Only queue out of combat")]
        public bool OnlyOutOfCombat = false;
    }

    // Permission sheet row the client checks against active conditions (e.g. InCombat) before sending a gearset equip.
    private const uint GearsetChangePermission = 109;

    // ActionManager+0x7F0: float countdown, set to 5s when the InCombat condition toggles and by Character.CompleteCast.
    // The class/job change check in the equip path refuses while it's > 0.
    private const int JobChangeLockoutOffset = 0x7F0;

    private Hook<RaptureGearsetModule.Delegates.EquipGearsetInternal>? equipHook;

    private int? queuedGearset;
    private byte queuedGlamourPlate;

    private static float JobChangeLockout => *(float*)((byte*)ActionManager.Instance() + JobChangeLockoutOffset);

    private bool QueueingDisabled => Config.OnlyOutOfCombat && Svc.Condition[ConditionFlag.InCombat];

    // Re-equipping the current gearset is a no-op unless a glamour plate is being applied.
    private static bool IsAlreadyEquipped(RaptureGearsetModule* module, int gearsetId, byte glamourPlateId)
        => gearsetId == module->CurrentGearsetIndex && glamourPlateId == 0;

    // Callers must check IsValidGearset first.
    private static bool IsBlocked(RaptureGearsetModule* module, int gearsetId) {
        if (!Conditions.Instance()->HasPermission(GearsetChangePermission) || Svc.Condition[ConditionFlag.Casting])
            return true;

        var isJobChange = LocalPlayer is { } player && module->GetGearset(gearsetId)->ClassJob != player.ClassJob.RowId;
        return isJobChange && JobChangeLockout > 0;
    }

    private int EquipDetour(RaptureGearsetModule* module, int gearsetId, byte glamourPlateId) {
        if (IsAlreadyEquipped(module, gearsetId, glamourPlateId))
            return 0;

        if (!QueueingDisabled && module->IsValidGearset(gearsetId) && IsBlocked(module, gearsetId)) {
            queuedGearset = gearsetId;
            queuedGlamourPlate = glamourPlateId;
            Svc.Chat.Print($"Gearset {gearsetId + 1} ({module->GetGearset(gearsetId)->NameString}) queued. It will be equipped once gearset changes are allowed.");
            return 0;
        }

        // Equipping something else directly replaces whatever was waiting.
        queuedGearset = null;
        return equipHook!.Original(module, gearsetId, glamourPlateId);
    }

    private void OnUpdate(IFramework framework) {
        if (queuedGearset is not { } gearsetId || LocalPlayer is null) return;

        var module = RaptureGearsetModule.Instance();
        if (module == null) return;

        if (QueueingDisabled || !module->IsValidGearset(gearsetId) || IsAlreadyEquipped(module, gearsetId, queuedGlamourPlate)) {
            queuedGearset = null;
            return;
        }

        if (IsBlocked(module, gearsetId)) return;

        queuedGearset = null;
        equipHook!.Original(module, gearsetId, queuedGlamourPlate);
    }

    private void OnTerritoryChanged(uint territoryId) => queuedGearset = null;

    public override void Enable() {
        equipHook ??= GameHooks.FromAddress<RaptureGearsetModule.Delegates.EquipGearsetInternal>((nint)RaptureGearsetModule.MemberFunctionPointers.EquipGearsetInternal, EquipDetour);
        equipHook.Enable();
        Svc.Framework.Update += OnUpdate;
        Svc.ClientState.TerritoryChanged += OnTerritoryChanged;
        base.Enable();
    }

    public override void Disable() {
        equipHook?.Disable();
        Svc.Framework.Update -= OnUpdate;
        Svc.ClientState.TerritoryChanged -= OnTerritoryChanged;
        queuedGearset = null;
        base.Disable();
    }

    public override void Dispose() {
        equipHook?.Dispose();
        base.Dispose();
    }

    public override void DrawDebug() {
        DebugTools.Value("Queued gearset", queuedGearset is { } id ? $"{id + 1}" : "none");
        if (ActionManager.Instance() != null) {
            DebugTools.Value("Job change lockout left", $"{JobChangeLockout:0.00}s");
            DebugTools.SameLine();
            if (DebugTools.Button("Set to 20"))
                *(float*)((byte*)ActionManager.Instance() + JobChangeLockoutOffset) = 20;
        }
        if (Conditions.Instance() != null)
            DebugTools.Check("Conditions allow gearset changes", Conditions.Instance()->HasPermission(GearsetChangePermission), "Permission row 109");
        DebugTools.Check("Not casting", !Svc.Condition[ConditionFlag.Casting]);
        DebugTools.Check("Queueing allowed right now", !QueueingDisabled, Config.OnlyOutOfCombat ? "only out of combat" : "any time");
        if (queuedGearset != null && DebugTools.Button("Clear queue"))
            queuedGearset = null;
    }
}
