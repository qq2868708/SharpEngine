using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SharpEngine.ProjectSelector;

/// <summary>Clones built-in sample directories into clean standalone projects.</summary>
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
