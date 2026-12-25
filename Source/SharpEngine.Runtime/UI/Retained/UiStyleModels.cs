using System.Globalization;
using System.Runtime.CompilerServices;

namespace SharpEngine.UI;

public sealed class UiThemeTokens
{
    public IReadOnlyDictionary<string, UiColor> Colors
    {
        get;
        init;
    } = new Dictionary<string, UiColor>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, float> FontSizes
    {
        get;
        init;
    } = new Dictionary<string, float>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, float> Radii
    {
        get;
        init;
    } = new Dictionary<string, float>(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, float> Spacing
    {
        get;
        init;
    } = new Dictionary<string, float>(StringComparer.Ordinal);

    public static UiThemeTokens DefaultDark
    {
        get;
    } = new UiThemeTokens
    {
        Colors = new Dictionary<string, UiColor>(StringComparer.Ordinal)
        {
            ["bg.canvas"] = new UiColor(17, 22, 29, 255),
            ["bg.panel"] = new UiColor(25, 31, 39, 255),
            ["bg.elevated"] = new UiColor(31, 39, 50, 255),
            ["bg.input"] = new UiColor(19, 24, 32, 255),
            ["bg.hover"] = new UiColor(43, 56, 72, 255),
            ["bg.pressed"] = new UiColor(33, 44, 57, 255),
            ["bg.disabled"] = new UiColor(22, 27, 34, 255),
            ["border.subtle"] = new UiColor(55, 69, 86, 255),
            ["border.focus"] = new UiColor(93, 169, 233, 255),
            ["text.primary"] = new UiColor(228, 236, 245, 255),
            ["text.secondary"] = new UiColor(156, 173, 194, 255),
            ["text.muted"] = new UiColor(108, 123, 142, 255),
            ["accent.primary"] = new UiColor(58, 167, 143, 255),
            ["accent.hover"] = new UiColor(72, 189, 163, 255),
            ["accent.pressed"] = new UiColor(44, 138, 118, 255),
            ["danger"] = new UiColor(214, 78, 82, 255),
            ["warning"] = new UiColor(219, 159, 61, 255),
            ["success"] = new UiColor(76, 175, 118, 255),
        },
        FontSizes = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            ["xs"] = 11.0f,
            ["sm"] = 12.0f,
            ["md"] = 14.0f,
            ["lg"] = 18.0f,
            ["xl"] = 24.0f,
            ["2xl"] = 30.0f,
        },
        Radii = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            ["none"] = 0.0f,
            ["sm"] = 3.0f,
            ["md"] = 6.0f,
            ["lg"] = 10.0f,
            ["pill"] = 999.0f,
        },
        Spacing = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            ["xs"] = 4.0f,
            ["sm"] = 8.0f,
            ["md"] = 12.0f,
            ["lg"] = 18.0f,
            ["xl"] = 24.0f,
        },
    };

    public UiColor ResolveColor(string? TokenOrHex, UiColor Fallback)
    {
        if (string.IsNullOrWhiteSpace(TokenOrHex))
        {
            return Fallback;
        }
        var Trimmed = TokenOrHex.Trim();
        UiColor Found;
        if (Colors.TryGetValue(Trimmed, out Found))
        {
            return Found;
        }
        return UiColor.Parse(Trimmed, Fallback);
    }

    public float ResolveFontSize(string? TokenOrNumber, float Fallback)
    {
        if (string.IsNullOrWhiteSpace(TokenOrNumber))
        {
            return Fallback;
        }
        var Trimmed = TokenOrNumber.Trim();
        float Found;
        if (FontSizes.TryGetValue(Trimmed, out Found))
        {
            return Found;
        }
        float Parsed;
        if (float.TryParse(Trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out Parsed) && Parsed > 0.0f)
        {
            return Parsed;
        }
        return Fallback;
    }

    public float ResolveRadius(string? TokenOrNumber, float Fallback)
    {
        if (string.IsNullOrWhiteSpace(TokenOrNumber))
        {
            return Fallback;
        }
        var Trimmed = TokenOrNumber.Trim();
        float Found;
        if (Radii.TryGetValue(Trimmed, out Found))
        {
            return Found;
        }
        float Parsed;
        if (float.TryParse(Trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out Parsed) && Parsed >= 0.0f)
        {
            return Parsed;
        }
        return Fallback;
    }

    public float ResolveSpacing(string? TokenOrNumber, float Fallback)
    {
        if (string.IsNullOrWhiteSpace(TokenOrNumber))
        {
            return Fallback;
        }
        var Trimmed = TokenOrNumber.Trim();
        float Found;
        if (Spacing.TryGetValue(Trimmed, out Found))
        {
            return Found;
        }
        float Parsed;
        if (float.TryParse(Trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out Parsed) && Parsed >= 0.0f)
        {
            return Parsed;
        }
        return Fallback;
    }
}

public sealed record UiStylePartCapability(
    string Name,
    string DisplayName,
    bool SupportsSize = false,
    bool SupportsTextColor = false);

public sealed record UiControlStyleCapability(
    string TargetKind,
    IReadOnlyList<string> SupportedStates,
    IReadOnlyList<UiStylePartCapability> Parts);

public static class UiControlStyleCapabilities
{
    private static readonly string[] StatesNormalOnly =
    [
        "Normal",
    ];

    private static readonly string[] StatesInteractive =
    [
        "Normal",
        "Hovered",
        "Pressed",
        "Disabled",
        "Focused",
    ];

    private static readonly string[] StatesTextInput =
    [
        "Normal",
        "Hovered",
        "Focused",
        "Disabled",
    ];

    private static readonly string[] StatesCheckBox =
    [
        "Normal",
        "Hovered",
        "Pressed",
        "Disabled",
        "Focused",
        "Checked",
    ];

    private static readonly string[] StatesProgressBar =
    [
        "Normal",
        "Disabled",
    ];

    private static readonly string[] StatesSelectableList =
    [
        "Normal",
        "Hovered",
        "Selected",
        "Disabled",
        "Focused",
    ];

    private static readonly string[] StatesSplitPanel =
    [
        "Normal",
        "Hovered",
        "Pressed",
    ];

    private static readonly UiStylePartCapability[] EmptyParts = Array.Empty<UiStylePartCapability>();

    private static readonly UiStylePartCapability[] TextInputParts =
    [
        new("selection", "Selection"),
        new("caret", "Caret", SupportsSize: true),
        new("placeholder", "Placeholder", SupportsTextColor: true),
    ];

    private static readonly UiStylePartCapability[] CheckBoxParts =
    [
        new("box", "Check Box", SupportsSize: true),
        new("checkmark", "Checkmark", SupportsSize: true, SupportsTextColor: true),
    ];

    private static readonly UiStylePartCapability[] SelectParts =
    [
        new("dropdown", "Dropdown Surface"),
        new("arrow", "Dropdown Arrow", SupportsSize: true, SupportsTextColor: true),
    ];

    private static readonly UiStylePartCapability[] SliderParts =
    [
        new("track", "Track", SupportsSize: true),
        new("fill", "Active Fill"),
        new("thumb", "Thumb", SupportsSize: true),
    ];

    private static readonly UiStylePartCapability[] ProgressBarParts =
    [
        new("track", "Track"),
        new("fill", "Progress Fill", SupportsTextColor: true),
    ];

    private static readonly UiStylePartCapability[] ColorPickerParts =
    [
        new("swatch", "Color Swatch"),
        new("dropdown", "Picker Popup"),
    ];

    private static readonly UiStylePartCapability[] TreeViewParts =
    [
        new("row", "Row", SupportsTextColor: true),
        new("selectedRow", "Selected Row", SupportsTextColor: true),
        new("chevron", "Expand Chevron", SupportsTextColor: true),
    ];

    private static readonly UiStylePartCapability[] ListViewParts =
    [
        new("row", "Row"),
        new("selectedRow", "Selected Row"),
        new("scrollbarTrack", "Scrollbar Track", SupportsSize: true),
        new("scrollbarThumb", "Scrollbar Thumb", SupportsSize: true),
    ];

    private static readonly UiStylePartCapability[] ScrollViewParts =
    [
        new("scrollbarTrack", "Scrollbar Track", SupportsSize: true),
        new("scrollbarThumb", "Scrollbar Thumb", SupportsSize: true),
    ];

    private static readonly UiStylePartCapability[] SplitPanelParts =
    [
        new("splitter", "Splitter Bar", SupportsSize: true),
        new("grip", "Splitter Grip", SupportsSize: true),
    ];

    private static readonly string[] TargetKindList =
    [
        "Panel",
        "Text",
        "Button",
        "TextInput",
        "NumberInput",
        "CheckBox",
        "Select",
        "Slider",
        "ProgressBar",
        "ColorPicker",
        "Image",
        "TreeView",
        "ListView",
        "ScrollView",
        "WrapStack",
        "UniformGrid",
        "SplitPanel",
    ];

    private static readonly Dictionary<string, UiControlStyleCapability> CapabilityMap =
        new(StringComparer.Ordinal)
        {
            ["Panel"] = new("Panel", StatesNormalOnly, EmptyParts),
            ["Text"] = new("Text", StatesNormalOnly, EmptyParts),
            ["Image"] = new("Image", StatesNormalOnly, EmptyParts),
            ["WrapStack"] = new("WrapStack", StatesNormalOnly, EmptyParts),
            ["UniformGrid"] = new("UniformGrid", StatesNormalOnly, EmptyParts),
            ["Button"] = new("Button", StatesInteractive, EmptyParts),
            ["TextInput"] = new("TextInput", StatesTextInput, TextInputParts),
            ["NumberInput"] = new("NumberInput", StatesTextInput, TextInputParts),
            ["CheckBox"] = new("CheckBox", StatesCheckBox, CheckBoxParts),
            ["Select"] = new("Select", StatesInteractive, SelectParts),
            ["Slider"] = new("Slider", StatesInteractive, SliderParts),
            ["ProgressBar"] = new("ProgressBar", StatesProgressBar, ProgressBarParts),
            ["ColorPicker"] = new("ColorPicker", StatesInteractive, ColorPickerParts),
            ["TreeView"] = new("TreeView", StatesSelectableList, TreeViewParts),
            ["ListView"] = new("ListView", StatesSelectableList, ListViewParts),
            ["ScrollView"] = new("ScrollView", StatesNormalOnly, ScrollViewParts),
            ["SplitPanel"] = new("SplitPanel", StatesSplitPanel, SplitPanelParts),
        };

    public static IReadOnlyList<string> AllTargetKinds
    {
        get
        {
            return TargetKindList;
        }
    }

    public static UiControlStyleCapability GetForKind(string? TargetKind)
    {
        if (!string.IsNullOrWhiteSpace(TargetKind))
        {
            var Trimmed = TargetKind.Trim();
            UiControlStyleCapability? Found;
            if (CapabilityMap.TryGetValue(Trimmed, out Found))
            {
                return Found;
            }
            return new UiControlStyleCapability(Trimmed, StatesNormalOnly, EmptyParts);
        }
        return CapabilityMap["Panel"];
    }

    public static bool SupportsState(string? TargetKind, string StateName)
    {
        if (string.IsNullOrWhiteSpace(StateName))
        {
            return false;
        }
        var Capability = GetForKind(TargetKind);
        for (var I = 0; I < Capability.SupportedStates.Count; I++)
        {
            if (string.Equals(Capability.SupportedStates[I], StateName, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    public static bool SupportsPart(string? TargetKind, string PartName)
    {
        if (string.IsNullOrWhiteSpace(PartName))
        {
            return false;
        }
        var Capability = GetForKind(TargetKind);
        for (var I = 0; I < Capability.Parts.Count; I++)
        {
            if (string.Equals(Capability.Parts[I].Name, PartName, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }
}

public sealed record UiPartStyle(
    UiBrush? Background = null,
    UiColor? BorderColor = null,
    UiColor? TextColor = null,
    float? CornerRadius = null,
    float? BorderThickness = null,
    float? Size = null,
    float? Opacity = null)
{
    public static UiPartStyle Empty
    {
        get;
    } = new();
}

public sealed record UiVisualStateStyle(
    UiBrush? Background = null,
    UiColor? BorderColor = null,
    UiColor? TextColor = null,
    float? Opacity = null)
{
    public static UiVisualStateStyle Empty
    {
        get;
    } = new();
}

public sealed record UiInteractiveStyle
{
    public string StyleId
    {
        get;
        init;
    } = string.Empty;
    public string TargetKind
    {
        get;
        init;
    } = string.Empty;
    public UiVisualStateStyle Normal
    {
        get;
        init;
    } = UiVisualStateStyle.Empty;
    public UiVisualStateStyle? Hovered
    {
        get;
        init;
    }
    public UiVisualStateStyle? Pressed
    {
        get;
        init;
    }
    public UiVisualStateStyle? Disabled
    {
        get;
        init;
    }
    public UiVisualStateStyle? Focused
    {
        get;
        init;
    }
    public UiVisualStateStyle? Checked
    {
        get;
        init;
    }
    public UiVisualStateStyle? Selected
    {
        get;
        init;
    }
    public IReadOnlyDictionary<string, UiPartStyle>? Parts
    {
        get;
        init;
    }
    public float TransitionSeconds
    {
        get;
        init;
    } = 0.08f;
    public UiThickness? Padding
    {
        get;
        init;
    }
    public float? CornerRadius
    {
        get;
        init;
    }
    public float? BorderThickness
    {
        get;
        init;
    }
    public UiFontRole? FontRole
    {
        get;
        init;
    }
    public float? FontSize
    {
        get;
        init;
    }
    public UiShadowSpec? Shadow
    {
        get;
        init;
    }

    public UiPartStyle? GetPart(string PartName)
    {
        if (Parts is null || string.IsNullOrEmpty(PartName))
        {
            return null;
        }
        UiPartStyle? Found;
        if (Parts.TryGetValue(PartName, out Found))
        {
            return Found;
        }
        return null;
    }
}

public sealed record UiLocalStyleOverrides
{
    public UiColor? BackgroundColor
    {
        get;
        init;
    }
    public UiColor? TextColor
    {
        get;
        init;
    }
    public UiColor? BorderColor
    {
        get;
        init;
    }
    public float? BorderThickness
    {
        get;
        init;
    }
    public float? CornerRadius
    {
        get;
        init;
    }
    public float? FontSize
    {
        get;
        init;
    }
    public UiFontRole? FontRole
    {
        get;
        init;
    }
    public UiTextAlignment? TextAlignment
    {
        get;
        init;
    }
    public UiVerticalAlignment? VerticalAlignment
    {
        get;
        init;
    }
    public UiTextOverflow? TextOverflow
    {
        get;
        init;
    }
    public UiThickness? Padding
    {
        get;
        init;
    }
    public float? Opacity
    {
        get;
        init;
    }
    public UiShadowSpec? Shadow
    {
        get;
        init;
    }
    public UiColor? AccentColor
    {
        get;
        init;
    }

    public static UiLocalStyleOverrides Empty
    {
        get;
    } = new();
}

internal static class UiBuiltInStyles
{
    private static readonly ConditionalWeakTable<UiThemeTokens, Dictionary<string, UiInteractiveStyle>> ThemeCache = new();

    internal static UiInteractiveStyle ResolveForKind(string Kind, UiThemeTokens? Theme = null)
    {
        var EffectiveTheme = Theme ?? UiThemeTokens.DefaultDark;
        var Styles = ThemeCache.GetValue(EffectiveTheme, BuildThemeStyles);
        var Bucket = MapKindToBucket(Kind);
        UiInteractiveStyle? Found;
        if (Styles.TryGetValue(Bucket, out Found))
        {
            return Found;
        }
        return Styles["Panel"];
    }

    private static string MapKindToBucket(string Kind)
    {
        return Kind switch
        {
            "Button" => "Button",
            "TextInput" or "NumberInput" or "Select" or "ColorPicker" => "Input",
            "CheckBox" => "CheckBox",
            "Slider" => "Slider",
            "ProgressBar" => "ProgressBar",
            "Text" => "Text",
            "Canvas" or "Overlay" or "HorizontalStack" or "VerticalStack" or "ScrollView" or "WrapStack" or "UniformGrid" or "SplitPanel" or "Slot" or "Image" => "Container",
            _ => "Panel",
        };
    }

    private static Dictionary<string, UiInteractiveStyle> BuildThemeStyles(UiThemeTokens Tokens)
    {
        var Fallback = UiThemeTokens.DefaultDark.Colors;
        var BgPanel = Tokens.ResolveColor("bg.panel", Fallback["bg.panel"]);
        var BgElevated = Tokens.ResolveColor("bg.elevated", Fallback["bg.elevated"]);
        var BgInput = Tokens.ResolveColor("bg.input", Fallback["bg.input"]);
        var BgHover = Tokens.ResolveColor("bg.hover", Fallback["bg.hover"]);
        var BgPressed = Tokens.ResolveColor("bg.pressed", Fallback["bg.pressed"]);
        var BgDisabled = Tokens.ResolveColor("bg.disabled", Fallback["bg.disabled"]);
        var BorderSubtle = Tokens.ResolveColor("border.subtle", Fallback["border.subtle"]);
        var BorderFocus = Tokens.ResolveColor("border.focus", Fallback["border.focus"]);
        var TextPrimary = Tokens.ResolveColor("text.primary", Fallback["text.primary"]);
        var TextSecondary = Tokens.ResolveColor("text.secondary", Fallback["text.secondary"]);
        var TextMuted = Tokens.ResolveColor("text.muted", Fallback["text.muted"]);
        var AccentPrimary = Tokens.ResolveColor("accent.primary", Fallback["accent.primary"]);
        var AccentHover = Tokens.ResolveColor("accent.hover", Fallback["accent.hover"]);

        return new Dictionary<string, UiInteractiveStyle>(StringComparer.Ordinal)
        {
            ["Panel"] = new UiInteractiveStyle
            {
                StyleId = "panel.default",
                TargetKind = "Panel",
                Normal = new UiVisualStateStyle(
                    Background: UiBrush.Solid(BgPanel),
                    BorderColor: BorderSubtle,
                    TextColor: TextPrimary),
                Padding = UiThickness.All(10.0f),
                CornerRadius = 6.0f,
                BorderThickness = 1.0f,
            },
            ["Text"] = new UiInteractiveStyle
            {
                StyleId = "text.default",
                TargetKind = "Text",
                Normal = new UiVisualStateStyle(
                    Background: UiBrush.None,
                    TextColor: TextPrimary),
                FontRole = UiFontRole.Regular,
                FontSize = 14.0f,
            },
            ["Button"] = new UiInteractiveStyle
            {
                StyleId = "button.default",
                TargetKind = "Button",
                Normal = new UiVisualStateStyle(
                    Background: UiBrush.Solid(BgElevated),
                    BorderColor: BorderSubtle,
                    TextColor: TextPrimary),
                Hovered = new UiVisualStateStyle(
                    Background: UiBrush.Solid(BgHover),
                    BorderColor: AccentPrimary),
                Pressed = new UiVisualStateStyle(
                    Background: UiBrush.Solid(BgPressed),
                    BorderColor: AccentHover),
                Disabled = new UiVisualStateStyle(
                    Background: UiBrush.Solid(BgDisabled),
                    BorderColor: BorderSubtle,
                    TextColor: TextMuted,
                    Opacity: 0.65f),
                Focused = new UiVisualStateStyle(
                    BorderColor: BorderFocus),
                Padding = UiThickness.Symmetric(14.0f, 8.0f),
                CornerRadius = 6.0f,
                BorderThickness = 1.0f,
                FontRole = UiFontRole.Regular,
                FontSize = 14.0f,
                TransitionSeconds = 0.08f,
            },
            ["Input"] = new UiInteractiveStyle
            {
                StyleId = "input.default",
                TargetKind = "TextInput",
                Normal = new UiVisualStateStyle(
                    Background: UiBrush.Solid(BgInput),
                    BorderColor: BorderSubtle,
                    TextColor: TextPrimary),
                Hovered = new UiVisualStateStyle(
                    BorderColor: TextSecondary),
                Focused = new UiVisualStateStyle(
                    Background: UiBrush.Solid(BgInput),
                    BorderColor: BorderFocus),
                Disabled = new UiVisualStateStyle(
                    Background: UiBrush.Solid(BgDisabled),
                    TextColor: TextMuted,
                    Opacity: 0.65f),
                Padding = UiThickness.Symmetric(8.0f, 5.0f),
                CornerRadius = 4.0f,
                BorderThickness = 1.0f,
                FontRole = UiFontRole.Regular,
                FontSize = 13.0f,
            },
            ["CheckBox"] = new UiInteractiveStyle
            {
                StyleId = "checkbox.default",
                TargetKind = "CheckBox",
                Normal = new UiVisualStateStyle(
                    Background: UiBrush.Solid(BgInput),
                    BorderColor: BorderSubtle,
                    TextColor: TextPrimary),
                Hovered = new UiVisualStateStyle(
                    BorderColor: AccentPrimary),
                Disabled = new UiVisualStateStyle(
                    TextColor: TextMuted,
                    Opacity: 0.65f),
                CornerRadius = 4.0f,
                BorderThickness = 1.5f,
                FontSize = 13.0f,
            },
            ["Slider"] = new UiInteractiveStyle
            {
                StyleId = "slider.default",
                TargetKind = "Slider",
                Normal = new UiVisualStateStyle(
                    Background: UiBrush.Solid(BgInput),
                    BorderColor: BorderSubtle,
                    TextColor: TextPrimary),
                Hovered = new UiVisualStateStyle(
                    BorderColor: AccentPrimary),
                Pressed = new UiVisualStateStyle(
                    BorderColor: AccentHover),
                Disabled = new UiVisualStateStyle(
                    Opacity: 0.55f),
                CornerRadius = 4.0f,
            },
            ["Container"] = new UiInteractiveStyle
            {
                StyleId = "container.default",
                TargetKind = "Container",
                Normal = new UiVisualStateStyle(
                    Background: UiBrush.None,
                    BorderColor: UiColor.Transparent,
                    TextColor: TextPrimary),
                Padding = UiThickness.Zero,
                CornerRadius = 0.0f,
                BorderThickness = 0.0f,
            },
            ["ProgressBar"] = new UiInteractiveStyle
            {
                StyleId = "progress.default",
                TargetKind = "ProgressBar",
                Normal = new UiVisualStateStyle(
                    Background: UiBrush.Solid(BgInput),
                    BorderColor: BorderSubtle,
                    TextColor: TextPrimary),
                CornerRadius = 4.0f,
                BorderThickness = 1.0f,
            },
        };
    }
}
