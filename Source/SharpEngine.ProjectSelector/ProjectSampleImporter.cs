using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SharpEngine.ProjectSelector;

internal sealed record ZipSampleInspection(
    string ZipPath,
    string SuggestedProjectName,
    string DisplayName,
    string EngineVersion,
    string? CoverEntryName,
    bool HasSingleRootFolder,
    string? RootPrefix,
    bool Valid,
    string Diagnostic);

/// <summary>Clones built-in sample directories and imports external .zip sample archives cleanly.</summary>
internal static class ProjectSampleImporter
{
    private static readonly Regex ProjectNamePattern = new Regex(
        "^[A-Za-z][A-Za-z0-9_.-]*$",
        RegexOptions.CultureInvariant);

    private static readonly HashSet<string> ExcludedDirectories = new HashSet<string>(
        StringComparer.OrdinalIgnoreCase)
    {
        "Binaries",
        "Intermediate",
        "Saved",
        "Config",
        ".vs",
        ".git",
        "obj",
        "bin",
    };

    private static readonly HashSet<string> ExcludedRootExtensions = new HashSet<string>(
        StringComparer.OrdinalIgnoreCase)
    {
        ".sln",
        ".suo",
        ".user",
    };

    private static readonly HashSet<string> ExcludedAnyDepthExtensions = new HashSet<string>(
        StringComparer.OrdinalIgnoreCase)
    {
        ".suo",
        ".user",
    };

    private static readonly string[] CoverFileNames = new[]
    {
        "cover.png",
        "cover.jpg",
        "cover.tga",
    };

    private static readonly JsonSerializerOptions IndentedJsonOptions = new JsonSerializerOptions
    {
        WriteIndented = true,
    };

    internal static void ValidateProjectName(string Name)
    {
        if (string.IsNullOrWhiteSpace(Name) || !ProjectNamePattern.IsMatch(Name) || Name.EndsWith('.'))
        {
            throw new ArgumentException(
                $"Invalid project name '{Name}'. Use letters, digits, '.', '_' or '-', starting with a letter.",
                nameof(Name));
        }
    }

    internal static string ResolveEngineAssociation(string EngineRoot)
    {
        var FullEngineRoot = NormalizeDirectoryPath(EngineRoot);
        try
        {
            var Store = new EngineAssociationStore();
            var Existing = Store.List();
            foreach (var Entry in Existing)
            {
                if (SameDirectoryPath(Entry.Root, FullEngineRoot))
                {
                    return Entry.Association;
                }
            }
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        var RegisterOnFirstUse = Environment.GetEnvironmentVariable("SHARPENGINE_REGISTER_ON_FIRST_USE");
        if (!string.Equals(RegisterOnFirstUse, "0", StringComparison.Ordinal) &&
            File.Exists(EngineFirstUse.ExecutablePath))
        {
            try
            {
                var Registration = new EngineFirstUse().EnsureRegistered(
                    FullEngineRoot,
                    EngineFirstUse.ExecutablePath);
                if (!string.IsNullOrWhiteSpace(Registration.Association))
                {
                    return Registration.Association;
                }
            }
            catch (Exception Error) when (Error is IOException or UnauthorizedAccessException or
                InvalidOperationException or ArgumentException)
            {
            }
        }

        return "SharpEngine";
    }

    internal static string CloneSampleDirectory(
        string EngineRoot,
        ProjectTemplateDescriptor Template,
        string ProjectName,
        string ParentDirectory)
    {
        if (Template is null)
        {
            throw new ArgumentNullException(nameof(Template));
        }
        ValidateProjectName(ProjectName);
        if (string.IsNullOrWhiteSpace(ParentDirectory))
        {
            throw new ArgumentException("Parent directory is required", nameof(ParentDirectory));
        }

        var FullSourceRoot = NormalizeDirectoryPath(Template.SourceDirectory);
        if (!Directory.Exists(FullSourceRoot))
        {
            throw new DirectoryNotFoundException($"Sample template directory was not found: {FullSourceRoot}");
        }

        var SourceManifests = Directory.GetFiles(FullSourceRoot, "*.sharpproject", SearchOption.TopDirectoryOnly)
            .OrderBy(FilePath => FilePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (SourceManifests.Length != 1)
        {
            throw new InvalidDataException(
                $"Sample template directory must contain exactly one root .sharpproject manifest: {FullSourceRoot}");
        }

        var FullParent = Path.GetFullPath(ParentDirectory);
        var TargetRoot = Path.Combine(FullParent, ProjectName);
        if (Directory.Exists(TargetRoot) || File.Exists(TargetRoot))
        {
            throw new IOException($"Project directory already exists: {TargetRoot}");
        }

        var FullTargetRoot = NormalizeDirectoryPath(TargetRoot);
        var SourcePrefix = FullSourceRoot + Path.DirectorySeparatorChar;
        if (FullTargetRoot.StartsWith(SourcePrefix, StringComparison.OrdinalIgnoreCase) ||
            SameDirectoryPath(FullTargetRoot, FullSourceRoot))
        {
            throw new InvalidOperationException("Target project directory cannot be inside the template source directory");
        }

        var Engine = ProjectContracts.ReadEngine(EngineRoot);
        var Association = ResolveEngineAssociation(EngineRoot);
        var SourceManifestText = File.ReadAllText(SourceManifests[0]);

        Directory.CreateDirectory(FullTargetRoot);
        try
        {
            CopyCleanDirectory(FullSourceRoot, FullTargetRoot, IsRootLevel: true);
            var TargetManifest = WriteRewrittenManifest(
                SourceManifestText,
                Engine,
                Association,
                ProjectName,
                FullTargetRoot);
            var Project = ProjectContracts.ReadProject(TargetManifest);
            SolutionGenerator.Generate(new ResolvedSharpProject(Project, Engine));
            return TargetManifest;
        }
        catch
        {
            TryDeleteDirectory(FullTargetRoot);
            throw;
        }
    }

    internal static ZipSampleInspection InspectZipSample(string ZipPath)
    {
        if (string.IsNullOrWhiteSpace(ZipPath))
        {
            return InvalidInspection(string.Empty, "请选择示例压缩包 (.zip)");
        }

        string FullZipPath;
        try
        {
            FullZipPath = Path.GetFullPath(ZipPath);
        }
        catch (Exception Error) when (Error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return InvalidInspection(ZipPath, "压缩包路径无效: " + Error.Message);
        }

        if (!File.Exists(FullZipPath))
        {
            return InvalidInspection(FullZipPath, "未找到指定的压缩包文件");
        }

        try
        {
            using var Archive = ZipFile.OpenRead(FullZipPath);
            var NonEmptyEntries = new List<(ZipArchiveEntry Entry, string NormalizedPath, bool IsDirectory)>();

            foreach (var Entry in Archive.Entries)
            {
                var UnsafeReason = ValidateArchiveEntryPath(Entry.FullName);
                if (UnsafeReason is not null)
                {
                    return InvalidInspection(FullZipPath, UnsafeReason);
                }

                var Normalized = Entry.FullName.Replace('\\', '/');
                if (string.IsNullOrEmpty(Normalized))
                {
                    continue;
                }

                var IsDirectory = Normalized.EndsWith('/');
                NonEmptyEntries.Add((Entry, Normalized, IsDirectory));
            }

            var FileEntries = new List<(ZipArchiveEntry Entry, string NormalizedPath)>();
            foreach (var Item in NonEmptyEntries)
            {
                if (!Item.IsDirectory)
                {
                    FileEntries.Add((Item.Entry, Item.NormalizedPath));
                }
            }

            if (FileEntries.Count == 0)
            {
                return InvalidInspection(FullZipPath, "压缩包为空，未找到 .sharpproject 清单");
            }

            var RootManifests = new List<(ZipArchiveEntry Entry, string NormalizedPath)>();
            foreach (var Item in FileEntries)
            {
                if (!Item.NormalizedPath.Contains('/') &&
                    Item.NormalizedPath.EndsWith(".sharpproject", StringComparison.OrdinalIgnoreCase))
                {
                    RootManifests.Add(Item);
                }
            }

            var HasSingleRootFolder = false;
            string? RootPrefix = null;
            ZipArchiveEntry? SelectedManifest = null;
            string? SelectedManifestRelative = null;

            if (RootManifests.Count > 1)
            {
                return InvalidInspection(FullZipPath, "压缩包根目录包含多个 .sharpproject 清单");
            }
            else if (RootManifests.Count == 1)
            {
                SelectedManifest = RootManifests[0].Entry;
                SelectedManifestRelative = RootManifests[0].NormalizedPath;
            }
            else
            {
                var CommonPrefix = TryDetectSingleRootPrefix(NonEmptyEntries);
                if (CommonPrefix is null)
                {
                    return InvalidInspection(FullZipPath, "压缩包根目录未找到 .sharpproject 清单");
                }

                var NestedManifests = new List<(ZipArchiveEntry Entry, string RelativePath)>();
                foreach (var Item in FileEntries)
                {
                    if (!Item.NormalizedPath.StartsWith(CommonPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    var RelativePath = Item.NormalizedPath[CommonPrefix.Length..];
                    if (!RelativePath.Contains('/') &&
                        RelativePath.EndsWith(".sharpproject", StringComparison.OrdinalIgnoreCase))
                    {
                        NestedManifests.Add((Item.Entry, RelativePath));
                    }
                }

                if (NestedManifests.Count == 0)
                {
                    return InvalidInspection(FullZipPath, "压缩包根目录未找到 .sharpproject 清单");
                }
                if (NestedManifests.Count > 1)
                {
                    return InvalidInspection(FullZipPath, "压缩包根目录包含多个 .sharpproject 清单");
                }

                HasSingleRootFolder = true;
                RootPrefix = CommonPrefix;
                SelectedManifest = NestedManifests[0].Entry;
                SelectedManifestRelative = NestedManifests[0].RelativePath;
            }

            var ManifestText = ReadArchiveEntryText(SelectedManifest);
            using var Document = JsonDocument.Parse(ManifestText);
            var Root = Document.RootElement;
            if (Root.ValueKind != JsonValueKind.Object)
            {
                return InvalidInspection(FullZipPath, ".sharpproject 清单格式无效");
            }

            var HasSchema = Root.TryGetProperty("schemaVersion", out var SchemaElement);
            var ValidSchema = HasSchema &&
                SchemaElement.ValueKind == JsonValueKind.Number &&
                SchemaElement.TryGetInt32(out var SchemaVersion) &&
                SchemaVersion == 3;
            if (!ValidSchema)
            {
                return InvalidInspection(FullZipPath, "不支持的项目清单 schemaVersion（需要 3）");
            }

            var HasModules = Root.TryGetProperty("modules", out var ModulesElement);
            if (!HasModules || ModulesElement.ValueKind != JsonValueKind.Array)
            {
                return InvalidInspection(FullZipPath, ".sharpproject 缺少有效的 modules 数组");
            }

            var ValidModuleCount = 0;
            foreach (var ModuleItem in ModulesElement.EnumerateArray())
            {
                if (ModuleItem.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(ModuleItem.GetString()))
                {
                    ValidModuleCount++;
                }
            }
            if (ValidModuleCount == 0)
            {
                return InvalidInspection(FullZipPath, ".sharpproject 至少需要一个有效模块");
            }

            var HasEngine = Root.TryGetProperty("engine", out var EngineElement);
            if (!HasEngine || EngineElement.ValueKind != JsonValueKind.Object)
            {
                return InvalidInspection(FullZipPath, ".sharpproject 缺少 engine 配置对象");
            }

            var ManifestStem = Path.GetFileNameWithoutExtension(SelectedManifestRelative);
            var DisplayName = ManifestStem;
            var HasDisplayName = Root.TryGetProperty("displayName", out var DisplayNameElement);
            if (HasDisplayName && DisplayNameElement.ValueKind == JsonValueKind.String)
            {
                var RawDisplayName = DisplayNameElement.GetString();
                if (!string.IsNullOrWhiteSpace(RawDisplayName))
                {
                    DisplayName = RawDisplayName.Trim();
                }
            }

            var EngineVersion = string.Empty;
            var HasEngineVersion = EngineElement.TryGetProperty("version", out var EngineVersionElement);
            if (HasEngineVersion && EngineVersionElement.ValueKind == JsonValueKind.String)
            {
                EngineVersion = EngineVersionElement.GetString() ?? string.Empty;
            }

            string? PreviewImageRelative = null;
            var HasPreviewImage = Root.TryGetProperty("previewImage", out var PreviewImageElement);
            if (HasPreviewImage && PreviewImageElement.ValueKind == JsonValueKind.String)
            {
                PreviewImageRelative = PreviewImageElement.GetString();
            }

            var RelativeEntryMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var Item in FileEntries)
            {
                var RelativePath = RootPrefix is not null
                    ? Item.NormalizedPath[RootPrefix.Length..]
                    : Item.NormalizedPath;
                if (!string.IsNullOrEmpty(RelativePath) && !RelativeEntryMap.ContainsKey(RelativePath))
                {
                    RelativeEntryMap[RelativePath] = Item.Entry.FullName;
                }
            }

            var CoverEntryName = ResolveZipCoverEntry(RelativeEntryMap, PreviewImageRelative);
            var SuggestedProjectName = SanitizeSuggestedProjectName(ManifestStem);

            return new ZipSampleInspection(
                FullZipPath,
                SuggestedProjectName,
                DisplayName,
                EngineVersion,
                CoverEntryName,
                HasSingleRootFolder,
                RootPrefix,
                true,
                "可导入");
        }
        catch (Exception Error) when (Error is InvalidDataException or IOException or
            UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return InvalidInspection(FullZipPath, "压缩包无效或已损坏: " + Error.Message);
        }
    }

    internal static string ImportFromZip(
        string EngineRoot,
        string ZipPath,
        string ProjectName,
        string ParentDirectory)
    {
        var Inspection = InspectZipSample(ZipPath);
        if (!Inspection.Valid)
        {
            throw new InvalidDataException(Inspection.Diagnostic);
        }

        var EffectiveName = string.IsNullOrWhiteSpace(ProjectName)
            ? Inspection.SuggestedProjectName
            : ProjectName.Trim();
        ValidateProjectName(EffectiveName);

        if (string.IsNullOrWhiteSpace(ParentDirectory))
        {
            throw new ArgumentException("Parent directory is required", nameof(ParentDirectory));
        }

        var FullParent = Path.GetFullPath(ParentDirectory);
        var TargetRoot = Path.Combine(FullParent, EffectiveName);
        if (Directory.Exists(TargetRoot) || File.Exists(TargetRoot))
        {
            throw new IOException($"Project directory already exists: {TargetRoot}");
        }

        var Engine = ProjectContracts.ReadEngine(EngineRoot);
        var Association = ResolveEngineAssociation(EngineRoot);
        var FullTargetRoot = NormalizeDirectoryPath(TargetRoot);
        var TargetPrefix = FullTargetRoot + Path.DirectorySeparatorChar;

        Directory.CreateDirectory(FullTargetRoot);
        try
        {
            string? SourceManifestText = null;
            using (var Archive = ZipFile.OpenRead(Inspection.ZipPath))
            {
                foreach (var Entry in Archive.Entries)
                {
                    var UnsafeReason = ValidateArchiveEntryPath(Entry.FullName);
                    if (UnsafeReason is not null)
                    {
                        throw new InvalidDataException(UnsafeReason);
                    }

                    var Normalized = Entry.FullName.Replace('\\', '/');
                    if (string.IsNullOrEmpty(Normalized) || Normalized.EndsWith('/'))
                    {
                        continue;
                    }

                    var RelativeNormalized = Normalized;
                    if (Inspection.RootPrefix is not null)
                    {
                        if (!RelativeNormalized.StartsWith(Inspection.RootPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        RelativeNormalized = RelativeNormalized[Inspection.RootPrefix.Length..];
                    }

                    var Segments = RelativeNormalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (Segments.Length == 0)
                    {
                        continue;
                    }

                    if (HasExcludedDirectorySegment(Segments))
                    {
                        continue;
                    }

                    var FileName = Segments[^1];
                    if (Segments.Length == 1)
                    {
                        if (FileName.EndsWith(".sharpproject", StringComparison.OrdinalIgnoreCase))
                        {
                            SourceManifestText = ReadArchiveEntryText(Entry);
                            continue;
                        }
                        if (IsExcludedRootFile(FileName))
                        {
                            continue;
                        }
                    }
                    else if (IsExcludedAnyDepthFile(FileName))
                    {
                        continue;
                    }

                    var RelativeSystemPath = string.Join(Path.DirectorySeparatorChar, Segments);
                    var DestinationPath = Path.GetFullPath(Path.Combine(FullTargetRoot, RelativeSystemPath));
                    if (!DestinationPath.StartsWith(TargetPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"Archive entry escapes target directory: {Entry.FullName}");
                    }

                    var DestinationDirectory = Path.GetDirectoryName(DestinationPath);
                    if (!string.IsNullOrEmpty(DestinationDirectory))
                    {
                        Directory.CreateDirectory(DestinationDirectory);
                    }
                    Entry.ExtractToFile(DestinationPath, overwrite: true);
                }
            }

            if (SourceManifestText is null)
            {
                throw new InvalidDataException("压缩包根目录未找到 .sharpproject 清单");
            }

            var TargetManifest = WriteRewrittenManifest(
                SourceManifestText,
                Engine,
                Association,
                EffectiveName,
                FullTargetRoot);
            var Project = ProjectContracts.ReadProject(TargetManifest);
            SolutionGenerator.Generate(new ResolvedSharpProject(Project, Engine));
            return TargetManifest;
        }
        catch
        {
            TryDeleteDirectory(FullTargetRoot);
            throw;
        }
    }

    private static void CopyCleanDirectory(string SourceDirectory, string TargetDirectory, bool IsRootLevel)
    {
        foreach (var FilePath in Directory.EnumerateFiles(SourceDirectory))
        {
            var FileName = Path.GetFileName(FilePath);
            if (IsRootLevel)
            {
                if (FileName.EndsWith(".sharpproject", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (IsExcludedRootFile(FileName))
                {
                    continue;
                }
            }
            else if (IsExcludedAnyDepthFile(FileName))
            {
                continue;
            }

            var DestinationFile = Path.Combine(TargetDirectory, FileName);
            File.Copy(FilePath, DestinationFile, overwrite: true);
        }

        foreach (var SubdirectoryPath in Directory.EnumerateDirectories(SourceDirectory))
        {
            var DirectoryName = Path.GetFileName(SubdirectoryPath);
            if (ExcludedDirectories.Contains(DirectoryName))
            {
                continue;
            }

            var DestinationSubdirectory = Path.Combine(TargetDirectory, DirectoryName);
            Directory.CreateDirectory(DestinationSubdirectory);
            CopyCleanDirectory(SubdirectoryPath, DestinationSubdirectory, IsRootLevel: false);
        }
    }

    private static string WriteRewrittenManifest(
        string SourceManifestText,
        EngineDescriptor Engine,
        string Association,
        string ProjectName,
        string FullTargetRoot)
    {
        var ParsedNode = JsonNode.Parse(SourceManifestText);
        var ManifestObject = ParsedNode as JsonObject;
        if (ManifestObject is null)
        {
            throw new InvalidDataException("SharpEngine project manifest must be a JSON object");
        }

        var HasSchema = ManifestObject.TryGetPropertyValue("schemaVersion", out var SchemaNode);
        var SchemaValue = HasSchema ? SchemaNode as JsonValue : null;
        if (SchemaValue is null)
        {
            throw new InvalidDataException("SharpEngine project manifest schemaVersion must be 3");
        }
        var HasSchemaInt = SchemaValue.TryGetValue<int>(out var SchemaVersion);
        if (!HasSchemaInt || SchemaVersion != 3)
        {
            throw new InvalidDataException("SharpEngine project manifest schemaVersion must be 3");
        }

        ManifestObject["projectId"] = ComputeProjectId(ProjectName);
        ManifestObject["displayName"] = ProjectName;

        var HasEngine = ManifestObject.TryGetPropertyValue("engine", out var EngineNode);
        var EngineObject = HasEngine ? EngineNode as JsonObject : null;
        if (EngineObject is null)
        {
            EngineObject = new JsonObject();
            ManifestObject["engine"] = EngineObject;
        }
        EngineObject["id"] = Engine.Id;
        EngineObject["version"] = Engine.Version;
        EngineObject["association"] = Association;
        EngineObject["manifest"] = "engine.json";

        var KeepExistingPreview = false;
        var HasPreview = ManifestObject.TryGetPropertyValue("previewImage", out var PreviewNode);
        if (HasPreview && PreviewNode is not null)
        {
            var PreviewValue = PreviewNode as JsonValue;
            if (PreviewValue is not null)
            {
                var HasPreviewString = PreviewValue.TryGetValue<string>(out var PreviewRelative);
                if (HasPreviewString && !string.IsNullOrWhiteSpace(PreviewRelative))
                {
                    var ResolvedPreview = ResolveExistingPathInsideRoot(FullTargetRoot, PreviewRelative);
                    if (ResolvedPreview is not null)
                    {
                        KeepExistingPreview = true;
                    }
                }
            }
        }

        if (!KeepExistingPreview)
        {
            string? DiscoveredCover = null;
            foreach (var CoverFileName in CoverFileNames)
            {
                var CandidatePath = Path.Combine(FullTargetRoot, CoverFileName);
                if (File.Exists(CandidatePath))
                {
                    DiscoveredCover = CoverFileName;
                    break;
                }
            }

            if (DiscoveredCover is not null)
            {
                ManifestObject["previewImage"] = DiscoveredCover;
            }
            else if (HasPreview)
            {
                ManifestObject.Remove("previewImage");
            }
        }

        var TargetManifestPath = Path.Combine(FullTargetRoot, ProjectName + ".sharpproject");
        var Serialized = ManifestObject.ToJsonString(IndentedJsonOptions) + Environment.NewLine;
        File.WriteAllText(TargetManifestPath, Serialized, new UTF8Encoding(false));
        return TargetManifestPath;
    }

    private static string ComputeProjectId(string ProjectName)
    {
        var Builder = new StringBuilder(ProjectName.Length);
        foreach (var Character in ProjectName)
        {
            var Lower = char.ToLowerInvariant(Character);
            if ((Lower >= 'a' && Lower <= 'z') || (Lower >= '0' && Lower <= '9'))
            {
                Builder.Append(Lower);
            }
        }
        if (Builder.Length == 0)
        {
            return "game";
        }
        return Builder.ToString();
    }

    private static string SanitizeSuggestedProjectName(string ManifestStem)
    {
        var Builder = new StringBuilder(ManifestStem.Length);
        foreach (var Character in ManifestStem)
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

        var Cleaned = Builder.ToString().TrimStart('_', '.', '-').TrimEnd('.');
        if (string.IsNullOrEmpty(Cleaned))
        {
            return "ImportedSample";
        }

        var FirstCharacter = Cleaned[0];
        var StartsWithLetter = (FirstCharacter >= 'A' && FirstCharacter <= 'Z') ||
            (FirstCharacter >= 'a' && FirstCharacter <= 'z');
        if (!StartsWithLetter)
        {
            Cleaned = "Sample" + Cleaned;
        }

        if (!ProjectNamePattern.IsMatch(Cleaned) || Cleaned.EndsWith('.'))
        {
            return "ImportedSample";
        }
        return Cleaned;
    }

    private static string? ValidateArchiveEntryPath(string EntryFullName)
    {
        if (EntryFullName.Contains('\0'))
        {
            return "压缩包包含非法空字符路径";
        }
        if (EntryFullName.StartsWith('/') || EntryFullName.StartsWith('\\'))
        {
            return "压缩包包含绝对路径 (Zip Slip): " + EntryFullName;
        }

        var Normalized = EntryFullName.Replace('\\', '/');
        if (Normalized.Contains(':'))
        {
            return "压缩包包含盘符路径 (Zip Slip): " + EntryFullName;
        }

        var Segments = Normalized.Split('/');
        foreach (var Segment in Segments)
        {
            if (string.Equals(Segment, "..", StringComparison.Ordinal))
            {
                return "压缩包包含上级目录遍历路径 (Zip Slip): " + EntryFullName;
            }
        }

        return null;
    }

    private static string? TryDetectSingleRootPrefix(
        List<(ZipArchiveEntry Entry, string NormalizedPath, bool IsDirectory)> Entries)
    {
        string? CommonTopFolder = null;
        foreach (var Item in Entries)
        {
            var SlashIndex = Item.NormalizedPath.IndexOf('/');
            if (SlashIndex <= 0)
            {
                return null;
            }
            var TopFolder = Item.NormalizedPath[..SlashIndex];
            if (CommonTopFolder is null)
            {
                CommonTopFolder = TopFolder;
            }
            else if (!string.Equals(CommonTopFolder, TopFolder, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        if (string.IsNullOrEmpty(CommonTopFolder))
        {
            return null;
        }
        return CommonTopFolder + "/";
    }

    private static string? ResolveZipCoverEntry(
        Dictionary<string, string> RelativeEntryMap,
        string? PreviewImageRelative)
    {
        if (!string.IsNullOrWhiteSpace(PreviewImageRelative))
        {
            var UnsafeReason = ValidateArchiveEntryPath(PreviewImageRelative);
            if (UnsafeReason is null)
            {
                var NormalizedPreview = PreviewImageRelative.Replace('\\', '/').Trim();
                var FoundPreview = RelativeEntryMap.TryGetValue(NormalizedPreview, out var PreviewEntryName);
                if (FoundPreview)
                {
                    return PreviewEntryName;
                }
            }
        }

        foreach (var Candidate in CoverFileNames)
        {
            var FoundCover = RelativeEntryMap.TryGetValue(Candidate, out var CoverEntryName);
            if (FoundCover)
            {
                return CoverEntryName;
            }
        }
        return null;
    }

    private static string ReadArchiveEntryText(ZipArchiveEntry Entry)
    {
        using var Stream = Entry.Open();
        using var Reader = new StreamReader(Stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return Reader.ReadToEnd();
    }

    private static bool HasExcludedDirectorySegment(string[] Segments)
    {
        for (var Index = 0; Index < Segments.Length - 1; Index++)
        {
            if (ExcludedDirectories.Contains(Segments[Index]))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsExcludedRootFile(string FileName)
    {
        if (string.Equals(FileName, "template.json", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (FileName.StartsWith("after.", StringComparison.OrdinalIgnoreCase) &&
            FileName.EndsWith(".sln.targets", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var Extension = Path.GetExtension(FileName);
        return ExcludedRootExtensions.Contains(Extension);
    }

    private static bool IsExcludedAnyDepthFile(string FileName)
    {
        var Extension = Path.GetExtension(FileName);
        return ExcludedAnyDepthExtensions.Contains(Extension);
    }

    private static string? ResolveExistingPathInsideRoot(string FullRoot, string RelativePath)
    {
        if (string.IsNullOrWhiteSpace(RelativePath) || RelativePath.Contains('\0') || Path.IsPathRooted(RelativePath))
        {
            return null;
        }
        try
        {
            var Prefix = NormalizeDirectoryPath(FullRoot) + Path.DirectorySeparatorChar;
            var Candidate = Path.GetFullPath(Path.Combine(FullRoot, RelativePath));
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

    private static ZipSampleInspection InvalidInspection(string ZipPath, string Diagnostic)
    {
        return new ZipSampleInspection(
            ZipPath,
            "ImportedSample",
            string.Empty,
            string.Empty,
            null,
            false,
            null,
            false,
            Diagnostic);
    }

    private static string NormalizeDirectoryPath(string DirectoryPath)
    {
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(DirectoryPath));
    }

    private static bool SameDirectoryPath(string Left, string Right)
    {
        return string.Equals(
            NormalizeDirectoryPath(Left),
            NormalizeDirectoryPath(Right),
            StringComparison.OrdinalIgnoreCase);
    }

    private static void TryDeleteDirectory(string DirectoryPath)
    {
        try
        {
            if (Directory.Exists(DirectoryPath))
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
        }
        catch (Exception Error) when (Error is IOException or UnauthorizedAccessException)
        {
        }
    }
}
