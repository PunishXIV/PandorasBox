using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using System;
using System.Linq;
using System.Numerics;
using static ECommons.GenericHelpers;
using Strings = PandorasBox.Resources.Features.Targets.TargetsStrings;

namespace PandorasBox.Features.Targets;

public unsafe class AutoOpenChests : Feature<AutoOpenChests.Configs> {
    public override string Name => Strings.AutoOpenChests_Name;

    public override string Description => Strings.AutoOpenChests_Description;

    public override FeatureType FeatureType => FeatureType.Targeting;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.AutoOpenChests_ImmediatelyCloseLootWindowAfterOpening), "", 1)]
        public bool CloseLootWindow = false;

        [FeatureConfigOption(nameof(Strings.AutoOpenChests_OpenChestsInHighEndDuties), "", 2)]
        public bool OpenInHighEndDuty = false;
    }

    public override bool UseAutoConfig => true;

    public override void Enable() {
        Svc.Framework.Update += RunFeature;
        Svc.Chat.LogMessage += OnLogMessage;
        base.Enable();
    }

    private static readonly DateTime NextOpenTime = DateTime.Now;

    // A chest can take a moment to register as opened; don't interact with the same one again straight away.
    private ulong lastChestId;
    private DateTime lastChestRetryTime = DateTime.MinValue;

    // "Now is not the time for that!", the reply to opening a treasure hunt coffer that is still locked
    // (its guardians are alive, or it belongs to another party).
    private const uint NotTheTimeLogMessage = 3757;

    // A coffer that answered with the message above. It is left alone while in combat, and for a while
    // after, so it isn't targeted over and over during the fight.
    private ulong lockedChestId;
    private DateTime lockedChestRetryTime = DateTime.MinValue;

    private void OnLogMessage(ILogMessage message) {
        // The message is a generic one, so only count it when it follows one of our own attempts.
        if (message.LogMessageId != NotTheTimeLogMessage) return;
        if (lastChestId == 0 || DateTime.Now > lastChestRetryTime) return;

        lockedChestId = lastChestId;
        lockedChestRetryTime = DateTime.Now.AddSeconds(30);
    }

    private bool IsLockedOut(ulong chestId, FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure* chest) {
        var inCombat = Svc.Condition[ConditionFlag.InCombat];

        // A treasure hunt coffer can't be looted until the fight it started is over.
        if (inCombat && chest->CofferKind == FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure.TreasureKind.TreasureHunt)
            return true;

        return chestId == lockedChestId && (inCombat || DateTime.Now < lockedChestRetryTime);
    }

    private void RunFeature(IFramework framework) {
        CloseWindow();

        if (!EzThrottler.Throttle("ChestThrottle", 200))
            return;

        if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas])
            return;

        if (!Config.OpenInHighEndDuty && Svc.Data.GetExcelSheet<ContentFinderCondition>().FindFirst(x => x.RowId == CurrentDutyId, out var contentFinderInfo) && contentFinderInfo.HighEndDuty)
            return;

        var player = Player.Object;
        if (player == null) return;
        var treasure = Svc.Objects.FirstOrDefault(o => {
            if (o == null) return false;
            var dis = Vector3.Distance(player.Position, o.Position);
            if (dis > 2f) return false;

            var obj = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)(void*)o.Address;
            if (!obj->GetIsTargetable()) return false;
            if ((ObjectKind)obj->ObjectKind != ObjectKind.Treasure) return false;

            if (o.GameObjectId == lastChestId && DateTime.Now < lastChestRetryTime) return false;

            foreach (var item in Loot.Instance()->Items)
                if (item.ChestObjectId == o.GameObjectId) return false;

            var tr = (FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure*)obj;
            if (tr->Flags.HasFlag(FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure.TreasureFlags.Opened) ||
                tr->Flags.HasFlag(FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure.TreasureFlags.FadedOut)) return false;

            if (IsLockedOut(o.GameObjectId, tr)) return false;

            return true;
        });

        if (treasure == null) return;
        try {
            lastChestId = treasure.GameObjectId;
            lastChestRetryTime = DateTime.Now.AddSeconds(3);
            TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)(void*)treasure.Address);
            if (Config.CloseLootWindow) {
                CloseWindowTime = DateTime.Now.AddSeconds(0.5);
            }
        }
        catch (Exception ex) {
            Svc.Log.Error(ex, "Failed to open the chest!");
        }
    }

    private static DateTime CloseWindowTime = DateTime.Now;
    private static unsafe void CloseWindow() {
        if (CloseWindowTime < DateTime.Now) return;
        if (TryGetAddonByName<AtkUnitBase>("NeedGreed", out var needGreedWindow)) {
            if (needGreedWindow->IsVisible) {
                needGreedWindow->Close(true);
                return;
            }
        }
        else {
            return;
        }

        return;
    }

    public override void DrawDebug() {
        var highEnd = Svc.Data.GetExcelSheet<ContentFinderCondition>().TryGetRow(CurrentDutyId, out var duty) && duty.HighEndDuty;
        DebugTools.Check("Duty allows it", Config.OpenInHighEndDuty || !highEnd, highEnd ? "high-end duty" : null);
        DebugTools.Condition(ConditionFlag.BetweenAreas, false);
        DebugTools.Throttle("ChestThrottle");
        DebugTools.Value("Last chest tried", lastChestId == 0 ? "(none)" : $"{lastChestId:X}, left alone until {lastChestRetryTime:HH:mm:ss}");
        DebugTools.Value("Locked coffer", lockedChestId == 0 ? "(none)" : $"{lockedChestId:X}, left alone until {lockedChestRetryTime:HH:mm:ss} and out of combat");
        if (DebugTools.Button("Forget both", lastChestId != 0 || lockedChestId != 0)) {
            lastChestId = 0;
            lockedChestId = 0;
        }

        DebugTools.Group("Chests within 10y (opened within 2y)");
        var chests = DebugTools.Nearby(10, ObjectKind.Treasure);
        if (chests.Count == 0) {
            DebugTools.Hint("None.");
            return;
        }
        using var table = DebugTools.Table("###chests", chests.Count, "Chest", "Distance", "Targetable", "Opened", "Being looted", "Locked out", "");
        if (!table) return;
        foreach (var o in chests) {
            var obj = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)o.Address;
            var treasure = (FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure*)obj;
            var opened = treasure->Flags.HasFlag(FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure.TreasureFlags.Opened)
                || treasure->Flags.HasFlag(FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure.TreasureFlags.FadedOut);
            var looting = false;
            foreach (var item in Loot.Instance()->Items)
                looting |= item.ChestObjectId == o.GameObjectId;
            DebugTools.BeginRow();
            DebugTools.Cell($"{o.Name.TextValue} ({treasure->CofferKind})");
            DebugTools.Cell($"{GameObjectHelper.GetTargetDistance(o):0.0}y");
            DebugTools.Cell(obj->GetIsTargetable());
            DebugTools.Cell(opened);
            DebugTools.Cell(looting);
            DebugTools.Cell(IsLockedOut(o.GameObjectId, treasure));
            DebugTools.Cell();
            if (DebugTools.SmallButton("Open", o.GameObjectId))
                TargetSystem.Instance()->InteractWithObject(obj);
        }
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        Svc.Chat.LogMessage -= OnLogMessage;
        base.Disable();
    }
}
