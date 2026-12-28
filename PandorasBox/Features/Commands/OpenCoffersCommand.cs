using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using PandorasBox.Features.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using Strings = PandorasBox.Resources.Features.Commands.CommandsStrings;

namespace PandorasBox.Features.Commands;

public unsafe class OpenCoffersCommand : CommandFeature {
    public override string Name => Strings.OpenCoffersCommand_Name;
    public override string Command { get; set; } = "/popen";
    public override string Description => Strings.OpenCoffersCommand_Description;

    private static OpenAllCoffers? CoffersFeature => P.Features.OfType<OpenAllCoffers>().FirstOrDefault();

    // With no name given, every openable stack in the inventory is opened.
    protected override void OnCommand(List<string> args) {
        if (CoffersFeature is not { } feature) return;
        if (!feature.Enabled) {
            Svc.Chat.PrintError(string.Format(Strings.WindowRunCommand_FeatureDisabled, feature.Name));
            return;
        }

        var search = string.Join(' ', args).Trim();
        var matches = OpenableItemsCarried()
            .Where(id => search.Length == 0 || ItemName(id).Contains(search, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count == 0) {
            Svc.Chat.PrintError(Strings.OpenCoffersCommand_NothingToOpen);
            return;
        }

        foreach (var id in matches)
            feature.OpenAll(id);
    }

    private static string ItemName(uint itemId) => Svc.Data.GetExcelSheet<Item>().GetRow(itemId).Name.ToString();

    private static HashSet<uint> OpenableItemsCarried() {
        var found = new HashSet<uint>();
        foreach (var type in new[] { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 }) {
            var container = InventoryManager.Instance()->GetInventoryContainer(type);
            for (var i = 0; i < container->Size; i++) {
                var id = container->GetInventorySlot(i)->ItemId;
                if (id != 0 && OpenAllCoffers.CanOpenAll(id)) found.Add(id);
            }
        }

        return found;
    }

    public override void DrawDebug() {
        DebugTools.Value("Open All Coffers enabled", CoffersFeature?.Enabled ?? false);
        foreach (var id in OpenableItemsCarried())
            DebugTools.Value(ItemName(id), InventoryManager.Instance()->GetInventoryItemCount(id));
        if (DebugTools.Button("Open everything")) OnCommand([]);
    }
}
