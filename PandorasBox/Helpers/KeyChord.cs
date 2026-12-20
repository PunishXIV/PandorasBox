using ECommons;
using System;

namespace PandorasBox.Helpers;

/// <summary>A key with modifiers, read from the operating system so it works whichever window has focus.</summary>
[Serializable]
public sealed class KeyChord {
    private const int VirtualKeyShift = 0x10;
    private const int VirtualKeyControl = 0x11;
    private const int VirtualKeyAlt = 0x12;
    private const int VirtualKeyEscape = 0x1B;
    private const int VirtualKey0 = 0x30;
    private const int VirtualKeyZ = 0x5A;
    private const int VirtualKeyF1 = 0x70;
    private const int VirtualKeyF12 = 0x7B;

    public int VirtualKey = 0x46; // F
    public bool Ctrl = true;
    public bool Alt = false;
    public bool Shift = false;

    /// <summary>True while the key and exactly these modifiers are down.</summary>
    public bool IsHeld()
        => GenericHelpers.IsKeyPressed(VirtualKey)
            && GenericHelpers.IsKeyPressed(VirtualKeyControl) == Ctrl
            && GenericHelpers.IsKeyPressed(VirtualKeyAlt) == Alt
            && GenericHelpers.IsKeyPressed(VirtualKeyShift) == Shift;

    /// <summary>The letter, number or F key held down now, with the modifiers held with it; null if none is.</summary>
    public static KeyChord? ReadPressed() {
        for (var key = VirtualKey0; key <= VirtualKeyF12; key++) {
            var isChoosable = key <= VirtualKeyZ ? char.IsLetterOrDigit((char)key) : key >= VirtualKeyF1;
            if (!isChoosable || !GenericHelpers.IsKeyPressed(key)) continue;

            return new KeyChord {
                VirtualKey = key,
                Ctrl = GenericHelpers.IsKeyPressed(VirtualKeyControl),
                Alt = GenericHelpers.IsKeyPressed(VirtualKeyAlt),
                Shift = GenericHelpers.IsKeyPressed(VirtualKeyShift),
            };
        }
        return null;
    }

    public static bool IsEscapePressed() => GenericHelpers.IsKeyPressed(VirtualKeyEscape);

    public override string ToString() {
        var key = VirtualKey >= VirtualKeyF1 && VirtualKey <= VirtualKeyF12 ? $"F{VirtualKey - VirtualKeyF1 + 1}" : ((char)VirtualKey).ToString();
        return $"{(Ctrl ? "Ctrl+" : "")}{(Alt ? "Alt+" : "")}{(Shift ? "Shift+" : "")}{key}";
    }
}
