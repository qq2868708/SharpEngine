using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SharpEngine.UI;

namespace SharpEngine.Assets;

public sealed record UiStyleShadowData(float OffsetX, float OffsetY, float BlurRadius, string Color);

public sealed record UiStyleStateData
{
    public string? Background
    {
        get;
        init;
    }
    public string? GradientEnd
    {
        get;
        init;
    }
    public float GradientAngle
    {
        get;
        init;
    } = 90.0f;
    public string? ImageAsset
    {
        get;
        init;
    }
    public UiThickness? NineSliceMargins
    {
        get;
        init;
    }
    public string? BorderColor
    {
        get;
        init;
    }
    public string? TextColor
    {
        get;
        init;
    }
    public float? Opacity
    {
        get;
        init;
    }
}

public sealed record UiStylePartData
{
    public string? Background
    {
        get;
        init;
    }
    public string? GradientEnd
    {
        get;
        init;
    }
    public float GradientAngle
    {
        get;
        init;
    } = 90.0f;
    public string? BorderColor
    {
        get;
        init;
    }
    public string? TextColor
    {
        get;
        init;
    }
    public string? CornerRadius
    {
        get;
        init;
    }
    public float? BorderThickness
    {
        get;
        init;
    }
    public float? Size
    {
        get;
        init;
    }
    public float? Opacity
    {
        get;
        init;
    }
    public string? ImageAsset
    {
        get;
        init;
    }
    public UiThickness? NineSliceMargins
    {
        get;
        init;
    }
}

public sealed record UiStylePresetData
{
    public string TargetKind
    {
        get;
        init;
    } = "Panel";
    public UiStyleStateData Normal
    {
        get;
        init;
    } = new();
    public UiStyleStateData? Hovered
    {
        get;
        init;
    }
    public UiStyleStateData? Pressed
    {
        get;
        init;
    }
    public UiStyleStateData? Disabled
    {
        get;
        init;
    }
    public UiStyleStateData? Focused
    {
        get;
        init;
    }
    public UiStyleStateData? Checked
    {
        get;
        init;
    }
    public UiStyleStateData? Selected
    {
        get;
        init;
    }
    public IReadOnlyDictionary<string, UiStylePartData>? Parts
    {
        get;
        init;
    }
    public float? TransitionSeconds
    {
        get;
        init;
    }
    public UiThickness? Padding
    {
        get;
        init;
    }
    public string? CornerRadius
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
    public string? FontSize
    {
        get;
        init;
    }
    public UiStyleShadowData? Shadow
    {
        get;
        init;
    }
}

public sealed class UiStyleAsset
{
    public const int CurrentSchemaVersion = 1;
    public const string AssetType = "UiStyle";
    public const string Importer = "SharpEngine.UiStyleJson";
    public const string FileSuffix = ".suistyle";

    private static readonly Regex PresetIdPattern = new(
        "^[a-zA-Z][a-zA-Z0-9._-]*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> AllowedRootFields = new(StringComparer.Ordinal)
    {
        "$schema", "schemaVersion", "name", "theme", "styles",
    };

    private static readonly HashSet<string> AllowedPresetFields = new(StringComparer.Ordinal)
    {
        "targetKind", "normal", "hovered", "pressed", "disabled", "focused",
        "checked", "selected", "parts",
        "transitionSeconds", "padding", "cornerRadius", "borderThickness",
        "fontRole", "fontSize", "shadow",
    };

    private static readonly HashSet<string> AllowedStateFields = new(StringComparer.Ordinal)
    {
        "background", "gradientEnd", "gradientAngle", "imageAsset",
        "nineSliceMargins", "borderColor", "textColor", "opacity",
    };

    private static readonly HashSet<string> AllowedPartFields = new(StringComparer.Ordinal)
    {
        "background", "gradientEnd", "gradientAngle", "borderColor",
        "textColor", "cornerRadius", "borderThickness", "size",
        "opacity", "imageAsset", "nineSliceMargins",
    };

    private UiStyleAsset(
        string Name,
        string? Theme,
        IReadOnlyDictionary<string, UiStylePresetData> Styles)
    {
        this.Name = Name;
        this.Theme = Theme;
        this.Styles = Styles;
    }

    public string Name
    {
        get;
    }
    public string? Theme
    {
        get;
    }
    public IReadOnlyDictionary<string, UiStylePresetData> Styles
    {
        get;
    }

    public static UiStyleAsset Create(
        string Name,
        string? Theme,
        IReadOnlyDictionary<string, UiStylePresetData> Styles)
    {
        var Asset = new UiStyleAsset(
            string.IsNullOrWhiteSpace(Name) ? "UI Styles" : Name.Trim(),
            string.IsNullOrWhiteSpace(Theme) ? null : Theme.Trim(),
            new Dictionary<string, UiStylePresetData>(Styles, StringComparer.Ordinal));
        return Parse(Asset.Serialize());
    }

    public UiInteractiveStyle? ResolveStyle(string StyleId, UiThemeTokens Tokens)
    {
        UiStylePresetData? Preset;
        if (!Styles.TryGetValue(StyleId, out Preset))
        {
            return null;
        }
        return ToInteractiveStyle(StyleId, Preset, Tokens);
    }

    public static UiInteractiveStyle ToInteractiveStyle(string StyleId, UiStylePresetData Preset, UiThemeTokens Tokens)
    {
        return new UiInteractiveStyle
        {
            StyleId = StyleId,
            TargetKind = Preset.TargetKind,
            Normal = ResolveState(Preset.Normal, Tokens),
            Hovered = Preset.Hovered is null ? null : ResolveState(Preset.Hovered, Tokens),
            Pressed = Preset.Pressed is null ? null : ResolveState(Preset.Pressed, Tokens),
            Disabled = Preset.Disabled is null ? null : ResolveState(Preset.Disabled, Tokens),
            Focused = Preset.Focused is null ? null : ResolveState(Preset.Focused, Tokens),
            Checked = Preset.Checked is null ? null : ResolveState(Preset.Checked, Tokens),
            Selected = Preset.Selected is null ? null : ResolveState(Preset.Selected, Tokens),
            Parts = ResolveParts(Preset.Parts, Tokens),
            TransitionSeconds = Preset.TransitionSeconds ?? 0.08f,
            Padding = Preset.Padding,
            CornerRadius = Preset.CornerRadius is null ? null : Tokens.ResolveRadius(Preset.CornerRadius, 0.0f),
            BorderThickness = Preset.BorderThickness,
            FontRole = Preset.FontRole,
            FontSize = Preset.FontSize is null ? null : Tokens.ResolveFontSize(Preset.FontSize, 14.0f),
            Shadow = Preset.Shadow is null
                ? null
                : new UiShadowSpec(
                    Preset.Shadow.OffsetX,
                    Preset.Shadow.OffsetY,
                    Preset.Shadow.BlurRadius,
                    Tokens.ResolveColor(Preset.Shadow.Color, new UiColor(0, 0, 0, 128))),
        };
    }

    public JsonObject ToJson()
    {
        var StylesObj = new JsonObject();
        foreach (var Pair in Styles.OrderBy(P => P.Key, StringComparer.Ordinal))
        {
            StylesObj[Pair.Key] = SerializePreset(Pair.Value);
        }
        var Root = new JsonObject
        {
            ["$schema"] = "https://sharpengine.dev/schemas/ui-style-v1.json",
            ["schemaVersion"] = CurrentSchemaVersion,
            ["name"] = Name,
        };
        if (!string.IsNullOrWhiteSpace(Theme))
        {
            Root["theme"] = Theme;
        }
        Root["styles"] = StylesObj;
        return Root;
    }

    public string Serialize(bool Indented = true)
    {
        return ToJson().ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = Indented,
        });
    }

    public static UiStyleAsset Parse(string Json, string Source = "<memory>")
    {
        JsonNode? Node;
        try
        {
            Node = JsonNode.Parse(Json);
        }
        catch (JsonException Exception)
        {
            throw Error("SEUISTYLE_JSON_INVALID", Source, Exception.Message);
        }
        var Root = Node as JsonObject;
        if (Root is null)
        {
            throw Error("SEUISTYLE_ROOT_INVALID", Source, "Style root must be a JSON object");
        }
        foreach (var Key in Root.Select(P => P.Key))
        {
            if (!AllowedRootFields.Contains(Key))
            {
                throw Error("SEUISTYLE_FIELD_UNKNOWN", Source, $"Unknown style field '{Key}'");
            }
        }
        var VerVal = Root["schemaVersion"] as JsonValue;
        int Version = 0;
        var HasVersion = VerVal is not null && VerVal.TryGetValue(out Version);
        if (!HasVersion)
        {
            throw Error("SEUISTYLE_FIELD_INVALID", Source, "'schemaVersion' requires an integer");
        }
        if (Version != CurrentSchemaVersion)
        {
            throw Error("SEUISTYLE_SCHEMA_UNSUPPORTED", Source,
                $"UiStyle schemaVersion must be {CurrentSchemaVersion}, got {Version}");
        }
        var Name = (Root["name"] as JsonValue)?.GetValue<string?>()?.Trim();
        if (string.IsNullOrWhiteSpace(Name))
        {
            throw Error("SEUISTYLE_FIELD_INVALID", Source, "'name' is required");
        }
        var Theme = (Root["theme"] as JsonValue)?.GetValue<string?>()?.Trim();
        var StylesNode = Root["styles"] as JsonObject ?? new JsonObject();
        var Styles = new Dictionary<string, UiStylePresetData>(StringComparer.Ordinal);
        foreach (var Pair in StylesNode)
        {
            if (!PresetIdPattern.IsMatch(Pair.Key))
            {
                throw Error("SEUISTYLE_SELECTOR_FORBIDDEN", Source,
                    $"Style preset '{Pair.Key}' must be a direct named preset id without CSS selectors or pseudo-classes");
            }
            var PresetObj = Pair.Value as JsonObject;
            if (PresetObj is null)
            {
                throw Error("SEUISTYLE_FIELD_INVALID", Source, $"Preset '{Pair.Key}' must be an object");
            }
            Styles[Pair.Key] = ParsePreset(PresetObj, Source);
        }
        return new UiStyleAsset(Name, string.IsNullOrWhiteSpace(Theme) ? null : Theme, Styles);
    }

    public static UiStyleAsset Load(string Path)
    {
        var Full = System.IO.Path.GetFullPath(Path);
        return Parse(File.ReadAllText(Full), Full);
    }

    private static UiVisualStateStyle ResolveState(UiStyleStateData Data, UiThemeTokens Tokens)
    {
        var Brush = ResolveBrush(
            Data.Background,
            Data.GradientEnd,
            Data.GradientAngle,
            Data.ImageAsset,
            Data.NineSliceMargins,
            Tokens);
        var FallbackText = Tokens.ResolveColor("text.primary", UiThemeTokens.DefaultDark.Colors["text.primary"]);

        return new UiVisualStateStyle(
            Background: Brush,
            BorderColor: string.IsNullOrWhiteSpace(Data.BorderColor)
                ? null
                : Tokens.ResolveColor(Data.BorderColor, UiColor.Transparent),
            TextColor: string.IsNullOrWhiteSpace(Data.TextColor)
                ? null
                : Tokens.ResolveColor(Data.TextColor, FallbackText),
            Opacity: Data.Opacity);
    }

    private static IReadOnlyDictionary<string, UiPartStyle>? ResolveParts(
        IReadOnlyDictionary<string, UiStylePartData>? Parts,
        UiThemeTokens Tokens)
    {
        if (Parts is null || Parts.Count == 0)
        {
            return null;
        }
        var Result = new Dictionary<string, UiPartStyle>(Parts.Count, StringComparer.Ordinal);
        foreach (var Pair in Parts)
        {
            Result[Pair.Key] = ResolvePart(Pair.Value, Tokens);
        }
        return Result;
    }

    private static UiPartStyle ResolvePart(UiStylePartData Data, UiThemeTokens Tokens)
    {
        var Brush = ResolveBrush(
            Data.Background,
            Data.GradientEnd,
            Data.GradientAngle,
            Data.ImageAsset,
            Data.NineSliceMargins,
            Tokens);
        var FallbackText = Tokens.ResolveColor("text.primary", UiThemeTokens.DefaultDark.Colors["text.primary"]);

        return new UiPartStyle(
            Background: Brush,
            BorderColor: string.IsNullOrWhiteSpace(Data.BorderColor)
                ? null
                : Tokens.ResolveColor(Data.BorderColor, UiColor.Transparent),
            TextColor: string.IsNullOrWhiteSpace(Data.TextColor)
                ? null
                : Tokens.ResolveColor(Data.TextColor, FallbackText),
            CornerRadius: string.IsNullOrWhiteSpace(Data.CornerRadius)
                ? null
                : Tokens.ResolveRadius(Data.CornerRadius, 0.0f),
            BorderThickness: Data.BorderThickness,
            Size: Data.Size,
            Opacity: Data.Opacity);
    }

    private static UiBrush? ResolveBrush(
        string? Background,
        string? GradientEnd,
        float GradientAngle,
        string? ImageAsset,
        UiThickness? NineSliceMargins,
        UiThemeTokens Tokens)
    {
        if (!string.IsNullOrWhiteSpace(ImageAsset))
        {
            var Tint = string.IsNullOrWhiteSpace(Background)
                ? UiColor.White
                : Tokens.ResolveColor(Background, UiColor.White);
            return NineSliceMargins.HasValue
                ? UiBrush.NineSlice(ImageAsset, NineSliceMargins.Value, Tint)
                : UiBrush.Image(ImageAsset, Tint);
        }
        if (!string.IsNullOrWhiteSpace(Background) && !string.IsNullOrWhiteSpace(GradientEnd))
        {
            var Start = Tokens.ResolveColor(Background, UiColor.Transparent);
            var End = Tokens.ResolveColor(GradientEnd, Start);
            return UiBrush.LinearGradient(Start, End, GradientAngle);
        }
        if (!string.IsNullOrWhiteSpace(Background))
        {
            return UiBrush.Solid(Tokens.ResolveColor(Background, UiColor.Transparent));
        }
        return null;
    }

    private static UiStylePresetData ParsePreset(JsonObject Obj, string Source)
    {
        foreach (var Key in Obj.Select(P => P.Key))
        {
            if (!AllowedPresetFields.Contains(Key))
            {
                throw Error("SEUISTYLE_FIELD_UNKNOWN", Source, $"Unknown preset property '{Key}'");
            }
        }
        var TargetKind = (Obj["targetKind"] as JsonValue)?.GetValue<string?>()?.Trim();
        if (string.IsNullOrWhiteSpace(TargetKind))
        {
            throw Error("SEUISTYLE_FIELD_INVALID", Source, "'targetKind' is required on every style preset");
        }
        UiFontRole? FontRole = null;
        var RoleVal = Obj["fontRole"] as JsonValue;
        string? RoleStr = null;
        var HasRoleStr = RoleVal is not null && RoleVal.TryGetValue<string>(out RoleStr);
        if (HasRoleStr)
        {
            UiFontRole ParsedRole;
            if (Enum.TryParse<UiFontRole>(RoleStr, true, out ParsedRole))
            {
                FontRole = ParsedRole;
            }
        }
        return new UiStylePresetData
        {
            TargetKind = TargetKind,
            Normal = ParseState(Obj["normal"] as JsonObject, Source) ?? new UiStyleStateData(),
            Hovered = ParseState(Obj["hovered"] as JsonObject, Source),
            Pressed = ParseState(Obj["pressed"] as JsonObject, Source),
            Disabled = ParseState(Obj["disabled"] as JsonObject, Source),
            Focused = ParseState(Obj["focused"] as JsonObject, Source),
            Checked = ParseState(Obj["checked"] as JsonObject, Source),
            Selected = ParseState(Obj["selected"] as JsonObject, Source),
            Parts = ParseParts(Obj["parts"], Source),
            TransitionSeconds = TryFloat(Obj["transitionSeconds"]),
            Padding = ParseThickness(Obj["padding"], Source),
            CornerRadius = ReadScalarOrString(Obj["cornerRadius"]),
            BorderThickness = TryFloat(Obj["borderThickness"]),
            FontRole = FontRole,
            FontSize = ReadScalarOrString(Obj["fontSize"]),
            Shadow = ParseShadow(Obj["shadow"] as JsonObject),
        };
    }

    private static IReadOnlyDictionary<string, UiStylePartData>? ParseParts(JsonNode? Node, string Source)
    {
        if (Node is null)
        {
            return null;
        }
        var PartsObj = Node as JsonObject;
        if (PartsObj is null)
        {
            throw Error("SEUISTYLE_FIELD_INVALID", Source, "'parts' must be a JSON object");
        }
        if (PartsObj.Count == 0)
        {
            return null;
        }
        var Parts = new Dictionary<string, UiStylePartData>(StringComparer.Ordinal);
        foreach (var Pair in PartsObj)
        {
            if (!PresetIdPattern.IsMatch(Pair.Key))
            {
                throw Error("SEUISTYLE_SELECTOR_FORBIDDEN", Source,
                    $"Style part '{Pair.Key}' must be a valid part identifier");
            }
            var PartObj = Pair.Value as JsonObject;
            if (PartObj is null)
            {
                throw Error("SEUISTYLE_FIELD_INVALID", Source, $"Style part '{Pair.Key}' must be an object");
            }
            Parts[Pair.Key] = ParsePart(PartObj, Source);
        }
        return Parts;
    }

    private static UiStylePartData ParsePart(JsonObject Obj, string Source)
    {
        foreach (var Key in Obj.Select(P => P.Key))
        {
            if (!AllowedPartFields.Contains(Key))
            {
                throw Error("SEUISTYLE_FIELD_UNKNOWN", Source, $"Unknown style part field '{Key}'");
            }
        }
        return new UiStylePartData
        {
            Background = (Obj["background"] as JsonValue)?.GetValue<string?>(),
            GradientEnd = (Obj["gradientEnd"] as JsonValue)?.GetValue<string?>(),
            GradientAngle = TryFloat(Obj["gradientAngle"]) ?? 90.0f,
            BorderColor = (Obj["borderColor"] as JsonValue)?.GetValue<string?>(),
            TextColor = (Obj["textColor"] as JsonValue)?.GetValue<string?>(),
            CornerRadius = ReadScalarOrString(Obj["cornerRadius"]),
            BorderThickness = TryFloat(Obj["borderThickness"]),
            Size = TryFloat(Obj["size"]),
            Opacity = TryFloat(Obj["opacity"]),
            ImageAsset = (Obj["imageAsset"] as JsonValue)?.GetValue<string?>(),
            NineSliceMargins = ParseThickness(Obj["nineSliceMargins"], Source),
        };
    }

    private static UiStyleStateData? ParseState(JsonObject? Obj, string Source)
    {
        if (Obj is null)
        {
            return null;
        }
        foreach (var Key in Obj.Select(P => P.Key))
        {
            if (!AllowedStateFields.Contains(Key))
            {
                throw Error("SEUISTYLE_FIELD_UNKNOWN", Source, $"Unknown style state field '{Key}'");
            }
        }
        return new UiStyleStateData
        {
            Background = (Obj["background"] as JsonValue)?.GetValue<string?>(),
            GradientEnd = (Obj["gradientEnd"] as JsonValue)?.GetValue<string?>(),
            GradientAngle = TryFloat(Obj["gradientAngle"]) ?? 90.0f,
            ImageAsset = (Obj["imageAsset"] as JsonValue)?.GetValue<string?>(),
            NineSliceMargins = ParseThickness(Obj["nineSliceMargins"], Source),
            BorderColor = (Obj["borderColor"] as JsonValue)?.GetValue<string?>(),
            TextColor = (Obj["textColor"] as JsonValue)?.GetValue<string?>(),
            Opacity = TryFloat(Obj["opacity"]),
        };
    }

    private static UiStyleShadowData? ParseShadow(JsonObject? Obj)
    {
        if (Obj is null)
        {
            return null;
        }
        return new UiStyleShadowData(
            TryFloat(Obj["offsetX"]) ?? 0.0f,
            TryFloat(Obj["offsetY"]) ?? 3.0f,
            TryFloat(Obj["blurRadius"]) ?? 6.0f,
            (Obj["color"] as JsonValue)?.GetValue<string?>() ?? "#00000090");
    }

    internal static UiThickness? ParseThickness(JsonNode? Node, string Source)
    {
        if (Node is null)
        {
            return null;
        }
        var ScalarVal = Node as JsonValue;
        var ScalarNum = ScalarVal is not null ? TryFloat(ScalarVal) : null;
        if (ScalarNum.HasValue)
        {
            return UiThickness.All(ScalarNum.Value);
        }
        var Array = Node as JsonArray;
        if (Array is not null && Array.Count == 4)
        {
            return new UiThickness(
                TryFloat(Array[0]) ?? 0.0f,
                TryFloat(Array[1]) ?? 0.0f,
                TryFloat(Array[2]) ?? 0.0f,
                TryFloat(Array[3]) ?? 0.0f);
        }
        var Obj = Node as JsonObject;
        if (Obj is not null)
        {
            return new UiThickness(
                TryFloat(Obj["left"]) ?? 0.0f,
                TryFloat(Obj["top"]) ?? 0.0f,
                TryFloat(Obj["right"]) ?? 0.0f,
                TryFloat(Obj["bottom"]) ?? 0.0f);
        }
        throw Error("SEUISTYLE_FIELD_INVALID", Source, "Thickness must be a number, 4-element array, or {left,top,right,bottom}");
    }

    private static JsonObject SerializePreset(UiStylePresetData Preset)
    {
        var Obj = new JsonObject
        {
            ["targetKind"] = Preset.TargetKind,
            ["normal"] = SerializeState(Preset.Normal),
        };
        if (Preset.Hovered is not null)
        {
            Obj["hovered"] = SerializeState(Preset.Hovered);
        }
        if (Preset.Pressed is not null)
        {
            Obj["pressed"] = SerializeState(Preset.Pressed);
        }
        if (Preset.Disabled is not null)
        {
            Obj["disabled"] = SerializeState(Preset.Disabled);
        }
        if (Preset.Focused is not null)
        {
            Obj["focused"] = SerializeState(Preset.Focused);
        }
        if (Preset.Checked is not null)
        {
            Obj["checked"] = SerializeState(Preset.Checked);
        }
        if (Preset.Selected is not null)
        {
            Obj["selected"] = SerializeState(Preset.Selected);
        }
        if (Preset.Parts is not null && Preset.Parts.Count > 0)
        {
            var PartsObj = new JsonObject();
            foreach (var Pair in Preset.Parts.OrderBy(P => P.Key, StringComparer.Ordinal))
            {
                PartsObj[Pair.Key] = SerializePart(Pair.Value);
            }
            Obj["parts"] = PartsObj;
        }
        if (Preset.TransitionSeconds.HasValue)
        {
            Obj["transitionSeconds"] = Preset.TransitionSeconds.Value;
        }
        if (Preset.Padding.HasValue)
        {
            Obj["padding"] = SerializeThickness(Preset.Padding.Value);
        }
        if (!string.IsNullOrWhiteSpace(Preset.CornerRadius))
        {
            Obj["cornerRadius"] = Preset.CornerRadius;
        }
        if (Preset.BorderThickness.HasValue)
        {
            Obj["borderThickness"] = Preset.BorderThickness.Value;
        }
        if (Preset.FontRole.HasValue)
        {
            Obj["fontRole"] = Preset.FontRole.Value.ToString();
        }
        if (!string.IsNullOrWhiteSpace(Preset.FontSize))
        {
            Obj["fontSize"] = Preset.FontSize;
        }
        if (Preset.Shadow is not null)
        {
            Obj["shadow"] = new JsonObject
            {
                ["offsetX"] = Preset.Shadow.OffsetX,
                ["offsetY"] = Preset.Shadow.OffsetY,
                ["blurRadius"] = Preset.Shadow.BlurRadius,
                ["color"] = Preset.Shadow.Color,
            };
        }
        return Obj;
    }

    private static JsonObject SerializeState(UiStyleStateData State)
    {
        var Obj = new JsonObject();
        if (!string.IsNullOrWhiteSpace(State.Background))
        {
            Obj["background"] = State.Background;
        }
        if (!string.IsNullOrWhiteSpace(State.GradientEnd))
        {
            Obj["gradientEnd"] = State.GradientEnd;
            Obj["gradientAngle"] = State.GradientAngle;
        }
        if (!string.IsNullOrWhiteSpace(State.ImageAsset))
        {
            Obj["imageAsset"] = State.ImageAsset;
        }
        if (State.NineSliceMargins.HasValue)
        {
            Obj["nineSliceMargins"] = SerializeThickness(State.NineSliceMargins.Value);
        }
        if (!string.IsNullOrWhiteSpace(State.BorderColor))
        {
            Obj["borderColor"] = State.BorderColor;
        }
        if (!string.IsNullOrWhiteSpace(State.TextColor))
        {
            Obj["textColor"] = State.TextColor;
        }
        if (State.Opacity.HasValue)
        {
            Obj["opacity"] = State.Opacity.Value;
        }
        return Obj;
    }

    private static JsonObject SerializePart(UiStylePartData Part)
    {
        var Obj = new JsonObject();
        if (!string.IsNullOrWhiteSpace(Part.Background))
        {
            Obj["background"] = Part.Background;
        }
        if (!string.IsNullOrWhiteSpace(Part.GradientEnd))
        {
            Obj["gradientEnd"] = Part.GradientEnd;
            Obj["gradientAngle"] = Part.GradientAngle;
        }
        if (!string.IsNullOrWhiteSpace(Part.BorderColor))
        {
            Obj["borderColor"] = Part.BorderColor;
        }
        if (!string.IsNullOrWhiteSpace(Part.TextColor))
        {
            Obj["textColor"] = Part.TextColor;
        }
        if (!string.IsNullOrWhiteSpace(Part.CornerRadius))
        {
            Obj["cornerRadius"] = Part.CornerRadius;
        }
        if (Part.BorderThickness.HasValue)
        {
            Obj["borderThickness"] = Part.BorderThickness.Value;
        }
        if (Part.Size.HasValue)
        {
            Obj["size"] = Part.Size.Value;
        }
        if (Part.Opacity.HasValue)
        {
            Obj["opacity"] = Part.Opacity.Value;
        }
        if (!string.IsNullOrWhiteSpace(Part.ImageAsset))
        {
            Obj["imageAsset"] = Part.ImageAsset;
        }
        if (Part.NineSliceMargins.HasValue)
        {
            Obj["nineSliceMargins"] = SerializeThickness(Part.NineSliceMargins.Value);
        }
        return Obj;
    }

    internal static JsonArray SerializeThickness(UiThickness T)
    {
        return new JsonArray(T.Left, T.Top, T.Right, T.Bottom);
    }

    private static string? ReadScalarOrString(JsonNode? Node)
    {
        var Val = Node as JsonValue;
        if (Val is null)
        {
            return null;
        }
        string? Str;
        if (Val.TryGetValue<string>(out Str))
        {
            return Str;
        }
        double Num;
        if (Val.TryGetValue<double>(out Num))
        {
            return Num.ToString("0.###", CultureInfo.InvariantCulture);
        }
        return null;
    }

    private static float? TryFloat(JsonNode? Node)
    {
        var Val = Node as JsonValue;
        double Num = 0.0;
        var HasNum = Val is not null && Val.TryGetValue<double>(out Num);
        if (HasNum && double.IsFinite(Num))
        {
            return (float)Num;
        }
        return null;
    }

    private static InvalidDataException Error(string Code, string Source, string Message)
    {
        return new InvalidDataException($"{Code}: {Source}: {Message}");
    }
}
