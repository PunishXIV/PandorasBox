using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Memory;
using Dalamud.Utility;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using PandorasBox.FeaturesSetup;
using System;
using System.Linq;
using Strings = PandorasBox.Resources.Features.UI.UIStrings;

namespace PandorasBox.Features.UI;

public unsafe class QuickLowerQuality : Feature {
    public override string Name => Strings.QuickLowerQuality_Name;

    public override string Description => Strings.QuickLowerQuality_Description;

    public override FeatureType FeatureType => FeatureType.UI;

    public override void Enable() {
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "SelectYesno", PostSetup);
        base.Enable();
    }

    private void PostSetup(AddonEvent type, AddonArgs args) {
        var addon = (AtkUnitBase*)args.Addon.Address;
        var trimmedText = GetPromptText(addon);
        if (trimmedText is null) return;

        var sheetText = GetLowerQualityText();
        if (sheetText is null) return;

        if (sheetText == trimmedText) {
            var values = stackalloc AtkValue[5];
            values[0] = new AtkValue {
                Type = AtkValueType.Int,
                Int = 0
            };
            addon->FireCallback(1, values, true);
        }
    }

    // The part of a Yes/No prompt's text that names what it is asking about, with the item name cut off.
    private static string? GetPromptText(AtkUnitBase* addon) {
        var seString = MemoryHelper.ReadSeStringNullTerminated(new IntPtr(addon->AtkValues[0].String));
        if (seString.Payloads.Count < 3 || seString.Payloads[2] is not TextPayload payload2)
            return null;

        var rawText = payload2.Text!.Trim();
        var lastSpace = rawText.LastIndexOf(' ');
        return lastSpace >= 0
            ? rawText.Remove(lastSpace).TrimEnd()
            : rawText.TrimEnd();
    }

    // The same part of the game's own "lower the quality" prompt (Addon row 155).
    private static string? GetLowerQualityText() {
        var sheetPayloads = Svc.Data.GetExcelSheet<Addon>()!.First(x => x.RowId == 155).Text.ToDalamudString().Payloads;
        if (sheetPayloads.Count < 3 || sheetPayloads[2] is not TextPayload sheetPayload || sheetPayload.Text is null)
            return null;
        return sheetPayload.Text.Trim();
    }

    public override void DrawDebug() {
        var expected = GetLowerQualityText();
        DebugTools.Value("Prompt text it looks for", expected);
        var addon = DebugTools.Addon("SelectYesno");
        if (addon == null || addon->AtkValuesCount == 0) return;
        var shown = GetPromptText(addon);
        DebugTools.Value("Prompt text shown", shown);
        DebugTools.Check("Would be confirmed", expected != null && expected == shown);
    }

    public override void Disable() {
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, "SelectYesno", PostSetup);
        base.Disable();
    }
}
