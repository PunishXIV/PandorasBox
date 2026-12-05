using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using PandorasBox.UI;
using Lumina.Excel.Sheets;
using ECommons.UIHelpers.AddonMasterImplementations;
using System.Linq;
using System.Numerics;
using static ECommons.GenericHelpers;

namespace PandorasBox.Features.UI;

public unsafe class EntrustChocoboDuplicates : Feature {
    public override string Name => "Saddlebag Entrust Duplicates";
    public override string Description => "Adds a button to the bottom of the saddlebag to entrust duplicates.";
    public override FeatureType FeatureType => FeatureType.UI;

    private readonly InventoryType[] playerInventory = [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];
    private readonly InventoryType[] saddlebag = [InventoryType.SaddleBag1, InventoryType.SaddleBag2, InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2];

    private AddonButton? button;

    public override void Enable() {
        button?.Dispose();
        button = new AddonButton("InventoryBuddy", addon => addon->RootNode, AddonButton.Placement.InsideBottomLeft,
            label: () => "Entrust Duplicates",
            onClick: EntrustDuplicates,
            // The root node extends well below the visible window; this lines the button up with the item counter.
            cornerMargin: new Vector2(16f, 32f),
            focusOnOpen: true);
        button.Enable();
        base.Enable();
    }

    private void EntrustDuplicates() {
        var inv = InventoryManager.Instance();
        var queued = 0;
        foreach (var inventory in playerInventory) {
            var container = inv->GetInventoryContainer(inventory);
            for (var i = 1; i <= container->Size; i++) {
                var item = container->GetInventorySlot(i - 1);
                if (item->ItemId == 0)
                    continue;

                foreach (var saddlebags in saddlebag) {
                    var saddleContainer = inv->GetInventoryContainer(saddlebags);
                    for (var p = 1; p <= saddleContainer->Size; p++) {
                        var saddleItem = saddleContainer->GetInventorySlot(p - 1);
                        if (saddleItem->ItemId == 0)
                            continue;

                        var saddleItemData = Svc.Data.GetExcelSheet<Item>().GetRow(saddleItem->ItemId);
                        if (saddleItemData.IsUnique)
                            continue;

                        if (saddleItem->ItemId == item->ItemId) {
                            uint total = (uint)(saddleItem->Quantity + item->Quantity);
                            TaskManager.EnqueueDelay(200);
                            TaskManager.Enqueue(() => {
                                FireInventoryMenu(inventory, item, 56);
                            });
                            queued++;
                        }
                    }
                }
            }
        }

        if (queued == 0)
            PrintModuleMessage("Nothing in your inventory matches an item already in the saddlebag.");
    }

    private static void FireInventoryMenu(InventoryType inventory, InventoryItem* item, int eventId) {
        var ag = AgentInventoryContext.Instance();
        ag->OpenForItemSlot(inventory, item->Slot, 0, AgentModule.Instance()->GetAgentByInternalId(AgentId.Inventory)->GetAddonId());
        if (!TryGetAddonByName<AtkUnitBase>("ContextMenu", out var contextMenu)) return;

        for (int e = 0; e <= contextMenu->AtkValuesCount; e++) {
            if (ag->EventIds[e] == eventId) {
                new AddonMaster.ContextMenu(contextMenu).Entries.First().Select();
                //ECommons.Automation.Callback.Fire(contextMenu, true, 0, e - 7, 0, 0, 0);
                return;
            }
        }
    }

    public override void Disable() {
        button?.Dispose();
        button = null;
        base.Disable();
    }
}
