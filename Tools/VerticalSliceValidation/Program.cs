using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Assets;
using SharpEngine.Audio;
using SharpEngine.Components;
using SharpEngine.Physics;
using SharpEngine.Spatial;
using SharpEngine.Subsystems;
using SharpEngine.UI;
using SharpEngine.World;

var EngineRoot = FindEngineRoot(args.Length > 0 ? args[0] : Directory.GetCurrentDirectory());
var ArenaProjectRoot = Path.Combine(EngineRoot, "Examples", "ArenaSlice");
var ArenaManifestPath = Path.Combine(ArenaProjectRoot, "ArenaSlice.sharpproject");
var ArenaWorldPath = Path.Combine(ArenaProjectRoot, "Content", "Worlds", "Arena.sworld");

var Assertions = 0;

void Check(bool Condition, string Message)
{
    if (!Condition)
    {
        throw new InvalidOperationException("FAILED: " + Message);
    }
    Assertions++;
}

var ValidationRoot = Path.Combine(EngineRoot, "Saved", "Validation", "VerticalSlice", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(ValidationRoot);

try
{
    Console.WriteLine("[VerticalSliceValidation] Phase 1: Building ArenaSlice.Runtime for Game & Server...");
    BuildProjectTarget(EngineRoot, ArenaManifestPath, "Game", Check);
    BuildProjectTarget(EngineRoot, ArenaManifestPath, "Server", Check);

    var GameModulesDir = Path.Combine(ArenaProjectRoot, "Binaries", "Win64", "Debug", "Game");
    var GameModuleDll = Path.Combine(GameModulesDir, "ArenaSlice.Runtime.dll");
    var GameModulesManifest = Path.Combine(GameModulesDir, "modules.runtime.json");
    var ServerModulesManifest = Path.Combine(ArenaProjectRoot, "Binaries", "Win64", "Debug", "Server", "modules.runtime.json");
    Check(File.Exists(GameModuleDll) && File.Exists(GameModulesManifest),
        "Game build must emit ArenaSlice.Runtime.dll and modules.runtime.json");
    Check(File.Exists(ServerModulesManifest),
        "Server build must emit modules.runtime.json");

    var ModuleLoader = new SliceModuleLoadContext(GameModulesDir);
    var ArenaAssembly = ModuleLoader.LoadFromAssemblyPath(GameModuleDll);
    var Registry = ComponentRegistry.CreateBuiltin();
    Registry.RegisterAssembly(ArenaAssembly, "ArenaSlice.Runtime", "vertical-slice-validation");
    Registry.ValidateRegistrations();

    var ControllerDescriptor = Registry.Find("a5e4a101-7c2b-4d9f-8e14-3b6c9d2e5f01");
    Check(ControllerDescriptor is not null && ControllerDescriptor.SchemaVersion == 1,
        "ArenaGameController v1 must register cleanly from ArenaSlice.Runtime");

    Console.WriteLine("[VerticalSliceValidation] Phase 2: Validating ArenaSlice assets and Arena.sworld...");
    var Assets = AssetRegistry.Load(EngineRoot, ArenaProjectRoot, ArenaManifestPath);
    var AssetErrors = Assets.Diagnostics.Where(Diagnostic => Diagnostic.IsError).ToArray();
    Check(AssetErrors.Length == 0,
        $"AssetRegistry must load ArenaSlice with zero errors: {string.Join("; ", AssetErrors.Select(Error => Error.Message))}");

    var ExpectedTextureIds = new[]
    {
        "project://textures/arena-floor-albedo",
        "project://textures/arena-floor-normal",
        "project://textures/arena-floor-metallic-roughness",
        "project://textures/crate-albedo",
        "project://textures/crate-normal",
        "project://textures/crate-metallic-roughness",
    };
    foreach (var TextureId in ExpectedTextureIds)
    {
        var Decoded = AssetContent.LoadDecodedTexture(Assets, TextureId);
        Check(!Decoded.Asset.IsLegacyRawImage &&
            Decoded.Image.Width == 64 &&
            Decoded.Image.Height == 64 &&
            Decoded.Image.RgbaPixels.Length == 64 * 64 * 4 &&
            !string.IsNullOrWhiteSpace(Decoded.ContentHash),
            $"Texture '{TextureId}' must load canonical .stexture v1 and decode 64x64 RGBA8 PNG");
    }

    var FloorMaterial = AssetContent.LoadMaterial(Assets, "project://materials/arena-floor");
    Check(FloorMaterial.AlbedoMap == "project://textures/arena-floor-albedo" &&
        FloorMaterial.NormalMap == "project://textures/arena-floor-normal" &&
        FloorMaterial.MetallicRoughnessMap == "project://textures/arena-floor-metallic-roughness",
        "ArenaFloor.smaterial v2 must bind Albedo, Normal, and MetallicRoughness maps");

    var CrateMaterial = AssetContent.LoadMaterial(Assets, "project://materials/dynamic-crate");
    Check(CrateMaterial.AlbedoMap == "project://textures/crate-albedo" &&
        CrateMaterial.NormalMap == "project://textures/crate-normal" &&
        CrateMaterial.MetallicRoughnessMap == "project://textures/crate-metallic-roughness",
        "DynamicCrate.smaterial v2 must bind Albedo, Normal, and MetallicRoughness maps");

    foreach (var MaterialId in new[]
    {
        "project://materials/obstacle-wall",
        "project://materials/goal-pad",
        "project://materials/patrol-bot",
    })
    {
        var Material = AssetContent.LoadMaterial(Assets, MaterialId);
        Check(!string.IsNullOrWhiteSpace(Material.Name) && Material.Shader == "Standard",
            $"Material '{MaterialId}' must parse cleanly");
    }

    foreach (var AudioId in new[]
    {
        "project://audio/score-chime",
        "project://audio/arena-ambience",
    })
    {
        var DecodedAudio = AssetContent.LoadDecodedAudioClip(Assets, AudioId);
        Check(!DecodedAudio.Asset.IsLegacyRawAudio &&
            DecodedAudio.Data.SampleRate == 48000 &&
            DecodedAudio.Data.FrameCount > 1000 &&
            DecodedAudio.Data.Samples.Any(Sample => MathF.Abs(Sample) > 0.05f),
            $"Audio '{AudioId}' must load canonical .saudio v1 and decode non-silent 48kHz WAV");
    }

    var ThemeDescriptor = Assets.Find("project://ui/arena-theme");
    var StyleDescriptor = Assets.Find("project://ui/arena-style");
    var HudDescriptor = Assets.Find("project://ui/arena-hud");
    Check(ThemeDescriptor is not null && StyleDescriptor is not null && HudDescriptor is not null,
        "ArenaSlice must register .suitheme, .suistyle, and .sui assets");

    var ThemeAsset = UiThemeAsset.Parse(File.ReadAllText(Assets.ResolvePath(ThemeDescriptor!)!), "ArenaHud.suitheme");
    var StyleAsset = UiStyleAsset.Parse(File.ReadAllText(Assets.ResolvePath(StyleDescriptor!)!), "ArenaHud.suistyle");
    var HudAsset = UiDocumentAsset.Parse(File.ReadAllText(Assets.ResolvePath(HudDescriptor!)!), "ArenaHud.sui");
    Check(ThemeAsset.Colors.Count >= 6 &&
        StyleAsset.Styles.ContainsKey("arena-hud-card") &&
        HudAsset.ViewModelContract == "arena.hud@1" &&
        HudAsset.DesignSamples.Count >= 2,
        "Arena HUD .suitheme, .suistyle, and .sui v2 must parse with designSamples and arena.hud@1 contract");

    var WorldDoc = WorldDocument.Load(ArenaWorldPath, Registry);
    WorldDoc.Data.Validate(Registry, cook: true);
    var SerializedWorld = WorldDoc.Data.Serialize();
    Check(SceneData.Parse(SerializedWorld, Registry).Serialize() == SerializedWorld,
        "Arena.sworld must pass strict v3 Cook validation and deterministic round-trip");
    Check(WorldDoc.ActiveCamera is not null && WorldDoc.ActiveCamera.Id == "main-camera",
        "Arena.sworld must define main-camera as active camera");
    var SunRecord = WorldDoc.Data.Entities
        .Single(Entity => Entity.EntityId == "sun-light")
        .Components.Single(Comp => Comp.TypeId == "engine.directional-light");
    Check(SunRecord.SchemaVersion == 2 && SunRecord.State["CastShadows"]?.GetValue<bool>() == true,
        "Sun DirectionalLightComponent must use schema v2 with CastShadows=true");

    Console.WriteLine("[VerticalSliceValidation] Phase 3: Running RuntimeWorld simulation (Physics, Nav, Audio, UI HUD)...");
    RuntimeHelpers.RunModuleConstructor(ArenaAssembly.ManifestModule.ModuleHandle);
    var HudViewModelType = ArenaAssembly.GetType("ArenaSlice.Runtime.ArenaHudViewModel")
        ?? throw new InvalidOperationException("ArenaHudViewModel type not found in ArenaSlice.Runtime");
    var HudViewModel = Activator.CreateInstance(HudViewModelType)
        ?? throw new InvalidOperationException("Failed to instantiate ArenaHudViewModel");
    var HasHudContract = UiViewModelRegistry.TryGetContract("arena.hud@1", out var HudContract);
    Check(HasHudContract && HudContract is not null,
        "ArenaSlice.Runtime module initializer must register arena.hud@1 UiViewModel contract");

    var Instantiator = new UiScreenInstantiator(Assets);
    using var HudScreen = Instantiator.Instantiate(HudAsset, HudViewModel, DocumentAssetId: "project://ui/arena-hud");
    Check(HudScreen.Diagnostics.Count == 0,
        $"ArenaHud.sui instantiation must produce zero diagnostics: {string.Join("; ", HudScreen.Diagnostics.Select(Item => Item.Message))}");

    var HudHost = new UiHost("arena-vertical-slice", "overlay")
    {
        Theme = HudScreen.Theme,
        ReferenceSize = new UiSize(HudAsset.ReferenceSize.Width, HudAsset.ReferenceSize.Height),
        Root = HudScreen.Root,
    };
    HudScreen.Tick(0.0f);
    HudHost.Update(0.016f, 1280.0f, 720.0f);

    var ScoreTextWidget = HudHost.FindById("hud-score-text") as TextWidget;
    var PhysicsTextWidget = HudHost.FindById("hud-physics-text") as TextWidget;
    var NavTextWidget = HudHost.FindById("hud-nav-text") as TextWidget;
    var AudioTextWidget = HudHost.FindById("hud-audio-text") as TextWidget;
    Check(ScoreTextWidget is not null &&
        PhysicsTextWidget is not null &&
        NavTextWidget is not null &&
        AudioTextWidget is not null,
        "ArenaHud.sui must mount live bound TextWidget nodes for Score, Physics, Nav, and Audio");
    Check(ScoreTextWidget!.Text == "Score: 0",
        $"Initial HUD score text must be 'Score: 0', got '{ScoreTextWidget.Text}'");

    using var AudioService = new AudioRuntimeService(Assets);
    using var Instance = new RuntimeInstance(Assets, null, null, null, AudioService);
    SceneData FinalSnapshotData;
    WorldDocument FinalPreparedWorld;

    using (var Runtime = Instance.CreateWorld(WorldDoc.Data, Registry))
    {
        var CrateEntity = Runtime.FindEntity("physics-crate")
            ?? throw new InvalidOperationException("physics-crate entity not found");
        var OrbEntity = Runtime.FindEntity("physics-orb")
            ?? throw new InvalidOperationException("physics-orb entity not found");
        var PatrolEntity = Runtime.FindEntity("arena-patrol-bot")
            ?? throw new InvalidOperationException("arena-patrol-bot entity not found");

        var ControllerComponent = CrateEntity.Components.Single(Comp =>
            Comp.TypeId == "a5e4a101-7c2b-4d9f-8e14-3b6c9d2e5f01");
        var AttachHudMethod = ControllerComponent.GetType().GetMethod("AttachHud")
            ?? throw new InvalidOperationException("ArenaGameController.AttachHud method not found");
        AttachHudMethod.Invoke(ControllerComponent, [HudViewModel]);

        var InitialAudioState = AudioService.Describe();
        Check(InitialAudioState.ActiveVoiceCount >= 1 &&
            MathF.Abs(InitialAudioState.Listener.Position.Y - 9.2f) < 0.05f,
            "Startup must activate main-camera AudioListenerComponent and PlayOnStart ambience voice");

        var InitialCratePos = CrateEntity.GetComponent<TransformComponent>()!.Position;
        var InitialOrbPos = OrbEntity.GetComponent<TransformComponent>()!.Position;
        var InitialPatrolPos = PatrolEntity.GetComponent<TransformComponent>()!.Position;

        var NavPathResult = Runtime.Navigation.FindPath(
            "arena-nav-surface-comp",
            new Vector3(-4.5f, 0.0f, 3.6f),
            new Vector3(4.5f, 0.0f, 3.6f));
        Check(NavPathResult.Success &&
            NavPathResult.Points.Count > 2 &&
            NavPathResult.Points.Any(Point => MathF.Abs(Point.Z - 3.6f) > 1.5f),
            "NavSurface A* path must detour around arena-obstacle-wall");

        var MaxDetourDeltaZ = 0.0f;
        var PatrolNeverPenetratedObstacle = true;
        var MeasuredChimeRms = 0.0f;
        var MeasuredChimePeak = 0.0f;
        var ChimeSampled = false;
        var PcmBuffer = new float[512 * 2];

        for (var Step = 0; Step < 240; Step++)
        {
            Runtime.Step();
            HudScreen.Tick(RuntimeWorld.FixedDeltaSeconds);
            HudHost.Update(RuntimeWorld.FixedDeltaSeconds, 1280.0f, 720.0f);

            var NavAgentObs = Runtime.Navigation.Agents.Single(Agent => Agent.EntityId == "arena-patrol-bot");
            MaxDetourDeltaZ = MathF.Max(MaxDetourDeltaZ, MathF.Abs(NavAgentObs.Position.Z - 3.6f));
            var ObstacleOverlap = Runtime.Collision.OverlapSphere(
                NavAgentObs.Position + Vector3.UnitY * 0.9f,
                0.35f,
                1u,
                false,
                "arena-patrol-bot");
            if (ObstacleOverlap.Any(Hit => Hit.EntityId == "arena-obstacle-wall"))
            {
                PatrolNeverPenetratedObstacle = false;
            }

            var CurrentChimeCount = (int)ControllerComponent.GetType().GetProperty("ChimePlayCount")!.GetValue(ControllerComponent)!;
            if (!ChimeSampled && CurrentChimeCount >= 1)
            {
                ChimeSampled = true;
                AudioService.RenderAudioBlock(PcmBuffer, 48000);
                double SumSquares = 0.0;
                var Peak = 0.0f;
                var AllFinite = true;
                for (var SampleIndex = 0; SampleIndex < PcmBuffer.Length; SampleIndex++)
                {
                    var Sample = PcmBuffer[SampleIndex];
                    if (!float.IsFinite(Sample))
                    {
                        AllFinite = false;
                        break;
                    }
                    var Abs = MathF.Abs(Sample);
                    if (Abs > Peak)
                    {
                        Peak = Abs;
                    }
                    SumSquares += (double)Sample * Sample;
                }
                Check(AllFinite, "AudioRuntimeService PCM output must be strictly finite");
                MeasuredChimeRms = (float)Math.Sqrt(SumSquares / PcmBuffer.Length);
                MeasuredChimePeak = Peak;
            }
            else
            {
                AudioService.PumpOutput(RuntimeWorld.FixedDeltaSeconds);
            }
        }

        var FinalCratePos = CrateEntity.GetComponent<TransformComponent>()!.Position;
        var FinalOrbPos = OrbEntity.GetComponent<TransformComponent>()!.Position;
        var FinalNavObs = Runtime.Navigation.Agents.Single(Agent => Agent.EntityId == "arena-patrol-bot");

        var FinalScore = (int)ControllerComponent.GetType().GetProperty("Score")!.GetValue(ControllerComponent)!;
        var FinalCollisions = (int)ControllerComponent.GetType().GetProperty("CollisionCount")!.GetValue(ControllerComponent)!;
        var FinalTriggers = (int)ControllerComponent.GetType().GetProperty("TriggerCount")!.GetValue(ControllerComponent)!;
        var FinalChimePlays = (int)ControllerComponent.GetType().GetProperty("ChimePlayCount")!.GetValue(ControllerComponent)!;

        Check(FinalCratePos.Y < InitialCratePos.Y - 1.0f && FinalCratePos.X > InitialCratePos.X + 2.5f &&
            FinalCratePos.Y > 0.1f && FinalCratePos.Y < 1.5f,
            $"Dynamic crate must drop onto ramp and slide into goal zone (start={InitialCratePos}, end={FinalCratePos})");
        Check(FinalOrbPos.Y < InitialOrbPos.Y - 1.5f && FinalOrbPos.Y > 0.25f && FinalOrbPos.Y < 1.2f,
            $"Dynamic orb must fall and settle onto floor (start={InitialOrbPos}, end={FinalOrbPos})");
        Check(FinalCollisions >= 1,
            $"Dynamic crate must trigger OnCollisionEnter on ramp/floor (collisions={FinalCollisions})");
        Check(FinalTriggers >= 1 && FinalScore >= 1,
            $"Dynamic crate entering goal-zone must trigger OnTriggerEnter and increment score (triggers={FinalTriggers}, score={FinalScore})");

        Check(PatrolNeverPenetratedObstacle &&
            MaxDetourDeltaZ > 1.5f &&
            FinalNavObs.Position.X > InitialPatrolPos.X + 7.5f &&
            (FinalNavObs.Status == NavAgentStatus.Arrived || FinalNavObs.RemainingDistance < 1.0f),
            $"NavAgentComponent must detour around obstacle without penetration and reach destination (status={FinalNavObs.Status}, pos={FinalNavObs.Position}, maxDetourZ={MaxDetourDeltaZ:0.00}, rem={FinalNavObs.RemainingDistance:0.00})");

        Check(FinalChimePlays >= 1 && ChimeSampled && MeasuredChimePeak > 0.05f && MeasuredChimeRms > 0.01f,
            $"AudioRuntimeService must mix non-silent PCM energy on score chime (plays={FinalChimePlays}, peak={MeasuredChimePeak:0.000}, rms={MeasuredChimeRms:0.000})");

        Check(ScoreTextWidget.Text == $"Score: {FinalScore}",
            $"Retained UI HUD score text must reflect live updated score 'Score: {FinalScore}', got '{ScoreTextWidget.Text}'");
        Check(PhysicsTextWidget!.Text.Contains("2 dynamic", StringComparison.Ordinal) &&
            PhysicsTextWidget.Text.Contains("hits", StringComparison.Ordinal),
            $"Retained UI HUD physics status must update live, got '{PhysicsTextWidget.Text}'");
        Check(NavTextWidget!.Text.StartsWith("AI Nav:", StringComparison.Ordinal),
            $"Retained UI HUD nav status must update live, got '{NavTextWidget.Text}'");
        Check(AudioTextWidget!.Text.Contains($"Chime x{FinalChimePlays}", StringComparison.Ordinal),
            $"Retained UI HUD audio status must reflect score chime playback, got '{AudioTextWidget.Text}'");

        var HostJson = HudHost.DescribeHostJson("runtime");
        var SnapshotJson = HudHost.DescribeCanvasSnapshotJson();
        Check(HostJson.Contains($"Score: {FinalScore}", StringComparison.Ordinal) &&
            SnapshotJson.Length > 20 &&
            ScoreTextWidget.ArrangedBounds.Width > 0.0f &&
            ScoreTextWidget.ArrangedBounds.Height > 0.0f,
            "UiHost must lay out and render live HUD widgets with non-zero bounds and live score text");

        var ResetMethod = HudViewModelType.GetMethod("ResetScore")!;
        ResetMethod.Invoke(HudViewModel, null);
        HudScreen.Tick(RuntimeWorld.FixedDeltaSeconds);
        HudHost.Update(RuntimeWorld.FixedDeltaSeconds, 1280.0f, 720.0f);
        Check(ScoreTextWidget.Text == "Score: 0",
            $"UiCommand resetScore must reset live HUD text back to 'Score: 0', got '{ScoreTextWidget.Text}'");

        FinalSnapshotData = Runtime.Snapshot();
        FinalPreparedWorld = new WorldDocument(FinalSnapshotData, Registry);
        FinalPreparedWorld.ApplyRuntimeFrame(Runtime.Frame);
    }

    UiViewModelRegistry.UnregisterAssembly(ArenaAssembly);

    Console.WriteLine("[VerticalSliceValidation] Phase 4: Verifying GPU PBR scene, shadows, and multi-light extraction...");
    SceneRenderPreparation.Prepare(FinalPreparedWorld, Assets);
    var GpuFrame = GpuSceneBuilder.BuildFrame(FinalPreparedWorld, new UiRect(0, 0, 1280, 720), Assets);
    Check(GpuFrame.Diagnostics.Count == 0,
        $"GpuSceneBuilder must build Arena.sworld with zero diagnostics: {string.Join("; ", GpuFrame.Diagnostics)}");
    Check(GpuFrame.Instances.Count >= 8,
        $"GpuSceneBuilder must submit all visible Arena mesh instances (got {GpuFrame.Instances.Count})");
    Check(GpuFrame.ViewProjection != Matrix4x4.Identity,
        "GPU frame must compute non-identity camera ViewProjection matrix");

    var FloorInstance = GpuFrame.Instances.Single(Inst => Inst.EntityId == "arena-floor");
    Check(FloorInstance.AlbedoTexture is not null &&
        FloorInstance.NormalTexture is not null &&
        FloorInstance.MetallicRoughnessTexture is not null &&
        FloorInstance.AlbedoTexture.Width == 64 &&
        FloorInstance.NormalTexture.Width == 64 &&
        FloorInstance.MetallicRoughnessTexture.Width == 64,
        "Arena floor GPU instance must bind decoded 64x64 Albedo, Normal, and MetallicRoughness textures");

    var CrateInstance = GpuFrame.Instances.Single(Inst => Inst.EntityId == "physics-crate");
    Check(CrateInstance.AlbedoTexture is not null &&
        CrateInstance.NormalTexture is not null &&
        CrateInstance.MetallicRoughnessTexture is not null,
        "Dynamic crate GPU instance must bind decoded PBR Albedo, Normal, and MetallicRoughness textures");

    Check(GpuFrame.ShadowEnabled &&
        GpuFrame.ShadowMapSize == 2048u &&
        GpuFrame.ShadowViewProjection != Matrix4x4.Identity,
        "GPU frame must enable directional shadow map (2048) with valid ShadowViewProjection matrix");
    Check(GpuFrame.Lights.Count == 1 &&
        GpuFrame.PointLights.Count == 1 &&
        GpuFrame.SpotLights.Count == 1 &&
        GpuFrame.SpotLights[0].InnerConeCos > GpuFrame.SpotLights[0].OuterConeCos &&
        GpuFrame.SkyRadiance.LengthSquared() > 0.0f,
        "GPU frame must extract Directional, Sky, Point, and Spot lights cleanly");

    Console.WriteLine("[VerticalSliceValidation] Phase 5: Executing ProjectCookPipeline (Game & Server) and CookBundleRuntime verification...");
    var CookToolProject = Path.Combine(EngineRoot, "Tools", "ProjectCook", "SharpEngine.ProjectCook.csproj");
    var CookBuild = RunProcess("dotnet", ["build", CookToolProject, "-c", "Debug"], EngineRoot);
    Check(CookBuild.ExitCode == 0, $"ProjectCook build must succeed: {CookBuild.Output}{CookBuild.Errors}");
    var CookDll = Path.Combine(EngineRoot, "Tools", "ProjectCook", "bin", "Debug", "net8.0", "SharpEngine.ProjectCook.dll");
    Check(File.Exists(CookDll), "Built SharpEngine.ProjectCook.dll must exist");

    var CookedGameDir = Path.Combine(ValidationRoot, "CookedGame");
    var PackagedGameDir = Path.Combine(ValidationRoot, "PackagedGame");
    var PackagedServerDir = Path.Combine(ValidationRoot, "PackagedServer");

    var GameCookRun = RunProcess("dotnet",
    [
        CookDll, "cook", ArenaManifestPath,
        "--target", "Game",
        "--configuration", "Debug",
        "--platform", "Win64",
        "--engine-root", EngineRoot,
        "--output", CookedGameDir,
    ], EngineRoot);
    Check(GameCookRun.ExitCode == 0,
        $"ProjectCook cook (Game) must succeed: {GameCookRun.Output}{GameCookRun.Errors}");

    var GamePackageRun = RunProcess("dotnet",
    [
        CookDll, "package", ArenaManifestPath,
        "--target", "Game",
        "--configuration", "Debug",
        "--platform", "Win64",
        "--engine-root", EngineRoot,
        "--output", PackagedGameDir,
    ], EngineRoot);
    Check(GamePackageRun.ExitCode == 0,
        $"ProjectCook package (Game) must succeed: {GamePackageRun.Output}{GamePackageRun.Errors}");

    var ServerPackageRun = RunProcess("dotnet",
    [
        CookDll, "package", ArenaManifestPath,
        "--target", "Server",
        "--configuration", "Debug",
        "--platform", "Win64",
        "--engine-root", EngineRoot,
        "--output", PackagedServerDir,
    ], EngineRoot);
    Check(ServerPackageRun.ExitCode == 0,
        $"ProjectCook package (Server) must succeed: {ServerPackageRun.Output}{ServerPackageRun.Errors}");

    var CookedManifestPath = Path.Combine(CookedGameDir, "cook-manifest.json");
    Check(File.Exists(CookedManifestPath), "Cook output must contain cook-manifest.json");
    var CookedManifest = CookManifest.Parse(File.ReadAllText(CookedManifestPath), CookedManifestPath);
    var CookedIds = CookedManifest.Assets.Select(Entry => Entry.Id).ToHashSet(StringComparer.Ordinal);
    foreach (var RequiredId in new[]
    {
        "project://textures/arena-floor-albedo",
        "project://textures/arena-floor-normal",
        "project://textures/arena-floor-metallic-roughness",
        "project://textures/crate-albedo",
        "project://textures/crate-normal",
        "project://textures/crate-metallic-roughness",
        "project://materials/arena-floor",
        "project://materials/obstacle-wall",
        "project://materials/dynamic-crate",
        "project://materials/goal-pad",
        "project://materials/patrol-bot",
        "project://audio/score-chime",
        "project://audio/arena-ambience",
        "project://ui/arena-hud",
        "project://ui/arena-style",
        "project://ui/arena-theme",
    })
    {
        Check(CookedIds.Contains(RequiredId),
            $"Cooked Game manifest must include reachable asset '{RequiredId}'");
    }

    var CookedProjectContent = Path.Combine(CookedGameDir, "Project", "Content");
    foreach (var SidecarRelative in new[]
    {
        "Textures/ArenaFloorAlbedo.stexture",
        "Textures/ArenaFloorAlbedo.png",
        "Textures/ArenaFloorNormal.stexture",
        "Textures/ArenaFloorNormal.png",
        "Textures/ArenaFloorMetallicRoughness.stexture",
        "Textures/ArenaFloorMetallicRoughness.png",
        "Textures/CrateAlbedo.stexture",
        "Textures/CrateAlbedo.png",
        "Textures/CrateNormal.stexture",
        "Textures/CrateNormal.png",
        "Textures/CrateMetallicRoughness.stexture",
        "Textures/CrateMetallicRoughness.png",
        "Audio/ScoreChime.saudio",
        "Audio/ScoreChime.wav",
        "Audio/ArenaAmbience.saudio",
        "Audio/ArenaAmbience.wav",
        "Materials/ArenaFloor.smaterial",
        "Materials/DynamicCrate.smaterial",
        "UI/ArenaHud.sui",
        "UI/ArenaHud.suistyle",
        "UI/ArenaHud.suitheme",
        "Worlds/Arena.sworld",
    })
    {
        var FullCookedFile = Path.Combine(CookedProjectContent, SidecarRelative.Replace('/', Path.DirectorySeparatorChar));
        Check(File.Exists(FullCookedFile) && new FileInfo(FullCookedFile).Length > 0,
            $"Cooked output must include non-empty '{SidecarRelative}'");
    }

    var CookedHudJson = JsonNode.Parse(File.ReadAllText(Path.Combine(CookedProjectContent, "UI", "ArenaHud.sui")))!.AsObject();
    Check(!CookedHudJson.ContainsKey("designSamples") &&
        CookedManifest.StrippingReport.StrippedAssetFields.Any(Item =>
            Item.AssetId == "project://ui/arena-hud" && Item.Field == "designSamples"),
        "Cooked ArenaHud.sui must strip designSamples and record it in CookStrippingReport");

    var PackagedGameEngine = Path.Combine(PackagedGameDir, "Engine");
    var PackagedGameProject = Path.Combine(PackagedGameDir, "Project");
    var PackagedGameManifest = Path.Combine(PackagedGameProject, "ArenaSlice.sharpproject");
    var PackagedGameAssets = AssetRegistry.Load(PackagedGameEngine, PackagedGameProject, PackagedGameManifest);
    var VerifiedGameManifest = CookBundleRuntime.VerifyProjectIfCooked(
        PackagedGameEngine,
        PackagedGameProject,
        PackagedGameManifest,
        "Game",
        PackagedGameAssets);
    Check(VerifiedGameManifest is not null && VerifiedGameManifest.Target == "Game",
        "CookBundleRuntime.VerifyProjectIfCooked must validate packaged Game bundle cleanly");

    var PackagedServerEngine = Path.Combine(PackagedServerDir, "Engine");
    var PackagedServerProject = Path.Combine(PackagedServerDir, "Project");
    var PackagedServerManifest = Path.Combine(PackagedServerProject, "ArenaSlice.sharpproject");
    var PackagedServerAssets = AssetRegistry.Load(PackagedServerEngine, PackagedServerProject, PackagedServerManifest);
    var VerifiedServerManifest = CookBundleRuntime.VerifyProjectIfCooked(
        PackagedServerEngine,
        PackagedServerProject,
        PackagedServerManifest,
        "Server",
        PackagedServerAssets);
    Check(VerifiedServerManifest is not null && VerifiedServerManifest.Target == "Server",
        "CookBundleRuntime.VerifyProjectIfCooked must validate packaged Server bundle cleanly");

    Console.WriteLine($"[VerticalSliceValidation] PASS: {Assertions} end-to-end vertical slice assertions passed!");
}
finally
{
    TryDeleteDirectory(ValidationRoot);
}

static void BuildProjectTarget(string EngineRoot, string ProjectManifest, string Target, Action<bool, string> Check)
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
    Check(Result.ExitCode == 0,
        $"ProjectBuild ({Target}) must succeed: {Result.Output}\n{Result.Errors}");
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

static void TryDeleteDirectory(string DirectoryPath)
{
    try
    {
        if (Directory.Exists(DirectoryPath))
        {
            Directory.Delete(DirectoryPath, true);
        }
    }
    catch
    {
    }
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

sealed class SliceModuleLoadContext : AssemblyLoadContext
{
    private readonly string ModuleDirectory;

    public SliceModuleLoadContext(string ModuleDirectory) : base(isCollectible: false)
    {
        this.ModuleDirectory = ModuleDirectory;
    }

    protected override Assembly? Load(AssemblyName AssemblyName)
    {
        if (string.Equals(AssemblyName.Name, "SharpEngine.Runtime", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var Candidate = Path.Combine(ModuleDirectory, AssemblyName.Name + ".dll");
        if (File.Exists(Candidate))
        {
            return LoadFromAssemblyPath(Candidate);
        }
        return null;
    }
}
