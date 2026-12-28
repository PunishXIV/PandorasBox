using ECommons.Automation;
using PandorasBox.Features.UI;
using Strings = PandorasBox.Resources.Features.Commands.CommandsStrings;

namespace PandorasBox.Features.Commands;

public class EntrustDuplicatesCommand : WindowRunCommand<EntrustChocoboDuplicates> {
    public override string Name => Strings.EntrustDuplicatesCommand_Name;
    public override string Command { get; set; } = "/pentrust";
    public override string Description => Strings.EntrustDuplicatesCommand_Description;
    protected override string AddonName => "InventoryBuddy";

    protected override bool TryOpenWindow() {
        Chat.ExecuteCommand("/saddlebag");
        return true;
    }

    protected override void StartRun(EntrustChocoboDuplicates feature) => feature.EntrustDuplicates();
}
