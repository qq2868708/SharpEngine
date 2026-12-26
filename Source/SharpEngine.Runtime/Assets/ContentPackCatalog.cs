using System.IO.Compression;
using System.Text.Json;

namespace SharpEngine.Assets;

public enum ContentPackKind
{
    Content,
    Feature,
}

public enum ContentPackSourceKind
{
    Directory,
    Archive,
}

public sealed record ContentPackDescriptor(
    string Id,
    string DisplayName,
    string Version,
    string Category,
    ContentPackKind Kind,
    ContentPackSourceKind SourceKind,
    string SourcePath,
    string TargetSubdirectory,
    string Description,
    IReadOnlyList<string> Tags,
    int AssetCount,
    string? CoverImagePath,
    string? DefaultWorldAssetId);

internal sealed record ContentPackManifestData(
    ContentPackDescriptor Descriptor,
    string ContentRootRelative,
    string AssetsManifestRelative,
    string ArchiveRootPrefix);

/// <summary>Discovers and inspects SharpEngine directory and archive (.spack/.zip) content packs.</summary>
public static class ContentPackCatalog
{
    public const string StarterContentPackId = "starter-content";
    public const int PackManifestSchemaVersion = 1;
    public const int AssetsManifestSchemaVersion = 2;

    private const string PackManifestFileName = "pack.json";
    private const string DefaultContentRoot = "Content";
    private const string DefaultAssetsManifest = "assets.json";

    private static readonly string[] SupportedArchiveExtensions =
    [
        ".spack",
        ".zip",
    ];

    private static readonly string[] DefaultCoverFileNames =
    [
        "cover.png",
        "cover.jpg",
        "cover.jpeg",
        "cover.tga",
    ];

    public static IReadOnlyList<ContentPackDescriptor> Discover(string EngineRoot)
    {
        if (string.IsNullOrWhiteSpace(EngineRoot))
        {
            return Array.Empty<ContentPackDescriptor>();
        }

        string PacksRoot;
        try
        {
            PacksRoot = Path.Combine(Path.GetFullPath(EngineRoot), "ContentPacks");
        }
        catch (Exception Error) when (Error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Array.Empty<ContentPackDescriptor>();
        }

        if (!Directory.Exists(PacksRoot))
        {
            return Array.Empty<ContentPackDescriptor>();
        }

        var DiscoveredById = new Dictionary<string, ContentPackDescriptor>(StringComparer.OrdinalIgnoreCase);

        var Directories = Directory.GetDirectories(PacksRoot, "*", SearchOption.TopDirectoryOnly)
            .OrderBy(DirectoryPath => DirectoryPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var DirectoryPath in Directories)
        {
            var PackManifestPath = Path.Combine(DirectoryPath, PackManifestFileName);
            if (!File.Exists(PackManifestPath))
            {
                continue;
            }

            try
            {
                var Metadata = InspectDirectoryInternal(DirectoryPath);
                if (!DiscoveredById.ContainsKey(Metadata.Descriptor.Id))
                {
                    DiscoveredById.Add(Metadata.Descriptor.Id, Metadata.Descriptor);
                }
            }
            catch (Exception Error) when (Error is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
            {
            }
        }

        var ArchiveFiles = Directory.GetFiles(PacksRoot, "*", SearchOption.TopDirectoryOnly)
            .Where(FilePath => IsSupportedArchivePath(FilePath))
            .OrderBy(FilePath => FilePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var ArchivePath in ArchiveFiles)
        {
            try
            {
                var Descriptor = InspectArchive(ArchivePath);
                if (!DiscoveredById.ContainsKey(Descriptor.Id))
                {
                    DiscoveredById.Add(Descriptor.Id, Descriptor);
                }
            }
            catch (Exception Error) when (Error is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
            {
            }
        }

        var Results = DiscoveredById.Values
            .OrderBy(Pack => GetSortPriority(Pack))
            .ThenBy(Pack => Pack.Kind)
            .ThenBy(Pack => Pack.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(Pack => Pack.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return Results;
    }

    public static ContentPackDescriptor? FindById(string EngineRoot, string PackId)
    {
        if (string.IsNullOrWhiteSpace(EngineRoot) || string.IsNullOrWhiteSpace(PackId))
        {
            return null;
        }

        var TrimmedId = PackId.Trim();
        var Packs = Discover(EngineRoot);
        foreach (var Pack in Packs)
        {
            if (string.Equals(Pack.Id, TrimmedId, StringComparison.OrdinalIgnoreCase))
            {
                return Pack;
            }
        }

        return null;
    }

    public static ContentPackDescriptor InspectArchive(string ArchivePath)
    {
        var Metadata = InspectArchiveInternal(ArchivePath);
        return Metadata.Descriptor;
    }

    internal static ContentPackManifestData InspectDirectoryInternal(string DirectoryPath)
    {
        if (string.IsNullOrWhiteSpace(DirectoryPath))
        {
            throw new InvalidDataException("Content pack directory path is required.");
        }

        var FullDirectoryPath = NormalizeDirectoryPath(DirectoryPath);
        if (!Directory.Exists(FullDirectoryPath))
        {
            throw new InvalidDataException($"Content pack directory was not found: {FullDirectoryPath}");
        }

        var ManifestPath = Path.Combine(FullDirectoryPath, PackManifestFileName);
        if (!File.Exists(ManifestPath))
        {
            throw new InvalidDataException($"Content pack manifest was not found: {ManifestPath}");
        }

        var ManifestJson = File.ReadAllText(ManifestPath);
        var Parsed = ParsePackManifest(ManifestJson, ManifestPath);

        var AssetCount = 0;
        if (!string.IsNullOrWhiteSpace(Parsed.AssetsManifestRelative))
        {
            var AssetsPath = ResolvePathUnderRoot(FullDirectoryPath, Parsed.AssetsManifestRelative, "assetsManifest");
            if (File.Exists(AssetsPath))
            {
                AssetCount = CountAssetsInManifestJson(File.ReadAllText(AssetsPath), AssetsPath);
            }
        }

        var CoverImagePath = ResolveDirectoryCoverImage(FullDirectoryPath, Parsed.CoverImageRelative);

        var Descriptor = new ContentPackDescriptor(
            Parsed.Id,
            Parsed.DisplayName,
            Parsed.Version,
            Parsed.Category,
            Parsed.Kind,
            ContentPackSourceKind.Directory,
            FullDirectoryPath,
            Parsed.TargetSubdirectory,
            Parsed.Description,
            Parsed.Tags,
            AssetCount,
            CoverImagePath,
            Parsed.DefaultWorldAssetId);

        return new ContentPackManifestData(
            Descriptor,
            Parsed.ContentRootRelative,
            Parsed.AssetsManifestRelative,
            string.Empty);
    }

    internal static ContentPackManifestData InspectArchiveInternal(string ArchivePath)
    {
        if (string.IsNullOrWhiteSpace(ArchivePath))
        {
            throw new InvalidDataException("Content pack archive path is required.");
        }

        string FullArchivePath;
        try
        {
            FullArchivePath = Path.GetFullPath(ArchivePath);
        }
        catch (Exception Error) when (Error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidDataException($"Invalid content pack archive path: {ArchivePath}", Error);
        }

        if (!File.Exists(FullArchivePath))
        {
            throw new InvalidDataException($"Content pack archive was not found: {FullArchivePath}");
        }

        try
        {
            using var Archive = ZipFile.OpenRead(FullArchivePath);
            return InspectOpenArchive(Archive, FullArchivePath);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception Error) when (Error is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"Invalid content pack archive '{FullArchivePath}': {Error.Message}", Error);
        }
    }

    internal static ContentPackManifestData InspectOpenArchive(ZipArchive Archive, string FullArchivePath)
    {
        ValidateArchiveEntries(Archive);

        var RootDetection = LocatePackManifestInArchive(Archive);
        var ManifestJson = ReadZipEntryText(RootDetection.ManifestEntry);
        var Parsed = ParsePackManifest(ManifestJson, $"{FullArchivePath}!{RootDetection.ManifestEntry.FullName}");

        var AssetCount = 0;
        if (!string.IsNullOrWhiteSpace(Parsed.AssetsManifestRelative))
        {
            var AssetsEntryPath = RootDetection.RootPrefix + Parsed.AssetsManifestRelative;
            var AssetsEntry = FindArchiveEntry(Archive, AssetsEntryPath);
            if (AssetsEntry is not null)
            {
                AssetCount = CountAssetsInManifestJson(
                    ReadZipEntryText(AssetsEntry),
                    $"{FullArchivePath}!{AssetsEntry.FullName}");
            }
        }

        var Descriptor = new ContentPackDescriptor(
            Parsed.Id,
            Parsed.DisplayName,
            Parsed.Version,
            Parsed.Category,
            Parsed.Kind,
            ContentPackSourceKind.Archive,
            FullArchivePath,
            Parsed.TargetSubdirectory,
            Parsed.Description,
            Parsed.Tags,
            AssetCount,
            CoverImagePath: null,
            Parsed.DefaultWorldAssetId);

        return new ContentPackManifestData(
            Descriptor,
            Parsed.ContentRootRelative,
            Parsed.AssetsManifestRelative,
            RootDetection.RootPrefix);
    }

    internal static void ValidateArchiveEntries(ZipArchive Archive)
    {
        foreach (var Entry in Archive.Entries)
        {
            ValidateArchiveEntryName(Entry.FullName);
        }
    }

    internal static string ValidateArchiveEntryName(string RawEntryName)
    {
        if (string.IsNullOrEmpty(RawEntryName))
        {
            throw new InvalidDataException("Archive contains an empty entry path.");
        }

        if (RawEntryName.IndexOf('\0') >= 0)
        {
            throw new InvalidDataException("Archive entry path contains a null byte.");
        }

        if (RawEntryName.StartsWith('/') || RawEntryName.StartsWith('\\'))
        {
            throw new InvalidDataException($"Archive entry path cannot be rooted: '{RawEntryName}'");
        }

        if (RawEntryName.Contains(':'))
        {
            throw new InvalidDataException($"Archive entry path cannot contain a drive specifier: '{RawEntryName}'");
        }

        if (Path.IsPathRooted(RawEntryName))
        {
            throw new InvalidDataException($"Archive entry path cannot be rooted: '{RawEntryName}'");
        }

        foreach (var Character in RawEntryName)
        {
            if (char.IsControl(Character))
            {
                throw new InvalidDataException($"Archive entry path contains control characters: '{RawEntryName}'");
            }
        }

        var Normalized = RawEntryName.Replace('\\', '/');
        var Trimmed = Normalized.TrimEnd('/');
        if (Trimmed.Length == 0)
        {
            throw new InvalidDataException($"Archive entry path is invalid: '{RawEntryName}'");
        }

        var Segments = Trimmed.Split('/');
        foreach (var Segment in Segments)
        {
            if (Segment.Length == 0 || string.Equals(Segment, "..", StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Archive entry path contains forbidden traversal segment: '{RawEntryName}'");
            }
        }

        return Normalized;
    }

    internal static ZipArchiveEntry? FindArchiveEntry(ZipArchive Archive, string NormalizedPath)
    {
        foreach (var Entry in Archive.Entries)
        {
            var EntryPath = Entry.FullName.Replace('\\', '/');
            if (EntryPath.EndsWith('/'))
            {
                continue;
            }
            if (string.Equals(EntryPath, NormalizedPath, StringComparison.OrdinalIgnoreCase))
            {
                return Entry;
            }
        }

        return null;
    }

    internal static string ReadZipEntryText(ZipArchiveEntry Entry)
    {
        using var Stream = Entry.Open();
        using var Reader = new StreamReader(Stream);
        return Reader.ReadToEnd();
    }

    internal static string NormalizeRelativePath(string RawPath, string FieldName, bool AllowEmpty = false)
    {
        if (string.IsNullOrWhiteSpace(RawPath))
        {
            if (AllowEmpty)
            {
                return string.Empty;
            }
            throw new InvalidDataException($"Content pack field '{FieldName}' must be a non-empty relative path.");
        }

        var Trimmed = RawPath.Trim();
        if (Trimmed.IndexOf('\0') >= 0 || Trimmed.StartsWith('/') || Trimmed.StartsWith('\\') ||
            Trimmed.Contains(':') || Path.IsPathRooted(Trimmed))
        {
            throw new InvalidDataException($"Content pack field '{FieldName}' must be a relative path: '{RawPath}'");
        }

        foreach (var Character in Trimmed)
        {
            if (char.IsControl(Character) || "<>\"|?*".Contains(Character))
            {
                throw new InvalidDataException($"Content pack field '{FieldName}' contains invalid characters: '{RawPath}'");
            }
        }

        var Normalized = Trimmed.Replace('\\', '/').TrimEnd('/');
        if (Normalized.Length == 0)
        {
            if (AllowEmpty)
            {
                return string.Empty;
            }
            throw new InvalidDataException($"Content pack field '{FieldName}' cannot be empty.");
        }

        var Segments = Normalized.Split('/');
        foreach (var Segment in Segments)
        {
            if (Segment.Length == 0 || string.Equals(Segment, ".", StringComparison.Ordinal) ||
                string.Equals(Segment, "..", StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Content pack field '{FieldName}' contains invalid segment: '{RawPath}'");
            }
        }

        return Normalized;
    }

    internal static string ResolvePathUnderRoot(string RootDirectory, string RelativePath, string Label)
    {
        var NormalizedRelative = NormalizeRelativePath(RelativePath, Label);
        var FullRoot = NormalizeDirectoryPath(RootDirectory);
        var RootPrefix = FullRoot + Path.DirectorySeparatorChar;
        var Combined = Path.GetFullPath(Path.Combine(FullRoot, NormalizedRelative.Replace('/', Path.DirectorySeparatorChar)));

        if (!Combined.StartsWith(RootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"{Label} escapes root directory: '{RelativePath}'");
        }

        return Combined;
    }

    internal static string NormalizeDirectoryPath(string DirectoryPath)
    {
        var FullPath = Path.GetFullPath(DirectoryPath);
        return FullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static (ZipArchiveEntry ManifestEntry, string RootPrefix) LocatePackManifestInArchive(ZipArchive Archive)
    {
        ZipArchiveEntry? FlatRootEntry = null;
        var NestedEntries = new List<(ZipArchiveEntry Entry, string FolderName)>();

        foreach (var Entry in Archive.Entries)
        {
            var Normalized = Entry.FullName.Replace('\\', '/');
            if (Normalized.EndsWith('/'))
            {
                continue;
            }

            var Segments = Normalized.Split('/');
            if (Segments.Length == 1 && string.Equals(Segments[0], PackManifestFileName, StringComparison.OrdinalIgnoreCase))
            {
                FlatRootEntry = Entry;
                break;
            }

            if (Segments.Length == 2 &&
                !string.Equals(Segments[0], "__MACOSX", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Segments[1], PackManifestFileName, StringComparison.OrdinalIgnoreCase))
            {
                NestedEntries.Add((Entry, Segments[0]));
            }
        }

        if (FlatRootEntry is not null)
        {
            return (FlatRootEntry, string.Empty);
        }

        if (NestedEntries.Count != 1)
        {
            throw new InvalidDataException("Content pack archive must contain a root pack.json or a single top-level folder containing pack.json.");
        }

        var SingleFolder = NestedEntries[0].FolderName;
        var ExpectedPrefix = SingleFolder + "/";
        foreach (var Entry in Archive.Entries)
        {
            var Normalized = Entry.FullName.Replace('\\', '/');
            var FirstSegment = Normalized.Split('/')[0];
            if (string.Equals(FirstSegment, "__MACOSX", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (!string.Equals(FirstSegment, SingleFolder, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Content pack archive with nested pack.json must have a single top-level folder.");
            }
        }

        return (NestedEntries[0].Entry, ExpectedPrefix);
    }

    private static ParsedPackManifest ParsePackManifest(string Json, string SourceLabel)
    {
        try
        {
            using var Document = JsonDocument.Parse(Json);
            var Root = Document.RootElement;
            if (Root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"Content pack manifest root must be a JSON object: {SourceLabel}");
            }

            var HasSchemaVersion = Root.TryGetProperty("schemaVersion", out var SchemaVersionElement);
            var SchemaVersion = 0;
            var HasValidSchemaInt = HasSchemaVersion && SchemaVersionElement.ValueKind == JsonValueKind.Number &&
                SchemaVersionElement.TryGetInt32(out SchemaVersion);
            if (!HasValidSchemaInt || SchemaVersion != PackManifestSchemaVersion)
            {
                throw new InvalidDataException($"Content pack manifest requires schemaVersion={PackManifestSchemaVersion}: {SourceLabel}");
            }

            var Id = ReadRequiredString(Root, "id", SourceLabel);
            ValidatePackId(Id, SourceLabel);
            var DisplayName = ReadRequiredString(Root, "displayName", SourceLabel);
            var Version = ReadRequiredString(Root, "version", SourceLabel);
            var Category = ReadRequiredString(Root, "category", SourceLabel);
            var Kind = ReadPackKind(Root, SourceLabel);

            var RawTargetSubdirectory = ReadOptionalString(Root, "targetSubdirectory", SourceLabel);
            var TargetSubdirectory = string.IsNullOrWhiteSpace(RawTargetSubdirectory)
                ? NormalizeRelativePath(Id, "targetSubdirectory")
                : NormalizeRelativePath(RawTargetSubdirectory, "targetSubdirectory");

            var RawContentRoot = ReadOptionalString(Root, "contentRoot", SourceLabel);
            var ContentRootRelative = string.IsNullOrWhiteSpace(RawContentRoot)
                ? DefaultContentRoot
                : NormalizeRelativePath(RawContentRoot, "contentRoot");

            var RawAssetsManifest = ReadOptionalString(Root, "assetsManifest", SourceLabel);
            var AssetsManifestRelative = string.IsNullOrWhiteSpace(RawAssetsManifest)
                ? DefaultAssetsManifest
                : NormalizeRelativePath(RawAssetsManifest, "assetsManifest");

            var Description = ReadOptionalString(Root, "description", SourceLabel) ?? string.Empty;
            var Tags = ReadOptionalStringArray(Root, "tags", SourceLabel);
            var CoverImageRelative = ReadOptionalString(Root, "coverImage", SourceLabel);
            var DefaultWorldAssetId = ReadOptionalString(Root, "defaultWorldAssetId", SourceLabel);

            return new ParsedPackManifest(
                Id,
                DisplayName,
                Version,
                Category,
                Kind,
                TargetSubdirectory,
                ContentRootRelative,
                AssetsManifestRelative,
                Description,
                Tags,
                CoverImageRelative,
                DefaultWorldAssetId);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (JsonException Error)
        {
            throw new InvalidDataException($"Invalid JSON in content pack manifest '{SourceLabel}': {Error.Message}", Error);
        }
    }

    private static int CountAssetsInManifestJson(string Json, string SourceLabel)
    {
        try
        {
            using var Document = JsonDocument.Parse(Json);
            var Root = Document.RootElement;
            if (Root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"Pack assets manifest root must be a JSON object: {SourceLabel}");
            }

            var HasSchemaVersion = Root.TryGetProperty("schemaVersion", out var SchemaVersionElement);
            var SchemaVersion = 0;
            var HasValidSchemaInt = HasSchemaVersion && SchemaVersionElement.ValueKind == JsonValueKind.Number &&
                SchemaVersionElement.TryGetInt32(out SchemaVersion);
            if (!HasValidSchemaInt || SchemaVersion != AssetsManifestSchemaVersion)
            {
                throw new InvalidDataException($"Pack assets manifest requires schemaVersion={AssetsManifestSchemaVersion}: {SourceLabel}");
            }

            var HasAssets = Root.TryGetProperty("assets", out var AssetsElement);
            if (!HasAssets || AssetsElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException($"Pack assets manifest requires an 'assets' array: {SourceLabel}");
            }

            return AssetsElement.GetArrayLength();
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (JsonException Error)
        {
            throw new InvalidDataException($"Invalid JSON in pack assets manifest '{SourceLabel}': {Error.Message}", Error);
        }
    }

    private static string? ResolveDirectoryCoverImage(string FullDirectoryPath, string? ExplicitCoverRelative)
    {
        if (!string.IsNullOrWhiteSpace(ExplicitCoverRelative))
        {
            var Resolved = ResolvePathUnderRoot(FullDirectoryPath, ExplicitCoverRelative, "coverImage");
            if (File.Exists(Resolved))
            {
                return Resolved;
            }
            return null;
        }

        foreach (var FileName in DefaultCoverFileNames)
        {
            var Candidate = Path.Combine(FullDirectoryPath, FileName);
            if (File.Exists(Candidate))
            {
                return Candidate;
            }
        }

        return null;
    }

    private static void ValidatePackId(string PackId, string SourceLabel)
    {
        if (PackId.Length == 0 || !char.IsLetterOrDigit(PackId[0]))
        {
            throw new InvalidDataException($"Invalid content pack id '{PackId}' in {SourceLabel}");
        }

        foreach (var Character in PackId)
        {
            var IsAllowed = char.IsLetterOrDigit(Character) || Character == '-' || Character == '_' || Character == '.';
            if (!IsAllowed)
            {
                throw new InvalidDataException($"Invalid content pack id '{PackId}' in {SourceLabel}");
            }
        }
    }

    private static string ReadRequiredString(JsonElement Root, string PropertyName, string SourceLabel)
    {
        var HasProperty = Root.TryGetProperty(PropertyName, out var Element);
        if (!HasProperty || Element.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException($"Content pack manifest requires string property '{PropertyName}': {SourceLabel}");
        }

        var Text = Element.GetString();
        if (string.IsNullOrWhiteSpace(Text))
        {
            throw new InvalidDataException($"Content pack manifest property '{PropertyName}' cannot be empty: {SourceLabel}");
        }

        return Text.Trim();
    }

    private static string? ReadOptionalString(JsonElement Root, string PropertyName, string SourceLabel)
    {
        var HasProperty = Root.TryGetProperty(PropertyName, out var Element);
        if (!HasProperty || Element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (Element.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException($"Content pack manifest property '{PropertyName}' must be a string: {SourceLabel}");
        }

        var Text = Element.GetString();
        if (string.IsNullOrWhiteSpace(Text))
        {
            return null;
        }

        return Text.Trim();
    }

    private static ContentPackKind ReadPackKind(JsonElement Root, string SourceLabel)
    {
        var KindText = ReadOptionalString(Root, "kind", SourceLabel);
        if (string.IsNullOrWhiteSpace(KindText))
        {
            return ContentPackKind.Content;
        }

        var Parsed = Enum.TryParse<ContentPackKind>(KindText, ignoreCase: true, out var Kind);
        if (!Parsed || !Enum.IsDefined(Kind))
        {
            throw new InvalidDataException($"Unsupported content pack kind '{KindText}': {SourceLabel}");
        }

        return Kind;
    }

    private static IReadOnlyList<string> ReadOptionalStringArray(JsonElement Root, string PropertyName, string SourceLabel)
    {
        var HasProperty = Root.TryGetProperty(PropertyName, out var Element);
        if (!HasProperty || Element.ValueKind == JsonValueKind.Null)
        {
            return Array.Empty<string>();
        }

        if (Element.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"Content pack manifest property '{PropertyName}' must be an array: {SourceLabel}");
        }

        var Items = new List<string>();
        foreach (var Item in Element.EnumerateArray())
        {
            if (Item.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException($"Content pack manifest '{PropertyName}' entries must be strings: {SourceLabel}");
            }

            var Value = Item.GetString();
            if (!string.IsNullOrWhiteSpace(Value))
            {
                Items.Add(Value.Trim());
            }
        }

        return Items.AsReadOnly();
    }

    private static bool IsSupportedArchivePath(string FilePath)
    {
        var Extension = Path.GetExtension(FilePath);
        foreach (var Supported in SupportedArchiveExtensions)
        {
            if (string.Equals(Extension, Supported, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static int GetSortPriority(ContentPackDescriptor Pack)
    {
        if (string.Equals(Pack.Id, StarterContentPackId, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        return 1;
    }

    private sealed record ParsedPackManifest(
        string Id,
        string DisplayName,
        string Version,
        string Category,
        ContentPackKind Kind,
        string TargetSubdirectory,
        string ContentRootRelative,
        string AssetsManifestRelative,
        string Description,
        IReadOnlyList<string> Tags,
        string? CoverImageRelative,
        string? DefaultWorldAssetId);
}
