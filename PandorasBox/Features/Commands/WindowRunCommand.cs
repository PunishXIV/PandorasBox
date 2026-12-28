using ECommons.Automation.NeoTaskManager;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Collections.Generic;
using System.Linq;
using static ECommons.GenericHelpers;
using Strings = PandorasBox.Resources.Features.Commands.CommandsStrings;

namespace PandorasBox.Features.Commands;

// Opens a game window if it isn't up yet, then starts the "do all" run of the feature that adds a button to it.
public abstract unsafe class WindowRunCommand<TFeature> : CommandFeature where TFeature : BaseFeature {
    protected abstract string AddonName { get; }
    protected abstract void StartRun(TFeature feature);

    // Asks the game to open the window; false when it can't right now.
    protected abstract bool TryOpenWindow();

    protected virtual string CannotOpenWindowMessage => Strings.WindowRunCommand_CannotOpenWindow;

    // Override when opening the window can take longer than the task manager's usual timeout.
    protected virtual TaskManagerConfiguration? WaitForWindowConfiguration => null;

    // True once the window is ready, false to keep waiting, null to give up.
    protected virtual bool? CheckWindowOpening() => IsWindowReady;

    internal TFeature? RunFeature => P.Features.OfType<TFeature>().FirstOrDefault();

    protected bool IsWindowReady => TryGetAddonByName<AtkUnitBase>(AddonName, out var addon) && IsAddonReady(addon);

    protected static bool TryUseGeneralAction(uint generalActionId)
        => GetActionStatus(ActionType.GeneralAction, generalActionId) == 0 && UseAction(ActionType.GeneralAction, generalActionId);

    protected override void OnCommand(List<string> args) => EnqueueRun(TaskManager);

    // Done on the given task manager so a chain of these can run one after another.
    internal void EnqueueRun(TaskManager taskManager) {
        var canStart = false;
        taskManager.Enqueue(() => { canStart = TryPrepareWindow(); }, "OpenWindow");
        taskManager.Enqueue(() => {
            if (!canStart) return true;
            var opening = CheckWindowOpening();
            if (opening == null) canStart = false;
            return opening != false;
        }, "WaitForWindow", WaitForWindowConfiguration);
        taskManager.Enqueue(() => { if (canStart) StartRun(RunFeature!); }, "StartRun");
    }

    private bool TryPrepareWindow() {
        if (RunFeature is not { } feature) return false;
        if (!feature.Enabled) {
            Svc.Chat.PrintError(string.Format(Strings.WindowRunCommand_FeatureDisabled, feature.Name));
            return false;
        }

        if (IsWindowReady || TryOpenWindow()) return true;

        Svc.Chat.PrintError(CannotOpenWindowMessage);
        return false;
    }

    internal void CloseWindow() {
        if (TryGetAddonByName<AtkUnitBase>(AddonName, out var addon)) addon->Close(true);
    }

    public override void DrawDebug() {
        DebugTools.Value("Run feature enabled", RunFeature?.Enabled ?? false);
        DebugTools.Addon(AddonName);
        if (DebugTools.Button("Run")) OnCommand([]);
    }
}
