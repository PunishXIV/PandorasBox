using Dalamud.Memory;
using ECommons.DalamudServices;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using System;
using System.Collections.Generic;
using static ECommons.GenericHelpers;
using Strings = PandorasBox.Resources.Features.Actions.ActionsStrings;

namespace PandorasBox.Features.Actions;

internal unsafe class HotbarMapDecipher : Feature<HotbarMapDecipher.Configs> {
    public override string Name => Strings.HotbarMapDecipher_Name;
    public override string Description => Strings.HotbarMapDecipher_Description;
    public override FeatureType FeatureType { get; } = FeatureType.Actions;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.HotbarMapDecipher_AutomaticallyDecipher))]
        public bool AutoDecipher = false;
    }

    public override bool UseAutoConfig => true;

    public override void Enable() {
        base.Enable();
    }

    public override bool UseActionDetour(ActionManager* actionManager, ActionType actionType, uint actionId, ulong targetId, uint extraParam, ActionManager.UseActionMode mode, uint comboRouteId, bool* outOptAreaTargeted) {
        if (actionType == ActionType.Item) {
            if (GetActionStatus(ActionType.Item, actionId, Svc.PlayerState.ContentId) != 0) {
                TaskManager.Abort();
                return base.UseActionDetour(actionManager, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
            }

            if (Svc.Data.GetExcelSheet<Item>().FindFirst(x => x.RowId == actionId, out var item) && item.FilterGroup == 18) {
                TaskManager.Enqueue(() => OpenItem(actionId));

                if (Config.AutoDecipher) {
                    TaskManager.EnqueueDelay(200);
                    TaskManager.Enqueue(ConfirmYesNo);
                }
            }
        }

        return base.UseActionDetour(actionManager, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
    }

    private unsafe bool? OpenItem(uint ItemId) {
        var invId = AgentModule.Instance()->GetAgentByInternalId(AgentId.Inventory)->GetAddonId();

        if (IsMoving()) {
            return null;
        }

        if (!IsInventoryFree()) {
            return null;
        }

        if (InventoryManager.Instance()->GetInventoryItemCount(ItemId) == 0) {
            return true;
        }

        var inventories = new List<InventoryType>
        {
            InventoryType.Inventory1,
            InventoryType.Inventory2,
            InventoryType.Inventory3,
            InventoryType.Inventory4,
        };

        foreach (var inv in inventories) {
            var container = InventoryManager.Instance()->GetInventoryContainer(inv);
            for (var i = 0; i < container->Size; i++) {
                var item = container->GetInventorySlot(i);

                if (item->ItemId == ItemId) {
                    var ag = AgentInventoryContext.Instance();
                    ag->OpenForItemSlot(container->Type, i, 0, AgentModule.Instance()->GetAgentByInternalId(AgentId.Inventory)->GetAddonId());
                    if (TryGetAddonByName<AtkUnitBase>("ContextMenu", out var contextMenu)) {
                        var contextAgent = AgentInventoryContext.Instance();
                        var indexDecipher = -1;

                        var loops = 0;
                        foreach (var contextObj in contextAgent->EventParams) {
                            if (contextObj.Type == AtkValueType.String) {
                                var label = MemoryHelper.ReadSeStringNullTerminated(new IntPtr(contextObj.String));

                                if (Svc.Data.GetExcelSheet<Addon>().GetRow(8100).Text == label.TextValue) indexDecipher = loops;

                                loops++;
                            }
                        }

                        if (indexDecipher != -1) {
                            var values = stackalloc AtkValue[5];
                            values[0] = new AtkValue() {
                                Type = AtkValueType.Int,
                                Int = 0
                            };
                            values[1] = new AtkValue() {
                                Type = AtkValueType.Int,
                                Int = indexDecipher,
                            };
                            values[2] = new AtkValue() {
                                Type = AtkValueType.Int,
                                Int = 0
                            };
                            values[3] = new AtkValue() {
                                Type = AtkValueType.Int,
                                Int = 0
                            };
                            values[4] = new AtkValue() {
                                Type = AtkValueType.Int,
                                UInt = 0
                            };
                            contextMenu->FireCallback(5, values, true);
                        }

                        return true;
                    }
                }
            }
        }

        return false;
    }

    internal static bool ConfirmYesNo() {
        if (TryGetAddonByName<AddonSelectYesno>("SelectYesno", out var addon) && addon->AtkUnitBase.IsVisible && addon->YesButton->IsEnabled && addon->AtkUnitBase.GetNodeById(2)->IsVisible()) {
            new AddonMaster.SelectYesno((IntPtr)addon).Yes();
            return true;
        }

        return false;
    }

    public override void DrawDebug() {
        DebugTools.Value("Free inventory slots", GetInventoryFreeSlotCount());
        DebugTools.Check("Standing still", !IsMoving());
        DebugTools.Addon("SelectYesno");
        if (DebugTools.Button("Confirm the Yes/No now"))
            ConfirmYesNo();

        DebugTools.Group("Treasure maps carried");
        var maps = new SortedSet<uint>();
        var im = InventoryManager.Instance();
        foreach (var type in new[] { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 }) {
            var container = im->GetInventoryContainer(type);
            for (var i = 0; i < container->Size; i++) {
                var id = container->GetInventorySlot(i)->ItemId;
                if (id != 0 && Svc.Data.GetExcelSheet<Item>().TryGetRow(id, out var row) && row.FilterGroup == 18)
                    maps.Add(id);
            }
        }
        if (maps.Count == 0) {
            DebugTools.Hint("No treasure maps in your inventory.");
            return;
        }
        using var table = DebugTools.Table("###maps", maps.Count, "Map", "Id", "Carried", "");
        if (!table) return;
        foreach (var id in maps) {
            DebugTools.BeginRow();
            DebugTools.Cell(DebugTools.ItemName(id));
            DebugTools.Cell(id);
            DebugTools.Cell(im->GetInventoryItemCount(id));
            DebugTools.Cell();
            if (DebugTools.SmallButton(Config.AutoDecipher ? "Decipher" : "Open menu", id)) {
                TaskManager.Enqueue(() => OpenItem(id));
                if (Config.AutoDecipher) {
                    TaskManager.EnqueueDelay(200);
                    TaskManager.Enqueue(ConfirmYesNo);
                }
            }
        }
    }

    public override void Disable() {
        base.Disable();
    }
}
