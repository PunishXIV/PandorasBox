using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using PandorasBox.UI;
using static ECommons.GenericHelpers;

namespace PandorasBox.Features.UI;

public unsafe class TradeAllCollectibles : Feature {
    public override string Name => "Trade All Collectables";

    public override string Description => "Adds a Trade All button to the collectables interface for the selected collectable.";

    public override FeatureType FeatureType => FeatureType.UI;

    public bool Trading { get; private set; } = false;

    private AddonButton? button;
    public override void Enable() {
        button?.Dispose();
        button = new AddonButton("CollectablesShop", addon => addon->GetNodeById(51), AddonButton.Placement.ReplaceAnchor,
            label: () => Trading ? "Trading.\nClick to abort." : "Trade All",
            onClick: ToggleTrade,
            // Node 35 is the line dividing the two halves of the window. It is a rotated node, so the button
            // stays a sibling of the original Trade button and is only lined up against it.
            leftEdge: addon => addon->GetNodeById(35),
            keepAnchorVisible: true,
            pressThroughWhen: () => Trading);
        button.Enable();
        base.Enable();
    }

    private void ToggleTrade() {
        if (!Trading) {
            Trading = true;
            TryTradeAll();
        }
        else {
            Trading = false;
            TaskManager.Abort();
        }
    }

    private void TryTradeAll() {
        if (!TryGetAddonByName<AtkUnitBase>("CollectablesShop", out var addon) || !addon->IsVisible) return;

        var listNode = AtkResNodeHelper.GetNativeNode(addon, 22);
        var list = listNode != null ? listNode->GetAsAtkComponentList() : null;
        var listCount = list != null ? list->ListLength : 0;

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

    public override void Disable() {
        button?.Dispose();
        button = null;
        base.Disable();
    }
}
