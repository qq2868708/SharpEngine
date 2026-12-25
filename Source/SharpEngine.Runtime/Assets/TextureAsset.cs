using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpEngine.Assets;

public enum TextureColorSpace : uint
{
    Linear = 0,
    Srgb = 1,
}

public enum TextureWrapMode : uint
{
    Repeat = 0,
    ClampToEdge = 1,
    MirroredRepeat = 2,
}

public enum TextureFilterMode : uint
{
    Linear = 0,
    Nearest = 1,
}

/// <summary>Canonical runtime representation of a .stexture asset (schema v1) or synthesized legacy raw image texture.</summary>
public sealed class TextureAsset
{
    public const int CurrentSchemaVersion = 1;
    public const string SchemaUri = "https://sharpengine.dev/schemas/texture-v1.json";

    private static readonly HashSet<string> SupportedImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png",
        ".tga",
        ".jpg",
        ".jpeg",
        ".bmp",
    };

    private static readonly string[] RequiredFields =
    [
        "schemaVersion",
        "kind",
        "assetId",
        "name",
        "sourcePath",
    ];

    private static readonly string[] OptionalFields =
    [
        "$schema",
        "sourceSha256",
        "colorSpace",
        "wrapU",
        "wrapV",
        "filter",
        "generateMipmaps",
    ];

    public TextureAsset(
        string AssetId,
        string Name,
        string SourcePath,
        TextureColorSpace ColorSpace = TextureColorSpace.Srgb,
        TextureWrapMode WrapU = TextureWrapMode.Repeat,
        TextureWrapMode WrapV = TextureWrapMode.Repeat,
        TextureFilterMode Filter = TextureFilterMode.Linear,
        bool GenerateMipmaps = true,
        string? SourceSha256 = null,
        bool IsLegacyRawImage = false)
    {
        this.AssetId = RequireText(AssetId, nameof(AssetId));
        this.Name = RequireText(Name, nameof(Name));
        this.SourcePath = ValidateSourcePath(SourcePath, this.AssetId);
        this.ColorSpace = ColorSpace;
        this.WrapU = WrapU;
        this.WrapV = WrapV;
        this.Filter = Filter;
        this.GenerateMipmaps = GenerateMipmaps;
        this.SourceSha256 = ValidateOptionalSha256(SourceSha256, this.AssetId);
        this.IsLegacyRawImage = IsLegacyRawImage;
    }

    public string AssetId
    {
        get;
    }

    public string Name
    {
        get;
    }

    /// <summary>Image path relative to the owning Engine/Project/Plugin Content directory.</summary>
    public string SourcePath
    {
        get;
    }

    public TextureColorSpace ColorSpace
    {
        get;
    }

    public TextureWrapMode WrapU
    {
        get;
    }

    public TextureWrapMode WrapV
    {
        get;
    }

    public TextureFilterMode Filter
    {
        get;
    }

    public bool GenerateMipmaps
    {
        get;
    }

    public string? SourceSha256
    {
        get;
    }

    public bool IsLegacyRawImage
    {
        get;
    }

    public static bool IsSupportedImageExtension(string PathOrExtension)
    {
        if (string.IsNullOrWhiteSpace(PathOrExtension))
        {
            return false;
        }
        var Extension = PathOrExtension.StartsWith('.')
            ? PathOrExtension
            : Path.GetExtension(PathOrExtension);
        return SupportedImageExtensions.Contains(Extension);
    }

    public static bool IsDescriptorPath(string FilePath)
    {
        return !string.IsNullOrWhiteSpace(FilePath) &&
            FilePath.EndsWith(".stexture", StringComparison.OrdinalIgnoreCase);
    }

    public JsonObject ToJson()
    {
        var Result = new JsonObject
        {
            ["$schema"] = SchemaUri,
            ["schemaVersion"] = CurrentSchemaVersion,
            ["kind"] = "texture",
            ["assetId"] = AssetId,
            ["name"] = Name,
            ["sourcePath"] = SourcePath,
            ["colorSpace"] = ColorSpace == TextureColorSpace.Srgb ? "sRGB" : "Linear",
            ["wrapU"] = WrapU.ToString(),
            ["wrapV"] = WrapV.ToString(),
            ["filter"] = Filter.ToString(),
            ["generateMipmaps"] = GenerateMipmaps,
        };
        if (SourceSha256 is not null)
        {
            Result["sourceSha256"] = SourceSha256;
        }
        return Result;
    }

    public string Serialize(bool Indented = true)
    {
        return ToJson().ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = Indented,
        });
    }

    public static TextureAsset Parse(string Json, string Source = "<memory>")
    {
        try
        {
            using var Syntax = JsonDocument.Parse(Json);
            EnsureNoDuplicateProperties(Syntax.RootElement);
            var Parsed = JsonNode.Parse(Json) as JsonObject;
            if (Parsed is null)
            {
                throw new InvalidDataException("Texture root must be a JSON object");
            }
            ValidateFields(Parsed);

            var VersionNode = Parsed["schemaVersion"] as JsonValue;
            var Version = 0;
            if (VersionNode is null || !VersionNode.TryGetValue(out Version) || Version != CurrentSchemaVersion)
            {
                throw new InvalidDataException("Unsupported texture schema");
            }

            var Kind = RequiredString(Parsed, "kind");
            if (!string.Equals(Kind, "texture", StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Unsupported texture kind '{Kind}'");
            }

            var AssetId = RequiredString(Parsed, "assetId");
            var Name = RequiredString(Parsed, "name");
            var SourcePath = RequiredString(Parsed, "sourcePath");
            var SourceSha256 = OptionalString(Parsed, "sourceSha256");
            var ColorSpace = ParseColorSpace(OptionalString(Parsed, "colorSpace"));
            var WrapU = ParseWrapMode(OptionalString(Parsed, "wrapU"), "wrapU");
            var WrapV = ParseWrapMode(OptionalString(Parsed, "wrapV"), "wrapV");
            var Filter = ParseFilterMode(OptionalString(Parsed, "filter"));
            var GenerateMipmaps = ParseOptionalBool(Parsed, "generateMipmaps", true);

            return new TextureAsset(
                AssetId,
                Name,
                SourcePath,
                ColorSpace,
                WrapU,
                WrapV,
                Filter,
                GenerateMipmaps,
                SourceSha256,
                IsLegacyRawImage: false);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception Error) when (Error is JsonException or
            InvalidOperationException or FormatException or ArgumentException or
            OverflowException)
        {
            throw new InvalidDataException($"Invalid texture asset '{Source}': {Error.Message}", Error);
        }
    }

    public string ResolveImagePath(AssetRegistry Registry, AssetDescriptor Descriptor)
    {
        ArgumentNullException.ThrowIfNull(Registry);
        ArgumentNullException.ThrowIfNull(Descriptor);

        string? FullPath;
        if (IsLegacyRawImage)
        {
            FullPath = Registry.ResolvePath(Descriptor);
        }
        else
        {
            var TempDescriptor = new AssetDescriptor
            {
                Id = Descriptor.Id,
                Type = Descriptor.Type,
                Name = Descriptor.Name,
                RelativePath = SourcePath,
                Source = Descriptor.Source,
                OwnerId = Descriptor.OwnerId,
            };
            FullPath = Registry.ResolvePath(TempDescriptor);
        }

        if (FullPath is null || !File.Exists(FullPath))
        {
            throw new FileNotFoundException(
                $"Texture image file was not found for asset '{AssetId}': '{SourcePath}'",
                FullPath ?? SourcePath);
        }

        if (SourceSha256 is not null)
        {
            using var Stream = File.OpenRead(FullPath);
            var ActualHash = Convert.ToHexString(SHA256.HashData(Stream));
            if (!string.Equals(ActualHash, SourceSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Texture sourceSha256 hash mismatch for asset '{AssetId}'");
            }
        }

        return FullPath;
    }

    public string ComputeGpuContentHash(DecodedImageData Image)
    {
        ArgumentNullException.ThrowIfNull(Image);
        var Prefix = Encoding.UTF8.GetBytes(
            $"SharpEngine.GpuTexture|1|{Image.Width}|{Image.Height}|{(uint)ColorSpace}|{(uint)WrapU}|{(uint)WrapV}|{(uint)Filter}|{(GenerateMipmaps ? 1 : 0)}|");
        using var Hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Hasher.AppendData(Prefix);
        Hasher.AppendData(Image.RgbaPixels);
        return Convert.ToHexString(Hasher.GetCurrentHash());
    }

    private static string RequireText(string Value, string ParameterName)
    {
        if (string.IsNullOrWhiteSpace(Value))
        {
            throw new ArgumentException("A non-empty value is required", ParameterName);
        }
        return Value.Trim();
    }

    private static string ValidateSourcePath(string PathValue, string AssetId)
    {
        if (string.IsNullOrWhiteSpace(PathValue))
        {
            throw new InvalidDataException($"Texture '{AssetId}' requires sourcePath");
        }
        var Trimmed = PathValue.Trim();
        if (Path.IsPathRooted(Trimmed) || Trimmed.StartsWith('/') || Trimmed.Contains('\\') ||
            Trimmed.Any(Character => char.IsControl(Character) || "<>:\"|?*".Contains(Character)))
        {
            throw new InvalidDataException($"Texture '{AssetId}' has an invalid sourcePath '{Trimmed}'");
        }
        var Segments = Trimmed.Split('/');
        if (Segments.Any(Segment => Segment.Length == 0 || Segment is "." or ".."))
        {
            throw new InvalidDataException($"Texture '{AssetId}' sourcePath must remain canonical under Content");
        }
        if (!IsSupportedImageExtension(Trimmed))
        {
            throw new InvalidDataException(
                $"Texture '{AssetId}' sourcePath must reference a supported image (.png/.tga/.jpg/.jpeg/.bmp)");
        }
        return Trimmed;
    }

    private static string? ValidateOptionalSha256(string? Value, string AssetId)
    {
        if (string.IsNullOrWhiteSpace(Value))
        {
            return null;
        }
        var Trimmed = Value.Trim();
        if (Trimmed.Length != 64 || Trimmed.Any(Character => !Uri.IsHexDigit(Character)))
        {
            throw new InvalidDataException($"Texture '{AssetId}' has an invalid sourceSha256");
        }
        return Trimmed.ToUpperInvariant();
    }

    private static void ValidateFields(JsonObject Root)
    {
        foreach (var Field in RequiredFields)
        {
            if (!Root.ContainsKey(Field))
            {
                throw new InvalidDataException($"Texture asset is missing required field '{Field}'");
            }
        }
        foreach (var Pair in Root)
        {
            if (!RequiredFields.Contains(Pair.Key, StringComparer.Ordinal) &&
                !OptionalFields.Contains(Pair.Key, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"Texture asset contains unexpected field '{Pair.Key}'");
            }
        }
    }

    private static string RequiredString(JsonObject Root, string FieldName)
    {
        var Node = Root[FieldName] as JsonValue;
        if (Node is null || Node.GetValueKind() != JsonValueKind.String)
        {
            throw new InvalidDataException($"Texture field '{FieldName}' must be a string");
        }
        var Text = Node.GetValue<string>();
        if (string.IsNullOrWhiteSpace(Text))
        {
            throw new InvalidDataException($"Texture field '{FieldName}' is required");
        }
        return Text.Trim();
    }

    private static string? OptionalString(JsonObject Root, string FieldName)
    {
        var Node = Root[FieldName];
        if (Node is null || Node.GetValueKind() == JsonValueKind.Null)
        {
            return null;
        }
        var Value = Node as JsonValue;
        if (Value is null || Value.GetValueKind() != JsonValueKind.String)
        {
            throw new InvalidDataException($"Texture field '{FieldName}' must be a string or null");
        }
        return Value.GetValue<string>().Trim();
    }

    private static bool ParseOptionalBool(JsonObject Root, string FieldName, bool DefaultValue)
    {
        var Node = Root[FieldName];
        if (Node is null || Node.GetValueKind() == JsonValueKind.Null)
        {
            return DefaultValue;
        }
        var Value = Node as JsonValue;
        if (Value is null || (Value.GetValueKind() != JsonValueKind.True && Value.GetValueKind() != JsonValueKind.False))
        {
            throw new InvalidDataException($"Texture field '{FieldName}' must be a boolean");
        }
        return Value.GetValue<bool>();
    }

    private static TextureColorSpace ParseColorSpace(string? Value)
    {
        if (string.IsNullOrWhiteSpace(Value) || string.Equals(Value, "sRGB", StringComparison.Ordinal))
        {
            return TextureColorSpace.Srgb;
        }
        if (string.Equals(Value, "Linear", StringComparison.Ordinal))
        {
            return TextureColorSpace.Linear;
        }
        throw new InvalidDataException($"Unsupported texture colorSpace '{Value}' (expected sRGB or Linear)");
    }

    private static TextureWrapMode ParseWrapMode(string? Value, string FieldName)
    {
        if (string.IsNullOrWhiteSpace(Value) || string.Equals(Value, "Repeat", StringComparison.Ordinal))
        {
            return TextureWrapMode.Repeat;
        }
        if (string.Equals(Value, "ClampToEdge", StringComparison.Ordinal))
        {
            return TextureWrapMode.ClampToEdge;
        }
        if (string.Equals(Value, "MirroredRepeat", StringComparison.Ordinal))
        {
            return TextureWrapMode.MirroredRepeat;
        }
        throw new InvalidDataException($"Unsupported texture {FieldName} '{Value}'");
    }

    private static TextureFilterMode ParseFilterMode(string? Value)
    {
        if (string.IsNullOrWhiteSpace(Value) || string.Equals(Value, "Linear", StringComparison.Ordinal))
        {
            return TextureFilterMode.Linear;
        }
        if (string.Equals(Value, "Nearest", StringComparison.Ordinal))
        {
            return TextureFilterMode.Nearest;
        }
        throw new InvalidDataException($"Unsupported texture filter '{Value}'");
    }

    private static void EnsureNoDuplicateProperties(JsonElement Element)
    {
        if (Element.ValueKind == JsonValueKind.Object)
        {
            var Names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var Property in Element.EnumerateObject())
            {
                if (!Names.Add(Property.Name))
                {
                    throw new InvalidDataException($"Duplicate JSON field '{Property.Name}'");
                }
                EnsureNoDuplicateProperties(Property.Value);
            }
        }
        else if (Element.ValueKind == JsonValueKind.Array)
        {
            foreach (var Item in Element.EnumerateArray())
            {
                EnsureNoDuplicateProperties(Item);
            }
        }
    }
}

/// <summary>Loaded texture asset paired with its decoded RGBA8 pixel buffer and deterministic GPU hash.</summary>
public sealed class DecodedTextureAsset
{
    public DecodedTextureAsset(TextureAsset Asset, DecodedImageData Image, string ResolvedImagePath)
    {
        ArgumentNullException.ThrowIfNull(Asset);
        ArgumentNullException.ThrowIfNull(Image);
        this.Asset = Asset;
        this.Image = Image;
        this.ResolvedImagePath = ResolvedImagePath;
        ContentHash = Asset.ComputeGpuContentHash(Image);
        var HashBytes = Convert.FromHexString(ContentHash);
        ResourceIdHigh = BitConverter.ToUInt64(HashBytes, 0);
        ResourceIdLow = BitConverter.ToUInt64(HashBytes, sizeof(ulong));
    }

    public TextureAsset Asset
    {
        get;
    }

    public DecodedImageData Image
    {
        get;
    }

    public string ResolvedImagePath
    {
        get;
    }

    public string ContentHash
    {
        get;
    }

    public ulong ResourceIdHigh
    {
        get;
    }

    public ulong ResourceIdLow
    {
        get;
    }
}
