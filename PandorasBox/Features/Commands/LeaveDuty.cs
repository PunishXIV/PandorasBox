using ECommons.Automation;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Collections.Generic;
using static ECommons.GenericHelpers;
using Strings = PandorasBox.Resources.Features.Commands.CommandsStrings;

namespace PandorasBox.Features.Commands;

internal class LeaveDuty : CommandFeature {
    public override string Name => Strings.LeaveDuty_Name;
    public override string Command { get; set; } = "/pdfleave";

    public override string Description => Strings.LeaveDuty_Description;
    public override unsafe void DrawDebug() {
        DebugTools.Check("In a duty", CurrentDutyId != 0, $"duty {CurrentDutyId}");
        DebugTools.Condition(Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat, false);
        DebugTools.Addon("ContentsFinderMenu");
        DebugTools.Addon("SelectYesno");
        DebugTools.Hint("The command opens the duty finder menu, picks Leave and confirms, all in one frame.");
    }

    protected override unsafe void OnCommand(List<string> args) {
        if (CurrentDutyId != 0 && !Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat]) {
            Chat.SendMessage("/dfinder");
            if (TryGetAddonByName<AtkUnitBase>("ContentsFinderMenu", out var ui)) {
                Callback.Fire(ui, true, 0);
                Callback.Fire(ui, false, -2);

                if (TryGetAddonByName<AtkUnitBase>("SelectYesno", out var yesno))
                    Callback.Fire(yesno, true, 0);
            }
        }
        else {
            if (CurrentDutyId == 0) {
                Svc.Chat.PrintError(Strings.LeaveDuty_NotInADuty);
                return;
            }

            if (Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat]) {
                Svc.Chat.PrintError(Strings.LeaveDuty_CannotLeaveDuringCombat);
                return;
            }
        }
    }
}
