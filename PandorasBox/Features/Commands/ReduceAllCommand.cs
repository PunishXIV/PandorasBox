using PandorasBox.Features.UI;
using Strings = PandorasBox.Resources.Features.Commands.CommandsStrings;

namespace PandorasBox.Features.Commands;

public class ReduceAllCommand : WindowRunCommand<ReduceAll> {
    public override string Name => Strings.ReduceAllCommand_Name;
    public override string Command { get; set; } = "/preduce";
    public override string Description => Strings.ReduceAllCommand_Description;
    protected override bool TryOpenWindow() => TryUseGeneralAction(21); // Aetherial Reduction
    protected override string AddonName => "PurifyItemSelector";
    protected override void StartRun(ReduceAll feature) => feature.StartReducing();
}
