using PandorasBox.Helpers;
using Dalamud.Game.ClientState.GamePad;
using Dalamud.Hooking;
using Dalamud.Interface.Components;
using ECommons.DalamudServices;
using ECommons.Gamepad;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using Dalamud.Bindings.ImGui;
using PandorasBox.FeaturesSetup;
using System;
using System.Collections.Generic;
using System.Linq;
using Strings = PandorasBox.Resources.Features.Other.OtherStrings;

namespace PandorasBox.Features.Other;

internal class TurboController : Feature<TurboController.Configs> {
    public override string Name => Strings.TurboController_Name;
    public override string Description => Strings.TurboController_Description;

    public override FeatureType FeatureType => FeatureType.Other;

    private Hook<PadDeviceInterface.Delegates.Update>? gamepadPoll;
    private delegate int ControllerPoll(IntPtr controllerInput);

    private long ThrottleTime { get; set; } = Environment.TickCount64;

    public class Configs : FeatureConfig {
        public int Throttle = 250;

        public List<GamepadButtons> ExcludedButtons = [];

        public bool CombatOnly = false;

        public bool CrossHotbarOnly = false;
    }

    public override bool UseAutoConfig => false;
    public override unsafe void Enable() {
        gamepadPoll ??= GameHooks.FromAddress<PadDeviceInterface.Delegates.Update>((nint)PadDevice.StaticVirtualTablePointer->Update, GamepadPollDetour);
        gamepadPoll?.Enable();
        base.Enable();
    }

    private unsafe void GamepadPollDetour(PadDeviceInterface* gamepadInput) {
        var input = (PadDevice*)gamepadInput;

        if (Config.CombatOnly && !Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat]) {
            gamepadPoll!.Original(gamepadInput);
            return;
        }

        if (Config.CrossHotbarOnly && !IsCrossHotbarActive()) {
            gamepadPoll!.Original(gamepadInput);
            return;
        }

        foreach (var btn in GamePad.ControllerButtons) {
            if (GamePad.IsButtonHeld(btn.Key)) {
                if (Config.ExcludedButtons.Contains(btn.Key))
                    continue;

                // These are what hold the cross hotbar open, so pulsing them would close it.
                if (Config.CrossHotbarOnly && btn.Key is GamepadButtons.L2 or GamepadButtons.R2)
                    continue;

                if (Environment.TickCount64 >= ThrottleTime) {
                    ThrottleTime = Environment.TickCount64 + Config.Throttle;
                    input->GamepadInputData.Buttons -= (ushort)btn.Key;
                }
            }
        }

        gamepadPoll!.Original(gamepadInput);
    }

    // True while a cross hotbar set is selected: a trigger held, both held, or a double tap (WXHB).
    private static unsafe bool IsCrossHotbarActive() {
        var addon = (AddonActionCross*)Svc.GameGui.GetAddonByName("_ActionCross").Address;
        return addon != null && addon->Selected != ActionCrossSelect.None;
    }

    protected override DrawConfigDelegate DrawConfigTree => (ref bool hasChanged) => {
        if (ImGui.InputInt(Strings.TurboController_IntervalMs, ref Config.Throttle, 10, 50))
            hasChanged = true;

        if (ImGui.Checkbox(Strings.TurboController_InCombatOnly, ref Config.CombatOnly))
            hasChanged = true;

        if (ImGui.Checkbox(Strings.TurboController_OnlyWhileCrossHotbarIsActive, ref Config.CrossHotbarOnly))
            hasChanged = true;
        ImGuiComponents.HelpMarker(Strings.TurboController_CrossHotbarHelp);

        ImGui.Spacing();
        ImGui.Text(Strings.TurboController_ExcludedButtons);
        ImGui.Columns(4);
        foreach (var btn in GamePad.ControllerButtons) {
            if (btn.Key == GamepadButtons.None) continue;

            bool excluded = Config.ExcludedButtons.Contains(btn.Key);
            if (ImGui.Checkbox($"{btn.Value}", ref excluded)) {
                if (excluded)
                    Config.ExcludedButtons.Add(btn.Key);
                else
                    Config.ExcludedButtons.RemoveAll(x => x == btn.Key);

                hasChanged = true;
            }

            ImGui.NextColumn();
        }

        ImGui.Columns(1);

    };

    public override unsafe void DrawDebug() {
        var inCombat = Svc.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InCombat];
        DebugTools.Check("Combat allows it", !Config.CombatOnly || inCombat, inCombat ? "in combat" : "out of combat");
        var cross = IsCrossHotbarActive();
        DebugTools.Check("Cross hotbar allows it", !Config.CrossHotbarOnly || cross, cross ? "a set is selected" : "no set selected");
        var held = GamePad.ControllerButtons.Where(b => b.Key != GamepadButtons.None && GamePad.IsButtonHeld(b.Key)).Select(b => b.Value).ToList();
        DebugTools.Value("Buttons held", held.Count == 0 ? "(none)" : string.Join(", ", held));
        DebugTools.Value("Left alone", Config.ExcludedButtons.Count == 0 ? "(none)" : string.Join(", ", Config.ExcludedButtons));
        DebugTools.Value("Next pulse in", $"{Math.Max(0, ThrottleTime - Environment.TickCount64)}ms");
    }

    public override void Disable() {
        gamepadPoll?.Disable();
        base.Disable();
    }

    public override void Dispose() {
        gamepadPoll?.Dispose();
        base.Dispose();
    }
}
