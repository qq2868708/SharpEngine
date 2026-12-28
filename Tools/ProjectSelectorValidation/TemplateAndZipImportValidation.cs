using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.ProjectSelector;

internal static class TemplateAndZipImportValidation
{
    private static readonly JsonSerializerOptions WebJsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);

    internal static void Run(string EngineRoot, string TemporaryRoot, Action<bool, string> Check)
    {
        var WorkRoot = Path.Combine(TemporaryRoot, "TemplateAndContentPack");
        Directory.CreateDirectory(WorkRoot);
        var Browser = new ProjectBrowser(EngineRoot, Path.Combine(WorkRoot, "recent.json"));

        ValidateTemplateCatalog(EngineRoot, Check);
        ValidateArenaSliceClone(Browser, WorkRoot, Check);
        ValidateAutoCoverPreviewFallback(EngineRoot, Browser, WorkRoot, Check);
        ValidateContentPacksAndStarterContent(EngineRoot, Browser, WorkRoot, Check);
        ValidateHeadlessBrowserUi(Browser, WorkRoot, Check);
    }

    private static void ValidateTemplateCatalog(string EngineRoot, Action<bool, string> Check)
    {
        var Templates = ProjectTemplateCatalog.Discover(EngineRoot);
        Check(Templates.Count >= 4, "Template catalog must discover BasicProject plus built-in samples");

        var FirstTemplate = Templates[0];
        Check(string.Equals(FirstTemplate.Id, "basic-project", StringComparison.OrdinalIgnoreCase) &&
              FirstTemplate.IsDefaultBlankTemplate &&
              !string.IsNullOrWhiteSpace(FirstTemplate.CoverImagePath) &&
              File.Exists(FirstTemplate.CoverImagePath),
            "Template catalog must list basic-project first with IsDefaultBlankTemplate == true and an existing cover.png");

        string[] RequiredSampleIds =
        [
            "arena-slice",
            "ui-showcase",
            "network-dedicated-server",
        ];
        foreach (var SampleId in RequiredSampleIds)
        {
            var Descriptor = Templates.FirstOrDefault(Item =>
                string.Equals(Item.Id, SampleId, StringComparison.OrdinalIgnoreCase));
            Check(Descriptor is not null, $"Template catalog must discover built-in sample '{SampleId}'");
            if (Descriptor is not null)
            {
                Check(!string.IsNullOrWhiteSpace(Descriptor.Description),
                    $"Template '{SampleId}' must provide a non-empty description");
                Check(Descriptor.Tags.Count > 0,
                    $"Template '{SampleId}' must provide non-empty tags");
                Check(!string.IsNullOrWhiteSpace(Descriptor.CoverImagePath) &&
                      File.Exists(Descriptor.CoverImagePath),
                    $"Template '{SampleId}' must resolve an existing cover.png preview image");
            }
        }
    }

    private static void ValidateArenaSliceClone(ProjectBrowser Browser, string WorkRoot, Action<bool, string> Check)
    {
        var CloneParent = Path.Combine(WorkRoot, "Clones");
        Directory.CreateDirectory(CloneParent);

        var ClonedManifest = Browser.CreateFromTemplate("arena-slice", "ClonedArena", CloneParent);
        var ClonedRoot = Path.GetDirectoryName(ClonedManifest)!;

        Check(File.Exists(ClonedManifest) &&
              string.Equals(Path.GetFileName(ClonedManifest), "ClonedArena.sharpproject", StringComparison.OrdinalIgnoreCase),
            "Clean clone of arena-slice must create ClonedArena.sharpproject");
        Check(!File.Exists(Path.Combine(ClonedRoot, "ArenaSlice.sharpproject")),
            "Clean clone of arena-slice must not retain ArenaSlice.sharpproject");

        var ManifestNode = JsonNode.Parse(File.ReadAllText(ClonedManifest))!.AsObject();
        var ProjectId = ManifestNode["projectId"]?.GetValue<string>();
        var DisplayName = ManifestNode["displayName"]?.GetValue<string>();
        var EngineObject = ManifestNode["engine"]?.AsObject();
        var EngineId = EngineObject?["id"]?.GetValue<string>();
        var EngineVersion = EngineObject?["version"]?.GetValue<string>();

        Check(string.Equals(ProjectId, "clonedarena", StringComparison.Ordinal),
            "Cloned manifest projectId must be rewritten to 'clonedarena'");
        Check(string.Equals(DisplayName, "ClonedArena", StringComparison.Ordinal),
            "Cloned manifest displayName must be rewritten to 'ClonedArena'");
        Check(string.Equals(EngineId, "SharpEngine", StringComparison.Ordinal) &&
              string.Equals(EngineVersion, "0.2.0-dev", StringComparison.Ordinal),
            "Cloned manifest engine binding must target SharpEngine 0.2.0-dev");

        Check(!Directory.Exists(Path.Combine(ClonedRoot, "Binaries")),
            "Cloned sample must exclude Binaries directory");
        Check(!Directory.Exists(Path.Combine(ClonedRoot, "Saved")),
            "Cloned sample must exclude Saved directory");
        Check(!Directory.Exists(Path.Combine(ClonedRoot, "Config")),
            "Cloned sample must exclude Config directory");
        Check(!File.Exists(Path.Combine(ClonedRoot, "template.json")),
            "Cloned sample must exclude template.json");

        Check(File.Exists(Path.Combine(ClonedRoot, "ClonedArena.sln")),
            "Cloned sample must generate ClonedArena.sln");
        Check(File.Exists(Path.Combine(ClonedRoot, "Intermediate", "ProjectFiles", "SharpEngine.Generated.props")),
            "Cloned sample must generate Intermediate/ProjectFiles/SharpEngine.Generated.props");

        var Preview = Browser.Preview(ClonedManifest);
        Check(Preview.Compatible,
            "Cloned sample manifest must preview as compatible: " + Preview.Diagnostic);
        Check(!string.IsNullOrWhiteSpace(Preview.ImagePath) &&
              string.Equals(Path.GetFileName(Preview.ImagePath), "cover.png", StringComparison.OrdinalIgnoreCase) &&
              File.Exists(Preview.ImagePath),
            "Cloned sample project must fall back to cloned cover.png before Saved/AutoScreenshot.png exists");
        Check(ManifestNode["previewImage"] is null,
            "Cloned sample manifest must not force-write previewImage so Saved/AutoScreenshot.png can supersede cover.png");
    }

    private static void ValidateAutoCoverPreviewFallback(
        string EngineRoot,
        ProjectBrowser Browser,
        string WorkRoot,
        Action<bool, string> Check)
    {
        var FallbackParent = Path.Combine(WorkRoot, "CoverFallback");
        Directory.CreateDirectory(FallbackParent);
        var ManifestPath = Browser.CreateFromTemplate("basic-project", "CoverPriorityGame", FallbackParent, IncludeStarterContent: false);
        var ProjectRoot = Path.GetDirectoryName(ManifestPath)!;
        var ManifestBefore = File.ReadAllText(ManifestPath);

        var NoCoverPreview = Browser.Preview(ManifestPath);
        Check(NoCoverPreview.Compatible && NoCoverPreview.ImagePath is null,
            "Fresh blank project without cover files must preview cleanly with null ImagePath");

        var CoverImagePath = Path.Combine(ProjectRoot, "cover.png");
        File.Copy(Path.Combine(EngineRoot, "Templates", "BasicProject", "cover.png"), CoverImagePath, overwrite: true);
        var CoverPreview = Browser.Preview(ManifestPath);
        Check(CoverPreview.Compatible &&
              string.Equals(Path.GetFullPath(CoverPreview.ImagePath ?? string.Empty), Path.GetFullPath(CoverImagePath), StringComparison.OrdinalIgnoreCase),
            "ProjectBrowser.Preview must fall back to cover.png when previewImage and Saved/AutoScreenshot.png are absent");

        var AutoCoverPath = Path.Combine(ProjectRoot, "Saved", "AutoScreenshot.png");
        Directory.CreateDirectory(Path.GetDirectoryName(AutoCoverPath)!);
        File.Copy(Path.Combine(EngineRoot, "Examples", "ArenaSlice", "cover.png"), AutoCoverPath, overwrite: true);
        var AutoCoverPreview = Browser.Preview(ManifestPath);
        Check(AutoCoverPreview.Compatible &&
              string.Equals(Path.GetFullPath(AutoCoverPreview.ImagePath ?? string.Empty), Path.GetFullPath(AutoCoverPath), StringComparison.OrdinalIgnoreCase),
            "ProjectBrowser.Preview must prefer Saved/AutoScreenshot.png over cover.png when previewImage is omitted");

        var CustomCoverPath = Path.Combine(ProjectRoot, "custom-cover.png");
        File.Copy(Path.Combine(EngineRoot, "Examples", "UiShowcase", "cover.png"), CustomCoverPath, overwrite: true);
        Check(string.Equals(File.ReadAllText(ManifestPath), ManifestBefore, StringComparison.Ordinal),
            "ProjectBrowser.Preview fallback resolution must never mutate .sharpproject");

        var ManifestNode = JsonNode.Parse(ManifestBefore)!.AsObject();
        ManifestNode["previewImage"] = "custom-cover.png";
        File.WriteAllText(ManifestPath, ManifestNode.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine, new UTF8Encoding(false));
        var ExplicitPreview = Browser.Preview(ManifestPath);
        Check(ExplicitPreview.Compatible &&
              string.Equals(Path.GetFullPath(ExplicitPreview.ImagePath ?? string.Empty), Path.GetFullPath(CustomCoverPath), StringComparison.OrdinalIgnoreCase),
            "ProjectBrowser.Preview must keep explicit previewImage at highest priority over Saved/AutoScreenshot.png");
    }

    private static void ValidateContentPacksAndStarterContent(
        string EngineRoot,
        ProjectBrowser Browser,
        string WorkRoot,
        Action<bool, string> Check)
    {
        var Packs = ContentPackCatalog.Discover(EngineRoot);
        Check(Packs.Count >= 1,
            "ContentPackCatalog.Discover must find at least the built-in Starter Content pack");

        var StarterPack = Packs[0];
        Check(string.Equals(StarterPack.Id, ContentPackCatalog.StarterContentPackId, StringComparison.OrdinalIgnoreCase) &&
              StarterPack.AssetCount == 17 &&
              StarterPack.Kind == ContentPackKind.Content &&
              StarterPack.SourceKind == ContentPackSourceKind.Directory,
            $"Starter Content pack must sort first with AssetCount==17 and Kind==Content (actual: id={StarterPack.Id}, count={StarterPack.AssetCount}, kind={StarterPack.Kind})");

        var PackWorkDir = Path.Combine(WorkRoot, "ContentPacks");
        Directory.CreateDirectory(PackWorkDir);
        var StarterPackDir = Path.Combine(EngineRoot, "ContentPacks", "StarterContent");
        var PackedSpackPath = Path.Combine(PackWorkDir, "StarterContent.spack");
        var ReturnedArchivePath = ContentPackInstaller.PackDirectoryToArchive(StarterPackDir, PackedSpackPath);
        Check(File.Exists(ReturnedArchivePath),
            "ContentPackInstaller.PackDirectoryToArchive must produce a .spack archive");

        var ArchiveDescriptor = ContentPackCatalog.InspectArchive(PackedSpackPath);
        Check(string.Equals(ArchiveDescriptor.Id, StarterPack.Id, StringComparison.OrdinalIgnoreCase) &&
              string.Equals(ArchiveDescriptor.DisplayName, StarterPack.DisplayName, StringComparison.Ordinal) &&
              string.Equals(ArchiveDescriptor.Version, StarterPack.Version, StringComparison.Ordinal) &&
              ArchiveDescriptor.Kind == StarterPack.Kind &&
              ArchiveDescriptor.SourceKind == ContentPackSourceKind.Archive &&
              ArchiveDescriptor.AssetCount == 17,
            "ContentPackCatalog.InspectArchive must return matching metadata and AssetCount==17 for packed .spack");

        var DummyProjectRoot = Path.Combine(PackWorkDir, "ZipSlipTarget");
        Directory.CreateDirectory(DummyProjectRoot);
        var ValidPackJson = File.ReadAllText(Path.Combine(StarterPackDir, "pack.json"));

        var RelativeSlipSpack = Path.Combine(PackWorkDir, "zip-slip-relative.spack");
        CreateArchive(RelativeSlipSpack, new[]
        {
            ("pack.json", ValidPackJson),
            ("../evil.txt", "malicious"),
        });
        var RelativeInspectRejected = false;
        try
        {
            _ = ContentPackCatalog.InspectArchive(RelativeSlipSpack);
        }
        catch (InvalidDataException)
        {
            RelativeInspectRejected = true;
        }
        Check(RelativeInspectRejected,
            "ContentPackCatalog.InspectArchive must reject '../evil.txt' with InvalidDataException");

        var RelativeInstallRejected = false;
        try
        {
            _ = ContentPackInstaller.InstallArchive(RelativeSlipSpack, DummyProjectRoot);
        }
        catch (InvalidDataException)
        {
            RelativeInstallRejected = true;
        }
        Check(RelativeInstallRejected && !File.Exists(Path.Combine(PackWorkDir, "evil.txt")),
            "ContentPackInstaller.InstallArchive must reject '../evil.txt' with InvalidDataException without writing outside target");

        var DriveSlipSpack = Path.Combine(PackWorkDir, "zip-slip-drive.spack");
        CreateArchive(DriveSlipSpack, new[]
        {
            ("pack.json", ValidPackJson),
            ("C:/evil.txt", "malicious"),
        });
        var DriveInspectRejected = false;
        try
        {
            _ = ContentPackCatalog.InspectArchive(DriveSlipSpack);
        }
        catch (InvalidDataException)
        {
            DriveInspectRejected = true;
        }
        Check(DriveInspectRejected,
            "ContentPackCatalog.InspectArchive must reject 'C:/evil.txt' with InvalidDataException");

        var DriveInstallRejected = false;
        try
        {
            _ = ContentPackInstaller.InstallArchive(DriveSlipSpack, DummyProjectRoot);
        }
        catch (InvalidDataException)
        {
            DriveInstallRejected = true;
        }
        Check(DriveInstallRejected,
            "ContentPackInstaller.InstallArchive must reject 'C:/evil.txt' with InvalidDataException");

        var StarterProjectsParent = Path.Combine(PackWorkDir, "Projects");
        Directory.CreateDirectory(StarterProjectsParent);
        var StarterManifestPath = Browser.CreateFromTemplate(
            "basic-project",
            "StarterGame",
            StarterProjectsParent,
            IncludeStarterContent: true);
        var StarterProjectRoot = Path.GetDirectoryName(StarterManifestPath)!;

        Check(ContentPackInstaller.IsInstalled(StarterPack, StarterProjectRoot),
            "ContentPackInstaller.IsInstalled must return true after creating a blank project with IncludeStarterContent=true");

        var LoadedRegistry = AssetRegistry.Load(EngineRoot, StarterProjectRoot, StarterManifestPath);
        var ErrorDiagnostics = LoadedRegistry.Diagnostics.Where(Item => Item.IsError).ToArray();
        Check(ErrorDiagnostics.Length == 0,
            "AssetRegistry.Load on StarterGame must produce 0 error diagnostics: " +
            string.Join("; ", ErrorDiagnostics.Select(Item => Item.Message)));

        string[] OriginalBasicAssets =
        [
            "project://ui/main",
            "project://ui/main-style",
            "project://input/actions/gameplay.move",
            "project://input/actions/gameplay.primary",
            "project://input/contexts/gameplay",
        ];
        foreach (var BasicAssetId in OriginalBasicAssets)
        {
            var BasicAsset = LoadedRegistry.Find(BasicAssetId);
            Check(BasicAsset is not null && BasicAsset.Exists,
                $"BasicProject original asset '{BasicAssetId}' must be preserved and exist");
        }

        string[] StarterAssetIds =
        [
            "project://starter-content/materials/polished-metal",
            "project://starter-content/materials/warm-copper",
            "project://starter-content/materials/matte-clay",
            "project://starter-content/materials/slate-floor",
            "project://starter-content/materials/emissive-cyan",
            "project://starter-content/materials/emissive-amber",
            "project://starter-content/materials/frosted-glass",
            "project://starter-content/prefabs/floor-tile",
            "project://starter-content/prefabs/pillar",
            "project://starter-content/prefabs/crate",
            "project://starter-content/prefabs/beacon-light",
            "project://starter-content/ui/starter-theme",
            "project://starter-content/ui/starter-styles",
            "project://starter-content/ui/starter-hud",
            "project://starter-content/audio/click",
            "project://starter-content/audio/chime",
            "project://starter-content/worlds/starter-minimal",
        ];
        Check(StarterAssetIds.Length == 17, "Expected 17 Starter Content asset IDs");
        foreach (var StarterAssetId in StarterAssetIds)
        {
            var StarterAsset = LoadedRegistry.Find(StarterAssetId);
            Check(StarterAsset is not null && StarterAsset.Exists,
                $"Starter Content asset '{StarterAssetId}' must resolve with Exists==true");
        }

        var ModifiedMaterialPath = Path.Combine(
            StarterProjectRoot,
            "Content",
            "StarterContent",
            "Materials",
            "M_Starter_PolishedMetal.smaterial");
        var OriginalMaterialContent = File.ReadAllText(ModifiedMaterialPath);
        const string UserModifiedMarker = "{\"schemaVersion\":2,\"name\":\"User Customized Metal\"}\n";
        File.WriteAllText(ModifiedMaterialPath, UserModifiedMarker);

        var PreserveResult = ContentPackInstaller.Install(
            StarterPack,
            StarterProjectRoot,
            new ContentPackInstallOptions(OverwriteExisting: false));
        Check(PreserveResult.Success &&
              PreserveResult.FilesSkipped >= 19 &&
              PreserveResult.AssetsSkipped == 17 &&
              string.Equals(File.ReadAllText(ModifiedMaterialPath), UserModifiedMarker, StringComparison.Ordinal),
            $"Re-installing with OverwriteExisting=false must preserve modified files (FilesSkipped={PreserveResult.FilesSkipped}, AssetsSkipped={PreserveResult.AssetsSkipped})");

        var OverwriteResult = ContentPackInstaller.Install(
            StarterPack,
            StarterProjectRoot,
            new ContentPackInstallOptions(OverwriteExisting: true));
        Check(OverwriteResult.Success &&
              OverwriteResult.FilesCopied >= 19 &&
              OverwriteResult.AssetsUpdated == 17 &&
              string.Equals(File.ReadAllText(ModifiedMaterialPath), OriginalMaterialContent, StringComparison.Ordinal),
            $"Re-installing with OverwriteExisting=true must restore modified files (FilesCopied={OverwriteResult.FilesCopied}, AssetsUpdated={OverwriteResult.AssetsUpdated})");

        var SecondManifestPath = Browser.CreateFromTemplate(
            "basic-project",
            "ArchiveStarterGame",
            StarterProjectsParent,
            IncludeStarterContent: false);
        var SecondProjectRoot = Path.GetDirectoryName(SecondManifestPath)!;
        Check(!ContentPackInstaller.IsInstalled(StarterPack, SecondProjectRoot),
            "Blank project created with IncludeStarterContent=false must not have Starter Content installed");

        var ArchiveInstallResult = ContentPackInstaller.InstallArchive(PackedSpackPath, SecondProjectRoot);
        Check(ArchiveInstallResult.Success &&
              ArchiveInstallResult.FilesCopied >= 19 &&
              ArchiveInstallResult.AssetsAdded == 17 &&
              ContentPackInstaller.IsInstalled(StarterPack, SecondProjectRoot),
            $"InstallArchive from .spack must cleanly install all 17 assets (AssetsAdded={ArchiveInstallResult.AssetsAdded}, FilesCopied={ArchiveInstallResult.FilesCopied})");

        var SecondRegistry = AssetRegistry.Load(EngineRoot, SecondProjectRoot, SecondManifestPath);
        Check(!SecondRegistry.Diagnostics.Any(Item => Item.IsError) &&
              SecondRegistry.Find("project://starter-content/worlds/starter-minimal")?.Exists == true &&
              SecondRegistry.Find("project://ui/main")?.Exists == true,
            "AssetRegistry.Load after InstallArchive must resolve both original BasicProject and Starter Content assets with 0 errors");
    }

    private static void ValidateHeadlessBrowserUi(
        ProjectBrowser Browser,
        string WorkRoot,
        Action<bool, string> Check)
    {
        var Ui = new BrowserUiApplication(
            Browser,
            "Debug",
            () => null,
            () => WorkRoot,
            _ =>
            {
            },
            Path.Combine(WorkRoot, "UiCoverCache"));

        Ui.Handle("browser.show-create");
        var CreateSnapshot = ToSnapshotObject(Ui);
        Check(Ui.IsCreating &&
              CreateSnapshot["creating"]!.GetValue<bool>(),
            "browser.show-create must enter create mode and update Snapshot()");

        var AvailablePacksNode = CreateSnapshot["availableContentPacks"]?.AsArray();
        Check(Ui.HasStarterContentPack &&
              Ui.CurrentIncludeStarterContent &&
              CreateSnapshot["includeStarterContent"]!.GetValue<bool>() &&
              AvailablePacksNode is not null &&
              AvailablePacksNode.Any(Item =>
                  string.Equals(Item?["id"]?.GetValue<string>(), ContentPackCatalog.StarterContentPackId, StringComparison.OrdinalIgnoreCase)),
            "Default basic-project selection must default CurrentIncludeStarterContent to true and expose availableContentPacks in Snapshot()");

        Ui.Handle("browser.template.filter:sample");
        var FilteredSnapshot = ToSnapshotObject(Ui);
        Check(string.Equals(Ui.CurrentTemplateCategoryFilter, "sample", StringComparison.OrdinalIgnoreCase) &&
              string.Equals(FilteredSnapshot["templateCategoryFilter"]!.GetValue<string>(), "sample", StringComparison.OrdinalIgnoreCase) &&
              Ui.FilteredTemplates.Count >= 3 &&
              Ui.FilteredTemplates.All(Item => Item.Kind == ProjectTemplateKind.Sample),
            "browser.template.filter:sample must filter gallery to built-in samples");

        Ui.Handle("browser.template.select:arena-slice");
        var SelectedSnapshot = ToSnapshotObject(Ui);
        Check(string.Equals(Ui.CurrentSelectedTemplateId, "arena-slice", StringComparison.OrdinalIgnoreCase) &&
              string.Equals(SelectedSnapshot["selectedTemplateId"]!.GetValue<string>(), "arena-slice", StringComparison.OrdinalIgnoreCase) &&
              !Ui.CurrentIncludeStarterContent &&
              !SelectedSnapshot["includeStarterContent"]!.GetValue<bool>(),
            "Selecting arena-slice must auto-set CurrentIncludeStarterContent to false before manual override");

        Ui.Handle("browser.toggle-starter-content");
        Check(Ui.CurrentIncludeStarterContent,
            "browser.toggle-starter-content must manually override CurrentIncludeStarterContent to true");
        Ui.Handle("browser.template.select:basic-project");
        Ui.Handle("browser.set-starter-content:false");
        Check(!Ui.CurrentIncludeStarterContent &&
              !ToSnapshotObject(Ui)["includeStarterContent"]!.GetValue<bool>(),
            "browser.set-starter-content:false must override CurrentIncludeStarterContent to false");
        Ui.Handle("browser.set-starter-content:true");
        Check(Ui.CurrentIncludeStarterContent &&
              ToSnapshotObject(Ui)["includeStarterContent"]!.GetValue<bool>(),
            "browser.set-starter-content:true must override CurrentIncludeStarterContent to true");

        Ui.Handle("browser.template.filter:all");
        var RenderedSnapshot = Ui.Render();
        Check(RenderedSnapshot.Contains("browser-template-gallery", StringComparison.Ordinal) &&
              RenderedSnapshot.Contains("browser-template-card-cover-basic-project", StringComparison.Ordinal) &&
              RenderedSnapshot.Contains("browser-template-card-cover-arena-slice", StringComparison.Ordinal) &&
              RenderedSnapshot.Contains("browser-template-card-cover-ui-showcase", StringComparison.Ordinal) &&
              RenderedSnapshot.Contains("browser-template-card-cover-network-dedicated-server", StringComparison.Ordinal) &&
              RenderedSnapshot.Contains("browser-include-starter-content", StringComparison.Ordinal) &&
              !RenderedSnapshot.Contains("browser-import-zip", StringComparison.Ordinal) &&
              !RenderedSnapshot.Contains("browser-import-view", StringComparison.Ordinal) &&
              !RenderedSnapshot.Contains("browser-plugins", StringComparison.Ordinal),
            "BrowserUiApplication.Render() must expose template gallery cover thumbnails and starter content checkbox without browser-import-zip or browser-plugins");
    }

    private static JsonObject ToSnapshotObject(BrowserUiApplication Ui)
    {
        return JsonSerializer.SerializeToNode(Ui.Snapshot(), WebJsonOptions)!.AsObject();
    }

    private static void CreateArchive(string ArchivePath, IEnumerable<(string EntryName, string TextContent)> Entries)
    {
        if (File.Exists(ArchivePath))
        {
            File.Delete(ArchivePath);
        }
        using var Stream = File.Create(ArchivePath);
        using var Archive = new ZipArchive(Stream, ZipArchiveMode.Create);
        foreach (var Item in Entries)
        {
            var Entry = Archive.CreateEntry(Item.EntryName);
            using var EntryStream = Entry.Open();
            var Bytes = Encoding.UTF8.GetBytes(Item.TextContent);
            EntryStream.Write(Bytes, 0, Bytes.Length);
        }
    }
}
