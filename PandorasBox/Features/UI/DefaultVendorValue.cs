using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using ECommons;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PandorasBox.FeaturesSetup;
using System;
using System.Collections.Generic;
using Strings = PandorasBox.Resources.Features.UI.UIStrings;

namespace PandorasBox.Features.UI;

internal unsafe class DefaultVendorValue : Feature<DefaultVendorValue.Configs> {
    public override string Name => Strings.DefaultVendorValue_Name;
    public override string Description => Strings.DefaultVendorValue_Description;

    public override FeatureType FeatureType => FeatureType.UI;

    public class Configs : FeatureConfig {
        [FeatureConfigOption(nameof(Strings.DefaultVendorValue_DefaultValue), IntMin = 1, IntMax = 99, EditorSize = 300)]
        public int Value = 1;
    }

    public override bool UseAutoConfig => true;

    private static readonly string[] Addons = ["InclusionShop", "Shop", "ShopExchangeItem", "ShopExchangeCurrency", "GrandCompanyExchange"];

    // A component inside a component inside a list row is as deep as these windows go.
    private const int MaxDepth = 6;

    // What each quantity box was last set for. List rows are reused as the list scrolls, so a box is
    // set again when the item in its row changes, and otherwise left to whatever the player typed.
    private readonly Dictionary<nint, ulong> appliedTo = [];

    public override void Enable() {
        // After the window's own update rather than during its draw: setting a value sends the window
        // an event, which it should not be handed in the middle of drawing.
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PostUpdate, Addons, CheckNumerics);
        Svc.AddonLifecycle.RegisterListener(AddonEvent.PreFinalize, Addons, ClearApplied);
        base.Enable();
    }

    private void ClearApplied(AddonEvent type, AddonArgs args) => appliedTo.Clear();

    private void CheckNumerics(AddonEvent type, AddonArgs args) {
        if (Config.Value <= 1) return;

        try {
            var addon = (AtkUnitBase*)args.Addon.Address;
            if (addon == null || !addon->IsVisible) return;

            // The node in each row that holds the item's name.
            uint nameNodeId = args.AddonName switch {
                "ShopExchangeCurrency" => 3,
                "ShopExchangeItem" => 7,
                _ => 5,
            };

            Walk(&addon->UldManager, null, nameNodeId, 0);
        }
        catch (Exception ex) {
            ex.Log();
        }
    }

    // Every cast here goes through the game's own "is this node really that kind of component" checks.
    // Casting a plain node to a component reads past the end of it, which is what used to crash.
    private void Walk(AtkUldManager* manager, AtkComponentListItemRenderer* row, uint nameNodeId, int depth) {
        if (manager->NodeList == null) return;

        for (var i = 0; i < manager->NodeListCount; i++) {
            var node = manager->NodeList[i];
            if (node == null || (ushort)node->Type < 1000) continue;

            var numeric = node->GetAsAtkComponentNumericInput();
            if (numeric != null) {
                if (row != null && node->IsVisible())
                    Apply(numeric, row, nameNodeId);
                continue;
            }

            var component = node->GetComponent();
            if (component == null || depth >= MaxDepth) continue;

            var renderer = node->GetAsAtkComponentListItemRenderer();
            if (renderer != null && !node->IsVisible()) continue;

            Walk(&component->UldManager, renderer != null ? renderer : row, nameNodeId, depth + 1);
        }
    }

    private void Apply(AtkComponentNumericInput* numeric, AtkComponentListItemRenderer* row, uint nameNodeId) {
        var item = GetRowIdentity(row, nameNodeId);
        if (item == 0) return;

        if (appliedTo.TryGetValue((nint)numeric, out var appliedItem) && appliedItem == item) return;
        appliedTo[(nint)numeric] = item;

        // A box that isn't at its starting value has been changed by the player (or already holds the
        // default), so it is never overwritten.
        if (numeric->Value != numeric->Data.Min) return;

        // The game keeps the value within what the box allows, and tells the window it changed.
        // Unlike SetValue, this doesn't play the click sound for every row.
        numeric->InnerSetValue(Config.Value, true, false);
    }

    // Identifies the item a row is showing. 0 while the row is empty.
    // Goes by the row's icons, which don't change while the same item is shown. Text is only a fallback
    // for rows without icons: some of it (such as a total price) changes with the amount entered, and
    // that would look like a different item every time the player typed.
    private static ulong GetRowIdentity(AtkComponentListItemRenderer* row, uint nameNodeId) {
        var manager = &((AtkComponentBase*)row)->UldManager;
        if (manager->NodeList == null) return 0;

        var hash = 14695981039346656037UL;
        var found = false;

        for (var i = 0; i < manager->NodeListCount; i++) {
            var node = manager->NodeList[i];
            if (node == null || (ushort)node->Type < 1000) continue;

            var icon = node->GetAsAtkComponentIcon();
            if (icon == null || icon->IconId == 0) continue;

            hash = (hash ^ icon->IconId) * 1099511628211UL;
            found = true;
        }

        if (!found) {
            var nameNode = manager->SearchNodeById(nameNodeId);
            var name = nameNode != null ? nameNode->GetAsAtkTextNode() : null;
            if (name != null) {
                foreach (var b in name->NodeText.AsSpan()) {
                    hash = (hash ^ b) * 1099511628211UL;
                    found = true;
                }
            }
        }

        return found ? (hash == 0 ? 1 : hash) : 0;
    }

    public override void DrawDebug() {
        foreach (var name in Addons)
            DebugTools.Addon(name);
        DebugTools.Check("Default above 1 (1 leaves boxes alone)", Config.Value > 1, $"{Config.Value}");
        DebugTools.Value("Quantity boxes set so far", appliedTo.Count);
        if (DebugTools.Button("Forget them", appliedTo.Count > 0, "Boxes still at their starting value are then set again."))
            appliedTo.Clear();
    }

    public override void Disable() {
        Svc.AddonLifecycle.UnregisterListener(CheckNumerics);
        Svc.AddonLifecycle.UnregisterListener(ClearApplied);
        appliedTo.Clear();
        base.Disable();
    }
}
