using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using ECommons;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PandorasBox.Features.UI {
    internal class DisableKnownGlam : Feature {
        public override string Name => "Disable Known Glamours in Glamour Creation";

        public override string Description => "Disables items from being transferred to the glamour dresser if it already exists in it";

        public override FeatureType FeatureType => FeatureType.UI;

        // Every item that is a piece of a glamour-ready outfit set. Row 0 is a junk row, so it's skipped.
        private static HashSet<uint>? outfitPieces;
        private static HashSet<uint> OutfitPieces => outfitPieces ??= Svc.Data.GetExcelSheet<MirageStoreSetItem>()
            .Where(x => x.RowId != 0)
            .SelectMany(x => x.Items)
            .Select(x => x.RowId)
            .Where(x => x != 0)
            .ToHashSet();

        public override void Enable() {
            Svc.AddonLifecycle.RegisterListener(AddonEvent.PostDraw, "MiragePrismPrismBoxCrystallize", DisableGlams);
            Svc.AddonLifecycle.RegisterListener(AddonEvent.PostRefresh, "MiragePrismPrismBoxCrystallize", ReenableNodes);
            base.Enable();
        }

        private unsafe void ReenableNodes(AddonEvent type, AddonArgs args) {
            var list = ((AtkUnitBase*)args.Addon.Address)->GetNodeById(11)->GetAsAtkComponentTreeList();
            for (int i = 0; i <= 32; i++) {
                try {
                    var renderer = list->GetItemRenderer(i);
                    renderer->GetAtkResNode()->ToggleVisibility(true);
                    renderer->AtkComponentButton.SetEnabledState(true);
                }
                catch {
                }
            }
        }

        private unsafe void DisableGlams(AddonEvent type, AddonArgs args) {
            try {
                var ins = AgentMiragePrismPrismBox.Instance();
                var list = ((AtkUnitBase*)args.Addon.Address)->GetNodeById(11)->GetAsAtkComponentTreeList();
                var prismList = ins->Data->PrismBoxItems.ToArray();
                var catalystList = ins->Data->CrystallizeItems.ToArray().Where(x => x.ItemId > 0).Select(x => x.ItemId > 1_000_000 ? x.ItemId - 1_000_000 : x.ItemId).Take(ins->Data->CrystallizeItemCount);

                foreach (var (it, idx) in catalystList.WithIndex()) {
                    if (it == 0)
                        continue;

                    var item = Svc.Data.GetExcelSheet<Item>().GetRow(it);
                    var isOutfit = OutfitPieces.Contains(it);
                    for (int p = 0; p <= 32; p++) {
                        try {
                            var renderer = list->GetItemRenderer(p);
                            if (renderer is null)
                                continue;

                            var itemName = item.Name;
                            var nodeText = renderer->ButtonTextNode->NodeText.GetText().Replace(" ", "");
                            var s = p;

                            if (nodeText == itemName) {
                                var outfitsWithItem = Svc.Data.GetExcelSheet<MirageStoreSetItem>().Where(x => x.Items.Any(y => y.RowId == item.RowId));
                                var manager = MirageManager.Instance();

                                bool allOutfitsCompleted = outfitsWithItem.All(outfit => {
                                    var outfitIndex = manager->PrismBoxItemIds.IndexOf(outfit.RowId);
                                    if (outfitIndex == -1)
                                        return false;

                                    var index = outfit.Items.IndexOf(x => x.RowId == item.RowId);
                                    return manager->IsSetSlotUnlocked((uint)outfitIndex, index);
                                });

                                var hasInDresser = prismList.Any(x => x.ItemId == it) && allOutfitsCompleted;
                                if (hasInDresser) {
                                    var btnNode = renderer->GetNodeById(4);
                                    renderer->GetAtkResNode()->ToggleVisibility(false);
                                    renderer->AtkComponentButton.SetEnabledState(false);
                                    if (btnNode != null && isOutfit)
                                        btnNode->ToggleVisibility(false);

                                    break;
                                }
                            }
                        }
                        catch (Exception ex) {
                        }
                    }
                }
            }
            catch (Exception ex) {
                //ex.Log();
            }
        }

        private string debugItem = string.Empty;

        public override unsafe void DrawDebug() {
            DebugTools.Value("Outfit pieces known", OutfitPieces.Count);
            DebugTools.Addon("MiragePrismPrismBoxCrystallize");
            var agent = AgentMiragePrismPrismBox.Instance();
            var loaded = agent != null && agent->Data != null;
            DebugTools.Check("Glamour dresser data loaded", loaded);
            if (loaded) {
                DebugTools.Value("Items offered for transfer", agent->Data->CrystallizeItemCount);
                DebugTools.Value("Items in the dresser", agent->Data->PrismBoxItems.ToArray().Count(x => x.ItemId != 0));
            }

            DebugTools.Group("Check an item");
            DebugTools.Input("Item id", ref debugItem, 16);
            if (!uint.TryParse(debugItem, out var id) || id == 0) return;
            DebugTools.Value("Item", DebugTools.ItemName(id));
            DebugTools.Value("Part of an outfit", OutfitPieces.Contains(id));
            if (loaded)
                DebugTools.Value("In the dresser", agent->Data->PrismBoxItems.ToArray().Any(x => x.ItemId == id));
        }

        public override void Disable() {
            Svc.AddonLifecycle.UnregisterListener(DisableGlams);
            Svc.AddonLifecycle.UnregisterListener(ReenableNodes);
            base.Disable();
        }
    }
}

internal static class MirageExtension {

    extension(MirageStoreSetItem row) {
        public RowRef<Item> Set => new(row.ExcelPage.Module, row.RowId, row.ExcelPage.Language);
        public unsafe Collection<RowRef<Item>> Items => new(row.ExcelPage, parentOffset: row.RowOffset, offset: row.RowOffset, &ItemCtor, size: 11);
    }

    private static RowRef<Item> ItemCtor(ExcelPage page, uint parentOffset, uint offset, uint i)
        => new(page.Module, page.ReadUInt32(offset + i * 4), page.Language);
}
