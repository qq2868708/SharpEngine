using System.Text;
using System.Text.Json;

namespace SharpEngine.ProjectSelector;

internal enum ProjectTemplateKind
{
    BlankTemplate,
    Sample,
}

internal sealed record ProjectTemplateDescriptor(
    string Id,
    string DisplayName,
    string Category,
    ProjectTemplateKind Kind,
    string Description,
    IReadOnlyList<string> Tags,
    string SourceDirectory,
    string? CoverImagePath,
    string DefaultProjectName,
    int SortOrder,
    bool IsDefaultBlankTemplate);

/// <summary>Discovers built-in project templates and sample projects from disk metadata only.</summary>
internal static class ProjectTemplateCatalog
{
    private sealed class TemplateMetadata
    {
        internal string? Id;
        internal string? DisplayName;
        internal string? Category;
        internal ProjectTemplateKind? Kind;
        internal string? Description;
        internal IReadOnlyList<string>? Tags;
        internal string? DefaultProjectName;
        internal bool HasCoverImage;
        internal string? CoverImage;
        internal int? SortOrder;
    }

    private sealed class ManifestFallback
    {
        internal string? DisplayName;
        internal string? PreviewImage;
    }

    private static readonly string[] CoverCandidates = new[]
    {
        "cover.png",
        "cover.jpg",
        "cover.tga",
    };

    internal static IReadOnlyList<ProjectTemplateDescriptor> Discover(string EngineRoot)
    {
        if (string.IsNullOrWhiteSpace(EngineRoot))
        {
            return Array.Empty<ProjectTemplateDescriptor>();
        }
        var FullEngineRoot = Path.GetFullPath(EngineRoot);
        var Results = new List<ProjectTemplateDescriptor>();
        var SeenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ScanRoot(
            Path.Combine(FullEngineRoot, "Templates"),
            ProjectTemplateKind.BlankTemplate,
            "空白模板",
            true,
            SeenIds,
            Results);
        ScanRoot(
            Path.Combine(FullEngineRoot, "Examples"),
            ProjectTemplateKind.Sample,
            "内置示例",
            false,
            SeenIds,
            Results);

        return Results
            .OrderByDescending(Item => Item.IsDefaultBlankTemplate)
            .ThenBy(Item => Item.SortOrder)
            .ThenBy(Item => Item.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static void ScanRoot(
        string RootDirectory,
        ProjectTemplateKind DefaultKind,
        string DefaultCategory,
        bool IsTemplatesRoot,
        HashSet<string> SeenIds,
        List<ProjectTemplateDescriptor> Results)
    {
        if (!Directory.Exists(RootDirectory))
        {
            return;
        }
        var Subdirectories = Directory.EnumerateDirectories(RootDirectory)
            .OrderBy(DirectoryPath => DirectoryPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (var DirectoryPath in Subdirectories)
        {
            var Descriptor = TryReadDescriptor(DirectoryPath, DefaultKind, DefaultCategory, IsTemplatesRoot);
            if (Descriptor is not null && SeenIds.Add(Descriptor.Id))
            {
                Results.Add(Descriptor);
            }
        }
    }

    private static ProjectTemplateDescriptor? TryReadDescriptor(
        string DirectoryPath,
        ProjectTemplateKind DefaultKind,
        string DefaultCategory,
        bool IsTemplatesRoot)
    {
        var FullSourceDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(DirectoryPath));
        var MetadataPath = Path.Combine(FullSourceDirectory, "template.json");
        var HasMetadataFile = File.Exists(MetadataPath);
        var ManifestFiles = Directory.GetFiles(FullSourceDirectory, "*.sharpproject", SearchOption.TopDirectoryOnly)
            .OrderBy(FilePath => FilePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var TemplateManifestFiles = Directory.GetFiles(
                FullSourceDirectory,
                "*.sharpproject.template",
                SearchOption.TopDirectoryOnly)
            .OrderBy(FilePath => FilePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (!HasMetadataFile && ManifestFiles.Length == 0 && TemplateManifestFiles.Length == 0)
        {
            return null;
        }

        TemplateMetadata? Metadata = null;
        if (HasMetadataFile)
        {
            Metadata = TryReadMetadata(MetadataPath);
            if (Metadata is null && ManifestFiles.Length == 0 && TemplateManifestFiles.Length == 0)
            {
                return null;
            }
        }

        ManifestFallback? Fallback = null;
        if (ManifestFiles.Length > 0)
        {
            Fallback = TryReadManifestFallback(ManifestFiles[0]);
        }

        var FolderName = Path.GetFileName(FullSourceDirectory);
        var Id = ResolveId(Metadata?.Id, FolderName);
        var IsDefaultBlankTemplate = string.Equals(Id, "basic-project", StringComparison.OrdinalIgnoreCase) ||
            (IsTemplatesRoot && string.Equals(FolderName, "BasicProject", StringComparison.OrdinalIgnoreCase));
        var DisplayName = ResolveDisplayName(Metadata?.DisplayName, Fallback?.DisplayName, FolderName);
        var Category = !string.IsNullOrWhiteSpace(Metadata?.Category)
            ? Metadata!.Category!.Trim()
            : DefaultCategory;
        var Kind = Metadata?.Kind ?? DefaultKind;
        var Description = Metadata?.Description ?? string.Empty;
        var Tags = Metadata?.Tags ?? Array.Empty<string>();
        var DefaultProjectName = ResolveDefaultProjectName(
            Metadata?.DefaultProjectName,
            FolderName,
            IsDefaultBlankTemplate);
        var SortOrder = IsDefaultBlankTemplate
            ? 0
            : (Metadata?.SortOrder ?? (IsTemplatesRoot ? 50 : 100));
        var CoverImagePath = ResolveCoverImage(
            FullSourceDirectory,
            Metadata is not null && Metadata.HasCoverImage,
            Metadata?.CoverImage,
            Fallback?.PreviewImage);

        return new ProjectTemplateDescriptor(
            Id,
            DisplayName,
            Category,
            Kind,
            Description,
            Tags,
            FullSourceDirectory,
            CoverImagePath,
            DefaultProjectName,
            SortOrder,
            IsDefaultBlankTemplate);
    }

    private static TemplateMetadata? TryReadMetadata(string MetadataPath)
    {
        try
        {
            using var Document = JsonDocument.Parse(File.ReadAllText(MetadataPath));
            var Root = Document.RootElement;
            if (Root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            var HasSchemaVersion = Root.TryGetProperty("schemaVersion", out var SchemaVersionElement);
            if (HasSchemaVersion)
            {
                var ValidSchema = SchemaVersionElement.ValueKind == JsonValueKind.Number &&
                    SchemaVersionElement.TryGetInt32(out var SchemaVersion) &&
                    SchemaVersion == 1;
                if (!ValidSchema)
                {
                    return null;
                }
            }

            var Metadata = new TemplateMetadata();
            Metadata.Id = ReadOptionalString(Root, "id");
            Metadata.DisplayName = ReadOptionalString(Root, "displayName");
            Metadata.Category = ReadOptionalString(Root, "category");
            Metadata.Kind = ReadOptionalKind(Root);
            Metadata.Description = ReadOptionalString(Root, "description");
            Metadata.Tags = ReadOptionalTags(Root);
            Metadata.DefaultProjectName = ReadOptionalString(Root, "defaultProjectName");
            Metadata.HasCoverImage = Root.TryGetProperty("coverImage", out var CoverElement) &&
                CoverElement.ValueKind != JsonValueKind.Null;
            if (Metadata.HasCoverImage && CoverElement.ValueKind == JsonValueKind.String)
            {
                Metadata.CoverImage = CoverElement.GetString();
            }
            Metadata.SortOrder = ReadOptionalInt(Root, "sortOrder");
            return Metadata;
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static ManifestFallback? TryReadManifestFallback(string ManifestPath)
    {
        try
        {
            using var Document = JsonDocument.Parse(File.ReadAllText(ManifestPath));
            var Root = Document.RootElement;
            if (Root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            var Fallback = new ManifestFallback();
            Fallback.DisplayName = ReadOptionalString(Root, "displayName");
            Fallback.PreviewImage = ReadOptionalString(Root, "previewImage");
            return Fallback;
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string? ReadOptionalString(JsonElement ObjectElement, string PropertyName)
    {
        var HasProperty = ObjectElement.TryGetProperty(PropertyName, out var ValueElement);
        if (!HasProperty || ValueElement.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        return ValueElement.GetString();
    }

    private static int? ReadOptionalInt(JsonElement ObjectElement, string PropertyName)
    {
        var HasProperty = ObjectElement.TryGetProperty(PropertyName, out var ValueElement);
        if (!HasProperty || ValueElement.ValueKind != JsonValueKind.Number)
        {
            return null;
        }
        var Parsed = ValueElement.TryGetInt32(out var NumberValue);
        if (!Parsed)
        {
            return null;
        }
        return NumberValue;
    }

    private static ProjectTemplateKind? ReadOptionalKind(JsonElement ObjectElement)
    {
        var RawKind = ReadOptionalString(ObjectElement, "kind");
        if (string.IsNullOrWhiteSpace(RawKind))
        {
            return null;
        }
        if (string.Equals(RawKind.Trim(), "template", StringComparison.OrdinalIgnoreCase))
        {
            return ProjectTemplateKind.BlankTemplate;
        }
        if (string.Equals(RawKind.Trim(), "sample", StringComparison.OrdinalIgnoreCase))
        {
            return ProjectTemplateKind.Sample;
        }
        return null;
    }

    private static IReadOnlyList<string>? ReadOptionalTags(JsonElement ObjectElement)
    {
        var HasProperty = ObjectElement.TryGetProperty("tags", out var TagsElement);
        if (!HasProperty || TagsElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        var Tags = new List<string>();
        foreach (var Item in TagsElement.EnumerateArray())
        {
            if (Item.ValueKind == JsonValueKind.String)
            {
                var TagText = Item.GetString();
                if (!string.IsNullOrWhiteSpace(TagText))
                {
                    Tags.Add(TagText.Trim());
                }
            }
        }
        return Tags.ToArray();
    }

    private static string ResolveId(string? MetadataId, string FolderName)
    {
        if (!string.IsNullOrWhiteSpace(MetadataId))
        {
            return MetadataId.Trim();
        }
        return BuildSlug(FolderName);
    }

    private static string BuildSlug(string FolderName)
    {
        var Builder = new StringBuilder(FolderName.Length);
        var LastWasDash = false;
        foreach (var Character in FolderName)
        {
            var Lower = char.ToLowerInvariant(Character);
            var IsAsciiAlphanumeric = (Lower >= 'a' && Lower <= 'z') || (Lower >= '0' && Lower <= '9');
            if (IsAsciiAlphanumeric)
            {
                Builder.Append(Lower);
                LastWasDash = false;
            }
            else if (!LastWasDash && Builder.Length > 0)
            {
                Builder.Append('-');
                LastWasDash = true;
            }
        }
        var Slug = Builder.ToString().Trim('-');
        if (string.IsNullOrEmpty(Slug))
        {
            return "template";
        }
        return Slug;
    }

    private static string ResolveDisplayName(
        string? MetadataDisplayName,
        string? ManifestDisplayName,
        string FolderName)
    {
        if (!string.IsNullOrWhiteSpace(MetadataDisplayName))
        {
            return MetadataDisplayName.Trim();
        }
        if (!string.IsNullOrWhiteSpace(ManifestDisplayName))
        {
            return ManifestDisplayName.Trim();
        }
        return FolderName;
    }

    private static string ResolveDefaultProjectName(
        string? MetadataDefaultProjectName,
        string FolderName,
        bool IsDefaultBlankTemplate)
    {
        if (!string.IsNullOrWhiteSpace(MetadataDefaultProjectName))
        {
            return MetadataDefaultProjectName.Trim();
        }
        if (IsDefaultBlankTemplate)
        {
            return "MyGame";
        }
        var Builder = new StringBuilder(FolderName.Length);
        foreach (var Character in FolderName)
        {
            var IsAllowed = (Character >= 'A' && Character <= 'Z') ||
                (Character >= 'a' && Character <= 'z') ||
                (Character >= '0' && Character <= '9') ||
                Character == '_' ||
                Character == '.' ||
                Character == '-';
            if (IsAllowed)
            {
                Builder.Append(Character);
            }
        }
        var Sanitized = Builder.ToString().TrimEnd('.');
        if (string.IsNullOrEmpty(Sanitized))
        {
            return "MyProject";
        }
        return "My" + Sanitized;
    }

    private static string? ResolveCoverImage(
        string FullSourceDirectory,
        bool HasExplicitCoverImage,
        string? MetadataCoverImage,
        string? ManifestPreviewImage)
    {
        if (HasExplicitCoverImage)
        {
            return ResolveExistingPathInsideDirectory(FullSourceDirectory, MetadataCoverImage);
        }
        if (!string.IsNullOrWhiteSpace(ManifestPreviewImage))
        {
            var FromManifest = ResolveExistingPathInsideDirectory(FullSourceDirectory, ManifestPreviewImage);
            if (FromManifest is not null)
            {
                return FromManifest;
            }
            if (IsPathOutsideDirectory(FullSourceDirectory, ManifestPreviewImage))
            {
                return null;
            }
        }
        foreach (var Candidate in CoverCandidates)
        {
            var Resolved = ResolveExistingPathInsideDirectory(FullSourceDirectory, Candidate);
            if (Resolved is not null)
            {
                return Resolved;
            }
        }
        return null;
    }

    private static string? ResolveExistingPathInsideDirectory(string FullDirectory, string? RelativePath)
    {
        if (string.IsNullOrWhiteSpace(RelativePath) || RelativePath.Contains('\0'))
        {
            return null;
        }
        if (Path.IsPathRooted(RelativePath))
        {
            return null;
        }
        try
        {
            var Prefix = Path.TrimEndingDirectorySeparator(FullDirectory) + Path.DirectorySeparatorChar;
            var Candidate = Path.GetFullPath(Path.Combine(FullDirectory, RelativePath));
            if (!Candidate.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (!File.Exists(Candidate))
            {
                return null;
            }
            return Candidate;
        }
        catch (Exception Error) when (Error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool IsPathOutsideDirectory(string FullDirectory, string RelativePath)
    {
        if (RelativePath.Contains('\0') || Path.IsPathRooted(RelativePath))
        {
            return true;
        }
        try
        {
            var Prefix = Path.TrimEndingDirectorySeparator(FullDirectory) + Path.DirectorySeparatorChar;
            var Candidate = Path.GetFullPath(Path.Combine(FullDirectory, RelativePath));
            return !Candidate.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception Error) when (Error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }
    }
}
