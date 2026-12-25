using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Audio;

namespace SharpEngine.Assets;

public enum AudioLoadMode : uint
{
    DecompressOnLoad = 0,
    CompressedInMemory = 1,
    Stream = 2,
}

/// <summary>Canonical runtime representation of a .saudio asset (schema v1) or synthesized legacy raw WAV/OGG audio.</summary>
public sealed class AudioClipAsset
{
    public const int CurrentSchemaVersion = 1;
    public const string SchemaUri = "https://sharpengine.dev/schemas/audio-v1.json";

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
        "defaultBus",
        "defaultVolume",
        "defaultLoop",
        "loadMode",
    ];

    public AudioClipAsset(
        string AssetId,
        string Name,
        string SourcePath,
        AudioBus DefaultBus = AudioBus.Sfx,
        float DefaultVolume = 1.0f,
        bool DefaultLoop = false,
        AudioLoadMode LoadMode = AudioLoadMode.DecompressOnLoad,
        string? SourceSha256 = null,
        bool IsLegacyRawAudio = false)
    {
        this.AssetId = RequireText(AssetId, nameof(AssetId));
        this.Name = RequireText(Name, nameof(Name));
        this.SourcePath = ValidateSourcePath(SourcePath, this.AssetId);
        if (!Enum.IsDefined(DefaultBus))
        {
            throw new InvalidDataException($"Audio '{this.AssetId}' has unsupported defaultBus '{DefaultBus}'");
        }
        if (!float.IsFinite(DefaultVolume) || DefaultVolume < 0.0f || DefaultVolume > 1.0f)
        {
            throw new InvalidDataException($"Audio '{this.AssetId}' defaultVolume must be finite and within [0, 1]");
        }
        if (!Enum.IsDefined(LoadMode))
        {
            throw new InvalidDataException($"Audio '{this.AssetId}' has unsupported loadMode '{LoadMode}'");
        }

        this.DefaultBus = DefaultBus;
        this.DefaultVolume = DefaultVolume;
        this.DefaultLoop = DefaultLoop;
        this.LoadMode = LoadMode;
        this.SourceSha256 = ValidateOptionalSha256(SourceSha256, this.AssetId);
        this.IsLegacyRawAudio = IsLegacyRawAudio;
    }

    public string AssetId
    {
        get;
    }

    public string Name
    {
        get;
    }

    /// <summary>Audio path relative to the owning Engine/Project/Plugin Content directory.</summary>
    public string SourcePath
    {
        get;
    }

    public AudioBus DefaultBus
    {
        get;
    }

    public float DefaultVolume
    {
        get;
    }

    public bool DefaultLoop
    {
        get;
    }

    public AudioLoadMode LoadMode
    {
        get;
    }

    public string? SourceSha256
    {
        get;
    }

    public bool IsLegacyRawAudio
    {
        get;
    }

    public static bool IsSupportedAudioExtension(string PathOrExtension)
    {
        if (string.IsNullOrWhiteSpace(PathOrExtension))
        {
            return false;
        }
        var Extension = PathOrExtension.StartsWith('.')
            ? PathOrExtension
            : Path.GetExtension(PathOrExtension);
        return string.Equals(Extension, ".wav", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Extension, ".ogg", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsDescriptorPath(string FilePath)
    {
        return !string.IsNullOrWhiteSpace(FilePath) &&
            FilePath.EndsWith(".saudio", StringComparison.OrdinalIgnoreCase);
    }

    public JsonObject ToJson()
    {
        var Result = new JsonObject
        {
            ["$schema"] = SchemaUri,
            ["schemaVersion"] = CurrentSchemaVersion,
            ["kind"] = "audio",
            ["assetId"] = AssetId,
            ["name"] = Name,
            ["sourcePath"] = SourcePath,
            ["defaultBus"] = DefaultBus.ToString(),
            ["defaultVolume"] = DefaultVolume,
            ["defaultLoop"] = DefaultLoop,
            ["loadMode"] = LoadMode.ToString(),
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

    public static AudioClipAsset Parse(string Json, string Source = "<memory>")
    {
        try
        {
            using var Syntax = JsonDocument.Parse(Json);
            EnsureNoDuplicateProperties(Syntax.RootElement);
            var Parsed = JsonNode.Parse(Json) as JsonObject;
            if (Parsed is null)
            {
                throw new InvalidDataException("Audio root must be a JSON object");
            }
            ValidateFields(Parsed);

            var VersionNode = Parsed["schemaVersion"] as JsonValue;
            var Version = 0;
            var HasVersion = VersionNode is not null && VersionNode.TryGetValue(out Version);
            if (!HasVersion || Version != CurrentSchemaVersion)
            {
                throw new InvalidDataException("Unsupported audio schema");
            }

            var Kind = RequiredString(Parsed, "kind");
            if (!string.Equals(Kind, "audio", StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Unsupported audio kind '{Kind}'");
            }

            var AssetId = RequiredString(Parsed, "assetId");
            var Name = RequiredString(Parsed, "name");
            var SourcePath = RequiredString(Parsed, "sourcePath");
            var SourceSha256 = OptionalString(Parsed, "sourceSha256");
            var DefaultBus = ParseBus(OptionalString(Parsed, "defaultBus"));
            var DefaultVolume = ParseOptionalFloat(Parsed, "defaultVolume", 1.0f);
            var DefaultLoop = ParseOptionalBool(Parsed, "defaultLoop", false);
            var LoadMode = ParseLoadMode(OptionalString(Parsed, "loadMode"));

            return new AudioClipAsset(
                AssetId,
                Name,
                SourcePath,
                DefaultBus,
                DefaultVolume,
                DefaultLoop,
                LoadMode,
                SourceSha256,
                IsLegacyRawAudio: false);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception Error) when (Error is JsonException or
            InvalidOperationException or FormatException or ArgumentException or
            OverflowException)
        {
            throw new InvalidDataException($"Invalid audio asset '{Source}': {Error.Message}", Error);
        }
    }

    public string ResolveAudioPath(AssetRegistry Registry, AssetDescriptor Descriptor)
    {
        ArgumentNullException.ThrowIfNull(Registry);
        ArgumentNullException.ThrowIfNull(Descriptor);

        string? FullPath;
        if (IsLegacyRawAudio)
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
                $"Audio file was not found for asset '{AssetId}': '{SourcePath}'",
                FullPath ?? SourcePath);
        }

        if (SourceSha256 is not null)
        {
            using var Stream = File.OpenRead(FullPath);
            var ActualHash = Convert.ToHexString(SHA256.HashData(Stream));
            if (!string.Equals(ActualHash, SourceSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Audio sourceSha256 hash mismatch for asset '{AssetId}'");
            }
        }

        return FullPath;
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
            throw new InvalidDataException($"Audio '{AssetId}' requires sourcePath");
        }
        var Trimmed = PathValue.Trim();
        if (Path.IsPathRooted(Trimmed) || Trimmed.StartsWith('/') || Trimmed.Contains('\\') ||
            Trimmed.Any(Character => char.IsControl(Character) || "<>:\"|?*".Contains(Character)))
        {
            throw new InvalidDataException($"Audio '{AssetId}' has an invalid sourcePath '{Trimmed}'");
        }
        var Segments = Trimmed.Split('/');
        if (Segments.Any(Segment => Segment.Length == 0 || Segment is "." or ".."))
        {
            throw new InvalidDataException($"Audio '{AssetId}' sourcePath must remain canonical under Content");
        }
        if (!IsSupportedAudioExtension(Trimmed))
        {
            throw new InvalidDataException(
                $"Audio '{AssetId}' sourcePath must reference a supported audio file (.wav, .ogg)");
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
            throw new InvalidDataException($"Audio '{AssetId}' has an invalid sourceSha256");
        }
        return Trimmed.ToUpperInvariant();
    }

    private static void ValidateFields(JsonObject Root)
    {
        foreach (var Field in RequiredFields)
        {
            if (!Root.ContainsKey(Field))
            {
                throw new InvalidDataException($"Audio asset is missing required field '{Field}'");
            }
        }
        foreach (var Pair in Root)
        {
            if (!RequiredFields.Contains(Pair.Key, StringComparer.Ordinal) &&
                !OptionalFields.Contains(Pair.Key, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"Audio asset contains unexpected field '{Pair.Key}'");
            }
        }
    }

    private static string RequiredString(JsonObject Root, string FieldName)
    {
        var Node = Root[FieldName] as JsonValue;
        if (Node is null || Node.GetValueKind() != JsonValueKind.String)
        {
            throw new InvalidDataException($"Audio field '{FieldName}' must be a string");
        }
        var Text = Node.GetValue<string>();
        if (string.IsNullOrWhiteSpace(Text))
        {
            throw new InvalidDataException($"Audio field '{FieldName}' is required");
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
            throw new InvalidDataException($"Audio field '{FieldName}' must be a string or null");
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
            throw new InvalidDataException($"Audio field '{FieldName}' must be a boolean");
        }
        return Value.GetValue<bool>();
    }

    private static float ParseOptionalFloat(JsonObject Root, string FieldName, float DefaultValue)
    {
        var Node = Root[FieldName];
        if (Node is null || Node.GetValueKind() == JsonValueKind.Null)
        {
            return DefaultValue;
        }
        var Value = Node as JsonValue;
        if (Value is null || Value.GetValueKind() != JsonValueKind.Number)
        {
            throw new InvalidDataException($"Audio field '{FieldName}' must be a number");
        }
        return Value.GetValue<float>();
    }

    private static AudioBus ParseBus(string? Value)
    {
        if (string.IsNullOrWhiteSpace(Value) || string.Equals(Value, "Sfx", StringComparison.Ordinal))
        {
            return AudioBus.Sfx;
        }
        if (string.Equals(Value, "Master", StringComparison.Ordinal))
        {
            return AudioBus.Master;
        }
        if (string.Equals(Value, "Music", StringComparison.Ordinal))
        {
            return AudioBus.Music;
        }
        if (string.Equals(Value, "Ui", StringComparison.Ordinal))
        {
            return AudioBus.Ui;
        }
        if (string.Equals(Value, "Voice", StringComparison.Ordinal))
        {
            return AudioBus.Voice;
        }
        throw new InvalidDataException($"Unsupported audio defaultBus '{Value}'");
    }

    private static AudioLoadMode ParseLoadMode(string? Value)
    {
        if (string.IsNullOrWhiteSpace(Value) || string.Equals(Value, "DecompressOnLoad", StringComparison.Ordinal))
        {
            return AudioLoadMode.DecompressOnLoad;
        }
        if (string.Equals(Value, "CompressedInMemory", StringComparison.Ordinal))
        {
            return AudioLoadMode.CompressedInMemory;
        }
        if (string.Equals(Value, "Stream", StringComparison.Ordinal))
        {
            return AudioLoadMode.Stream;
        }
        throw new InvalidDataException($"Unsupported audio loadMode '{Value}'");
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

/// <summary>Loaded audio clip descriptor paired with its decoded PCM samples.</summary>
public sealed class DecodedAudioClipAsset
{
    public DecodedAudioClipAsset(AudioClipAsset Asset, DecodedAudioData Data, string ResolvedAudioPath)
    {
        ArgumentNullException.ThrowIfNull(Asset);
        ArgumentNullException.ThrowIfNull(Data);
        this.Asset = Asset;
        this.Data = Data;
        this.ResolvedAudioPath = ResolvedAudioPath;
    }

    public AudioClipAsset Asset
    {
        get;
    }

    public DecodedAudioData Data
    {
        get;
    }

    public string ResolvedAudioPath
    {
        get;
    }
}
