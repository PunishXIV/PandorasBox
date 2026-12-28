using ECommons.Automation.NeoTaskManager;
using System;
using System.Collections.Generic;
using System.Linq;
using Strings = PandorasBox.Resources.Features.Commands.CommandsStrings;

namespace PandorasBox.Features.Commands;

// Extraction goes first so fully spiritbonded gear gives up its materia before desynthesis can take it.
public class CleanupCommand : CommandFeature {
    public override string Name => Strings.CleanupCommand_Name;
    public override string Command { get; set; } = "/pcleanup";
    public override string Description => Strings.CleanupCommand_Description;

    protected override void OnCommand(List<string> args) {
        if (TaskManager.IsBusy) return;

        EnqueueStep<ExtractAllCommand, UI.ExtractAll>(feature => feature.Extracting);
        EnqueueStep<ReduceAllCommand, UI.ReduceAll>(feature => feature.Reducing);
        EnqueueStep<DesynthAllCommand, UI.Desynth>(feature => feature.Desynthing);
    }

    private void EnqueueStep<TCommand, TFeature>(Func<TFeature, bool> isRunning)
        where TCommand : WindowRunCommand<TFeature> where TFeature : BaseFeature {
        if (P.Features.OfType<TCommand>().FirstOrDefault() is not { } command) return;

        command.EnqueueRun(TaskManager);
        // A whole run can take minutes, far past the task manager's usual timeout.
        TaskManager.Enqueue(() => command.RunFeature is not { } feature || !isRunning(feature), "WaitForRunToFinish",
            new TaskManagerConfiguration(timeLimitMS: (int)TimeSpan.FromMinutes(30).TotalMilliseconds));
        TaskManager.Enqueue(command.CloseWindow, "CloseWindow");
        // The next window's action is refused while the game is still closing this one.
        TaskManager.EnqueueDelay(500);
    }

    public override void DrawDebug() {
        DebugTools.Value("Busy", TaskManager.IsBusy);
        if (DebugTools.Button("Run", !TaskManager.IsBusy)) OnCommand([]);
        DebugTools.SameLine();
        if (DebugTools.Button("Stop", TaskManager.IsBusy)) TaskManager.Abort();
    }
}
