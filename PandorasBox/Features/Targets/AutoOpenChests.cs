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

namespace PandorasBox.Features.Targets;

public unsafe class AutoOpenChests : Feature {
    public override string Name => "Automatically Open Chests";

    public override string Description => "Walk up to a chest to automatically open it. (Does not work with Deep Dungeon chests)";

    public override FeatureType FeatureType => FeatureType.Targeting;

    public class Configs : FeatureConfig {
        [FeatureConfigOption("Immediately Close Loot Window After Opening", "", 1)]
        public bool CloseLootWindow = false;

        [FeatureConfigOption("Open Chests in High End Duties", "", 2)]
        public bool OpenInHighEndDuty = false;
    }

    public Configs Config { get; private set; } = null!;

    public override bool UseAutoConfig => true;

    public override void Enable() {
        Config = LoadConfig<Configs>() ?? new Configs();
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

        if (!Config.OpenInHighEndDuty && Svc.Data.GetExcelSheet<ContentFinderCondition>().FindFirst(x => x.RowId == GameMain.Instance()->CurrentContentFinderConditionId, out var contentFinderInfo) && contentFinderInfo.HighEndDuty)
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

    public override void Disable() {
        SaveConfig(Config);
        Svc.Framework.Update -= RunFeature;
        Svc.Chat.LogMessage -= OnLogMessage;
        base.Disable();
    }
}
