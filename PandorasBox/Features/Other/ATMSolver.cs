using ECommons.Automation;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PandorasBox.FeaturesSetup;
using System;
using static ECommons.GenericHelpers;

namespace PandorasBox.Features.Other;

internal class ATMSolver : Feature {
    public override string Name { get; } = "Auto Active Time Maneuver";
    public override string Description { get; } = "Automatically hits a button or mashes for you when the ATM is on screen.";

    public override FeatureType FeatureType => FeatureType.Other;
    private long Throttler { get; set; } = Environment.TickCount64;
    private readonly Random random = new();
    public override void Enable() {
        Svc.Framework.Update += RunFeature;
        base.Enable();
    }

    bool hasDirectChat = false;

    private unsafe void RunFeature(IFramework framework) {
        var addon2 = (AtkUnitBase*)Svc.GameGui.GetAddonByName("QTE", 2).Address; //This is currently only used in certain events like the FF16 crossover, do not remove.
        if (TryGetAddonByName<AtkUnitBase>("QTE", out var addon) && addon->IsVisible || addon2 != null && addon2->IsVisible) {
            DisableDirectChatIfNeeded();

            if (Environment.TickCount64 >= Throttler) {
                if (ChatLogIsFocused())
                    WindowsKeypress.SendKeypress(ECommons.Interop.LimitedKeys.Escape);

                WindowsKeypress.SendKeypress(ECommons.Interop.LimitedKeys.A); //Mashes to try and resolve the QTE
                Throttler = Environment.TickCount64 + random.Next(25, 50);
            }
        }
        else {
            EnableDirectChatIfNeeded();
        }
    }

    private unsafe bool ChatLogIsFocused() {
        var stage = AtkStage.Instance();
        var unitManagers = &stage->RaptureAtkUnitManager->AtkUnitManager.FocusedUnitsList;

        foreach (var i in unitManagers->Entries) {
            if (i.Value != null) {
                var addonName = i.Value->NameString;
                if (addonName == "ChatLog")
                    return true;
            }
        }

        return false;
    }

    private void EnableDirectChatIfNeeded() {
        if (hasDirectChat) {
            Svc.GameConfig.UiControl.Set("DirectChat", true);
            hasDirectChat = false;
        }
    }

    private void DisableDirectChatIfNeeded() {
        if (Svc.GameConfig.UiControl.GetBool("DirectChat")) {
            Svc.GameConfig.UiControl.Set("DirectChat", false);
            hasDirectChat = true;
        }
    }

    public override unsafe void DrawDebug() {
        DebugTools.Addon("QTE");
        DebugTools.Addon("QTE", 2);
        DebugTools.Check("Chat log has focus (Escape is pressed first)", ChatLogIsFocused());
        DebugTools.Value("Direct chat setting", Svc.GameConfig.UiControl.GetBool("DirectChat"));
        DebugTools.Value("Turned off direct chat (will restore it)", hasDirectChat);
        DebugTools.Value("Next key press in", $"{Math.Max(0, Throttler - Environment.TickCount64)}ms");
        if (DebugTools.Button("Restore direct chat now", hasDirectChat))
            EnableDirectChatIfNeeded();
    }

    public override void Disable() {
        Svc.Framework.Update -= RunFeature;
        base.Disable();
    }
}
