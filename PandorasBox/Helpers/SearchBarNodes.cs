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

    private readonly TextNode label;
    private readonly SearchInputNode box;
    private readonly CheckboxNode? checkbox;

    public sealed record Checkbox(string Label, bool IsChecked, Action<bool> OnChanged);

    /// <param name="labelColourSource">A text node of the window's whose colours the label copies, so it fits in.</param>
    public SearchBarNodes(AtkUnitBase* addon, Vector2 position, float width, AtkTextNode* labelColourSource, Action<string> onTextChanged,
        Checkbox? checkboxOptions = null) {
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
        var labelWidth = label.GetTextDrawSize().X;
        label.Size = new Vector2(labelWidth, BoxHeight);

        var right = position.X + width;
        if (checkboxOptions is not null) {
            checkbox = new CheckboxNode {
                String = checkboxOptions.Label,
                IsChecked = checkboxOptions.IsChecked,
                OnChecked = checkboxOptions.OnChanged,
            };
            checkbox.AttachNode(addon->RootNode, NodePosition.AsLastChild);
            var checkboxWidth = CheckboxHeight + checkbox.Label.GetTextDrawSize().X + 4f;
            checkbox.Size = new Vector2(checkboxWidth, CheckboxHeight);
            checkbox.Position = new Vector2(right - checkboxWidth, CheckboxY(position.Y));
            right -= checkboxWidth + CheckboxGap;
        }

        var boxX = position.X + labelWidth + LabelGap;
        box = new SearchInputNode {
            Size = new Vector2(right - boxX, BoxHeight),
            Position = new Vector2(boxX, position.Y),
            AutoSelectAll = false,
            OnInputReceived = text => onTextChanged(text.ExtractText()),
        };
        box.AttachNode(addon->RootNode, NodePosition.AsLastChild);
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

    public void Focus(AtkUnitBase* addon) => addon->SetFocusNode(box.CollisionNode, true);

    public void Dispose() {
        label.Dispose();
        box.Dispose();
        checkbox?.Dispose();
    }

    private static void CopyTextColours(AtkTextNode* from, AtkTextNode* to) {
        if (from == null) return;

        to->TextColor = from->TextColor;
        to->EdgeColor = from->EdgeColor;
        to->TextFlags = (to->TextFlags & ~CopiedTextFlags) | (from->TextFlags & CopiedTextFlags);
    }
}
