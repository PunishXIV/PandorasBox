using Dalamud.Game.Text.SeStringHandling;
using ECommons.DalamudServices;
using PandorasBox.FeaturesSetup;
using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using ECommons;
using Strings = PandorasBox.Resources.Features.Commands.CommandsStrings;

namespace PandorasBox.Features.Commands;

public unsafe class ItemLinkCommand : CommandFeature {
    public override string Name => Strings.ItemLinkCommand_Name;
    public override string Command { get; set; } = "/plink";
    public override List<string> Parameters => ["[<item name>], [<id>]"];
    public override string Description => Strings.ItemLinkCommand_Description;

    public override FeatureType FeatureType => FeatureType.Commands;

    private string debugQuery = string.Empty;
    private (string Query, uint Id) debugMatch = ("", 0);

    public override void DrawDebug() {
        DebugTools.Input("Name or id", ref debugQuery);
        if (debugQuery.Length == 0) return;
        if (debugMatch.Query != debugQuery) {
            var sheet = Svc.Data.GetExcelSheet<Item>(Svc.ClientState.ClientLanguage);
            var name = debugQuery.Replace("\"", "");
            var id = uint.TryParse(debugQuery.Split(' ')[0].Trim(), out var parsed)
                ? sheet.TryGetRow(parsed, out var byId) ? byId.RowId : 0
                : sheet.FirstOrDefault(x => x.Name.ToString().Contains(name, StringComparison.CurrentCultureIgnoreCase)).RowId;
            debugMatch = (debugQuery, id);
        }
        DebugTools.Check("Found", debugMatch.Id != 0, debugMatch.Id != 0 ? $"{DebugTools.ItemName(debugMatch.Id)} ({debugMatch.Id})" : null);
        if (DebugTools.Button("Print the link in chat", debugMatch.Id != 0))
            PrintModuleMessage(GetItemLink(debugMatch.Id));
    }

    protected override void OnCommand(List<string> args) {
        var item = Svc.Data.GetExcelSheet<Item>(Svc.ClientState.ClientLanguage).GetRow(0);
        var argName = string.Join(' ', args).Replace("\"", "");

        if (uint.TryParse(args[0].Trim(), out var id))
            item = Svc.Data.GetExcelSheet<Item>(Svc.ClientState.ClientLanguage).GetRow(id);
        else
            item = Svc.Data.GetExcelSheet<Item>().FirstOrDefault(x => x.Name.ToString().Contains(argName, StringComparison.CurrentCultureIgnoreCase));

        PrintModuleMessage(GetItemLink(item.RowId));
    }

    public static SeString GetItemLink(uint id) {
        if (!Svc.Data.GetExcelSheet<Item>(Svc.ClientState.ClientLanguage).TryGetFirst(x => x.RowId == id, out var item))
            return new SeString(new TextPayload($"Item#{id}"));

        var link = SeString.CreateItemLink(item, false);
        // TODO: remove in Dalamud v9
        link.Payloads.Add(UIGlowPayload.UIGlowOff);
        link.Payloads.Add(UIForegroundPayload.UIForegroundOff);
        return link;
    }
}
