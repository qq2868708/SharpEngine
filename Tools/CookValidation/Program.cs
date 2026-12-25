using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Animation;
using SharpEngine.Assets;
using SharpEngine.Audio;
using SharpEngine.Components;
using SharpEngine.World;

var EngineRoot = FindEngineRoot(args.Length > 0 ? args[0] : Directory.GetCurrentDirectory());
var Assertions = 0;

void Check(bool Condition, string Message)
{
    if (!Condition)
    {
        throw new InvalidOperationException(Message);
    }
    Assertions++;
}

var ValidationRoot = Path.Combine(EngineRoot, "Saved", "Validation", "CookValidation", Guid.NewGuid().ToString("N"));
var ProjectRoot = Path.Combine(ValidationRoot, "Authoring");
var StandaloneRoot = Path.Combine(Path.GetTempPath(), "SharpEngine-CookStandalone-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(ProjectRoot);
Directory.CreateDirectory(StandaloneRoot);

try
{
    var ManifestPath = CreateFixtureProject(EngineRoot, ProjectRoot);

    BuildProjectTarget(EngineRoot, ManifestPath, "Game");
    BuildProjectTarget(EngineRoot, ManifestPath, "Server");

    var CookToolProject = Path.Combine(EngineRoot, "Tools", "ProjectCook", "SharpEngine.ProjectCook.csproj");
    var CookToolBuild = RunProcess("dotnet", ["build", CookToolProject, "-c", "Debug"], EngineRoot);
    Check(CookToolBuild.ExitCode == 0, $"ProjectCook build must succeed: {CookToolBuild.Output}{CookToolBuild.Errors}");
    var CookDll = Path.Combine(EngineRoot, "Tools", "ProjectCook", "bin", "Debug", "net8.0", "SharpEngine.ProjectCook.dll");
    Check(File.Exists(CookDll), "Built ProjectCook assembly must exist for deterministic Cook validation");

    (int ExitCode, string Output, string Errors) RunCookCli(params string[] Arguments)
    {
        var FullArgs = new List<string> { CookDll };
        FullArgs.AddRange(Arguments);
        return RunProcess("dotnet", FullArgs, EngineRoot);
    }

    var BlockedEditorTarget = RunCookCli("cook", ManifestPath, "--target", "Editor", "--engine-root", EngineRoot);
    Check(BlockedEditorTarget.ExitCode != 0 &&
        BlockedEditorTarget.Errors.Contains("SECOOK_TARGET_UNSUPPORTED", StringComparison.Ordinal),
        $"Editor cook target must be rejected explicitly: {BlockedEditorTarget.Errors}");

    // 1. Blocking negative Cook checks on clean temporary copies.
    VerifyCookBlocker(
        ValidationRoot,
        ProjectRoot,
        "UnknownComponent",
        ManifestPath,
        "SECOOK_UNKNOWN_COMPONENT",
        CopyRoot =>
        {
            var WorldPath = Path.Combine(CopyRoot, "Content", "Worlds", "Main.sworld");
            var WorldNode = JsonNode.Parse(File.ReadAllText(WorldPath))!.AsObject();
            var Entities = WorldNode["entities"]!.AsArray();
            var Components = Entities[0]!["components"]!.AsArray();
            Components.Add(new JsonObject
            {
                ["componentId"] = "editornote0000000000000000000001",
                ["typeId"] = "cook.editor-note",
                ["schemaVersion"] = 1,
                ["enabled"] = true,
                ["state"] = new JsonObject(),
            });
            File.WriteAllText(WorldPath, WorldNode.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        },
        RunCookCli,
        EngineRoot,
        Check);

    VerifyCookBlocker(
        ValidationRoot,
        ProjectRoot,
        "FutureSchema",
        ManifestPath,
        "SECOOK_SCHEMA_UNSUPPORTED",
        CopyRoot =>
        {
            var MaterialPath = Path.Combine(CopyRoot, "Content", "Materials", "CrateMat.smaterial");
            var MaterialNode = JsonNode.Parse(File.ReadAllText(MaterialPath))!.AsObject();
            MaterialNode["schemaVersion"] = 99;
            File.WriteAllText(MaterialPath, MaterialNode.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        },
        RunCookCli,
        EngineRoot,
        Check);

    VerifyCookBlocker(
        ValidationRoot,
        ProjectRoot,
        "MissingStaticRef",
        ManifestPath,
        "SECOOK_MISSING_DEPENDENCY",
        CopyRoot =>
        {
            var WorldPath = Path.Combine(CopyRoot, "Content", "Worlds", "Main.sworld");
            var Updated = File.ReadAllText(WorldPath)
                .Replace("project://prefabs/crate-actor", "project://prefabs/missing", StringComparison.Ordinal);
            File.WriteAllText(WorldPath, Updated);
        },
        RunCookCli,
        EngineRoot,
        Check);

    var MissingDynamicResult = RunCookCli(
        "cook", ManifestPath,
        "--target", "Game",
        "--engine-root", EngineRoot,
        "--additional-root", "project://data/missing-loadout",
        "--output", Path.Combine(ValidationRoot, "BlockedDynamicOutput"));
    Check(MissingDynamicResult.ExitCode != 0 &&
        MissingDynamicResult.Errors.Contains("SECOOK_MISSING_DEPENDENCY", StringComparison.Ordinal) &&
        !Directory.Exists(Path.Combine(ValidationRoot, "BlockedDynamicOutput")),
        $"Missing explicit dynamic root must fail with SECOOK_MISSING_DEPENDENCY: {MissingDynamicResult.Errors}");

    VerifyCookBlocker(
        ValidationRoot,
        ProjectRoot,
        "InvalidProvenance",
        ManifestPath,
        "SECOOK_PROVENANCE_INVALID",
        CopyRoot =>
        {
            File.WriteAllText(Path.Combine(CopyRoot, "Resources", "SourceAssets", "Crate.fbx"), "corrupted-fbx-bytes");
        },
        RunCookCli,
        EngineRoot,
        Check);

    VerifyCookBlocker(
        ValidationRoot,
        ProjectRoot,
        "LegacyUiAsset",
        ManifestPath,
        "SECOOK_LEGACY_UI_UNSUPPORTED",
        CopyRoot =>
        {
            var AssetsPath = Path.Combine(CopyRoot, "Content", "Assets", "assets.json");
            var Doc = JsonNode.Parse(File.ReadAllText(AssetsPath))!.AsObject();
            File.WriteAllText(Path.Combine(CopyRoot, "Content", "UI", "Legacy.rml"), "<rml><body/></rml>");
            Doc["assets"]!.AsArray().Add(new JsonObject
            {
                ["id"] = "ui/legacy",
                ["type"] = "RmlDocument",
                ["name"] = "Legacy",
                ["path"] = "UI/Legacy.rml",
                ["importer"] = "RmlUi.Document",
            });
            File.WriteAllText(AssetsPath, Doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        },
        RunCookCli,
        EngineRoot,
        Check);

    VerifyCookBlocker(
        ValidationRoot,
        ProjectRoot,
        "MissingUiContract",
        ManifestPath,
        "SECOOK_UI_CONTRACT_NOT_FOUND",
        CopyRoot =>
        {
            var HudPath = Path.Combine(CopyRoot, "Content", "UI", "Hud.sui");
            var Doc = JsonNode.Parse(File.ReadAllText(HudPath))!.AsObject();
            Doc["viewModelContract"] = "cook.missing@1";
            File.WriteAllText(HudPath, Doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        },
        RunCookCli,
        EngineRoot,
        Check);

    VerifyCookBlocker(
        ValidationRoot,
        ProjectRoot,
        "InvalidUiBinding",
        ManifestPath,
        "SECOOK_UI_BINDING_INVALID",
        CopyRoot =>
        {
            var HudPath = Path.Combine(CopyRoot, "Content", "UI", "Hud.sui");
            var Updated = File.ReadAllText(HudPath).Replace("\"title\"", "\"nonExistentProp\"", StringComparison.Ordinal);
            File.WriteAllText(HudPath, Updated);
        },
        RunCookCli,
        EngineRoot,
        Check);

    VerifyCookBlocker(
        ValidationRoot,
        ProjectRoot,
        "InvalidUiCommand",
        ManifestPath,
        "SECOOK_UI_COMMAND_INVALID",
        CopyRoot =>
        {
            var HudPath = Path.Combine(CopyRoot, "Content", "UI", "Hud.sui");
            var Updated = File.ReadAllText(HudPath).Replace("\"reset\"", "\"missingCommand\"", StringComparison.Ordinal);
            File.WriteAllText(HudPath, Updated);
        },
        RunCookCli,
        EngineRoot,
        Check);

    VerifyCookBlocker(
        ValidationRoot,
        ProjectRoot,
        "MissingControllerWidget",
        ManifestPath,
        "SECOOK_UI_CONTROLLER_INVALID",
        CopyRoot =>
        {
            var HudPath = Path.Combine(CopyRoot, "Content", "UI", "Hud.sui");
            var Doc = JsonNode.Parse(File.ReadAllText(HudPath))!.AsObject();
            Doc.Remove("viewModelContract");
            Doc["controller"] = "cook.broken-ctrl";
            File.WriteAllText(HudPath, Doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        },
        RunCookCli,
        EngineRoot,
        Check);

    VerifyCookBlocker(
        ValidationRoot,
        ProjectRoot,
        "UnregisteredUiBehavior",
        ManifestPath,
        "SECOOK_UI_BEHAVIOR_INVALID",
        CopyRoot =>
        {
            var HudPath = Path.Combine(CopyRoot, "Content", "UI", "Hud.sui");
            var Doc = JsonNode.Parse(File.ReadAllText(HudPath))!.AsObject();
            Doc["root"]!["behaviors"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "cook.missing-behavior",
                },
            };
            File.WriteAllText(HudPath, Doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        },
        RunCookCli,
        EngineRoot,
        Check);

    VerifyCookBlocker(
        ValidationRoot,
        ProjectRoot,
        "CorruptAudioWav",
        ManifestPath,
        "SECOOK_ASSET_INVALID",
        CopyRoot =>
        {
            File.WriteAllBytes(Path.Combine(CopyRoot, "Content", "Audio", "Tone.wav"), "corrupt-wav-payload"u8.ToArray());
        },
        RunCookCli,
        EngineRoot,
        Check);

    // 2. Deterministic output & contentHash vs cookInputFingerprint separation.
    var CookDirA = Path.Combine(ValidationRoot, "CookA");
    var CookDirB = Path.Combine(ValidationRoot, "CookB");
    var CookDirServer = Path.Combine(ValidationRoot, "CookServer");
    var CookResultA = RunCookCli("cook", ManifestPath, "--target", "Game", "--engine-root", EngineRoot, "--output", CookDirA);
    var CookResultB = RunCookCli("cook", ManifestPath, "--target", "Game", "--engine-root", EngineRoot, "--output", CookDirB);
    var CookResultServer = RunCookCli("cook", ManifestPath, "--target", "Server", "--engine-root", EngineRoot, "--output", CookDirServer);
    Check(CookResultA.ExitCode == 0 && CookResultB.ExitCode == 0 && CookResultServer.ExitCode == 0,
        $"Game and Server cooks must succeed: A={CookResultA.Errors} B={CookResultB.Errors} S={CookResultServer.Errors}");

    CheckDirectoriesByteIdentical(CookDirA, CookDirB, Check);

    var GameCookManifest = CookManifest.Parse(
        File.ReadAllText(Path.Combine(CookDirA, "cook-manifest.json")),
        Path.Combine(CookDirA, "cook-manifest.json"));
    var ServerCookManifest = CookManifest.Parse(
        File.ReadAllText(Path.Combine(CookDirServer, "cook-manifest.json")),
        Path.Combine(CookDirServer, "cook-manifest.json"));
    Check(!string.Equals(GameCookManifest.CookInputFingerprint, ServerCookManifest.CookInputFingerprint, StringComparison.Ordinal),
        "Game and Server cookInputFingerprint must differ cleanly when target and module inputs change");
    foreach (var SharedId in new[]
    {
        "project://meshes/crate",
        "project://materials/crate-mat",
        "project://prefabs/crate-actor",
        "project://audio/tone",
    })
    {
        var GameAsset = GameCookManifest.Assets.Single(Entry => Entry.Id == SharedId);
        var ServerAsset = ServerCookManifest.Assets.Single(Entry => Entry.Id == SharedId);
        Check(string.Equals(GameAsset.ContentHash, ServerAsset.ContentHash, StringComparison.Ordinal),
            $"Shared unchanged asset '{SharedId}' must retain identical contentHash across target cooks");
    }

    // 3. Package via SharpEngineProject.ps1 -Command Package for Game and Server.
    var PackagedGame = Path.Combine(ValidationRoot, "PackagedGame");
    var PackagedServer = Path.Combine(ValidationRoot, "PackagedServer");
    RunProjectScriptPackage(EngineRoot, ManifestPath, "Game", PackagedGame, Check);
    RunProjectScriptPackage(EngineRoot, ManifestPath, "Server", PackagedServer, Check);

    VerifyPackagedLayoutAndStripping(PackagedGame, "Game", Check);
    VerifyPackagedLayoutAndStripping(PackagedServer, "Server", Check);

    // 4. Isolated standalone execution outside EngineRoot with no SHARPENGINE_* environment variables.
    var IsolatedGame = Path.Combine(StandaloneRoot, "Game");
    var IsolatedServer = Path.Combine(StandaloneRoot, "Server");
    CopyDirectoryRecursive(PackagedGame, IsolatedGame);
    CopyDirectoryRecursive(PackagedServer, IsolatedServer);

    var GameExe = Path.Combine(IsolatedGame, "Engine", "Binaries", "Win64", "Debug", "Game", "Engine.exe");
    var GameProject = Path.Combine(IsolatedGame, "Project", "CookSample.sharpproject");
    var ScreenshotPath = Path.Combine(IsolatedGame, "offscreen-frame.bmp");
    var GameRun = RunIsolatedProcess(GameExe, ["--project", GameProject, "--render-offscreen", "--frames", "5", "--screenshot", ScreenshotPath], IsolatedGame);
    Check(GameRun.ExitCode == 0 &&
        File.Exists(ScreenshotPath) && new FileInfo(ScreenshotPath).Length > 0 &&
        File.Exists(Path.Combine(IsolatedGame, "Project", "Saved", "Logs", "Engine.log")) &&
        !Directory.Exists(Path.Combine(IsolatedGame, "Project", "Intermediate")),
        $"Isolated standalone Game bundle must run and render without Intermediate/: exit={GameRun.ExitCode} out={GameRun.Output} err={GameRun.Errors}");

    var ServerExe = Path.Combine(IsolatedServer, "Engine", "Binaries", "Win64", "Debug", "Server", "DedicatedServer.exe");
    var ServerProject = Path.Combine(IsolatedServer, "Project", "CookSample.sharpproject");
    var ServerRun = RunIsolatedProcess(ServerExe, ["--project", ServerProject, "--network-port", "0", "--ticks", "5"], IsolatedServer);
    Check(ServerRun.ExitCode == 0 &&
        ServerRun.Output.Contains("\"status\":\"listening\"", StringComparison.Ordinal) &&
        ServerRun.Output.Contains("\"target\":\"Server\"", StringComparison.Ordinal) &&
        !Directory.Exists(Path.Combine(IsolatedServer, "Project", "Intermediate")),
        $"Isolated standalone Server bundle must listen cleanly without Intermediate/: exit={ServerRun.ExitCode} out={ServerRun.Output} err={ServerRun.Errors}");

    // 5. Runtime integrity & engine mismatch blockers on standalone cooked bundle.
    var TamperContentDir = Path.Combine(StandaloneRoot, "TamperContent");
    CopyDirectoryRecursive(IsolatedGame, TamperContentDir);
    var TamperedMaterial = Path.Combine(TamperContentDir, "Project", "Content", "Materials", "CrateMat.smaterial");
    File.WriteAllText(TamperedMaterial, File.ReadAllText(TamperedMaterial) + " ");
    var TamperContentExe = Path.Combine(TamperContentDir, "Engine", "Binaries", "Win64", "Debug", "Game", "Engine.exe");
    var TamperContentProject = Path.Combine(TamperContentDir, "Project", "CookSample.sharpproject");
    var TamperContentRun = RunIsolatedProcess(TamperContentExe, ["--project", TamperContentProject, "--null-rhi", "--frames", "1"], TamperContentDir);
    var TamperContentLog = ReadLogIfExists(Path.Combine(TamperContentDir, "Project", "Saved", "Logs", "Engine.log"));
    Check(TamperContentRun.ExitCode != 0 &&
        (TamperContentLog.Contains("SECOOK_CONTENT_HASH_MISMATCH", StringComparison.Ordinal) ||
         TamperContentRun.Output.Contains("SECOOK_CONTENT_HASH_MISMATCH", StringComparison.Ordinal) ||
         TamperContentRun.Errors.Contains("SECOOK_CONTENT_HASH_MISMATCH", StringComparison.Ordinal)),
        $"Tampering a cooked asset byte must fail standalone startup with SECOOK_CONTENT_HASH_MISMATCH: log={TamperContentLog} out={TamperContentRun.Output} err={TamperContentRun.Errors}");

    var TamperEngineDir = Path.Combine(StandaloneRoot, "TamperEngineVersion");
    CopyDirectoryRecursive(IsolatedGame, TamperEngineDir);
    var TamperManifestPath = Path.Combine(TamperEngineDir, "Project", "Cooked", "cook-manifest.json");
    File.WriteAllText(TamperManifestPath,
        File.ReadAllText(TamperManifestPath).Replace("\"0.2.0-dev\"", "\"9.9.9-tamper\"", StringComparison.Ordinal));
    var TamperEngineExe = Path.Combine(TamperEngineDir, "Engine", "Binaries", "Win64", "Debug", "Game", "Engine.exe");
    var TamperEngineProject = Path.Combine(TamperEngineDir, "Project", "CookSample.sharpproject");
    var TamperEngineRun = RunIsolatedProcess(TamperEngineExe, ["--project", TamperEngineProject, "--null-rhi", "--frames", "1"], TamperEngineDir);
    var TamperEngineLog = ReadLogIfExists(Path.Combine(TamperEngineDir, "Project", "Saved", "Logs", "Engine.log"));
    Check(TamperEngineRun.ExitCode != 0 &&
        (TamperEngineLog.Contains("SECOOK_ENGINE_MISMATCH", StringComparison.Ordinal) ||
         TamperEngineRun.Output.Contains("SECOOK_ENGINE_MISMATCH", StringComparison.Ordinal) ||
         TamperEngineRun.Errors.Contains("SECOOK_ENGINE_MISMATCH", StringComparison.Ordinal)),
        $"Mismatched cook-manifest engineVersion must fail standalone startup with SECOOK_ENGINE_MISMATCH: log={TamperEngineLog} out={TamperEngineRun.Output} err={TamperEngineRun.Errors}");

    Console.WriteLine($"PASS: {Assertions} cook and standalone packaging assertions");
}
finally
{
    TryDeleteDirectory(ValidationRoot);
    TryDeleteDirectory(StandaloneRoot);
}

static string CreateFixtureProject(string EngineRoot, string ProjectRoot)
{
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Source", "CookSample"));
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Source", "CookSample.Editor"));
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "Assets"));
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "Worlds"));
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "Prefabs"));
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "Meshes"));
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "Skeletons"));
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "Animations"));
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "Controllers"));
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "Materials"));
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "UI"));
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "Data"));
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "Input", "Actions"));
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "Input", "Contexts"));
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "Source"));
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Resources", "SourceAssets"));

    File.Copy(Path.Combine(EngineRoot, "Templates", "BasicProject", "Directory.Build.props"),
        Path.Combine(ProjectRoot, "Directory.Build.props"), true);

    var FbxBytes = "Kaydara FBX Binary  \0fixture"u8.ToArray();
    var FbxPath = Path.Combine(ProjectRoot, "Resources", "SourceAssets", "Crate.fbx");
    File.WriteAllBytes(FbxPath, FbxBytes);
    var FbxSha256 = CookBundleRuntime.ComputeSha256Hex(FbxBytes);
    File.WriteAllBytes(Path.Combine(ProjectRoot, "Content", "Source", "RawCrate.fbx"), FbxBytes);

    File.WriteAllText(Path.Combine(ProjectRoot, "Source", "CookSample", "CookSample.csproj"), """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net8.0</TargetFramework>
            <AssemblyName>CookSample</AssemblyName>
            <RootNamespace>CookSample</RootNamespace>
            <SharpEngineModuleId>CookSample</SharpEngineModuleId>
            <SharpEngineModuleType>Runtime</SharpEngineModuleType>
            <ImplicitUsings>enable</ImplicitUsings>
            <Nullable>enable</Nullable>
          </PropertyGroup>
          <ItemGroup>
            <Reference Include="SharpEngine.Runtime">
              <HintPath>$(SharpEngineRuntimeApi)</HintPath>
              <Private>false</Private>
            </Reference>
            <Reference Include="SharpEngine.Networking" Condition="'$(SharpEngineTarget)' == 'Server'">
              <HintPath>$(SharpEngineNetworkingApi)</HintPath>
              <Private>false</Private>
            </Reference>
          </ItemGroup>
          <Target Name="ValidateSharpEngineModule" BeforeTargets="PrepareForBuild"
                  Condition="'$(DesignTimeBuild)' != 'true'">
            <Error Condition="'$(SharpEngineUnifiedBuild)' != 'true'"
                   Text="Direct Module builds are unsupported." />
            <Error Condition="'$(SharpEngineRuntimeApi)' == '' or !Exists('$(SharpEngineRuntimeApi)')"
                   Text="SharpEngineRuntimeApi missing." />
          </Target>
        </Project>
        """);

    File.WriteAllText(Path.Combine(ProjectRoot, "Source", "CookSample", "CookSampleModule.cs"), """
        using SharpEngine.Assets;
        using SharpEngine.Components;
        using SharpEngine.Input;
        using SharpEngine.Modules;
        #if SHARPENGINE_SERVER
        using SharpEngine.Networking;
        using SharpEngine.World;
        #endif

        [assembly: SharpEngineModule("CookSample", "Runtime")]

        namespace CookSample;

        [ComponentTypeId("8f3d2c10-4b5a-4e8d-9c12-6a7b8c9d0e1f")]
        [ComponentSchemaVersion(1)]
        public sealed partial class CookSpawnerComponent : SharpComponent
        {
            [SerializeField]
            public AssetRef<PrefabAsset> Prefab;

            [SerializeField]
            public AssetRef<MaterialAsset> Material;
        }

        [DataAssetType("cook.loadout", SchemaVersion = 1)]
        public sealed class CookLoadoutDataAsset : DataAsset<CookLoadoutDataAsset>
        {
            public AssetRef<StaticMeshAsset> WeaponMesh
            {
                get;
                set;
            }

            public List<AssetRef<MaterialAsset>> Skins
            {
                get;
                set;
            } = [];
        }

        public sealed class CookSampleModule : ISharpEngineModule
        {
            private IDisposable? FireBinding;

            public void Startup(ModuleContext Context)
            {
                _ = DataAssetFactory.Create<CookLoadoutDataAsset>("project://data/temp", "Temp");
                Context.Logger.Info("project://data/starter-loadout");
        #if !SHARPENGINE_SERVER
                if (Context.Ui is not null && Context.Ui.ViewModelContracts.Count >= 0)
                {
                    _ = Context.Ui.ShowScreen("project://ui/hud");
                }
                FireBinding = Context.Input?.BindAction(InputRoute.Gameplay,
                    "project://input/actions/gameplay.fire", 0, _ => false);
        #else
                if (Context.Components is INetworkServerRuntime Server)
                {
                    Server.RegisterCommand(
                        new NetworkRpcDescriptor("cook.ping", NetworkMessageKind.Command, NetworkReliability.ReliableOrdered),
                        (Command, _, _) => NetworkCommandResult.AcceptedResult(Command.MessageId));
                }
        #endif
            }

            public void Shutdown()
            {
                FireBinding?.Dispose();
                FireBinding = null;
            }
        }

        [SharpEngine.UI.UiViewModel("cook.hud", 1)]
        public sealed partial class CookHudViewModel : SharpEngine.UI.UiViewModelBase
        {
            public string Title
            {
                get;
                set;
            } = "Standalone HUD";

            [SharpEngine.UI.UiCommand("reset")]
            public void Reset()
            {
                Title = "Reset HUD";
            }
        }

        [SharpEngine.UI.UiController("cook.broken-ctrl", "Cook Broken Controller")]
        public sealed class CookBrokenController : SharpEngine.UI.UiControllerBase
        {
            [SharpEngine.UI.UiBindWidget("nonexistent-required-slot")]
            private SharpEngine.UI.ButtonWidget? MissingButton
            {
                get;
                set;
            }
        }
        """);

    File.WriteAllText(Path.Combine(ProjectRoot, "Source", "CookSample.Editor", "CookSample.Editor.csproj"),
        File.ReadAllText(Path.Combine(EngineRoot, "Templates", "BasicProject", "Source", "Editor", "Editor.csproj.template"))
            .Replace("__PROJECT_NAMESPACE__", "CookSample", StringComparison.Ordinal));
    File.WriteAllText(Path.Combine(ProjectRoot, "Source", "CookSample.Editor", "CookSampleEditorModule.cs"), """
        using SharpEngine.Assets;
        using SharpEngine.Modules;

        [assembly: SharpEngineModule("CookSample.Editor", "Editor")]

        namespace CookSample.Editor;

        [DataAssetType("cook.editor-sheet", SchemaVersion = 1)]
        public sealed class CookEditorSheetDataAsset : DataAsset<CookEditorSheetDataAsset>
        {
            public string Notes
            {
                get;
                set;
            } = "Editor Only";
        }

        public sealed class CookSampleEditorModule : ISharpEngineModule
        {
            public void Startup(ModuleContext Context)
            {
            }

            public void Shutdown()
            {
            }
        }
        """);

    // Textures + Materials
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "Textures"));
    var CrateAlbedoTga = new byte[18 + 2 * 2 * 4];
    CrateAlbedoTga[2] = 2;
    CrateAlbedoTga[12] = 2;
    CrateAlbedoTga[14] = 2;
    CrateAlbedoTga[16] = 32;
    CrateAlbedoTga[17] = 0x28;
    CrateAlbedoTga[18] = 64;
    CrateAlbedoTga[19] = 128;
    CrateAlbedoTga[20] = 220;
    CrateAlbedoTga[21] = 255;
    File.WriteAllBytes(Path.Combine(ProjectRoot, "Content", "Textures", "CrateAlbedo.tga"), CrateAlbedoTga);
    var CrateAlbedoTexture = new TextureAsset(
        "project://textures/crate-albedo",
        "Crate Albedo",
        "Textures/CrateAlbedo.tga",
        TextureColorSpace.Srgb,
        TextureWrapMode.Repeat,
        TextureWrapMode.Repeat,
        TextureFilterMode.Linear,
        GenerateMipmaps: true);
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Textures", "CrateAlbedo.stexture"),
        CrateAlbedoTexture.Serialize());

    // Audio (.saudio + sidecar .wav)
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "Audio"));
    File.WriteAllBytes(Path.Combine(ProjectRoot, "Content", "Audio", "Tone.wav"),
        CreateTestPcm16WavBytes(48000, 128));
    var ToneAudio = new AudioClipAsset(
        "project://audio/tone",
        "Tone",
        "Audio/Tone.wav",
        AudioBus.Sfx,
        0.8f,
        false,
        AudioLoadMode.DecompressOnLoad);
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Audio", "Tone.saudio"),
        ToneAudio.Serialize());

    void WriteMaterial(string FileName, string Name, float R, float G, float B, string? AlbedoMap = null)
    {
        var Node = new JsonObject
        {
            ["schemaVersion"] = AlbedoMap is null ? 1 : 2,
            ["name"] = Name,
            ["shader"] = "Standard",
            ["baseColor"] = new JsonArray(R, G, B, 1.0f),
            ["metallic"] = 0.1f,
            ["roughness"] = 0.6f,
        };
        if (AlbedoMap is not null)
        {
            Node["albedoMap"] = AlbedoMap;
            Node["normalScale"] = 1.0f;
        }
        File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Materials", FileName),
            Node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
    WriteMaterial("CrateMat.smaterial", "Crate Material", 0.8f, 0.5f, 0.2f, "project://textures/crate-albedo");
    WriteMaterial("OverrideMat.smaterial", "Override Material", 0.2f, 0.7f, 0.9f);
    WriteMaterial("SkinMat.smaterial", "Skin Material", 0.4f, 0.9f, 0.4f);
    WriteMaterial("Unused.smaterial", "Unused Material", 0.9f, 0.1f, 0.1f);

    // Meshes, Skeleton, Animation, StateMachine
    var TrianglePositions = new AssetVector3[]
    {
        new(0, 0, 0),
        new(1, 0, 0),
        new(0, 1, 0),
    };
    var TriangleIndices = new[] { 0, 1, 2 };
    var CrateMesh = new StaticMeshAsset(
        "project://meshes/crate",
        "Crate",
        "Custom",
        "Y-up",
        TrianglePositions,
        TriangleIndices,
        "project://materials/crate-mat",
        "Resources/SourceAssets/Crate.fbx",
        FbxSha256);
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Meshes", "Crate.sstaticmesh"), CrateMesh.Serialize());

    var UnusedPreviewMesh = new StaticMeshAsset(
        "project://meshes/unused-preview",
        "Unused Preview",
        "Custom",
        "Y-up",
        TrianglePositions,
        TriangleIndices);
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Meshes", "UnusedPreview.sstaticmesh"),
        UnusedPreviewMesh.Serialize());

    var Bones = new[]
    {
        new SkeletonBone("root", "Root", null, BoneTransform.Identity),
    };
    var HeroSkeleton = new SkeletonAsset(
        "project://skeletons/hero",
        "Hero Skeleton",
        Bones,
        "Resources/SourceAssets/Crate.fbx",
        FbxSha256,
        previewMeshId: "project://meshes/unused-preview");
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Skeletons", "Hero.sskeleton"), HeroSkeleton.Serialize());

    var Influences = new[]
    {
        new BoneInfluences([0], [1.0f]),
        new BoneInfluences([0], [1.0f]),
        new BoneInfluences([0], [1.0f]),
    };
    var HeroMesh = new SkeletalMeshAsset(
        "project://meshes/hero",
        "Hero Mesh",
        "project://skeletons/hero",
        Bones,
        TrianglePositions,
        TriangleIndices,
        Influences,
        "project://materials/crate-mat",
        "Resources/SourceAssets/Crate.fbx",
        FbxSha256);
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Meshes", "Hero.sskeletalmesh"), HeroMesh.Serialize());

    var HeroIdle = new SkeletalAnimationAsset(
        "project://animations/hero-idle",
        "Hero Idle",
        1.0,
        30f,
        Bones,
        [new BoneTrack("track-root", "root", [new BoneKeyframe(0.0, BoneTransform.Identity), new BoneKeyframe(1.0, BoneTransform.Identity)])],
        "project://skeletons/hero",
        "Resources/SourceAssets/Crate.fbx",
        FbxSha256);
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Animations", "HeroIdle.sskeletalanimation"), HeroIdle.Serialize());

    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Controllers", "Hero.sanimationstatemachine"), new JsonObject
    {
        ["schemaVersion"] = 2,
        ["kind"] = "animation-state-machine",
        ["assetId"] = "project://controllers/hero",
        ["name"] = "Hero Controller",
        ["initialStateId"] = "Idle",
        ["parameters"] = new JsonArray(),
        ["states"] = new JsonArray
        {
            new JsonObject
            {
                ["stateId"] = "Idle",
                ["clipId"] = "project://animations/hero-idle",
                ["loop"] = true,
                ["speed"] = 1.0,
            },
        },
        ["transitions"] = new JsonArray(),
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

    // UI (.suitheme + .suistyle + .sui v2)
    var HudTheme = UiThemeAsset.Create(
        "Hud Theme",
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["bg.surface"] = "#161B22FF",
            ["text.primary"] = "#F4F7FBFF",
            ["accent.primary"] = "#2F81F7FF",
        },
        new Dictionary<string, float>(StringComparer.Ordinal) { ["md"] = 14.0f },
        new Dictionary<string, float>(StringComparer.Ordinal) { ["md"] = 6.0f },
        new Dictionary<string, float>(StringComparer.Ordinal) { ["sm"] = 8.0f });
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "UI", "Hud.suitheme"), HudTheme.Serialize());

    var HudStyle = UiStyleAsset.Create(
        "Hud Style",
        "project://ui/hud-theme",
        new Dictionary<string, UiStylePresetData>(StringComparer.Ordinal)
        {
            ["hud-title"] = new()
            {
                TargetKind = "Text",
                Normal = new UiStyleStateData
                {
                    TextColor = "text.primary",
                },
                FontSize = "md",
            },
        });
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "UI", "Hud.suistyle"), HudStyle.Serialize());

    var HudRoot = new UiWidgetNode
    {
        Id = "hud-root",
        Type = "VerticalStack",
        Children =
        [
            new UiWidgetNode
            {
                Id = "hud-label",
                Type = "Text",
                StyleId = "hud-title",
                Props = new UiWidgetPropsData
                {
                    Text = "Standalone HUD",
                },
                Bindings = new Dictionary<string, UiPropertyBindingData>(StringComparer.Ordinal)
                {
                    ["text"] = new UiPropertyBindingData("title", UiBindingMode.OneWay),
                },
            },
            new UiWidgetNode
            {
                Id = "hud-reset-btn",
                Type = "Button",
                Props = new UiWidgetPropsData
                {
                    Text = "Reset",
                },
                Command = new UiCommandBindingData("reset"),
            },
        ],
    };
    var HudUi = UiDocumentAsset.Create(
        "HUD",
        HudRoot,
        Theme: "project://ui/hud-theme",
        Styles: ["project://ui/hud-style"],
        ViewModelContract: "cook.hud@1",
        DesignSamples: new Dictionary<string, JsonObject>(StringComparer.Ordinal)
        {
            ["Default"] = new JsonObject
            {
                ["title"] = "Sample HUD",
            },
        });
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "UI", "Hud.sui"), HudUi.Serialize());

    // DataAsset
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Data", "StarterLoadout.sdataasset"), new JsonObject
    {
        ["schemaVersion"] = 1,
        ["kind"] = "cook.loadout",
        ["assetId"] = "project://data/starter-loadout",
        ["name"] = "Starter Loadout",
        ["weaponMesh"] = "project://meshes/crate",
        ["skins"] = new JsonArray("project://materials/skin-mat"),
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

    // Input
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Input", "Actions", "Fire.sinputaction"), new JsonObject
    {
        ["$schema"] = "https://sharpengine.dev/schemas/input-action-v1.json",
        ["schemaVersion"] = 1,
        ["actionId"] = "project://input/actions/gameplay.fire",
        ["valueType"] = "Button",
        ["continuous"] = false,
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Input", "Contexts", "Combat.sinputmappingcontext"), new JsonObject
    {
        ["$schema"] = "https://sharpengine.dev/schemas/input-mapping-context-v1.json",
        ["schemaVersion"] = 1,
        ["contextId"] = "project://input/contexts/combat",
        ["route"] = "Gameplay",
        ["priority"] = 0,
        ["activateByDefault"] = true,
        ["bindings"] = new JsonArray
        {
            new JsonObject
            {
                ["action"] = "project://input/actions/gameplay.fire",
                ["control"] = "Keyboard/F",
                ["scaleX"] = 1.0f,
                ["scaleY"] = 0.0f,
                ["modifiers"] = new JsonArray(),
                ["exactModifiers"] = false,
            },
        },
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Input", "Contexts", "Authoring.sinputmappingcontext"), new JsonObject
    {
        ["$schema"] = "https://sharpengine.dev/schemas/input-mapping-context-v1.json",
        ["schemaVersion"] = 1,
        ["contextId"] = "project://input/contexts/authoring",
        ["route"] = "Editor",
        ["priority"] = 0,
        ["activateByDefault"] = false,
        ["bindings"] = new JsonArray(),
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

    // Prefab & Worlds
    var Components = ComponentRegistry.CreateBuiltin();
    var Prefab = new SceneData
    {
        WorldId = "prefab_crate_actor",
        Name = "Crate Actor",
        IsPrefab = true,
    };
    var ActorRoot = Prefab.CreateEntity(Components, "ActorRoot");
    var SkelMeshAdded = Prefab.AddComponent(Components, ActorRoot.EntityId, "engine.skeletal-mesh");
    var SkelMeshComp = SkelMeshAdded.Single(Component => Component.TypeId == "engine.skeletal-mesh");
    SkelMeshComp.State["Mesh"] = "project://meshes/hero";
    SkelMeshComp.State["Material"] = "project://materials/crate-mat";
    var AnimatorAdded = Prefab.AddComponent(Components, ActorRoot.EntityId, "engine.animator");
    var AnimatorComp = AnimatorAdded.Single(Component => Component.TypeId == "engine.animator");
    AnimatorComp.State["Target"] = SkelMeshComp.ComponentId;
    AnimatorComp.State["Controller"] = "project://controllers/hero";
    AnimatorComp.State["StateId"] = "Idle";
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Prefabs", "CrateActor.sprefab"), Prefab.Serialize());

    var MainWorld = new SceneData
    {
        WorldId = "world_main",
        Name = "Cook Sample Main",
    };
    var Camera = MainWorld.CreateEntity(Components, "MainCamera");
    MainWorld.AddComponent(Components, Camera.EntityId, "engine.camera");
    MainWorld.AddComponent(Components, Camera.EntityId, "engine.audio-listener");
    MainWorld.ActiveCameraId = Camera.EntityId;
    var AmbientAudio = MainWorld.CreateEntity(Components, "AmbientAudio");
    var AudioSourceAdded = MainWorld.AddComponent(Components, AmbientAudio.EntityId, "engine.audio-source");
    var AudioSourceComp = AudioSourceAdded.Single(Component => Component.TypeId == "engine.audio-source");
    AudioSourceComp.State["Clip"] = "project://audio/tone";
    var Sun = MainWorld.CreateEntity(Components, "Sun");
    MainWorld.AddComponent(Components, Sun.EntityId, "engine.directional-light");
    var Sky = MainWorld.CreateEntity(Components, "Sky");
    MainWorld.AddComponent(Components, Sky.EntityId, "engine.sky-light");
    var Spawner = MainWorld.CreateEntity(Components, "Spawner");
    Spawner.Components.Add(new ComponentRecord
    {
        TypeId = "8f3d2c10-4b5a-4e8d-9c12-6a7b8c9d0e1f",
        SchemaVersion = 1,
        Enabled = true,
        State = new JsonObject
        {
            ["Prefab"] = "project://prefabs/crate-actor",
            ["Material"] = "project://materials/override-mat",
        },
    });
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Worlds", "Main.sworld"), MainWorld.Serialize());

    var UnusedWorld = new SceneData
    {
        WorldId = "world_unused",
        Name = "Unused World",
    };
    var UnusedCam = UnusedWorld.CreateEntity(Components, "UnusedCamera");
    UnusedWorld.AddComponent(Components, UnusedCam.EntityId, "engine.camera");
    UnusedWorld.ActiveCameraId = UnusedCam.EntityId;
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Worlds", "Unused.sworld"), UnusedWorld.Serialize());

    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Assets", "assets.json"), new JsonObject
    {
        ["$schema"] = "https://sharpengine.dev/schemas/assets-v2.json",
        ["schemaVersion"] = 2,
        ["assets"] = new JsonArray
        {
            AssetEntry("worlds/main", "World", "Cook Main", "Worlds/Main.sworld"),
            AssetEntry("worlds/unused", "World", "Unused World", "Worlds/Unused.sworld"),
            AssetEntry("prefabs/crate-actor", "Prefab", "Crate Actor", "Prefabs/CrateActor.sprefab"),
            AssetEntry("meshes/crate", "StaticMesh", "Crate", "Meshes/Crate.sstaticmesh"),
            AssetEntry("meshes/unused-preview", "StaticMesh", "Unused Preview", "Meshes/UnusedPreview.sstaticmesh"),
            AssetEntry("skeletons/hero", "Skeleton", "Hero Skeleton", "Skeletons/Hero.sskeleton"),
            AssetEntry("meshes/hero", "SkeletalMesh", "Hero Mesh", "Meshes/Hero.sskeletalmesh"),
            AssetEntry("animations/hero-idle", "SkeletalAnimation", "Hero Idle", "Animations/HeroIdle.sskeletalanimation"),
            AssetEntry("controllers/hero", "AnimationStateMachine", "Hero Controller", "Controllers/Hero.sanimationstatemachine"),
            AssetEntry("materials/crate-mat", "Material", "Crate Mat", "Materials/CrateMat.smaterial"),
            AssetEntry("textures/crate-albedo", "Texture", "Crate Albedo", "Textures/CrateAlbedo.stexture"),
            AssetEntry("audio/tone", "Audio", "Tone", "Audio/Tone.saudio"),
            AssetEntry("materials/override-mat", "Material", "Override Mat", "Materials/OverrideMat.smaterial"),
            AssetEntry("materials/skin-mat", "Material", "Skin Mat", "Materials/SkinMat.smaterial"),
            AssetEntry("materials/unused", "Material", "Unused Mat", "Materials/Unused.smaterial"),
            AssetEntry("ui/hud", "UiDocument", "Hud", "UI/Hud.sui"),
            AssetEntry("ui/hud-style", "UiStyle", "Hud Style", "UI/Hud.suistyle"),
            AssetEntry("ui/hud-theme", "UiTheme", "Hud Theme", "UI/Hud.suitheme"),
            AssetEntry("data/starter-loadout", "cook.loadout", "Starter Loadout", "Data/StarterLoadout.sdataasset"),
            AssetEntry("input/actions/gameplay.fire", "InputAction", "Fire", "Input/Actions/Fire.sinputaction"),
            AssetEntry("input/contexts/combat", "InputMappingContext", "Combat", "Input/Contexts/Combat.sinputmappingcontext"),
            AssetEntry("input/contexts/authoring", "InputMappingContext", "Authoring", "Input/Contexts/Authoring.sinputmappingcontext"),
            AssetEntry("source/raw-crate", "FBXSource", "Raw Crate", "Source/RawCrate.fbx"),
        },
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

    var ProjectManifest = Path.Combine(ProjectRoot, "CookSample.sharpproject");
    File.WriteAllText(ProjectManifest, new JsonObject
    {
        ["$schema"] = "https://sharpengine.dev/schemas/project-v3.json",
        ["schemaVersion"] = 3,
        ["projectId"] = "cook-sample",
        ["displayName"] = "Cook Sample",
        ["targets"] = new JsonArray("Game", "Server", "Editor"),
        ["engine"] = new JsonObject
        {
            ["id"] = "SharpEngine",
            ["version"] = "0.2.0-dev",
            ["association"] = "cook-sample",
            ["manifest"] = "engine.json",
        },
        ["modules"] = new JsonArray(
            "Source/CookSample/CookSample.csproj",
            "Source/CookSample.Editor/CookSample.Editor.csproj"),
        ["plugins"] = new JsonArray(),
        ["disabledPlugins"] = new JsonArray(),
        ["assets"] = new JsonObject
        {
            ["manifest"] = "Content/Assets/assets.json",
            ["root"] = "Content/Assets",
        },
        ["world"] = new JsonObject
        {
            ["startup"] = "Content/Worlds/Main.sworld",
        },
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

    return ProjectManifest;
}

static JsonObject AssetEntry(string Id, string Type, string Name, string PathValue)
{
    return new JsonObject
    {
        ["id"] = Id,
        ["type"] = Type,
        ["name"] = Name,
        ["path"] = PathValue,
        ["importer"] = "Validation.AuthoringImporter",
        ["metadata"] = new JsonObject
        {
            ["authoringNote"] = "strip-on-cook",
        },
    };
}

static void BuildProjectTarget(string EngineRoot, string ProjectManifest, string Target)
{
    var Builder = Path.Combine(EngineRoot, "Tools", "ProjectBuild", "SharpEngine.ProjectBuild.csproj");
    var Result = RunProcess("dotnet",
    [
        "run", "--project", Builder, "-c", "Debug", "--",
        "build", ProjectManifest,
        "--target", Target,
        "--configuration", "Debug",
        "--platform", "Win64",
        "--engine-root", EngineRoot,
    ], EngineRoot);
    if (Result.ExitCode != 0)
    {
        throw new InvalidOperationException($"Project build failed for {Target}: {Result.Output}\n{Result.Errors}");
    }
}

static void RunProjectScriptPackage(string EngineRoot, string ProjectManifest, string Target,
    string OutputDirectory, Action<bool, string> Check)
{
    var ScriptPath = Path.Combine(EngineRoot, "Tools", "SharpEngineProject.ps1");
    var Result = RunProcess("powershell",
    [
        "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ScriptPath,
        "-Command", "Package",
        "-ProjectFile", ProjectManifest,
        "-Target", Target,
        "-Configuration", "Debug",
        "-Platform", "Win64",
        "-EngineRoot", EngineRoot,
        "-OutputDirectory", OutputDirectory,
    ], EngineRoot);
    Check(Result.ExitCode == 0 && Directory.Exists(OutputDirectory),
        $"SharpEngineProject.ps1 -Command Package ({Target}) must succeed: {Result.Output}\n{Result.Errors}");
}

static void VerifyCookBlocker(
    string ValidationRoot,
    string SourceProjectRoot,
    string Label,
    string SourceManifestPath,
    string ExpectedErrorCode,
    Action<string> MutateCopy,
    Func<string[], (int ExitCode, string Output, string Errors)> RunCookCli,
    string EngineRoot,
    Action<bool, string> Check)
{
    var CopyRoot = Path.Combine(ValidationRoot, "Blocker-" + Label);
    var BlockedOut = Path.Combine(ValidationRoot, "BlockerOut-" + Label);
    CopyDirectoryRecursive(SourceProjectRoot, CopyRoot);
    MutateCopy(CopyRoot);
    var ManifestCopy = Path.Combine(CopyRoot, Path.GetFileName(SourceManifestPath));
    if (!ExpectedErrorCode.Equals("SECOOK_PROVENANCE_INVALID", StringComparison.Ordinal))
    {
        BuildProjectTarget(EngineRoot, ManifestCopy, "Game");
    }
    var Result = RunCookCli(["cook", ManifestCopy, "--target", "Game", "--engine-root", EngineRoot, "--output", BlockedOut]);
    Check(Result.ExitCode != 0 &&
        Result.Errors.Contains(ExpectedErrorCode, StringComparison.Ordinal) &&
        !Directory.Exists(BlockedOut),
        $"Blocker '{Label}' must fail with {ExpectedErrorCode} without leaving partial output. Errors={Result.Errors}");
}

static void CheckDirectoriesByteIdentical(string LeftRoot, string RightRoot, Action<bool, string> Check)
{
    var LeftFiles = Directory.EnumerateFiles(LeftRoot, "*", SearchOption.AllDirectories)
        .Select(FilePath => Path.GetRelativePath(LeftRoot, FilePath).Replace('\\', '/'))
        .OrderBy(Item => Item, StringComparer.Ordinal)
        .ToArray();
    var RightFiles = Directory.EnumerateFiles(RightRoot, "*", SearchOption.AllDirectories)
        .Select(FilePath => Path.GetRelativePath(RightRoot, FilePath).Replace('\\', '/'))
        .OrderBy(Item => Item, StringComparer.Ordinal)
        .ToArray();
    Check(LeftFiles.SequenceEqual(RightFiles, StringComparer.Ordinal),
        "Repeated deterministic cooks must emit identical relative file lists");
    foreach (var Relative in LeftFiles)
    {
        var LeftBytes = File.ReadAllBytes(Path.Combine(LeftRoot, Relative));
        var RightBytes = File.ReadAllBytes(Path.Combine(RightRoot, Relative));
        Check(LeftBytes.SequenceEqual(RightBytes),
            $"Repeated deterministic cooks must emit byte-identical output for '{Relative}'");
    }
}

static void VerifyPackagedLayoutAndStripping(string PackageRoot, string Target, Action<bool, string> Check)
{
    var CookManifestPath = Path.Combine(PackageRoot, "Project", "Cooked", "cook-manifest.json");
    Check(File.Exists(CookManifestPath), $"Packaged {Target} bundle must include Project/Cooked/cook-manifest.json");
    var Manifest = CookManifest.Parse(File.ReadAllText(CookManifestPath), CookManifestPath);

    var IdSet = Manifest.Assets.Select(Entry => Entry.Id).ToHashSet(StringComparer.Ordinal);
    Check(IdSet.Contains("project://prefabs/crate-actor") &&
        IdSet.Contains("project://controllers/hero") &&
        IdSet.Contains("project://animations/hero-idle") &&
        IdSet.Contains("project://meshes/hero") &&
        IdSet.Contains("project://skeletons/hero") &&
        IdSet.Contains("project://meshes/crate") &&
        IdSet.Contains("project://materials/crate-mat") &&
        IdSet.Contains("project://textures/crate-albedo") &&
        IdSet.Contains("project://audio/tone") &&
        IdSet.Contains("project://materials/override-mat") &&
        IdSet.Contains("project://data/starter-loadout") &&
        IdSet.Contains("project://materials/skin-mat"),
        $"Packaged {Target} closure must include static and dynamic transitive dependencies");

    if (Target == "Game")
    {
        Check(IdSet.Contains("project://ui/hud") &&
            IdSet.Contains("project://ui/hud-style") &&
            IdSet.Contains("project://ui/hud-theme") &&
            IdSet.Contains("project://input/contexts/combat") &&
            IdSet.Contains("project://input/actions/gameplay.fire"),
            "Packaged Game closure must include UI, styles, themes, and non-Editor input dependencies");
        Check(Manifest.StrippingReport.StrippedAssetFields.Any(Item =>
            Item.AssetId == "project://ui/hud" && Item.Field == "designSamples"),
            "Game cook must strip designSamples from cooked UiDocument and record it in CookStrippingReport");
    }

    Check(!IdSet.Contains("project://worlds/unused") &&
        !IdSet.Contains("project://materials/unused") &&
        !IdSet.Contains("project://meshes/unused-preview") &&
        !IdSet.Contains("project://input/contexts/authoring") &&
        !IdSet.Contains("project://source/raw-crate") &&
        !IdSet.Contains("engine://worlds/main") &&
        !IdSet.Contains("engine://ui/editor") &&
        !IdSet.Contains("engine://input/contexts/editor"),
        $"Packaged {Target} closure must exclude unreferenced and Editor-only assets");

    Check(Manifest.StrippingReport.ExcludedEditorModules.Contains("CookSample.Editor", StringComparer.Ordinal) &&
        Manifest.StrippingReport.ExcludedUnreferencedAssets.Contains("project://worlds/unused", StringComparer.Ordinal) &&
        Manifest.StrippingReport.StrippedAssetFields.Any(Item =>
            Item.AssetId == "project://skeletons/hero" && Item.Field == "previewMeshId") &&
        Manifest.StrippingReport.ExcludedSourceDirectories.Contains("Project/Source", StringComparer.Ordinal),
        $"CookStrippingReport ({Target}) must record excluded Editor module, unreferenced assets, fields, and source trees");

    var PackagedEngineBin = Path.Combine(PackageRoot, "Engine", "Binaries", "Win64", "Debug", Target);
    Check(!File.Exists(Path.Combine(PackagedEngineBin, "SharpEngine.Editor.dll")) &&
        !File.Exists(Path.Combine(PackageRoot, "Project", "Binaries", "Win64", "Debug", Target, "CookSample.Editor.dll")) &&
        !Directory.Exists(Path.Combine(PackageRoot, "Project", "Source")) &&
        !Directory.Exists(Path.Combine(PackageRoot, "Project", "Resources", "SourceAssets")) &&
        !Directory.Exists(Path.Combine(PackageRoot, "Engine", "Resources", "SourceAssets")) &&
        !File.Exists(Path.Combine(PackageRoot, "Project", "Content", "Worlds", "Unused.sworld")) &&
        !File.Exists(Path.Combine(PackageRoot, "Project", "Content", "Materials", "Unused.smaterial")) &&
        !File.Exists(Path.Combine(PackageRoot, "Project", "Content", "Meshes", "UnusedPreview.sstaticmesh")),
        $"Packaged {Target} filesystem must omit Editor binaries, Source/, SourceAssets/, and unreferenced files");

    var CookedCrateMesh = Path.Combine(PackageRoot, "Project", "Content", "Meshes", "Crate.sstaticmesh");
    var CookedCrateText = File.ReadAllText(CookedCrateMesh);
    Check(!CookedCrateText.Contains("sourcePath", StringComparison.Ordinal) &&
        !CookedCrateText.Contains("sourceSha256", StringComparison.Ordinal),
        "Cooked static mesh must strip sourcePath and sourceSha256");

    var CookedCrateTexture = Path.Combine(PackageRoot, "Project", "Content", "Textures", "CrateAlbedo.stexture");
    var CookedCrateImage = Path.Combine(PackageRoot, "Project", "Content", "Textures", "CrateAlbedo.tga");
    Check(File.Exists(CookedCrateTexture) && File.Exists(CookedCrateImage),
        "Cooked package must include both canonical .stexture descriptor and its sidecar image file");

    var CookedToneAudio = Path.Combine(PackageRoot, "Project", "Content", "Audio", "Tone.saudio");
    var CookedToneWav = Path.Combine(PackageRoot, "Project", "Content", "Audio", "Tone.wav");
    Check(File.Exists(CookedToneAudio) && File.Exists(CookedToneWav),
        "Cooked package must include both canonical .saudio descriptor and its sidecar WAV file");

    var CookedHeroSkeleton = JsonNode.Parse(File.ReadAllText(
        Path.Combine(PackageRoot, "Project", "Content", "Skeletons", "Hero.sskeleton")))!.AsObject();
    Check(CookedHeroSkeleton["previewMeshId"] is null &&
        !CookedHeroSkeleton.ContainsKey("sourcePath") &&
        !CookedHeroSkeleton.ContainsKey("sourceSha256"),
        "Cooked skeleton must null previewMeshId and strip source provenance fields");
}

static (int ExitCode, string Output, string Errors) RunProcess(string FileName, IReadOnlyList<string> Arguments,
    string WorkingDirectory)
{
    var Info = new ProcessStartInfo(FileName)
    {
        WorkingDirectory = WorkingDirectory,
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    foreach (var Arg in Arguments)
    {
        Info.ArgumentList.Add(Arg);
    }
    using var Child = Process.Start(Info)!;
    var StdOut = Child.StandardOutput.ReadToEndAsync();
    var StdErr = Child.StandardError.ReadToEndAsync();
    Child.WaitForExit();
    return (Child.ExitCode, StdOut.GetAwaiter().GetResult(), StdErr.GetAwaiter().GetResult());
}

static (int ExitCode, string Output, string Errors) RunIsolatedProcess(string FileName,
    IReadOnlyList<string> Arguments, string WorkingDirectory)
{
    var Info = new ProcessStartInfo(FileName)
    {
        WorkingDirectory = WorkingDirectory,
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    Info.Environment.Remove("SHARPENGINE_ROOT");
    Info.Environment.Remove("SHARPENGINE_PROJECT_MANIFEST");
    foreach (var Arg in Arguments)
    {
        Info.ArgumentList.Add(Arg);
    }
    using var Child = Process.Start(Info)!;
    var StdOut = Child.StandardOutput.ReadToEndAsync();
    var StdErr = Child.StandardError.ReadToEndAsync();
    Child.WaitForExit();
    return (Child.ExitCode, StdOut.GetAwaiter().GetResult(), StdErr.GetAwaiter().GetResult());
}

static string ReadLogIfExists(string LogPath) => File.Exists(LogPath) ? File.ReadAllText(LogPath) : string.Empty;

static void CopyDirectoryRecursive(string SourceDir, string DestinationDir)
{
    Directory.CreateDirectory(DestinationDir);
    foreach (var FilePath in Directory.EnumerateFiles(SourceDir))
    {
        File.Copy(FilePath, Path.Combine(DestinationDir, Path.GetFileName(FilePath)), true);
    }
    foreach (var SubDir in Directory.EnumerateDirectories(SourceDir))
    {
        CopyDirectoryRecursive(SubDir, Path.Combine(DestinationDir, Path.GetFileName(SubDir)));
    }
}

static void TryDeleteDirectory(string PathValue)
{
    try
    {
        if (Directory.Exists(PathValue))
        {
            Directory.Delete(PathValue, true);
        }
    }
    catch
    {
    }
}

static byte[] CreateTestPcm16WavBytes(int SampleRate, int FrameCount)
{
    var DataBytes = FrameCount * 2;
    using var Stream = new MemoryStream();
    using var Writer = new BinaryWriter(Stream);
    Writer.Write("RIFF"u8);
    Writer.Write(36 + DataBytes);
    Writer.Write("WAVE"u8);
    Writer.Write("fmt "u8);
    Writer.Write(16);
    Writer.Write((ushort)1);
    Writer.Write((ushort)1);
    Writer.Write(SampleRate);
    Writer.Write(SampleRate * 2);
    Writer.Write((ushort)2);
    Writer.Write((ushort)16);
    Writer.Write("data"u8);
    Writer.Write(DataBytes);
    for (var Frame = 0; Frame < FrameCount; Frame++)
    {
        var Sample = (short)(Math.Sin(2.0 * Math.PI * 440.0 * Frame / SampleRate) * 16000.0);
        Writer.Write(Sample);
    }
    Writer.Flush();
    return Stream.ToArray();
}

static string FindEngineRoot(string Start)
{
    var Current = Path.GetFullPath(Start);
    while (!string.IsNullOrEmpty(Current))
    {
        if (File.Exists(Path.Combine(Current, "engine.json")))
        {
            return Current;
        }
        var Parent = Path.GetDirectoryName(Current);
        if (Parent is null || Parent == Current)
        {
            break;
        }
        Current = Parent;
    }
    throw new DirectoryNotFoundException($"Could not find engine.json from '{Start}'.");
}
