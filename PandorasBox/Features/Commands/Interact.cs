using FFXIVClientStructs.FFXIV.Client.Game.Control;
using System.Collections.Generic;
using ECommons.DalamudServices;
using Strings = PandorasBox.Resources.Features.Commands.CommandsStrings;

namespace PandorasBox.Features.Commands;

public class InteractCommand : CommandFeature {
    public override string Name => Strings.InteractCommand_Name;
    public override string Command { get; set; } = "/pinteract";

    public override string[] Alias => ["/pint"];

    public override string Description => Strings.InteractCommand_Description;

    public override unsafe void DrawDebug() {
        DebugTools.Value("Target", DebugTools.Describe(Svc.Targets.Target));
        var target = TargetSystem.Instance()->Target;
        DebugTools.Check("Target can be interacted with", target != null && target->GetIsTargetable());
        if (DebugTools.Button("Interact now", target != null))
            TargetSystem.Instance()->InteractWithObject(target);
    }

    protected override unsafe void OnCommand(List<string> args) {
        var target = TargetSystem.Instance()->Target;
        if (target != null)
            TargetSystem.Instance()->InteractWithObject(target);
    }
}
