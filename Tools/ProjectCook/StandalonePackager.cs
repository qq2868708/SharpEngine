using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Plugins;

namespace SharpEngine.ProjectCook;

internal static class StandalonePackager
{
    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true,
    };

    private static readonly string[] ExcludedEnginePrefixes =
    [
        "SharpEngine.Editor",
        "SharpEngine.Timeline.Editor",
        "SharpEngine.Animation.Editor",
    ];

    private static readonly HashSet<string> ShippingExcludedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdb",
        ".ilk",
        ".exp",
        ".lib",
    };

    internal static void WriteCookedOutput(ProjectCookResult CookResult, string OutputDirectory)
    {
        StageAndSwap(OutputDirectory, StagingDir =>
        {
            WriteCookedContentTree(
                CookResult,
                Path.Combine(StagingDir, "Engine"),
                Path.Combine(StagingDir, "Project"),
                IncludeEmptyPluginManifests: false);
            WriteDeterministicText(
                Path.Combine(StagingDir, "cook-manifest.json"),
                CookResult.Manifest.Serialize());
        });
    }

    internal static void WriteStandalonePackage(ProjectCookResult CookResult, string OutputDirectory)
    {
        StageAndSwap(OutputDirectory, StagingDir =>
        {
            var EngineOutRoot = Path.Combine(StagingDir, "Engine");
            var ProjectOutRoot = Path.Combine(StagingDir, "Project");
            Directory.CreateDirectory(EngineOutRoot);
            Directory.CreateDirectory(ProjectOutRoot);

            WriteCookedEngineManifest(CookResult, EngineOutRoot);
            CopyEngineTargetBinaries(CookResult, EngineOutRoot);
            CopyRuntimeResources(
                Path.Combine(CookResult.EngineRoot, "Resources"),
                Path.Combine(EngineOutRoot, "Resources"));

            WriteCookedContentTree(
                CookResult,
                EngineOutRoot,
                ProjectOutRoot,
                IncludeEmptyPluginManifests: true);

            CopyPluginsRuntimeMetadataAndResources(CookResult, EngineOutRoot, ProjectOutRoot);

            var ConfigDir = Path.Combine(CookResult.ProjectRoot, "Config");
            if (Directory.Exists(ConfigDir))
            {
                CopyDirectoryFiltered(ConfigDir, Path.Combine(ProjectOutRoot, "Config"), ExcludeSourceAssets: false);
            }
            CopyRuntimeResources(
                Path.Combine(CookResult.ProjectRoot, "Resources"),
                Path.Combine(ProjectOutRoot, "Resources"));

            WriteDeterministicText(
                Path.Combine(ProjectOutRoot, "Cooked", "cook-manifest.json"),
                CookResult.Manifest.Serialize());

            var ProjectManifestName = Path.GetFileName(CookResult.ProjectManifestPath);
            var PackagedProjectManifestPath = Path.Combine(ProjectOutRoot, ProjectManifestName);
            WritePackagedProjectManifest(CookResult, PackagedProjectManifestPath);
            CopyRuntimeModuleBinariesAndManifest(CookResult, ProjectOutRoot, PackagedProjectManifestPath);
            WriteLauncherScript(CookResult, StagingDir, ProjectManifestName);
        });
    }

    private static void WriteCookedContentTree(
        ProjectCookResult CookResult,
        string EngineOutRoot,
        string ProjectOutRoot,
        bool IncludeEmptyPluginManifests)
    {
        var EngineRootAssets = new List<CookedAssetEntry>();
        var ProjectRootAssets = new List<CookedAssetEntry>();
        var PluginAssetBuckets = new Dictionary<(AssetSource Source, string PluginId), List<CookedAssetEntry>>();

        foreach (var Cooked in CookResult.CookedAssets)
        {
            var Entry = Cooked.Entry;
            var ContentDir = ResolveMountContentDirectory(CookResult, EngineOutRoot, ProjectOutRoot, Entry.Source, Entry.Plugin);
            var TargetFile = Path.Combine(ContentDir, Entry.CookedPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(TargetFile)!);
            File.WriteAllBytes(TargetFile, Cooked.Bytes);

            if (Entry.Plugin is not null)
            {
                var SourceKind = string.Equals(Entry.Source, "Engine", StringComparison.Ordinal)
                    ? AssetSource.Engine
                    : AssetSource.Project;
                var BucketKey = (SourceKind, Entry.Plugin);
                if (!PluginAssetBuckets.TryGetValue(BucketKey, out var Bucket))
                {
                    Bucket = [];
                    PluginAssetBuckets[BucketKey] = Bucket;
                }
                Bucket.Add(Entry);
            }
            else if (string.Equals(Entry.Source, "Engine", StringComparison.Ordinal))
            {
                EngineRootAssets.Add(Entry);
            }
            else
            {
                ProjectRootAssets.Add(Entry);
            }
        }

        foreach (var Sidecar in CookResult.SidecarFiles)
        {
            var ContentDir = ResolveMountContentDirectory(
                CookResult,
                EngineOutRoot,
                ProjectOutRoot,
                Sidecar.Source.ToString(),
                Sidecar.OwnerId);
            var SidecarFile = Path.Combine(ContentDir, Sidecar.ContentRelativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(SidecarFile)!);
            File.WriteAllBytes(SidecarFile, Sidecar.Bytes);
        }

        var StartupDestination = Path.Combine(ProjectOutRoot, CookResult.StartupWorldRelativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(StartupDestination)!);
        File.WriteAllBytes(StartupDestination, CookResult.StartupWorldBytes);

        WriteStrippedAssetManifest(
            Path.Combine(EngineOutRoot, "Content", "Assets", "assets.json"),
            EngineRootAssets,
            PrefixToStrip: string.Empty);
        WriteStrippedAssetManifest(
            Path.Combine(ProjectOutRoot, "Content", "Assets", "assets.json"),
            ProjectRootAssets,
            PrefixToStrip: string.Empty);

        foreach (var PluginUri in CookResult.EffectivePluginUris)
        {
            var PluginManifestPath = PluginConfiguration.ResolveManifest(
                CookResult.EngineRoot, CookResult.ProjectRoot, PluginUri);
            using var PluginDoc = JsonDocument.Parse(File.ReadAllText(PluginManifestPath));
            var PluginId = PluginDoc.RootElement.GetProperty("id").GetString()!;
            JsonElement AssetsNode = default;
            JsonElement ManifestNode = default;
            var HasAssets = PluginDoc.RootElement.TryGetProperty("assets", out AssetsNode) &&
                AssetsNode.ValueKind == JsonValueKind.Object;
            var HasManifest = HasAssets &&
                AssetsNode.TryGetProperty("manifest", out ManifestNode) &&
                ManifestNode.ValueKind == JsonValueKind.String;
            if (!HasManifest)
            {
                continue;
            }
            var IsEngine = PluginUri.StartsWith("engine://", StringComparison.OrdinalIgnoreCase);
            var SourceKind = IsEngine ? AssetSource.Engine : AssetSource.Project;
            var HasEntries = PluginAssetBuckets.TryGetValue((SourceKind, PluginId), out var Entries);
            if (!HasEntries && !IncludeEmptyPluginManifests)
            {
                continue;
            }
            var PluginOutRoot = ResolveMountRootDirectory(CookResult, EngineOutRoot, ProjectOutRoot,
                SourceKind.ToString(), PluginId);
            var ManifestRelative = ManifestNode.GetString()!.Replace('/', Path.DirectorySeparatorChar);
            WriteStrippedAssetManifest(
                Path.Combine(PluginOutRoot, ManifestRelative),
                HasEntries ? Entries! : Array.Empty<CookedAssetEntry>(),
                PrefixToStrip: $"plugins/{PluginId}/");
        }
    }

    private static void WriteStrippedAssetManifest(
        string DestinationPath,
        IReadOnlyList<CookedAssetEntry> Entries,
        string PrefixToStrip)
    {
        var AssetNodes = new JsonArray();
        foreach (var Entry in Entries.OrderBy(Item => Item.Id, StringComparer.Ordinal))
        {
            var Separator = Entry.Id.IndexOf("://", StringComparison.Ordinal);
            var ShortId = Separator >= 0 ? Entry.Id[(Separator + 3)..] : Entry.Id;
            if (PrefixToStrip.Length > 0 &&
                ShortId.StartsWith(PrefixToStrip, StringComparison.OrdinalIgnoreCase))
            {
                ShortId = ShortId[PrefixToStrip.Length..];
            }
            var AssetName = Path.GetFileNameWithoutExtension(Entry.CookedPath);
            AssetNodes.Add(new JsonObject
            {
                ["id"] = ShortId,
                ["type"] = Entry.Type,
                ["name"] = AssetName,
                ["path"] = Entry.CookedPath,
            });
        }
        var Manifest = new JsonObject
        {
            ["$schema"] = "https://sharpengine.dev/schemas/assets-v2.json",
            ["schemaVersion"] = AssetRegistry.ManifestSchemaVersion,
            ["assets"] = AssetNodes,
        };
        WriteDeterministicText(DestinationPath,
            Manifest.ToJsonString(IndentedJsonOptions).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
    }

    private static void WriteCookedEngineManifest(ProjectCookResult CookResult, string EngineOutRoot)
    {
        var SourceEngineManifest = JsonNode.Parse(File.ReadAllText(
            Path.Combine(CookResult.EngineRoot, "engine.json")))!.AsObject();
        SourceEngineManifest.Remove("worldPresets");
        WriteDeterministicText(
            Path.Combine(EngineOutRoot, "engine.json"),
            SourceEngineManifest.ToJsonString(IndentedJsonOptions).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
    }

    private static void CopyEngineTargetBinaries(ProjectCookResult CookResult, string EngineOutRoot)
    {
        var RelativeBinaries = Path.Combine("Binaries", CookResult.Platform, CookResult.Configuration, CookResult.Target);
        var SourceBinaries = Path.Combine(CookResult.EngineRoot, RelativeBinaries);
        if (!Directory.Exists(SourceBinaries))
        {
            throw new CookException("SECOOK_ENGINE_BINARIES_MISSING",
                $"Engine {CookResult.Target}/{CookResult.Configuration} binaries were not built: {SourceBinaries}");
        }
        var DestinationBinaries = Path.Combine(EngineOutRoot, RelativeBinaries);
        Directory.CreateDirectory(DestinationBinaries);

        foreach (var FilePath in Directory.EnumerateFiles(SourceBinaries, "*", SearchOption.TopDirectoryOnly))
        {
            var FileName = Path.GetFileName(FilePath);
            if (ExcludedEnginePrefixes.Any(Prefix => FileName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            if (string.Equals(CookResult.Configuration, "Shipping", StringComparison.Ordinal) &&
                ShippingExcludedExtensions.Contains(Path.GetExtension(FileName)))
            {
                continue;
            }
            File.Copy(FilePath, Path.Combine(DestinationBinaries, FileName), overwrite: true);
        }

        var ShadersDir = Path.Combine(SourceBinaries, "Shaders");
        if (Directory.Exists(ShadersDir))
        {
            CopyDirectoryFiltered(ShadersDir, Path.Combine(DestinationBinaries, "Shaders"), ExcludeSourceAssets: false);
        }
    }

    private static void CopyPluginsRuntimeMetadataAndResources(
        ProjectCookResult CookResult,
        string EngineOutRoot,
        string ProjectOutRoot)
    {
        foreach (var PluginUri in CookResult.EffectivePluginUris)
        {
            var SourceManifest = PluginConfiguration.ResolveManifest(CookResult.EngineRoot, CookResult.ProjectRoot, PluginUri);
            var SourcePluginRoot = Path.GetDirectoryName(SourceManifest)!;
            var IsEngine = PluginUri.StartsWith("engine://", StringComparison.OrdinalIgnoreCase);
            var OwnerRoot = IsEngine ? CookResult.EngineRoot : CookResult.ProjectRoot;
            var OutOwnerRoot = IsEngine ? EngineOutRoot : ProjectOutRoot;
            var RelativeManifest = Path.GetRelativePath(OwnerRoot, SourceManifest);
            var DestinationManifest = Path.Combine(OutOwnerRoot, RelativeManifest);
            Directory.CreateDirectory(Path.GetDirectoryName(DestinationManifest)!);
            File.Copy(SourceManifest, DestinationManifest, overwrite: true);

            var SourceResources = Path.Combine(SourcePluginRoot, "Resources");
            if (Directory.Exists(SourceResources))
            {
                var DestinationPluginRoot = Path.GetDirectoryName(DestinationManifest)!;
                CopyRuntimeResources(SourceResources, Path.Combine(DestinationPluginRoot, "Resources"));
            }
        }
    }

    private static void WritePackagedProjectManifest(ProjectCookResult CookResult, string PackagedManifestPath)
    {
        var SourceManifest = JsonNode.Parse(File.ReadAllText(CookResult.ProjectManifestPath))!.AsObject();
        var OutputManifest = new JsonObject
        {
            ["$schema"] = SourceManifest["$schema"]?.DeepClone() ?? "https://sharpengine.dev/schemas/project-v3.json",
            ["schemaVersion"] = 3,
            ["projectId"] = CookResult.Manifest.ProjectId,
            ["displayName"] = SourceManifest["displayName"]?.DeepClone() ?? CookResult.Manifest.ProjectId,
        };
        if (SourceManifest["renderBackends"] is { } BackendsNode)
        {
            OutputManifest["renderBackends"] = BackendsNode.DeepClone();
        }
        OutputManifest["engine"] = SourceManifest["engine"]!.DeepClone();
        OutputManifest["modules"] = new JsonArray();
        OutputManifest["plugins"] = SourceManifest["plugins"]?.DeepClone() ?? new JsonArray();
        OutputManifest["disabledPlugins"] = SourceManifest["disabledPlugins"]?.DeepClone() ?? new JsonArray();
        OutputManifest["assets"] = new JsonObject
        {
            ["manifest"] = "Content/Assets/assets.json",
            ["root"] = "Content/Assets",
        };
        OutputManifest["world"] = new JsonObject
        {
            ["startup"] = CookResult.StartupWorldRelativePath,
        };
        if (SourceManifest["targets"] is { } TargetsNode)
        {
            OutputManifest["targets"] = TargetsNode.DeepClone();
        }
        OutputManifest["cooked"] = new JsonObject
        {
            ["schemaVersion"] = CookManifest.CurrentSchemaVersion,
            ["manifest"] = "Cooked/cook-manifest.json",
        };
        WriteDeterministicText(PackagedManifestPath,
            OutputManifest.ToJsonString(IndentedJsonOptions).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
    }

    private static void CopyRuntimeModuleBinariesAndManifest(
        ProjectCookResult CookResult,
        string ProjectOutRoot,
        string PackagedManifestPath)
    {
        var SourceModulesDir = Path.GetDirectoryName(CookResult.RuntimeModulesManifestPath)!;
        var RelativeBinaries = Path.GetRelativePath(CookResult.ProjectRoot, SourceModulesDir);
        var OutModulesDir = Path.Combine(ProjectOutRoot, RelativeBinaries);
        Directory.CreateDirectory(OutModulesDir);

        foreach (var FileName in CookResult.RuntimeModuleFiles)
        {
            if (string.Equals(CookResult.Configuration, "Shipping", StringComparison.Ordinal) &&
                ShippingExcludedExtensions.Contains(Path.GetExtension(FileName)))
            {
                continue;
            }
            var SourceFile = Path.Combine(SourceModulesDir, FileName);
            File.Copy(SourceFile, Path.Combine(OutModulesDir, FileName), overwrite: true);
        }

        var RuntimeManifest = JsonNode.Parse(File.ReadAllText(CookResult.RuntimeModulesManifestPath))!.AsObject();
        RuntimeManifest["projectManifestHash"] =
            CookBundleRuntime.ComputeFileSha256Hex(PackagedManifestPath).ToLowerInvariant();
        if (string.Equals(CookResult.Configuration, "Shipping", StringComparison.Ordinal) &&
            RuntimeManifest["files"] is JsonArray FilesArray)
        {
            var KeptFiles = new JsonArray();
            foreach (var Item in FilesArray)
            {
                var FileName = Item?["name"]?.GetValue<string>() ?? string.Empty;
                if (!ShippingExcludedExtensions.Contains(Path.GetExtension(FileName)))
                {
                    KeptFiles.Add(Item!.DeepClone());
                }
            }
            RuntimeManifest["files"] = KeptFiles;
        }
        WriteDeterministicText(
            Path.Combine(OutModulesDir, "modules.runtime.json"),
            RuntimeManifest.ToJsonString(IndentedJsonOptions).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
    }

    private static void WriteLauncherScript(
        ProjectCookResult CookResult,
        string StagingDir,
        string ProjectManifestName)
    {
        var ExeName = CookResult.Target == "Server" ? "DedicatedServer.exe" : "Engine.exe";
        var ScriptName = CookResult.Target == "Server" ? "LaunchServer.cmd" : "LaunchGame.cmd";
        var Contents = string.Join("\r\n",
            "@echo off",
            "setlocal",
            $"\"%~dp0Engine\\Binaries\\{CookResult.Platform}\\{CookResult.Configuration}\\{CookResult.Target}\\{ExeName}\" --project \"%~dp0Project\\{ProjectManifestName}\" %*",
            string.Empty);
        File.WriteAllText(Path.Combine(StagingDir, ScriptName), Contents, new UTF8Encoding(false));
    }

    private static void CopyRuntimeResources(string SourceResourcesDir, string DestinationResourcesDir)
    {
        if (!Directory.Exists(SourceResourcesDir))
        {
            return;
        }
        CopyDirectoryFiltered(SourceResourcesDir, DestinationResourcesDir, ExcludeSourceAssets: true);
    }

    private static void CopyDirectoryFiltered(string SourceDir, string DestinationDir, bool ExcludeSourceAssets)
    {
        Directory.CreateDirectory(DestinationDir);
        foreach (var FilePath in Directory.EnumerateFiles(SourceDir))
        {
            File.Copy(FilePath, Path.Combine(DestinationDir, Path.GetFileName(FilePath)), overwrite: true);
        }
        foreach (var DirectoryPath in Directory.EnumerateDirectories(SourceDir))
        {
            var Name = Path.GetFileName(DirectoryPath);
            if (ExcludeSourceAssets && string.Equals(Name, "SourceAssets", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            CopyDirectoryFiltered(DirectoryPath, Path.Combine(DestinationDir, Name), ExcludeSourceAssets);
        }
    }

    private static string ResolveMountContentDirectory(
        ProjectCookResult CookResult,
        string EngineOutRoot,
        string ProjectOutRoot,
        string Source,
        string? PluginId)
    {
        return Path.Combine(ResolveMountRootDirectory(CookResult, EngineOutRoot, ProjectOutRoot, Source, PluginId), "Content");
    }

    private static string ResolveMountRootDirectory(
        ProjectCookResult CookResult,
        string EngineOutRoot,
        string ProjectOutRoot,
        string Source,
        string? PluginId)
    {
        if (PluginId is null)
        {
            return string.Equals(Source, "Engine", StringComparison.Ordinal) ? EngineOutRoot : ProjectOutRoot;
        }
        var PluginUri = CookResult.EffectivePluginUris.First(Uri =>
        {
            var PathValue = PluginConfiguration.ResolveManifest(CookResult.EngineRoot, CookResult.ProjectRoot, Uri);
            using var Doc = JsonDocument.Parse(File.ReadAllText(PathValue));
            var IsEngine = Uri.StartsWith("engine://", StringComparison.OrdinalIgnoreCase);
            var ExpectedSource = IsEngine ? "Engine" : "Project";
            return string.Equals(ExpectedSource, Source, StringComparison.Ordinal) &&
                string.Equals(Doc.RootElement.GetProperty("id").GetString(), PluginId, StringComparison.OrdinalIgnoreCase);
        });
        var ManifestPath = PluginConfiguration.ResolveManifest(CookResult.EngineRoot, CookResult.ProjectRoot, PluginUri);
        var PluginSourceRoot = Path.GetDirectoryName(ManifestPath)!;
        var OwnerSourceRoot = string.Equals(Source, "Engine", StringComparison.Ordinal)
            ? CookResult.EngineRoot
            : CookResult.ProjectRoot;
        var OutOwnerRoot = string.Equals(Source, "Engine", StringComparison.Ordinal)
            ? EngineOutRoot
            : ProjectOutRoot;
        var RelativePluginRoot = Path.GetRelativePath(OwnerSourceRoot, PluginSourceRoot);
        return Path.Combine(OutOwnerRoot, RelativePluginRoot);
    }

    private static void WriteDeterministicText(string PathValue, string Text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathValue)!);
        File.WriteAllText(PathValue, Text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void StageAndSwap(string OutputDirectory, Action<string> Populate)
    {
        var FullOutput = Path.GetFullPath(OutputDirectory);
        var Parent = Path.GetDirectoryName(FullOutput)!;
        Directory.CreateDirectory(Parent);
        var StagingDir = Path.Combine(Parent, ".cook-staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(StagingDir);
        try
        {
            Populate(StagingDir);
            ClearReadOnlyAttributes(StagingDir);
            if (Directory.Exists(FullOutput))
            {
                ClearReadOnlyAttributes(FullOutput);
                Directory.Delete(FullOutput, recursive: true);
            }
            MoveDirectoryWithRetry(StagingDir, FullOutput);
        }
        catch
        {
            try
            {
                if (Directory.Exists(StagingDir))
                {
                    ClearReadOnlyAttributes(StagingDir);
                    Directory.Delete(StagingDir, recursive: true);
                }
            }
            catch
            {
            }
            throw;
        }
    }

    private static void ClearReadOnlyAttributes(string RootDirectory)
    {
        foreach (var FilePath in Directory.EnumerateFiles(RootDirectory, "*", SearchOption.AllDirectories))
        {
            var Attributes = File.GetAttributes(FilePath);
            if ((Attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(FilePath, Attributes & ~FileAttributes.ReadOnly);
            }
        }
    }

    private static void MoveDirectoryWithRetry(string SourceDir, string DestinationDir)
    {
        for (var Attempt = 0; Attempt < 20; Attempt++)
        {
            try
            {
                Directory.Move(SourceDir, DestinationDir);
                return;
            }
            catch (Exception Exception) when ((Exception is UnauthorizedAccessException or IOException) && Attempt < 19)
            {
                Thread.Sleep(100);
            }
        }
    }
}
