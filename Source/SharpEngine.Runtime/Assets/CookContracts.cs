using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpEngine.Assets;

/// <summary>One authored metadata or provenance field stripped during Cook.</summary>
public sealed record CookStrippedFieldEntry(string AssetId, string Field, string Reason);

/// <summary>Audit summary of editor modules, unreferenced assets, metadata fields, and source trees omitted by Cook.</summary>
public sealed record CookStrippingReport(
    IReadOnlyList<string> ExcludedEditorModules,
    IReadOnlyList<string> ExcludedUnreferencedAssets,
    IReadOnlyList<CookStrippedFieldEntry> StrippedAssetFields,
    IReadOnlyList<string> ExcludedSourceDirectories);

/// <summary>Deterministic manifest entry for a single cooked asset.</summary>
public sealed record CookedAssetEntry(
    string Id,
    string Type,
    string Source,
    string? Plugin,
    string CookedPath,
    string ContentHash,
    long SizeBytes,
    IReadOnlyList<string> Dependencies);

/// <summary>
/// Versioned Cook output manifest recording reachable asset hashes separately from the
/// Cook input fingerprint and engine version contract.
/// </summary>
public sealed class CookManifest
{
    public const int CurrentSchemaVersion = 1;
    public const string SchemaUri = "https://sharpengine.dev/schemas/cook-manifest-v1.json";

    public CookManifest(
        int SchemaVersion,
        string EngineId,
        string EngineVersion,
        string ProjectId,
        string Platform,
        string Configuration,
        string Target,
        string? StartupWorldId,
        string StartupWorldPath,
        string StartupWorldContentHash,
        string CookInputFingerprint,
        IReadOnlyList<string> Roots,
        IReadOnlyList<CookedAssetEntry> Assets,
        CookStrippingReport StrippingReport)
    {
        if (SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"SECOOK_SCHEMA_UNSUPPORTED: Unsupported cook-manifest schemaVersion {SchemaVersion}");
        }
        this.SchemaVersion = SchemaVersion;
        this.EngineId = RequireNonEmpty(EngineId, nameof(EngineId));
        this.EngineVersion = RequireNonEmpty(EngineVersion, nameof(EngineVersion));
        this.ProjectId = RequireNonEmpty(ProjectId, nameof(ProjectId));
        this.Platform = ValidatePlatform(Platform);
        this.Configuration = ValidateConfiguration(Configuration);
        this.Target = ValidateTarget(Target);
        this.StartupWorldId = string.IsNullOrWhiteSpace(StartupWorldId) ? null : StartupWorldId.Trim();
        this.StartupWorldPath = NormalizeRelativePath(StartupWorldPath, "startupWorldPath");
        this.StartupWorldContentHash = ValidateSha256(StartupWorldContentHash, "startupWorldContentHash");
        this.CookInputFingerprint = ValidateSha256(CookInputFingerprint, "cookInputFingerprint");
        this.Roots = Array.AsReadOnly(Roots
            .Select(Root => RequireNonEmpty(Root, nameof(Roots)))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(Root => Root, StringComparer.Ordinal)
            .ToArray());
        var NormalizedAssets = Assets
            .Select(Entry => Entry with
            {
                Id = RequireNonEmpty(Entry.Id, nameof(Entry.Id)),
                Type = RequireNonEmpty(Entry.Type, nameof(Entry.Type)),
                Source = ValidateAssetSource(Entry.Source),
                Plugin = string.IsNullOrWhiteSpace(Entry.Plugin) ? null : Entry.Plugin.Trim(),
                CookedPath = NormalizeRelativePath(Entry.CookedPath, "cookedPath"),
                ContentHash = ValidateSha256(Entry.ContentHash, "contentHash"),
                SizeBytes = Entry.SizeBytes >= 0
                    ? Entry.SizeBytes
                    : throw new InvalidDataException("SECOOK_MANIFEST_INVALID: sizeBytes cannot be negative"),
                Dependencies = Array.AsReadOnly(Entry.Dependencies
                    .Select(Dependency => RequireNonEmpty(Dependency, nameof(Entry.Dependencies)))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(Dependency => Dependency, StringComparer.Ordinal)
                    .ToArray()),
            })
            .OrderBy(Entry => Entry.Id, StringComparer.Ordinal)
            .ToArray();
        var SeenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var Asset in NormalizedAssets)
        {
            if (!SeenIds.Add(Asset.Id))
            {
                throw new InvalidDataException($"SECOOK_MANIFEST_INVALID: Duplicate cooked asset '{Asset.Id}'");
            }
        }
        this.Assets = Array.AsReadOnly(NormalizedAssets);
        ArgumentNullException.ThrowIfNull(StrippingReport);
        this.StrippingReport = new CookStrippingReport(
            Array.AsReadOnly(StrippingReport.ExcludedEditorModules
                .Distinct(StringComparer.Ordinal)
                .OrderBy(Item => Item, StringComparer.Ordinal)
                .ToArray()),
            Array.AsReadOnly(StrippingReport.ExcludedUnreferencedAssets
                .Distinct(StringComparer.Ordinal)
                .OrderBy(Item => Item, StringComparer.Ordinal)
                .ToArray()),
            Array.AsReadOnly(StrippingReport.StrippedAssetFields
                .OrderBy(Item => Item.AssetId, StringComparer.Ordinal)
                .ThenBy(Item => Item.Field, StringComparer.Ordinal)
                .ToArray()),
            Array.AsReadOnly(StrippingReport.ExcludedSourceDirectories
                .Select(Item => Item.Replace('\\', '/'))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(Item => Item, StringComparer.Ordinal)
                .ToArray()));
    }

    public int SchemaVersion
    {
        get;
    }

    public string EngineId
    {
        get;
    }

    public string EngineVersion
    {
        get;
    }

    public string ProjectId
    {
        get;
    }

    public string Platform
    {
        get;
    }

    public string Configuration
    {
        get;
    }

    public string Target
    {
        get;
    }

    public string? StartupWorldId
    {
        get;
    }

    public string StartupWorldPath
    {
        get;
    }

    public string StartupWorldContentHash
    {
        get;
    }

    public string CookInputFingerprint
    {
        get;
    }

    public IReadOnlyList<string> Roots
    {
        get;
    }

    public IReadOnlyList<CookedAssetEntry> Assets
    {
        get;
    }

    public CookStrippingReport StrippingReport
    {
        get;
    }

    public JsonObject ToJson()
    {
        return new JsonObject
        {
            ["$schema"] = SchemaUri,
            ["schemaVersion"] = SchemaVersion,
            ["engineId"] = EngineId,
            ["engineVersion"] = EngineVersion,
            ["projectId"] = ProjectId,
            ["platform"] = Platform,
            ["configuration"] = Configuration,
            ["target"] = Target,
            ["startupWorldId"] = StartupWorldId,
            ["startupWorldPath"] = StartupWorldPath,
            ["startupWorldContentHash"] = StartupWorldContentHash,
            ["cookInputFingerprint"] = CookInputFingerprint,
            ["roots"] = new JsonArray(Roots.Select(Root => (JsonNode?)JsonValue.Create(Root)).ToArray()),
            ["assets"] = new JsonArray(Assets.Select(Entry => (JsonNode?)new JsonObject
            {
                ["id"] = Entry.Id,
                ["type"] = Entry.Type,
                ["source"] = Entry.Source,
                ["plugin"] = Entry.Plugin,
                ["cookedPath"] = Entry.CookedPath,
                ["contentHash"] = Entry.ContentHash,
                ["sizeBytes"] = Entry.SizeBytes,
                ["dependencies"] = new JsonArray(Entry.Dependencies
                    .Select(Dependency => (JsonNode?)JsonValue.Create(Dependency))
                    .ToArray()),
            }).ToArray()),
            ["strippingReport"] = new JsonObject
            {
                ["excludedEditorModules"] = new JsonArray(StrippingReport.ExcludedEditorModules
                    .Select(Item => (JsonNode?)JsonValue.Create(Item))
                    .ToArray()),
                ["excludedUnreferencedAssets"] = new JsonArray(StrippingReport.ExcludedUnreferencedAssets
                    .Select(Item => (JsonNode?)JsonValue.Create(Item))
                    .ToArray()),
                ["strippedAssetFields"] = new JsonArray(StrippingReport.StrippedAssetFields
                    .Select(Item => (JsonNode?)new JsonObject
                    {
                        ["assetId"] = Item.AssetId,
                        ["field"] = Item.Field,
                        ["reason"] = Item.Reason,
                    })
                    .ToArray()),
                ["excludedSourceDirectories"] = new JsonArray(StrippingReport.ExcludedSourceDirectories
                    .Select(Item => (JsonNode?)JsonValue.Create(Item))
                    .ToArray()),
            },
        };
    }

    public string Serialize(bool Indented = true)
    {
        var Text = ToJson().ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = Indented,
        });
        return Text.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    public static CookManifest Parse(string Json, string Source = "<memory>")
    {
        JsonNode? Parsed;
        try
        {
            using var Syntax = JsonDocument.Parse(Json);
            CheckDuplicates(Syntax.RootElement);
            Parsed = JsonNode.Parse(Json);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (JsonException Exception)
        {
            throw new InvalidDataException(
                $"SECOOK_MANIFEST_INVALID: Invalid cook-manifest '{Source}': {Exception.Message}",
                Exception);
        }

        var Root = Parsed as JsonObject;
        if (Root is null)
        {
            throw new InvalidDataException($"SECOOK_MANIFEST_INVALID: Cook manifest root '{Source}' must be an object");
        }
        RequireExactFields(
            Root,
            ["schemaVersion", "engineId", "engineVersion", "projectId", "platform", "configuration", "target",
                "startupWorldId", "startupWorldPath", "startupWorldContentHash", "cookInputFingerprint", "roots",
                "assets", "strippingReport"],
            ["$schema"]);
        if (Root["$schema"] is { } SchemaNode)
        {
            var SchemaText = RequiredString(SchemaNode, "$schema");
            if (!string.Equals(SchemaText, SchemaUri, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"SECOOK_SCHEMA_UNSUPPORTED: Unexpected cook-manifest $schema '{SchemaText}'");
            }
        }
        var SchemaVersionNode = Root["schemaVersion"] as JsonValue;
        var ParsedVersion = 0;
        if (SchemaVersionNode is null || !SchemaVersionNode.TryGetValue(out ParsedVersion))
        {
            throw new InvalidDataException("SECOOK_MANIFEST_INVALID: schemaVersion must be an integer");
        }
        if (ParsedVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"SECOOK_SCHEMA_UNSUPPORTED: Unsupported cook-manifest schemaVersion {ParsedVersion}");
        }
        var EngineId = RequiredString(Root["engineId"], "engineId");
        var EngineVersion = RequiredString(Root["engineVersion"], "engineVersion");
        var ProjectId = RequiredString(Root["projectId"], "projectId");
        var Platform = RequiredString(Root["platform"], "platform");
        var Configuration = RequiredString(Root["configuration"], "configuration");
        var Target = RequiredString(Root["target"], "target");
        var StartupWorldId = OptionalString(Root["startupWorldId"], "startupWorldId");
        var StartupWorldPath = RequiredString(Root["startupWorldPath"], "startupWorldPath");
        var StartupWorldContentHash = RequiredString(Root["startupWorldContentHash"], "startupWorldContentHash");
        var CookInputFingerprint = RequiredString(Root["cookInputFingerprint"], "cookInputFingerprint");
        var RootsNode = Root["roots"] as JsonArray;
        if (RootsNode is null)
        {
            throw new InvalidDataException("SECOOK_MANIFEST_INVALID: roots must be an array");
        }
        var Roots = RootsNode.Select(Node => RequiredString(Node, "roots[]")).ToArray();

        var AssetsNode = Root["assets"] as JsonArray;
        if (AssetsNode is null)
        {
            throw new InvalidDataException("SECOOK_MANIFEST_INVALID: assets must be an array");
        }
        var Assets = new List<CookedAssetEntry>(AssetsNode.Count);
        foreach (var Item in AssetsNode)
        {
            var AssetObject = Item as JsonObject;
            if (AssetObject is null)
            {
                throw new InvalidDataException("SECOOK_MANIFEST_INVALID: asset entry must be an object");
            }
            RequireExactFields(
                AssetObject,
                ["id", "type", "source", "plugin", "cookedPath", "contentHash", "sizeBytes", "dependencies"],
                []);
            var SizeValue = AssetObject["sizeBytes"] as JsonValue;
            long SizeBytes = 0;
            if (SizeValue is null || !SizeValue.TryGetValue(out SizeBytes))
            {
                throw new InvalidDataException("SECOOK_MANIFEST_INVALID: sizeBytes must be an integer");
            }
            var DepsNode = AssetObject["dependencies"] as JsonArray;
            if (DepsNode is null)
            {
                throw new InvalidDataException("SECOOK_MANIFEST_INVALID: dependencies must be an array");
            }
            var Dependencies = DepsNode.Select(Node => RequiredString(Node, "dependencies[]")).ToArray();
            Assets.Add(new CookedAssetEntry(
                RequiredString(AssetObject["id"], "id"),
                RequiredString(AssetObject["type"], "type"),
                RequiredString(AssetObject["source"], "source"),
                OptionalString(AssetObject["plugin"], "plugin"),
                RequiredString(AssetObject["cookedPath"], "cookedPath"),
                RequiredString(AssetObject["contentHash"], "contentHash"),
                SizeBytes,
                Dependencies));
        }

        var ReportObject = Root["strippingReport"] as JsonObject;
        if (ReportObject is null)
        {
            throw new InvalidDataException("SECOOK_MANIFEST_INVALID: strippingReport must be an object");
        }
        RequireExactFields(
            ReportObject,
            ["excludedEditorModules", "excludedUnreferencedAssets", "strippedAssetFields", "excludedSourceDirectories"],
            []);
        var ExcludedModules = ReadStringArray(ReportObject["excludedEditorModules"], "excludedEditorModules");
        var ExcludedAssets = ReadStringArray(ReportObject["excludedUnreferencedAssets"], "excludedUnreferencedAssets");
        var ExcludedDirs = ReadStringArray(ReportObject["excludedSourceDirectories"], "excludedSourceDirectories");
        var StrippedFieldsNode = ReportObject["strippedAssetFields"] as JsonArray;
        if (StrippedFieldsNode is null)
        {
            throw new InvalidDataException("SECOOK_MANIFEST_INVALID: strippedAssetFields must be an array");
        }
        var StrippedFields = new List<CookStrippedFieldEntry>(StrippedFieldsNode.Count);
        foreach (var Item in StrippedFieldsNode)
        {
            var FieldObject = Item as JsonObject;
            if (FieldObject is null)
            {
                throw new InvalidDataException("SECOOK_MANIFEST_INVALID: strippedAssetFields entry must be an object");
            }
            RequireExactFields(FieldObject, ["assetId", "field", "reason"], []);
            StrippedFields.Add(new CookStrippedFieldEntry(
                RequiredString(FieldObject["assetId"], "assetId"),
                RequiredString(FieldObject["field"], "field"),
                RequiredString(FieldObject["reason"], "reason")));
        }

        return new CookManifest(
            ParsedVersion,
            EngineId,
            EngineVersion,
            ProjectId,
            Platform,
            Configuration,
            Target,
            StartupWorldId,
            StartupWorldPath,
            StartupWorldContentHash,
            CookInputFingerprint,
            Roots,
            Assets,
            new CookStrippingReport(ExcludedModules, ExcludedAssets, StrippedFields, ExcludedDirs));
    }

    private static string[] ReadStringArray(JsonNode? Node, string FieldName)
    {
        var ArrayNode = Node as JsonArray;
        if (ArrayNode is null)
        {
            throw new InvalidDataException($"SECOOK_MANIFEST_INVALID: {FieldName} must be an array");
        }
        return ArrayNode.Select(Item => RequiredString(Item, FieldName + "[]")).ToArray();
    }

    private static void RequireExactFields(JsonObject Value, string[] Required, string[] Optional)
    {
        foreach (var Field in Required)
        {
            if (!Value.ContainsKey(Field))
            {
                throw new InvalidDataException($"SECOOK_MANIFEST_INVALID: Missing field '{Field}'");
            }
        }
        foreach (var Pair in Value)
        {
            if (!Required.Contains(Pair.Key, StringComparer.Ordinal) &&
                !Optional.Contains(Pair.Key, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"SECOOK_MANIFEST_INVALID: Unknown field '{Pair.Key}'");
            }
        }
    }

    private static void CheckDuplicates(JsonElement Element)
    {
        if (Element.ValueKind == JsonValueKind.Object)
        {
            var Names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var Property in Element.EnumerateObject())
            {
                if (!Names.Add(Property.Name))
                {
                    throw new InvalidDataException(
                        $"SECOOK_MANIFEST_INVALID: Duplicate JSON field '{Property.Name}'");
                }
                CheckDuplicates(Property.Value);
            }
        }
        else if (Element.ValueKind == JsonValueKind.Array)
        {
            foreach (var Item in Element.EnumerateArray())
            {
                CheckDuplicates(Item);
            }
        }
    }

    private static string RequiredString(JsonNode? Node, string FieldName)
    {
        if (Node is not JsonValue Value || Value.GetValueKind() != JsonValueKind.String)
        {
            throw new InvalidDataException($"SECOOK_MANIFEST_INVALID: '{FieldName}' must be a string");
        }
        var Text = Value.GetValue<string>();
        if (string.IsNullOrWhiteSpace(Text))
        {
            throw new InvalidDataException($"SECOOK_MANIFEST_INVALID: '{FieldName}' cannot be empty");
        }
        return Text.Trim();
    }

    private static string? OptionalString(JsonNode? Node, string FieldName)
    {
        if (Node is null || Node.GetValueKind() == JsonValueKind.Null)
        {
            return null;
        }
        return RequiredString(Node, FieldName);
    }

    private static string RequireNonEmpty(string? Value, string Name)
    {
        if (string.IsNullOrWhiteSpace(Value))
        {
            throw new InvalidDataException($"SECOOK_MANIFEST_INVALID: '{Name}' is required");
        }
        return Value.Trim();
    }

    private static string ValidatePlatform(string Platform)
    {
        if (!string.Equals(Platform, "Win64", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"SECOOK_MANIFEST_INVALID: Unsupported platform '{Platform}'");
        }
        return Platform;
    }

    private static string ValidateConfiguration(string Configuration)
    {
        if (Configuration is not ("Debug" or "Development" or "Shipping"))
        {
            throw new InvalidDataException(
                $"SECOOK_MANIFEST_INVALID: Unsupported configuration '{Configuration}'");
        }
        return Configuration;
    }

    private static string ValidateTarget(string Target)
    {
        if (Target is not ("Game" or "Server"))
        {
            throw new InvalidDataException($"SECOOK_TARGET_UNSUPPORTED: Unsupported cook target '{Target}'");
        }
        return Target;
    }

    private static string ValidateAssetSource(string Source)
    {
        if (Source is not ("Engine" or "Project"))
        {
            throw new InvalidDataException($"SECOOK_MANIFEST_INVALID: Invalid asset source '{Source}'");
        }
        return Source;
    }

    internal static string NormalizeRelativePath(string RelativePath, string FieldName)
    {
        var Text = RequireNonEmpty(RelativePath, FieldName).Replace('\\', '/');
        if (Path.IsPathRooted(Text) || Text.StartsWith('/') || Text.Contains(':'))
        {
            throw new InvalidDataException($"SECOOK_MANIFEST_INVALID: '{FieldName}' must be relative: {Text}");
        }
        var Segments = Text.Split('/');
        if (Segments.Any(Segment => Segment.Length == 0 || Segment is "." or ".."))
        {
            throw new InvalidDataException(
                $"SECOOK_MANIFEST_INVALID: '{FieldName}' contains invalid segments: {Text}");
        }
        return Text;
    }

    internal static string ValidateSha256(string Value, string FieldName)
    {
        var Text = RequireNonEmpty(Value, FieldName);
        if (Text.Length != 64 || Text.Any(Character => !Uri.IsHexDigit(Character)))
        {
            throw new InvalidDataException($"SECOOK_MANIFEST_INVALID: '{FieldName}' must be 64 hex characters");
        }
        return Text.ToUpperInvariant();
    }
}

/// <summary>Shared detection and runtime integrity checks for cooked standalone project bundles.</summary>
public static class CookBundleRuntime
{
    public static bool IsCookedProject(JsonElement ProjectRootElement) =>
        TryReadCookedDescriptor(ProjectRootElement, out _);

    public static bool TryReadCookedDescriptor(JsonElement ProjectRootElement, out string ManifestRelativePath)
    {
        ManifestRelativePath = string.Empty;
        if (ProjectRootElement.ValueKind != JsonValueKind.Object)
        {
            return false;
        }
        var HasCooked = ProjectRootElement.TryGetProperty("cooked", out var CookedElement);
        if (!HasCooked || CookedElement.ValueKind == JsonValueKind.Null)
        {
            return false;
        }
        if (CookedElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("SECOOK_MANIFEST_INVALID: Project 'cooked' section must be an object");
        }
        var HasSchema = CookedElement.TryGetProperty("schemaVersion", out var SchemaElement);
        if (!HasSchema || SchemaElement.ValueKind != JsonValueKind.Number ||
            !SchemaElement.TryGetInt32(out var SchemaVersion))
        {
            throw new InvalidDataException("SECOOK_MANIFEST_INVALID: cooked.schemaVersion must be an integer");
        }
        if (SchemaVersion != CookManifest.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"SECOOK_SCHEMA_UNSUPPORTED: Unsupported project cooked.schemaVersion {SchemaVersion}");
        }
        var HasManifest = CookedElement.TryGetProperty("manifest", out var ManifestElement);
        if (!HasManifest || ManifestElement.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException("SECOOK_MANIFEST_INVALID: cooked.manifest must be a non-empty relative path");
        }
        var RawPath = ManifestElement.GetString() ?? string.Empty;
        ManifestRelativePath = CookManifest.NormalizeRelativePath(RawPath, "cooked.manifest");
        return true;
    }

    public static string ComputeSha256Hex(byte[] Data) => Convert.ToHexString(SHA256.HashData(Data));

    public static string ComputeFileSha256Hex(string FilePath)
    {
        using var Stream = File.OpenRead(FilePath);
        return Convert.ToHexString(SHA256.HashData(Stream));
    }

    public static CookManifest? VerifyProjectIfCooked(
        string EngineRoot,
        string ProjectRoot,
        string ProjectManifestPath,
        string ExpectedTarget,
        AssetRegistry Assets)
    {
        ArgumentNullException.ThrowIfNull(Assets);
        var FullProjectRoot = Path.GetFullPath(ProjectRoot);
        var FullManifestPath = Path.GetFullPath(ProjectManifestPath);
        using var ProjectDocument = JsonDocument.Parse(File.ReadAllText(FullManifestPath));
        var ProjectRootJson = ProjectDocument.RootElement;
        var IsCooked = TryReadCookedDescriptor(ProjectRootJson, out var RelativeManifestPath);
        if (!IsCooked)
        {
            return null;
        }
        if (ExpectedTarget is not ("Game" or "Server"))
        {
            throw new InvalidDataException(
                $"SECOOK_TARGET_UNSUPPORTED: Target '{ExpectedTarget}' cannot consume a cooked bundle");
        }

        var ProjectId = ProjectRootJson.TryGetProperty("projectId", out var ProjectIdElement) &&
            ProjectIdElement.ValueKind == JsonValueKind.String
                ? ProjectIdElement.GetString() ?? string.Empty
                : string.Empty;
        var CookManifestPath = ResolveUnderRoot(FullProjectRoot, RelativeManifestPath, "cook-manifest");
        if (!File.Exists(CookManifestPath))
        {
            throw new FileNotFoundException(
                $"SECOOK_MANIFEST_MISSING: Cook manifest not found at '{CookManifestPath}'",
                CookManifestPath);
        }

        var Manifest = CookManifest.Parse(File.ReadAllText(CookManifestPath), CookManifestPath);
        if (!string.Equals(Manifest.Target, ExpectedTarget, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"SECOOK_TARGET_MISMATCH: Cooked bundle target is '{Manifest.Target}', expected '{ExpectedTarget}'");
        }
        if (!string.Equals(Manifest.ProjectId, ProjectId, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"SECOOK_MANIFEST_INVALID: Cook manifest projectId '{Manifest.ProjectId}' disagrees with '{ProjectId}'");
        }

        var EngineManifestPath = Path.Combine(Path.GetFullPath(EngineRoot), "engine.json");
        if (!File.Exists(EngineManifestPath))
        {
            throw new InvalidDataException("SECOOK_ENGINE_MISMATCH: Engine manifest is missing");
        }
        using var EngineDocument = JsonDocument.Parse(File.ReadAllText(EngineManifestPath));
        var EngineJson = EngineDocument.RootElement;
        var EngineId = EngineJson.TryGetProperty("engineId", out var EngineIdElement)
            ? EngineIdElement.GetString()
            : null;
        var EngineVersion = EngineJson.TryGetProperty("version", out var EngineVersionElement)
            ? EngineVersionElement.GetString()
            : null;
        if (!string.Equals(Manifest.EngineId, EngineId, StringComparison.Ordinal) ||
            !string.Equals(Manifest.EngineVersion, EngineVersion, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"SECOOK_ENGINE_MISMATCH: Cooked bundle requires {Manifest.EngineId} {Manifest.EngineVersion}, running {EngineId} {EngineVersion}");
        }

        var FirstError = Assets.Diagnostics.FirstOrDefault(Diagnostic => Diagnostic.IsError);
        if (FirstError is not null)
        {
            throw new InvalidDataException($"SECOOK_ASSET_REGISTRY_ERROR: {FirstError.Message}");
        }

        var StartupPath = ResolveUnderRoot(FullProjectRoot, Manifest.StartupWorldPath, "startupWorldPath");
        if (!File.Exists(StartupPath))
        {
            throw new InvalidDataException(
                $"SECOOK_BUNDLE_CORRUPT: Startup world missing from cooked bundle: '{Manifest.StartupWorldPath}'");
        }
        var ActualStartupHash = ComputeFileSha256Hex(StartupPath);
        if (!string.Equals(ActualStartupHash, Manifest.StartupWorldContentHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"SECOOK_CONTENT_HASH_MISMATCH: Startup world contentHash mismatch for '{Manifest.StartupWorldPath}'");
        }

        var ExpectedById = Manifest.Assets.ToDictionary(Entry => Entry.Id, StringComparer.OrdinalIgnoreCase);
        if (Assets.Assets.Count != ExpectedById.Count)
        {
            throw new InvalidDataException(
                $"SECOOK_BUNDLE_CORRUPT: Cooked asset count {Assets.Assets.Count} does not match manifest count {ExpectedById.Count}");
        }
        foreach (var Descriptor in Assets.Assets)
        {
            var HasEntry = ExpectedById.TryGetValue(Descriptor.Id, out var Entry);
            if (!HasEntry || Entry is null)
            {
                throw new InvalidDataException(
                    $"SECOOK_BUNDLE_CORRUPT: Unexpected asset in cooked bundle '{Descriptor.Id}'");
            }
            if (!string.Equals(Descriptor.Id, Entry.Id, StringComparison.Ordinal) ||
                !string.Equals(Descriptor.Type, Entry.Type, StringComparison.Ordinal) ||
                !string.Equals(Descriptor.Source.ToString(), Entry.Source, StringComparison.Ordinal) ||
                !string.Equals(Descriptor.OwnerId, Entry.Plugin, StringComparison.Ordinal) ||
                !string.Equals(Descriptor.RelativePath.Replace('\\', '/'), Entry.CookedPath, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"SECOOK_BUNDLE_CORRUPT: Cooked asset descriptor mismatch for '{Descriptor.Id}'");
            }
            var ResolvedPath = Assets.ResolvePath(Descriptor);
            if (ResolvedPath is null || !File.Exists(ResolvedPath))
            {
                throw new InvalidDataException(
                    $"SECOOK_BUNDLE_CORRUPT: Cooked asset file missing for '{Descriptor.Id}'");
            }
            var ActualLength = new FileInfo(ResolvedPath).Length;
            if (ActualLength != Entry.SizeBytes)
            {
                throw new InvalidDataException(
                    $"SECOOK_CONTENT_HASH_MISMATCH: Size mismatch for cooked asset '{Descriptor.Id}'");
            }
            var ActualHash = ComputeFileSha256Hex(ResolvedPath);
            if (!string.Equals(ActualHash, Entry.ContentHash, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"SECOOK_CONTENT_HASH_MISMATCH: Hash mismatch for cooked asset '{Descriptor.Id}'");
            }
        }

        return Manifest;
    }

    private static string ResolveUnderRoot(string Root, string RelativePath, string Label)
    {
        var FullRoot = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
            Path.DirectorySeparatorChar;
        var FullPath = Path.GetFullPath(Path.Combine(FullRoot,
            RelativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!FullPath.StartsWith(FullRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"SECOOK_MANIFEST_INVALID: {Label} escapes project root: {RelativePath}");
        }
        return FullPath;
    }
}
