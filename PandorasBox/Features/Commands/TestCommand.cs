using ECommons.DalamudServices;
using PandorasBox.FeaturesSetup;
using System.Collections.Generic;
using System.Linq;
using Strings = PandorasBox.Resources.Features.Commands.CommandsStrings;

namespace PandorasBox.Features.Commands;

public unsafe class TestCommand : CommandFeature {
    public override string Name => Strings.TestCommand_Name;
    public override string Command { get; set; } = "/pan-test";
    public override string[] Alias => ["/pan-t"];

    public override List<string> Parameters => ["test", "test2", "test3"];
    public override string Description => Strings.TestCommand_Description;

    public override FeatureType FeatureType => FeatureType.Commands;

    public override bool Disabled => true;
    public override void DrawDebug() {
        DebugTools.Hint("A placeholder command, switched off. Each button runs it with one of its parameters, which prints a line in chat.");
        foreach (var parameter in Parameters) {
            if (DebugTools.SmallButton(parameter, parameter)) OnCommand([parameter]);
            DebugTools.SameLine();
        }
        DebugTools.NewLine();
    }

    protected override void OnCommand(List<string> args) {
        foreach (var p in Parameters) {
            if (args.Any(x => x == p)) {
                Svc.Chat.Print(string.Format(Strings.TestCommand_ExecutedWithArgument, p));
            }
        }
    }
}
