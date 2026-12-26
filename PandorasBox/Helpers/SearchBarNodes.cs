using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Core.Enums;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.Components;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Strings = PandorasBox.Resources.General.GeneralStrings;

namespace PandorasBox.Helpers;

/// <summary>A "Search" label followed by a text box and optionally checkboxes, added to a game window's root node.</summary>
internal sealed unsafe class SearchBarNodes : IDisposable {
    public const float BoxHeight = 28f;

    private static string LabelText => Strings.SearchBarNodes_Search;
    // Jupiter only has Latin letters.
    private static FontType LabelFont => LabelText.All(char.IsAscii) ? FontType.Jupiter : FontType.Axis;
    private const byte LabelFontSize = 18;
    private const float LabelGap = 8f;
    private const string HelpMarkerText = "(?)";
    private const float HelpMarkerGap = 4f;
    private const float CheckboxHeight = 20f;
    private const float CheckboxGap = 10f;
    private const TextFlags CopiedTextFlags = TextFlags.Bold | TextFlags.Italic | TextFlags.Edge | TextFlags.Glare | TextFlags.Emboss;

    private readonly AtkUnitBase* addon;
    private readonly TextNode label;
    private readonly TextNode? helpMarker;
    private readonly SearchInputNode box;
    // Right to left, starting at the row's right edge.
    private readonly List<CheckboxNode> checkboxes = [];

    public sealed record Checkbox(string Label, bool IsChecked, Action<bool> OnChanged);

    /// <param name="labelColourSource">A text node of the window's whose colours the label copies, so it fits in.</param>
    /// <param name="extraCheckboxes">More checkboxes, placed left of <paramref name="checkboxOptions"/> in order.</param>
    /// <param name="helpText">Shown on hovering a "(?)" after the label, e.g. to explain what can be typed besides names.</param>
    public SearchBarNodes(AtkUnitBase* addon, Vector2 position, float width, AtkTextNode* labelColourSource, Action<string> onTextChanged,
        Checkbox? checkboxOptions = null, IReadOnlyList<Checkbox>? extraCheckboxes = null, string? helpText = null) {
        this.addon = addon;
        SearchBarShortcut.Register(this, addon);
        label = new TextNode {
            String = LabelText,
            AlignmentType = AlignmentType.Left,
            Position = position,
        };
        label.AttachNode(addon->RootNode, NodePosition.AsLastChild);
        var labelText = (AtkTextNode*)(AtkResNode*)label;
        CopyTextColours(labelColourSource, labelText);
        labelText->SetFont(LabelFont);
        labelText->FontSize = LabelFontSize;
        // Measured after attaching, once the font is set.
        label.Size = new Vector2(label.GetTextDrawSize().X, BoxHeight);

        if (!string.IsNullOrEmpty(helpText)) {
            helpMarker = new TextNode {
                String = HelpMarkerText,
                TextTooltip = helpText,
                AlignmentType = AlignmentType.Left,
            };
            helpMarker.AttachNode(addon->RootNode, NodePosition.AsLastChild);
            CopyTextColours(labelColourSource, (AtkTextNode*)(AtkResNode*)helpMarker);
            helpMarker.Size = new Vector2(helpMarker.GetTextDrawSize().X, BoxHeight);
        }

        if (checkboxOptions is not null) AddCheckbox(checkboxOptions);
        foreach (var options in extraCheckboxes ?? []) AddCheckbox(options);

        box = new SearchInputNode {
            AutoSelectAll = false,
            OnInputReceived = text => onTextChanged(text.ExtractText()),
        };
        box.AttachNode(addon->RootNode, NodePosition.AsLastChild);
        Place(position, width);
    }

    private void AddCheckbox(Checkbox options) {
        var checkbox = new CheckboxNode {
            String = options.Label,
            IsChecked = options.IsChecked,
            OnChecked = options.OnChanged,
        };
        checkbox.AttachNode(addon->RootNode, NodePosition.AsLastChild);
        checkbox.Size = new Vector2(CheckboxHeight + checkbox.Label.GetTextDrawSize().X + 4f, CheckboxHeight);
        checkboxes.Add(checkbox);
    }

    /// <summary>Moves the row, keeping what's typed and the box's focus.</summary>
    public void Place(Vector2 position, float width) {
        label.Position = position;

        var right = position.X + width;
        foreach (var checkbox in checkboxes) {
            checkbox.Position = new Vector2(right - checkbox.Size.X, CheckboxY(position.Y));
            right -= checkbox.Size.X + CheckboxGap;
        }

        var boxX = position.X + label.Size.X + LabelGap;
        if (helpMarker is not null) {
            helpMarker.Position = new Vector2(position.X + label.Size.X + HelpMarkerGap, position.Y);
            boxX += HelpMarkerGap + helpMarker.Size.X;
        }
        box.Size = new Vector2(right - boxX, BoxHeight);
        box.Position = new Vector2(boxX, position.Y);
    }

    public bool IsVisible {
        get => box.IsVisible;
        set {
            box.IsVisible = value;
            label.IsVisible = value;
            if (helpMarker is not null) helpMarker.IsVisible = value;
            foreach (var checkbox in checkboxes) checkbox.IsVisible = value;
        }
    }

    public float Y {
        get => box.Position.Y;
        set {
            label.Position = label.Position with { Y = value };
            if (helpMarker is not null) helpMarker.Position = helpMarker.Position with { Y = value };
            box.Position = box.Position with { Y = value };
            foreach (var checkbox in checkboxes) checkbox.Position = checkbox.Position with { Y = CheckboxY(value) };
        }
    }

    private static float CheckboxY(float rowY) => rowY + (BoxHeight - CheckboxHeight) / 2;

    // Doesn't call the text-changed callback.
    public string Text { set => box.SetValueSilent(value); }

    public AtkResNode* BoxCollisionNode => box.CollisionNode;

    public void Focus(AtkUnitBase* addon) => addon->SetFocusNode(box.CollisionNode, true);

    public void Dispose() {
        SearchBarShortcut.Unregister(this);
        ForgetFocus();
        AtkInputReferences.Forget(label);
        if (helpMarker is not null) AtkInputReferences.Forget(helpMarker);
        AtkInputReferences.Forget(box);
        foreach (var checkbox in checkboxes) AtkInputReferences.Forget(checkbox);
        label.Dispose();
        helpMarker?.Dispose();
        box.Dispose();
        foreach (var checkbox in checkboxes) checkbox.Dispose();
    }

    // The game remembers the focused text box in several places; left pointing at a removed one, no text box in the
    // window can take focus again, e.g. once it's closed while typing and opened again.
    private void ForgetFocus() {
        var collision = (AtkResNode*)box.CollisionNode;
        var boxNode = (AtkResNode*)box;
        bool IsBox(AtkResNode* node) => node != null && (node == collision || node == boxNode);

        var stage = AtkStage.Instance();
        if (IsBox(stage->GetFocus())) stage->ClearFocus();

        if (IsBox(addon->FocusNode)) addon->FocusNode = null;
        if (IsBox(addon->ComponentFocusNode)) addon->ComponentFocusNode = null;

        var input = stage->AtkInputManager;
        foreach (ref var entry in input->FocusList) {
            if (!IsBox((AtkResNode*)entry.AtkEventTarget)) continue;
            entry.AtkEventTarget = null;
            entry.FocusParam = 0;
        }

        var textBox = (nint)box.Component;
        var target = (nint)input->TextInput->TargetTextInputEventInterface;
        if (target >= textBox && target < textBox + sizeof(AtkComponentTextInput)) {
            input->TextInput->TargetTextInputEventInterface = null;
            input->IsTextInputActive = false;
        }
    }

    private static void CopyTextColours(AtkTextNode* from, AtkTextNode* to) {
        if (from == null) return;

        to->TextColor = from->TextColor;
        to->EdgeColor = from->EdgeColor;
        to->TextFlags = (to->TextFlags & ~CopiedTextFlags) | (from->TextFlags & CopiedTextFlags);
    }
}
