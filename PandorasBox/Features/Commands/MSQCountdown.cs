using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using System.Collections.Generic;
using System.Linq;

namespace PandorasBox.Features.Commands;

public unsafe class MSQCountdown : CommandFeature {
    public override string Name => "MSQ Countdown";

    public override bool Disabled => false;

    public override string Description => "Prints a message in chat with how many main scenario quests left in the current expansion you have to complete.";

    public override string Command { get; set; } = "/pmsq";

    private List<(string Expansion, int Total, int Completed)>? debugCounts;

    public override void DrawDebug() {
        DebugTools.Value("Starting city", PlayerState.Instance()->StartTown);
        if (DebugTools.Button("Count main scenario quests per expansion")) {
            var uim = UIState.Instance();
            var quests = Svc.Data.GetExcelSheet<Quest>().Where(x => x.JournalGenre.Value.Icon == 61412 && !string.IsNullOrEmpty(x.Name.ToString())).ToList();
            debugCounts = [];
            foreach (var expansion in Svc.Data.GetExcelSheet<ExVersion>()) {
                var total = 0;
                var completed = 0;
                foreach (var quest in quests.Where(q => q.Expansion.RowId == expansion.RowId)) {
                    total++;
                    if (uim->IsUnlockLinkUnlockedOrQuestCompleted(quest.RowId, quest.TodoParams.Max(x => x.ToDoCompleteSeq))) completed++;
                }
                debugCounts.Add((expansion.Name.ToString(), total, completed));
            }
        }
        if (debugCounts == null) return;
        DebugTools.Hint("Raw counts. For A Realm Reborn the command also takes off the other starting cities' quests.");
        using var table = DebugTools.Table("###msq", debugCounts.Count, "Expansion", "Quests", "Completed", "Left");
        if (!table) return;
        foreach (var (expansion, total, completed) in debugCounts)
            DebugTools.Row(expansion, total, completed, total - completed);
    }

    protected override void OnCommand(List<string> args) {
        string debug = "";
        if (args.Count > 0) {
            debug = args[0];
        }

        var questsheet = Svc.Data.GetExcelSheet<Quest>();
        var uim = UIState.Instance();

        var filteredList = questsheet.Where(x => x.JournalGenre.Value.Icon == 61412 && !string.IsNullOrEmpty(x.Name.ToString()));
        var CurrentExpansion = Svc.Data.GetExcelSheet<ExVersion>().GetRow(0);

        if (debug == "") {
            foreach (var quest in filteredList) {
                if (uim->IsUnlockLinkUnlockedOrQuestCompleted(quest.RowId, quest.TodoParams.Max(x => x.ToDoCompleteSeq))) {
                    if (quest.Expansion.Value.RowId > CurrentExpansion.RowId)
                        CurrentExpansion = quest.Expansion.Value;
                }
            }
        }
        else {
            CurrentExpansion = debug.ToLower() switch {
                "arr" => Svc.Data.GetExcelSheet<ExVersion>().GetRow(0),
                "hw" => Svc.Data.GetExcelSheet<ExVersion>().GetRow(1),
                "stb" => Svc.Data.GetExcelSheet<ExVersion>().GetRow(2),
                "shb" => Svc.Data.GetExcelSheet<ExVersion>().GetRow(3),
                "ew" => Svc.Data.GetExcelSheet<ExVersion>().GetRow(4),
                "dt" => Svc.Data.GetExcelSheet<ExVersion>().GetRow(5),
                _ => throw new System.NotImplementedException()
            };
        }

        int completed = 0;
        var totalMSQ = filteredList.Count(x => x.Expansion.RowId == CurrentExpansion.RowId);

        int uncompleted = 0;
        foreach (var quest in filteredList.Where(x => x.Expansion.RowId == CurrentExpansion.RowId).OrderBy(x => x.Name.ToString())) {
            if (uim->IsUnlockLinkUnlockedOrQuestCompleted(quest.RowId, quest.TodoParams.Max(x => x.ToDoCompleteSeq))) {
                Svc.Log.Debug($"{quest.Name} - Completed!");
                completed++;
            }
            else {
                Svc.Log.Error($"{quest.Name} - Not Completed!");
                uncompleted++;
            }
        }

        Svc.Log.Info($"{uncompleted} quests not done, total MSQ is {totalMSQ}.");
        if (CurrentExpansion.RowId == 0) {
            if (PlayerState.Instance()->StartTown != 1)
                totalMSQ -= 23;

            if (PlayerState.Instance()->StartTown != 2)
                totalMSQ -= 23;

            if (PlayerState.Instance()->StartTown != 3)
                totalMSQ -= 24;

            totalMSQ -= 8;
        }

        var diff = totalMSQ - completed;

        Svc.Log.Debug($"{diff} - {totalMSQ} {completed}");
        if (diff > 0) {
            if (Svc.Data.GetExcelSheet<ExVersion>().Max(x => x.RowId) == CurrentExpansion.RowId) {
                Svc.Chat.Print($"You are currently in {CurrentExpansion.Name} with {diff} quests until completion.");
            }
            else {
                Svc.Chat.Print($"You are currently in {CurrentExpansion.Name} with {diff} quests until {Svc.Data.GetExcelSheet<ExVersion>().GetRow(CurrentExpansion.RowId + 1).Name}");
            }
        }

        if (diff == 0) {
            if (Svc.Data.GetExcelSheet<ExVersion>().Max(x => x.RowId) == CurrentExpansion.RowId) {
                Svc.Chat.Print($"Congratulations! You have no more MSQ quests to complete.... for now!");
            }
            else {
                Svc.Chat.Print($"Congratulations on beating {CurrentExpansion.Name}! Onwards to {Svc.Data.GetExcelSheet<ExVersion>().GetRow(CurrentExpansion.RowId + 1).Name}!!!");
            }
        }

        if (diff < 0) {
            Svc.Chat.PrintError($"Something is wrong, you apparently have {diff} quests left? Surely not. Please contact the developer.");
        }
    }
}
