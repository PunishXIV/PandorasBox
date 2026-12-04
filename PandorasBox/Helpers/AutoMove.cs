using ECommons.Automation;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using System.Runtime.InteropServices;

namespace PandorasBox.Helpers;

/// <summary>
/// Turns auto-move on or off the way the /automove command does, without going through chat.
/// </summary>
internal static unsafe class AutoMove {
    // Inside the /automove command handler: "lea rcx, [move controller]" followed by the call that
    // toggles auto-move on it. Both the controller and the function are read from this one site.
    private const string ToggleCallSig = "48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 5C 24 ?? 33 C0 48 83 C4 28 C3 83 E0 FE";

    private static bool resolveAttempted;
    private static nint moveController;
    // Requests the opposite of the current auto-move state. Returns false if it can't be changed right now.
    private static delegate* unmanaged<nint, byte> toggle;

    public static void Set(bool enabled) {
        if (!Resolve()) {
            // Couldn't find the game's function (e.g. after a patch), so fall back to the command.
            Chat.SendMessage(enabled ? "/automove on" : "/automove off");
            return;
        }

        if (Control.GetLocalPlayer() == null) return;

        if (InputManager.IsAutoRunning() != enabled)
            toggle(moveController);
    }

    private static bool Resolve() {
        if (!resolveAttempted) {
            resolveAttempted = true;

            if (Svc.SigScanner.TryScanText(ToggleCallSig, out var site)) {
                // lea rcx, [rip+rel32] is 7 bytes; the 5 byte call follows it.
                moveController = site + 7 + Marshal.ReadInt32(site + 3);
                toggle = (delegate* unmanaged<nint, byte>)(site + 12 + Marshal.ReadInt32(site + 8));
            }
            else {
                Svc.Log.Warning("[AutoMove] Could not find the auto-move function, using the /automove command instead.");
            }
        }

        return toggle != null;
    }
}
