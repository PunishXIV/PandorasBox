using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using Dalamud.Interface.Utility.Raii;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Fate;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using System;
using System.IO;
using System.Linq;
using PlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;
using Strings = PandorasBox.Resources.Features.Actions.ActionsStrings;

namespace PandorasBox.Features.Actions;

public unsafe class AutoMount : Feature<AutoMount.Configs> {
    public override string Name => Strings.AutoMount_Name;

    public override string Description => Strings.AutoMount_Description;

    public override FeatureType FeatureType => FeatureType.Actions;

    public class Configs : FeatureConfig {
        public uint SelectedMount = 0;
        public bool JumpAfterMount = false;
        public bool ExcludeHousing = false;

        public bool AfterCombat = false;
        public float CombatDelay = 0.1f;
        public bool DisableInFates = true;

        public bool AfterGathering = false;
        public float GatheringDelay = 0.1f;
        public bool UseOnIsland = false;
        public bool MoveAfterMount = false;
        public bool DisableAfterFishing = false;

        public bool OnZoneChange = false;
        public float ZoneChangeDelay = 0.1f;

        public bool AfterNpc = false;
        public float NpcDelay = 0.1f;
        public bool NpcInSanctuaries = false;

        public bool AfterObject = false;
        public float ObjectDelay = 0.1f;
        public bool ObjectInSanctuaries = false;

        public bool OnMove = false;
        public float MoveDelay = 0.1f;
        public bool MoveInSanctuaries = false;
        public bool MoveDisableInFates = true;
    }

    private enum Trigger {
        Combat,
        Gathering,
        ZoneChange,
        Npc,
        Object,
        Move,
    }

    public override bool UseAutoConfig => false;

    // Fishing with a rod counts as gathering too, but there is no node to move on from. Spearfishing
    // never sets the Fishing condition, so it is unaffected.
    private bool wasFishing;

    public override void Setup() {
        MigrateSeparateFeatures();
        base.Setup();
    }

    public override void Enable() {
        Svc.Condition.ConditionChange += OnConditionChange;
        Svc.ClientState.TerritoryChanged += OnTerritoryChanged;
        Svc.Framework.Update += CheckMovement;
        base.Enable();
    }

    private Trigger debugTrigger = Trigger.Move;

    public override void DrawDebug() {
        DebugTools.Group("What it is tracking");
        DebugTools.Value("Was moving last frame", wasMoving);
        DebugTools.Value("Fished during this gathering", wasFishing);
        DebugTools.Value("Last dismount", lastDismount);
        DebugTools.Value("Last interaction ended", lastInteractionEnded);
        DebugTools.Value("Interaction object kind", interactionTargetKind);
        DebugTools.Value("Running event's object kind", GetInteractionObjectKind());

        DebugTools.Group("Whether it can mount here");
        var hasTerritory = Svc.Data.GetExcelSheet<TerritoryType>().TryGetRow(Svc.ClientState.TerritoryType, out var territory);
        DebugTools.Check("Zone allows mounts", hasTerritory && territory.Mount);
        DebugTools.Check("Not left out as housing", !(Config.ExcludeHousing && hasTerritory && IsHousing(territory)));
        DebugTools.Check("Not in an interaction or cutscene", !InInteraction);
        DebugTools.Check("Not in a FATE", FateManager.Instance()->CurrentFate == null);
        DebugTools.Check("Outside a sanctuary", !InSanctuary);
        DebugTools.Condition(ConditionFlag.InCombat, false);
        DebugTools.Condition(ConditionFlag.Mounted, false);

        DebugTools.Group("Mount");
        if (Config.SelectedMount > 0)
            DebugTools.Action(ActionType.Mount, Config.SelectedMount);
        DebugTools.Action(ActionType.GeneralAction, 9, label: "Mount Roulette (general action 9)");

        DebugTools.Group("Run it by hand");
        DebugTools.Enum("Trigger", ref debugTrigger);
        if (DebugTools.Button("Queue a mount for this trigger", tooltip: "The same steps as the real trigger, with its delay and the jump or auto-move after."))
            QueueMount(debugTrigger);
    }

    public override void Disable() {
        Svc.Condition.ConditionChange -= OnConditionChange;
        Svc.ClientState.TerritoryChanged -= OnTerritoryChanged;
        Svc.Framework.Update -= CheckMovement;
        base.Disable();
    }

    private void OnConditionChange(ConditionFlag flag, bool value) {
        if (flag == ConditionFlag.Fishing && value)
            wasFishing = true;

        if (flag == ConditionFlag.Mounted && !value)
            lastDismount = DateTime.Now;

        // NPCs and objects give the same conditions, so what the event is running on is the only thing
        // that tells them apart. Read at the start as well, since it can be cleared by the time it ends.
        if (flag is ConditionFlag.OccupiedInQuestEvent or ConditionFlag.OccupiedInEvent or ConditionFlag.Occupied33)
            interactionTargetKind ??= GetInteractionObjectKind();

        if (value) return;

        switch (flag) {
            case ConditionFlag.InCombat:
                if (Config.AfterCombat)
                    QueueMount(Trigger.Combat);
                break;

            case ConditionFlag.Gathering:
                var fished = wasFishing || Svc.Condition[ConditionFlag.Fishing];
                wasFishing = false;
                if (Config.AfterGathering && !(fished && Config.DisableAfterFishing))
                    QueueMount(Trigger.Gathering);
                break;

            // Talking to an NPC, picking up a quest item and similar interactions.
            case ConditionFlag.OccupiedInQuestEvent:
            case ConditionFlag.OccupiedInEvent:
            case ConditionFlag.Occupied33:
                // Island Sanctuary gathering is an event rather than a gathering node.
                if (flag == ConditionFlag.OccupiedInQuestEvent && Config.AfterGathering && Config.UseOnIsland && InIslandSanctuary())
                    QueueMount(Trigger.Gathering);
                else
                    QueueInteractionMount(interactionTargetKind);
                interactionTargetKind = null;
                break;
        }
    }

    private static bool InInteraction =>
        Svc.Condition[ConditionFlag.OccupiedInQuestEvent]
        || Svc.Condition[ConditionFlag.OccupiedInEvent]
        || Svc.Condition[ConditionFlag.Occupied33]
        || Svc.Condition[ConditionFlag.OccupiedInCutSceneEvent]
        || Svc.Condition[ConditionFlag.WatchingCutscene];

    private ObjectKind? interactionTargetKind;

    // The object the running event belongs to, as the game tracks it. Falls back to the target, which
    // the game keeps on that object for as long as the event runs.
    private static ObjectKind? GetInteractionObjectKind() {
        var eventFramework = EventFramework.Instance();
        if (eventFramework != null && eventFramework->EventState1.EventId != 0) {
            var obj = Svc.Objects.SearchById(eventFramework->EventState1.ObjectId);
            if (obj != null && obj.Address != (LocalPlayer?.Address ?? nint.Zero))
                return obj.ObjectKind;
        }

        return Svc.Targets.Target?.ObjectKind;
    }

    // One interaction can clear several of the conditions above at once; only the first is acted on.
    private DateTime lastInteractionEnded = DateTime.MinValue;

    private void QueueInteractionMount(ObjectKind? targetKind) {
        // Nothing targeted means it wasn't started by talking to or using something.
        if (targetKind is null) return;

        var isNpc = targetKind is ObjectKind.EventNpc or ObjectKind.BattleNpc or ObjectKind.Companion or ObjectKind.Retainer or ObjectKind.Pc;

        if (DateTime.Now < lastInteractionEnded.AddSeconds(1)) return;
        lastInteractionEnded = DateTime.Now;

        var enabled = isNpc ? Config.AfterNpc : Config.AfterObject;
        var inSanctuaries = isNpc ? Config.NpcInSanctuaries : Config.ObjectInSanctuaries;

        if (!enabled) return;
        if (Svc.Condition[ConditionFlag.InCombat]) return;
        if (!inSanctuaries && InSanctuary) return;

        QueueMount(isNpc ? Trigger.Npc : Trigger.Object);
    }

    private bool wasMoving;

    // Getting off a mount briefly reads as standing still, so carrying on moving afterwards looks like
    // setting off again. Movement that starts this soon after a dismount is ignored.
    private const int DismountGraceMs = 2000;
    private DateTime lastDismount = DateTime.MinValue;

    // Fires once each time the player sets off on foot, not continuously while they keep moving.
    private void CheckMovement(IFramework framework) {
        var moving = LocalPlayer != null && IsMoving();
        var started = moving && !wasMoving;
        wasMoving = moving;

        if (!started || !Config.OnMove) return;
        if (DateTime.Now < lastDismount.AddMilliseconds(DismountGraceMs)) return;
        if (TaskManager.IsBusy) return;
        if (Svc.Condition[ConditionFlag.Mounted] || Svc.Condition[ConditionFlag.InCombat] || InInteraction) return;
        if (Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51]) return;
        if (!Config.MoveInSanctuaries && InSanctuary) return;
        if (Config.MoveDisableInFates && FateManager.Instance()->CurrentFate != null) return;
        if (!Svc.Data.GetExcelSheet<TerritoryType>().TryGetRow(Svc.ClientState.TerritoryType, out var territory) || !territory.Mount) return;
        if (Config.ExcludeHousing && IsHousing(territory)) return;

        QueueMount(Trigger.Move);
    }

    private void OnTerritoryChanged(uint territoryId) {
        if (!Config.OnZoneChange) return;
        if (!Svc.Data.GetExcelSheet<TerritoryType>().TryGetRow(territoryId, out var territory) || !territory.Mount) return;

        if (Config.ExcludeHousing && IsHousing(territory)) {
            // Drops a mount still pending from the zone just left.
            TaskManager.Abort();
            return;
        }

        QueueMount(Trigger.ZoneChange);
    }

    // The game takes a moment after combat ends before it will accept a mount, so the user's delay
    // for that trigger starts counting from here rather than from the instant combat drops.
    private const int CombatGraceMs = 500;

    private void QueueMount(Trigger trigger) {
        switch (trigger) {
            case Trigger.Combat:
                TaskManager.Enqueue(() => !Svc.Condition[ConditionFlag.InCombat]);
                break;
            case Trigger.ZoneChange:
                TaskManager.Enqueue(() => !Svc.Condition[ConditionFlag.BetweenAreas]);
                break;
            case Trigger.Npc:
            case Trigger.Object:
                // One conversation often runs straight into another, or into a cutscene.
                TaskManager.Enqueue(() => !InInteraction);
                break;
        }

        var delay = trigger switch {
            Trigger.Combat => Config.CombatDelay,
            Trigger.Gathering => Config.GatheringDelay,
            Trigger.Npc => Config.NpcDelay,
            Trigger.Object => Config.ObjectDelay,
            Trigger.Move => Config.MoveDelay,
            _ => Config.ZoneChangeDelay,
        };

        var graceMs = trigger == Trigger.Combat ? CombatGraceMs : 0;
        TaskManager.EnqueueDelay(graceMs + (int)(delay * 1000));

        // The step only finishes once the player is actually mounted, so it gets the attempt window
        // plus time for the mount to complete.
        DateTime? attemptsEnd = null;
        TaskManager.EnqueueWithTimeout(() => {
            attemptsEnd ??= DateTime.Now.AddMilliseconds(AttemptWindowMs);
            return TryMount(trigger, DateTime.Now < attemptsEnd);
        }, AttemptWindowMs + MountCompletionMs);
        TaskManager.Enqueue(() => AfterMount(trigger));
    }

    private const int AttemptWindowMs = 3000;
    private const int MountCompletionMs = 2500;

    /// <summary>Done only when the player is mounted. Until then it keeps asking for the mount while <paramref name="canAttempt"/> is set.</summary>
    private bool? TryMount(Trigger trigger, bool canAttempt) {
        if (LocalPlayer is not { } player) return false;
        if (Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51]) return false;
        if (Svc.Condition[ConditionFlag.Mounted]) return true;

        // Already getting on, or busy with another cast: wait rather than press again.
        if (Svc.Condition[ConditionFlag.Mounting] || Svc.Condition[ConditionFlag.Mounting71] || player.IsCasting) return false;
        if (!canAttempt) return false;

        if (!Svc.Data.GetExcelSheet<TerritoryType>().TryGetRow(Svc.ClientState.TerritoryType, out var territory) || !territory.Mount)
            return false;

        if (Config.ExcludeHousing && IsHousing(territory)) {
            TaskManager.Abort();
            return false;
        }

        if (trigger == Trigger.Combat) {
            if (Svc.Condition[ConditionFlag.InCombat]) return false;
            if (Config.DisableInFates && FateManager.Instance()->CurrentFate != null) return false;
        }

        if (trigger is Trigger.Npc or Trigger.Object or Trigger.Move && InInteraction) return false;
        if (trigger == Trigger.Move) {
            if (Svc.Condition[ConditionFlag.InCombat]) return false;
            if (Config.MoveDisableInFates && FateManager.Instance()->CurrentFate != null) return false;
        }

        if (Config.SelectedMount > 0) {
            if (GetActionStatus(ActionType.Mount, Config.SelectedMount) != 0) return false;
            UseAction(ActionType.Mount, Config.SelectedMount);
        }
        else {
            // Mount roulette.
            if (GetActionStatus(ActionType.GeneralAction, 9) != 0) return false;
            UseAction(ActionType.GeneralAction, 9);
        }

        // The game can accept the request and still not mount, so this isn't done until Mounted is set.
        return false;
    }

    private void AfterMount(Trigger trigger) {
        var gathering = trigger == Trigger.Gathering;

        // A fisher finishing a spearfishing node is underwater, where jumping does nothing useful.
        var skipJump = gathering && LocalPlayer?.ClassJob.RowId == 18;

        if (Config.JumpAfterMount && !skipJump && ZoneHasFlight()) {
            TaskManager.EnqueueWithTimeout(() => Svc.Condition[ConditionFlag.Mounted], 5000);
            TaskManager.EnqueueDelay(50);
            TaskManager.Enqueue(() => UseAction(ActionType.GeneralAction, 2));

            // After gathering the second jump is only sent for the control scheme that needs it; the
            // other triggers have always sent both.
            Svc.GameConfig.TryGet(Dalamud.Game.Config.UiControlOption.FlyingControlType, out uint flyingControlType);
            if (!gathering || flyingControlType == 1) {
                TaskManager.EnqueueDelay(50);
                TaskManager.Enqueue(() => UseAction(ActionType.GeneralAction, 2));
            }
        }

        if (gathering && Config.MoveAfterMount) {
            TaskManager.EnqueueWithTimeout(() => Svc.Condition[ConditionFlag.Mounted], 5000);
            TaskManager.EnqueueWithTimeout(() => Svc.Condition[ConditionFlag.InFlight] || Svc.Condition[ConditionFlag.Diving], 3000);
            TaskManager.Enqueue(() => AutoMove.Set(true));
        }
    }

    private static bool IsHousing(TerritoryType territory) => territory.Bg.ToString().Contains("/hou/");

    protected override DrawConfigDelegate DrawConfigTree => (ref bool hasChanged) => {
        ImGui.PushItemWidth(300);

        var ps = PlayerState.Instance();
        var preview = Svc.Data.GetExcelSheet<Mount>().TryGetRow(Config.SelectedMount, out var selectedMount)
            ? selectedMount.Singular.ExtractText().ToTitleCase()
            : string.Empty;

        if (ImGui.BeginCombo(Strings.AutoMount_SelectMount, preview)) {
            if (ImGui.Selectable("##noMount", Config.SelectedMount == 0)) {
                Config.SelectedMount = 0;
                hasChanged = true;
            }

            foreach (var mount in Svc.Data.GetExcelSheet<Mount>().OrderBy(x => x.Singular.ExtractText())) {
                if (!ps->IsMountUnlocked(mount.RowId)) continue;

                if (ImGui.Selectable(mount.Singular.ExtractText().ToTitleCase(), Config.SelectedMount == mount.RowId)) {
                    Config.SelectedMount = mount.RowId;
                    hasChanged = true;
                }
            }

            ImGui.EndCombo();
        }

        hasChanged |= ImGui.Checkbox(Strings.AutoMount_JumpAfterMounting, ref Config.JumpAfterMount);
        hasChanged |= ImGui.Checkbox(Strings.ExcludeHousingZones, ref Config.ExcludeHousing);

        ImGui.Separator();

        hasChanged |= ImGui.Checkbox(Strings.AutoMount_MountAfterCombat, ref Config.AfterCombat);
        if (Config.AfterCombat) {
            using var _ = ImRaii.PushIndent();
            hasChanged |= ImGui.SliderFloat($"{Strings.SetDelaySeconds}##Combat", ref Config.CombatDelay, 0.1f, 10f, "%.1f");
            hasChanged |= ImGui.Checkbox(Strings.AutoMount_DisableInFates, ref Config.DisableInFates);
        }

        hasChanged |= ImGui.Checkbox(Strings.AutoMount_MountAfterGathering, ref Config.AfterGathering);
        if (Config.AfterGathering) {
            using var _ = ImRaii.PushIndent();
            hasChanged |= ImGui.SliderFloat($"{Strings.SetDelaySeconds}##Gathering", ref Config.GatheringDelay, 0.1f, 10f, "%.1f");
            hasChanged |= ImGui.Checkbox(Strings.AutoMount_UseOnIslandSanctuary, ref Config.UseOnIsland);
            hasChanged |= ImGui.Checkbox(Strings.AutoMount_StartMovingAfterMounting, ref Config.MoveAfterMount);
            hasChanged |= ImGui.Checkbox(Strings.AutoMount_DisableAfterFishing, ref Config.DisableAfterFishing);
        }

        hasChanged |= ImGui.Checkbox(Strings.AutoMount_MountOnZoneChange, ref Config.OnZoneChange);
        if (Config.OnZoneChange) {
            using var _ = ImRaii.PushIndent();
            hasChanged |= ImGui.SliderFloat($"{Strings.SetDelaySeconds}##ZoneChange", ref Config.ZoneChangeDelay, 0.1f, 10f, "%.1f");
        }

        hasChanged |= ImGui.Checkbox(Strings.AutoMount_MountAfterTalkingToNPCs, ref Config.AfterNpc);
        if (Config.AfterNpc) {
            using var _ = ImRaii.PushIndent();
            hasChanged |= ImGui.SliderFloat($"{Strings.SetDelaySeconds}##Npc", ref Config.NpcDelay, 0.1f, 10f, "%.1f");
            hasChanged |= ImGui.Checkbox($"{Strings.AutoMount_AlsoInTownsAndSanctuaries}##Npc", ref Config.NpcInSanctuaries);
        }

        hasChanged |= ImGui.Checkbox(Strings.AutoMount_MountAfterInteractingWithObjects, ref Config.AfterObject);
        if (Config.AfterObject) {
            using var _ = ImRaii.PushIndent();
            hasChanged |= ImGui.SliderFloat($"{Strings.SetDelaySeconds}##Object", ref Config.ObjectDelay, 0.1f, 10f, "%.1f");
            hasChanged |= ImGui.Checkbox($"{Strings.AutoMount_AlsoInTownsAndSanctuaries}##Object", ref Config.ObjectInSanctuaries);
        }

        hasChanged |= ImGui.Checkbox(Strings.AutoMount_MountWhenYouStartMoving, ref Config.OnMove);
        if (Config.OnMove) {
            using var _ = ImRaii.PushIndent();
            hasChanged |= ImGui.SliderFloat($"{Strings.SetDelaySeconds}##Move", ref Config.MoveDelay, 0.1f, 10f, "%.1f");
            hasChanged |= ImGui.Checkbox($"{Strings.AutoMount_AlsoInTownsAndSanctuaries}##Move", ref Config.MoveInSanctuaries);
            hasChanged |= ImGui.Checkbox($"{Strings.AutoMount_DisableInFates}##Move", ref Config.MoveDisableInFates);
        }
    };

    #region Migration from the three separate auto-mount features

    private const string OldCombatKey = "AutoMountCombat";
    private const string OldGatheringKey = "AutoMountGathering";
    private const string OldZoneChangeKey = "AutoMountZoneChange";

    private class OldConfigs : FeatureConfig {
        public float ThrottleF = 0.1f;
        public uint SelectedMount = 0;
        public bool JumpAfterMount = false;
        public bool ExcludeHousing = false;
        public bool DisableInFates = true;
        public bool UseOnIsland = false;
        public bool MoveAfterMount = false;
        public bool DisableAfterFishing = false;
    }

    // Runs before the plugin decides which features to enable. Carries the old features' enabled state
    // and settings over once; the old files are left where they are.
    private void MigrateSeparateFeatures() {
        string[] oldKeys = [OldCombatKey, OldGatheringKey, OldZoneChangeKey];
        var enabledBefore = oldKeys.Where(config!.EnabledFeatures.Contains).ToList();

        if (enabledBefore.Count > 0) {
            config!.EnabledFeatures.RemoveAll(oldKeys.Contains);
            if (!config!.EnabledFeatures.Contains(Key))
                config!.EnabledFeatures.Add(Key);
            config!.Save();
        }

        var configDirectory = Svc.PluginInterface.GetPluginConfigDirectory();
        if (File.Exists(Path.Combine(configDirectory, Key + ".json"))) return;

        var combat = LoadConfig<OldConfigs>(OldCombatKey);
        var gathering = LoadConfig<OldConfigs>(OldGatheringKey);
        var zoneChange = LoadConfig<OldConfigs>(OldZoneChangeKey);
        if (combat is null && gathering is null && zoneChange is null) return;

        // The mount, jump and housing settings are shared now, so they come from whichever old feature
        // was switched on, falling back to any that had settings saved.
        (string Key, OldConfigs? Config)[] old = [(OldCombatKey, combat), (OldGatheringKey, gathering), (OldZoneChangeKey, zoneChange)];
        var shared = old.FirstOrDefault(x => x.Config is not null && enabledBefore.Contains(x.Key)).Config
            ?? old.First(x => x.Config is not null).Config!;

        var migrated = new Configs {
            SelectedMount = shared.SelectedMount,
            JumpAfterMount = shared.JumpAfterMount,
            ExcludeHousing = shared.ExcludeHousing,

            AfterCombat = enabledBefore.Contains(OldCombatKey),
            AfterGathering = enabledBefore.Contains(OldGatheringKey),
            OnZoneChange = enabledBefore.Contains(OldZoneChangeKey),
        };

        if (combat is not null) {
            migrated.CombatDelay = combat.ThrottleF;
            migrated.DisableInFates = combat.DisableInFates;
        }

        if (gathering is not null) {
            migrated.GatheringDelay = gathering.ThrottleF;
            migrated.UseOnIsland = gathering.UseOnIsland;
            migrated.MoveAfterMount = gathering.MoveAfterMount;
            migrated.DisableAfterFishing = gathering.DisableAfterFishing;
        }

        if (zoneChange is not null)
            migrated.ZoneChangeDelay = zoneChange.ThrottleF;

        SaveConfig(migrated);
    }

    #endregion
}
