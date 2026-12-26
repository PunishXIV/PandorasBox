using PandorasBox.FeaturesSetup;
using Strings = PandorasBox.Resources.General.GeneralStrings;

namespace PandorasBox.UI;

/// <summary>The text shown for enum values that appear in the window.</summary>
internal static class DisplayNames {
    public static string Of(OpenWindow page) => page switch {
        OpenWindow.Actions => Strings.DisplayNames_Actions,
        OpenWindow.UI => Strings.DisplayNames_UI,
        OpenWindow.Targets => Strings.DisplayNames_Targets,
        OpenWindow.Chat => Strings.DisplayNames_Chat,
        OpenWindow.Other => Strings.DisplayNames_Other,
        OpenWindow.Commands => Strings.DisplayNames_Commands,
        OpenWindow.Settings => Strings.DisplayNames_Settings,
        OpenWindow.About => Strings.DisplayNames_About,
        OpenWindow.Debug => Strings.DisplayNames_Debug,
        _ => page.ToString(),
    };

    public static string Of(FeatureType type) => type switch {
        FeatureType.Actions => Strings.DisplayNames_Actions,
        FeatureType.UI => Strings.DisplayNames_UI,
        FeatureType.Targeting => Strings.DisplayNames_Targeting,
        FeatureType.Commands => Strings.DisplayNames_Commands,
        FeatureType.Other => Strings.DisplayNames_Other,
        FeatureType.ChatFeature => Strings.DisplayNames_Chat,
        _ => type.ToString(),
    };

    public static string Of(UiSpacing spacing) => spacing switch {
        UiSpacing.Comfortable => Strings.DisplayNames_Comfortable,
        UiSpacing.Compact => Strings.DisplayNames_Compact,
        UiSpacing.Dense => Strings.DisplayNames_Dense,
        _ => spacing.ToString(),
    };
}
