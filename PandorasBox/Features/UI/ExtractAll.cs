using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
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
using Strings = PandorasBox.Resources.Features.UI.UIStrings;

namespace PandorasBox.Features.UI;

public unsafe class ExtractAll : Feature {
    public override string Name => Strings.ExtractAll_Name;

    public override string Description => Strings.ExtractAll_Description;

    public override FeatureType FeatureType => FeatureType.UI;

    private const string ExtractionAddon = "Materialize";

    // Materialize's nodes. The button takes the place of the hint line under the list.
    private const uint HintTextNodeId = 15;
    private const uint SeparatorNodeId = 14;
    private const uint WindowNodeId = 16;
    // The window frame's pieces that stretch with its height.
    private static readonly uint[] WindowFrameStretchedNodeIds = [9, 10, 11, 13];

    private const float ButtonHeight = 28f;
    // Leaves a gap between the button and the window's bottom edge, which the hint line runs right up to.
    private const int ExtraWindowHeight = 12;

    private AddonButton? button;
    private nint enlargedAddon;
    private (float X, ushort Width, ushort Height) originalHintBounds;

    internal bool Extracting = false;

    private GameProgressWindow? progressWindow;
    private int totalToExtract;
    private int currentSection;

    // The extraction window's tabs, in the order of its section numbers.
    private static string[] SectionNames => [
        Strings.ExtractAll_Equipped, Strings.ExtractAll_MainHandOffHand, Strings.ExtractAll_HeadBodyHands, Strings.ExtractAll_LegsFeet, Strings.ExtractAll_EarsNeck, Strings.ExtractAll_WristsRings, Strings.ExtractAll_Inventory,
    ];

    private string ProgressMessage => currentSection is >= 1 and <= 7 ? string.Format(Strings.ExtractAll_Extracting, SectionNames[currentSection - 1]) : Strings.ExtractAll_MateriaExtraction;
    private int shownExtractedCount;
    private bool isShowingFinished;

    public override void Enable() {
        button?.Dispose();
        button = new AddonButton("Materialize", addon => AtkResNodeHelper.GetNativeNode(addon, 2), AddonButton.Placement.ReplaceAnchor,
            label: () => NeedsFallbackAbort ? Strings.ExtractAll_ExtractingClickToAbort : Strings.ExtractAll_ExtractAll,
            onClick: ToggleExtract,
            enabled: () => !Extracting || NeedsFallbackAbort,
            pressThroughWhen: () => NeedsFallbackAbort);
        button.Enable();
        progressWindow = new GameProgressWindow(Strings.ExtractAll_ExtractAll, Strings.ExtractAll_EndExtraction, Abort);
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, ExtractionAddon, OnExtractionSetup);
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, ExtractionAddon, OnExtractionFinalize);
        if (TryGetAddonByName<AtkUnitBase>(ExtractionAddon, out var openAddon) && openAddon->IsReady)
            MakeRoomForButton(openAddon);
        Svc.Framework.Update += UpdateProgressCount;
        base.Enable();
    }

    private void OnExtractionSetup(AddonEvent type, AddonArgs args) => MakeRoomForButton((AtkUnitBase*)args.Addon.Address);

    private void OnExtractionFinalize(AddonEvent type, AddonArgs args) {
        if (args.Addon.Address == enlargedAddon) enlargedAddon = 0;
    }

    // Lines the button up with the divider above it, gives it the usual button height and grows the window to fit.
    private void MakeRoomForButton(AtkUnitBase* addon) {
        if (enlargedAddon == (nint)addon) return;

        var hint = addon->GetNodeById(HintTextNodeId);
        var separator = addon->GetNodeById(SeparatorNodeId);
        if (hint == null || separator == null) return;

        originalHintBounds = (hint->X, hint->Width, hint->Height);
        hint->SetXFloat(separator->X);
        hint->SetWidth(separator->Width);
        hint->SetHeight((ushort)ButtonHeight);
        ResizeWindow(addon, ExtraWindowHeight);
        enlargedAddon = (nint)addon;
    }

    private void RestoreLayout() {
        if (enlargedAddon == 0) return;
        if (TryGetAddonByName<AtkUnitBase>(ExtractionAddon, out var addon) && (nint)addon == enlargedAddon) {
            var hint = addon->GetNodeById(HintTextNodeId);
            if (hint != null) {
                hint->SetXFloat(originalHintBounds.X);
                hint->SetWidth(originalHintBounds.Width);
                hint->SetHeight(originalHintBounds.Height);
            }
            ResizeWindow(addon, -ExtraWindowHeight);
        }
        enlargedAddon = 0;
    }

    private static void ResizeWindow(AtkUnitBase* addon, int delta) {
        Heighten(addon->RootNode, delta);
        var windowNode = addon->GetComponentNodeById(WindowNodeId);
        if (windowNode == null) return;

        Heighten(&windowNode->AtkResNode, delta);
        if (windowNode->Component == null) return;

        foreach (var id in WindowFrameStretchedNodeIds)
            Heighten(windowNode->Component->UldManager.SearchNodeById(id), delta);
    }

    private static void Heighten(AtkResNode* node, int delta) {
        if (node != null) node->SetHeight((ushort)(node->Height + delta));
    }

    // Stopping is normally done from the progress window's button; this one only takes over if that window isn't up.
    private bool NeedsFallbackAbort => Extracting && progressWindow?.IsShown != true;

    private void ToggleExtract() {
        if (!Extracting)
            StartExtracting();
        else
            Abort();
    }

    internal void StartExtracting() {
        if (Extracting) return;

        // Don't start a run that has nothing to do; say so instead.
        if (!HasSpiritbondedItems()) {
            PrintModuleMessage(Strings.ExtractAll_NothingToExtract);
            return;
        }

        totalToExtract = CountSpiritbondedItems();
        shownExtractedCount = 0;
        isShowingFinished = false;
        currentSection = 0;
        progressWindow?.ShowProgress(0, totalToExtract, ProgressMessage);
        Extracting = true;
        TryExtractAll();
    }

    private void Abort() {
        Extracting = false;
        TaskManager.Abort();
        TaskManager.Enqueue(YesAlready.Unlock);
        ShowFinished(Strings.ExtractAll_MateriaExtractionStopped);
    }

    private void FinishExtracting() {
        Extracting = false;
        YesAlready.Unlock();
        ShowFinished(Strings.ExtractAll_MateriaExtractionComplete);
    }

    private string finishedMessage = "";
    private string shownMessage = "";

    private void ShowFinished(string message) {
        finishedMessage = message;
        isShowingFinished = true;
        shownExtractedCount = ExtractedCount;
        progressWindow?.ShowFinished(shownExtractedCount, message);
    }

    // Counted from what's still fully spiritbonded, as the game can take a moment after each confirm to update it.
    private int ExtractedCount => Math.Max(0, totalToExtract - CountSpiritbondedItems());

    // Keeps the window's count in step with the inventory, including the last item landing after the run ends.
    private void UpdateProgressCount(IFramework framework) {
        if (!Extracting && !isShowingFinished || progressWindow?.IsShown != true) return;
        var extracted = ExtractedCount;
        var message = ProgressMessage;
        if (extracted == shownExtractedCount && message == shownMessage) return;
        shownExtractedCount = extracted;
        shownMessage = message;
        if (isShowingFinished)
            progressWindow.ShowFinished(extracted, finishedMessage);
        else if (extracted < totalToExtract)
            progressWindow.ShowProgress(extracted, totalToExtract, message);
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

    private static bool HasSpiritbondedItems() => CountSpiritbondedItems() > 0;

    private static int CountSpiritbondedItems() {
        var count = 0;
        var im = InventoryManager.Instance();
        foreach (var type in ExtractableInventories) {
            var container = im->GetInventoryContainer(type);
            if (container == null) continue;

            for (var i = 0; i < container->Size; i++) {
                var item = container->GetInventorySlot(i);
                if (item != null && item->ItemId != 0 && item->SpiritbondOrCollectability == FullSpiritbond) count++;
            }
        }

        return count;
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
        TaskManager.Enqueue(FinishExtracting);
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
            currentSection = section;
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
        Svc.Framework.Update -= UpdateProgressCount;
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, ExtractionAddon, OnExtractionSetup);
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PreFinalize, ExtractionAddon, OnExtractionFinalize);
        RestoreLayout();
        button?.Dispose();
        button = null;
        if (Extracting) Abort();
        progressWindow?.Dispose();
        progressWindow = null;
        base.Disable();
    }
}
