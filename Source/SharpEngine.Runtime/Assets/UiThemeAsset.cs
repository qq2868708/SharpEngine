using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.UI;

namespace SharpEngine.Assets;

public sealed class UiThemeAsset
{
    public const int CurrentSchemaVersion = 1;
    public const string AssetType = "UiTheme";
    public const string Importer = "SharpEngine.UiThemeJson";
    public const string FileSuffix = ".suitheme";

    private static readonly HashSet<string> AllowedRootFields = new(StringComparer.Ordinal)
    {
        "$schema", "schemaVersion", "name", "colors", "fontSizes", "radii", "spacing",
    };

    private UiThemeAsset(
        string Name,
        IReadOnlyDictionary<string, string> Colors,
        IReadOnlyDictionary<string, float> FontSizes,
        IReadOnlyDictionary<string, float> Radii,
        IReadOnlyDictionary<string, float> Spacing)
    {
        this.Name = Name;
        this.Colors = Colors;
        this.FontSizes = FontSizes;
        this.Radii = Radii;
        this.Spacing = Spacing;
    }

    public string Name
    {
        get;
    }
    public IReadOnlyDictionary<string, string> Colors
    {
        get;
    }
    public IReadOnlyDictionary<string, float> FontSizes
    {
        get;
    }
    public IReadOnlyDictionary<string, float> Radii
    {
        get;
    }
    public IReadOnlyDictionary<string, float> Spacing
    {
        get;
    }

    public static UiThemeAsset CreateDefault(string Name = "Default Theme")
    {
        var Tokens = UiThemeTokens.DefaultDark;
        var Colors = Tokens.Colors.ToDictionary(
            Pair => Pair.Key,
            Pair => UiColorUtilities.ToHex(Pair.Value),
            StringComparer.Ordinal);
        return new UiThemeAsset(
            Name,
            Colors,
            new Dictionary<string, float>(Tokens.FontSizes, StringComparer.Ordinal),
            new Dictionary<string, float>(Tokens.Radii, StringComparer.Ordinal),
            new Dictionary<string, float>(Tokens.Spacing, StringComparer.Ordinal));
    }

    public static UiThemeAsset Create(
        string Name,
        IReadOnlyDictionary<string, string> Colors,
        IReadOnlyDictionary<string, float> FontSizes,
        IReadOnlyDictionary<string, float> Radii,
        IReadOnlyDictionary<string, float> Spacing)
    {
        var Asset = new UiThemeAsset(
            string.IsNullOrWhiteSpace(Name) ? "Theme" : Name.Trim(),
            new Dictionary<string, string>(Colors, StringComparer.Ordinal),
            new Dictionary<string, float>(FontSizes, StringComparer.Ordinal),
            new Dictionary<string, float>(Radii, StringComparer.Ordinal),
            new Dictionary<string, float>(Spacing, StringComparer.Ordinal));
        return Parse(Asset.Serialize());
    }

    public UiThemeTokens ToThemeTokens()
    {
        var Defaults = UiThemeTokens.DefaultDark;
        var MergedColors = new Dictionary<string, UiColor>(Defaults.Colors, StringComparer.Ordinal);
        foreach (var Pair in Colors)
        {
            MergedColors[Pair.Key] = UiColor.Parse(Pair.Value, UiColor.White);
        }

        var MergedFonts = new Dictionary<string, float>(Defaults.FontSizes, StringComparer.Ordinal);
        foreach (var Pair in FontSizes)
        {
            MergedFonts[Pair.Key] = Pair.Value;
        }

        var MergedRadii = new Dictionary<string, float>(Defaults.Radii, StringComparer.Ordinal);
        foreach (var Pair in Radii)
        {
            MergedRadii[Pair.Key] = Pair.Value;
        }

        var MergedSpacing = new Dictionary<string, float>(Defaults.Spacing, StringComparer.Ordinal);
        foreach (var Pair in Spacing)
        {
            MergedSpacing[Pair.Key] = Pair.Value;
        }

        return new UiThemeTokens
        {
            Colors = MergedColors,
            FontSizes = MergedFonts,
            Radii = MergedRadii,
            Spacing = MergedSpacing,
        };
    }

    public JsonObject ToJson()
    {
        var ColorObj = new JsonObject();
        foreach (var Pair in Colors.OrderBy(P => P.Key, StringComparer.Ordinal))
        {
            ColorObj[Pair.Key] = Pair.Value;
        }
        var FontObj = new JsonObject();
        foreach (var Pair in FontSizes.OrderBy(P => P.Key, StringComparer.Ordinal))
        {
            FontObj[Pair.Key] = Pair.Value;
        }
        var RadiiObj = new JsonObject();
        foreach (var Pair in Radii.OrderBy(P => P.Key, StringComparer.Ordinal))
        {
            RadiiObj[Pair.Key] = Pair.Value;
        }
        var SpacingObj = new JsonObject();
        foreach (var Pair in Spacing.OrderBy(P => P.Key, StringComparer.Ordinal))
        {
            SpacingObj[Pair.Key] = Pair.Value;
        }
        return new JsonObject
        {
            ["$schema"] = "https://sharpengine.dev/schemas/ui-theme-v1.json",
            ["schemaVersion"] = CurrentSchemaVersion,
            ["name"] = Name,
            ["colors"] = ColorObj,
            ["fontSizes"] = FontObj,
            ["radii"] = RadiiObj,
            ["spacing"] = SpacingObj,
        };
    }

    public string Serialize(bool Indented = true)
    {
        return ToJson().ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = Indented,
        });
    }

    public static UiThemeAsset Parse(string Json, string Source = "<memory>")
    {
        JsonNode? Node;
        try
        {
            Node = JsonNode.Parse(Json);
        }
        catch (JsonException Exception)
        {
            throw Error("SEUITHEME_JSON_INVALID", Source, Exception.Message);
        }
        var Root = Node as JsonObject;
        if (Root is null)
        {
            throw Error("SEUITHEME_ROOT_INVALID", Source, "Theme root must be a JSON object");
        }
        foreach (var Key in Root.Select(P => P.Key))
        {
            if (!AllowedRootFields.Contains(Key))
            {
                throw Error("SEUITHEME_FIELD_UNKNOWN", Source, $"Unknown theme field '{Key}'");
            }
        }
        var VerNode = Root["schemaVersion"] as JsonValue;
        int Version = 0;
        var HasVersion = VerNode is not null && VerNode.TryGetValue(out Version);
        if (!HasVersion)
        {
            throw Error("SEUITHEME_FIELD_INVALID", Source, "'schemaVersion' requires an integer");
        }
        if (Version != CurrentSchemaVersion)
        {
            throw Error("SEUITHEME_SCHEMA_UNSUPPORTED", Source,
                $"UiTheme schemaVersion must be {CurrentSchemaVersion}, got {Version}");
        }
        var NameNode = Root["name"] as JsonValue;
        string? Name = null;
        var HasName = NameNode is not null && NameNode.TryGetValue(out Name);
        if (!HasName || string.IsNullOrWhiteSpace(Name))
        {
            throw Error("SEUITHEME_FIELD_INVALID", Source, "'name' is required");
        }

        var Colors = ParseColorMap(Root["colors"], Source);
        var FontSizes = ParseScalarMap(Root["fontSizes"], "fontSizes", PositiveRequired: true, Source);
        var Radii = ParseScalarMap(Root["radii"], "radii", PositiveRequired: false, Source);
        var Spacing = ParseScalarMap(Root["spacing"], "spacing", PositiveRequired: false, Source);
        return new UiThemeAsset(Name!.Trim(), Colors, FontSizes, Radii, Spacing);
    }

    public static UiThemeAsset Load(string Path)
    {
        var Full = System.IO.Path.GetFullPath(Path);
        return Parse(File.ReadAllText(Full), Full);
    }

    private static Dictionary<string, string> ParseColorMap(JsonNode? Node, string Source)
    {
        var Map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Node is null)
        {
            return Map;
        }
        var Obj = Node as JsonObject;
        if (Obj is null)
        {
            throw Error("SEUITHEME_FIELD_INVALID", Source, "'colors' must be an object");
        }
        foreach (var Pair in Obj)
        {
            var Val = Pair.Value as JsonValue;
            string? Hex = null;
            var HasHex = !string.IsNullOrWhiteSpace(Pair.Key) && Val is not null && Val.TryGetValue(out Hex);
            if (!HasHex || !IsValidColorHex(Hex))
            {
                throw Error("SEUITHEME_COLOR_INVALID", Source, $"Color token '{Pair.Key}' must be #RRGGBB or #RRGGBBAA");
            }
            Map[Pair.Key.Trim()] = Hex!.Trim();
        }
        return Map;
    }

    private static Dictionary<string, float> ParseScalarMap(JsonNode? Node, string FieldName, bool PositiveRequired, string Source)
    {
        var Map = new Dictionary<string, float>(StringComparer.Ordinal);
        if (Node is null)
        {
            return Map;
        }
        var Obj = Node as JsonObject;
        if (Obj is null)
        {
            throw Error("SEUITHEME_FIELD_INVALID", Source, $"'{FieldName}' must be an object");
        }
        foreach (var Pair in Obj)
        {
            var Val = Pair.Value as JsonValue;
            double Num = 0.0;
            var HasNum = !string.IsNullOrWhiteSpace(Pair.Key) && Val is not null && Val.TryGetValue(out Num);
            if (!HasNum || !double.IsFinite(Num))
            {
                throw Error("SEUITHEME_FIELD_INVALID", Source, $"Token '{Pair.Key}' in '{FieldName}' must be a finite number");
            }
            if ((PositiveRequired && Num <= 0.0) || (!PositiveRequired && Num < 0.0))
            {
                throw Error("SEUITHEME_FIELD_INVALID", Source, $"Token '{Pair.Key}' in '{FieldName}' out of range");
            }
            Map[Pair.Key.Trim()] = (float)Num;
        }
        return Map;
    }

    internal static bool IsValidColorHex(string? Text)
    {
        if (string.IsNullOrWhiteSpace(Text))
        {
            return false;
        }
        var Trimmed = Text.Trim();
        if (!Trimmed.StartsWith("#", StringComparison.Ordinal))
        {
            return false;
        }
        var Hex = Trimmed[1..];
        if (Hex.Length != 6 && Hex.Length != 8)
        {
            return false;
        }
        return uint.TryParse(Hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _);
    }

    private static InvalidDataException Error(string Code, string Source, string Message)
    {
        return new InvalidDataException($"{Code}: {Source}: {Message}");
    }
}
