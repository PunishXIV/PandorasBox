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
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using static ECommons.GenericHelpers;
using Strings = PandorasBox.Resources.Features.UI.UIStrings;

namespace PandorasBox.Features.UI;

public unsafe class EntrustChocoboDuplicates : Feature {
    public override string Name => Strings.EntrustChocoboDuplicates_Name;
    public override string Description => Strings.EntrustChocoboDuplicates_Description;
    public override FeatureType FeatureType => FeatureType.UI;

    private readonly InventoryType[] playerInventory = [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];
    private readonly InventoryType[] saddlebag = [InventoryType.SaddleBag1, InventoryType.SaddleBag2, InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2];

    private AddonButton? button;

    public override void Enable() {
        button?.Dispose();
        button = new AddonButton("InventoryBuddy", addon => addon->RootNode, AddonButton.Placement.InsideBottomLeft,
            label: () => Strings.EntrustChocoboDuplicates_EntrustDuplicates,
            onClick: EntrustDuplicates,
            // The root node extends well below the visible window; this lines the button up with the item counter.
            cornerMargin: new Vector2(16f, 32f),
            focusOnOpen: true);
        button.Enable();
        base.Enable();
    }

    internal void EntrustDuplicates() {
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
            PrintModuleMessage(Strings.EntrustChocoboDuplicates_NoDuplicates);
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

    public override void DrawDebug() {
        DebugTools.Addon("InventoryBuddy");
        DebugTools.Value("Button set up", button != null);
        var inv = InventoryManager.Instance();
        var bagLoaded = saddlebag.Any(x => inv->GetInventoryContainer(x)->IsLoaded);
        DebugTools.Check("Saddlebag loaded", bagLoaded, bagLoaded ? null : "open it once to load it");

        var duplicates = new List<(string Name, int Carried, int InBag)>();
        foreach (var inventory in playerInventory) {
            var container = inv->GetInventoryContainer(inventory);
            for (var i = 0; i < container->Size; i++) {
                var item = container->GetInventorySlot(i);
                if (item->ItemId == 0 || Svc.Data.GetExcelSheet<Item>().GetRow(item->ItemId).IsUnique) continue;
                var inBag = 0;
                foreach (var bag in saddlebag) {
                    var bagContainer = inv->GetInventoryContainer(bag);
                    for (var p = 0; p < bagContainer->Size; p++) {
                        var bagItem = bagContainer->GetInventorySlot(p);
                        if (bagItem->ItemId == item->ItemId) inBag += bagItem->Quantity;
                    }
                }
                if (inBag > 0) duplicates.Add((DebugTools.ItemName(item->ItemId), item->Quantity, inBag));
            }
        }
        DebugTools.Group("Would entrust");
        if (duplicates.Count == 0) {
            DebugTools.Hint("Nothing.");
        }
        else {
            using var table = DebugTools.Table("###duplicates", duplicates.Count, "Item", "Carried", "In the saddlebag");
            if (table)
                foreach (var d in duplicates)
                    DebugTools.Row(d.Name, d.Carried, d.InBag);
        }
        if (DebugTools.Button("Entrust them now", duplicates.Count > 0, "Needs the saddlebag open."))
            EntrustDuplicates();
    }

    public override void Disable() {
        button?.Dispose();
        button = null;
        base.Disable();
    }
}
