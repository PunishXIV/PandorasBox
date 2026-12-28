using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using PandorasBox.UI;
using static ECommons.GenericHelpers;
using Strings = PandorasBox.Resources.Features.UI.UIStrings;

namespace PandorasBox.Features.UI;

public unsafe class TradeAllCollectibles : Feature {
    public override string Name => Strings.TradeAllCollectibles_Name;

    public override string Description => Strings.TradeAllCollectibles_Description;

    public override FeatureType FeatureType => FeatureType.UI;

    public bool Trading { get; private set; } = false;

    private AddonButton? button;
    public override void Enable() {
        button?.Dispose();
        button = new AddonButton("CollectablesShop", addon => addon->GetNodeById(51), AddonButton.Placement.ReplaceAnchor,
            label: () => Trading ? Strings.TradeAllCollectibles_TradingClickToAbort : Strings.TradeAllCollectibles_TradeAll,
            onClick: ToggleTrade,
            // Node 35 is the line dividing the two halves of the window. It is a rotated node, so the button
            // stays a sibling of the original Trade button and is only lined up against it.
            leftEdge: addon => addon->GetNodeById(35),
            keepAnchorVisible: true,
            pressThroughWhen: () => Trading);
        button.Enable();
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostReceiveEvent, ShopAddon, OnShopEvent);
        base.Enable();
    }

    private const string ShopAddon = "CollectablesShop";
    private const int HandInListIndex = 22;
    private const int FocusDelayFrames = 3;

    // Picking an item in the main list normally sends the controller cursor into the hand-in list. With this
    // feature the next thing you want is Trade All, so the cursor is sent there instead once the game has moved it.
    private void OnShopEvent(AddonEvent type, AddonArgs args) {
        if (Trading || args is not AddonReceiveEventArgs eventArgs) return;

        var eventType = (AtkEventType)eventArgs.AtkEventType;
        if (eventType is not (AtkEventType.ListItemClick or AtkEventType.ListItemSelect)) return;

        var data = (AtkEventData*)eventArgs.AtkEventData;
        var fromHandInList = data != null && IsInHandInList((AtkUnitBase*)args.Addon.Address, data->ListItemData.ListItemRenderer);
        Svc.Log.Debug($"[{Name}] {eventType} (param {eventArgs.EventParam}) from the {(fromHandInList ? "hand-in" : "main")} list");
        if (fromHandInList) return;

        Svc.Framework.RunOnTick(() => button?.Focus(), delayTicks: FocusDelayFrames);
    }

    private static bool IsInHandInList(AtkUnitBase* addon, AtkComponentListItemRenderer* renderer) {
        var handInList = AtkResNodeHelper.GetNativeNode(addon, HandInListIndex);
        if (handInList == null || renderer == null) return false;

        for (var node = (AtkResNode*)renderer->OwnerNode; node != null; node = node->ParentNode) {
            if (node == handInList) return true;
        }

        return false;
    }

    private void ToggleTrade() {
        if (!Trading) {
            StartTrading();
        }
        else {
            Trading = false;
            TaskManager.Abort();
        }
    }

    internal void StartTrading() {
        if (Trading) return;

        // Don't start a run that has nothing to do; say so instead.
        if (!TryGetAddonByName<AtkUnitBase>("CollectablesShop", out var addon) || !addon->IsVisible) return;
        if (GetTradeCount(addon) == 0) {
            PrintModuleMessage(Strings.TradeAllCollectibles_NothingToTrade);
            return;
        }

        Trading = true;
        TryTradeAll();
    }

    // How many collectables the window's hand-in list is offering.
    private static int GetTradeCount(AtkUnitBase* addon) {
        var listNode = AtkResNodeHelper.GetNativeNode(addon, 22);
        var list = listNode != null ? listNode->GetAsAtkComponentList() : null;
        return list != null ? list->ListLength : 0;
    }

    private void TryTradeAll() {
        if (!TryGetAddonByName<AtkUnitBase>("CollectablesShop", out var addon) || !addon->IsVisible) return;

        var listCount = GetTradeCount(addon);

        if (listCount == 0) {
            Trading = false;
            TaskManager.Abort();
            return;
        }

        for (var i = 1; i <= listCount; i++) {
            TaskManager.Enqueue(() => {
                if (TryGetAddonByName<AtkUnitBase>("SelectYesno", out _)) {
                    Trading = false;
                    TaskManager.Abort();
                }
            });
            TaskManager.Enqueue(() => ECommons.Automation.Callback.Fire(addon, false, 15, (uint)0), $"Trading{i}");
            TaskManager.EnqueueDelay(500);
        }
        TaskManager.Enqueue(() => { Trading = false; TaskManager.Abort(); });
    }

    public override void DrawDebug() {
        DebugTools.Value("Trading", Trading);
        var addon = DebugTools.Addon("CollectablesShop");
        if (addon != null) DebugTools.Value("Collectables in the hand-in list", GetTradeCount(addon));
        DebugTools.Addon("SelectYesno");
        if (DebugTools.Button("Stop and clear the Trading flag", Trading || TaskManager.IsBusy)) {
            Trading = false;
            TaskManager.Abort();
        }
        DebugTools.SameLine();
        if (DebugTools.Button("Move the cursor to Trade All", addon != null && button != null))
            button!.Focus();
    }

    public override void Disable() {
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostReceiveEvent, ShopAddon, OnShopEvent);
        button?.Dispose();
        button = null;
        base.Disable();
    }
}
