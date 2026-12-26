using ECommons.DalamudServices;
using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using ECommons.Logging;
using Strings = PandorasBox.Resources.Features.Commands.CommandsStrings;

namespace PandorasBox.Features.Commands;

internal class UseItem : CommandFeature {
    public override string Command { get; set; } = "/puseitem";
    public override string Name => Strings.UseItem_Name;
    public override string Description => Strings.UseItem_Description;

    public override List<string> Parameters => ["itemName"];

    private string debugQuery = string.Empty;
    private (string Query, uint ItemId, uint KeyItemId) debugMatch = ("", 0, 0);

    public override unsafe void DrawDebug() {
        DebugTools.Input("Name or id", ref debugQuery);
        if (debugQuery.Length == 0) return;
        if (debugMatch.Query != debugQuery) {
            var name = debugQuery.Replace("\"", "").ToLower().Trim();
            uint itemId, keyItemId;
            if (uint.TryParse(debugQuery.Split(' ')[0].Trim(), out var id)) {
                itemId = Svc.Data.GetExcelSheet<Item>().TryGetRow(id, out var item) && !item.Name.IsEmpty ? id : 0;
                keyItemId = Svc.Data.GetExcelSheet<EventItem>().TryGetRow(id, out var key) && !key.Name.IsEmpty ? id : 0;
            }
            else {
                itemId = Svc.Data.GetExcelSheet<Item>().FirstOrDefault(x => x.Name.ToString().Contains(name, StringComparison.CurrentCultureIgnoreCase)).RowId;
                keyItemId = Svc.Data.GetExcelSheet<EventItem>().FirstOrDefault(x => x.Name.ToString().Contains(name, StringComparison.CurrentCultureIgnoreCase)).RowId;
            }
            debugMatch = (debugQuery, itemId, keyItemId);
        }
        if (debugQuery.Trim().Equals("aether compass", StringComparison.OrdinalIgnoreCase))
            DebugTools.Hint("Special case: uses the Aether Compass action instead of an item.");
        if (DebugTools.Check("Item found", debugMatch.ItemId != 0, debugMatch.ItemId != 0 ? $"{DebugTools.ItemName(debugMatch.ItemId)} ({debugMatch.ItemId})" : null))
            DebugTools.ItemCount(debugMatch.ItemId, "Carried");
        var keyName = debugMatch.KeyItemId != 0 && Svc.Data.GetExcelSheet<EventItem>().TryGetRow(debugMatch.KeyItemId, out var keyItem) ? keyItem.Name.ToString() : null;
        DebugTools.Check("Key item found", debugMatch.KeyItemId != 0, keyName != null ? $"{keyName} ({debugMatch.KeyItemId}), used only if no item matches" : null);
        if (DebugTools.Button("Use it", debugMatch.ItemId != 0 || debugMatch.KeyItemId != 0))
            OnCommand([.. debugQuery.Split(' ')]);
    }

    protected override unsafe void OnCommand(List<string> args) {
        if (args == null || args.Count == 0) {
            DuoLog.Error(Strings.UseItem_NoItemNameOrIDProvided);
            return;
        }

        var argName = string.Join(' ', args).Replace("\"", "").ToLower().Trim();

        // Special case for Aether Compass
        if (argName == "aether compass") {
            UseAction(ActionType.Action, 26988);
            return;
        }

        Item item;
        EventItem keyItem;
        uint id = 0;

        // Try to parse as item ID
        if (uint.TryParse(args[0].Trim(), out id)) {
            Svc.Data.GetExcelSheet<Item>().TryGetRow(id, out item);
            Svc.Data.GetExcelSheet<EventItem>().TryGetRow(id, out keyItem);
        }
        else {
            item = Svc.Data.GetExcelSheet<Item>().FirstOrDefault(x =>
                x.Name.ToString().Contains(argName, StringComparison.CurrentCultureIgnoreCase));
            keyItem = Svc.Data.GetExcelSheet<EventItem>().FirstOrDefault(x =>
                x.Name.ToString().Contains(argName, StringComparison.CurrentCultureIgnoreCase));
        }

        // Check if item or key item was found
        bool itemValid = item.RowId != 0 && !string.IsNullOrEmpty(item.Name.ToString());
        bool keyItemValid = keyItem.RowId != 0 && !string.IsNullOrEmpty(keyItem.Name.ToString());

        if (!itemValid && !keyItemValid) {
            DuoLog.Error(string.Format(Strings.UseItem_ItemNotFound, argName));
            return;
        }

        if (itemValid)
            Use(item);
        else
            Use(keyItem);
    }

    private unsafe void Use(object item) {
        if (item is Item normalItem) {
            var id = normalItem.RowId;
            if (InventoryManager.Instance()->GetInventoryItemCount(id, true) > 0)
                id += 1_000_000;

            AgentInventoryContext.Instance()->UseItem(id);
        }
        else if (item is EventItem keyItem) {
            var id = keyItem.RowId;
            AgentInventoryContext.Instance()->UseItem(id, InventoryType.KeyItems);
        }
    }
}
