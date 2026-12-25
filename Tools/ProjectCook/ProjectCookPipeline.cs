using System.Collections;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using SharpEngine.Animation;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.Input;
using SharpEngine.Networking;
using SharpEngine.Plugins;
using SharpEngine.Timeline;
using SharpEngine.UI;
using SharpEngine.World;

namespace SharpEngine.ProjectCook;

internal sealed record CookedSidecarFile(
    AssetSource Source,
    string? OwnerId,
    string ContentRelativePath,
    byte[] Bytes);

internal sealed record CookedAssetPayload(
    CookedAssetEntry Entry,
    byte[] Bytes);

internal sealed record ProjectCookResult(
    CookManifest Manifest,
    byte[] StartupWorldBytes,
    string StartupWorldRelativePath,
    IReadOnlyList<CookedAssetPayload> CookedAssets,
    IReadOnlyList<CookedSidecarFile> SidecarFiles,
    IReadOnlyList<string> RuntimeModuleFiles,
    string RuntimeModulesManifestPath,
    string ProjectManifestPath,
    string ProjectRoot,
    string EngineRoot,
    string Platform,
    string Configuration,
    string Target,
    IReadOnlyList<string> EffectivePluginUris);

internal static class ProjectCookPipeline
{
    private static readonly Regex AssetUriPattern = new(
        "^(engine|project)://[a-z0-9][a-z0-9._/-]*[a-z0-9]$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true,
    };

    internal static ProjectCookResult Execute(
        string ProjectManifestPath,
        string EngineRootOverride,
        string Target,
        string Configuration,
        string Platform,
        IReadOnlyList<string> CliAdditionalRoots)
    {
        if (Target is not ("Game" or "Server"))
        {
            throw new CookException("SECOOK_TARGET_UNSUPPORTED",
                $"Cook and packaging support only Game and Server targets, got '{Target}'.");
        }
        if (Configuration is not ("Debug" or "Development" or "Shipping"))
        {
            throw new CookException("SECOOK_CONFIGURATION_UNSUPPORTED",
                $"Unsupported configuration '{Configuration}'.");
        }
        if (!string.Equals(Platform, "Win64", StringComparison.Ordinal))
        {
            throw new CookException("SECOOK_PLATFORM_UNSUPPORTED",
                $"Unsupported platform '{Platform}'.");
        }

        var FullProjectManifest = Path.GetFullPath(ProjectManifestPath);
        if (!File.Exists(FullProjectManifest))
        {
            throw new CookException("SECOOK_PROJECT_MISSING",
                $"Project manifest not found: {FullProjectManifest}");
        }
        var ProjectRoot = Path.GetDirectoryName(FullProjectManifest)!;
        using var ProjectDocument = JsonDocument.Parse(File.ReadAllText(FullProjectManifest));
        var ProjectJson = ProjectDocument.RootElement;
        if (!ProjectJson.TryGetProperty("schemaVersion", out var SchemaVersionElement) ||
            SchemaVersionElement.ValueKind != JsonValueKind.Number ||
            SchemaVersionElement.GetInt32() != 3)
        {
            throw new CookException("SECOOK_SCHEMA_UNSUPPORTED",
                "Project manifest schemaVersion must be 3.");
        }
        if (CookBundleRuntime.IsCookedProject(ProjectJson))
        {
            throw new CookException("SECOOK_PROJECT_ALREADY_COOKED",
                "Cook requires an authoring project rather than a cooked standalone bundle.");
        }
        var ProjectId = RequiredString(ProjectJson, "projectId", "SECOOK_MANIFEST_INVALID");

        var EngineSection = ProjectJson.GetProperty("engine");
        var EngineRoot = ResolveEngineRoot(EngineRootOverride);
        var EngineManifestName = EngineSection.TryGetProperty("manifest", out var EngineManifestElement)
            ? EngineManifestElement.GetString() ?? "engine.json"
            : "engine.json";
        var EngineManifestPath = Path.Combine(EngineRoot, EngineManifestName);
        if (!File.Exists(EngineManifestPath))
        {
            throw new CookException("SECOOK_ENGINE_MISSING",
                $"Engine manifest not found: {EngineManifestPath}");
        }
        using var EngineDocument = JsonDocument.Parse(File.ReadAllText(EngineManifestPath));
        var EngineJson = EngineDocument.RootElement;
        if (!EngineJson.TryGetProperty("schemaVersion", out var EngineSchemaElement) ||
            EngineSchemaElement.ValueKind != JsonValueKind.Number ||
            EngineSchemaElement.GetInt32() != 2)
        {
            throw new CookException("SECOOK_SCHEMA_UNSUPPORTED",
                "Engine manifest schemaVersion must be 2.");
        }
        var EngineId = RequiredString(EngineJson, "engineId", "SECOOK_ENGINE_MISMATCH");
        var EngineVersion = RequiredString(EngineJson, "version", "SECOOK_ENGINE_MISMATCH");
        if (!string.Equals(RequiredString(EngineSection, "id", "SECOOK_ENGINE_MISMATCH"), EngineId, StringComparison.Ordinal) ||
            !string.Equals(RequiredString(EngineSection, "version", "SECOOK_ENGINE_MISMATCH"), EngineVersion, StringComparison.Ordinal))
        {
            throw new CookException("SECOOK_ENGINE_MISMATCH",
                "Project engine id/version does not match the selected Engine.");
        }
        var PathsSection = EngineJson.GetProperty("paths");
        var BinariesTemplate = RequiredString(PathsSection, "binaries", "SECOOK_MANIFEST_INVALID");
        var ProjectBinariesDir = ResolveLayoutPath(ProjectRoot, BinariesTemplate, Platform, Configuration, Target);
        var EngineBinariesDir = ResolveLayoutPath(EngineRoot, BinariesTemplate, Platform, Configuration, Target);
        var RuntimeModulesManifestPath = Path.Combine(ProjectBinariesDir, "modules.runtime.json");
        if (!File.Exists(RuntimeModulesManifestPath))
        {
            throw new CookException("SECOOK_MODULES_MISSING",
                $"Runtime module manifest not found for {Target}/{Configuration}: {RuntimeModulesManifestPath}");
        }

        using var RuntimeModulesDocument = JsonDocument.Parse(File.ReadAllText(RuntimeModulesManifestPath));
        var ModulesJson = RuntimeModulesDocument.RootElement;
        if (!ModulesJson.TryGetProperty("schemaVersion", out var ModulesSchemaElement) ||
            ModulesSchemaElement.GetInt32() != 2)
        {
            throw new CookException("SECOOK_MODULES_MISSING",
                "modules.runtime.json schemaVersion must be 2.");
        }
        var ManifestHash = CookBundleRuntime.ComputeFileSha256Hex(FullProjectManifest);
        if (!string.Equals(RequiredString(ModulesJson, "platform", "SECOOK_MODULES_MISSING"), Platform, StringComparison.Ordinal) ||
            !string.Equals(RequiredString(ModulesJson, "configuration", "SECOOK_MODULES_MISSING"), Configuration, StringComparison.Ordinal) ||
            !string.Equals(RequiredString(ModulesJson, "target", "SECOOK_MODULES_MISSING"), Target, StringComparison.Ordinal) ||
            !string.Equals(RequiredString(ModulesJson, "engineId", "SECOOK_MODULES_MISSING"), EngineId, StringComparison.Ordinal) ||
            !string.Equals(RequiredString(ModulesJson, "engineVersion", "SECOOK_MODULES_MISSING"), EngineVersion, StringComparison.Ordinal) ||
            !string.Equals(RequiredString(ModulesJson, "projectManifestHash", "SECOOK_MODULES_MISSING"), ManifestHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new CookException("SECOOK_MODULES_MISSING",
                "Built runtime modules do not match the current project, engine, configuration, or target. Rebuild first.");
        }

        var RuntimeFileNames = ModulesJson.GetProperty("files")
            .EnumerateArray()
            .Select(Item => RequiredString(Item, "name", "SECOOK_MODULES_MISSING"))
            .ToArray();
        var RuntimeModuleAssemblyPaths = new List<string>();
        var RuntimeModuleFingerprints = new List<string>();
        foreach (var ModuleItem in ModulesJson.GetProperty("modules").EnumerateArray())
        {
            var ModuleType = RequiredString(ModuleItem, "type", "SECOOK_MODULES_MISSING");
            if (!string.Equals(ModuleType, "Runtime", StringComparison.Ordinal))
            {
                throw new CookException("SECOOK_EDITOR_MODULE_LEAK",
                    $"Non-runtime module '{ModuleItem.GetProperty("id").GetString()}' present in {Target} runtime manifest.");
            }
            var ModuleId = RequiredString(ModuleItem, "id", "SECOOK_MODULES_MISSING");
            var AssemblyRelative = RequiredString(ModuleItem, "assembly", "SECOOK_MODULES_MISSING");
            var ContentHash = RequiredString(ModuleItem, "contentHash", "SECOOK_MODULES_MISSING");
            var FullAssemblyPath = Path.GetFullPath(Path.Combine(ProjectBinariesDir, AssemblyRelative));
            if (!File.Exists(FullAssemblyPath))
            {
                throw new CookException("SECOOK_MODULES_MISSING",
                    $"Built module assembly missing: {FullAssemblyPath}");
            }
            RuntimeModuleAssemblyPaths.Add(FullAssemblyPath);
            RuntimeModuleFingerprints.Add($"{ModuleId}:{ContentHash.ToUpperInvariant()}");
        }

        var Assets = AssetRegistry.Load(EngineRoot, ProjectRoot, FullProjectManifest);
        var FirstRegistryError = Assets.Diagnostics.FirstOrDefault(Diagnostic => Diagnostic.IsError);
        if (FirstRegistryError is not null)
        {
            throw new CookException("SECOOK_ASSET_REGISTRY_ERROR", FirstRegistryError.Message);
        }
        var LegacyUiAsset = Assets.Assets.FirstOrDefault(Descriptor =>
            string.Equals(Descriptor.Type, "RmlDocument", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Descriptor.Type, "StyleSheet", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Descriptor.Type, "GlobalStyleSheet", StringComparison.OrdinalIgnoreCase));
        if (LegacyUiAsset is not null)
        {
            throw new CookException("SECOOK_LEGACY_UI_UNSUPPORTED",
                $"Legacy UI asset '{LegacyUiAsset.Id}' ({LegacyUiAsset.Type}) is unsupported; migrate to UiDocument (.sui v2), UiTheme (.suitheme), or UiStyle (.suistyle).");
        }

        var StartupRelativePath = ValidateStartupWorldPath(ProjectJson, ProjectRoot);
        var StartupFullPath = Path.GetFullPath(Path.Combine(ProjectRoot, StartupRelativePath));
        var PluginSelection = PluginConfiguration.Read(EngineManifestPath, FullProjectManifest);
        var ExcludedEditorModules = CollectExcludedEditorModules(ProjectJson, ProjectRoot, EngineRoot, PluginSelection.Effective);

        var LoadContext = new CookModuleLoadContext(ProjectBinariesDir, EngineBinariesDir);
        try
        {
            var LoadedRuntimeAssemblies = new List<Assembly>
            {
                typeof(TimelineRuntimeModule).Assembly,
            };
            var DiscoveredUris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var HostAssemblyPath = Path.Combine(EngineBinariesDir, "SharpEngine.Host.dll");
            if (File.Exists(HostAssemblyPath))
            {
                CollectAssemblyAssetUris(HostAssemblyPath, Assets, DiscoveredUris);
            }
            foreach (var AssemblyPath in RuntimeModuleAssemblyPaths)
            {
                var Loaded = LoadContext.LoadFromAssemblyPath(AssemblyPath);
                LoadedRuntimeAssemblies.Add(Loaded);
                CollectAssemblyAssetUris(AssemblyPath, Assets, DiscoveredUris);
            }

            var BuiltinComponents = ComponentRegistry.CreateBuiltin();
            for (var Index = 1; Index < LoadedRuntimeAssemblies.Count; Index++)
            {
                var RuntimeAssembly = LoadedRuntimeAssemblies[Index];
                BuiltinComponents.RegisterAssembly(RuntimeAssembly, Path.GetFileNameWithoutExtension(RuntimeAssembly.Location), "cook");
            }
            BuiltinComponents.ValidateRegistrations();

            var DataAssetTypes = DataAssetTypeRegistry.Discover(LoadedRuntimeAssemblies.ToArray());
            var UiContracts = CookUiContractCatalog.Discover(LoadedRuntimeAssemblies);

            var StartupScene = ParseAndValidateScene(
                File.ReadAllText(StartupFullPath),
                StartupFullPath,
                BuiltinComponents,
                Assets,
                DataAssetTypes,
                RequireCamera: Target == "Game",
                out var StartupDependencies);
            var StartupWorldBytes = NormalizeUtf8Lf(StartupScene.Serialize());
            var StartupWorldHash = CookBundleRuntime.ComputeSha256Hex(StartupWorldBytes);
            var RegisteredStartup = Assets.Assets.FirstOrDefault(Descriptor =>
                string.Equals(Descriptor.Type, "World", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Assets.ResolvePath(Descriptor), StartupFullPath, StringComparison.OrdinalIgnoreCase));

            var Roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var Dependency in StartupDependencies)
            {
                Roots.Add(Dependency);
            }
            if (RegisteredStartup is not null)
            {
                Roots.Add(RegisteredStartup.Id);
            }

            var RequestedAdditionalRoots = new List<string>();
            if (ProjectJson.TryGetProperty("cook", out var CookSection) &&
                CookSection.ValueKind == JsonValueKind.Object &&
                CookSection.TryGetProperty("additionalRoots", out var AdditionalRootsElement) &&
                AdditionalRootsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var Item in AdditionalRootsElement.EnumerateArray())
                {
                    if (Item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(Item.GetString()))
                    {
                        throw new CookException("SECOOK_MANIFEST_INVALID",
                            "cook.additionalRoots must contain non-empty asset IDs.");
                    }
                    RequestedAdditionalRoots.Add(Item.GetString()!.Trim());
                }
            }
            foreach (var CliRoot in CliAdditionalRoots)
            {
                RequestedAdditionalRoots.Add(CliRoot.Trim());
            }
            foreach (var AdditionalRoot in RequestedAdditionalRoots)
            {
                var Descriptor = Assets.Find(AdditionalRoot);
                if (Descriptor is null || !Descriptor.Exists)
                {
                    throw new CookException("SECOOK_MISSING_DEPENDENCY",
                        $"Explicit Cook root asset is missing or unavailable: '{AdditionalRoot}'");
                }
                if (IsEditorOnlyAsset(Descriptor, Assets))
                {
                    throw new CookException("SECOOK_EDITOR_ONLY_ASSET",
                        $"Explicit Cook root asset '{AdditionalRoot}' is Editor-only and cannot be cooked for {Target}.");
                }
                Roots.Add(Descriptor.Id);
            }

            var StrippedEditorAssets = new List<string>();
            if (Target == "Game")
            {
                foreach (var Descriptor in Assets.Assets)
                {
                    if (Descriptor.Source != AssetSource.Project && Descriptor.OwnerId is null)
                    {
                        continue;
                    }
                    if (string.Equals(Descriptor.Type, "InputMappingContext", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!Descriptor.Exists)
                        {
                            throw new CookException("SECOOK_MISSING_DEPENDENCY",
                                $"Registered InputMappingContext file missing: '{Descriptor.Id}'");
                        }
                        if (IsEditorOnlyAsset(Descriptor, Assets))
                        {
                            StrippedEditorAssets.Add(Descriptor.Id);
                            continue;
                        }
                        Roots.Add(Descriptor.Id);
                    }
                    else if (string.Equals(Descriptor.Type, "InputAction", StringComparison.OrdinalIgnoreCase) &&
                        !IsEditorOnlyAsset(Descriptor, Assets))
                    {
                        Roots.Add(Descriptor.Id);
                    }
                }
            }
            foreach (var Uri in DiscoveredUris)
            {
                var Descriptor = Assets.Find(Uri);
                if (Descriptor is not null && !IsEditorOnlyAsset(Descriptor, Assets))
                {
                    Roots.Add(Descriptor.Id);
                }
            }

            var ActionIds = Assets.Assets
                .Where(Asset => string.Equals(Asset.Type, "InputAction", StringComparison.OrdinalIgnoreCase))
                .Select(Asset => Asset.Id)
                .ToHashSet(StringComparer.Ordinal);

            var Worklist = new Queue<string>(Roots.OrderBy(Id => Id, StringComparer.Ordinal));
            var Visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var CookedAssets = new Dictionary<string, CookedAssetPayload>(StringComparer.OrdinalIgnoreCase);
            var SidecarFiles = new Dictionary<string, CookedSidecarFile>(StringComparer.OrdinalIgnoreCase);
            var StrippedFields = new List<CookStrippedFieldEntry>();

            while (Worklist.Count > 0)
            {
                var AssetId = Worklist.Dequeue();
                if (!Visited.Add(AssetId))
                {
                    continue;
                }
                var Descriptor = Assets.Find(AssetId);
                if (Descriptor is null || !Descriptor.Exists)
                {
                    throw new CookException("SECOOK_MISSING_DEPENDENCY",
                        $"Required asset is missing from the registry or on disk: '{AssetId}'");
                }
                if (IsEditorOnlyAsset(Descriptor, Assets))
                {
                    throw new CookException("SECOOK_EDITOR_ONLY_ASSET",
                        $"Editor-only asset '{Descriptor.Id}' ({Descriptor.Type}) is referenced by a {Target} runtime root.");
                }

                byte[] CookedBytes;
                var CookedRelativePath = Descriptor.RelativePath.Replace('\\', '/');
                var CookedType = Descriptor.Type;
                List<string> OutgoingDependencies;

                if (RegisteredStartup is not null &&
                    string.Equals(Descriptor.Id, RegisteredStartup.Id, StringComparison.OrdinalIgnoreCase))
                {
                    CookedBytes = StartupWorldBytes;
                    OutgoingDependencies = StartupDependencies.ToList();
                }
                else
                {
                    (CookedBytes, CookedType, CookedRelativePath, OutgoingDependencies) = CookSingleAsset(
                        Descriptor,
                        Assets,
                        BuiltinComponents,
                        DataAssetTypes,
                        UiContracts,
                        ActionIds,
                        StrippedFields,
                        SidecarFiles);
                }

                if (Descriptor.Importer is not null)
                {
                    StrippedFields.Add(new CookStrippedFieldEntry(Descriptor.Id, "manifest.importer",
                        "Runtime cooked manifest omits editor importer hint"));
                }
                if (Descriptor.Metadata.Count > 0)
                {
                    StrippedFields.Add(new CookStrippedFieldEntry(Descriptor.Id, "manifest.metadata",
                        "Runtime cooked manifest omits editor authoring metadata"));
                }

                var ContentHash = CookBundleRuntime.ComputeSha256Hex(CookedBytes);
                var Entry = new CookedAssetEntry(
                    Descriptor.Id,
                    CookedType,
                    Descriptor.Source.ToString(),
                    Descriptor.OwnerId,
                    CookedRelativePath,
                    ContentHash,
                    CookedBytes.LongLength,
                    OutgoingDependencies);
                CookedAssets[Descriptor.Id] = new CookedAssetPayload(Entry, CookedBytes);

                foreach (var Dependency in OutgoingDependencies.OrderBy(Item => Item, StringComparer.Ordinal))
                {
                    if (!Visited.Contains(Dependency))
                    {
                        Worklist.Enqueue(Dependency);
                    }
                }
            }

            var UnreferencedAssets = Assets.Assets
                .Select(Asset => Asset.Id)
                .Where(Id => !CookedAssets.ContainsKey(Id))
                .Concat(StrippedEditorAssets)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(Id => Id, StringComparer.Ordinal)
                .ToArray();

            var ExcludedSourceDirectories = CollectExcludedSourceDirectories(
                EngineRoot, ProjectRoot, PluginSelection.Effective);

            var InputFingerprint = ComputeCookInputFingerprint(
                EngineId,
                EngineVersion,
                Platform,
                Configuration,
                Target,
                ProjectId,
                StartupRelativePath,
                StartupFullPath,
                Roots,
                RuntimeModuleFingerprints,
                PluginSelection.Effective,
                EngineRoot,
                ProjectRoot,
                CookedAssets.Values.Select(Payload => Assets.Find(Payload.Entry.Id)!),
                SidecarFiles.Values,
                Assets);

            var Manifest = new CookManifest(
                CookManifest.CurrentSchemaVersion,
                EngineId,
                EngineVersion,
                ProjectId,
                Platform,
                Configuration,
                Target,
                RegisteredStartup?.Id,
                StartupRelativePath,
                StartupWorldHash,
                InputFingerprint,
                Roots.ToArray(),
                CookedAssets.Values.Select(Payload => Payload.Entry).ToArray(),
                new CookStrippingReport(
                    ExcludedEditorModules,
                    UnreferencedAssets,
                    StrippedFields,
                    ExcludedSourceDirectories));

            return new ProjectCookResult(
                Manifest,
                StartupWorldBytes,
                StartupRelativePath,
                CookedAssets.Values
                    .OrderBy(Item => Item.Entry.Id, StringComparer.Ordinal)
                    .ToArray(),
                SidecarFiles.Values
                    .OrderBy(Item => Item.Source)
                    .ThenBy(Item => Item.OwnerId ?? string.Empty, StringComparer.Ordinal)
                    .ThenBy(Item => Item.ContentRelativePath, StringComparer.Ordinal)
                    .ToArray(),
                RuntimeFileNames,
                RuntimeModulesManifestPath,
                FullProjectManifest,
                ProjectRoot,
                EngineRoot,
                Platform,
                Configuration,
                Target,
                PluginSelection.Effective);
        }
        finally
        {
            LoadContext.Unload();
        }
    }

    private static (byte[] Bytes, string CookedType, string CookedPath, List<string> Dependencies) CookSingleAsset(
        AssetDescriptor Descriptor,
        AssetRegistry Assets,
        ComponentRegistry ComponentRegistry,
        DataAssetTypeRegistry DataAssetTypes,
        CookUiContractCatalog UiContracts,
        HashSet<string> ActionIds,
        List<CookStrippedFieldEntry> StrippedFields,
        Dictionary<string, CookedSidecarFile> SidecarFiles)
    {
        var SourcePath = Assets.ResolvePath(Descriptor);
        if (SourcePath is null || !File.Exists(SourcePath))
        {
            throw new CookException("SECOOK_MISSING_DEPENDENCY",
                $"Asset source file missing: '{Descriptor.Id}'");
        }
        var RelativePath = Descriptor.RelativePath.Replace('\\', '/');
        var Dependencies = new List<string>();

        try
        {
            if (string.Equals(Descriptor.Type, "World", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Descriptor.Type, "Prefab", StringComparison.OrdinalIgnoreCase))
            {
                var Scene = ParseAndValidateScene(
                    File.ReadAllText(SourcePath),
                    SourcePath,
                    ComponentRegistry,
                    Assets,
                    DataAssetTypes,
                    RequireCamera: false,
                    out var SceneDependencies);
                Dependencies.AddRange(SceneDependencies);
                return (NormalizeUtf8Lf(Scene.Serialize()), Descriptor.Type, RelativePath, Dependencies);
            }

            if (string.Equals(Descriptor.Type, "StaticMesh", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Descriptor.Type, "Mesh", StringComparison.OrdinalIgnoreCase))
            {
                var Mesh = AssetContent.LoadStaticMesh(Assets, Descriptor.Id);
                if (!string.IsNullOrWhiteSpace(Mesh.DefaultMaterial))
                {
                    Dependencies.Add(Mesh.DefaultMaterial);
                }
                if (Mesh.SourcePath is not null)
                {
                    StrippedFields.Add(new CookStrippedFieldEntry(Descriptor.Id, "sourcePath",
                        "Authored FBX provenance omitted from cooked static mesh"));
                }
                if (Mesh.SourceSha256 is not null)
                {
                    StrippedFields.Add(new CookStrippedFieldEntry(Descriptor.Id, "sourceSha256",
                        "Authored FBX SHA-256 omitted from cooked static mesh"));
                }
                var CookedMesh = new StaticMeshAsset(
                    Mesh.AssetId,
                    Mesh.Name,
                    Mesh.Primitive,
                    Mesh.CoordinateSystem,
                    Mesh.Positions,
                    Mesh.Indices,
                    Mesh.DefaultMaterial,
                    sourcePath: null,
                    sourceSha256: null,
                    Sockets: Mesh.Sockets,
                    Uvs: Mesh.Uvs,
                    Normals: Mesh.Normals);
                var CookedMeshPath = RelativePath.EndsWith(".obj", StringComparison.OrdinalIgnoreCase)
                    ? RelativePath[..^4] + ".sstaticmesh"
                    : RelativePath;
                var CookedType = RelativePath.EndsWith(".obj", StringComparison.OrdinalIgnoreCase)
                    ? "StaticMesh"
                    : Descriptor.Type;
                return (NormalizeUtf8Lf(CookedMesh.Serialize()), CookedType, CookedMeshPath, Dependencies);
            }

            if (string.Equals(Descriptor.Type, "Skeleton", StringComparison.OrdinalIgnoreCase))
            {
                var Skeleton = AssetContent.LoadSkeleton(Assets, Descriptor.Id);
                if (Skeleton.SourcePath is not null)
                {
                    StrippedFields.Add(new CookStrippedFieldEntry(Descriptor.Id, "sourcePath",
                        "Authored FBX provenance omitted from cooked skeleton"));
                }
                if (Skeleton.SourceSha256 is not null)
                {
                    StrippedFields.Add(new CookStrippedFieldEntry(Descriptor.Id, "sourceSha256",
                        "Authored FBX SHA-256 omitted from cooked skeleton"));
                }
                if (Skeleton.PreviewMeshId is not null)
                {
                    StrippedFields.Add(new CookStrippedFieldEntry(Descriptor.Id, "previewMeshId",
                        "Editor skeleton preview mesh reference stripped from cooked skeleton"));
                }
                var CookedSkeleton = new SkeletonAsset(
                    Skeleton.AssetId,
                    Skeleton.Name,
                    Skeleton.Bones,
                    sourcePath: null,
                    sourceSha256: null,
                    previewMeshId: null,
                    Sockets: Skeleton.Sockets,
                    VirtualBones: Skeleton.VirtualBones);
                return (NormalizeUtf8Lf(CookedSkeleton.Serialize()), Descriptor.Type, RelativePath, Dependencies);
            }

            if (string.Equals(Descriptor.Type, "SkeletalMesh", StringComparison.OrdinalIgnoreCase))
            {
                var Mesh = AssetContent.LoadSkeletalMesh(Assets, Descriptor.Id);
                Dependencies.Add(Mesh.SkeletonId);
                if (!string.IsNullOrWhiteSpace(Mesh.DefaultMaterial))
                {
                    Dependencies.Add(Mesh.DefaultMaterial);
                }
                if (Mesh.SourcePath is not null)
                {
                    StrippedFields.Add(new CookStrippedFieldEntry(Descriptor.Id, "sourcePath",
                        "Authored FBX provenance omitted from cooked skeletal mesh"));
                }
                if (Mesh.SourceSha256 is not null)
                {
                    StrippedFields.Add(new CookStrippedFieldEntry(Descriptor.Id, "sourceSha256",
                        "Authored FBX SHA-256 omitted from cooked skeletal mesh"));
                }
                var CookedMesh = new SkeletalMeshAsset(
                    Mesh.AssetId,
                    Mesh.Name,
                    Mesh.SkeletonId,
                    Mesh.Bones,
                    Mesh.Positions,
                    Mesh.Indices,
                    Mesh.Influences,
                    Mesh.DefaultMaterial,
                    sourcePath: null,
                    sourceSha256: null,
                    Uvs: Mesh.Uvs,
                    Normals: Mesh.Normals);
                return (NormalizeUtf8Lf(CookedMesh.Serialize()), Descriptor.Type, RelativePath, Dependencies);
            }

            if (string.Equals(Descriptor.Type, "SkeletalAnimation", StringComparison.OrdinalIgnoreCase))
            {
                var Animation = AssetContent.LoadSkeletalAnimation(Assets, Descriptor.Id);
                if (!string.IsNullOrWhiteSpace(Animation.SkeletonId))
                {
                    Dependencies.Add(Animation.SkeletonId);
                }
                if (Animation.SourcePath is not null)
                {
                    StrippedFields.Add(new CookStrippedFieldEntry(Descriptor.Id, "sourcePath",
                        "Authored FBX provenance omitted from cooked animation"));
                }
                if (Animation.SourceSha256 is not null)
                {
                    StrippedFields.Add(new CookStrippedFieldEntry(Descriptor.Id, "sourceSha256",
                        "Authored FBX SHA-256 omitted from cooked animation"));
                }
                var CookedAnimation = new SkeletalAnimationAsset(
                    Animation.AssetId,
                    Animation.Name,
                    Animation.Duration,
                    Animation.SampleRate,
                    Animation.Bones,
                    Animation.Tracks,
                    Animation.SkeletonId,
                    SourcePath: null,
                    SourceSha256: null,
                    Notifies: Animation.Notifies,
                    RootMotion: Animation.RootMotion);
                return (NormalizeUtf8Lf(CookedAnimation.Serialize()), Descriptor.Type, RelativePath, Dependencies);
            }

            if (string.Equals(Descriptor.Type, "AnimationStateMachine", StringComparison.OrdinalIgnoreCase))
            {
                var Controller = AnimationStateMachineContent.Load(Assets, Descriptor.Id);
                foreach (var ClipId in Controller.ClipIds)
                {
                    Dependencies.Add(ClipId);
                }
                return (NormalizeUtf8Lf(Controller.Serialize()), Descriptor.Type, RelativePath, Dependencies);
            }

            if (string.Equals(Descriptor.Type, "Material", StringComparison.OrdinalIgnoreCase))
            {
                var Material = AssetContent.LoadMaterial(Assets, Descriptor.Id);
                if (!string.IsNullOrWhiteSpace(Material.AlbedoMap))
                {
                    Dependencies.Add(Material.AlbedoMap);
                }
                if (!string.IsNullOrWhiteSpace(Material.NormalMap))
                {
                    Dependencies.Add(Material.NormalMap);
                }
                if (!string.IsNullOrWhiteSpace(Material.MetallicRoughnessMap))
                {
                    Dependencies.Add(Material.MetallicRoughnessMap);
                }
                var ParsedJson = JsonNode.Parse(File.ReadAllText(SourcePath))!.ToJsonString(IndentedJsonOptions);
                return (NormalizeUtf8Lf(ParsedJson), Descriptor.Type, RelativePath, Dependencies);
            }

            if (string.Equals(Descriptor.Type, "Timeline", StringComparison.OrdinalIgnoreCase))
            {
                var Timeline = TimelineDocument.Parse(File.ReadAllText(SourcePath), SourcePath);
                foreach (var Track in Timeline.Tracks)
                {
                    foreach (var Clip in Track.Clips)
                    {
                        if (Clip.PlayableId.StartsWith("engine://", StringComparison.OrdinalIgnoreCase) ||
                            Clip.PlayableId.StartsWith("project://", StringComparison.OrdinalIgnoreCase))
                        {
                            Dependencies.Add(Clip.PlayableId);
                        }
                    }
                }
                return (NormalizeUtf8Lf(Timeline.Serialize()), Descriptor.Type, RelativePath, Dependencies);
            }

            if (string.Equals(Descriptor.Type, "RmlDocument", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Descriptor.Type, "StyleSheet", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Descriptor.Type, "GlobalStyleSheet", StringComparison.OrdinalIgnoreCase))
            {
                throw new CookException("SECOOK_LEGACY_UI_UNSUPPORTED",
                    $"Legacy UI asset '{Descriptor.Id}' ({Descriptor.Type}) is unsupported; migrate to UiDocument (.sui v2), UiTheme (.suitheme), or UiStyle (.suistyle).");
            }

            if (string.Equals(Descriptor.Type, "UiTheme", StringComparison.OrdinalIgnoreCase))
            {
                var Theme = UiThemeAsset.Parse(File.ReadAllText(SourcePath), SourcePath);
                return (NormalizeUtf8Lf(Theme.Serialize()), Descriptor.Type, RelativePath, Dependencies);
            }

            if (string.Equals(Descriptor.Type, "UiStyle", StringComparison.OrdinalIgnoreCase))
            {
                var Style = UiStyleAsset.Parse(File.ReadAllText(SourcePath), SourcePath);
                if (!string.IsNullOrWhiteSpace(Style.Theme))
                {
                    Dependencies.Add(Style.Theme);
                }
                foreach (var Preset in Style.Styles.Values)
                {
                    AddStyleStateDependencies(Preset.Normal, Dependencies);
                    if (Preset.Hovered is not null)
                    {
                        AddStyleStateDependencies(Preset.Hovered, Dependencies);
                    }
                    if (Preset.Pressed is not null)
                    {
                        AddStyleStateDependencies(Preset.Pressed, Dependencies);
                    }
                    if (Preset.Disabled is not null)
                    {
                        AddStyleStateDependencies(Preset.Disabled, Dependencies);
                    }
                    if (Preset.Focused is not null)
                    {
                        AddStyleStateDependencies(Preset.Focused, Dependencies);
                    }
                    if (Preset.Checked is not null)
                    {
                        AddStyleStateDependencies(Preset.Checked, Dependencies);
                    }
                    if (Preset.Selected is not null)
                    {
                        AddStyleStateDependencies(Preset.Selected, Dependencies);
                    }
                    if (Preset.Parts is not null)
                    {
                        foreach (var Part in Preset.Parts.Values)
                        {
                            AddStylePartDependencies(Part, Dependencies);
                        }
                    }
                }
                return (NormalizeUtf8Lf(Style.Serialize()), Descriptor.Type, RelativePath, Dependencies);
            }

            if (string.Equals(Descriptor.Type, "UiDocument", StringComparison.OrdinalIgnoreCase))
            {
                var Document = UiDocumentAsset.Parse(File.ReadAllText(SourcePath), SourcePath);
                if (!string.IsNullOrWhiteSpace(Document.Theme))
                {
                    Dependencies.Add(Document.Theme);
                }
                foreach (var StyleUri in Document.Styles)
                {
                    Dependencies.Add(StyleUri);
                }

                CollectRetainedUiDependencies(Descriptor, Document, Assets, Dependencies);
                ValidateRetainedUiContract(Descriptor, Document, Assets, UiContracts);

                var CookedDocument = Document;
                if (Document.DesignSamples.Count > 0)
                {
                    StrippedFields.Add(new CookStrippedFieldEntry(
                        Descriptor.Id,
                        "designSamples",
                        "Editor UI design samples stripped from cooked UiDocument"));
                    CookedDocument = Document.WithoutDesignSamples();
                }

                return (NormalizeUtf8Lf(CookedDocument.Serialize()), Descriptor.Type, RelativePath, Dependencies);
            }

            if (string.Equals(Descriptor.Type, "InputAction", StringComparison.OrdinalIgnoreCase))
            {
                var RawJson = File.ReadAllText(SourcePath);
                _ = InputRuntimeService.ParseActionAsset(RawJson, Descriptor);
                var Formatted = JsonNode.Parse(RawJson)!.ToJsonString(IndentedJsonOptions);
                return (NormalizeUtf8Lf(Formatted), Descriptor.Type, RelativePath, Dependencies);
            }

            if (string.Equals(Descriptor.Type, "InputMappingContext", StringComparison.OrdinalIgnoreCase))
            {
                var RawJson = File.ReadAllText(SourcePath);
                var Context = InputRuntimeService.ParseMappingContextAsset(RawJson, Descriptor, ActionIds);
                if (Context.Route == InputRoute.Editor)
                {
                    throw new CookException("SECOOK_EDITOR_ONLY_ASSET",
                        $"Editor InputMappingContext '{Descriptor.Id}' cannot be cooked for runtime.");
                }
                foreach (var Binding in Context.Bindings)
                {
                    Dependencies.Add(Binding.ActionId);
                }
                var Formatted = JsonNode.Parse(RawJson)!.ToJsonString(IndentedJsonOptions);
                return (NormalizeUtf8Lf(Formatted), Descriptor.Type, RelativePath, Dependencies);
            }

            if (string.Equals(Descriptor.Type, "Texture", StringComparison.OrdinalIgnoreCase))
            {
                if (TextureAsset.IsDescriptorPath(SourcePath))
                {
                    var Texture = AssetContent.LoadTexture(Assets, Descriptor.Id);
                    var ImagePath = Texture.ResolveImagePath(Assets, Descriptor);
                    _ = TextureImageDecoder.DecodeFile(ImagePath);
                    var ImageBytes = File.ReadAllBytes(ImagePath);
                    if (ImageBytes.Length == 0)
                    {
                        throw new CookException("SECOOK_ASSET_INVALID",
                            $"Texture image '{Texture.SourcePath}' for '{Descriptor.Id}' cannot be empty.");
                    }
                    var SidecarKey = $"{Descriptor.Source}|{Descriptor.OwnerId ?? string.Empty}|{Texture.SourcePath}";
                    SidecarFiles[SidecarKey] = new CookedSidecarFile(
                        Descriptor.Source,
                        Descriptor.OwnerId,
                        Texture.SourcePath,
                        ImageBytes);
                    return (NormalizeUtf8Lf(Texture.Serialize()), Descriptor.Type, RelativePath, Dependencies);
                }
                var LegacyBytes = File.ReadAllBytes(SourcePath);
                if (LegacyBytes.Length == 0)
                {
                    throw new CookException("SECOOK_ASSET_INVALID",
                        $"Binary asset '{Descriptor.Id}' cannot be empty.");
                }
                return (LegacyBytes, Descriptor.Type, RelativePath, Dependencies);
            }

            if (string.Equals(Descriptor.Type, "Audio", StringComparison.OrdinalIgnoreCase))
            {
                if (AudioClipAsset.IsDescriptorPath(SourcePath))
                {
                    var Audio = AssetContent.LoadAudioClip(Assets, Descriptor.Id);
                    var AudioPath = Audio.ResolveAudioPath(Assets, Descriptor);
                    ValidateAudioFileForCook(AudioPath);
                    var AudioBytes = File.ReadAllBytes(AudioPath);
                    if (AudioBytes.Length == 0)
                    {
                        throw new CookException("SECOOK_ASSET_INVALID",
                            $"Audio source '{Audio.SourcePath}' for '{Descriptor.Id}' cannot be empty.");
                    }
                    var SidecarKey = $"{Descriptor.Source}|{Descriptor.OwnerId ?? string.Empty}|{Audio.SourcePath}";
                    SidecarFiles[SidecarKey] = new CookedSidecarFile(
                        Descriptor.Source,
                        Descriptor.OwnerId,
                        Audio.SourcePath,
                        AudioBytes);
                    return (NormalizeUtf8Lf(Audio.Serialize()), Descriptor.Type, RelativePath, Dependencies);
                }
                var Bytes = File.ReadAllBytes(SourcePath);
                if (Bytes.Length == 0)
                {
                    throw new CookException("SECOOK_ASSET_INVALID",
                        $"Binary asset '{Descriptor.Id}' cannot be empty.");
                }
                if (AudioClipAsset.IsSupportedAudioExtension(SourcePath))
                {
                    ValidateAudioBytesForCook(Bytes, Path.GetExtension(SourcePath));
                }
                return (Bytes, Descriptor.Type, RelativePath, Dependencies);
            }

            var IsKnownDataAsset = DataAssetTypes.TryGet(Descriptor.Type, out _);
            if (!IsKnownDataAsset)
            {
                throw new CookException("SECOOK_UNKNOWN_ASSET_TYPE",
                    $"Unsupported or unregistered asset type '{Descriptor.Type}' on '{Descriptor.Id}'.");
            }
            var DataAssetInstance = DataAssetSerializer.Load(Assets, Descriptor.Id, DataAssetTypes);
            var SerializedDataAsset = DataAssetSerializer.Serialize(DataAssetInstance, Indented: true, Registry: Assets);
            CollectDataAssetDependencies(DataAssetInstance, Dependencies);
            return (NormalizeUtf8Lf(SerializedDataAsset), Descriptor.Type, RelativePath, Dependencies);
        }
        catch (CookException)
        {
            throw;
        }
        catch (Exception Exception) when (Exception is not CookException)
        {
            throw MapAssetValidationException(Exception, Descriptor.Id);
        }
    }

    private static void ValidateAudioFileForCook(string AudioPath)
    {
        using var Stream = AudioFormatDecoder.OpenStreamFile(AudioPath);
        DrainAudioStreamForValidation(Stream);
    }

    private static void ValidateAudioBytesForCook(byte[] AudioBytes, string Extension)
    {
        using var Stream = AudioFormatDecoder.OpenStreamBytes(AudioBytes, Extension);
        DrainAudioStreamForValidation(Stream);
    }

    private static void DrainAudioStreamForValidation(IAudioStreamSource Stream)
    {
        var ChunkBuffer = new float[4096 * Stream.Channels];
        while (true)
        {
            var FramesRead = Stream.ReadFrames(ChunkBuffer);
            if (FramesRead <= 0)
            {
                break;
            }
        }
    }

    private static CookException MapAssetValidationException(Exception Exception, string ObjectId)
    {
        if (Exception is FileNotFoundException NotFound)
        {
            if (NotFound.Message.Contains("FBX source", StringComparison.OrdinalIgnoreCase))
            {
                return new CookException("SECOOK_PROVENANCE_INVALID", NotFound.Message, NotFound);
            }
            return new CookException("SECOOK_MISSING_DEPENDENCY", NotFound.Message, NotFound);
        }
        if (Exception is KeyNotFoundException)
        {
            return new CookException("SECOOK_MISSING_DEPENDENCY", Exception.Message, Exception);
        }
        if (Exception is InvalidDataException Invalid)
        {
            if (Invalid.Message.Contains("hash mismatch", StringComparison.OrdinalIgnoreCase) ||
                Invalid.Message.Contains("sourcePath", StringComparison.OrdinalIgnoreCase) ||
                Invalid.Message.Contains("sourceSha256", StringComparison.OrdinalIgnoreCase))
            {
                return new CookException("SECOOK_PROVENANCE_INVALID", Invalid.Message, Invalid);
            }
            if (Invalid.Message.Contains("schema", StringComparison.OrdinalIgnoreCase))
            {
                return new CookException("SECOOK_SCHEMA_UNSUPPORTED", Invalid.Message, Invalid);
            }
            if (Invalid.Message.Contains("missing asset", StringComparison.OrdinalIgnoreCase) ||
                Invalid.Message.Contains("not registered", StringComparison.OrdinalIgnoreCase))
            {
                return new CookException("SECOOK_MISSING_DEPENDENCY", Invalid.Message, Invalid);
            }
            return new CookException("SECOOK_ASSET_INVALID", Invalid.Message, Invalid);
        }
        if (Exception is JsonException)
        {
            return new CookException("SECOOK_ASSET_INVALID",
                $"Invalid JSON in asset '{ObjectId}': {Exception.Message}", Exception);
        }
        if (Exception is System.Xml.XmlException)
        {
            return new CookException("SECOOK_ASSET_INVALID",
                $"Invalid XML in asset '{ObjectId}': {Exception.Message}", Exception);
        }
        return new CookException("SECOOK_ASSET_INVALID", Exception.Message, Exception);
    }

    private static void AddStyleStateDependencies(UiStyleStateData State, List<string> Dependencies)
    {
        if (!string.IsNullOrWhiteSpace(State.ImageAsset) &&
            (State.ImageAsset.StartsWith("engine://", StringComparison.OrdinalIgnoreCase) ||
             State.ImageAsset.StartsWith("project://", StringComparison.OrdinalIgnoreCase)))
        {
            Dependencies.Add(State.ImageAsset.Trim());
        }
    }

    private static void AddStylePartDependencies(UiStylePartData Part, List<string> Dependencies)
    {
        if (!string.IsNullOrWhiteSpace(Part.ImageAsset) &&
            (Part.ImageAsset.StartsWith("engine://", StringComparison.OrdinalIgnoreCase) ||
             Part.ImageAsset.StartsWith("project://", StringComparison.OrdinalIgnoreCase)))
        {
            Dependencies.Add(Part.ImageAsset.Trim());
        }
    }

    private static void CollectRetainedUiDependencies(
        AssetDescriptor Descriptor,
        UiDocumentAsset Document,
        AssetRegistry Assets,
        List<string> Dependencies)
    {
        foreach (var Node in Document.DescendantsAndSelf())
        {
            if (string.Equals(Node.Type, "WidgetUse", StringComparison.Ordinal))
            {
                var ComponentUri = Node.Props.ComponentAsset;
                if (string.IsNullOrWhiteSpace(ComponentUri))
                {
                    throw new CookException("SECOOK_ASSET_INVALID",
                        $"UI document '{Descriptor.Id}' node '{Node.Id}' is WidgetUse without props.componentAsset.");
                }
                var TargetAsset = Assets.Find(ComponentUri);
                if (TargetAsset is null || !TargetAsset.Exists)
                {
                    throw new CookException("SECOOK_MISSING_DEPENDENCY",
                        $"UI document '{Descriptor.Id}' references missing component asset '{ComponentUri}'.");
                }
                if (!string.Equals(TargetAsset.Type, "UiDocument", StringComparison.OrdinalIgnoreCase))
                {
                    throw new CookException("SECOOK_ASSET_INVALID",
                        $"WidgetUse '{Node.Id}' in '{Descriptor.Id}' must target a UiDocument asset, got '{TargetAsset.Type}'.");
                }
                Dependencies.Add(TargetAsset.Id);
            }

            if (!string.IsNullOrWhiteSpace(Node.Props.ImageAsset) &&
                (Node.Props.ImageAsset.StartsWith("engine://", StringComparison.OrdinalIgnoreCase) ||
                 Node.Props.ImageAsset.StartsWith("project://", StringComparison.OrdinalIgnoreCase)))
            {
                Dependencies.Add(Node.Props.ImageAsset.Trim());
            }
        }
    }

    private static void ValidateRetainedUiContract(
        AssetDescriptor Descriptor,
        UiDocumentAsset Document,
        AssetRegistry Assets,
        CookUiContractCatalog Catalog)
    {
        foreach (var Node in Document.DescendantsAndSelf())
        {
            for (var Index = 0; Index < Node.Behaviors.Count; Index++)
            {
                var BehaviorType = Node.Behaviors[Index].TypeId;
                UiBehaviorMetadata? BehMeta = null;
                if (!Catalog.TryFindBehavior(BehaviorType, out BehMeta) || BehMeta is null)
                {
                    throw new CookException("SECOOK_UI_BEHAVIOR_INVALID",
                        $"UI document '{Descriptor.Id}' node '{Node.Id}' attaches unregistered UiBehavior '{BehaviorType}'.");
                }
            }
        }

        if (Document.Animations.Count > 0)
        {
            var LocalNodeIds = Document.DescendantsAndSelf()
                .Select(Node => Node.Id)
                .ToHashSet(StringComparer.Ordinal);
            for (var ClipIndex = 0; ClipIndex < Document.Animations.Count; ClipIndex++)
            {
                var Clip = Document.Animations[ClipIndex];
                var Tracks = Clip.Tracks ?? Array.Empty<UiAnimationTrackData>();
                for (var TrackIndex = 0; TrackIndex < Tracks.Count; TrackIndex++)
                {
                    var Track = Tracks[TrackIndex];
                    if (!LocalNodeIds.Contains(Track.TargetId))
                    {
                        throw new CookException("SECOOK_UI_ANIMATION_INVALID",
                            $"UI document '{Descriptor.Id}' animation '{Clip.Name}' track '{Track.Property}' references missing widget '#{Track.TargetId}'.");
                    }
                }
            }
        }

        UiControllerMetadata? ControllerMeta = null;
        if (!string.IsNullOrWhiteSpace(Document.Controller))
        {
            if (!Catalog.TryFindController(Document.Controller, out ControllerMeta) || ControllerMeta is null)
            {
                throw new CookException("SECOOK_UI_CONTROLLER_INVALID",
                    $"UI document '{Descriptor.Id}' references unregistered UiController '{Document.Controller}'.");
            }
            ValidateDocumentControllerForCook(Descriptor, Document, ControllerMeta, Assets, Catalog);
        }

        CookUiViewModelEntry? CompiledEntry = null;
        UiViewModelContract? RuntimeEntry = null;
        if (!string.IsNullOrWhiteSpace(Document.ViewModelContract))
        {
            if (!Catalog.TryFindContract(Document.ViewModelContract, out CompiledEntry, out RuntimeEntry) ||
                CompiledEntry is null)
            {
                if (RuntimeEntry is null)
                {
                    throw new CookException("SECOOK_UI_CONTRACT_NOT_FOUND",
                        $"UI document '{Descriptor.Id}' references unregistered ViewModel contract '{Document.ViewModelContract}'.");
                }
                return;
            }
        }

        if (CompiledEntry is null && ControllerMeta is null)
        {
            return;
        }

        var ParameterNames = Document.Parameters
            .Select(P => P.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var CombinedCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (CompiledEntry is not null)
        {
            foreach (var Cmd in CompiledEntry.Commands)
            {
                CombinedCommands.Add(Cmd);
            }
        }
        if (ControllerMeta is not null)
        {
            foreach (var Cmd in CookUiContractCatalog.ExtractCommands(ControllerMeta.ControllerType))
            {
                CombinedCommands.Add(Cmd);
            }
        }

        var Scopes = new Stack<Type>();
        if (ControllerMeta is not null)
        {
            Scopes.Push(ControllerMeta.ControllerType);
        }
        if (CompiledEntry is not null)
        {
            Scopes.Push(CompiledEntry.ClrType);
        }
        var ContractLabel = CompiledEntry?.Key ?? ControllerMeta!.TypeId;
        ValidateNodeRecursive(Descriptor, Document.Root, ContractLabel, ParameterNames, CombinedCommands, Scopes);
    }

    private static void ValidateDocumentControllerForCook(
        AssetDescriptor Descriptor,
        UiDocumentAsset Document,
        UiControllerMetadata ControllerMeta,
        AssetRegistry Assets,
        CookUiContractCatalog Catalog)
    {
        var LocalNodes = Document.DescendantsAndSelf().ToDictionary(Node => Node.Id, StringComparer.Ordinal);
        for (var Index = 0; Index < ControllerMeta.WidgetSlots.Count; Index++)
        {
            var Slot = ControllerMeta.WidgetSlots[Index];
            UiWidgetNode? TargetNode = null;
            if (!LocalNodes.TryGetValue(Slot.WidgetId, out TargetNode) || TargetNode is null)
            {
                if (!Slot.Optional)
                {
                    throw new CookException("SECOOK_UI_CONTROLLER_INVALID",
                        $"UI document '{Descriptor.Id}' controller '{ControllerMeta.TypeId}' slot '{Slot.MemberName}' requires widget '#{Slot.WidgetId}'.");
                }
                continue;
            }
            if (!UiControllerRegistry.IsNodeCompatibleWithSlot(TargetNode, Slot))
            {
                throw new CookException("SECOOK_UI_CONTROLLER_INVALID",
                    $"UI document '{Descriptor.Id}' controller '{ControllerMeta.TypeId}' slot '{Slot.MemberName}' expects {Slot.ExpectedWidgetType.Name}, got {TargetNode.Type} '#{Slot.WidgetId}'.");
            }
        }

        for (var Index = 0; Index < ControllerMeta.ControllerSlots.Count; Index++)
        {
            var CtrlSlot = ControllerMeta.ControllerSlots[Index];
            UiWidgetNode? TargetNode = null;
            if (!LocalNodes.TryGetValue(CtrlSlot.NodeId, out TargetNode) || TargetNode is null)
            {
                if (!CtrlSlot.Optional)
                {
                    throw new CookException("SECOOK_UI_CONTROLLER_INVALID",
                        $"UI document '{Descriptor.Id}' controller '{ControllerMeta.TypeId}' slot '{CtrlSlot.MemberName}' requires child WidgetUse '#{CtrlSlot.NodeId}'.");
                }
                continue;
            }
            if (!string.Equals(TargetNode.Type, "WidgetUse", StringComparison.Ordinal))
            {
                throw new CookException("SECOOK_UI_CONTROLLER_INVALID",
                    $"UI document '{Descriptor.Id}' controller '{ControllerMeta.TypeId}' slot '{CtrlSlot.MemberName}' node '#{CtrlSlot.NodeId}' must be WidgetUse.");
            }
            var ChildAsset = Assets.Find(TargetNode.Props.ComponentAsset ?? string.Empty);
            var ChildPath = ChildAsset is null ? null : Assets.ResolvePath(ChildAsset);
            if (ChildAsset is null || !ChildAsset.Exists || ChildPath is null || !File.Exists(ChildPath))
            {
                throw new CookException("SECOOK_UI_CONTROLLER_INVALID",
                    $"UI document '{Descriptor.Id}' controller '{ControllerMeta.TypeId}' slot '{CtrlSlot.MemberName}' could not load WidgetUse component.");
            }
            var ChildDoc = UiDocumentAsset.Parse(File.ReadAllText(ChildPath), ChildPath);
            UiControllerMetadata? ChildMeta = null;
            if (string.IsNullOrWhiteSpace(ChildDoc.Controller) ||
                !Catalog.TryFindController(ChildDoc.Controller, out ChildMeta) ||
                ChildMeta is null ||
                !CtrlSlot.ExpectedControllerType.IsAssignableFrom(ChildMeta.ControllerType))
            {
                throw new CookException("SECOOK_UI_CONTROLLER_INVALID",
                    $"UI document '{Descriptor.Id}' WidgetUse '#{CtrlSlot.NodeId}' controller '{ChildDoc.Controller ?? "(none)"}' does not match {CtrlSlot.ExpectedControllerType.Name}.");
            }
        }

        var DefinedClips = new HashSet<string>(
            Document.Animations.Select(Clip => Clip.Name),
            StringComparer.OrdinalIgnoreCase);
        for (var Index = 0; Index < ControllerMeta.AnimationSlots.Count; Index++)
        {
            var AnimSlot = ControllerMeta.AnimationSlots[Index];
            if (!DefinedClips.Contains(AnimSlot.ClipName) && !AnimSlot.Optional)
            {
                throw new CookException("SECOOK_UI_CONTROLLER_INVALID",
                    $"UI document '{Descriptor.Id}' controller '{ControllerMeta.TypeId}' slot '{AnimSlot.MemberName}' requires animation clip '{AnimSlot.ClipName}'.");
            }
        }
    }

    private static void ValidateNodeRecursive(
        AssetDescriptor Descriptor,
        UiWidgetNode Node,
        string ContractLabel,
        HashSet<string> ParameterNames,
        HashSet<string> CombinedCommands,
        Stack<Type> Scopes)
    {
        if (string.Equals(Node.Type, "If", StringComparison.Ordinal))
        {
            var ConditionPath = Node.Props.ConditionPath;
            if (string.IsNullOrWhiteSpace(ConditionPath))
            {
                throw new CookException("SECOOK_UI_BINDING_INVALID",
                    $"UI document '{Descriptor.Id}' If node '{Node.Id}' requires props.conditionPath.");
            }
            ValidateBindingPathInScopes(Descriptor, Node.Id, ConditionPath, UiBindingMode.OneWay, ParameterNames, Scopes);
        }

        Type? PushedRepeatItem = null;
        if (string.Equals(Node.Type, "Repeat", StringComparison.Ordinal) ||
            (string.Equals(Node.Type, "ListView", StringComparison.Ordinal) &&
             !string.IsNullOrWhiteSpace(Node.Props.ItemsPath)))
        {
            var ItemsPath = Node.Props.ItemsPath;
            if (string.IsNullOrWhiteSpace(ItemsPath))
            {
                throw new CookException("SECOOK_UI_BINDING_INVALID",
                    $"UI document '{Descriptor.Id}' Repeat node '{Node.Id}' requires props.itemsPath.");
            }
            if (!TryResolveEnumerableInScopes(Scopes, ItemsPath, out PushedRepeatItem) || PushedRepeatItem is null)
            {
                throw new CookException("SECOOK_UI_BINDING_INVALID",
                    $"UI document '{Descriptor.Id}' {Node.Type} node '{Node.Id}' itemsPath '{ItemsPath}' does not resolve to a readable collection on contract '{ContractLabel}'.");
            }
        }

        if (Node.Bindings is not null)
        {
            foreach (var Pair in Node.Bindings)
            {
                ValidateBindingPathInScopes(Descriptor, Node.Id, Pair.Value.Path, Pair.Value.Mode, ParameterNames, Scopes);
            }
        }

        if (Node.Command is not null && !string.IsNullOrWhiteSpace(Node.Command.Name))
        {
            if (!CombinedCommands.Contains(Node.Command.Name))
            {
                throw new CookException("SECOOK_UI_COMMAND_INVALID",
                    $"UI document '{Descriptor.Id}' node '{Node.Id}' invokes unknown [UiCommand] '{Node.Command.Name}' on contract '{ContractLabel}'.");
            }
        }

        if (PushedRepeatItem is not null)
        {
            Scopes.Push(PushedRepeatItem);
        }
        try
        {
            for (var Index = 0; Index < Node.Children.Count; Index++)
            {
                ValidateNodeRecursive(Descriptor, Node.Children[Index], ContractLabel, ParameterNames, CombinedCommands, Scopes);
            }
        }
        finally
        {
            if (PushedRepeatItem is not null)
            {
                Scopes.Pop();
            }
        }
    }

    private static void ValidateBindingPathInScopes(
        AssetDescriptor Descriptor,
        string NodeId,
        string Path,
        UiBindingMode Mode,
        HashSet<string> ParameterNames,
        Stack<Type> Scopes)
    {
        if (Scopes.Count > 1)
        {
            if (string.Equals(Path, "$index", StringComparison.Ordinal) ||
                string.Equals(Path, "$item", StringComparison.Ordinal) ||
                string.Equals(Path, ".", StringComparison.Ordinal))
            {
                if (Mode == UiBindingMode.TwoWay)
                {
                    throw new CookException("SECOOK_UI_BINDING_INVALID",
                        $"UI document '{Descriptor.Id}' node '{NodeId}' binding '{Path}' cannot be TwoWay.");
                }
                return;
            }
            if (Path.StartsWith("$item.", StringComparison.Ordinal))
            {
                var SubPath = Path.Substring(6);
                CookUiPropertyResolution? ItemRes;
                if (CookUiContractCatalog.TryResolvePropertyPath(Scopes.Peek(), SubPath, out ItemRes) &&
                    ItemRes is not null && ItemRes.CanRead)
                {
                    if (Mode == UiBindingMode.TwoWay && !ItemRes.CanWrite)
                    {
                        throw new CookException("SECOOK_UI_BINDING_INVALID",
                            $"UI document '{Descriptor.Id}' node '{NodeId}' TwoWay binding '{Path}' target property is not writable.");
                    }
                    return;
                }
                throw new CookException("SECOOK_UI_BINDING_INVALID",
                    $"UI document '{Descriptor.Id}' node '{NodeId}' binding '{Path}' failed to resolve on repeat item type '{Scopes.Peek().Name}'.");
            }
        }

        foreach (var ScopeType in Scopes)
        {
            CookUiPropertyResolution? Resolution;
            if (CookUiContractCatalog.TryResolvePropertyPath(ScopeType, Path, out Resolution) &&
                Resolution is not null && Resolution.CanRead)
            {
                if (Mode == UiBindingMode.TwoWay && !Resolution.CanWrite)
                {
                    throw new CookException("SECOOK_UI_BINDING_INVALID",
                        $"UI document '{Descriptor.Id}' node '{NodeId}' TwoWay binding '{Path}' target property is not writable.");
                }
                return;
            }
        }

        if (ParameterNames.Contains(Path))
        {
            if (Mode == UiBindingMode.TwoWay)
            {
                throw new CookException("SECOOK_UI_BINDING_INVALID",
                    $"UI document '{Descriptor.Id}' node '{NodeId}' parameter binding '{Path}' cannot be TwoWay.");
            }
            return;
        }

        throw new CookException("SECOOK_UI_BINDING_INVALID",
            $"UI document '{Descriptor.Id}' node '{NodeId}' binding path '{Path}' does not exist on ViewModel contract '{Descriptor.Id}'.");
    }

    private static bool TryResolveEnumerableInScopes(
        Stack<Type> Scopes,
        string ItemsPath,
        out Type? ElementType)
    {
        foreach (var ScopeType in Scopes)
        {
            if (CookUiContractCatalog.TryResolveEnumerableElementType(ScopeType, ItemsPath, out ElementType))
            {
                return true;
            }
        }
        ElementType = null;
        return false;
    }

    private static SceneData ParseAndValidateScene(
        string Json,
        string SourcePath,
        ComponentRegistry ComponentRegistry,
        AssetRegistry Assets,
        DataAssetTypeRegistry DataAssetTypes,
        bool RequireCamera,
        out HashSet<string> Dependencies)
    {
        var CollectedDependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ComponentRegistry.AssetExists = (AssetId, ReferenceType) =>
        {
            var Found = ValidateSceneAssetReference(Assets, DataAssetTypes, AssetId, ReferenceType);
            if (Found)
            {
                CollectedDependencies.Add(AssetId);
            }
            return Found;
        };

        SceneData Scene;
        try
        {
            Scene = SceneData.Parse(Json, ComponentRegistry);
            Scene.Validate(ComponentRegistry, cook: true);
        }
        catch (InvalidDataException Exception)
        {
            if (Exception.Message.StartsWith("Unknown component ", StringComparison.Ordinal))
            {
                throw new CookException("SECOOK_UNKNOWN_COMPONENT", Exception.Message, Exception);
            }
            if (Exception.Message.Contains("schema", StringComparison.OrdinalIgnoreCase) ||
                Exception.Message.StartsWith("WORLD_UNSUPPORTED_SCHEMA", StringComparison.Ordinal))
            {
                throw new CookException("SECOOK_SCHEMA_UNSUPPORTED", Exception.Message, Exception);
            }
            if (Exception.Message.Contains("asset reference", StringComparison.OrdinalIgnoreCase))
            {
                throw new CookException("SECOOK_MISSING_DEPENDENCY", Exception.Message, Exception);
            }
            throw new CookException("SECOOK_WORLD_INVALID",
                $"Invalid scene '{SourcePath}': {Exception.Message}", Exception);
        }
        finally
        {
            ComponentRegistry.AssetExists = null;
        }

        if (RequireCamera)
        {
            var CameraEntity = Scene.ActiveCameraId is null
                ? null
                : Scene.Entities.FirstOrDefault(Entity =>
                    string.Equals(Entity.EntityId, Scene.ActiveCameraId, StringComparison.Ordinal));
            var HasCamera = CameraEntity is not null &&
                CameraEntity.Components.Any(Component =>
                    string.Equals(Component.TypeId, "engine.camera", StringComparison.Ordinal));
            if (!HasCamera)
            {
                throw new CookException("SECOOK_CAMERA_REQUIRED",
                    $"Startup world '{SourcePath}' requires an active Camera entity for Game target.");
            }
        }

        foreach (var Entity in Scene.Entities)
        {
            var SkeletalMesh = Entity.Components.FirstOrDefault(Component =>
                Component.TypeId == "engine.skeletal-mesh");
            var SkeletalMeshId = SkeletalMesh?.State["Mesh"]?.GetValue<string?>();
            var Animator = Entity.Components.FirstOrDefault(Component =>
                Component.TypeId == "engine.animator");
            if (Animator is not null && !string.IsNullOrWhiteSpace(SkeletalMeshId))
            {
                var ControllerId = Animator.State["Controller"]?.GetValue<string?>();
                var ClipId = Animator.State["Clip"]?.GetValue<string?>();
                try
                {
                    if (!string.IsNullOrWhiteSpace(ControllerId))
                    {
                        AnimationStateMachineContent.ValidateDependencies(Assets, ControllerId, SkeletalMeshId);
                    }
                    else if (!string.IsNullOrWhiteSpace(ClipId))
                    {
                        _ = AnimatorContent.Resolve(Assets, ClipId, SkeletalMeshId);
                    }
                }
                catch (Exception Exception) when (Exception is not CookException)
                {
                    throw MapAssetValidationException(Exception, ControllerId ?? ClipId ?? SourcePath);
                }
            }
        }

        Dependencies = CollectedDependencies;
        return Scene;
    }

    private static bool ValidateSceneAssetReference(
        AssetRegistry Assets,
        DataAssetTypeRegistry DataAssetTypes,
        string AssetId,
        Type ReferenceType)
    {
        var Descriptor = Assets.Find(AssetId);
        if (Descriptor is null || !Descriptor.Exists)
        {
            return false;
        }
        if (IsEditorOnlyAsset(Descriptor, Assets))
        {
            throw new CookException("SECOOK_EDITOR_ONLY_ASSET",
                $"Scene references Editor-only asset '{AssetId}'.");
        }
        var CustomAttribute = ReferenceType.GetCustomAttribute<DataAssetTypeAttribute>(false);
        if (CustomAttribute is not null)
        {
            return string.Equals(Descriptor.Type, CustomAttribute.TypeId, StringComparison.OrdinalIgnoreCase);
        }
        if (ReferenceType == typeof(DataAsset) ||
            ReferenceType.IsSubclassOf(typeof(DataAsset)))
        {
            return DataAssetTypes.TryGet(Descriptor.Type, out var DescriptorType) &&
                DescriptorType is not null &&
                ReferenceType.IsAssignableFrom(DescriptorType.RuntimeType);
        }
        var Expected = ComponentValue.AssetTypeName(ReferenceType);
        if (string.Equals(Expected, "Mesh", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Expected, "StaticMesh", StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(Descriptor.Type, "Mesh", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Descriptor.Type, "StaticMesh", StringComparison.OrdinalIgnoreCase);
        }
        return string.Equals(Descriptor.Type, Expected, StringComparison.OrdinalIgnoreCase);
    }

    private static void CollectDataAssetDependencies(object Value, List<string> Dependencies)
    {
        var Visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        Walk(Value);

        void Walk(object? Node)
        {
            if (Node is null)
            {
                return;
            }
            if (Node is IAssetReference AssetReference)
            {
                if (!string.IsNullOrWhiteSpace(AssetReference.Id))
                {
                    Dependencies.Add(AssetReference.Id);
                }
                return;
            }
            var Type = Node.GetType();
            if (Type.IsPrimitive || Type.IsEnum || Type == typeof(string) || Type == typeof(decimal))
            {
                return;
            }
            if (!Type.IsValueType && !Visited.Add(Node))
            {
                return;
            }
            if (Node is IDictionary Dictionary)
            {
                foreach (var Key in Dictionary.Keys.Cast<object>().OrderBy(Item => Item.ToString(), StringComparer.Ordinal))
                {
                    Walk(Dictionary[Key]);
                }
                return;
            }
            if (Node is IEnumerable Enumerable)
            {
                foreach (var Item in Enumerable)
                {
                    Walk(Item);
                }
                return;
            }
            foreach (var Property in Type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (Property.CanRead && Property.GetIndexParameters().Length == 0)
                {
                    Walk(Property.GetValue(Node));
                }
            }
        }
    }

    private static void CollectAssemblyAssetUris(
        string AssemblyPath,
        AssetRegistry Assets,
        HashSet<string> Output)
    {
        using var Stream = File.OpenRead(AssemblyPath);
        using var Reader = new PEReader(Stream);
        if (!Reader.HasMetadata)
        {
            return;
        }
        var Metadata = Reader.GetMetadataReader();
        var Handle = default(UserStringHandle);
        while (!(Handle = Metadata.GetNextHandle(Handle)).IsNil)
        {
            var Literal = Metadata.GetUserString(Handle);
            if (!string.IsNullOrWhiteSpace(Literal) &&
                AssetUriPattern.IsMatch(Literal) &&
                Assets.Find(Literal) is not null)
            {
                Output.Add(Literal);
            }
        }
    }

    private static bool IsEditorOnlyAsset(AssetDescriptor Descriptor, AssetRegistry Assets)
    {
        if (string.Equals(Descriptor.Type, "FBXSource", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (Descriptor.Source == AssetSource.Engine &&
            (Descriptor.Id.StartsWith("engine://input/actions/editor.", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(Descriptor.Id, "engine://input/contexts/editor", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        if (string.Equals(Descriptor.Type, "InputMappingContext", StringComparison.OrdinalIgnoreCase))
        {
            var PathValue = Assets.ResolvePath(Descriptor);
            if (PathValue is not null && File.Exists(PathValue))
            {
                try
                {
                    using var Doc = JsonDocument.Parse(File.ReadAllText(PathValue));
                    if (Doc.RootElement.TryGetProperty("route", out var RouteElement) &&
                        RouteElement.ValueKind == JsonValueKind.String &&
                        string.Equals(RouteElement.GetString(), "Editor", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                catch
                {
                    return false;
                }
            }
        }
        return false;
    }

    private static IReadOnlyList<string> CollectExcludedEditorModules(
        JsonElement ProjectJson,
        string ProjectRoot,
        string EngineRoot,
        IReadOnlyList<string> EffectivePluginUris)
    {
        var Excluded = new List<string>();
        void InspectCsproj(string FullPath)
        {
            if (!File.Exists(FullPath))
            {
                return;
            }
            var Document = XDocument.Load(FullPath);
            var ModuleType = Document.Descendants()
                .FirstOrDefault(Element => Element.Name.LocalName == "SharpEngineModuleType")?.Value;
            if (!string.Equals(ModuleType, "Editor", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            var ModuleId = Document.Descendants()
                .FirstOrDefault(Element => Element.Name.LocalName == "SharpEngineModuleId")?.Value
                ?? Path.GetFileNameWithoutExtension(FullPath);
            Excluded.Add(ModuleId);
        }

        foreach (var Item in ProjectJson.GetProperty("modules").EnumerateArray())
        {
            var Relative = Item.GetString();
            if (!string.IsNullOrWhiteSpace(Relative))
            {
                InspectCsproj(Path.GetFullPath(Path.Combine(ProjectRoot, Relative)));
            }
        }
        foreach (var PluginUri in EffectivePluginUris)
        {
            var PluginManifestPath = PluginConfiguration.ResolveManifest(EngineRoot, ProjectRoot, PluginUri);
            var PluginRoot = Path.GetDirectoryName(PluginManifestPath)!;
            using var PluginDoc = JsonDocument.Parse(File.ReadAllText(PluginManifestPath));
            if (PluginDoc.RootElement.TryGetProperty("modules", out var ModulesElement) &&
                ModulesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var Item in ModulesElement.EnumerateArray())
                {
                    var Relative = Item.GetString();
                    if (!string.IsNullOrWhiteSpace(Relative))
                    {
                        InspectCsproj(Path.GetFullPath(Path.Combine(PluginRoot, Relative)));
                    }
                }
            }
        }
        return Excluded;
    }

    private static IReadOnlyList<string> CollectExcludedSourceDirectories(
        string EngineRoot,
        string ProjectRoot,
        IReadOnlyList<string> EffectivePluginUris)
    {
        var Excluded = new List<string>();
        if (Directory.Exists(Path.Combine(ProjectRoot, "Source")))
        {
            Excluded.Add("Project/Source");
        }
        if (Directory.Exists(Path.Combine(ProjectRoot, "Resources", "SourceAssets")))
        {
            Excluded.Add("Project/Resources/SourceAssets");
        }
        if (Directory.Exists(Path.Combine(EngineRoot, "Resources", "SourceAssets")))
        {
            Excluded.Add("Engine/Resources/SourceAssets");
        }
        foreach (var PluginUri in EffectivePluginUris)
        {
            var PluginManifestPath = PluginConfiguration.ResolveManifest(EngineRoot, ProjectRoot, PluginUri);
            var PluginRoot = Path.GetDirectoryName(PluginManifestPath)!;
            var PluginName = Path.GetFileName(PluginRoot);
            if (Directory.Exists(Path.Combine(PluginRoot, "Source")))
            {
                Excluded.Add($"Plugins/{PluginName}/Source");
            }
            if (Directory.Exists(Path.Combine(PluginRoot, "Resources", "SourceAssets")))
            {
                Excluded.Add($"Plugins/{PluginName}/Resources/SourceAssets");
            }
        }
        return Excluded;
    }

    private static string ComputeCookInputFingerprint(
        string EngineId,
        string EngineVersion,
        string Platform,
        string Configuration,
        string Target,
        string ProjectId,
        string StartupRelativePath,
        string StartupFullPath,
        HashSet<string> Roots,
        IReadOnlyList<string> RuntimeModuleFingerprints,
        IReadOnlyList<string> EffectivePluginUris,
        string EngineRoot,
        string ProjectRoot,
        IEnumerable<AssetDescriptor> ReachableDescriptors,
        IEnumerable<CookedSidecarFile> SidecarFiles,
        AssetRegistry Assets)
    {
        var Builder = new StringBuilder();
        Builder.Append("engine=").Append(EngineId).Append('@').Append(EngineVersion).Append('\n');
        Builder.Append("tuple=").Append(Platform).Append('/').Append(Configuration).Append('/').Append(Target).Append('\n');
        Builder.Append("project=").Append(ProjectId).Append('\n');
        Builder.Append("startup=").Append(StartupRelativePath).Append(':')
            .Append(CookBundleRuntime.ComputeFileSha256Hex(StartupFullPath)).Append('\n');
        foreach (var Root in Roots.OrderBy(Item => Item, StringComparer.Ordinal))
        {
            Builder.Append("root=").Append(Root).Append('\n');
        }
        foreach (var ModuleFingerprint in RuntimeModuleFingerprints.OrderBy(Item => Item, StringComparer.Ordinal))
        {
            Builder.Append("module=").Append(ModuleFingerprint).Append('\n');
        }
        foreach (var PluginUri in EffectivePluginUris.OrderBy(Item => Item, StringComparer.Ordinal))
        {
            var PluginManifest = PluginConfiguration.ResolveManifest(EngineRoot, ProjectRoot, PluginUri);
            Builder.Append("plugin=").Append(PluginUri).Append(':')
                .Append(CookBundleRuntime.ComputeFileSha256Hex(PluginManifest)).Append('\n');
        }
        foreach (var Descriptor in ReachableDescriptors.OrderBy(Item => Item.Id, StringComparer.Ordinal))
        {
            var FullPath = Assets.ResolvePath(Descriptor)!;
            Builder.Append("asset=").Append(Descriptor.Id).Append('|').Append(Descriptor.Type)
                .Append('|').Append(CookBundleRuntime.ComputeFileSha256Hex(FullPath)).Append('\n');
        }
        foreach (var Sidecar in SidecarFiles
            .OrderBy(Item => Item.Source)
            .ThenBy(Item => Item.OwnerId ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(Item => Item.ContentRelativePath, StringComparer.Ordinal))
        {
            Builder.Append("sidecar=").Append(Sidecar.Source).Append('|')
                .Append(Sidecar.OwnerId ?? string.Empty).Append('|')
                .Append(Sidecar.ContentRelativePath).Append('|')
                .Append(CookBundleRuntime.ComputeSha256Hex(Sidecar.Bytes)).Append('\n');
        }
        return CookBundleRuntime.ComputeSha256Hex(Encoding.UTF8.GetBytes(Builder.ToString()));
    }

    private static string ValidateStartupWorldPath(JsonElement ProjectJson, string ProjectRoot)
    {
        if (!ProjectJson.TryGetProperty("world", out var WorldSection) ||
            WorldSection.ValueKind != JsonValueKind.Object ||
            !WorldSection.TryGetProperty("startup", out var StartupElement) ||
            StartupElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(StartupElement.GetString()))
        {
            throw new CookException("SECOOK_STARTUP_MISSING",
                "Project world.startup must name a saved .sworld file.");
        }
        var RawStartup = StartupElement.GetString()!.Trim().Replace('\\', '/');
        var FullProjectRoot = Path.GetFullPath(ProjectRoot).TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var FullStartup = Path.GetFullPath(Path.Combine(ProjectRoot, RawStartup));
        if (!FullStartup.StartsWith(FullProjectRoot, StringComparison.OrdinalIgnoreCase) ||
            !FullStartup.EndsWith(".sworld", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(FullStartup))
        {
            throw new CookException("SECOOK_STARTUP_MISSING",
                $"Project world.startup must resolve to an existing project .sworld: '{RawStartup}'");
        }
        return CookManifest.NormalizeRelativePath(RawStartup, "world.startup");
    }

    private static string ResolveMountContentRoot(AssetRegistry Assets, AssetDescriptor Descriptor)
    {
        var OwnerRoot = Descriptor.OwnerId is null
            ? (Descriptor.Source == AssetSource.Engine ? Assets.EngineRoot : Assets.ProjectRoot!)
            : Assets.Plugins.First(Plugin => Plugin.Source == Descriptor.Source &&
                string.Equals(Plugin.Id, Descriptor.OwnerId, StringComparison.OrdinalIgnoreCase)).Root;
        return Path.GetFullPath(Path.Combine(OwnerRoot, "Content")).TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
    }

    private static byte[] NormalizeUtf8Lf(string Text)
    {
        var Normalized = Text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n') + "\n";
        return Encoding.UTF8.GetBytes(Normalized);
    }

    private static string ResolveEngineRoot(string ExplicitRoot)
    {
        var Candidate = string.IsNullOrWhiteSpace(ExplicitRoot)
            ? Directory.GetCurrentDirectory()
            : Path.GetFullPath(ExplicitRoot);
        while (!string.IsNullOrEmpty(Candidate))
        {
            if (File.Exists(Path.Combine(Candidate, "engine.json")))
            {
                return Candidate;
            }
            var Parent = Path.GetDirectoryName(Candidate);
            if (Parent is null || Parent == Candidate)
            {
                break;
            }
            Candidate = Parent;
        }
        throw new CookException("SECOOK_ENGINE_MISSING",
            "Could not locate engine.json from --engine-root or working directory.");
    }

    private static string RequiredString(JsonElement Object, string Property, string ErrorCode)
    {
        if (!Object.TryGetProperty(Property, out var Element) ||
            Element.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(Element.GetString()))
        {
            throw new CookException(ErrorCode, $"Missing or empty '{Property}'.");
        }
        return Element.GetString()!.Trim();
    }

    private static string ResolveLayoutPath(string Root, string Template, string Platform,
        string Configuration, string Target)
    {
        var Relative = Template
            .Replace("{platform}", Platform, StringComparison.Ordinal)
            .Replace("{configuration}", Configuration, StringComparison.Ordinal)
            .Replace("{target}", Target, StringComparison.Ordinal);
        return Path.GetFullPath(Path.Combine(Root, Relative));
    }

    private sealed class CookModuleLoadContext(string ProjectBinariesDir, string EngineBinariesDir)
        : AssemblyLoadContext(isCollectible: true)
    {
        private static readonly Assembly[] SharedAssemblies =
        [
            typeof(AssetRegistry).Assembly,
            typeof(TimelineRuntimeModule).Assembly,
            typeof(DedicatedServerSession).Assembly,
        ];

        protected override Assembly? Load(AssemblyName Name)
        {
            foreach (var Shared in SharedAssemblies)
            {
                if (AssemblyName.ReferenceMatchesDefinition(Shared.GetName(), Name))
                {
                    return Shared;
                }
            }
            if (string.IsNullOrWhiteSpace(Name.Name))
            {
                return null;
            }
            var ProjectCandidate = Path.Combine(ProjectBinariesDir, Name.Name + ".dll");
            if (File.Exists(ProjectCandidate))
            {
                return LoadFromAssemblyPath(ProjectCandidate);
            }
            var EngineCandidate = Path.Combine(EngineBinariesDir, Name.Name + ".dll");
            if (File.Exists(EngineCandidate))
            {
                return LoadFromAssemblyPath(EngineCandidate);
            }
            return null;
        }
    }
}
