using Dalamud.Bindings.ImGui;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using ECommons;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using System;
using System.Collections.Generic;
using System.Linq;
using static ECommons.ExcelServices.TerritoryIntendedUseEnum;
using Dalamud.Game.ClientState.Conditions;
using Strings = PandorasBox.Resources.Features.Chat.ChatStrings;

namespace PandorasBox.Features.ChatFeature;

internal class AutoOpenCoords : Feature<AutoOpenCoords.Configs> {
    public override string Name => Strings.AutoOpenCoords_Name;
    public override string Description => Strings.AutoOpenCoords_Description;
    public override FeatureType FeatureType => FeatureType.ChatFeature;
    public override bool UseAutoConfig => false;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.IncludeSonarLinks))]
        public bool IncludeSonar = false;

        [FeatureConfigOption(nameof(Strings.AutoOpenCoords_SetFlagWithoutOpeningTheMap))]
        public bool DontOpenMap = false;

        [FeatureConfigOption(nameof(Strings.AutoOpenCoords_DisableWhileInCombat))]
        public bool DisableInCombat = false;

        [FeatureConfigOption(nameof(Strings.IgnorePosFlags))]
        public bool IgnorePOS = false;

        public List<XivChatType> FilteredChannels = [];
    }

    public List<MapLinkMessage> MapLinkMessageList = [];
    // A repeat of the same flag inside this window is ignored. Kept short because hunt marks share
    // spawn points, so the next instance or train can legitimately post the same coordinates.
    private static readonly TimeSpan FilterDupeTimeout = TimeSpan.FromSeconds(30);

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

            MapLinkMessageList.RemoveAll(w => w.RecordTime + FilterDupeTimeout < newMapLinkMessage.RecordTime);

            var alreadyInList = MapLinkMessageList.Any(w => {
                var sameX = (int)(w.X * 10) == (int)(newMapLinkMessage.X * 10);
                var sameY = (int)(w.Y * 10) == (int)(newMapLinkMessage.Y * 10);
                return w.TerritoryId == newMapLinkMessage.TerritoryId && sameX && sameY;
            });

            if (alreadyInList) filteredOut = true;
            if (!filteredOut && Config.FilteredChannels.IndexOf(handler.LogKind) != -1) filteredOut = true;
            if (!filteredOut) {
                if (Config.IgnorePOS && newMapLinkMessage.Text.Contains("Z:")) return;

                // Only remember flags that were actually placed, so one skipped in combat or in a duty
                // isn't then treated as a duplicate when it is posted again.
                if (PlaceMapMarker(newMapLinkMessage))
                    MapLinkMessageList.Add(newMapLinkMessage);
            }
        }
    }

    public unsafe bool PlaceMapMarker(MapLinkMessage maplinkMessage) {
        if (Config.DisableInCombat && Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat])
            return false;

        if (Player.TerritoryIntendedUseEnum is not (City_Area or Open_World or Inn or Starting_Area or Housing_Instances or Residential_Area or Chocobo_Square or Gold_Saucer or Diadem or Barracks)) {
            Svc.Log.Debug($"Not in a city area, skipping map marker placement.");
            return false;
        }
        Svc.Log.Debug($"Viewing {maplinkMessage.Text}");
        var map = Svc.Data.GetExcelSheet<TerritoryType>().GetRow(maplinkMessage.TerritoryId).Map;
        var agentMap = AgentMap.Instance();

        if (Config.DontOpenMap) {
            agentMap->SetFlagMapMarker(maplinkMessage.TerritoryId, map.RowId, maplinkMessage.X, maplinkMessage.Y);
            return true;
        }

        var maplink = new MapLinkPayload(maplinkMessage.TerritoryId, map.RowId, maplinkMessage.X, maplinkMessage.Y);
        Svc.GameGui.OpenMapWithMapLink(maplink);
        return true;
    }

    public override void Enable() {
        Svc.Chat.ChatMessage += OnChatMessage;
        base.Enable();
    }

    private int debugTerritory;
    private float debugX = 20f, debugY = 20f;

    public override void DrawDebug() {
        var use = Player.TerritoryIntendedUseEnum;
        DebugTools.Check("This zone allows placing flags", use is City_Area or Open_World or Inn or Starting_Area or Housing_Instances or Residential_Area or Chocobo_Square or Gold_Saucer or Diadem or Barracks, use.ToString());
        DebugTools.Check("Combat allows it", !(Config.DisableInCombat && Svc.Condition[ConditionFlag.InCombat]));

        DebugTools.Group("Flags placed recently (the same flag again within 30s is ignored)");
        if (MapLinkMessageList.Count == 0) DebugTools.Hint("None.");
        else {
            using var table = DebugTools.Table("###links", MapLinkMessageList.Count, "When", "From", "Channel", "Place", "X", "Y");
            if (table)
                foreach (var m in MapLinkMessageList)
                    DebugTools.Row(m.RecordTime, m.Sender, m.ChatType, m.PlaceName, m.X, m.Y);
        }
        if (DebugTools.Button("Forget them", MapLinkMessageList.Count > 0)) MapLinkMessageList.Clear();

        DebugTools.Group("Place a test flag");
        if (debugTerritory == 0) debugTerritory = (int)Svc.ClientState.TerritoryType;
        DebugTools.InputInt("Territory", ref debugTerritory);
        var place = Svc.Data.GetExcelSheet<TerritoryType>().TryGetRow((uint)debugTerritory, out var territory) ? territory.PlaceName.ValueNullable?.Name.ExtractText() ?? "" : "";
        DebugTools.Value("Zone", place.Length > 0 ? place : "(unknown territory)");
        DebugTools.InputFloat("X", ref debugX);
        DebugTools.InputFloat("Y", ref debugY);
        if (DebugTools.Button("Place it, as a chat link would", place.Length > 0)) {
            var placed = PlaceMapMarker(new MapLinkMessage(XivChatType.Debug, "Debug", "Debug", debugX, debugY, 100, (uint)debugTerritory, place, DateTime.Now));
            Svc.Log.Debug($"[{Name}] Test flag {(placed ? "placed" : "skipped by the checks above")}");
        }
    }

    public override void Disable() {
        Svc.Chat.ChatMessage -= OnChatMessage;
        MapLinkMessageList.Clear();
        base.Disable();
    }

    protected override DrawConfigDelegate DrawConfigTree => (ref bool hasChanged) => {
        hasChanged |= ImGui.Checkbox(Strings.IncludeSonarLinks, ref Config.IncludeSonar);
        hasChanged |= ImGui.Checkbox(Strings.IgnorePosFlags, ref Config.IgnorePOS);
        hasChanged |= ImGui.Checkbox(Strings.AutoOpenCoords_SetFlagWithoutOpeningTheMap, ref Config.DontOpenMap);
        hasChanged |= ImGui.Checkbox(Strings.AutoOpenCoords_DisableWhileInCombat, ref Config.DisableInCombat);

        if (ImGui.CollapsingHeader(Strings.ChannelFiltersWhitelist)) {
            ImGui.Indent();
            foreach (XivChatType chatType in Enum.GetValues<XivChatType>()) {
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

public class MapLinkMessage(XivChatType chatType, string sender, string text, float x, float y, float scale, uint territoryId, string placeName, DateTime recordTime) {
    public static MapLinkMessage Empty => new(0, string.Empty, string.Empty, 0, 0, 100, 0, string.Empty, DateTime.Now);

    public XivChatType ChatType = chatType;
    public string Sender = sender;
    public string Text = text;
    public float X = x;
    public float Y = y;
    public float Scale = scale;
    public uint TerritoryId = territoryId;
    public string PlaceName = placeName;
    public DateTime RecordTime = recordTime;
}
