using ECommons.DalamudServices;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Collections.Generic;
using static ECommons.GenericHelpers;
using Strings = PandorasBox.Resources.Features.Commands.CommandsStrings;

namespace PandorasBox.Features.Commands;

// Presses the game's own Repair All, which repairs whatever the window's dropdown shows (equipped gear by default).
public unsafe class RepairCommand : CommandFeature {
    public override string Name => Strings.RepairCommand_Name;
    public override string Command { get; set; } = "/prepair";
    public override string Description => Strings.RepairCommand_Description;

    private const uint RepairGeneralAction = 6;

    private static bool IsRepairWindowReady => TryGetAddonByName<AddonRepair>("Repair", out var addon) && IsAddonReady(&addon->AtkUnitBase);

    protected override void OnCommand(List<string> args) {
        if (TaskManager.IsBusy) return;

        if (!IsRepairWindowReady) {
            if (GetActionStatus(ActionType.GeneralAction, RepairGeneralAction) != 0) {
                Svc.Chat.PrintError(Strings.WindowRunCommand_CannotOpenWindow);
                return;
            }

            UseAction(ActionType.GeneralAction, RepairGeneralAction);
        }

        TaskManager.Enqueue(() => IsRepairWindowReady, "WaitForRepairWindow");
        TaskManager.Enqueue(PressRepairAll, "PressRepairAll");
        TaskManager.Enqueue(ConfirmRepair, "ConfirmRepair");
    }

    private static void PressRepairAll() {
        if (TryGetAddonByName<AddonRepair>("Repair", out var addon))
            new AddonMaster.Repair(addon).RepairAll();
    }

    private static bool ConfirmRepair() {
        if (!TryGetAddonByName<AtkUnitBase>("SelectYesno", out var yesno) || !IsAddonReady(yesno)) return false;
        new AddonMaster.SelectYesno(yesno).Yes();
        return true;
    }

    public override void DrawDebug() {
        DebugTools.Action(ActionType.GeneralAction, RepairGeneralAction);
        DebugTools.Addon("Repair");
        DebugTools.Addon("SelectYesno");
        if (DebugTools.Button("Run", !TaskManager.IsBusy)) OnCommand([]);
    }
}
