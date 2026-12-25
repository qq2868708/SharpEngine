using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpEngine.Animation;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.Editor;
using SharpEngine.Rendering;
using SharpEngine.Spatial;
using SharpEngine.UI;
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

var ValidationRoot = Path.Combine(EngineRoot, "Saved", "Validation", "GltfImportValidation", Guid.NewGuid().ToString("N"));
var ProjectRoot = Path.Combine(ValidationRoot, "FixtureProject");
var SourceDir = Path.Combine(ValidationRoot, "Sources");
Directory.CreateDirectory(ProjectRoot);
Directory.CreateDirectory(SourceDir);

try
{
    var ProjectManifest = CreateFixtureProject(EngineRoot, ProjectRoot);

    // 1. Static PBR .glb round-trip (node hierarchy baking, UVs, embedded PNG textures, Opaque + AlphaBlend materials)
    var StaticGlbPath = Path.Combine(SourceDir, "pbr_crate.glb");
    WriteStaticPbrGlb(StaticGlbPath);

    var StaticResult = GltfImporter.ImportToProject(StaticGlbPath, ProjectRoot, "Imported/Crate", "Crate");
    Check(StaticResult.Success, $"Static PBR GLB import must succeed: {StaticResult.Code} {StaticResult.Message}");
    Check(StaticResult.PrimaryStaticMeshId is not null, "Static PBR GLB must produce a PrimaryStaticMeshId.");
    Check(StaticResult.TextureIds is not null && StaticResult.TextureIds.Count == 2,
        $"Static PBR GLB must produce 2 textures (albedo sRGB + normal Linear), got {StaticResult.TextureIds?.Count ?? 0}.");
    Check(StaticResult.MaterialIds is not null && StaticResult.MaterialIds.Count == 2,
        $"Static PBR GLB must produce 2 materials (Opaque + AlphaBlend), got {StaticResult.MaterialIds?.Count ?? 0}.");

    var Registry = AssetRegistry.Load(EngineRoot, ProjectRoot, ProjectManifest);
    var RegistryErrors = Registry.Diagnostics.Where(Item => Item.IsError).ToArray();
    Check(RegistryErrors.Length == 0, $"AssetRegistry must load imported static assets cleanly: {string.Join("; ", RegistryErrors.Select(Item => Item.Message))}");

    var StaticMesh = AssetContent.LoadStaticMesh(Registry, StaticResult.PrimaryStaticMeshId!);
    Check(StaticMesh.Positions.Count == 4, $"Imported static quad must have 4 positions, got {StaticMesh.Positions.Count}.");
    Check(StaticMesh.Indices.Count == 6, $"Imported static quad must have 6 indices, got {StaticMesh.Indices.Count}.");
    Check(StaticMesh.Uvs is not null && StaticMesh.Uvs.Count == 4, "Imported static mesh must preserve TEXCOORD_0 UVs.");
    Check(StaticMesh.SourcePath is null && StaticMesh.SourceSha256 is null, "glTF static mesh must keep FBX provenance fields null.");
    // Verify node hierarchy translation (1, 2, 3) was baked into vertex 0 (originally (0, 0, 0)).
    Check(MathF.Abs(StaticMesh.Positions[0].X - 1.0f) < 1e-4f &&
        MathF.Abs(StaticMesh.Positions[0].Y - 2.0f) < 1e-4f &&
        MathF.Abs(StaticMesh.Positions[0].Z - 3.0f) < 1e-4f,
        $"Node hierarchy transform (1,2,3) must be baked into static mesh positions, got ({StaticMesh.Positions[0].X}, {StaticMesh.Positions[0].Y}, {StaticMesh.Positions[0].Z}).");
    Check(MathF.Abs(StaticMesh.Uvs![2].U - 1.0f) < 1e-4f && MathF.Abs(StaticMesh.Uvs[2].V - 1.0f) < 1e-4f,
        "TEXCOORD_0 UV coordinates must round-trip.");

    var OpaqueMaterialId = StaticResult.MaterialIds![0];
    var BlendMaterialId = StaticResult.MaterialIds[1];
    var OpaqueMaterialDesc = Registry.Find(OpaqueMaterialId)!;
    var BlendMaterialDesc = Registry.Find(BlendMaterialId)!;
    var OpaqueRawJson = JsonNode.Parse(File.ReadAllText(Registry.ResolvePath(OpaqueMaterialDesc)!))!.AsObject();
    var BlendRawJson = JsonNode.Parse(File.ReadAllText(Registry.ResolvePath(BlendMaterialDesc)!))!.AsObject();
    Check(OpaqueRawJson["schemaVersion"]?.GetValue<int>() == 2, "Imported material must use schemaVersion 2.");
    Check(!OpaqueRawJson.ContainsKey("blendMode"), "Opaque glTF material must omit 'blendMode' for backward compatibility.");
    Check(string.Equals(BlendRawJson["blendMode"]?.GetValue<string>(), "AlphaBlend", StringComparison.Ordinal),
        "BLEND glTF material must emit 'blendMode': 'AlphaBlend'.");

    var LoadedOpaqueMaterial = AssetContent.LoadMaterial(Registry, OpaqueMaterialId);
    Check(LoadedOpaqueMaterial.AlbedoMap is not null && LoadedOpaqueMaterial.NormalMap is not null,
        "Imported PBR material must link extracted AlbedoMap and NormalMap.");
    Check(LoadedOpaqueMaterial.BlendMode == MaterialBlendMode.Opaque,
        "Imported opaque material must load with MaterialBlendMode.Opaque.");
    Check(MathF.Abs(LoadedOpaqueMaterial.Metallic - 0.25f) < 1e-4f &&
        MathF.Abs(LoadedOpaqueMaterial.Roughness - 0.6f) < 1e-4f &&
        MathF.Abs(LoadedOpaqueMaterial.NormalScale - 1.5f) < 1e-4f,
        "Imported PBR material scalar parameters must round-trip.");

    var LoadedBlendMaterial = AssetContent.LoadMaterial(Registry, BlendMaterialId);
    Check(LoadedBlendMaterial.BlendMode == MaterialBlendMode.AlphaBlend,
        "Imported BLEND material must load with MaterialBlendMode.AlphaBlend.");

    var AlbedoTex = AssetContent.LoadDecodedTexture(Registry, LoadedOpaqueMaterial.AlbedoMap!);
    Check(AlbedoTex.Asset.ColorSpace == TextureColorSpace.Srgb, "BaseColor texture must use sRGB colorSpace.");
    Check(AlbedoTex.Asset.WrapU == TextureWrapMode.ClampToEdge && AlbedoTex.Asset.Filter == TextureFilterMode.Nearest,
        "glTF sampler wrap and filter modes must map to .stexture.");
    Check(AlbedoTex.Image.Width == 2 && AlbedoTex.Image.Height == 2, "Extracted embedded PNG must decode to 2x2 RGBA pixels.");
    Check(AlbedoTex.Asset.SourceSha256 is not null && AlbedoTex.Asset.SourceSha256.Length == 64, "Extracted .stexture must record SHA-256.");

    var NormalTex = AssetContent.LoadDecodedTexture(Registry, LoadedOpaqueMaterial.NormalMap!);
    Check(NormalTex.Asset.ColorSpace == TextureColorSpace.Linear, "Normal texture must use Linear colorSpace.");

    // 2. Text .gltf with base64 data URI + relative external image + path-traversal rejection
    var ExternalGltfDir = Path.Combine(SourceDir, "ExternalTextGltf");
    Directory.CreateDirectory(ExternalGltfDir);
    var ExternalGltfPath = Path.Combine(ExternalGltfDir, "text_quad.gltf");
    WriteTextGltfWithDataUriAndExternalPng(ExternalGltfPath, ExternalGltfDir);

    var ExternalResult = GltfImporter.ImportToProject(ExternalGltfPath, ProjectRoot, "Imported/TextGltf", "TextQuad");
    Check(ExternalResult.Success, $"Text .gltf with base64 buffer and relative PNG must import: {ExternalResult.Code} {ExternalResult.Message}");
    Check(ExternalResult.PrimaryStaticMeshId is not null && ExternalResult.TextureIds!.Count == 1,
        "Text .gltf must produce static mesh and extracted external PNG texture.");

    var MaliciousGltfPath = Path.Combine(ExternalGltfDir, "traversal.gltf");
    File.WriteAllText(MaliciousGltfPath, """
    {
      "asset": { "version": "2.0" },
      "buffers": [ { "byteLength": 16, "uri": "../escape.bin" } ]
    }
    """);
    var TraversalResult = GltfImporter.ImportToProject(MaliciousGltfPath, ProjectRoot, "Imported/Blocked", "Blocked");
    Check(!TraversalResult.Success, "Path traversal URI '../escape.bin' in .gltf must be rejected.");

    // 3. Skeletal + Animation .glb round-trip (duplicate joint deduplication, weight normalization, channel time union)
    var SkinnedGlbPath = Path.Combine(SourceDir, "rigged_character.glb");
    WriteSkinnedAnimatedGlb(SkinnedGlbPath);

    var SkinnedResult = GltfImporter.ImportToProject(SkinnedGlbPath, ProjectRoot, "Imported/Character", "Hero");
    Check(SkinnedResult.Success, $"Skinned + animated GLB import must succeed: {SkinnedResult.Code} {SkinnedResult.Message}");
    Check(SkinnedResult.PrimarySkeletonId is not null, "Skinned GLB must emit a Skeleton asset.");
    Check(SkinnedResult.PrimarySkeletalMeshId is not null, "Skinned GLB must emit a SkeletalMesh asset.");
    Check(SkinnedResult.AnimationIds is not null && SkinnedResult.AnimationIds.Count == 1,
        "Skinned GLB must emit 1 SkeletalAnimation asset.");

    Registry = AssetRegistry.Load(EngineRoot, ProjectRoot, ProjectManifest);
    var LoadedSkeleton = AssetContent.LoadSkeleton(Registry, SkinnedResult.PrimarySkeletonId!);
    Check(LoadedSkeleton.Bones.Count == 2, $"Imported skeleton must have 2 bones, got {LoadedSkeleton.Bones.Count}.");
    Check(LoadedSkeleton.Bones[1].ParentBoneId == LoadedSkeleton.Bones[0].BoneId, "Child bone must link to parent bone.");
    Check(string.Equals(LoadedSkeleton.PreviewMeshId, SkinnedResult.PrimarySkeletalMeshId, StringComparison.OrdinalIgnoreCase),
        "Imported skeleton previewMeshId must reference the imported skeletal mesh.");

    var LoadedSkinnedMesh = AssetContent.LoadSkeletalMesh(Registry, SkinnedResult.PrimarySkeletalMeshId!);
    Check(LoadedSkinnedMesh.Uvs is not null && LoadedSkinnedMesh.Uvs.Count == LoadedSkinnedMesh.Positions.Count,
        "Imported skeletal mesh must include UVs.");
    Check(LoadedSkinnedMesh.Influences.Count == LoadedSkinnedMesh.Positions.Count,
        "Imported skeletal mesh must have one BoneInfluences entry per vertex.");
    foreach (var Influence in LoadedSkinnedMesh.Influences)
    {
        var WeightSum = Influence.Weights.Sum();
        Check(MathF.Abs(WeightSum - 1.0f) < 0.001f, $"Normalized vertex skinning weights must sum to 1.0, got {WeightSum}.");
        Check(Influence.BoneIndices.Distinct().Count() == Influence.BoneIndices.Count,
            "Duplicate joint indices on a vertex must be deduplicated.");
    }

    var LoadedAnim = AssetContent.LoadSkeletalAnimation(Registry, SkinnedResult.AnimationIds![0]);
    Check(LoadedAnim.Duration >= 0.5 - 1e-4 && LoadedAnim.SampleRate == 30.0f,
        $"Imported animation must have duration >= 0.5 and sampleRate 30, got {LoadedAnim.Duration} / {LoadedAnim.SampleRate}.");
    Check(LoadedAnim.Tracks.Count == 1, $"Imported animation must have 1 animated bone track, got {LoadedAnim.Tracks.Count}.");
    Check(LoadedAnim.Tracks[0].Keyframes.Count == 3,
        $"Track keyframe count must be union of translation [0, 0.5] and rotation [0, 0.25, 0.5] = 3, got {LoadedAnim.Tracks[0].Keyframes.Count}.");

    SkeletalAnimationCompatibility.Validate(LoadedAnim, LoadedSkinnedMesh);
    var SkeletonInst = new SkeletonInstance(LoadedSkinnedMesh, LoadedSkeleton);
    var SampledPose = LoadedAnim.Sample(0.25);
    var FrameState = SkeletonInst.Prepare("hero-entity", "hero-comp", SampledPose, "OK");
    Check(FrameState.Positions.Count == LoadedSkinnedMesh.Positions.Count, "Skinned pose evaluation must produce finite vertex positions.");

    // 4. Cook pipeline verification with imported static PBR + skeletal + animation assets
    WriteCookWorld(ProjectRoot, StaticResult.PrimaryStaticMeshId!, OpaqueMaterialId,
        SkinnedResult.PrimarySkeletalMeshId!, SkinnedResult.AnimationIds[0]);
    RunCookVerification(EngineRoot, ProjectManifest, Path.Combine(ValidationRoot, "CookOutput"), Check);

    // 5. EditorRuntime.ImportGltfAsset + MCP assets.import-gltf verification
    VerifyEditorMcpImportAndTransientDebugDraw(EngineRoot, ProjectRoot, ProjectManifest, StaticGlbPath, Check);

    // 6. SceneDebugDrawer deterministic line counts, colors & coverage verification
    VerifySceneDebugDrawer(Check);

    Console.WriteLine($"PASS: GltfImportValidation ({Assertions} assertions)");
    return 0;
}
finally
{
    try
    {
        if (Directory.Exists(ValidationRoot))
        {
            Directory.Delete(ValidationRoot, recursive: true);
        }
    }
    catch
    {
        // Best-effort cleanup of temporary validation directory.
    }
}

static string? InvokeMcpLine(EditorRuntime Editor, string RequestLine)
{
    var OriginalIn = Console.In;
    var OriginalOut = Console.Out;
    try
    {
        using var Reader = new StringReader(RequestLine + Environment.NewLine);
        using var Writer = new StringWriter();
        Console.SetIn(Reader);
        Console.SetOut(Writer);
        McpEndpoint.Run(Editor);
        var Lines = Writer.ToString()
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(Line => Line.Trim())
            .Where(Line => Line.StartsWith("{\"jsonrpc\"", StringComparison.Ordinal))
            .ToArray();
        return Lines.Length == 0 ? null : Lines[^1];
    }
    finally
    {
        Console.SetIn(OriginalIn);
        Console.SetOut(OriginalOut);
    }
}

static void VerifyEditorMcpImportAndTransientDebugDraw(
    string EngineRoot,
    string ProjectRoot,
    string ProjectManifest,
    string StaticGlbPath,
    Action<bool, string> Check)
{
    var PreviousEnv = Environment.GetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST");
    Environment.SetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST", ProjectManifest);
    var Editor = new EditorRuntime(0, 1280, 720, 0);
    try
    {
        Editor.Initialize();

        // Verify tools/list advertises assets.import-gltf
        var ToolsResponse = InvokeMcpLine(Editor, """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""");
        Check(ToolsResponse is not null && ToolsResponse.Contains("\"assets.import-gltf\"", StringComparison.Ordinal),
            "MCP tools/list must advertise 'assets.import-gltf'.");

        // Verify stale revision conflict is rejected cleanly
        var ConflictRequest = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 2,
            ["method"] = "tools/call",
            ["params"] = new JsonObject
            {
                ["name"] = "assets.import-gltf",
                ["arguments"] = new JsonObject
                {
                    ["schemaVersion"] = 1,
                    ["sourcePath"] = StaticGlbPath,
                    ["folder"] = "Imported/McpImport",
                    ["namePrefix"] = "McpCrate",
                    ["expectedRevision"] = "0000000000000000000000000000000000000000000000000000000000000000",
                },
            },
        };
        var ConflictJson = JsonNode.Parse(InvokeMcpLine(Editor, ConflictRequest.ToJsonString())!)!.AsObject();
        Check(ConflictJson["result"]?["isError"]?.GetValue<bool>() == true &&
            string.Equals(ConflictJson["result"]?["structuredContent"]?["code"]?.GetValue<string>(), "GLTF_IMPORT_CONFLICT", StringComparison.Ordinal),
            "MCP assets.import-gltf must reject stale expectedRevision with GLTF_IMPORT_CONFLICT.");

        // Fetch current manifest revision from content.describe
        var ContentDesc = JsonNode.Parse(Editor.DescribeContentJson())!.AsObject();
        var CurrentRevision = ContentDesc["creation"]?["revision"]?.GetValue<string>();
        Check(!string.IsNullOrWhiteSpace(CurrentRevision), "content.describe must expose creation.revision.");

        // Import via MCP with valid expectedRevision
        var ImportRequest = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 3,
            ["method"] = "tools/call",
            ["params"] = new JsonObject
            {
                ["name"] = "assets.import-gltf",
                ["arguments"] = new JsonObject
                {
                    ["schemaVersion"] = 1,
                    ["sourcePath"] = StaticGlbPath,
                    ["folder"] = "Imported/McpImport",
                    ["namePrefix"] = "McpCrate",
                    ["expectedRevision"] = CurrentRevision,
                },
            },
        };
        var ImportResponse = JsonNode.Parse(InvokeMcpLine(Editor, ImportRequest.ToJsonString())!)!.AsObject();
        Check(ImportResponse["result"]?["isError"]?.GetValue<bool>() == false,
            $"MCP assets.import-gltf must succeed: {ImportResponse.ToJsonString()}");
        var ImportedMeshId = ImportResponse["result"]?["structuredContent"]?["primaryStaticMeshId"]?.GetValue<string>();
        Check(!string.IsNullOrWhiteSpace(ImportedMeshId), "MCP assets.import-gltf must return primaryStaticMeshId.");
        Check(Editor.Assets?.Find(ImportedMeshId) is not null, "EditorRuntime.ImportGltfAsset must reload AssetRegistry.");

        // Transient Debug Draw toggles, commands, DescribeEditorJson, and strict non-serialization / non-Undo check
        var RevisionBefore = Editor.DocumentRevision;
        var DirtyBefore = Editor.IsDirty;
        var SerializedBefore = Editor.World!.Data.Serialize();

        var SnapshotBefore = JsonNode.Parse(Editor.DescribeEditorJson())!.AsObject();
        var DebugBefore = SnapshotBefore["viewport"]?["debugDraw"]?.AsObject();
        Check(DebugBefore is not null &&
            DebugBefore["showColliders"]?.GetValue<bool>() == false &&
            DebugBefore["showLights"]?.GetValue<bool>() == false &&
            DebugBefore["showNavigation"]?.GetValue<bool>() == false &&
            DebugBefore["showAudio"]?.GetValue<bool>() == false,
            "DescribeEditorJson().viewport.debugDraw must default all four flags to false.");

        Editor.InvokeUiAction("editor.debug-draw:colliders:true");
        Editor.InvokeUiAction("editor.debug-draw:lights:toggle");
        Editor.InvokeUiAction("editor.command:core.viewport-debug-navigation");
        Editor.InvokeUiAction("editor.command:core.viewport-debug-audio");

        Check(Editor.ShowColliders && Editor.ShowLights && Editor.ShowNavigation && Editor.ShowAudio,
            "Debug draw actions and checkable commands must activate all four transient flags.");

        var SnapshotAfter = JsonNode.Parse(Editor.DescribeEditorJson())!.AsObject();
        var DebugAfter = SnapshotAfter["viewport"]?["debugDraw"]?.AsObject();
        Check(DebugAfter is not null &&
            DebugAfter["showColliders"]?.GetValue<bool>() == true &&
            DebugAfter["showLights"]?.GetValue<bool>() == true &&
            DebugAfter["showNavigation"]?.GetValue<bool>() == true &&
            DebugAfter["showAudio"]?.GetValue<bool>() == true,
            "DescribeEditorJson().viewport.debugDraw must reflect active transient flags.");

        Check(Editor.DocumentRevision == RevisionBefore, "Toggling debug draw must NEVER advance DocumentRevision.");
        Check(Editor.IsDirty == DirtyBefore, "Toggling debug draw must NEVER dirty the World.");
        var SerializedAfter = Editor.World!.Data.Serialize();
        Check(string.Equals(SerializedBefore, SerializedAfter, StringComparison.Ordinal),
            "Toggling debug draw must NEVER serialize into .sworld / SceneData.");
        Check(!SerializedAfter.Contains("ShowColliders", StringComparison.OrdinalIgnoreCase) &&
            !SerializedAfter.Contains("debugDraw", StringComparison.OrdinalIgnoreCase),
            "Serialized .sworld must never contain debug draw fields.");

        // Verify explicit false toggle
        Editor.InvokeUiAction("editor.debug-draw:colliders:false");
        Check(!Editor.ShowColliders, "editor.debug-draw:colliders:false must turn off ShowColliders.");
    }
    finally
    {
        Editor.Shutdown();
        Environment.SetEnvironmentVariable("SHARPENGINE_PROJECT_MANIFEST", PreviousEnv);
    }
}

static void VerifySceneDebugDrawer(Action<bool, string> Check)
{
    var Components = ComponentRegistry.CreateBuiltin();
    var Scene = new SceneData
    {
        Name = "DebugDrawFixture",
        ActiveCameraId = "cam-1",
    };

    // Camera placed at (0, 6, 16) looking toward origin (-Z)
    var Camera = Scene.CreateEntity(Components, "MainCamera");
    Camera.EntityId = "cam-1";
    var CamTransform = Camera.Components.Single(Item => Item.TypeId == "engine.transform");
    CamTransform.State["Position"] = new JsonArray(0.0f, 6.0f, 16.0f);
    CamTransform.State["Rotation"] = new JsonArray(-20.0f, 0.0f, 0.0f);
    var CamComp = ComponentRecord.Create(Components.Find("engine.camera")!, Components);
    Camera.Components.Add(CamComp);

    // Solid Box Collider
    var SolidBox = Scene.CreateEntity(Components, "SolidBox");
    SolidBox.EntityId = "box-solid";
    SolidBox.Components.Single(Item => Item.TypeId == "engine.transform").State["Position"] = new JsonArray(-3.0f, 0.5f, 0.0f);
    var SolidBoxCol = ComponentRecord.Create(Components.Find("engine.box-collider")!, Components);
    SolidBoxCol.State["IsTrigger"] = false;
    SolidBox.Components.Add(SolidBoxCol);

    // Trigger Box Collider
    var TriggerBox = Scene.CreateEntity(Components, "TriggerBox");
    TriggerBox.EntityId = "box-trigger";
    TriggerBox.Components.Single(Item => Item.TypeId == "engine.transform").State["Position"] = new JsonArray(3.0f, 0.5f, 0.0f);
    var TriggerBoxCol = ComponentRecord.Create(Components.Find("engine.box-collider")!, Components);
    TriggerBoxCol.State["IsTrigger"] = true;
    TriggerBox.Components.Add(TriggerBoxCol);

    // Sphere Collider
    var SphereEntity = Scene.CreateEntity(Components, "Sphere");
    SphereEntity.EntityId = "sphere-1";
    SphereEntity.Components.Single(Item => Item.TypeId == "engine.transform").State["Position"] = new JsonArray(0.0f, 1.0f, 0.0f);
    SphereEntity.Components.Add(ComponentRecord.Create(Components.Find("engine.sphere-collider")!, Components));

    // Capsule Collider
    var CapsuleEntity = Scene.CreateEntity(Components, "Capsule");
    CapsuleEntity.EntityId = "capsule-1";
    CapsuleEntity.Components.Single(Item => Item.TypeId == "engine.transform").State["Position"] = new JsonArray(0.0f, 1.0f, -3.0f);
    CapsuleEntity.Components.Add(ComponentRecord.Create(Components.Find("engine.capsule-collider")!, Components));

    // Lights: Directional, Point, Spot
    var DirLight = Scene.CreateEntity(Components, "DirLight");
    DirLight.EntityId = "light-dir";
    DirLight.Components.Single(Item => Item.TypeId == "engine.transform").State["Position"] = new JsonArray(0.0f, 4.0f, 0.0f);
    DirLight.Components.Add(ComponentRecord.Create(Components.Find("engine.directional-light")!, Components));

    var PointLight = Scene.CreateEntity(Components, "PointLight");
    PointLight.EntityId = "light-point";
    PointLight.Components.Single(Item => Item.TypeId == "engine.transform").State["Position"] = new JsonArray(-2.0f, 2.0f, 0.0f);
    var PointComp = ComponentRecord.Create(Components.Find("engine.point-light")!, Components);
    PointComp.State["Range"] = 3.0f;
    PointLight.Components.Add(PointComp);

    var SpotLight = Scene.CreateEntity(Components, "SpotLight");
    SpotLight.EntityId = "light-spot";
    SpotLight.Components.Single(Item => Item.TypeId == "engine.transform").State["Position"] = new JsonArray(2.0f, 3.0f, 0.0f);
    var SpotComp = ComponentRecord.Create(Components.Find("engine.spot-light")!, Components);
    SpotComp.State["Range"] = 4.0f;
    SpotLight.Components.Add(SpotComp);

    // Navigation: NavSurface (100x100 with CellSize 1 -> exercises 64-line/axis cap!) + NavAgent with destination
    var NavSurface = Scene.CreateEntity(Components, "NavSurface");
    NavSurface.EntityId = "nav-surface";
    var NavSurfComp = ComponentRecord.Create(Components.Find("engine.nav-surface")!, Components);
    NavSurfComp.State["Size"] = new JsonArray(10.0f, 10.0f);
    NavSurfComp.State["CellSize"] = 0.1f; // 100 cells -> capped to 64 lines per axis
    NavSurface.Components.Add(NavSurfComp);

    var NavAgent = Scene.CreateEntity(Components, "NavAgent");
    NavAgent.EntityId = "nav-agent";
    NavAgent.Components.Single(Item => Item.TypeId == "engine.transform").State["Position"] = new JsonArray(-1.0f, 0.0f, 1.0f);
    var NavAgentComp = ComponentRecord.Create(Components.Find("engine.nav-agent")!, Components);
    NavAgentComp.State["HasDestination"] = true;
    NavAgentComp.State["Destination"] = new JsonArray(2.0f, 0.0f, -2.0f);
    NavAgent.Components.Add(NavAgentComp);

    // Audio: 1 spatial AudioSource + 1 non-spatial AudioSource
    var SpatialAudio = Scene.CreateEntity(Components, "SpatialAudio");
    SpatialAudio.EntityId = "audio-spatial";
    SpatialAudio.Components.Single(Item => Item.TypeId == "engine.transform").State["Position"] = new JsonArray(0.0f, 1.0f, 2.0f);
    var SpatialAudioComp = ComponentRecord.Create(Components.Find("engine.audio-source")!, Components);
    SpatialAudioComp.State["Spatial"] = true;
    SpatialAudioComp.State["MinDistance"] = 1.0f;
    SpatialAudioComp.State["MaxDistance"] = 3.0f;
    SpatialAudio.Components.Add(SpatialAudioComp);

    var NonSpatialAudio = Scene.CreateEntity(Components, "NonSpatialAudio");
    NonSpatialAudio.EntityId = "audio-2d";
    var NonSpatialAudioComp = ComponentRecord.Create(Components.Find("engine.audio-source")!, Components);
    NonSpatialAudioComp.State["Spatial"] = false;
    NonSpatialAudio.Components.Add(NonSpatialAudioComp);

    var World = new WorldDocument(Scene, Components, "<memory>");
    var Bounds = new UiRect(0, 0, 1280, 720);
    var ViewProjection = Matrix4x4.CreateLookAt(new Vector3(0.0f, 6.0f, 16.0f), Vector3.Zero, Vector3.UnitY) *
        Matrix4x4.CreatePerspectiveFieldOfView(60.0f * (MathF.PI / 180.0f), Bounds.Width / Bounds.Height, 0.1f, 200.0f);

    // All flags OFF -> 0 lines
    var NoneLines = new List<ViewportVertex>();
    SceneDebugDrawer.AppendOverlayLines(NoneLines, World, Bounds, ViewProjection, new SceneDebugDrawOptions());
    Check(NoneLines.Count == 0, "SceneDebugDrawer must emit 0 lines when all toggles are false.");

    // Colliders ON -> deterministic vertices + distinct solid green vs trigger amber colors
    var ColliderLinesA = new List<ViewportVertex>();
    var ColliderLinesB = new List<ViewportVertex>();
    SceneDebugDrawer.AppendOverlayLines(ColliderLinesA, World, Bounds, ViewProjection, new SceneDebugDrawOptions(ShowColliders: true));
    SceneDebugDrawer.AppendOverlayLines(ColliderLinesB, World, Bounds, ViewProjection, new SceneDebugDrawOptions(ShowColliders: true));
    // SolidBox(12) + TriggerBox(12) + Sphere(3*24=72) + Capsule(2*24+4+4*12=100) = 196 edges = 392 vertices
    Check(ColliderLinesA.Count == 392, $"Collider debug draw expected 392 line vertices, got {ColliderLinesA.Count}.");
    Check(ColliderLinesA.Count == ColliderLinesB.Count && ColliderLinesA.SequenceEqual(ColliderLinesB),
        "Collider debug draw output must be 100% deterministic across calls.");
    var HasSolidGreen = ColliderLinesA.Any(V => MathF.Abs(V.R - 0.22f) < 1e-3f && MathF.Abs(V.G - 0.90f) < 1e-3f && MathF.Abs(V.B - 0.36f) < 1e-3f);
    var HasTriggerAmber = ColliderLinesA.Any(V => MathF.Abs(V.R - 1.00f) < 1e-3f && MathF.Abs(V.G - 0.78f) < 1e-3f && MathF.Abs(V.B - 0.16f) < 1e-3f);
    Check(HasSolidGreen && HasTriggerAmber, "Collider debug draw must distinguish solid green and trigger amber colors.");

    // Lights ON -> Directional(10) + Point(3+72=75) + Spot(4+24+24=52) = 137 edges = 274 vertices
    var LightLines = new List<ViewportVertex>();
    SceneDebugDrawer.AppendOverlayLines(LightLines, World, Bounds, ViewProjection, new SceneDebugDrawOptions(ShowLights: true));
    Check(LightLines.Count == 274, $"Light debug draw expected 274 line vertices, got {LightLines.Count}.");

    // Navigation ON -> NavSurface capped at <=64 lines per axis + NavAgent capsule + destination line
    var NavLines = new List<ViewportVertex>();
    SceneDebugDrawer.AppendOverlayLines(NavLines, World, Bounds, ViewProjection, new SceneDebugDrawOptions(ShowNavigation: true));
    // Surface: 4 border + <= 64 X + <= 64 Z <= 132 edges; Agent: 100 capsule + 3 dest = 103 edges -> total <= 235 edges (470 vertices)
    Check(NavLines.Count > 200 && NavLines.Count <= 470,
        $"Navigation debug draw must render capped grid + agent capsule + destination, got {NavLines.Count} vertices.");

    // Verify LiveNavigation snapshot path polyline rendering with a real RuntimeWorld.Navigation snapshot
    var LiveScene = new SceneData
    {
        Name = "LiveNavDebugFixture",
        ActiveCameraId = "cam-live",
    };
    var LiveCam = LiveScene.CreateEntity(Components, "Cam");
    LiveCam.EntityId = "cam-live";
    LiveCam.Components.Single(Item => Item.TypeId == "engine.transform").State["Position"] = new JsonArray(0.0f, 6.0f, 16.0f);
    LiveCam.Components.Add(ComponentRecord.Create(Components.Find("engine.camera")!, Components));

    var LiveSurfEntity = LiveScene.CreateEntity(Components, "Surface");
    LiveSurfEntity.EntityId = "live-surf";
    var LiveSurfComp = ComponentRecord.Create(Components.Find("engine.nav-surface")!, Components);
    LiveSurfComp.State["Size"] = new JsonArray(10.0f, 10.0f);
    LiveSurfComp.State["CellSize"] = 1.0f;
    LiveSurfEntity.Components.Add(LiveSurfComp);

    var LiveAgentEntity = LiveScene.CreateEntity(Components, "Agent");
    LiveAgentEntity.EntityId = "live-agent";
    LiveAgentEntity.Components.Single(Item => Item.TypeId == "engine.transform").State["Position"] = new JsonArray(-2.0f, 0.0f, 0.0f);
    var LiveAgentComp = ComponentRecord.Create(Components.Find("engine.nav-agent")!, Components);
    LiveAgentComp.State["Surface"] = LiveSurfComp.ComponentId;
    LiveAgentComp.State["HasDestination"] = true;
    LiveAgentComp.State["Destination"] = new JsonArray(2.0f, 0.0f, 0.0f);
    LiveAgentEntity.Components.Add(LiveAgentComp);

    var LiveRuntime = new RuntimeWorld(LiveScene, Components);
    LiveRuntime.Tick(1.0f / 60.0f);
    var LiveNavSnapshot = LiveRuntime.Navigation;
    Check(LiveNavSnapshot.Agents.Count == 1 && LiveNavSnapshot.Agents[0].Path.Count >= 2,
        "Live RuntimeWorld.Navigation snapshot must compute an active multi-point agent path.");
    var LiveWorldDoc = new WorldDocument(LiveScene, Components, "<live-nav>");
    var LiveNavLines = new List<ViewportVertex>();
    SceneDebugDrawer.AppendOverlayLines(LiveNavLines, LiveWorldDoc, Bounds, ViewProjection,
        new SceneDebugDrawOptions(ShowNavigation: true), LiveNavSnapshot);
    var HasMagentaPath = LiveNavLines.Any(V => MathF.Abs(V.R - 0.95f) < 1e-3f && MathF.Abs(V.G - 0.30f) < 1e-3f && MathF.Abs(V.B - 0.88f) < 1e-3f);
    Check(HasMagentaPath, "SceneDebugDrawer must render magenta live navigation path polyline when LiveNavigation is provided.");
    LiveRuntime.Dispose();

    // Audio ON -> only SpatialAudio (2 spheres * 3 * 24 = 144 edges = 288 vertices; NonSpatialAudio emits 0!)
    var AudioLines = new List<ViewportVertex>();
    SceneDebugDrawer.AppendOverlayLines(AudioLines, World, Bounds, ViewProjection, new SceneDebugDrawOptions(ShowAudio: true));
    Check(AudioLines.Count == 288, $"Spatial audio debug draw expected 288 line vertices (ignoring non-spatial source), got {AudioLines.Count}.");

    // WorldViewportRenderer integration check
    var BaseOverlay = WorldViewportRenderer.BuildOverlayFrame(World, Bounds);
    var DebugOverlay = WorldViewportRenderer.BuildOverlayFrame(World, Bounds,
        DebugDraw: new SceneDebugDrawOptions(ShowColliders: true, ShowLights: true, ShowNavigation: true, ShowAudio: true));
    Check(DebugOverlay.Lines.Length == BaseOverlay.Lines.Length + ColliderLinesA.Count + LightLines.Count + NavLines.Count + AudioLines.Count,
        "WorldViewportRenderer.BuildOverlayFrame must append all enabled debug draw lines cleanly.");
}

static void RunCookVerification(string EngineRoot, string ProjectManifest, string OutputRoot, Action<bool, string> Check)
{
    var CookProject = Path.Combine(EngineRoot, "Tools", "ProjectCook", "SharpEngine.ProjectCook.csproj");
    var Build = RunProcess("dotnet", ["build", CookProject, "-c", "Debug"], EngineRoot);
    Check(Build.ExitCode == 0, $"ProjectCook build must succeed: {Build.Output}{Build.Errors}");
    var CookDll = Path.Combine(EngineRoot, "Tools", "ProjectCook", "bin", "Debug", "net8.0", "SharpEngine.ProjectCook.dll");
    Check(File.Exists(CookDll), "Built ProjectCook DLL must exist.");

    var CookRun = RunProcess("dotnet", [CookDll, "cook", ProjectManifest, "--target", "Game", "--engine-root", EngineRoot, "--output", OutputRoot], EngineRoot);
    Check(CookRun.ExitCode == 0, $"ProjectCook on glTF-imported project must succeed: {CookRun.Output}{CookRun.Errors}");

    var CookManifestPath = Path.Combine(OutputRoot, "cook-manifest.json");
    Check(File.Exists(CookManifestPath), $"Cook must emit cook-manifest.json at '{CookManifestPath}'.");
    var CookManifestText = File.ReadAllText(CookManifestPath);
    Check(CookManifestText.Contains("project://imported/crate/", StringComparison.OrdinalIgnoreCase),
        "Cook manifest must include imported static PBR glTF assets.");
    Check(CookManifestText.Contains("project://imported/character/", StringComparison.OrdinalIgnoreCase),
        "Cook manifest must include imported skeletal & animation glTF assets.");
}

static string CreateFixtureProject(string EngineRoot, string ProjectRoot)
{
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "Assets"));
    Directory.CreateDirectory(Path.Combine(ProjectRoot, "Content", "Worlds"));

    var EngineVersion = JsonNode.Parse(File.ReadAllText(Path.Combine(EngineRoot, "engine.json")))!["version"]!.GetValue<string>();
    var ProjectManifestPath = Path.Combine(ProjectRoot, "GltfFixture.sharpproject");
    var ProjectJson = new JsonObject
    {
        ["$schema"] = "https://sharpengine.dev/schemas/project-v3.json",
        ["schemaVersion"] = 3,
        ["projectId"] = "gltf-fixture",
        ["displayName"] = "glTF Fixture",
        ["targets"] = new JsonArray("Game", "Editor"),
        ["renderBackends"] = "OpenGL",
        ["engine"] = new JsonObject
        {
            ["id"] = "SharpEngine",
            ["version"] = EngineVersion,
            ["association"] = "gltf-fixture",
            ["manifest"] = "engine.json",
        },
        ["modules"] = new JsonArray(),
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
    };
    File.WriteAllText(ProjectManifestPath, ProjectJson.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");

    var Components = ComponentRegistry.CreateBuiltin();
    var World = new SceneData
    {
        Name = "Main",
        ActiveCameraId = "main-camera",
    };
    var Camera = World.CreateEntity(Components, "MainCamera");
    Camera.EntityId = "main-camera";
    var CamComp = ComponentRecord.Create(Components.Find("engine.camera")!, Components);
    Camera.Components.Add(CamComp);
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Worlds", "Main.sworld"), World.Serialize());

    var AssetsManifest = new JsonObject
    {
        ["schemaVersion"] = 2,
        ["assets"] = new JsonArray
        {
            new JsonObject
            {
                ["id"] = "worlds/main",
                ["type"] = "World",
                ["name"] = "Main",
                ["path"] = "Worlds/Main.sworld",
                ["importer"] = "SharpEngine.WorldJson",
                ["tags"] = new JsonArray(),
            },
        },
    };
    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Assets", "assets.json"),
        AssetsManifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");

    var RuntimeBinariesDir = Path.Combine(ProjectRoot, "Binaries", "Win64", "Debug", "Game");
    Directory.CreateDirectory(RuntimeBinariesDir);
    var ManifestHash = CookBundleRuntime.ComputeFileSha256Hex(ProjectManifestPath);
    var RuntimeModulesJson = new JsonObject
    {
        ["schemaVersion"] = 2,
        ["platform"] = "Win64",
        ["configuration"] = "Debug",
        ["target"] = "Game",
        ["engineId"] = "SharpEngine",
        ["engineVersion"] = EngineVersion,
        ["projectManifestHash"] = ManifestHash,
        ["files"] = new JsonArray(),
        ["modules"] = new JsonArray(),
    };
    File.WriteAllText(Path.Combine(RuntimeBinariesDir, "modules.runtime.json"),
        RuntimeModulesJson.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");

    return ProjectManifestPath;
}

static void WriteCookWorld(
    string ProjectRoot,
    string StaticMeshId,
    string MaterialId,
    string SkeletalMeshId,
    string AnimationId)
{
    var Components = ComponentRegistry.CreateBuiltin();
    var Scene = new SceneData
    {
        Name = "Main",
        ActiveCameraId = "main-camera",
    };

    var Camera = Scene.CreateEntity(Components, "MainCamera");
    Camera.EntityId = "main-camera";
    var CamComp = ComponentRecord.Create(Components.Find("engine.camera")!, Components);
    Camera.Components.Add(CamComp);

    var StaticEntity = Scene.CreateEntity(Components, "ImportedCrate");
    StaticEntity.EntityId = "imported-crate";
    var StaticComp = ComponentRecord.Create(Components.Find("engine.static-mesh")!, Components);
    StaticComp.State["Mesh"] = StaticMeshId;
    StaticComp.State["Material"] = MaterialId;
    StaticEntity.Components.Add(StaticComp);

    var SkinnedEntity = Scene.CreateEntity(Components, "ImportedHero");
    SkinnedEntity.EntityId = "imported-hero";
    var SkinnedComp = ComponentRecord.Create(Components.Find("engine.skeletal-mesh")!, Components);
    SkinnedComp.State["Mesh"] = SkeletalMeshId;
    SkinnedEntity.Components.Add(SkinnedComp);
    var AnimatorComp = ComponentRecord.Create(Components.Find("engine.animator")!, Components);
    AnimatorComp.State["Clip"] = AnimationId;
    SkinnedEntity.Components.Add(AnimatorComp);

    File.WriteAllText(Path.Combine(ProjectRoot, "Content", "Worlds", "Main.sworld"), Scene.Serialize());
}

static void WriteStaticPbrGlb(string OutputPath)
{
    var Bin = new MemoryStream();
    int AppendAligned(byte[] Data, out int Length)
    {
        while ((Bin.Position & 3) != 0)
        {
            Bin.WriteByte(0);
        }
        var Offset = (int)Bin.Position;
        Bin.Write(Data, 0, Data.Length);
        Length = Data.Length;
        return Offset;
    }

    var Positions = PackFloats([
        0.0f, 0.0f, 0.0f,
        1.0f, 0.0f, 0.0f,
        1.0f, 1.0f, 0.0f,
        0.0f, 1.0f, 0.0f,
    ]);
    var Uvs = PackFloats([
        0.0f, 0.0f,
        1.0f, 0.0f,
        1.0f, 1.0f,
        0.0f, 1.0f,
    ]);
    var Indices = PackUInt16([0, 1, 2, 0, 2, 3]);
    var AlbedoPng = CreateMinimalPng2x2(220, 120, 40, 255);
    var NormalPng = CreateMinimalPng2x2(128, 128, 255, 255);

    var PosOffset = AppendAligned(Positions, out var PosLen);
    var UvOffset = AppendAligned(Uvs, out var UvLen);
    var IdxOffset = AppendAligned(Indices, out var IdxLen);
    var AlbedoOffset = AppendAligned(AlbedoPng, out var AlbedoLen);
    var NormalOffset = AppendAligned(NormalPng, out var NormalLen);
    while ((Bin.Position & 3) != 0)
    {
        Bin.WriteByte(0);
    }
    var BinBytes = Bin.ToArray();

    var Root = new JsonObject
    {
        ["asset"] = new JsonObject { ["version"] = "2.0" },
        ["scene"] = 0,
        ["scenes"] = new JsonArray
        {
            new JsonObject { ["nodes"] = new JsonArray(0) },
        },
        ["nodes"] = new JsonArray
        {
            new JsonObject
            {
                ["name"] = "ParentOffset",
                ["translation"] = new JsonArray(1.0f, 2.0f, 3.0f),
                ["children"] = new JsonArray(1, 2),
            },
            new JsonObject
            {
                ["name"] = "CrateQuad",
                ["mesh"] = 0,
            },
            new JsonObject
            {
                ["name"] = "GlassQuad",
                ["translation"] = new JsonArray(0.0f, 0.0f, 1.0f),
                ["mesh"] = 1,
            },
        },
        ["meshes"] = new JsonArray
        {
            new JsonObject
            {
                ["name"] = "CrateMesh",
                ["primitives"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["attributes"] = new JsonObject
                        {
                            ["POSITION"] = 0,
                            ["TEXCOORD_0"] = 1,
                        },
                        ["indices"] = 2,
                        ["material"] = 0,
                    },
                },
            },
            new JsonObject
            {
                ["name"] = "GlassMesh",
                ["primitives"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["attributes"] = new JsonObject
                        {
                            ["POSITION"] = 0,
                            ["TEXCOORD_0"] = 1,
                        },
                        ["indices"] = 2,
                        ["material"] = 1,
                    },
                },
            },
        },
        ["materials"] = new JsonArray
        {
            new JsonObject
            {
                ["name"] = "CratePbr",
                ["alphaMode"] = "OPAQUE",
                ["pbrMetallicRoughness"] = new JsonObject
                {
                    ["baseColorFactor"] = new JsonArray(0.9f, 0.8f, 0.7f, 1.0f),
                    ["metallicFactor"] = 0.25f,
                    ["roughnessFactor"] = 0.6f,
                    ["baseColorTexture"] = new JsonObject { ["index"] = 0 },
                },
                ["normalTexture"] = new JsonObject
                {
                    ["index"] = 1,
                    ["scale"] = 1.5f,
                },
            },
            new JsonObject
            {
                ["name"] = "GlassBlend",
                ["alphaMode"] = "BLEND",
                ["pbrMetallicRoughness"] = new JsonObject
                {
                    ["baseColorFactor"] = new JsonArray(0.4f, 0.8f, 1.0f, 0.35f),
                    ["metallicFactor"] = 0.0f,
                    ["roughnessFactor"] = 0.1f,
                },
            },
        },
        ["textures"] = new JsonArray
        {
            new JsonObject { ["source"] = 0, ["sampler"] = 0 },
            new JsonObject { ["source"] = 1, ["sampler"] = 1 },
        },
        ["samplers"] = new JsonArray
        {
            new JsonObject { ["wrapS"] = 33071, ["wrapT"] = 33071, ["magFilter"] = 9728, ["minFilter"] = 9728 },
            new JsonObject { ["wrapS"] = 10497, ["wrapT"] = 10497, ["magFilter"] = 9729, ["minFilter"] = 9987 },
        },
        ["images"] = new JsonArray
        {
            new JsonObject { ["name"] = "crate_albedo", ["bufferView"] = 3, ["mimeType"] = "image/png" },
            new JsonObject { ["name"] = "crate_normal", ["bufferView"] = 4, ["mimeType"] = "image/png" },
        },
        ["buffers"] = new JsonArray
        {
            new JsonObject { ["byteLength"] = BinBytes.Length },
        },
        ["bufferViews"] = new JsonArray
        {
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = PosOffset, ["byteLength"] = PosLen },
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = UvOffset, ["byteLength"] = UvLen },
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = IdxOffset, ["byteLength"] = IdxLen },
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = AlbedoOffset, ["byteLength"] = AlbedoLen },
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = NormalOffset, ["byteLength"] = NormalLen },
        },
        ["accessors"] = new JsonArray
        {
            new JsonObject { ["bufferView"] = 0, ["componentType"] = 5126, ["count"] = 4, ["type"] = "VEC3" },
            new JsonObject { ["bufferView"] = 1, ["componentType"] = 5126, ["count"] = 4, ["type"] = "VEC2" },
            new JsonObject { ["bufferView"] = 2, ["componentType"] = 5123, ["count"] = 6, ["type"] = "SCALAR" },
        },
    };

    WriteGlbFile(OutputPath, Root, BinBytes);
}

static void WriteTextGltfWithDataUriAndExternalPng(string GltfPath, string DirectoryPath)
{
    var PngPath = Path.Combine(DirectoryPath, "ext_albedo.png");
    File.WriteAllBytes(PngPath, CreateMinimalPng2x2(40, 200, 120, 255));

    var Bin = new MemoryStream();
    var Positions = PackFloats([
        0.0f, 0.0f, 0.0f,
        1.0f, 0.0f, 0.0f,
        0.5f, 1.0f, 0.0f,
    ]);
    var Uvs = PackFloats([
        0.0f, 0.0f,
        1.0f, 0.0f,
        0.5f, 1.0f,
    ]);
    Bin.Write(Positions, 0, Positions.Length);
    var UvOffset = (int)Bin.Position;
    Bin.Write(Uvs, 0, Uvs.Length);
    var BufferBytes = Bin.ToArray();
    var DataUri = "data:application/octet-stream;base64," + Convert.ToBase64String(BufferBytes);

    var Root = new JsonObject
    {
        ["asset"] = new JsonObject { ["version"] = "2.0" },
        ["scene"] = 0,
        ["scenes"] = new JsonArray { new JsonObject { ["nodes"] = new JsonArray(0) } },
        ["nodes"] = new JsonArray { new JsonObject { ["name"] = "Tri", ["mesh"] = 0 } },
        ["meshes"] = new JsonArray
        {
            new JsonObject
            {
                ["name"] = "TextTri",
                ["primitives"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["attributes"] = new JsonObject { ["POSITION"] = 0, ["TEXCOORD_0"] = 1 },
                        ["material"] = 0,
                    },
                },
            },
        },
        ["materials"] = new JsonArray
        {
            new JsonObject
            {
                ["name"] = "TextMat",
                ["pbrMetallicRoughness"] = new JsonObject
                {
                    ["baseColorTexture"] = new JsonObject { ["index"] = 0 },
                },
            },
        },
        ["textures"] = new JsonArray { new JsonObject { ["source"] = 0 } },
        ["images"] = new JsonArray { new JsonObject { ["uri"] = "ext_albedo.png" } },
        ["buffers"] = new JsonArray { new JsonObject { ["byteLength"] = BufferBytes.Length, ["uri"] = DataUri } },
        ["bufferViews"] = new JsonArray
        {
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = 0, ["byteLength"] = Positions.Length },
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = UvOffset, ["byteLength"] = Uvs.Length },
        },
        ["accessors"] = new JsonArray
        {
            new JsonObject { ["bufferView"] = 0, ["componentType"] = 5126, ["count"] = 3, ["type"] = "VEC3" },
            new JsonObject { ["bufferView"] = 1, ["componentType"] = 5126, ["count"] = 3, ["type"] = "VEC2" },
        },
    };

    File.WriteAllText(GltfPath, Root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
}

static void WriteSkinnedAnimatedGlb(string OutputPath)
{
    var Bin = new MemoryStream();
    int AppendAligned(byte[] Data, out int Length)
    {
        while ((Bin.Position & 3) != 0)
        {
            Bin.WriteByte(0);
        }
        var Offset = (int)Bin.Position;
        Bin.Write(Data, 0, Data.Length);
        Length = Data.Length;
        return Offset;
    }

    var Positions = PackFloats([
        -0.5f, 0.0f, 0.0f,
         0.5f, 0.0f, 0.0f,
         0.5f, 2.0f, 0.0f,
        -0.5f, 2.0f, 0.0f,
    ]);
    var Uvs = PackFloats([
        0.0f, 0.0f,
        1.0f, 0.0f,
        1.0f, 1.0f,
        0.0f, 1.0f,
    ]);
    var Indices = PackUInt16([0, 1, 2, 0, 2, 3]);
    // Vertex 2 intentionally has duplicate joint index 1 and unnormalized weights to test deduplication + normalization!
    var Joints = new byte[]
    {
        0, 0, 0, 0,
        0, 0, 0, 0,
        1, 1, 0, 0,
        1, 0, 0, 0,
    };
    var Weights = PackFloats([
        1.0f, 0.0f, 0.0f, 0.0f,
        2.0f, 0.0f, 0.0f, 0.0f,
        0.4f, 0.4f, 0.2f, 0.0f,
        0.75f, 0.25f, 0.0f, 0.0f,
    ]);

    var BindRoot = Matrix4x4.Identity;
    var BindArm = Matrix4x4.CreateTranslation(0.0f, 1.0f, 0.0f);
    Matrix4x4.Invert(BindRoot, out var IbmRoot);
    Matrix4x4.Invert(BindArm, out var IbmArm);
    var InverseBind = PackMatrices([IbmRoot, IbmArm]);

    var TransTimes = PackFloats([0.0f, 0.5f]);
    var TransValues = PackFloats([
        0.0f, 1.0f, 0.0f,
        0.0f, 1.25f, 0.0f,
    ]);
    var RotTimes = PackFloats([0.0f, 0.25f, 0.5f]);
    var Q0 = Quaternion.Identity;
    var Q1 = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
    var Q2 = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.0f);
    var RotValues = PackFloats([
        Q0.X, Q0.Y, Q0.Z, Q0.W,
        Q1.X, Q1.Y, Q1.Z, Q1.W,
        Q2.X, Q2.Y, Q2.Z, Q2.W,
    ]);

    var PosOff = AppendAligned(Positions, out var PosLen);
    var UvOff = AppendAligned(Uvs, out var UvLen);
    var IdxOff = AppendAligned(Indices, out var IdxLen);
    var JointOff = AppendAligned(Joints, out var JointLen);
    var WeightOff = AppendAligned(Weights, out var WeightLen);
    var IbmOff = AppendAligned(InverseBind, out var IbmLen);
    var TTimeOff = AppendAligned(TransTimes, out var TTimeLen);
    var TValOff = AppendAligned(TransValues, out var TValLen);
    var RTimeOff = AppendAligned(RotTimes, out var RTimeLen);
    var RValOff = AppendAligned(RotValues, out var RValLen);
    while ((Bin.Position & 3) != 0)
    {
        Bin.WriteByte(0);
    }
    var BinBytes = Bin.ToArray();

    var Root = new JsonObject
    {
        ["asset"] = new JsonObject { ["version"] = "2.0" },
        ["scene"] = 0,
        ["scenes"] = new JsonArray { new JsonObject { ["nodes"] = new JsonArray(0, 2) } },
        ["nodes"] = new JsonArray
        {
            new JsonObject
            {
                ["name"] = "Root",
                ["children"] = new JsonArray(1),
            },
            new JsonObject
            {
                ["name"] = "Arm",
                ["translation"] = new JsonArray(0.0f, 1.0f, 0.0f),
            },
            new JsonObject
            {
                ["name"] = "HeroMeshNode",
                ["mesh"] = 0,
                ["skin"] = 0,
            },
        },
        ["skins"] = new JsonArray
        {
            new JsonObject
            {
                ["name"] = "HeroRig",
                ["joints"] = new JsonArray(0, 1),
                ["inverseBindMatrices"] = 5,
            },
        },
        ["meshes"] = new JsonArray
        {
            new JsonObject
            {
                ["name"] = "HeroBody",
                ["primitives"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["attributes"] = new JsonObject
                        {
                            ["POSITION"] = 0,
                            ["TEXCOORD_0"] = 1,
                            ["JOINTS_0"] = 3,
                            ["WEIGHTS_0"] = 4,
                        },
                        ["indices"] = 2,
                    },
                },
            },
        },
        ["animations"] = new JsonArray
        {
            new JsonObject
            {
                ["name"] = "Wave",
                ["samplers"] = new JsonArray
                {
                    new JsonObject { ["input"] = 6, ["output"] = 7, ["interpolation"] = "LINEAR" },
                    new JsonObject { ["input"] = 8, ["output"] = 9, ["interpolation"] = "LINEAR" },
                },
                ["channels"] = new JsonArray
                {
                    new JsonObject { ["sampler"] = 0, ["target"] = new JsonObject { ["node"] = 1, ["path"] = "translation" } },
                    new JsonObject { ["sampler"] = 1, ["target"] = new JsonObject { ["node"] = 1, ["path"] = "rotation" } },
                },
            },
        },
        ["buffers"] = new JsonArray { new JsonObject { ["byteLength"] = BinBytes.Length } },
        ["bufferViews"] = new JsonArray
        {
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = PosOff, ["byteLength"] = PosLen },
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = UvOff, ["byteLength"] = UvLen },
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = IdxOff, ["byteLength"] = IdxLen },
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = JointOff, ["byteLength"] = JointLen },
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = WeightOff, ["byteLength"] = WeightLen },
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = IbmOff, ["byteLength"] = IbmLen },
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = TTimeOff, ["byteLength"] = TTimeLen },
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = TValOff, ["byteLength"] = TValLen },
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = RTimeOff, ["byteLength"] = RTimeLen },
            new JsonObject { ["buffer"] = 0, ["byteOffset"] = RValOff, ["byteLength"] = RValLen },
        },
        ["accessors"] = new JsonArray
        {
            new JsonObject { ["bufferView"] = 0, ["componentType"] = 5126, ["count"] = 4, ["type"] = "VEC3" },
            new JsonObject { ["bufferView"] = 1, ["componentType"] = 5126, ["count"] = 4, ["type"] = "VEC2" },
            new JsonObject { ["bufferView"] = 2, ["componentType"] = 5123, ["count"] = 6, ["type"] = "SCALAR" },
            new JsonObject { ["bufferView"] = 3, ["componentType"] = 5121, ["count"] = 4, ["type"] = "VEC4" },
            new JsonObject { ["bufferView"] = 4, ["componentType"] = 5126, ["count"] = 4, ["type"] = "VEC4" },
            new JsonObject { ["bufferView"] = 5, ["componentType"] = 5126, ["count"] = 2, ["type"] = "MAT4" },
            new JsonObject { ["bufferView"] = 6, ["componentType"] = 5126, ["count"] = 2, ["type"] = "SCALAR" },
            new JsonObject { ["bufferView"] = 7, ["componentType"] = 5126, ["count"] = 2, ["type"] = "VEC3" },
            new JsonObject { ["bufferView"] = 8, ["componentType"] = 5126, ["count"] = 3, ["type"] = "SCALAR" },
            new JsonObject { ["bufferView"] = 9, ["componentType"] = 5126, ["count"] = 3, ["type"] = "VEC4" },
        },
    };

    WriteGlbFile(OutputPath, Root, BinBytes);
}

static void WriteGlbFile(string PathValue, JsonObject Root, byte[] BinBytes)
{
    var RawJson = Encoding.UTF8.GetBytes(Root.ToJsonString());
    var JsonPad = (4 - (RawJson.Length & 3)) & 3;
    var JsonChunk = new byte[RawJson.Length + JsonPad];
    Buffer.BlockCopy(RawJson, 0, JsonChunk, 0, RawJson.Length);
    for (var Index = RawJson.Length; Index < JsonChunk.Length; Index++)
    {
        JsonChunk[Index] = 0x20;
    }

    var BinPad = (4 - (BinBytes.Length & 3)) & 3;
    var BinChunk = new byte[BinBytes.Length + BinPad];
    Buffer.BlockCopy(BinBytes, 0, BinChunk, 0, BinBytes.Length);

    var TotalLength = 12 + 8 + JsonChunk.Length + 8 + BinChunk.Length;
    using var Stream = File.Create(PathValue);
    Span<byte> Header = stackalloc byte[12];
    BinaryPrimitives.WriteUInt32LittleEndian(Header[0..4], 0x46546C67u);
    BinaryPrimitives.WriteUInt32LittleEndian(Header[4..8], 2u);
    BinaryPrimitives.WriteUInt32LittleEndian(Header[8..12], (uint)TotalLength);
    Stream.Write(Header);

    Span<byte> ChunkHeader = stackalloc byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(ChunkHeader[0..4], (uint)JsonChunk.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(ChunkHeader[4..8], 0x4E4F534Au);
    Stream.Write(ChunkHeader);
    Stream.Write(JsonChunk);

    BinaryPrimitives.WriteUInt32LittleEndian(ChunkHeader[0..4], (uint)BinChunk.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(ChunkHeader[4..8], 0x004E4942u);
    Stream.Write(ChunkHeader);
    Stream.Write(BinChunk);
}

static byte[] PackFloats(float[] Values)
{
    var Bytes = new byte[Values.Length * 4];
    for (var Index = 0; Index < Values.Length; Index++)
    {
        BinaryPrimitives.WriteSingleLittleEndian(Bytes.AsSpan(Index * 4, 4), Values[Index]);
    }
    return Bytes;
}

static byte[] PackUInt16(ushort[] Values)
{
    var Bytes = new byte[Values.Length * 2];
    for (var Index = 0; Index < Values.Length; Index++)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(Bytes.AsSpan(Index * 2, 2), Values[Index]);
    }
    return Bytes;
}

static byte[] PackMatrices(Matrix4x4[] Matrices)
{
    var Floats = new float[Matrices.Length * 16];
    for (var Index = 0; Index < Matrices.Length; Index++)
    {
        var M = Matrices[Index];
        var Base = Index * 16;
        Floats[Base + 0] = M.M11;
        Floats[Base + 1] = M.M12;
        Floats[Base + 2] = M.M13;
        Floats[Base + 3] = M.M14;
        Floats[Base + 4] = M.M21;
        Floats[Base + 5] = M.M22;
        Floats[Base + 6] = M.M23;
        Floats[Base + 7] = M.M24;
        Floats[Base + 8] = M.M31;
        Floats[Base + 9] = M.M32;
        Floats[Base + 10] = M.M33;
        Floats[Base + 11] = M.M34;
        Floats[Base + 12] = M.M41;
        Floats[Base + 13] = M.M42;
        Floats[Base + 14] = M.M43;
        Floats[Base + 15] = M.M44;
    }
    return PackFloats(Floats);
}

static byte[] CreateMinimalPng2x2(byte R, byte G, byte B, byte A)
{
    using var Output = new MemoryStream();
    Output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

    var Ihdr = new byte[13];
    BinaryPrimitives.WriteUInt32BigEndian(Ihdr.AsSpan(0, 4), 2u);
    BinaryPrimitives.WriteUInt32BigEndian(Ihdr.AsSpan(4, 4), 2u);
    Ihdr[8] = 8; // bit depth
    Ihdr[9] = 6; // RGBA
    WritePngChunk(Output, "IHDR", Ihdr);

    var RawScanlines = new byte[2 * (1 + 2 * 4)];
    for (var Row = 0; Row < 2; Row++)
    {
        var RowStart = Row * 9;
        RawScanlines[RowStart] = 0; // filter None
        for (var Col = 0; Col < 2; Col++)
        {
            var Pixel = RowStart + 1 + Col * 4;
            RawScanlines[Pixel + 0] = R;
            RawScanlines[Pixel + 1] = G;
            RawScanlines[Pixel + 2] = B;
            RawScanlines[Pixel + 3] = A;
        }
    }

    using var Compressed = new MemoryStream();
    using (var Zlib = new ZLibStream(Compressed, CompressionLevel.Optimal, leaveOpen: true))
    {
        Zlib.Write(RawScanlines, 0, RawScanlines.Length);
    }
    WritePngChunk(Output, "IDAT", Compressed.ToArray());
    WritePngChunk(Output, "IEND", Array.Empty<byte>());
    return Output.ToArray();
}

static void WritePngChunk(Stream Output, string ChunkType, byte[] Data)
{
    Span<byte> LengthBytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(LengthBytes, (uint)Data.Length);
    Output.Write(LengthBytes);

    var TypeBytes = Encoding.ASCII.GetBytes(ChunkType);
    Output.Write(TypeBytes);
    Output.Write(Data);

    var Crc = ComputeCrc32(TypeBytes, Data);
    Span<byte> CrcBytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(CrcBytes, Crc);
    Output.Write(CrcBytes);
}

static uint ComputeCrc32(byte[] TypeBytes, byte[] Data)
{
    var Crc = 0xFFFFFFFFu;
    void Update(byte[] Bytes)
    {
        foreach (var Value in Bytes)
        {
            Crc ^= Value;
            for (var Bit = 0; Bit < 8; Bit++)
            {
                Crc = (Crc & 1u) != 0u ? (Crc >> 1) ^ 0xEDB88320u : Crc >> 1;
            }
        }
    }
    Update(TypeBytes);
    Update(Data);
    return ~Crc;
}

static string FindEngineRoot(string Start)
{
    var DirectoryInfo = new DirectoryInfo(Path.GetFullPath(Start));
    while (DirectoryInfo is not null)
    {
        if (File.Exists(Path.Combine(DirectoryInfo.FullName, "engine.json")))
        {
            return DirectoryInfo.FullName;
        }
        DirectoryInfo = DirectoryInfo.Parent;
    }
    throw new DirectoryNotFoundException("Could not locate SharpEngine root containing engine.json.");
}

static (int ExitCode, string Output, string Errors) RunProcess(string FileName, IReadOnlyList<string> Arguments, string WorkingDirectory)
{
    var Info = new ProcessStartInfo(FileName)
    {
        WorkingDirectory = WorkingDirectory,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
    };
    foreach (var Argument in Arguments)
    {
        Info.ArgumentList.Add(Argument);
    }
    using var ProcessHandle = Process.Start(Info)!;
    var Output = ProcessHandle.StandardOutput.ReadToEnd();
    var Errors = ProcessHandle.StandardError.ReadToEnd();
    ProcessHandle.WaitForExit();
    return (ProcessHandle.ExitCode, Output, Errors);
}
