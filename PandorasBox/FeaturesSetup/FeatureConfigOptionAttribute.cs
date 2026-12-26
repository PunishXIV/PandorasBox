using System;
using System.Reflection;

namespace PandorasBox.FeaturesSetup;

[AttributeUsage(AttributeTargets.All)]
public class FeatureConfigOptionAttribute : Attribute {

    /// <summary>The label's key in the *Strings.resx of the feature's category.</summary>
    public string NameKey { get; }

    public bool Disabled { get; set; } = false;

    public int Priority { get; } = 0;
    public int EditorSize { get; set; } = -1;

    public bool SameLine { get; set; } = false;

    public bool ConditionalDisplay { get; set; } = false;

    public int IntIncrements = 1;

    public float FloatIncrements = 0.1f;

    public string Format = $"%.1f";
    // Int 
    public int IntMin { get; set; } = int.MinValue;
    public int IntMax { get; set; } = int.MaxValue;
    public NumberEditType IntType { get; set; } = NumberEditType.Slider;

    // Float
    public float FloatMin { get; set; } = float.MinValue;
    public float FloatMax { get; set; } = int.MaxValue;
    public NumberEditType FloatType { get; set; } = NumberEditType.Slider;

    public bool EnforcedLimit { get; set; } = true;

    public delegate bool ConfigOptionEditor(string name, ref object configOption);

    public MethodInfo? Editor { get; set; }

    public enum NumberEditType {
        Slider,
        Drag,
    }

    //List
    public uint SelectedValue { get; set; } = 0;

    public FeatureConfigOptionAttribute(string nameKey) {
        NameKey = nameKey;
    }

    public FeatureConfigOptionAttribute(string nameKey, string editorType, int priority = 0) {
        NameKey = nameKey;
        Priority = priority;
        Editor = typeof(FeatureConfigEditor).GetMethod($"{editorType}Editor", BindingFlags.Public | BindingFlags.Static);
    }

    public FeatureConfigOptionAttribute(string nameKey, uint selectedValue = 0) {
        NameKey = nameKey;
        SelectedValue = selectedValue;
    }
}
