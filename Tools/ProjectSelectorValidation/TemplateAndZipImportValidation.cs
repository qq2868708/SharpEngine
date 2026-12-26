using System.Drawing;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.ProjectSelector;

internal static class TemplateAndZipImportValidation
{
    private static readonly JsonSerializerOptions WebJsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);

    internal static void Run(string EngineRoot, string TemporaryRoot, Action<bool, string> Check)
    {
        var WorkRoot = Path.Combine(TemporaryRoot, "TemplateAndZipImport");
        Directory.CreateDirectory(WorkRoot);
        var Browser = new ProjectBrowser(EngineRoot, Path.Combine(WorkRoot, "recent.json"));

        ValidateTemplateCatalog(EngineRoot, Check);
        ValidateArenaSliceClone(Browser, WorkRoot, Check);
        var SyntheticZipPath = ValidateZipSecurityAndImport(EngineRoot, Browser, WorkRoot, Check);
        ValidateHeadlessBrowserUi(Browser, WorkRoot, SyntheticZipPath, Check);
    }

    private static void ValidateTemplateCatalog(string EngineRoot, Action<bool, string> Check)
    {
        var Templates = ProjectTemplateCatalog.Discover(EngineRoot);
        Check(Templates.Count >= 4, "Template catalog must discover BasicProject plus built-in samples");

        var FirstTemplate = Templates[0];
        Check(string.Equals(FirstTemplate.Id, "basic-project", StringComparison.OrdinalIgnoreCase) &&
              FirstTemplate.IsDefaultBlankTemplate,
            "Template catalog must list basic-project first with IsDefaultBlankTemplate == true");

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
    }

    private static string ValidateZipSecurityAndImport(
        string EngineRoot,
        ProjectBrowser Browser,
        string WorkRoot,
        Action<bool, string> Check)
    {
        var ZipsDirectory = Path.Combine(WorkRoot, "Zips");
        var ImportsDirectory = Path.Combine(WorkRoot, "Imports");
        Directory.CreateDirectory(ZipsDirectory);
        Directory.CreateDirectory(ImportsDirectory);

        var ZipSlipPath = Path.Combine(ZipsDirectory, "zip-slip.zip");
        CreateArchive(ZipSlipPath, new[]
        {
            ("ValidSample.sharpproject", CreateSampleManifestJson("valid-sample", "Valid Sample")),
            ("../escape.txt", "malicious"),
        });
        var ZipSlipInspection = Browser.InspectZipSample(ZipSlipPath);
        Check(!ZipSlipInspection.Valid,
            "InspectZipSample must reject Zip Slip entries containing '../'");

        var ZipSlipImportParent = Path.Combine(ImportsDirectory, "ZipSlipParent");
        Directory.CreateDirectory(ZipSlipImportParent);
        var ZipSlipThrew = false;
        try
        {
            _ = Browser.ImportZipSample(ZipSlipPath, "ZipSlipProject", ZipSlipImportParent);
        }
        catch (InvalidDataException)
        {
            ZipSlipThrew = true;
        }
        Check(ZipSlipThrew,
            "ImportZipSample must throw InvalidDataException for Zip Slip archives");
        Check(!File.Exists(Path.Combine(ZipSlipImportParent, "escape.txt")) &&
              !File.Exists(Path.Combine(ImportsDirectory, "escape.txt")),
            "Zip Slip rejection must not write any file outside the target directory");

        var RootedDriveZipPath = Path.Combine(ZipsDirectory, "rooted-drive.zip");
        CreateArchive(RootedDriveZipPath, new[]
        {
            ("RootedDrive.sharpproject", CreateSampleManifestJson("rooted-drive", "Rooted Drive")),
            ("C:/escape.txt", "malicious"),
        });
        var RootedDriveInspection = Browser.InspectZipSample(RootedDriveZipPath);
        Check(!RootedDriveInspection.Valid,
            "InspectZipSample must reject drive-rooted paths such as C:/escape.txt");
        var RootedDriveThrew = false;
        try
        {
            _ = Browser.ImportZipSample(RootedDriveZipPath, "RootedDriveProject", ImportsDirectory);
        }
        catch (InvalidDataException)
        {
            RootedDriveThrew = true;
        }
        Check(RootedDriveThrew,
            "ImportZipSample must throw InvalidDataException for drive-rooted zip entries");

        var RootedSlashZipPath = Path.Combine(ZipsDirectory, "rooted-slash.zip");
        CreateArchive(RootedSlashZipPath, new[]
        {
            ("RootedSlash.sharpproject", CreateSampleManifestJson("rooted-slash", "Rooted Slash")),
            ("/escape.txt", "malicious"),
        });
        var RootedSlashInspection = Browser.InspectZipSample(RootedSlashZipPath);
        Check(!RootedSlashInspection.Valid,
            "InspectZipSample must reject leading-slash rooted paths such as /escape.txt");
        var RootedSlashThrew = false;
        try
        {
            _ = Browser.ImportZipSample(RootedSlashZipPath, "RootedSlashProject", ImportsDirectory);
        }
        catch (InvalidDataException)
        {
            RootedSlashThrew = true;
        }
        Check(RootedSlashThrew,
            "ImportZipSample must throw InvalidDataException for leading-slash zip entries");

        var SyntheticZipPath = Path.Combine(ZipsDirectory, "single-root-sample.zip");
        var CoverPngBytes = CreatePngBytes(32, 16);
        CreateArchiveWithBinary(SyntheticZipPath, new[]
        {
            ("SampleRoot-main/MyZipSample.sharpproject", Encoding.UTF8.GetBytes(CreateSampleManifestJson("my-zip-sample", "My Zip Sample"))),
            ("SampleRoot-main/Source/MyZipSample/MyZipSample.csproj", Encoding.UTF8.GetBytes("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>")),
            ("SampleRoot-main/Content/Assets/assets.json", Encoding.UTF8.GetBytes("{\"schemaVersion\":2,\"assets\":[]}\n")),
            ("SampleRoot-main/cover.png", CoverPngBytes),
            ("SampleRoot-main/Binaries/garbage.dll", Encoding.UTF8.GetBytes("garbage")),
        });

        var SyntheticInspection = Browser.InspectZipSample(SyntheticZipPath);
        Check(SyntheticInspection.Valid,
            "InspectZipSample must accept valid single-subfolder sample zip: " + SyntheticInspection.Diagnostic);
        Check(SyntheticInspection.HasSingleRootFolder,
            "InspectZipSample must detect single root folder wrapper");
        Check(!string.IsNullOrWhiteSpace(SyntheticInspection.CoverEntryName),
            "InspectZipSample must discover cover.png inside single root folder");

        var ImportedManifest = Browser.ImportZipSample(SyntheticZipPath, "ImportedZipSample", ImportsDirectory);
        var ImportedRoot = Path.GetDirectoryName(ImportedManifest)!;
        Check(File.Exists(ImportedManifest) &&
              string.Equals(Path.GetFileName(ImportedManifest), "ImportedZipSample.sharpproject", StringComparison.OrdinalIgnoreCase),
            "ImportZipSample must create ImportedZipSample.sharpproject");
        Check(!File.Exists(Path.Combine(ImportedRoot, "Binaries", "garbage.dll")) &&
              !Directory.Exists(Path.Combine(ImportedRoot, "Binaries")),
            "ImportZipSample must exclude Binaries/garbage.dll");

        var ImportedJson = JsonNode.Parse(File.ReadAllText(ImportedManifest))!.AsObject();
        var PreviewImageField = ImportedJson["previewImage"]?.GetValue<string>();
        Check(string.Equals(PreviewImageField, "cover.png", StringComparison.OrdinalIgnoreCase),
            "ImportZipSample must auto-populate previewImage to 'cover.png'");
        Check(File.Exists(Path.Combine(ImportedRoot, "ImportedZipSample.sln")),
            "ImportZipSample must generate ImportedZipSample.sln");

        var ImportedPreview = Browser.Preview(ImportedManifest);
        Check(ImportedPreview.Compatible &&
              !string.IsNullOrWhiteSpace(ImportedPreview.ImagePath) &&
              File.Exists(ImportedPreview.ImagePath),
            "Imported single-root zip sample must preview as compatible with a valid ImagePath");

        var BeaconZipPath = Path.Combine(EngineRoot, "Saved", "Samples", "BeaconRunner.zip");
        if (File.Exists(BeaconZipPath))
        {
            var BeaconInspection = Browser.InspectZipSample(BeaconZipPath);
            Check(BeaconInspection.Valid,
                "BeaconRunner.zip must pass InspectZipSample: " + BeaconInspection.Diagnostic);
            Check(string.Equals(BeaconInspection.DisplayName, "Beacon Runner", StringComparison.Ordinal),
                "BeaconRunner.zip DisplayName must be 'Beacon Runner'");
            Check(string.Equals(BeaconInspection.CoverEntryName, "cover.png", StringComparison.OrdinalIgnoreCase),
                "BeaconRunner.zip CoverEntryName must be 'cover.png'");

            var BeaconManifest = Browser.ImportZipSample(BeaconZipPath, "ImportedBeacon", ImportsDirectory);
            Check(File.Exists(BeaconManifest) &&
                  string.Equals(Path.GetFileName(BeaconManifest), "ImportedBeacon.sharpproject", StringComparison.OrdinalIgnoreCase),
                "BeaconRunner.zip import must create ImportedBeacon.sharpproject");

            var BeaconPreview = Browser.Preview(BeaconManifest);
            Check(BeaconPreview.Compatible &&
                  !string.IsNullOrWhiteSpace(BeaconPreview.ImagePath) &&
                  File.Exists(BeaconPreview.ImagePath),
                "Imported BeaconRunner must preview as compatible with real cover.png");

            var CoverTgaPath = Browser.CreateCoverTexture(BeaconPreview.ImagePath!, Path.Combine(WorkRoot, "BeaconCoverCache"));
            var CoverTgaBytes = File.ReadAllBytes(CoverTgaPath);
            Check(File.Exists(CoverTgaPath) &&
                  CoverTgaBytes.Length > 18 &&
                  CoverTgaBytes[2] == 2 &&
                  CoverTgaBytes[16] == 32,
                "Imported BeaconRunner cover.png must convert to a valid 32-bit TGA cover texture");
        }

        return SyntheticZipPath;
    }

    private static void ValidateHeadlessBrowserUi(
        ProjectBrowser Browser,
        string WorkRoot,
        string ZipSamplePath,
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
            Path.Combine(WorkRoot, "UiCoverCache"),
            () => ZipSamplePath);

        Ui.Handle("browser.show-create");
        var CreateSnapshot = ToSnapshotObject(Ui);
        Check(Ui.IsCreating &&
              !Ui.IsImporting &&
              CreateSnapshot["creating"]!.GetValue<bool>() &&
              !CreateSnapshot["importing"]!.GetValue<bool>(),
            "browser.show-create must enter create mode and update Snapshot()");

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
              string.Equals(SelectedSnapshot["selectedTemplateId"]!.GetValue<string>(), "arena-slice", StringComparison.OrdinalIgnoreCase),
            "browser.template.select:arena-slice must select arena-slice cleanly");

        Ui.Handle("browser.show-import");
        var ImportViewSnapshot = ToSnapshotObject(Ui);
        Check(Ui.IsImporting &&
              !Ui.IsCreating &&
              ImportViewSnapshot["importing"]!.GetValue<bool>() &&
              !ImportViewSnapshot["creating"]!.GetValue<bool>(),
            "browser.show-import must enter import mode and update Snapshot()");

        Ui.Handle("browser.input.zip:" + ZipSamplePath);
        Ui.Handle("browser.inspect-zip");
        var InspectedSnapshot = ToSnapshotObject(Ui);
        var ZipInspectionNode = InspectedSnapshot["zipInspection"]?.AsObject();
        Check(Ui.CurrentZipInspection is not null &&
              Ui.CurrentZipInspection.Valid &&
              string.Equals(InspectedSnapshot["zipPath"]!.GetValue<string>(), ZipSamplePath, StringComparison.Ordinal) &&
              ZipInspectionNode is not null &&
              ZipInspectionNode["valid"]!.GetValue<bool>(),
            "browser.input.zip + browser.inspect-zip must populate zipInspection cleanly in state and Snapshot()");

        var RenderedSnapshot = Ui.Render();
        Check(RenderedSnapshot.Contains("browser-import-zip", StringComparison.Ordinal) &&
              RenderedSnapshot.Contains("browser-template-gallery", StringComparison.Ordinal) &&
              RenderedSnapshot.Contains("browser-import-view", StringComparison.Ordinal) &&
              !RenderedSnapshot.Contains("browser-plugins", StringComparison.Ordinal),
            "BrowserUiApplication.Render() must expose template gallery and zip import widgets without browser-plugins");
    }

    private static JsonObject ToSnapshotObject(BrowserUiApplication Ui)
    {
        return JsonSerializer.SerializeToNode(Ui.Snapshot(), WebJsonOptions)!.AsObject();
    }

    private static string CreateSampleManifestJson(string ProjectId, string DisplayName)
    {
        return JsonSerializer.Serialize(new
        {
            schemaVersion = 3,
            projectId = ProjectId,
            displayName = DisplayName,
            engine = new
            {
                id = "SharpEngine",
                version = "0.2.0-dev",
                association = "SharpEngine",
                manifest = "engine.json",
            },
            modules = new[]
            {
                "Source/MyZipSample/MyZipSample.csproj",
            },
            targets = new[]
            {
                "Editor",
                "Game",
            },
            plugins = Array.Empty<string>(),
            disabledPlugins = Array.Empty<string>(),
        }, new JsonSerializerOptions
        {
            WriteIndented = true,
        });
    }

    private static void CreateArchive(string ArchivePath, IEnumerable<(string EntryName, string TextContent)> Entries)
    {
        var BinaryEntries = new List<(string EntryName, byte[] Content)>();
        foreach (var Item in Entries)
        {
            BinaryEntries.Add((Item.EntryName, Encoding.UTF8.GetBytes(Item.TextContent)));
        }
        CreateArchiveWithBinary(ArchivePath, BinaryEntries);
    }

    private static void CreateArchiveWithBinary(string ArchivePath, IEnumerable<(string EntryName, byte[] Content)> Entries)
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
            EntryStream.Write(Item.Content, 0, Item.Content.Length);
        }
    }

    private static byte[] CreatePngBytes(int Width, int Height)
    {
        using var BitmapImage = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using var Memory = new MemoryStream();
        BitmapImage.Save(Memory, ImageFormat.Png);
        return Memory.ToArray();
    }
}
