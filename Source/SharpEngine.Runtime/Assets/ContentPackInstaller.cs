using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpEngine.Assets;

public sealed record ContentPackInstallOptions(
    bool OverwriteExisting = false,
    bool ApplyDefaultWorldIfBlank = false);

public sealed record ContentPackInstallResult(
    bool Success,
    string PackId,
    string DisplayName,
    string TargetContentDirectory,
    int FilesCopied,
    int FilesSkipped,
    int AssetsAdded,
    int AssetsUpdated,
    int AssetsSkipped,
    string Message);

/// <summary>Installs and packages SharpEngine content packs cleanly into project Content stores.</summary>
public static class ContentPackInstaller
{
    private const string AssetsSchemaUri = "https://sharpengine.dev/schemas/assets-v2.json";
    private const string ProjectAssetPrefix = "project://";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true,
    };

    public static bool IsInstalled(ContentPackDescriptor Pack, string ProjectRoot)
    {
        if (Pack is null || string.IsNullOrWhiteSpace(ProjectRoot))
        {
            return false;
        }

        try
        {
            var FullProjectRoot = ContentPackCatalog.NormalizeDirectoryPath(ProjectRoot);
            if (!Directory.Exists(FullProjectRoot))
            {
                return false;
            }

            var ProjectContentRoot = Path.Combine(FullProjectRoot, "Content");
            if (!string.IsNullOrWhiteSpace(Pack.TargetSubdirectory))
            {
                var TargetDir = ContentPackCatalog.ResolvePathUnderRoot(
                    ProjectContentRoot,
                    Pack.TargetSubdirectory,
                    "targetSubdirectory");
                if (Directory.Exists(TargetDir) &&
                    Directory.EnumerateFiles(TargetDir, "*", SearchOption.AllDirectories).Any())
                {
                    return true;
                }
            }

            var ProjectManifestPath = Path.Combine(ProjectContentRoot, "Assets", "assets.json");
            if (!File.Exists(ProjectManifestPath))
            {
                return false;
            }

            var ProjectAssetIds = ReadManifestAssetIds(File.ReadAllText(ProjectManifestPath));
            if (ProjectAssetIds.Count == 0)
            {
                return false;
            }

            var PackAssetIds = ReadPackAssetIds(Pack);
            foreach (var PackAssetId in PackAssetIds)
            {
                if (ProjectAssetIds.Contains(PackAssetId))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException or
            JsonException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public static ContentPackInstallResult Install(
        ContentPackDescriptor Pack,
        string ProjectRoot,
        ContentPackInstallOptions? Options = null)
    {
        ArgumentNullException.ThrowIfNull(Pack);
        if (string.IsNullOrWhiteSpace(ProjectRoot))
        {
            throw new ArgumentException("Project root directory is required.", nameof(ProjectRoot));
        }

        var EffectiveOptions = Options ?? new ContentPackInstallOptions();
        var FullProjectRoot = ContentPackCatalog.NormalizeDirectoryPath(ProjectRoot);
        if (!Directory.Exists(FullProjectRoot))
        {
            throw new DirectoryNotFoundException($"Project root directory was not found: {FullProjectRoot}");
        }

        var ProjectContentRoot = Path.Combine(FullProjectRoot, "Content");
        var ProjectAssetsDir = Path.Combine(ProjectContentRoot, "Assets");
        Directory.CreateDirectory(ProjectContentRoot);
        Directory.CreateDirectory(ProjectAssetsDir);
        EnsureDirectoryWritable(ProjectContentRoot);

        ContentPackManifestData Metadata;
        string? PackAssetsJson;
        int FilesCopied;
        int FilesSkipped;

        if (Pack.SourceKind == ContentPackSourceKind.Directory)
        {
            Metadata = ContentPackCatalog.InspectDirectoryInternal(Pack.SourcePath);
            var CopyCounts = CopyDirectoryPackContent(Metadata, ProjectContentRoot, EffectiveOptions.OverwriteExisting);
            FilesCopied = CopyCounts.FilesCopied;
            FilesSkipped = CopyCounts.FilesSkipped;
            PackAssetsJson = ReadDirectoryPackAssetsJson(Metadata);
        }
        else if (Pack.SourceKind == ContentPackSourceKind.Archive)
        {
            var FullArchivePath = Path.GetFullPath(Pack.SourcePath);
            if (!File.Exists(FullArchivePath))
            {
                throw new InvalidDataException($"Content pack archive was not found: {FullArchivePath}");
            }

            using var Archive = ZipFile.OpenRead(FullArchivePath);
            Metadata = ContentPackCatalog.InspectOpenArchive(Archive, FullArchivePath);
            var CopyCounts = CopyArchivePackContent(Archive, Metadata, ProjectContentRoot, EffectiveOptions.OverwriteExisting);
            FilesCopied = CopyCounts.FilesCopied;
            FilesSkipped = CopyCounts.FilesSkipped;
            PackAssetsJson = ReadArchivePackAssetsJson(Archive, Metadata);
        }
        else
        {
            throw new InvalidDataException($"Unsupported content pack source kind: {Pack.SourceKind}");
        }

        var TargetContentDirectory = ContentPackCatalog.ResolvePathUnderRoot(
            ProjectContentRoot,
            Metadata.Descriptor.TargetSubdirectory,
            "targetSubdirectory");

        var MergeResult = MergeAssetsManifest(
            ProjectAssetsDir,
            PackAssetsJson,
            Metadata.Descriptor.DefaultWorldAssetId,
            EffectiveOptions);

        if (EffectiveOptions.ApplyDefaultWorldIfBlank &&
            !string.IsNullOrWhiteSpace(Metadata.Descriptor.DefaultWorldAssetId) &&
            !string.IsNullOrWhiteSpace(MergeResult.DefaultWorldRelativePath))
        {
            ApplyStartupWorldToProjectManifestIfBlank(FullProjectRoot, MergeResult.DefaultWorldRelativePath);
        }

        var Message = BuildResultMessage(
            Metadata.Descriptor.DisplayName,
            FilesCopied,
            FilesSkipped,
            MergeResult.AssetsAdded,
            MergeResult.AssetsUpdated,
            MergeResult.AssetsSkipped);

        return new ContentPackInstallResult(
            Success: true,
            PackId: Metadata.Descriptor.Id,
            DisplayName: Metadata.Descriptor.DisplayName,
            TargetContentDirectory: TargetContentDirectory,
            FilesCopied: FilesCopied,
            FilesSkipped: FilesSkipped,
            AssetsAdded: MergeResult.AssetsAdded,
            AssetsUpdated: MergeResult.AssetsUpdated,
            AssetsSkipped: MergeResult.AssetsSkipped,
            Message: Message);
    }

    public static ContentPackInstallResult InstallArchive(
        string ArchivePath,
        string ProjectRoot,
        ContentPackInstallOptions? Options = null)
    {
        var Pack = ContentPackCatalog.InspectArchive(ArchivePath);
        return Install(Pack, ProjectRoot, Options);
    }

    public static string PackDirectoryToArchive(string SourcePackDirectory, string OutputArchivePath)
    {
        if (string.IsNullOrWhiteSpace(SourcePackDirectory))
        {
            throw new ArgumentException("Source pack directory is required.", nameof(SourcePackDirectory));
        }
        if (string.IsNullOrWhiteSpace(OutputArchivePath))
        {
            throw new ArgumentException("Output archive path is required.", nameof(OutputArchivePath));
        }

        var Metadata = ContentPackCatalog.InspectDirectoryInternal(SourcePackDirectory);
        var FullSourceDir = Metadata.Descriptor.SourcePath;
        var FullOutputPath = Path.GetFullPath(OutputArchivePath);

        var SourcePrefix = FullSourceDir + Path.DirectorySeparatorChar;
        if (FullOutputPath.StartsWith(SourcePrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Output archive path cannot be inside the source content pack directory.");
        }

        var OutputDirectory = Path.GetDirectoryName(FullOutputPath);
        if (!string.IsNullOrWhiteSpace(OutputDirectory))
        {
            Directory.CreateDirectory(OutputDirectory);
        }

        var TemporaryPath = FullOutputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var Files = Directory.GetFiles(FullSourceDir, "*", SearchOption.AllDirectories)
                .OrderBy(FilePath => FilePath, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            using (var Archive = ZipFile.Open(TemporaryPath, ZipArchiveMode.Create))
            {
                foreach (var FilePath in Files)
                {
                    var Relative = Path.GetRelativePath(FullSourceDir, FilePath).Replace('\\', '/');
                    ContentPackCatalog.ValidateArchiveEntryName(Relative);
                    Archive.CreateEntryFromFile(FilePath, Relative, CompressionLevel.Optimal);
                }
            }

            File.Move(TemporaryPath, FullOutputPath, overwrite: true);
            return FullOutputPath;
        }
        finally
        {
            if (File.Exists(TemporaryPath))
            {
                File.Delete(TemporaryPath);
            }
        }
    }

    private static (int FilesCopied, int FilesSkipped) CopyDirectoryPackContent(
        ContentPackManifestData Metadata,
        string ProjectContentRoot,
        bool OverwriteExisting)
    {
        var SourceContentRoot = ContentPackCatalog.ResolvePathUnderRoot(
            Metadata.Descriptor.SourcePath,
            Metadata.ContentRootRelative,
            "contentRoot");

        if (!Directory.Exists(SourceContentRoot))
        {
            return (0, 0);
        }

        var FilesCopied = 0;
        var FilesSkipped = 0;

        var SourceFiles = Directory.GetFiles(SourceContentRoot, "*", SearchOption.AllDirectories)
            .OrderBy(FilePath => FilePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var SourceFile in SourceFiles)
        {
            var RelativePath = Path.GetRelativePath(SourceContentRoot, SourceFile).Replace('\\', '/');
            if (string.Equals(RelativePath, "Assets/assets.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var DestinationPath = ContentPackCatalog.ResolvePathUnderRoot(
                ProjectContentRoot,
                RelativePath,
                "Pack content file");

            if (File.Exists(DestinationPath) && !OverwriteExisting)
            {
                FilesSkipped++;
                continue;
            }

            var DestinationDirectory = Path.GetDirectoryName(DestinationPath);
            if (!string.IsNullOrWhiteSpace(DestinationDirectory))
            {
                Directory.CreateDirectory(DestinationDirectory);
            }

            File.Copy(SourceFile, DestinationPath, overwrite: true);
            FilesCopied++;
        }

        return (FilesCopied, FilesSkipped);
    }

    private static (int FilesCopied, int FilesSkipped) CopyArchivePackContent(
        ZipArchive Archive,
        ContentPackManifestData Metadata,
        string ProjectContentRoot,
        bool OverwriteExisting)
    {
        var ContentPrefix = Metadata.ArchiveRootPrefix + Metadata.ContentRootRelative.Trim('/') + "/";
        var FilesCopied = 0;
        var FilesSkipped = 0;

        foreach (var Entry in Archive.Entries)
        {
            var NormalizedEntryPath = ContentPackCatalog.ValidateArchiveEntryName(Entry.FullName);
            if (NormalizedEntryPath.EndsWith('/'))
            {
                continue;
            }

            if (!NormalizedEntryPath.StartsWith(ContentPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var RelativePath = NormalizedEntryPath[ContentPrefix.Length..];
            if (string.IsNullOrWhiteSpace(RelativePath) ||
                string.Equals(RelativePath, "Assets/assets.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var DestinationPath = ContentPackCatalog.ResolvePathUnderRoot(
                ProjectContentRoot,
                RelativePath,
                "Archive content file");

            if (File.Exists(DestinationPath) && !OverwriteExisting)
            {
                FilesSkipped++;
                continue;
            }

            var DestinationDirectory = Path.GetDirectoryName(DestinationPath);
            if (!string.IsNullOrWhiteSpace(DestinationDirectory))
            {
                Directory.CreateDirectory(DestinationDirectory);
            }

            using var InputStream = Entry.Open();
            using var OutputStream = File.Create(DestinationPath);
            InputStream.CopyTo(OutputStream);
            FilesCopied++;
        }

        return (FilesCopied, FilesSkipped);
    }

    private static string? ReadDirectoryPackAssetsJson(ContentPackManifestData Metadata)
    {
        if (string.IsNullOrWhiteSpace(Metadata.AssetsManifestRelative))
        {
            return null;
        }

        var AssetsManifestPath = ContentPackCatalog.ResolvePathUnderRoot(
            Metadata.Descriptor.SourcePath,
            Metadata.AssetsManifestRelative,
            "assetsManifest");

        if (!File.Exists(AssetsManifestPath))
        {
            return null;
        }

        return File.ReadAllText(AssetsManifestPath);
    }

    private static string? ReadArchivePackAssetsJson(ZipArchive Archive, ContentPackManifestData Metadata)
    {
        if (string.IsNullOrWhiteSpace(Metadata.AssetsManifestRelative))
        {
            return null;
        }

        var EntryPath = Metadata.ArchiveRootPrefix + Metadata.AssetsManifestRelative;
        var Entry = ContentPackCatalog.FindArchiveEntry(Archive, EntryPath);
        if (Entry is null)
        {
            return null;
        }

        return ContentPackCatalog.ReadZipEntryText(Entry);
    }

    private static AssetMergeOutcome MergeAssetsManifest(
        string ProjectAssetsDir,
        string? PackAssetsJson,
        string? DefaultWorldAssetId,
        ContentPackInstallOptions Options)
    {
        var ProjectManifestPath = Path.Combine(ProjectAssetsDir, "assets.json");
        JsonObject ProjectManifest;

        if (File.Exists(ProjectManifestPath))
        {
            var ParsedProject = JsonNode.Parse(File.ReadAllText(ProjectManifestPath)) as JsonObject;
            if (ParsedProject is null)
            {
                throw new InvalidDataException($"Project assets manifest must be a JSON object: {ProjectManifestPath}");
            }

            var ExistingSchemaNode = ParsedProject["schemaVersion"] as JsonValue;
            if (ExistingSchemaNode is not null)
            {
                var ExistingSchemaVersion = 0;
                var HasSchemaInt = ExistingSchemaNode.TryGetValue(out ExistingSchemaVersion);
                if (!HasSchemaInt || ExistingSchemaVersion != ContentPackCatalog.AssetsManifestSchemaVersion)
                {
                    throw new InvalidDataException(
                        $"Project assets manifest requires schemaVersion={ContentPackCatalog.AssetsManifestSchemaVersion}: {ProjectManifestPath}");
                }
            }
            else
            {
                ParsedProject["schemaVersion"] = ContentPackCatalog.AssetsManifestSchemaVersion;
            }

            if (ParsedProject["assets"] is not JsonArray)
            {
                ParsedProject["assets"] = new JsonArray();
            }

            ProjectManifest = ParsedProject;
        }
        else
        {
            ProjectManifest = new JsonObject
            {
                ["$schema"] = AssetsSchemaUri,
                ["schemaVersion"] = ContentPackCatalog.AssetsManifestSchemaVersion,
                ["assets"] = new JsonArray(),
            };
        }

        var ProjectAssetsArray = (JsonArray)ProjectManifest["assets"]!;
        var ExistingIndexById = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var Index = 0; Index < ProjectAssetsArray.Count; Index++)
        {
            var ExistingItem = ProjectAssetsArray[Index] as JsonObject;
            var RawId = (ExistingItem?["id"] as JsonValue)?.GetValue<string?>();
            if (!string.IsNullOrWhiteSpace(RawId))
            {
                var NormalizedId = NormalizeManifestAssetId(RawId);
                if (!ExistingIndexById.ContainsKey(NormalizedId))
                {
                    ExistingIndexById.Add(NormalizedId, Index);
                }
            }
        }

        var AssetsAdded = 0;
        var AssetsUpdated = 0;
        var AssetsSkipped = 0;
        string? DefaultWorldRelativePath = null;
        var NormalizedDefaultWorldId = string.IsNullOrWhiteSpace(DefaultWorldAssetId)
            ? null
            : NormalizeManifestAssetId(DefaultWorldAssetId);

        if (!string.IsNullOrWhiteSpace(PackAssetsJson))
        {
            var PackManifest = JsonNode.Parse(PackAssetsJson) as JsonObject;
            if (PackManifest is null)
            {
                throw new InvalidDataException("Pack assets manifest root must be a JSON object.");
            }

            var PackSchemaNode = PackManifest["schemaVersion"] as JsonValue;
            var PackSchemaVersion = 0;
            var HasPackSchema = PackSchemaNode is not null && PackSchemaNode.TryGetValue(out PackSchemaVersion);
            if (!HasPackSchema || PackSchemaVersion != ContentPackCatalog.AssetsManifestSchemaVersion)
            {
                throw new InvalidDataException(
                    $"Pack assets manifest requires schemaVersion={ContentPackCatalog.AssetsManifestSchemaVersion}.");
            }

            var PackAssetsArray = PackManifest["assets"] as JsonArray;
            if (PackAssetsArray is null)
            {
                throw new InvalidDataException("Pack assets manifest requires an 'assets' array.");
            }

            foreach (var PackNode in PackAssetsArray)
            {
                var PackItem = PackNode as JsonObject;
                if (PackItem is null)
                {
                    throw new InvalidDataException("Pack assets manifest contains a non-object asset entry.");
                }

                var RawId = (PackItem["id"] as JsonValue)?.GetValue<string?>();
                if (string.IsNullOrWhiteSpace(RawId))
                {
                    throw new InvalidDataException("Pack assets manifest entry is missing a non-empty 'id'.");
                }

                var NormalizedId = NormalizeManifestAssetId(RawId);
                if (NormalizedDefaultWorldId is not null &&
                    string.Equals(NormalizedId, NormalizedDefaultWorldId, StringComparison.OrdinalIgnoreCase))
                {
                    var RawPath = (PackItem["path"] as JsonValue)?.GetValue<string?>();
                    if (!string.IsNullOrWhiteSpace(RawPath))
                    {
                        DefaultWorldRelativePath = ContentPackCatalog.NormalizeRelativePath(RawPath, "defaultWorld path");
                    }
                }

                var HasExisting = ExistingIndexById.TryGetValue(NormalizedId, out var ExistingIndex);
                if (!HasExisting)
                {
                    var NewIndex = ProjectAssetsArray.Count;
                    ProjectAssetsArray.Add(PackItem.DeepClone());
                    ExistingIndexById.Add(NormalizedId, NewIndex);
                    AssetsAdded++;
                }
                else if (Options.OverwriteExisting)
                {
                    ProjectAssetsArray[ExistingIndex] = PackItem.DeepClone();
                    AssetsUpdated++;
                }
                else
                {
                    AssetsSkipped++;
                }
            }
        }

        if (Options.ApplyDefaultWorldIfBlank && !string.IsNullOrWhiteSpace(DefaultWorldAssetId))
        {
            var ExistingDefaultWorld = (ProjectManifest["defaultWorld"] as JsonValue)?.GetValue<string?>();
            if (string.IsNullOrWhiteSpace(ExistingDefaultWorld))
            {
                ProjectManifest["defaultWorld"] = DefaultWorldAssetId.Trim();
            }
        }

        WriteJsonAtomically(ProjectManifestPath, ProjectManifest);

        return new AssetMergeOutcome(AssetsAdded, AssetsUpdated, AssetsSkipped, DefaultWorldRelativePath);
    }

    private static void ApplyStartupWorldToProjectManifestIfBlank(string FullProjectRoot, string WorldRelativeUnderContent)
    {
        try
        {
            var ManifestFiles = Directory.GetFiles(FullProjectRoot, "*.sharpproject", SearchOption.TopDirectoryOnly);
            if (ManifestFiles.Length != 1)
            {
                return;
            }

            var ManifestPath = ManifestFiles[0];
            var ProjectObj = JsonNode.Parse(File.ReadAllText(ManifestPath)) as JsonObject;
            if (ProjectObj is null)
            {
                return;
            }

            var WorldObj = ProjectObj["world"] as JsonObject;
            var ExistingStartup = (WorldObj?["startup"] as JsonValue)?.GetValue<string?>();
            if (!string.IsNullOrWhiteSpace(ExistingStartup))
            {
                return;
            }

            if (WorldObj is null)
            {
                WorldObj = new JsonObject();
                ProjectObj["world"] = WorldObj;
            }

            WorldObj["startup"] = "Content/" + WorldRelativeUnderContent;
            WriteJsonAtomically(ManifestPath, ProjectObj);
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException or JsonException)
        {
        }
    }

    private static void WriteJsonAtomically(string FilePath, JsonObject Document)
    {
        var ParentDir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(ParentDir))
        {
            Directory.CreateDirectory(ParentDir);
        }

        var TemporaryPath = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var Serialized = Document.ToJsonString(IndentedJsonOptions) + Environment.NewLine;
            File.WriteAllText(TemporaryPath, Serialized, Utf8NoBom);
            File.Move(TemporaryPath, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(TemporaryPath))
            {
                File.Delete(TemporaryPath);
            }
        }
    }

    private static void EnsureDirectoryWritable(string DirectoryPath)
    {
        var ProbePath = Path.Combine(DirectoryPath, ".sharpengine-write-probe-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using var Stream = File.Create(ProbePath);
        }
        finally
        {
            if (File.Exists(ProbePath))
            {
                File.Delete(ProbePath);
            }
        }
    }

    private static HashSet<string> ReadPackAssetIds(ContentPackDescriptor Pack)
    {
        if (Pack.SourceKind == ContentPackSourceKind.Directory)
        {
            var Metadata = ContentPackCatalog.InspectDirectoryInternal(Pack.SourcePath);
            var Json = ReadDirectoryPackAssetsJson(Metadata);
            if (string.IsNullOrWhiteSpace(Json))
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
            return ReadManifestAssetIds(Json);
        }

        if (Pack.SourceKind == ContentPackSourceKind.Archive)
        {
            var FullArchivePath = Path.GetFullPath(Pack.SourcePath);
            if (!File.Exists(FullArchivePath))
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            using var Archive = ZipFile.OpenRead(FullArchivePath);
            var Metadata = ContentPackCatalog.InspectOpenArchive(Archive, FullArchivePath);
            var Json = ReadArchivePackAssetsJson(Archive, Metadata);
            if (string.IsNullOrWhiteSpace(Json))
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
            return ReadManifestAssetIds(Json);
        }

        return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    private static HashSet<string> ReadManifestAssetIds(string Json)
    {
        var Result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var Document = JsonDocument.Parse(Json);
        var Root = Document.RootElement;
        if (Root.ValueKind != JsonValueKind.Object)
        {
            return Result;
        }

        var HasAssets = Root.TryGetProperty("assets", out var AssetsElement);
        if (!HasAssets || AssetsElement.ValueKind != JsonValueKind.Array)
        {
            return Result;
        }

        foreach (var Item in AssetsElement.EnumerateArray())
        {
            if (Item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var HasId = Item.TryGetProperty("id", out var IdElement);
            if (!HasId || IdElement.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var RawId = IdElement.GetString();
            if (!string.IsNullOrWhiteSpace(RawId))
            {
                Result.Add(NormalizeManifestAssetId(RawId));
            }
        }

        return Result;
    }

    private static string NormalizeManifestAssetId(string RawId)
    {
        var Trimmed = RawId.Trim().Replace('\\', '/');
        if (Trimmed.StartsWith(ProjectAssetPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return Trimmed[ProjectAssetPrefix.Length..];
        }

        return Trimmed;
    }

    private static string BuildResultMessage(
        string DisplayName,
        int FilesCopied,
        int FilesSkipped,
        int AssetsAdded,
        int AssetsUpdated,
        int AssetsSkipped)
    {
        if (AssetsUpdated > 0 && AssetsAdded > 0)
        {
            return $"已更新“{DisplayName}”（新增 {AssetsAdded} 项，更新 {AssetsUpdated} 项）";
        }

        if (AssetsUpdated > 0)
        {
            return $"已重新添加“{DisplayName}”（更新 {AssetsUpdated} 项内容）";
        }

        if (AssetsAdded == 0 && FilesCopied == 0 && (AssetsSkipped > 0 || FilesSkipped > 0))
        {
            return $"“{DisplayName}”已在项目中，已保留原有修改";
        }

        return $"已添加“{DisplayName}”（共 {AssetsAdded} 项内容）";
    }

    private sealed record AssetMergeOutcome(
        int AssetsAdded,
        int AssetsUpdated,
        int AssetsSkipped,
        string? DefaultWorldRelativePath);
}
