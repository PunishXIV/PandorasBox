using PandorasBox.Features.UI;
using Strings = PandorasBox.Resources.Features.Commands.CommandsStrings;

namespace PandorasBox.Features.Commands;

public class DesynthAllCommand : WindowRunCommand<Desynth> {
    public override string Name => Strings.DesynthAllCommand_Name;
    public override string Command { get; set; } = "/pdesynth";
    public override string Description => Strings.DesynthAllCommand_Description;
    protected override bool TryOpenWindow() => TryUseGeneralAction(5); // Desynthesis
    protected override string AddonName => "SalvageItemSelector";
    protected override void StartRun(Desynth feature) => feature.StartDesynth();
}
