using ECommons.DalamudServices;
using ECommons.Throttlers;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using PandorasBox.UI;
using System;
using static ECommons.GenericHelpers;
using System.Collections.Generic;

namespace PandorasBox.Features.UI;

public unsafe class ExtractAll : Feature {
    public override string Name => "Extract All Materia";

    public override string Description => "Adds a button to the extract materia window to start extracting all.";

    public override FeatureType FeatureType => FeatureType.UI;

    private AddonButton? button;

    internal bool Extracting = false;
    public override void Enable() {
        button?.Dispose();
        button = new AddonButton("Materialize", addon => AtkResNodeHelper.GetNativeNode(addon, 2), AddonButton.Placement.ReplaceAnchor,
            label: () => Extracting ? "Extracting.\nClick to abort." : "Extract All",
            onClick: ToggleExtract,
            pressThroughWhen: () => Extracting);
        button.Enable();
        base.Enable();
    }

    private void ToggleExtract() {
        if (!Extracting) {
            // Don't start a run that has nothing to do; say so instead.
            if (!HasSpiritbondedItems()) {
                PrintModuleMessage("None of your gear is fully spiritbonded, so there is nothing to extract.");
                return;
            }

            Extracting = true;
            TryExtractAll();
        }
        else {
            Abort();
        }
    }

    private void Abort() {
        Extracting = false;
        TaskManager.Abort();
        TaskManager.Enqueue(YesAlready.Unlock);
    }

    private const ushort FullSpiritbond = 10000;

    // Everywhere the extraction window's tabs look: worn gear, the armoury and the inventory.
    private static readonly InventoryType[] ExtractableInventories = [
        InventoryType.EquippedItems,
        InventoryType.ArmoryOffHand, InventoryType.ArmoryMainHand,
        InventoryType.ArmoryHead, InventoryType.ArmoryBody, InventoryType.ArmoryHands,
        InventoryType.ArmoryLegs, InventoryType.ArmoryFeets,
        InventoryType.ArmoryEar, InventoryType.ArmoryNeck,
        InventoryType.ArmoryWrist, InventoryType.ArmoryRings,
        InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4,
    ];

    private static bool HasSpiritbondedItems() {
        var im = InventoryManager.Instance();
        foreach (var type in ExtractableInventories) {
            var container = im->GetInventoryContainer(type);
            if (container == null) continue;

            for (var i = 0; i < container->Size; i++) {
                var item = container->GetInventorySlot(i);
                if (item != null && item->ItemId != 0 && item->SpiritbondOrCollectability == FullSpiritbond) return true;
            }
        }

        return false;
    }

    private void TryExtractAll() {
        var im = InventoryManager.Instance();
        var inv1 = im->GetInventoryContainer(InventoryType.Inventory1);
        var inv2 = im->GetInventoryContainer(InventoryType.Inventory2);
        var inv3 = im->GetInventoryContainer(InventoryType.Inventory3);
        var inv4 = im->GetInventoryContainer(InventoryType.Inventory4);

        var arm1 = im->GetInventoryContainer(InventoryType.ArmoryOffHand);
        var arm2 = im->GetInventoryContainer(InventoryType.ArmoryHead);
        var arm3 = im->GetInventoryContainer(InventoryType.ArmoryBody);
        var arm4 = im->GetInventoryContainer(InventoryType.ArmoryHands);
        var arm5 = im->GetInventoryContainer(InventoryType.ArmoryWaist);
        var arm6 = im->GetInventoryContainer(InventoryType.ArmoryLegs);
        var arm7 = im->GetInventoryContainer(InventoryType.ArmoryFeets);
        var arm8 = im->GetInventoryContainer(InventoryType.ArmoryEar);
        var arm9 = im->GetInventoryContainer(InventoryType.ArmoryNeck);
        var arm10 = im->GetInventoryContainer(InventoryType.ArmoryWrist);
        var arm11 = im->GetInventoryContainer(InventoryType.ArmoryRings);
        var arm12 = im->GetInventoryContainer(InventoryType.ArmoryMainHand);

        var equip = im->GetInventoryContainer(InventoryType.EquippedItems);

        InventoryContainer*[] container1 = [equip];
        InventoryContainer*[] container2 = [arm1, arm12];
        InventoryContainer*[] container3 = [arm2, arm3, arm4];
        InventoryContainer*[] container4 = [arm6, arm7];
        InventoryContainer*[] container5 = [arm8, arm9];
        InventoryContainer*[] container6 = [arm10, arm11];
        InventoryContainer*[] container7 = [inv1, inv2, inv3, inv4];

        var spiritBondedItems1 = Array.Empty<InventoryItem>();
        var spiritBondedItems2 = Array.Empty<InventoryItem>();
        var spiritBondedItems3 = Array.Empty<InventoryItem>();
        var spiritBondedItems4 = Array.Empty<InventoryItem>();
        var spiritBondedItems5 = Array.Empty<InventoryItem>();
        var spiritBondedItems6 = Array.Empty<InventoryItem>();
        var spiritBondedItems7 = Array.Empty<InventoryItem>();

        TaskManager.Enqueue(YesAlready.Lock, "LockYesAlready");
        //Container 1
        foreach (var container in container1) {
            for (var i = 1; i <= container->Size; i++) {
                var item = container->GetInventorySlot(i - 1);
                if (item->SpiritbondOrCollectability == 10000) {
                    Array.Resize(ref spiritBondedItems1, spiritBondedItems1.Length + 1);
                    spiritBondedItems1[^1] = *item;
                }
            }
        }

        if (spiritBondedItems1.Length > 0) {
            for (var i = 1; i <= spiritBondedItems1.Length; i++) {
                TaskManager.Enqueue(() => SwitchTabs(1), "SwitchTabs");
                TaskManager.Enqueue(GenerateAndFireCallback, "GenerateAndFireCallback");
                //TaskManager.Enqueue(() => IsMateriaMenuDialogOpen(), "IsMateriaMenuDialogOpen");
                TaskManager.Enqueue(ConfirmMateriaDialog, "ConfirmMateriaDialog");
            }
        }

        //Container 2
        foreach (var container in container2) {
            for (var i = 1; i <= container->Size; i++) {
                var item = container->GetInventorySlot(i - 1);
                if (item->SpiritbondOrCollectability == 10000) {
                    Array.Resize(ref spiritBondedItems2, spiritBondedItems2.Length + 1);
                    spiritBondedItems2[^1] = *item;
                }
            }
        }

        if (spiritBondedItems2.Length > 0) {

            for (var i = 1; i <= spiritBondedItems2.Length; i++) {
                TaskManager.Enqueue(() => SwitchTabs(2), "SwitchTabs");
                TaskManager.Enqueue(GenerateAndFireCallback, "GenerateAndFireCallback");
                //TaskManager.Enqueue(() => IsMateriaMenuDialogOpen(), "IsMateriaMenuDialogOpen");
                TaskManager.Enqueue(ConfirmMateriaDialog, "ConfirmMateriaDialog");
            }
        }

        //Container 3
        foreach (var container in container3) {
            for (var i = 1; i <= container->Size; i++) {
                var item = container->GetInventorySlot(i - 1);
                if (item->SpiritbondOrCollectability == 10000) {
                    Array.Resize(ref spiritBondedItems3, spiritBondedItems3.Length + 1);
                    spiritBondedItems3[^1] = *item;
                }
            }
        }

        if (spiritBondedItems3.Length > 0) {

            for (var i = 1; i <= spiritBondedItems3.Length; i++) {
                TaskManager.Enqueue(() => SwitchTabs(3), "SwitchTabs");
                TaskManager.Enqueue(GenerateAndFireCallback, "GenerateAndFireCallback");
                //TaskManager.Enqueue(() => IsMateriaMenuDialogOpen(), "IsMateriaMenuDialogOpen");
                TaskManager.Enqueue(ConfirmMateriaDialog, "ConfirmMateriaDialog");
            }
        }

        //Container 4
        foreach (var container in container4) {
            for (var i = 1; i <= container->Size; i++) {
                var item = container->GetInventorySlot(i - 1);
                if (item->SpiritbondOrCollectability == 10000) {
                    Array.Resize(ref spiritBondedItems4, spiritBondedItems4.Length + 1);
                    spiritBondedItems4[^1] = *item;
                }
            }
        }

        if (spiritBondedItems4.Length > 0) {
            for (var i = 1; i <= spiritBondedItems4.Length; i++) {
                TaskManager.Enqueue(() => SwitchTabs(4), "SwitchTabs");
                TaskManager.Enqueue(GenerateAndFireCallback, "GenerateAndFireCallback");
                //TaskManager.Enqueue(() => IsMateriaMenuDialogOpen(), "IsMateriaMenuDialogOpen");
                TaskManager.Enqueue(ConfirmMateriaDialog, "ConfirmMateriaDialog");
            }
        }

        //Container 5
        foreach (var container in container5) {
            for (var i = 1; i <= container->Size; i++) {
                var item = container->GetInventorySlot(i - 1);
                if (item->SpiritbondOrCollectability == 10000) {
                    Array.Resize(ref spiritBondedItems5, spiritBondedItems5.Length + 1);
                    spiritBondedItems5[^1] = *item;
                }
            }
        }

        if (spiritBondedItems5.Length > 0) {
            for (var i = 1; i <= spiritBondedItems5.Length; i++) {
                TaskManager.Enqueue(() => SwitchTabs(5), "SwitchTabs");
                TaskManager.Enqueue(GenerateAndFireCallback, "GenerateAndFireCallback");
                //TaskManager.Enqueue(() => IsMateriaMenuDialogOpen(), "IsMateriaMenuDialogOpen");
                TaskManager.Enqueue(ConfirmMateriaDialog, "ConfirmMateriaDialog");
            }
        }

        //Container 6
        foreach (var container in container6) {
            for (var i = 1; i <= container->Size; i++) {
                var item = container->GetInventorySlot(i - 1);
                if (item->SpiritbondOrCollectability == 10000) {
                    Array.Resize(ref spiritBondedItems6, spiritBondedItems6.Length + 1);
                    spiritBondedItems6[^1] = *item;
                }
            }
        }

        if (spiritBondedItems6.Length > 0) {
            for (var i = 1; i <= spiritBondedItems6.Length; i++) {
                TaskManager.Enqueue(() => SwitchTabs(6), "SwitchTabs");
                TaskManager.Enqueue(GenerateAndFireCallback, "GenerateAndFireCallback");
                //TaskManager.Enqueue(() => IsMateriaMenuDialogOpen(), "IsMateriaMenuDialogOpen");
                TaskManager.Enqueue(ConfirmMateriaDialog, "ConfirmMateriaDialog");
            }
        }

        //Container 7
        foreach (var container in container7) {
            for (var i = 1; i <= container->Size; i++) {
                var item = container->GetInventorySlot(i - 1);
                if (item->SpiritbondOrCollectability == 10000) {
                    Array.Resize(ref spiritBondedItems7, spiritBondedItems7.Length + 1);
                    spiritBondedItems7[^1] = *item;
                }
            }
        }

        if (spiritBondedItems7.Length > 0) {
            for (var i = 1; i <= spiritBondedItems7.Length; i++) {
                TaskManager.Enqueue(() => SwitchTabs(7), "SwitchTabs");
                TaskManager.Enqueue(GenerateAndFireCallback, "GenerateAndFireCallback");
                //TaskManager.Enqueue(() => IsMateriaMenuDialogOpen(), "IsMateriaMenuDialogOpen");
                TaskManager.Enqueue(ConfirmMateriaDialog, "ConfirmMateriaDialog");
            }
        }
        TaskManager.Enqueue(Abort);
    }

    public static unsafe void CloseMateriaMenu() {
        if (TryGetAddonByName<AtkUnitBase>("Materialize", out _)) {
            UseAction(ActionType.GeneralAction, 14);
        }
    }

    public unsafe bool? SwitchTabs(int section) {
        if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied39]) return false;
        TaskManager.InsertMulti([new(() => EzThrottler.Throttle("Switching", 300)), new(() => EzThrottler.Check("Switching"))]);

        if (TryGetAddonByName<AtkUnitBase>("Materialize", out var addon)) {
            var values = stackalloc AtkValue[2];
            values[0] = new AtkValue() {
                Type = AtkValueType.Int,
                Int = 1
            };
            values[1] = new AtkValue() {
                Type = AtkValueType.Int,
                Int = section - 1
            };
            addon->FireCallback(2, values);

            return true;

        }
        else {
            return false;
        }
    }

    public unsafe bool? ConfirmMateriaDialog() {
        try {
            if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied39]) return false;
            if (!TryGetAddonByName<AtkUnitBase>("Materialize", out _)) return true;

            if (!TryGetAddonByName<AtkUnitBase>("MaterializeDialog", out var materializeDialog))
                return true;

            new AddonMaster.MaterializeDialog((nint)materializeDialog).Materialize();

            TaskManager.InsertMulti([new(() => EzThrottler.Throttle("Extracting", 100), "ExtractingThrottle"), new(() => EzThrottler.Check("Extracting"), "ExtractingCheck")]);
            return true;

        }
        catch {
            return false;
        }
    }

    public static bool IsMateriaMenuDialogOpen() => TryGetAddonByName<AtkUnitBase>("MaterializeDialog", out _);

    public bool? GenerateAndFireCallback() {
        if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Occupied39]) return false;
        TaskManager.InsertMulti([new(() => EzThrottler.Throttle("Generating", 100), "Generating"), new(() => EzThrottler.Check("Generating"), "GeneratingCheck")]);

        var values = stackalloc AtkValue[2];
        values[0] = new() {
            Type = AtkValueType.Int,
            Int = 2,
        };
        values[1] = new() {
            Type = AtkValueType.UInt,
            UInt = 0,
        };

        if (!TryGetAddonByName<AtkUnitBase>("Materialize", out var ptr)) return true;

        ptr->FireCallback(2, values);

        return true;
    }
    public override void DrawDebug() {
        DebugTools.Value("Extracting", Extracting);
        DebugTools.Addon("Materialize");
        DebugTools.Addon("MaterializeDialog");
        DebugTools.Check("Some gear is fully spiritbonded", HasSpiritbondedItems());
        if (DebugTools.Button("Abort", Extracting || TaskManager.IsBusy)) Abort();

        var im = InventoryManager.Instance();
        var ready = new List<(string Name, InventoryType Where)>();
        foreach (var type in ExtractableInventories) {
            var container = im->GetInventoryContainer(type);
            if (container == null) continue;
            for (var i = 0; i < container->Size; i++) {
                var item = container->GetInventorySlot(i);
                if (item != null && item->ItemId != 0 && item->SpiritbondOrCollectability == FullSpiritbond)
                    ready.Add((DebugTools.ItemName(item->ItemId), type));
            }
        }
        if (ready.Count == 0) return;
        DebugTools.Group("Ready to extract");
        using var table = DebugTools.Table("###ready", ready.Count, "Item", "Where");
        if (!table) return;
        foreach (var (name, where) in ready)
            DebugTools.Row(name, where);
    }

    public override void Disable() {
        button?.Dispose();
        button = null;
        base.Disable();
    }
}
