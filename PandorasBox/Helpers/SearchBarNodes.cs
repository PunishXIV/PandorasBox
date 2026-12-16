using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit.Core.Enums;
using KamiToolKit.UI.Nodes;
using KamiToolKit.UI.Nodes.Components;
using System;
using System.Numerics;

namespace PandorasBox.Helpers;

/// <summary>A "Search" label followed by a text box and optionally a checkbox, added to a game window's root node.</summary>
internal sealed unsafe class SearchBarNodes : IDisposable {
    public const float BoxHeight = 28f;

    private const string LabelText = "Search";
    private const FontType LabelFont = FontType.Jupiter;
    private const byte LabelFontSize = 18;
    private const float LabelGap = 8f;
    private const float CheckboxHeight = 20f;
    private const float CheckboxGap = 10f;
    private const TextFlags CopiedTextFlags = TextFlags.Bold | TextFlags.Italic | TextFlags.Edge | TextFlags.Glare | TextFlags.Emboss;

    private readonly AtkUnitBase* addon;
    private readonly TextNode label;
    private readonly SearchInputNode box;
    private readonly CheckboxNode? checkbox;

    public sealed record Checkbox(string Label, bool IsChecked, Action<bool> OnChanged);

    /// <param name="labelColourSource">A text node of the window's whose colours the label copies, so it fits in.</param>
    public SearchBarNodes(AtkUnitBase* addon, Vector2 position, float width, AtkTextNode* labelColourSource, Action<string> onTextChanged,
        Checkbox? checkboxOptions = null) {
        this.addon = addon;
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

        if (checkboxOptions is not null) {
            checkbox = new CheckboxNode {
                String = checkboxOptions.Label,
                IsChecked = checkboxOptions.IsChecked,
                OnChecked = checkboxOptions.OnChanged,
            };
            checkbox.AttachNode(addon->RootNode, NodePosition.AsLastChild);
            checkbox.Size = new Vector2(CheckboxHeight + checkbox.Label.GetTextDrawSize().X + 4f, CheckboxHeight);
        }

        box = new SearchInputNode {
            AutoSelectAll = false,
            OnInputReceived = text => onTextChanged(text.ExtractText()),
        };
        box.AttachNode(addon->RootNode, NodePosition.AsLastChild);
        Place(position, width);
    }

    /// <summary>Moves the row, keeping what's typed and the box's focus.</summary>
    public void Place(Vector2 position, float width) {
        label.Position = position;

        var right = position.X + width;
        if (checkbox is not null) {
            checkbox.Position = new Vector2(right - checkbox.Size.X, CheckboxY(position.Y));
            right -= checkbox.Size.X + CheckboxGap;
        }

        var boxX = position.X + label.Size.X + LabelGap;
        box.Size = new Vector2(right - boxX, BoxHeight);
        box.Position = new Vector2(boxX, position.Y);
    }

    public bool IsVisible {
        get => box.IsVisible;
        set {
            box.IsVisible = value;
            label.IsVisible = value;
            if (checkbox is not null) checkbox.IsVisible = value;
        }
    }

    public float Y {
        get => box.Position.Y;
        set {
            label.Position = label.Position with { Y = value };
            box.Position = box.Position with { Y = value };
            if (checkbox is not null) checkbox.Position = checkbox.Position with { Y = CheckboxY(value) };
        }
    }

    private static float CheckboxY(float rowY) => rowY + (BoxHeight - CheckboxHeight) / 2;

    // Doesn't call the text-changed callback.
    public string Text { set => box.SetValueSilent(value); }

    public AtkResNode* BoxCollisionNode => box.CollisionNode;

    public void Focus(AtkUnitBase* addon) => addon->SetFocusNode(box.CollisionNode, true);

    public void Dispose() {
        ForgetFocus();
        label.Dispose();
        box.Dispose();
        checkbox?.Dispose();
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
