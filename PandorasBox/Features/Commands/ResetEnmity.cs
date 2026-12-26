using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;
using Character = Dalamud.Game.ClientState.Objects.Types.ICharacter;
using System;
using Strings = PandorasBox.Resources.Features.Commands.CommandsStrings;

namespace PandorasBox.Features.Commands;

public unsafe class ResetEnmity : CommandFeature {
    public override string Name => Strings.ResetEnmity_Name;
    public override string Command { get; set; } = "/presetenmity";
    public override string[] Alias => ["/pre"];

    public override List<string> Parameters => ["t", "a"];
    public override string Description => Strings.ResetEnmity_Description;
    public override void DrawDebug() {
        DebugTools.Value("Target", DebugTools.Describe(Svc.Targets.Target));
        DebugTools.Check("Target is a striking dummy", Svc.Targets.Target is Character { NameId: 541 });
        var dummies = Svc.Objects.Where(x => x is IBattleChara ch && ch.NameId == 541).ToList();
        if (DebugTools.Button("Reset target")) ResetTarget();
        DebugTools.SameLine();
        if (DebugTools.Button($"Reset all ({dummies.Count})", dummies.Count > 0)) ResetAll();
        DebugTools.Hint("\"t\" resets only the current target; anything else (or nothing) resets every dummy.");

        if (dummies.Count == 0) return;
        using var table = DebugTools.Table("###dummies", dummies.Count, "Dummy", "Id", "Distance", "");
        if (!table) return;
        foreach (var dummy in dummies) {
            DebugTools.BeginRow();
            DebugTools.Cell(dummy.Name.TextValue);
            DebugTools.Cell($"{dummy.GameObjectId:X}");
            DebugTools.Cell($"{Vector3Distance(dummy)}y");
            DebugTools.Cell();
            if (DebugTools.SmallButton("Reset", dummy.GameObjectId)) Reset(dummy.GameObjectId);
        }
    }

    private static string Vector3Distance(IGameObject obj) =>
        Svc.Objects.LocalPlayer is { } player ? $"{System.Numerics.Vector3.Distance(player.Position, obj.Position):0.0}" : "?";

    protected override void OnCommand(List<string> args) {
        if (args.Any(a => a.Equals("t", StringComparison.OrdinalIgnoreCase) || a.Equals("target", StringComparison.OrdinalIgnoreCase)))
            ResetTarget();
        else
            ResetAll();
    }

    private static void ResetTarget() {
        if (Svc.Targets.Target is Character { NameId: 541, GameObjectId: var id })
            Reset(id);
    }

    private static void ResetAll() {
        foreach (var dummy in Svc.Objects.Where(x => x is IBattleChara ch && ch.NameId == 541))
            Reset(dummy.GameObjectId);
    }

    private static void Reset(ulong GameObjectId) {
        Svc.Log.Information($"Resetting enmity {GameObjectId}");
        Svc.Log.Debug($"Reset enmity of {GameObjectId} returned: {GameMain.ExecuteCommand(319, (int)GameObjectId)}");
    }
}
