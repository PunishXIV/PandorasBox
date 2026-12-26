using ECommons;
using ECommons.Automation;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using PandorasBox.FeaturesSetup;
using System;
using System.Linq;
using Strings = PandorasBox.Resources.Features.Other.OtherStrings;

namespace PandorasBox.Features.Other;

internal class AfkDummyReset : Feature<AfkDummyReset.Configs> {
    public override string Name => Strings.AfkDummyReset_Name;

    public override string Description => Strings.AfkDummyReset_Description;

    public override FeatureType FeatureType => FeatureType.Other;

    public override bool UseAutoConfig => true;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.AfkDummyReset_InactivityTimerSeconds), EditorSize = 300, IntMax = 120, IntMin = 1, EnforcedLimit = true)]
        public int InactivityTimer = 1;
    }

    public override void Enable() {
        base.Enable();
    }

    public override unsafe bool UseActionDetour(ActionManager* actionManager, ActionType actionType, uint actionId, ulong targetId, uint extraParam, ActionManager.UseActionMode mode, uint comboRouteId, bool* outOptAreaTargeted) {
        if (actionType is ActionType.Action) {
            try {
                if (TaskManager.IsBusy) {
                    TaskManager.Abort();
                }

                var delay = Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Action>().TryGetRow(actionManager->GetAdjustedActionId(actionId), out var act) ? Config.InactivityTimer * 1000 + act.Cast100ms * 100 : Config.InactivityTimer * 1000;
                TaskManager.EnqueueDelay(delay);
                TaskManager.Enqueue(() => { Chat.SendMessage("/presetenmity"); });
            }
            catch (Exception ex) {
                ex.Log();
            }
        }
        return base.UseActionDetour(actionManager, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
    }

    public override void DrawDebug() {
        DebugTools.Value("Resets after", $"{Config.InactivityTimer}s plus the action's cast time");
        DebugTools.Value("Striking dummies within 50y", DebugTools.Nearby(50).Count(x => x is Dalamud.Game.ClientState.Objects.Types.IBattleChara { NameId: 541 }));
        DebugTools.Check("A reset is pending", TaskManager.IsBusy);
        if (DebugTools.Button("Simulate using an action", tooltip: "Starts the countdown as an action with no cast time would.")) {
            TaskManager.Abort();
            TaskManager.EnqueueDelay(Config.InactivityTimer * 1000);
            TaskManager.Enqueue(() => { Chat.SendMessage("/presetenmity"); });
        }
        DebugTools.SameLine();
        if (DebugTools.Button("Reset now"))
            Chat.SendMessage("/presetenmity");
    }

    public override void Disable() {
        base.Disable();
    }
}
