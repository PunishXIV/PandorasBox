using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using ECommons;
using ECommons.DalamudServices;
using PandorasBox.Helpers;
using PandorasBox.Features;
using PandorasBox.FeaturesSetup;
using PandorasBox.IPC;
using PandorasBox.Resources;
using PandorasBox.UI;
using KamiToolKit;
using PunishLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Strings = PandorasBox.Resources.General.GeneralStrings;

namespace PandorasBox;

public class PandorasBox : IDalamudPlugin {
    public string Name => "Pandora's Box";
    private const string CommandName = "/pandora";
    internal WindowSystem Ws;
    internal MainWindow MainWindow;
    private bool kamiToolKitReady;

    public static PandorasBox P { get; private set; } = null!;
    public static Configuration Config { get; private set; } = null!;

    public List<FeatureProvider> FeatureProviders = [];
    private readonly FeatureProvider provider;
    public IEnumerable<BaseFeature> Features => FeatureProviders.Where(x => !x.Disposed).SelectMany(x => x.Features).OrderBy(x => x.Name);
    public PandorasBox(IDalamudPluginInterface pluginInterface, IFramework framework) {
        P = this;
        Ws = new();
        MainWindow = new();
        provider = new FeatureProvider(Assembly.GetExecutingAssembly());
        _ = LoadAsync(pluginInterface, framework);
    }

    private async Task LoadAsync(IDalamudPluginInterface pluginInterface, IFramework framework) {
        try {
            await framework.RunOnFrameworkThread(() => ECommonsMain.Init(pluginInterface, P, ECommons.Module.All));

            // Native UI nodes need KamiToolKit ready before any feature is enabled.
            await KamiToolKitLibrary.InitializeAsync(pluginInterface, Name);
            kamiToolKitReady = true;

            await framework.RunOnFrameworkThread(Initialize);
        }
        catch (Exception ex) {
            Svc.Log.Error(ex, "Pandora's Box failed to load");
        }
    }

    private void Initialize() {
        Config = Svc.PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Config.Initialize(Svc.PluginInterface);
        Localization.Init(OnLanguageChanged);
        PunishLibMain.Init(Svc.PluginInterface, "Pandora's Box", new AboutPlugin() { Sponsor = "https://ko-fi.com/taurenkey" });

        UI.Fonts.Init();
        Ws.AddWindow(MainWindow);

        AddMenuCommand();

        Svc.PluginInterface.UiBuilder.Draw += DrawWindows;
        Svc.PluginInterface.UiBuilder.OpenConfigUi += DrawConfigUI;
        PandoraIPC.Init();
        Events.Init();
        provider.LoadFeatures();
        FeatureProviders.Add(provider);
        NewFeatures.Init(Features);
    }

    private void AddMenuCommand() {
        _ = Svc.Commands.AddHandler(CommandName, new CommandInfo(OnCommand) {
            HelpMessage = Strings.PandorasBox_MenuCommandHelp,
            ShowInHelp = true
        });
    }

    private void DrawWindows() {
        using (UI.Fonts.Body.Push())
            Ws.Draw();
    }

    // Command help and the buttons added to game windows keep the text they were made with.
    private void OnLanguageChanged() {
        Svc.Commands.RemoveHandler(CommandName);
        AddMenuCommand();
        UI.Fonts.Rebuild();
        provider.RestartFeatures();
    }

    public void Dispose() {
        Localization.Dispose();
        Svc.Commands.RemoveHandler(CommandName);
        // Turning a feature off keeps its hooks, so every feature is disposed, not only those still on.
        foreach (var f in Features.Where(x => x is not null)) {
            if (f.Enabled) f.Disable();
            f.Dispose();
        }

        provider.UnloadFeatures();

        Svc.PluginInterface.UiBuilder.Draw -= DrawWindows;
        Svc.PluginInterface.UiBuilder.OpenConfigUi -= DrawConfigUI;
        Ws.RemoveAllWindows();
        UI.AccentLogo.Dispose();
        UI.Fonts.Dispose();
        ECommonsMain.Dispose();
        PunishLibMain.Dispose();
        FeatureProviders.Clear();
        PandoraIPC.Dispose();
        Events.Disable();

        // Last, so every feature has already removed its own nodes.
        if (kamiToolKitReady)
            KamiToolKitLibrary.Dispose();
    }

    private void OnCommand(string command, string args) {
        MainWindow.IsOpen = !MainWindow.IsOpen;
    }

    public void DrawConfigUI() {
        MainWindow.IsOpen = !MainWindow.IsOpen;
    }
}

