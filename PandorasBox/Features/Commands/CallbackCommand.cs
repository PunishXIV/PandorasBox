using ECommons.Automation;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Collections.Generic;
using System.Linq;
using static ECommons.GenericHelpers;
using PandorasBox.UI;
using Strings = PandorasBox.Resources.Features.Commands.CommandsStrings;

namespace PandorasBox.Features.Commands;

public unsafe class CallbackCommand : CommandFeature {
    public override string Name => Strings.CallbackCommand_Name;
    public override string Command { get; set; } = "/pcallback";
    public override string[] Alias => ["/pcall"];

    public override List<string> Parameters => ["addonName", "updateStateBool", "atkValues"];
    public override string Description => Strings.CallbackCommand_Description;

    private string debugAddon = string.Empty;
    private string debugValues = string.Empty;
    private bool debugUpdate = true;
    private string? debugParsedFrom;
    private List<object> debugParsed = [];

    public override void DrawDebug() {
        DebugTools.Input("Window", ref debugAddon, 64);
        AtkUnitBase* addon = null;
        if (debugAddon.Length > 0) addon = DebugTools.Addon(debugAddon);
        DebugTools.Toggle("Update state", ref debugUpdate);
        DebugTools.Input("Values", ref debugValues);

        // Parsed only when the text changes: the parser logs unclosed quotes
        if (debugParsedFrom != debugValues) {
            debugParsedFrom = debugValues;
            debugParsed = debugValues.Length == 0 ? [] : ParseValueArguments([.. debugValues.Split(' ')], 0);
        }
        DebugTools.Value("Read as", debugParsed.Count == 0 ? "(no values)" : string.Join(", ", debugParsed.Select(v => $"{v} ({v.GetType().Name})")));
        DebugTools.Value("Same as typing", $"{Command} {debugAddon} {debugUpdate.ToString().ToLower()} {debugValues}".TrimEnd());
        if (DebugTools.Button("Fire the callback", addon != null))
            Callback.Fire(addon, debugUpdate, [.. debugParsed]);

        if (addon != null) {
            DebugTools.Group("The window's current values");
            DebugTab.DrawAtkValues(addon);
        }
    }

    protected override void OnCommandInternal(string _, string args) {
        OnCommand([.. args.Split(' ')]);
    }

    protected override void OnCommand(List<string> args) {
        if (!TryGetAddonByName<AtkUnitBase>(args[0], out var addonArg)) {
            Svc.Log.Debug($"Invalid addon {args[0]}. Please follow \"{Command} <addon> <bool> <atkValues>\"");
            return;
        }
        if (!bool.TryParse(args[1], out var boolArg)) {
            Svc.Log.Debug($"Invalid bool. Please follow \"{Command} <addon> <bool> <atkValues>\"");
            return;
        }

        var valueArgs = ParseValueArguments(args, 2);
        Callback.Fire(addonArg, boolArg, [.. valueArgs]);
    }

    private static List<object> ParseValueArguments(List<string> args, int startIndex) {
        var valueArgs = new List<object>();

        var current = "";
        var inQuotes = false;

        for (var i = startIndex; i < args.Count; i++) {
            if (!inQuotes) {
                if (args[i].StartsWith("\"")) {
                    inQuotes = true;
                    current = args[i].TrimStart('"');
                }
                else {
                    if (int.TryParse(args[i], out var iValue)) valueArgs.Add(iValue);
                    else if (uint.TryParse(args[i].TrimEnd('U', 'u'), out var uValue)) valueArgs.Add(uValue);
                    else if (bool.TryParse(args[i], out var bValue)) valueArgs.Add(bValue);
                    else valueArgs.Add(args[i]);
                }
            }
            else {
                if (args[i].EndsWith("\"")) {
                    inQuotes = false;
                    current += " " + args[i].TrimEnd('"');
                    valueArgs.Add(current);
                    current = "";
                }
                else {
                    current += " " + args[i];
                }
            }
        }

        if (!string.IsNullOrEmpty(current)) {
            Svc.Log.Debug("Error: Unclosed quotes.");
        }

        return valueArgs;
    }
}
