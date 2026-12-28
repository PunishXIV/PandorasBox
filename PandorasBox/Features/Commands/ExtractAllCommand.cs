using PandorasBox.Features.UI;
using Strings = PandorasBox.Resources.Features.Commands.CommandsStrings;

namespace PandorasBox.Features.Commands;

public class ExtractAllCommand : WindowRunCommand<ExtractAll> {
    public override string Name => Strings.ExtractAllCommand_Name;
    public override string Command { get; set; } = "/pextract";
    public override string Description => Strings.ExtractAllCommand_Description;
    protected override bool TryOpenWindow() => TryUseGeneralAction(14); // Materia Extraction
    protected override string AddonName => "Materialize";
    protected override void StartRun(ExtractAll feature) => feature.StartExtracting();
}
