using System.Globalization;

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
    private static readonly UiThemeTokens Tokens = UiThemeTokens.DefaultDark;

    internal static UiInteractiveStyle Panel
    {
        get;
    } = new()
    {
        StyleId = "panel.default",
        TargetKind = "Panel",
        Normal = new UiVisualStateStyle(
            Background: UiBrush.Solid(Tokens.Colors["bg.panel"]),
            BorderColor: Tokens.Colors["border.subtle"],
            TextColor: Tokens.Colors["text.primary"]),
        Padding = UiThickness.All(10.0f),
        CornerRadius = 6.0f,
        BorderThickness = 1.0f,
    };

    internal static UiInteractiveStyle Text
    {
        get;
    } = new()
    {
        StyleId = "text.default",
        TargetKind = "Text",
        Normal = new UiVisualStateStyle(
            Background: UiBrush.None,
            TextColor: Tokens.Colors["text.primary"]),
        FontRole = UiFontRole.Regular,
        FontSize = 14.0f,
    };

    internal static UiInteractiveStyle Button
    {
        get;
    } = new()
    {
        StyleId = "button.default",
        TargetKind = "Button",
        Normal = new UiVisualStateStyle(
            Background: UiBrush.Solid(Tokens.Colors["bg.elevated"]),
            BorderColor: Tokens.Colors["border.subtle"],
            TextColor: Tokens.Colors["text.primary"]),
        Hovered = new UiVisualStateStyle(
            Background: UiBrush.Solid(Tokens.Colors["bg.hover"]),
            BorderColor: Tokens.Colors["accent.primary"]),
        Pressed = new UiVisualStateStyle(
            Background: UiBrush.Solid(Tokens.Colors["bg.pressed"]),
            BorderColor: Tokens.Colors["accent.hover"]),
        Disabled = new UiVisualStateStyle(
            Background: UiBrush.Solid(Tokens.Colors["bg.disabled"]),
            BorderColor: Tokens.Colors["border.subtle"],
            TextColor: Tokens.Colors["text.muted"],
            Opacity: 0.65f),
        Focused = new UiVisualStateStyle(
            BorderColor: Tokens.Colors["border.focus"]),
        Padding = UiThickness.Symmetric(14.0f, 8.0f),
        CornerRadius = 6.0f,
        BorderThickness = 1.0f,
        FontRole = UiFontRole.Regular,
        FontSize = 14.0f,
        TransitionSeconds = 0.08f,
    };

    internal static UiInteractiveStyle Input
    {
        get;
    } = new()
    {
        StyleId = "input.default",
        TargetKind = "TextInput",
        Normal = new UiVisualStateStyle(
            Background: UiBrush.Solid(Tokens.Colors["bg.input"]),
            BorderColor: Tokens.Colors["border.subtle"],
            TextColor: Tokens.Colors["text.primary"]),
        Hovered = new UiVisualStateStyle(
            BorderColor: Tokens.Colors["text.secondary"]),
        Focused = new UiVisualStateStyle(
            Background: UiBrush.Solid(Tokens.Colors["bg.input"]),
            BorderColor: Tokens.Colors["border.focus"]),
        Disabled = new UiVisualStateStyle(
            Background: UiBrush.Solid(Tokens.Colors["bg.disabled"]),
            TextColor: Tokens.Colors["text.muted"],
            Opacity: 0.65f),
        Padding = UiThickness.Symmetric(8.0f, 5.0f),
        CornerRadius = 4.0f,
        BorderThickness = 1.0f,
        FontRole = UiFontRole.Regular,
        FontSize = 13.0f,
    };

    internal static UiInteractiveStyle CheckBox
    {
        get;
    } = new()
    {
        StyleId = "checkbox.default",
        TargetKind = "CheckBox",
        Normal = new UiVisualStateStyle(
            Background: UiBrush.Solid(Tokens.Colors["bg.input"]),
            BorderColor: Tokens.Colors["border.subtle"],
            TextColor: Tokens.Colors["text.primary"]),
        Hovered = new UiVisualStateStyle(
            BorderColor: Tokens.Colors["accent.primary"]),
        Disabled = new UiVisualStateStyle(
            TextColor: Tokens.Colors["text.muted"],
            Opacity: 0.65f),
        CornerRadius = 4.0f,
        BorderThickness = 1.5f,
        FontSize = 13.0f,
    };

    internal static UiInteractiveStyle Slider
    {
        get;
    } = new()
    {
        StyleId = "slider.default",
        TargetKind = "Slider",
        Normal = new UiVisualStateStyle(
            Background: UiBrush.Solid(Tokens.Colors["bg.input"]),
            BorderColor: Tokens.Colors["border.subtle"],
            TextColor: Tokens.Colors["text.primary"]),
        Hovered = new UiVisualStateStyle(
            BorderColor: Tokens.Colors["accent.primary"]),
        Pressed = new UiVisualStateStyle(
            BorderColor: Tokens.Colors["accent.hover"]),
        Disabled = new UiVisualStateStyle(
            Opacity: 0.55f),
        CornerRadius = 4.0f,
    };

    internal static UiInteractiveStyle Container
    {
        get;
    } = new()
    {
        StyleId = "container.default",
        TargetKind = "Container",
        Normal = new UiVisualStateStyle(
            Background: UiBrush.None,
            BorderColor: UiColor.Transparent,
            TextColor: Tokens.Colors["text.primary"]),
        Padding = UiThickness.Zero,
        CornerRadius = 0.0f,
        BorderThickness = 0.0f,
    };

    internal static UiInteractiveStyle ProgressBar
    {
        get;
    } = new()
    {
        StyleId = "progress.default",
        TargetKind = "ProgressBar",
        Normal = new UiVisualStateStyle(
            Background: UiBrush.Solid(Tokens.Colors["bg.input"]),
            BorderColor: Tokens.Colors["border.subtle"],
            TextColor: Tokens.Colors["text.primary"]),
        CornerRadius = 4.0f,
        BorderThickness = 1.0f,
    };

    internal static UiInteractiveStyle ResolveForKind(string Kind)
    {
        return Kind switch
        {
            "Button" => Button,
            "TextInput" or "NumberInput" or "Select" or "ColorPicker" => Input,
            "CheckBox" => CheckBox,
            "Slider" => Slider,
            "ProgressBar" => ProgressBar,
            "Text" => Text,
            "Canvas" or "Overlay" or "HorizontalStack" or "VerticalStack" or "ScrollView" or "WrapStack" or "UniformGrid" or "SplitPanel" or "Slot" or "Image" => Container,
            _ => Panel,
        };
    }
}
