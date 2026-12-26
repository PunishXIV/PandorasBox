using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PandorasBox.FeaturesSetup;
using Strings = PandorasBox.Resources.Features.UI.UIStrings;

namespace PandorasBox.Features.UI;

internal unsafe class StickyQuickPanel : Feature {
    public override string Name => Strings.StickyQuickPanel_Name;
    public override string Description => Strings.StickyQuickPanel_Description;
    public override FeatureType FeatureType => FeatureType.UI;

    public override void Enable() {
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostSetup, "QuickPanel", PreventCloseEvent);
        base.Enable();
    }

    public override void DrawDebug() {
        var addon = DebugTools.Addon("QuickPanel");
        if (addon == null) return;
        DebugTools.Check("Stays open through load screens", addon->DisableCloseOnLoadScreen);
        if (DebugTools.Button("Apply to the open panel", !addon->DisableCloseOnLoadScreen))
            addon->DisableCloseOnLoadScreen = true;
    }

    public override void Disable() {
        Svc.AddonLifecycle.UnregisterListener(AddonEvent.PostSetup, "QuickPanel", PreventCloseEvent);
        base.Disable();
    }

    private void PreventCloseEvent(AddonEvent type, AddonArgs args) {
        var addon = (AtkUnitBase*)args.Addon.Address;
        addon->DisableCloseOnLoadScreen = true;
    }
}
