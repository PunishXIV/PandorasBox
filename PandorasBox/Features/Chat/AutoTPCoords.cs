using Dalamud.Bindings.ImGui;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using ECommons;
using ECommons.DalamudServices;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using PandorasBox.IPC;
using System;
using System.Collections.Generic;
using System.Linq;
using Strings = PandorasBox.Resources.Features.Chat.ChatStrings;

namespace PandorasBox.Features.ChatFeature;

internal class AutoTPCoords : Feature<AutoTPCoords.Configs> {
    public override string Name => Strings.AutoTPCoords_Name;

    public override string Description => Strings.AutoTPCoords_Description;

    public override FeatureType FeatureType => FeatureType.ChatFeature;

    public override bool UseAutoConfig => false;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.IncludeSonarLinks))]
        public bool IncludeSonar = false;

        [FeatureConfigOption(nameof(Strings.IgnorePosFlags))]
        public bool IgnorePOS = false;

        public List<XivChatType> FilteredChannels = [];

        [FeatureConfigOption(nameof(Strings.AutoTPCoords_DisableInSameZone))]
        public bool DisableSameZone = false;
    }

    public List<MapLinkMessage> MapLinkMessageList = [];
    private readonly int filterDupeTimeout = 5;

    public Lumina.Excel.ExcelSheet<Aetheryte> Aetherytes = null!;
    public Lumina.Excel.SubrowExcelSheet<MapMarker> AetherytesMap = null!;

    public List<XivChatType> HiddenChatType =
    [
        XivChatType.None,
        XivChatType.CustomEmote,
        XivChatType.StandardEmote,
        XivChatType.SystemMessage,
        XivChatType.SystemError,
        XivChatType.GatheringSystemMessage,
        XivChatType.ErrorMessage,
        XivChatType.RetainerSale
    ];

    private void OnChatMessage(IHandleableChatMessage handler) {
        var hasMapLink = false;
        float coordX = 0;
        float coordY = 0;
        float scale = 100;
        MapLinkPayload maplinkPayload = null!;
        foreach (var payload in handler.Message.Payloads) {
            if (payload is MapLinkPayload mapLinkload) {
                maplinkPayload = mapLinkload;
                hasMapLink = true;
                // float fudge = 0.05f;
                scale = mapLinkload.TerritoryType.Value.Map.Value.SizeFactor;
                // coordX = ConvertRawPositionToMapCoordinate(mapLinkload.RawX, scale) - fudge;
                // coordY = ConvertRawPositionToMapCoordinate(mapLinkload.RawY, scale) - fudge;
                coordX = mapLinkload.XCoord;
                coordY = mapLinkload.YCoord;
                Svc.Log.Debug($"TerritoryId: {mapLinkload.TerritoryType.RowId} {mapLinkload.PlaceName} ({coordX} ,{coordY})");
                if (Config.DisableSameZone && maplinkPayload.TerritoryType.RowId == Svc.ClientState.TerritoryType) return;
            }
        }

        var messageText = handler.Message.TextValue;
        if (hasMapLink) {
            var newMapLinkMessage = new MapLinkMessage(
                    handler.LogKind,
                    handler.Sender.TextValue,
                    messageText,
                    coordX,
                    coordY,
                    scale,
                    maplinkPayload.TerritoryType.RowId,
                    maplinkPayload.PlaceName,
                    DateTime.Now
                );

            var filteredOut = false;
            if (handler.Sender.TextValue.ToLower() == "sonar" && !Config.IncludeSonar)
                filteredOut = true;

            var alreadyInList = MapLinkMessageList.Any(w => {
                var sameText = w.Text == newMapLinkMessage.Text;
                var timeoutMin = new TimeSpan(0, filterDupeTimeout, 0);
                if (newMapLinkMessage.RecordTime < w.RecordTime + timeoutMin) {
                    var sameX = (int)(w.X * 10) == (int)(newMapLinkMessage.X * 10);
                    var sameY = (int)(w.Y * 10) == (int)(newMapLinkMessage.Y * 10);
                    var sameTerritory = w.TerritoryId == newMapLinkMessage.TerritoryId;
                    return sameTerritory && sameX && sameY;
                }
                return sameText;
            });

            if (alreadyInList) filteredOut = true;
            if (!filteredOut && Config.FilteredChannels.IndexOf(handler.LogKind) != -1) filteredOut = true;
            if (!filteredOut) {
                if (Config.IgnorePOS && newMapLinkMessage.Text.Contains("Z:")) return;

                MapLinkMessageList.Add(newMapLinkMessage);
                TeleportToAetheryte(newMapLinkMessage);
            }
        }

        try {
            foreach (var mapLink in MapLinkMessageList)
                if (mapLink.RecordTime.Add(new TimeSpan(0, filterDupeTimeout, 0)) < DateTime.Now)
                    MapLinkMessageList.Remove(mapLink);
        }
        catch (Exception ex) { Svc.Log.Debug($"{ex}"); }
    }

    public void TeleportToAetheryte(MapLinkMessage maplinkMessage) {
        var aetheryteName = GetNearestAetheryte(maplinkMessage);
        if (aetheryteName != "") {
            Svc.Log.Debug($"Teleporting to {aetheryteName}");
            Svc.Commands.ProcessCommand($"/tp {aetheryteName}");
        }
        else {
            Svc.Log.Error($"Cannot find nearest aetheryte of {maplinkMessage.PlaceName}({maplinkMessage.X}, {maplinkMessage.Y}).");
        }
    }

    public string GetNearestAetheryte(MapLinkMessage maplinkMessage) {
        var aetheryteName = "";
        double distance = 0;
        foreach (var data in Aetherytes) {
            if (!data.IsAetheryte) continue;
            if (data.Territory.ValueNullable == null) continue;
            if (data.PlaceName.ValueNullable == null) continue;
            var scale = maplinkMessage.Scale;
            if (data.Territory.Value.RowId == maplinkMessage.TerritoryId) {
                if (!AetherytesMap.SelectMany(x => x).TryGetFirst(m => m.DataType == 3 && m.DataKey.RowId == data.RowId, out var mapMarker)) {
                    Svc.Log.Error($"Cannot find aetherytes position for {maplinkMessage.PlaceName}#{data.PlaceName.Value.Name}");
                    continue;
                }
                var AethersX = ConvertMapMarkerToMapCoordinate(mapMarker.X, scale);
                var AethersY = ConvertMapMarkerToMapCoordinate(mapMarker.Y, scale);
                Svc.Log.Debug($"Aetheryte: {data.PlaceName.Value.Name} ({AethersX} ,{AethersY})");
                var temp_distance = Math.Pow(AethersX - maplinkMessage.X, 2) + Math.Pow(AethersY - maplinkMessage.Y, 2);
                if (aetheryteName == "" || temp_distance < distance) {
                    distance = temp_distance;
                    aetheryteName = data.PlaceName.Value.Name.ToString();
                }
            }
        }
        return aetheryteName;
    }

    private static float ConvertMapMarkerToMapCoordinate(int pos, float scale) {
        var num = scale / 100f;
        var rawPosition = (int)((float)(pos - 1024.0) / num * 1000f);
        return ConvertRawPositionToMapCoordinate(rawPosition, scale);
    }

    private static float ConvertRawPositionToMapCoordinate(int pos, float scale) {
        var num = scale / 100f;
        return (float)((pos / 1000f * num + 1024.0) / 2048.0 * 41.0 / num + 1.0);
    }

    public override void Enable() {
        Svc.Framework.Update += CheckForTeleporter;
        Svc.Chat.ChatMessage += OnChatMessage;
        Aetherytes = Svc.Data.GetExcelSheet<Aetheryte>();
        AetherytesMap = Svc.Data.GetSubrowExcelSheet<MapMarker>();
        base.Enable();
    }

    private void CheckForTeleporter(IFramework framework) {
        if (Svc.ClientState.IsLoggedIn && !TeleporterIPC.IsEnabled()) Disable();
    }

    private int debugTerritory;
    private float debugX = 20f, debugY = 20f;
    private string? debugNearest;

    public override void DrawDebug() {
        DebugTools.Check("Teleporter available", TeleporterIPC.IsEnabled(), "without it the feature turns itself off");

        DebugTools.Group("Links seen recently (the same one again within 5 minutes is ignored)");
        if (MapLinkMessageList.Count == 0) DebugTools.Hint("None.");
        else {
            using var table = DebugTools.Table("###links", MapLinkMessageList.Count, "When", "From", "Channel", "Place", "X", "Y");
            if (table)
                foreach (var m in MapLinkMessageList)
                    DebugTools.Row(m.RecordTime, m.Sender, m.ChatType, m.PlaceName, m.X, m.Y);
        }
        if (DebugTools.Button("Forget them", MapLinkMessageList.Count > 0)) MapLinkMessageList.Clear();

        DebugTools.Group("Find the nearest aetheryte");
        if (debugTerritory == 0) debugTerritory = (int)Svc.ClientState.TerritoryType;
        DebugTools.InputInt("Territory", ref debugTerritory);
        var place = Svc.Data.GetExcelSheet<TerritoryType>().TryGetRow((uint)debugTerritory, out var territory) ? territory.PlaceName.ValueNullable?.Name.ExtractText() ?? "" : "";
        DebugTools.Value("Zone", place.Length > 0 ? place : "(unknown territory)");
        DebugTools.InputFloat("X", ref debugX);
        DebugTools.InputFloat("Y", ref debugY);
        var scale = place.Length > 0 ? territory.Map.Value.SizeFactor : 100;
        var message = new MapLinkMessage(XivChatType.Debug, "Debug", "Debug", debugX, debugY, scale, (uint)debugTerritory, place, DateTime.Now);
        if (DebugTools.Button("Find it", place.Length > 0)) {
            // Only loaded while the feature is on
            Aetherytes ??= Svc.Data.GetExcelSheet<Aetheryte>();
            AetherytesMap ??= Svc.Data.GetSubrowExcelSheet<MapMarker>();
            debugNearest = GetNearestAetheryte(message);
        }
        DebugTools.SameLine();
        if (DebugTools.Button("Teleport there", place.Length > 0 && TeleporterIPC.IsEnabled())) {
            Aetherytes ??= Svc.Data.GetExcelSheet<Aetheryte>();
            AetherytesMap ??= Svc.Data.GetSubrowExcelSheet<MapMarker>();
            TeleportToAetheryte(message);
        }
        if (debugNearest != null) DebugTools.Value("Nearest aetheryte", debugNearest.Length > 0 ? debugNearest : "(none found)");
    }

    public override void Disable() {
        Svc.Framework.Update -= CheckForTeleporter;
        Svc.Chat.ChatMessage -= OnChatMessage;
        base.Disable();
    }

    protected override DrawConfigDelegate DrawConfigTree => (ref bool hasChanged) => {
        if (ImGui.Checkbox(Strings.IncludeSonarLinks, ref Config.IncludeSonar)) hasChanged = true;
        if (ImGui.Checkbox(Strings.IgnorePosFlags, ref Config.IgnorePOS)) hasChanged = true;

        if (ImGui.CollapsingHeader(Strings.ChannelFiltersWhitelist)) {
            ImGui.Indent();
            foreach (XivChatType chatType in Enum.GetValues(typeof(XivChatType))) {
                if (HiddenChatType.IndexOf(chatType) != -1) continue;

                var chatTypeName = Enum.GetName(typeof(XivChatType), chatType);
                var checkboxClicked = Config.FilteredChannels.IndexOf(chatType) == -1;

                if (ImGui.Checkbox(chatTypeName + "##filter", ref checkboxClicked)) {
                    hasChanged = true;
                    Config.FilteredChannels = [.. Config.FilteredChannels.Distinct()];

                    if (checkboxClicked) {
                        if (Config.FilteredChannels.IndexOf(chatType) != -1)
                            Config.FilteredChannels.Remove(chatType);
                    }
                    else if (Config.FilteredChannels.IndexOf(chatType) == -1) {
                        Config.FilteredChannels.Add(chatType);
                    }

                    Config.FilteredChannels = [.. Config.FilteredChannels.Distinct()];
                    Config.FilteredChannels.Sort();
                }
            }
            ImGui.Unindent();
        }
    };
}
