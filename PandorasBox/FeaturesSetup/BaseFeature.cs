using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Hooking;
using Dalamud.Interface.Components;
using Dalamud.Plugin;
using Dalamud.Utility;
using ECommons;
using ECommons.Automation.NeoTaskManager;
using ECommons.DalamudServices;
using ECommons.GameHelpers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Newtonsoft.Json;
using PandorasBox.FeaturesSetup;
using PandorasBox.Helpers;
using PandorasBox.IPC;
using PandorasBox.Resources;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Resources;
using Strings = PandorasBox.Resources.General.GeneralStrings;

namespace PandorasBox.Features;

public abstract class BaseFeature {
    protected Configuration? config;
    protected TaskManager TaskManager = null!;
    public FeatureProvider Provider { get; private set; } = null!;

    public virtual bool Enabled { get; protected set; }

    public virtual bool FeatureDisabled { get; protected set; } //This is to disable features that don't work

    public virtual string DisabledReason { get; set; } = "";

    public abstract string Name { get; }

    private ResourceManager? localizedText;
    private ResourceManager LocalizedText => localizedText ??= Localization.StringsWith(NameKey);

    private string NameKey => $"{GetType().Name}_Name";

    /// <summary>The name other plugins use over IPC, the same in every language.</summary>
    public string EnglishName => LocalizedText.GetString(NameKey, CultureInfo.InvariantCulture)!;

    /// <summary>The label shown for one of the feature's settings.</summary>
    internal string OptionName(FeatureConfigOptionAttribute option) => LocalizedText.GetString(option.NameKey, Localization.Culture) ?? option.NameKey;

    public virtual string Key => GetType().Name;

    public abstract string Description { get; }

    public static readonly SeString PandoraPayload = new SeString(new UIForegroundPayload(32)).Append($"{SeIconChar.BoxedLetterP.ToIconString()}{SeIconChar.BoxedLetterA.ToIconString()}{SeIconChar.BoxedLetterN.ToIconString()}{SeIconChar.BoxedLetterD.ToIconString()}{SeIconChar.BoxedLetterO.ToIconString()}{SeIconChar.BoxedLetterR.ToIconString()}{SeIconChar.BoxedLetterA.ToIconString()} ").Append(new UIForegroundPayload(0));
    public virtual bool Ready { get; protected set; }

    public abstract FeatureType FeatureType { get; }

    protected Stopwatch AFKTimer { get; private set; } = new Stopwatch();
    protected bool UseAFKTimer { get; set; } = false;

    protected bool IsAFK(int minutes = 5) => UseAFKTimer && AFKTimer.Elapsed.TotalMinutes >= minutes;

    public void InterfaceSetup(PandorasBox plugin, IDalamudPluginInterface pluginInterface, Configuration config, FeatureProvider fp) {
        this.config = config;
        Provider = fp;
        TaskManager = new(new() { TimeoutSilently = true, ShowDebug = !UseAFKTimer });
    }

    public virtual void Setup() {
        Ready = true;
    }

    public virtual unsafe void Enable() {
        Svc.Log.Debug($"Enabling {EnglishName} / {GetType().Name}");
        Enabled = true;
        if (GetType().GetMethod(nameof(UseActionDetour))!.DeclaringType != typeof(BaseFeature)) {
            UseActionHook ??= GameHooks.FromAddress<ActionManager.Delegates.UseAction>((nint)ActionManager.MemberFunctionPointers.UseAction, UseActionDetour);
            UseActionHook.Enable();
        }
        if (GetType().GetMethod(nameof(SendActionDetour))!.DeclaringType != typeof(BaseFeature)) {
            SendActionHook ??= GameHooks.FromSignature<SendActionDelegate>(SendActionSig, SendActionDetour);
            SendActionHook.Enable();
        }
        if (UseAFKTimer)
            Svc.Framework.Update += UpdateTimer;
    }

    public virtual void Disable() {
        TaskManager!.Abort();
        Enabled = false;
        UseActionHook?.Disable();
        SendActionHook?.Disable();
        Svc.Framework.Update -= UpdateTimer;
    }

    private void UpdateTimer(IFramework framework) {
        // Measures how long the player has been idle: any movement or combat resets it.
        if (Player.Available && Player.IsMoving || Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat])
            AFKTimer.Restart();
        else if (!AFKTimer.IsRunning)
            AFKTimer.Start();
    }

    public virtual void Dispose() {
        UseActionHook?.Dispose();
        UseActionHook = null;
        SendActionHook?.Dispose();
        SendActionHook = null;
        Ready = false;
    }

    protected T? LoadConfig<T>() where T : FeatureConfig? => LoadConfig<T>(Key);

    protected T? LoadConfig<T>(string key) where T : FeatureConfig? {
        try {
            var configDirectory = Svc.PluginInterface.GetPluginConfigDirectory();
            var configFile = Path.Combine(configDirectory, key + ".json");
            if (!File.Exists(configFile)) return default;
            var jsonString = File.ReadAllText(configFile);
            return JsonConvert.DeserializeObject<T>(jsonString);
        }
        catch (Exception ex) {
            Svc.Log.Error(ex, $"Failed to load config for feature {EnglishName}");
            return default;
        }
    }

    protected void SaveConfig<T>(T config) where T : FeatureConfig? => SaveConfig(config, Key);

    protected void SaveConfig<T>(T config, string key) where T : FeatureConfig? {
        try {
            var configDirectory = Svc.PluginInterface.GetPluginConfigDirectory();
            var configFile = Path.Combine(configDirectory, key + ".json");
            var jsonString = config is null ? "null" : PandoraIPC.SerializeWithoutIpcChanges(config);

            File.WriteAllText(configFile, jsonString);
        }
        catch (Exception ex) {
            Svc.Log.Error(ex, $"Feature failed to write config {EnglishName}");
        }
    }

    private void DrawAutoConfig() {
        var configChanged = false;
        try {
            // ReSharper disable once PossibleNullReferenceException
            var configObj = GetType().GetProperties().FirstOrDefault(p => p.PropertyType.IsSubclassOf(typeof(FeatureConfig)))?.GetValue(this);

            var fields = configObj?.GetType().GetFields()
                .Where(f => f.GetCustomAttribute(typeof(FeatureConfigOptionAttribute)) != null)
                .Select(f => (f, f.GetCustomAttribute(typeof(FeatureConfigOptionAttribute)) as FeatureConfigOptionAttribute))
                .OrderBy(a => a.Item2?.Priority).ThenBy(a => a.Item2 is { } option ? OptionName(option) : null);

            if (fields is null) return;

            var configOptionIndex = 0;
            foreach (var (f, attr) in fields) {
                if (attr is null) continue;
                if (attr.Disabled)
                    ImGui.BeginDisabled();

                if (attr.ConditionalDisplay) {
                    var conditionalMethod = configObj?.GetType().GetMethod($"ShouldShow{f.Name}", BindingFlags.Public | BindingFlags.Instance);
                    if (conditionalMethod != null) {
                        var shouldShow = (bool)(conditionalMethod.Invoke(configObj, []) ?? true);
                        if (!shouldShow) continue;
                    }
                }

                if (attr.SameLine) ImGui.SameLine();

                if (attr.Editor != null) {
                    var v = f.GetValue(configObj);
                    var arr = new[] { $"{OptionName(attr)}##{f.Name}_{GetType().Name}_{configOptionIndex++}", v };
                    var o = (bool)attr.Editor.Invoke(null, arr)!;
                    if (o) {
                        configChanged = true;
                        f.SetValue(configObj, arr[1]);
                    }
                }
                else if (f.FieldType == typeof(bool)) {
                    var v = (bool)f.GetValue(configObj)!;
                    if (ImGui.Checkbox($"{OptionName(attr)}##{f.Name}_{GetType().Name}_{configOptionIndex++}", ref v)) {
                        configChanged = true;
                        f.SetValue(configObj, v);
                    }
                }
                else if (f.FieldType == typeof(int)) {
                    var v = (int)f.GetValue(configObj)!;
                    ImGui.SetNextItemWidth(attr.EditorSize == -1 ? -1 : attr.EditorSize * ImGui.GetIO().FontGlobalScale);
                    var e = attr.IntType switch {
                        FeatureConfigOptionAttribute.NumberEditType.Slider => ImGui.SliderInt($"{OptionName(attr)}##{f.Name}_{GetType().Name}_{configOptionIndex++}", ref v, attr.IntMin, attr.IntMax),
                        FeatureConfigOptionAttribute.NumberEditType.Drag => ImGui.DragInt($"{OptionName(attr)}##{f.Name}_{GetType().Name}_{configOptionIndex++}", ref v, 1f, attr.IntMin, attr.IntMax),
                        _ => false
                    };

                    if (v % attr.IntIncrements != 0) {
                        v = v.RoundOff(attr.IntIncrements);
                        if (v < attr.IntMin) v = attr.IntMin;
                        if (v > attr.IntMax) v = attr.IntMax;
                    }

                    if (attr.EnforcedLimit && v < attr.IntMin) {
                        v = attr.IntMin;
                        e = true;
                    }

                    if (attr.EnforcedLimit && v > attr.IntMax) {
                        v = attr.IntMax;
                        e = true;
                    }

                    if (e) {
                        f.SetValue(configObj, v);
                        configChanged = true;
                    }
                }
                else if (f.FieldType == typeof(float)) {
                    var v = (float)f.GetValue(configObj)!;
                    ImGui.SetNextItemWidth(attr.EditorSize == -1 ? -1 : attr.EditorSize * ImGui.GetIO().FontGlobalScale);
                    var e = attr.IntType switch {
                        FeatureConfigOptionAttribute.NumberEditType.Slider => ImGui.SliderFloat($"{OptionName(attr)}##{f.Name}_{GetType().Name}_{configOptionIndex++}", ref v, attr.FloatMin, attr.FloatMax, attr.Format),
                        FeatureConfigOptionAttribute.NumberEditType.Drag => ImGui.DragFloat($"{OptionName(attr)}##{f.Name}_{GetType().Name}_{configOptionIndex++}", ref v, 1f, attr.FloatMin, attr.FloatMax, attr.Format),
                        _ => false
                    };

                    if (v % attr.FloatIncrements != 0) {
                        v = v.RoundOff(attr.FloatIncrements);
                        if (v < attr.FloatMin) v = attr.FloatMin;
                        if (v > attr.FloatMax) v = attr.FloatMax;
                    }

                    if (attr.EnforcedLimit && v < attr.FloatMin) {
                        v = attr.FloatMin;
                        e = true;
                    }

                    if (attr.EnforcedLimit && v > attr.FloatMax) {
                        v = attr.FloatMax;
                        e = true;
                    }

                    if (e) {
                        f.SetValue(configObj, v);
                        configChanged = true;
                    }
                }
                else {
                    ImGui.Text($"Invalid Auto Field Type: {f.Name}");
                }

                if (attr.Disabled) {
                    ImGui.EndDisabled();
                    ImGuiComponents.HelpMarker(Strings.BaseFeature_CurrentlyDisabled);
                }
            }

            if (configChanged) {
                SaveConfig((FeatureConfig)configObj!);
            }
        }
        catch (Exception ex) {
            ImGui.Text($"Error with AutoConfig: {ex.Message}");
            ImGui.TextWrapped($"{ex.StackTrace}");
        }
    }

    public virtual bool UseAutoConfig => false;

    public string LocalizedName => Name;

    /// <summary>Whether the feature has settings to show when enabled.</summary>
    public bool HasConfigUI => UseAutoConfig || DrawConfigTree != null;

    /// <summary>Draws just the feature's settings (no tree node) and saves them when changed.</summary>
    public void DrawConfigBody() {
        var hasChanged = false;
        if (UseAutoConfig)
            DrawAutoConfig();
        else
            DrawConfigTree?.Invoke(ref hasChanged);

        if (hasChanged && Enabled) ConfigChanged();
    }

    protected delegate void DrawConfigDelegate(ref bool hasChanged);
    protected virtual DrawConfigDelegate? DrawConfigTree => null;

    protected virtual void ConfigChanged() {
        if (this is null) return;

        var config = GetType().GetProperties().FirstOrDefault(p => p.PropertyType.IsSubclassOf(typeof(FeatureConfig)));

        if (config != null) {
            var configObj = config.GetValue(this);
            if (configObj != null)
                SaveConfig((FeatureConfig)configObj);
        }
    }

    protected void Log(string msg) => Svc.Log.Debug($"[{EnglishName}] {msg}");

    public unsafe bool IsRpWalking() {
        return Control.Instance()->IsWalking;
    }

    internal static unsafe int GetInventoryFreeSlotCount() {
        var types = new InventoryType[] { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 };
        var c = InventoryManager.Instance();
        var slots = 0;
        foreach (var x in types) {
            var inv = c->GetInventoryContainer(x);
            for (var i = 0; i < inv->Size; i++) {
                if (inv->Items[i].ItemId == 0) {
                    slots++;
                }
            }
        }
        return slots;
    }

    internal static unsafe bool IsTargetLocked => *(byte*)((nint)TargetSystem.Instance() + 309) == 1;
    internal static bool IsInventoryFree() {
        return GetInventoryFreeSlotCount() >= 1;
    }

    public unsafe bool IsMoving() => Player.IsMoving;

    public void PrintModuleMessage(string msg) {
        var message = new XivChatEntry {
            Message = new SeStringBuilder()
            .AddUiForeground($"[{P.Name}] ", 45)
            .AddUiForeground($"[{Name}] ", 62)
            .AddText(msg)
            .Build()
        };

        Svc.Chat.Print(message);
    }

    public void PrintModuleMessage(SeString msg) {
        var message = new XivChatEntry {
            Message = new SeStringBuilder()
            .AddUiForeground($"[{P.Name}] ", 45)
            .AddUiForeground($"[{Name}] ", 62)
            .Append(msg)
            .Build()
        };

        Svc.Chat.Print(message);
    }

    private const int UnitListCount = 18;
    public unsafe AtkUnitBase* GetAddonByID(uint id) {
        var unitManagers = &AtkStage.Instance()->RaptureAtkUnitManager->AtkUnitManager.DepthLayerOneList;
        for (var i = 0; i < UnitListCount; i++) {
            var unitManager = &unitManagers[i];
            foreach (var j in Enumerable.Range(0, Math.Min(unitManager->Count, unitManager->Entries.Length))) {
                var unitBase = unitManager->Entries[j].Value;
                if (unitBase != null && unitBase->Id == id) {
                    return unitBase;
                }
            }
        }

        return null;
    }

    public unsafe bool IsActionUnlocked(uint id) {
        var unlockLink = Svc.Data.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRow(id).UnlockLink.RowId;
        return unlockLink == 0 || UIState.Instance()->IsUnlockLinkUnlockedOrQuestCompleted(unlockLink);
    }

    internal static unsafe AtkUnitBase* GetSpecificYesno(Predicate<string> compare) {
        try {
            if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("SelectYesno", out var addon)) return null;
            if (GenericHelpers.IsAddonReady(addon)) {
                var textNode = addon->UldManager.NodeList[15]->GetAsAtkTextNode();
                var text = textNode->NodeText.ExtractText();
                if (compare(text)) {
                    Svc.Log.Verbose($"SelectYesno {text} addon by predicate");
                    return addon;
                }
            }
        }
        catch (Exception e) {
            Svc.Log.Error("", e);
            return null;
        }
        return null;
    }

    internal static unsafe AtkUnitBase* GetSpecificYesno(params string[] s) {
        try {
            if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("SelectYesno", out var addon)) return null;
            if (GenericHelpers.IsAddonReady(addon)) {
                var textNode = addon->UldManager.NodeList[15]->GetAsAtkTextNode();
                var text = textNode->NodeText.ExtractText().Replace(" ", "");
                if (text.EqualsAny(s.Select(x => x.Replace(" ", "")))) {
                    Svc.Log.Verbose($"SelectYesno {s.Print()} addon");
                    return addon;
                }
            }
        }
        catch (Exception e) {
            Svc.Log.Error("", e);
            return null;
        }
        return null;
    }

    public unsafe bool IsInDuty() => GameMain.Instance()->CurrentContentFinderConditionId > 0;

    // Goes by the zone itself; MJIManager's IsPlayerInSanctuary flag has not been reliable for this.
    public bool InIslandSanctuary() => Svc.ClientState.TerritoryType == 1055;

    public unsafe bool ZoneHasFlight() {
        if (Svc.Objects.LocalPlayer is null) return false;
        var territory = Svc.Data.Excel.GetSheet<TerritoryType>()?.GetRow(Svc.ClientState.TerritoryType);
        return territory?.TerritoryIntendedUse.RowId is 1 or 47 or 49;
    }

    public unsafe bool UseAction(uint id) {
        var am = ActionManager.Instance();
        return am->GetActionStatus(ActionType.Action, id) == 0 && am->UseAction(ActionType.Action, id);
    }

    #region Shared game state
    // Features read these instead of reaching into the game directly, so a change to how the game or
    // its libraries expose them only has to be fixed here.

    /// <summary>The player's own character, or null when not logged in.</summary>
    protected internal static IPlayerCharacter? LocalPlayer => Svc.Objects.LocalPlayer;

    /// <summary>The duty finder id of the duty the player is in, or 0 outside of one.</summary>
    protected internal static unsafe uint CurrentDutyId => GameMain.Instance()->CurrentContentFinderConditionId;

    /// <summary>Whether the player is in a sanctuary (a city or settlement where combat actions are restricted).</summary>
    protected internal static unsafe bool InSanctuary => TerritoryInfo.Instance()->InSanctuary;

    /// <summary>The game's answer to "can this be used right now?". 0 means yes; anything else is the reason it can't.</summary>
    protected internal static unsafe uint GetActionStatus(ActionType actionType, uint actionId, ulong targetId = 0xE000_0000, bool checkRecastActive = true, bool checkCastingActive = true)
        => ActionManager.Instance()->GetActionStatus(actionType, actionId, targetId, checkRecastActive, checkCastingActive);

    /// <summary>Asks the game to use an action, item or similar, exactly as pressing it would.</summary>
    protected internal static unsafe bool UseAction(ActionType actionType, uint actionId, ulong targetId = 0xE000_0000, uint extraParam = 0, ActionManager.UseActionMode mode = ActionManager.UseActionMode.None, uint comboRouteId = 0, bool* outOptAreaTargeted = null)
        => ActionManager.Instance()->UseAction(actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);

    #endregion

    public delegate void SendActionDelegate(ulong targetObjectId, byte actionType, uint actionId, ushort sequence, long a5, long a6, long a7, long a8, long a9);
    private const string SendActionSig = "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 ?? ?? ?? ?? 48 8B E9 41 0F B7 D9";
    public Hook<SendActionDelegate>? SendActionHook { get; protected set; }

    public virtual void SendActionDetour(ulong targetObjectId, byte actionType, uint actionId, ushort sequence, long a5, long a6, long a7, long a8, long a9)
        => SendActionHook?.Original(targetObjectId, actionType, actionId, sequence, a5, a6, a7, a8, a9);

    public Hook<ActionManager.Delegates.UseAction>? UseActionHook { get; protected set; }

    public virtual unsafe bool UseActionDetour(ActionManager* actionManager, ActionType actionType, uint actionId, ulong targetId, uint extraParam, ActionManager.UseActionMode mode, uint comboRouteId, bool* outOptAreaTargeted)
        => UseActionHook!.Original(actionManager, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);

    public unsafe Hook<T> HookFromVTable<T>(void* vtblAddress, int vfIndex, T detour) where T : Delegate => HookFromVTable((nint)vtblAddress, vfIndex, detour);
    public unsafe Hook<T> HookFromVTable<T>(nint vtblAddress, int vfIndex, T detour) where T : Delegate => GameHooks.FromAddress(*(nint*)(vtblAddress + vfIndex * 0x08), detour);

    #region Debug page
    // The Debug page (UI/DebugTab.cs) already shows every feature's state, task queue, hooks and settings.
    // A feature overrides DrawDebug for what only it knows: the checks it makes before acting, what it
    // is tracking, and buttons that run its steps by hand. Draw with the helpers in UI/DebugTools.cs.

    /// <summary>Draws this feature's own tools on the Debug page. Runs whether or not the feature is enabled.</summary>
    public virtual void DrawDebug() { }

    /// <summary>Whether the feature draws tools of its own on the Debug page.</summary>
    public bool HasDebugTools => GetType().GetMethod(nameof(DrawDebug))!.DeclaringType != typeof(BaseFeature);

    internal TaskManager DebugTaskManager => TaskManager;
    internal bool DebugUsesAfkTimer => UseAFKTimer;
    internal TimeSpan DebugAfkElapsed => AFKTimer.Elapsed;

    /// <summary>The feature's settings object, or null for a feature without settings.</summary>
    internal FeatureConfig? DebugConfig =>
        GetType().GetProperties().FirstOrDefault(p => p.PropertyType.IsSubclassOf(typeof(FeatureConfig)))?.GetValue(this) as FeatureConfig;

    /// <summary>Writes the settings to disk, as changing them in the settings UI would.</summary>
    internal void DebugSaveConfig() => ConfigChanged();

    /// <summary>Throws away the settings in memory and reads them from disk again. False if there is nothing to reload.</summary>
    internal virtual bool DebugReloadConfig() => false;

    /// <summary>Puts the settings back to their defaults (in memory only until saved). False if there is nothing to reset.</summary>
    internal virtual bool DebugResetConfig() => false;

    /// <summary>The settings file this feature reads and writes.</summary>
    internal string DebugConfigPath => Path.Combine(Svc.PluginInterface.GetPluginConfigDirectory(), Key + ".json");
    #endregion
}
