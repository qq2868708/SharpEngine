using System.Numerics;
using SharpEngine.Animation;
using SharpEngine.Assets;
using SharpEngine.Components;
using SharpEngine.Interop;
using SharpEngine.Rendering;
using SharpEngine.UI;
using SharpEngine.World;

var Root = Path.GetFullPath(args.Length > 0 ? args[0] :
    Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
var Assertions = 0;
void Check(bool Condition, string Message)
{
    if (!Condition)
    {
        throw new InvalidOperationException(Message);
    }
    Assertions++;
}

var Assets = AssetRegistry.Load(Root);
var World = WorldDocument.Load(Path.Combine(Root, "Content", "Worlds", "Main.sworld"));
SceneRenderPreparation.Prepare(World, Assets);
var Bounds = new UiRect(0, 0, 1280, 720);
var Frame = GpuSceneBuilder.BuildFrame(World, Bounds, Assets);
Check(Frame.Instances.Count == 3, "The sample world must submit three GPU mesh instances");
Check(Frame.Lights.Count == 1, "The sample world must submit one directional light");
Check(System.Numerics.Vector3.Distance(Frame.SkyRadiance,
        new System.Numerics.Vector3(0.24f)) < 0.0001f,
    "The sample world must derive sky radiance from its Sky Light component");
Check(Frame.ViewProjection != System.Numerics.Matrix4x4.Identity,
    "The GPU frame must contain the active camera view-projection matrix");

var Skeletal = Frame.Instances.Single(Instance => Instance.Mesh.Skinned);
Check(Skeletal.Mesh.AssetId == "engine://meshes/uefn-mannequin",
    "The mannequin must retain its stable asset identity");
Check(Skeletal.Mesh.Vertices.Count == 27_972 && Skeletal.Mesh.Indices.Count == 27_972,
    "Flat shading must expand the 9,324 mannequin triangles deterministically");
Check(Skeletal.Mesh.Sections.Count > 0 &&
    Skeletal.Mesh.Sections.All(Section =>
        Section.BoneMap.Count <= GpuSceneBuilder.MaximumBonesPerSection),
    "Every skeletal section must fit the portable GPU bone palette");
var SourceMesh = AssetContent.LoadSkeletalMesh(Assets,
    "engine://meshes/uefn-mannequin");
var UsedBones = SourceMesh.Influences.SelectMany(Influence =>
        Influence.BoneIndices.Zip(Influence.Weights)
            .Where(Pair => Pair.Second > 0).Select(Pair => Pair.First))
    .Distinct().Order().ToArray();
var SectionBones = Skeletal.Mesh.Sections.SelectMany(Section => Section.BoneMap)
    .Distinct().Order().ToArray();
Check(SectionBones.SequenceEqual(UsedBones),
    "The mannequin section maps must retain every bone with a non-zero influence");
Check(Skeletal.SkinMatrices.Count == 88,
    "The live skeletal instance must submit all current skin matrices");
Check(Skeletal.Mesh.BvhNodes.Count > 0 && Skeletal.Mesh.BvhTriangles.Count == 9_324,
    "The derived payload must contain a complete deterministic picking BVH");
Check(Skeletal.Mesh.Minimum.X <= Skeletal.Mesh.Maximum.X &&
    Skeletal.Mesh.Minimum.Y <= Skeletal.Mesh.Maximum.Y &&
    Skeletal.Mesh.Minimum.Z <= Skeletal.Mesh.Maximum.Z,
    "The derived payload bounds must be ordered");

var FirstSnapshot = GpuSceneBuilder.DescribeCache(Assets);
var SecondFrame = GpuSceneBuilder.BuildFrame(World, Bounds, Assets);
var SecondSnapshot = GpuSceneBuilder.DescribeCache(Assets);
Check(SecondFrame.Instances.Select(Instance => Instance.Mesh.ContentHash)
        .SequenceEqual(Frame.Instances.Select(Instance => Instance.Mesh.ContentHash)),
    "Unchanged assets must retain stable GPU payload hashes");
Check(SecondSnapshot.Hits >= FirstSnapshot.Hits + 3,
    "A repeated frame must reuse all three resident mesh payloads");
Check(SecondSnapshot.ResidentPayloads == 3 && SecondSnapshot.ResidentBytes > 0,
    "The cache snapshot must expose resident payload count and bytes");

var CacheRoot = Path.Combine(Root, "Intermediate", "RenderCache");
Check(Frame.Instances.Select(Instance => Path.Combine(CacheRoot,
        Instance.Mesh.ContentHash.ToLowerInvariant() + ".sgpumesh")).All(File.Exists),
    "Every referenced payload must be atomically persisted in the render cache");

var ReloadedAssets = AssetRegistry.Load(Root);
var ReloadedWorld = WorldDocument.Load(Path.Combine(Root, "Content", "Worlds", "Main.sworld"));
SceneRenderPreparation.Prepare(ReloadedWorld, ReloadedAssets);
var Reloaded = GpuSceneBuilder.BuildFrame(ReloadedWorld, Bounds, ReloadedAssets);
var ReloadedSnapshot = GpuSceneBuilder.DescribeCache(ReloadedAssets);
Check(Reloaded.Instances.Select(Instance => Instance.Mesh.ContentHash)
        .SequenceEqual(Frame.Instances.Select(Instance => Instance.Mesh.ContentHash)),
    "Disk-cached payloads must preserve deterministic identities across registries");
Check(ReloadedSnapshot.Rebuilds == 0,
    "A second registry must read valid payloads without rebuilding them");

var NoSkyData = World.Data.Clone();
NoSkyData.Entities.RemoveAll(Entity => Entity.Components.Any(Component =>
    Component.TypeId == "engine.sky-light"));
var NoSkyWorld = new WorldDocument(NoSkyData, World.Registry);
SceneRenderPreparation.Prepare(NoSkyWorld, Assets);
var NoSkyFrame = GpuSceneBuilder.BuildFrame(NoSkyWorld, Bounds, Assets);
Check(NoSkyFrame.SkyRadiance == System.Numerics.Vector3.Zero,
    "A GPU scene without an active Sky Light must submit zero sky radiance");

var PreviewBefore = GpuSceneBuilder.DescribeCache(Assets);
var MultiHost = new MultiViewportGpuHost();
var ExpectedResourceKeys = Frame.Instances.Select(Instance => Instance.Mesh.ResourceKey)
    .Order(StringComparer.Ordinal).ToArray();
var CameraMatrices = new List<System.Numerics.Matrix4x4>();
for (var Index = 0; Index < 4; Index++)
{
    var PreviewViewport = new Viewport3D("preview-" + Index, "multi-preview");
    PreviewViewport.Frame([new System.Numerics.Vector3(-1), new System.Numerics.Vector3(1)]);
    PreviewViewport.Navigation.Orbit(Index * 35f, Index * 8f);
    PreviewViewport.AddContent(new WorldGpuPreviewContent(World, Assets));
    PreviewViewport.Render(MultiHost);
    Check(PreviewViewport.LastFrameUsedGpuScene,
        "Observer preview Viewport3D must submit GPU scenes without modifying the World");
    Check(MultiHost.LastFrame?.Triangles.Length == 0 && MultiHost.LastScene?.Draws.Count == 3,
        "GPU observer viewport submits all three meshes with no CPU triangle expansion");
    Check(MultiHost.LastScene!.Draws.Select(Draw => Draw.Mesh.ResourceKey)
            .Order(StringComparer.Ordinal).SequenceEqual(ExpectedResourceKeys),
        "GPU observer viewport shares the exact cached mesh resource identities");
    CameraMatrices.Add(MultiHost.LastScene.ViewProjection);
}
Check(CameraMatrices.Distinct().Count() == 4,
    "Four observer viewports produce four distinct camera projections on the GPU path");
Check(GpuSceneBuilder.DescribeCache(Assets).Rebuilds == PreviewBefore.Rebuilds,
    "Multi-viewport observer rendering reuses cached GpuMeshPayload instances without rebuilding");

Check(NativeGpuSceneAbi.MinimumApiVersion == 28, "GPU scene ABI requires NativeEngineApiTable v28");
Check(NativeGpuSceneAbi.ResourceIdSize == 24, "GpuResourceId ABI must be 24 bytes");
Check(NativeGpuSceneAbi.VertexSize == 144, "GpuSceneVertex ABI must be 144 bytes");
Check(NativeGpuSceneAbi.TextureUploadSize == 64 &&
    NativeGpuSceneAbi.TextureUploadPixelsOffset == 24 &&
    NativeGpuSceneAbi.TextureUploadWidthOffset == 32 &&
    NativeGpuSceneAbi.TextureUploadGenerateMipmapsOffset == 56,
    "GpuTextureUpload ABI must be 64 bytes with exact field offsets");
Check(NativeGpuSceneAbi.DirectionalLightSize == 32, "GpuDirectionalLight ABI must be 32 bytes");
Check(NativeGpuSceneAbi.PointLightSize == 32, "GpuPointLight ABI must be 32 bytes");
Check(NativeGpuSceneAbi.SpotLightSize == 48, "GpuSpotLight ABI must be 48 bytes");
Check(NativeGpuSceneAbi.DrawSize == 224 &&
    NativeGpuSceneAbi.DrawEmissiveColorOffset == 208 &&
    NativeGpuSceneAbi.DrawEmissiveIntensityOffset == 220,
    "GpuSceneDraw ABI must be 224 bytes with exact Emissive field offsets");
Check(NativeGpuSceneAbi.FrameSize == 360 &&
    NativeGpuSceneAbi.FrameShadowNormalBiasOffset == 240 &&
    NativeGpuSceneAbi.FrameEnvironmentFlagsOffset == 244 &&
    NativeGpuSceneAbi.FrameSkyZenithColorOffset == 248 &&
    NativeGpuSceneAbi.FrameFogStartOffset == 260 &&
    NativeGpuSceneAbi.FrameSkyHorizonColorOffset == 264 &&
    NativeGpuSceneAbi.FrameFogDensityOffset == 276 &&
    NativeGpuSceneAbi.FrameSkyGroundColorOffset == 280 &&
    NativeGpuSceneAbi.FrameFogColorOffset == 296 &&
    NativeGpuSceneAbi.FramePostProcessFlagsOffset == 312 &&
    NativeGpuSceneAbi.FrameToneMappingModeOffset == 316 &&
    NativeGpuSceneAbi.FrameExposureOffset == 320 &&
    NativeGpuSceneAbi.FrameBloomThresholdOffset == 324 &&
    NativeGpuSceneAbi.FrameBloomIntensityOffset == 328 &&
    NativeGpuSceneAbi.FrameBloomRadiusOffset == 332 &&
    NativeGpuSceneAbi.FrameSsaoRadiusOffset == 336 &&
    NativeGpuSceneAbi.FrameSsaoIntensityOffset == 340 &&
    NativeGpuSceneAbi.FrameSsaoBiasOffset == 344 &&
    NativeGpuSceneAbi.FrameVignetteIntensityOffset == 348 &&
    NativeGpuSceneAbi.FrameIblIntensityOffset == 352 &&
    NativeGpuSceneAbi.FrameReservedPost0Offset == 356,
    "GpuSceneFrame ABI must be 360 bytes with exact SkyDome, Fog, and PostProcess field offsets");
Check(GpuSceneBuilder.PayloadVersion == 4, "GPU mesh payload cache version must be 4");
Check(!Frame.Environment.RenderSkyDome && !Frame.Environment.FogEnabled,
    "Migrated v1 SkyLight in Main.sworld must keep RenderSkyDome and FogEnabled false");
Check(Frame.PostProcess.HasValue &&
    Frame.PostProcess.Value.ToneMappingMode == ToneMappingMode.AcesFilmic &&
    MathF.Abs(Frame.PostProcess.Value.Exposure - 1.0f) < 0.0001f &&
    !Frame.PostProcess.Value.BloomEnabled &&
    !Frame.PostProcess.Value.SsaoEnabled &&
    MathF.Abs(Frame.PostProcess.Value.IblIntensity - 1.0f) < 0.0001f &&
    MathF.Abs(Frame.PostProcess.Value.VignetteIntensity - 0.0f) < 0.0001f,
    "Legacy scene without PostProcessComponent must resolve GpuPostProcessSettings.Default");

Check(Frame.ShadowEnabled && Frame.ShadowMapSize == 2048u &&
    Frame.ShadowViewProjection != Matrix4x4.Identity,
    "Sample world with shadow-casting directional light must compute directional shadow matrix");
var FirstVertex = Frame.Instances[0].Mesh.Vertices[0];
var TangentLength = new Vector3(FirstVertex.Tangent.X, FirstVertex.Tangent.Y, FirstVertex.Tangent.Z).Length();
var NormalDotTangent = MathF.Abs(Vector3.Dot(FirstVertex.Normal,
    new Vector3(FirstVertex.Tangent.X, FirstVertex.Tangent.Y, FirstVertex.Tangent.Z)));
Check(MathF.Abs(TangentLength - 1.0f) < 0.001f && NormalDotTangent < 0.001f &&
    (MathF.Abs(FirstVertex.Tangent.W - 1.0f) < 0.001f || MathF.Abs(FirstVertex.Tangent.W + 1.0f) < 0.001f),
    "Generated tangent basis must be orthonormal with +/-1 handedness");

var MultiLightData = World.Data.Clone();
var PointEntity = MultiLightData.CreateEntity(World.Registry, "ValidationPointLight");
PointEntity.Components[0].State["Position"] = new System.Text.Json.Nodes.JsonArray(2.0f, 3.0f, 1.0f);
var PointComponent = MultiLightData.AddComponent(World.Registry, PointEntity.EntityId, "engine.point-light").Last();
PointComponent.State["Color"] = new System.Text.Json.Nodes.JsonArray(1.0f, 0.5f, 0.25f, 1.0f);
PointComponent.State["Intensity"] = 4.0f;
PointComponent.State["Range"] = 12.0f;
var SpotEntity = MultiLightData.CreateEntity(World.Registry, "ValidationSpotLight");
SpotEntity.Components[0].State["Position"] = new System.Text.Json.Nodes.JsonArray(-2.0f, 4.0f, 2.0f);
var SpotComponent = MultiLightData.AddComponent(World.Registry, SpotEntity.EntityId, "engine.spot-light").Last();
SpotComponent.State["Color"] = new System.Text.Json.Nodes.JsonArray(0.2f, 0.6f, 1.0f, 1.0f);
SpotComponent.State["Intensity"] = 5.0f;
SpotComponent.State["Range"] = 18.0f;
SpotComponent.State["InnerConeAngle"] = 15.0f;
SpotComponent.State["OuterConeAngle"] = 30.0f;
var MultiLightWorld = new WorldDocument(MultiLightData, World.Registry);
SceneRenderPreparation.Prepare(MultiLightWorld, Assets);
var MultiLightFrame = GpuSceneBuilder.BuildFrame(MultiLightWorld, Bounds, Assets);
Check(MultiLightFrame.PointLights.Count == 1 && MultiLightFrame.PointLights[0].Range == 12.0f &&
    MultiLightFrame.SpotLights.Count == 1 && MultiLightFrame.SpotLights[0].Range == 18.0f &&
    MultiLightFrame.SpotLights[0].InnerConeCos > MultiLightFrame.SpotLights[0].OuterConeCos,
    "GPU scene frame must extract enabled Point and Spot lights with cosine cone bounds");

var TempDir = Directory.CreateTempSubdirectory("SharpEngine-TextureValidation-");
try
{
    var ContentDir = Directory.CreateDirectory(Path.Combine(TempDir.FullName, "Content", "Textures"));
    var TgaPath = Path.Combine(ContentDir.FullName, "Checker.tga");
    var TgaBytes = new byte[18 + 2 * 2 * 4];
    TgaBytes[2] = 2;
    TgaBytes[12] = 2;
    TgaBytes[14] = 2;
    TgaBytes[16] = 32;
    TgaBytes[17] = 0x28;
    TgaBytes[18] = 10;
    TgaBytes[19] = 20;
    TgaBytes[20] = 30;
    TgaBytes[21] = 255;
    File.WriteAllBytes(TgaPath, TgaBytes);

    var TextureAssetObj = new TextureAsset(
        "project://textures/checker",
        "Checker",
        "Textures/Checker.tga",
        TextureColorSpace.Srgb,
        TextureWrapMode.Repeat,
        TextureWrapMode.ClampToEdge,
        TextureFilterMode.Linear,
        GenerateMipmaps: true);
    var TexturePath = Path.Combine(ContentDir.FullName, "Checker.stexture");
    File.WriteAllText(TexturePath, TextureAssetObj.Serialize());
    var MaterialDir = Directory.CreateDirectory(Path.Combine(TempDir.FullName, "Content", "Materials"));
    File.WriteAllText(Path.Combine(MaterialDir.FullName, "Pbr.smaterial"), """
        {
          "schemaVersion": 2,
          "name": "Pbr",
          "shader": "Standard",
          "baseColor": [1, 1, 1, 1],
          "metallic": 0.25,
          "roughness": 0.4,
          "albedoMap": "project://textures/checker",
          "normalScale": 1.5
        }
        """);
    var AssetsDir = Directory.CreateDirectory(Path.Combine(TempDir.FullName, "Content", "Assets"));
    File.WriteAllText(Path.Combine(AssetsDir.FullName, "assets.json"), """
        {
          "schemaVersion": 2,
          "assets": [
            {"id":"textures/checker","type":"Texture","name":"Checker","path":"Textures/Checker.stexture","importer":"SharpEngine.TextureJson"},
            {"id":"materials/pbr","type":"Material","name":"Pbr","path":"Materials/Pbr.smaterial","importer":"SharpEngine.MaterialJson"}
          ]
        }
        """);
    var ProjectManifest = Path.Combine(TempDir.FullName, "TexTest.sharpproject");
    File.WriteAllText(ProjectManifest, """
        {"schemaVersion":3,"projectId":"tex-test","engine":{"id":"SharpEngine","version":"0.2.0-dev","association":"validation","manifest":"engine.json"},"modules":[],"assets":{"manifest":"Content/Assets/assets.json"}}
        """);
    var TempRegistry = AssetRegistry.LoadFromManifests(Path.Combine(Root, "engine.json"), ProjectManifest);
    var LoadedTexture = GpuSceneBuilder.ResolveTexture(TempRegistry, "project://textures/checker");
    var ReloadedTexture = GpuSceneBuilder.ResolveTexture(TempRegistry, "project://textures/checker");
    Check(LoadedTexture.Width == 2 && LoadedTexture.Height == 2 &&
        LoadedTexture.ResourceIdHigh == ReloadedTexture.ResourceIdHigh &&
        LoadedTexture.ResourceIdLow == ReloadedTexture.ResourceIdLow &&
        LoadedTexture.ContentHash == ReloadedTexture.ContentHash,
        ".stexture must decode TGA to RGBA8 and produce a deterministic GPU texture hash");
    var LoadedMaterial = AssetContent.LoadMaterial(TempRegistry, "project://materials/pbr");
    Check(LoadedMaterial.AlbedoMap == "project://textures/checker" &&
        MathF.Abs(LoadedMaterial.NormalScale - 1.5f) < 0.0001f &&
        MathF.Abs(LoadedMaterial.Metallic - 0.25f) < 0.0001f &&
        LoadedMaterial.BlendMode == MaterialBlendMode.Opaque,
        "Material v2 schema must load PBR texture maps, normalScale, and default Opaque blendMode cleanly");

    var V1Material = AssetContent.ParseMaterial("""
        {
          "schemaVersion": 1,
          "name": "LegacyV1",
          "shader": "Standard",
          "baseColor": [1, 1, 1, 1],
          "metallic": 0.0,
          "roughness": 0.5
        }
        """, "v1-test");
    Check(V1Material.BlendMode == MaterialBlendMode.Opaque,
        "Material v1 without blendMode must default to Opaque");
    var AlphaMaterial = AssetContent.ParseMaterial("""
        {
          "schemaVersion": 2,
          "name": "Glass",
          "shader": "Standard",
          "baseColor": [0.7, 0.85, 1.0, 0.35],
          "metallic": 0.0,
          "roughness": 0.1,
          "blendMode": "AlphaBlend"
        }
        """, "alpha-test");
    Check(AlphaMaterial.BlendMode == MaterialBlendMode.AlphaBlend,
        "Material v2 must parse AlphaBlend blendMode");
    var AdditiveMaterial = AssetContent.ParseMaterial("""
        {
          "schemaVersion": 2,
          "name": "Glow",
          "shader": "Standard",
          "baseColor": [1.0, 0.6, 0.2, 0.8],
          "metallic": 0.0,
          "roughness": 1.0,
          "blendMode": "Additive"
        }
        """, "add-test");
    Check(AdditiveMaterial.BlendMode == MaterialBlendMode.Additive,
        "Material v2 must parse Additive blendMode");
    var InvalidBlendRejected = false;
    try
    {
        _ = AssetContent.ParseMaterial("""
            {
              "schemaVersion": 2,
              "name": "BadBlend",
              "shader": "Standard",
              "baseColor": [1, 1, 1, 1],
              "metallic": 0.0,
              "roughness": 0.5,
              "blendMode": "Multiply"
            }
            """, "bad-blend");
    }
    catch (InvalidDataException)
    {
        InvalidBlendRejected = true;
    }
    Check(InvalidBlendRejected, "Material parser must reject unsupported blendMode values");

    var EmissiveRgbMaterial = AssetContent.ParseMaterial("""
        {
          "schemaVersion": 2,
          "name": "Neon",
          "shader": "Standard",
          "baseColor": [0.1, 0.1, 0.1, 1.0],
          "metallic": 0.0,
          "roughness": 0.4,
          "emissiveColor": [1.0, 0.4, 0.1],
          "emissiveIntensity": 6.5
        }
        """, "emissive-rgb-test");
    Check(MathF.Abs(EmissiveRgbMaterial.EmissiveColor.R - 1.0f) < 0.0001f &&
        MathF.Abs(EmissiveRgbMaterial.EmissiveColor.G - 0.4f) < 0.0001f &&
        MathF.Abs(EmissiveRgbMaterial.EmissiveColor.B - 0.1f) < 0.0001f &&
        MathF.Abs(EmissiveRgbMaterial.EmissiveIntensity - 6.5f) < 0.0001f,
        "Material v2 must parse 3-channel emissiveColor and emissiveIntensity");
    var EmissiveRgbaMaterial = AssetContent.ParseMaterial("""
        {
          "schemaVersion": 1,
          "name": "NeonV1",
          "shader": "Standard",
          "baseColor": [0.1, 0.1, 0.1, 1.0],
          "metallic": 0.0,
          "roughness": 0.4,
          "emissiveColor": [0.2, 0.8, 1.0, 1.0],
          "emissiveIntensity": 3.0
        }
        """, "emissive-rgba-test");
    Check(MathF.Abs(EmissiveRgbaMaterial.EmissiveColor.G - 0.8f) < 0.0001f &&
        MathF.Abs(EmissiveRgbaMaterial.EmissiveIntensity - 3.0f) < 0.0001f,
        "Material v1 must accept optional 4-channel emissiveColor and emissiveIntensity");
    Check(V1Material.EmissiveColor == default && V1Material.EmissiveIntensity == 0.0f,
        "Legacy material without emissive fields must default EmissiveColor and EmissiveIntensity to zero");
    var InvalidEmissiveRejected = false;
    try
    {
        _ = AssetContent.ParseMaterial("""
            {
              "schemaVersion": 2,
              "name": "BadEmissive",
              "shader": "Standard",
              "baseColor": [1, 1, 1, 1],
              "metallic": 0.0,
              "roughness": 0.5,
              "emissiveColor": [1.5, 0.0, 0.0],
              "emissiveIntensity": 2.0
            }
            """, "bad-emissive-color");
    }
    catch (InvalidDataException)
    {
        InvalidEmissiveRejected = true;
    }
    Check(InvalidEmissiveRejected, "Material parser must reject emissiveColor channels outside [0, 1]");
    var InvalidEmissiveIntensityRejected = false;
    try
    {
        _ = AssetContent.ParseMaterial("""
            {
              "schemaVersion": 2,
              "name": "BadEmissiveIntensity",
              "shader": "Standard",
              "baseColor": [1, 1, 1, 1],
              "metallic": 0.0,
              "roughness": 0.5,
              "emissiveColor": [1.0, 0.5, 0.2],
              "emissiveIntensity": 120.0
            }
            """, "bad-emissive-intensity");
    }
    catch (InvalidDataException)
    {
        InvalidEmissiveIntensityRejected = true;
    }
    Check(InvalidEmissiveIntensityRejected, "Material parser must reject emissiveIntensity outside [0, 100]");

    File.WriteAllText(Path.Combine(MaterialDir.FullName, "Emissive.smaterial"), """
        {
          "schemaVersion": 2,
          "name": "Emissive",
          "shader": "Standard",
          "baseColor": [0.05, 0.05, 0.05, 1.0],
          "metallic": 0.0,
          "roughness": 0.5,
          "emissiveColor": [1.0, 0.5, 0.2],
          "emissiveIntensity": 4.0
        }
        """);

    File.WriteAllText(Path.Combine(MaterialDir.FullName, "Glass.smaterial"), """
        {
          "schemaVersion": 2,
          "name": "Glass",
          "shader": "Standard",
          "baseColor": [0.7, 0.85, 1.0, 0.35],
          "metallic": 0.0,
          "roughness": 0.1,
          "blendMode": "AlphaBlend"
        }
        """);
    File.WriteAllText(Path.Combine(AssetsDir.FullName, "assets.json"), """
        {
          "schemaVersion": 2,
          "assets": [
            {"id":"textures/checker","type":"Texture","name":"Checker","path":"Textures/Checker.stexture","importer":"SharpEngine.TextureJson"},
            {"id":"materials/pbr","type":"Material","name":"Pbr","path":"Materials/Pbr.smaterial","importer":"SharpEngine.MaterialJson"},
            {"id":"materials/glass","type":"Material","name":"Glass","path":"Materials/Glass.smaterial","importer":"SharpEngine.MaterialJson"},
            {"id":"materials/emissive","type":"Material","name":"Emissive","path":"Materials/Emissive.smaterial","importer":"SharpEngine.MaterialJson"}
          ]
        }
        """);
    var BlendRegistry = AssetRegistry.LoadFromManifests(Path.Combine(Root, "engine.json"), ProjectManifest);
    var EnvScene = World.Data.Clone();
    var SkyComp = EnvScene.Entities.SelectMany(E => E.Components).Single(C => C.TypeId == "engine.sky-light");
    SkyComp.State["RenderSkyDome"] = true;
    SkyComp.State["ZenithColor"] = new System.Text.Json.Nodes.JsonArray(0.11f, 0.22f, 0.55f, 1.0f);
    SkyComp.State["HorizonColor"] = new System.Text.Json.Nodes.JsonArray(0.65f, 0.78f, 0.92f, 1.0f);
    SkyComp.State["GroundColor"] = new System.Text.Json.Nodes.JsonArray(0.20f, 0.19f, 0.17f, 1.0f);
    SkyComp.State["FogEnabled"] = true;
    SkyComp.State["FogColor"] = new System.Text.Json.Nodes.JsonArray(0.60f, 0.72f, 0.84f, 1.0f);
    SkyComp.State["FogStart"] = 15.0f;
    SkyComp.State["FogDensity"] = 0.03f;
    var PostEntity = EnvScene.CreateEntity(World.Registry, "PostProcess");
    var PostComp = EnvScene.AddComponent(World.Registry, PostEntity.EntityId, "engine.post-process").Last();
    PostComp.State["ToneMappingMode"] = nameof(ToneMappingMode.Reinhard);
    PostComp.State["Exposure"] = 1.6f;
    PostComp.State["BloomEnabled"] = true;
    PostComp.State["BloomThreshold"] = 0.9f;
    PostComp.State["BloomIntensity"] = 0.45f;
    PostComp.State["BloomRadius"] = 1.3f;
    PostComp.State["SsaoEnabled"] = true;
    PostComp.State["SsaoRadius"] = 0.7f;
    PostComp.State["SsaoIntensity"] = 1.1f;
    PostComp.State["SsaoBias"] = 0.03f;
    PostComp.State["VignetteIntensity"] = 0.2f;
    PostComp.State["IblIntensity"] = 1.5f;
    var GlassEntity = EnvScene.CreateEntity(World.Registry, "GlassCube");
    var GlassMesh = EnvScene.AddComponent(World.Registry, GlassEntity.EntityId, "engine.mesh-renderer").Last();
    GlassMesh.State["Mesh"] = "engine://meshes/cube";
    GlassMesh.State["Material"] = "project://materials/glass";
    var EmissiveEntity = EnvScene.CreateEntity(World.Registry, "EmissiveCube");
    var EmissiveMesh = EnvScene.AddComponent(World.Registry, EmissiveEntity.EntityId, "engine.mesh-renderer").Last();
    EmissiveMesh.State["Mesh"] = "engine://meshes/cube";
    EmissiveMesh.State["Material"] = "project://materials/emissive";
    var EnvWorld = new WorldDocument(EnvScene, World.Registry);
    SceneRenderPreparation.Prepare(EnvWorld, BlendRegistry);
    var EnvFrame = GpuSceneBuilder.BuildFrame(EnvWorld, Bounds, BlendRegistry);
    Check(EnvFrame.Environment.RenderSkyDome &&
        EnvFrame.Environment.FogEnabled &&
        Vector3.Distance(EnvFrame.Environment.SkyZenithColor, new Vector3(0.11f, 0.22f, 0.55f)) < 0.0001f &&
        Vector3.Distance(EnvFrame.Environment.SkyHorizonColor, new Vector3(0.65f, 0.78f, 0.92f)) < 0.0001f &&
        Vector3.Distance(EnvFrame.Environment.SkyGroundColor, new Vector3(0.20f, 0.19f, 0.17f)) < 0.0001f &&
        Vector3.Distance(EnvFrame.Environment.FogColor, new Vector3(0.60f, 0.72f, 0.84f)) < 0.0001f &&
        MathF.Abs(EnvFrame.Environment.FogStart - 15.0f) < 0.0001f &&
        MathF.Abs(EnvFrame.Environment.FogDensity - 0.03f) < 0.0001f,
        "GpuSceneFrame must extract SkyLightComponent v2 SkyDome and Fog environment settings");
    Check(EnvFrame.PostProcess.HasValue &&
        EnvFrame.PostProcess.Value.ToneMappingMode == ToneMappingMode.Reinhard &&
        MathF.Abs(EnvFrame.PostProcess.Value.Exposure - 1.6f) < 0.0001f &&
        EnvFrame.PostProcess.Value.BloomEnabled &&
        MathF.Abs(EnvFrame.PostProcess.Value.BloomThreshold - 0.9f) < 0.0001f &&
        MathF.Abs(EnvFrame.PostProcess.Value.BloomIntensity - 0.45f) < 0.0001f &&
        MathF.Abs(EnvFrame.PostProcess.Value.BloomRadius - 1.3f) < 0.0001f &&
        EnvFrame.PostProcess.Value.SsaoEnabled &&
        MathF.Abs(EnvFrame.PostProcess.Value.SsaoRadius - 0.7f) < 0.0001f &&
        MathF.Abs(EnvFrame.PostProcess.Value.SsaoIntensity - 1.1f) < 0.0001f &&
        MathF.Abs(EnvFrame.PostProcess.Value.SsaoBias - 0.03f) < 0.0001f &&
        MathF.Abs(EnvFrame.PostProcess.Value.VignetteIntensity - 0.2f) < 0.0001f &&
        MathF.Abs(EnvFrame.PostProcess.Value.IblIntensity - 1.5f) < 0.0001f,
        "GpuSceneFrame must extract PostProcessComponent settings");
    var GlassInstance = EnvFrame.Instances.Single(I => I.EntityId == GlassEntity.EntityId);
    Check(GlassInstance.BlendMode == MaterialBlendMode.AlphaBlend && !GlassInstance.CastShadow,
        "Non-opaque AlphaBlend mesh must set BlendMode=AlphaBlend and skip shadow casting");
    var EmissiveInstance = EnvFrame.Instances.Single(I => I.EntityId == EmissiveEntity.EntityId);
    Check(Vector3.Distance(EmissiveInstance.EmissiveColor, new Vector3(1.0f, 0.5f, 0.2f)) < 0.0001f &&
        MathF.Abs(EmissiveInstance.EmissiveIntensity - 4.0f) < 0.0001f,
        "GpuSceneInstance must pack material EmissiveColor and EmissiveIntensity");

    var EnvHost = new MultiViewportGpuHost();
    var EnvViewport = new Viewport3D("env-preview", "env-preview");
    EnvViewport.Frame([new Vector3(-1), new Vector3(1)]);
    EnvViewport.AddContent(new WorldGpuPreviewContent(EnvWorld, BlendRegistry));
    EnvViewport.Render(EnvHost);
    Check(EnvHost.LastScene is not null &&
        EnvHost.LastScene.Environment.RenderSkyDome &&
        EnvHost.LastScene.Environment.FogEnabled &&
        MathF.Abs(EnvHost.LastScene.Environment.FogDensity - 0.03f) < 0.0001f &&
        EnvHost.LastScene.PostProcess.HasValue &&
        EnvHost.LastScene.PostProcess.Value.ToneMappingMode == ToneMappingMode.Reinhard &&
        EnvHost.LastScene.PostProcess.Value.BloomEnabled &&
        EnvHost.LastScene.PostProcess.Value.SsaoEnabled &&
        EnvHost.LastScene.Draws.Any(Draw => MathF.Abs(Draw.EmissiveIntensity - 4.0f) < 0.0001f),
        "Viewport3D must propagate GpuEnvironmentSettings, GpuPostProcessSettings, and Emissive into ViewportGpuScene");

    // Verify CPU/Offscreen SceneRenderer emits bright pixels for an emissive mesh in a dark scene
    var DarkEmissiveScene = new SceneData
    {
        WorldId = "dark-emissive",
        Name = "DarkEmissive",
    };
    var DarkCam = DarkEmissiveScene.CreateEntity(World.Registry, "Cam");
    DarkCam.Components[0].State["Position"] = new System.Text.Json.Nodes.JsonArray(0.0f, 0.0f, 4.0f);
    _ = DarkEmissiveScene.AddComponent(World.Registry, DarkCam.EntityId, "engine.camera");
    DarkEmissiveScene.ActiveCameraId = DarkCam.EntityId;
    var DarkCube = DarkEmissiveScene.CreateEntity(World.Registry, "GlowCube");
    var DarkCubeComp = DarkEmissiveScene.AddComponent(World.Registry, DarkCube.EntityId, "engine.mesh-renderer").Last();
    DarkCubeComp.State["Mesh"] = "engine://meshes/cube";
    DarkCubeComp.State["Material"] = "project://materials/emissive";
    var DarkWorld = new WorldDocument(DarkEmissiveScene, World.Registry);
    var DarkCpuFrame = SceneRenderer.BuildFrame(DarkWorld, Bounds, BlendRegistry);
    Check(DarkCpuFrame.Triangles.Length > 0 && DarkCpuFrame.Triangles.Max(V => V.R) > 0.8f,
        "SceneRenderer must shade emissive materials brightly even with zero scene lights");

    // Smooth-normal GpuMeshPayload generation (static + skeletal), CPU/Offscreen smooth-normal parity,
    // dynamic skinned shadow frustum expansion, and bone-count bounds clamping.
    var MeshesDir = Directory.CreateDirectory(Path.Combine(TempDir.FullName, "Content", "Meshes"));
    var SkeletonsDir = Directory.CreateDirectory(Path.Combine(TempDir.FullName, "Content", "Skeletons"));
    var AnimationsDir = Directory.CreateDirectory(Path.Combine(TempDir.FullName, "Content", "Animations"));

    var SmoothPositions = new AssetVector3[]
    {
        new(-1.0f, 0.0f, 0.0f),
        new(1.0f, 0.0f, 0.0f),
        new(0.0f, 1.5f, 0.0f),
    };
    var SmoothIndices = new int[]
    {
        0, 1, 2,
    };
    var AuthoredSmoothNormals = new AssetVector3[]
    {
        new(-0.6f, 0.0f, 0.8f),
        new(0.6f, 0.0f, 0.8f),
        new(0.0f, 0.6f, 0.8f),
    };

    var SmoothStaticAsset = new StaticMeshAsset(
        "project://meshes/smooth-tri",
        "SmoothTri",
        "Custom",
        "Y-up",
        SmoothPositions,
        SmoothIndices,
        Normals: AuthoredSmoothNormals);
    var FlatStaticAsset = new StaticMeshAsset(
        "project://meshes/flat-tri",
        "FlatTri",
        "Custom",
        "Y-up",
        SmoothPositions,
        SmoothIndices);
    File.WriteAllText(Path.Combine(MeshesDir.FullName, "SmoothTri.sstaticmesh"), SmoothStaticAsset.Serialize());
    File.WriteAllText(Path.Combine(MeshesDir.FullName, "FlatTri.sstaticmesh"), FlatStaticAsset.Serialize());

    var TwoBones = new SkeletonBone[]
    {
        new("root", "Root", null, BoneTransform.Identity),
        new("arm", "Arm", "root", new BoneTransform(new Vector3(0.0f, 1.0f, 0.0f), Quaternion.Identity, Vector3.One)),
    };
    var LimbSkeleton = new SkeletonAsset("project://skeletons/limb", "Limb", TwoBones);
    File.WriteAllText(Path.Combine(SkeletonsDir.FullName, "Limb.sskeleton"), LimbSkeleton.Serialize());

    var LimbPositions = new AssetVector3[]
    {
        new(-0.5f, 0.0f, 0.0f),
        new(0.5f, 0.0f, 0.0f),
        new(0.0f, 0.8f, 0.0f),
        new(-0.25f, 1.0f, 0.0f),
        new(0.25f, 1.0f, 0.0f),
        new(0.0f, 1.8f, 0.0f),
    };
    var LimbIndices = new int[]
    {
        0, 1, 2,
        3, 4, 5,
    };
    var LimbInfluences = new BoneInfluences[]
    {
        BoneInfluences.Four(0, 0, 0, 0, 1.0f, 0.0f, 0.0f, 0.0f),
        BoneInfluences.Four(0, 0, 0, 0, 1.0f, 0.0f, 0.0f, 0.0f),
        BoneInfluences.Four(0, 0, 0, 0, 1.0f, 0.0f, 0.0f, 0.0f),
        BoneInfluences.Four(1, 0, 0, 0, 1.0f, 0.0f, 0.0f, 0.0f),
        BoneInfluences.Four(1, 0, 0, 0, 1.0f, 0.0f, 0.0f, 0.0f),
        BoneInfluences.Four(1, 0, 0, 0, 1.0f, 0.0f, 0.0f, 0.0f),
    };
    var LimbNormals = new AssetVector3[]
    {
        new(-0.6f, 0.0f, 0.8f),
        new(0.6f, 0.0f, 0.8f),
        new(0.0f, 0.6f, 0.8f),
        new(-0.6f, 0.0f, 0.8f),
        new(0.6f, 0.0f, 0.8f),
        new(0.0f, 0.6f, 0.8f),
    };
    var SmoothLimbAsset = new SkeletalMeshAsset(
        "project://meshes/limb-smooth",
        "LimbSmooth",
        "project://skeletons/limb",
        TwoBones,
        LimbPositions,
        LimbIndices,
        LimbInfluences,
        Normals: LimbNormals);
    var FlatLimbAsset = new SkeletalMeshAsset(
        "project://meshes/limb-flat",
        "LimbFlat",
        "project://skeletons/limb",
        TwoBones,
        LimbPositions,
        LimbIndices,
        LimbInfluences);
    File.WriteAllText(Path.Combine(MeshesDir.FullName, "LimbSmooth.sskeletalmesh"), SmoothLimbAsset.Serialize());
    File.WriteAllText(Path.Combine(MeshesDir.FullName, "LimbFlat.sskeletalmesh"), FlatLimbAsset.Serialize());

    var SwingRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI * 0.45f);
    var LimbSwingClip = new SkeletalAnimationAsset(
        "project://animations/limb-swing",
        "LimbSwing",
        1.0,
        30.0f,
        TwoBones,
        [
            new BoneTrack(
                "arm-track",
                "arm",
                [
                    new BoneKeyframe(0.0, new BoneTransform(new Vector3(0.0f, 1.0f, 0.0f), Quaternion.Identity, Vector3.One)),
                    new BoneKeyframe(1.0, new BoneTransform(new Vector3(0.0f, 1.0f, 0.0f), SwingRotation, Vector3.One)),
                ]),
        ],
        "project://skeletons/limb");
    File.WriteAllText(Path.Combine(AnimationsDir.FullName, "LimbSwing.sskeletalanimation"), LimbSwingClip.Serialize());

    File.WriteAllText(Path.Combine(AssetsDir.FullName, "assets.json"), """
        {
          "schemaVersion": 2,
          "assets": [
            {"id":"textures/checker","type":"Texture","name":"Checker","path":"Textures/Checker.stexture","importer":"SharpEngine.TextureJson"},
            {"id":"materials/pbr","type":"Material","name":"Pbr","path":"Materials/Pbr.smaterial","importer":"SharpEngine.MaterialJson"},
            {"id":"materials/glass","type":"Material","name":"Glass","path":"Materials/Glass.smaterial","importer":"SharpEngine.MaterialJson"},
            {"id":"meshes/smooth-tri","type":"StaticMesh","name":"SmoothTri","path":"Meshes/SmoothTri.sstaticmesh","importer":"SharpEngine.StaticMeshJson"},
            {"id":"meshes/flat-tri","type":"StaticMesh","name":"FlatTri","path":"Meshes/FlatTri.sstaticmesh","importer":"SharpEngine.StaticMeshJson"},
            {"id":"skeletons/limb","type":"Skeleton","name":"Limb","path":"Skeletons/Limb.sskeleton","importer":"SharpEngine.SkeletonJson"},
            {"id":"meshes/limb-smooth","type":"SkeletalMesh","name":"LimbSmooth","path":"Meshes/LimbSmooth.sskeletalmesh","importer":"SharpEngine.SkeletalMeshJson"},
            {"id":"meshes/limb-flat","type":"SkeletalMesh","name":"LimbFlat","path":"Meshes/LimbFlat.sskeletalmesh","importer":"SharpEngine.SkeletalMeshJson"},
            {"id":"animations/limb-swing","type":"SkeletalAnimation","name":"LimbSwing","path":"Animations/LimbSwing.sskeletalanimation","importer":"SharpEngine.SkeletalAnimationJson"}
          ]
        }
        """);
    var SkinningRegistry = AssetRegistry.LoadFromManifests(Path.Combine(Root, "engine.json"), ProjectManifest);

    var SmoothScene = new SceneData
    {
        WorldId = "smooth-normal-validation",
        Name = "Smooth Normal Validation",
    };
    var CamEntity = SmoothScene.CreateEntity(World.Registry, "Cam");
    CamEntity.Components[0].State["Position"] = new System.Text.Json.Nodes.JsonArray(0.0f, 0.8f, 4.0f);
    _ = SmoothScene.AddComponent(World.Registry, CamEntity.EntityId, "engine.camera");
    SmoothScene.ActiveCameraId = CamEntity.EntityId;

    var DirLightEntity = SmoothScene.CreateEntity(World.Registry, "Sun");
    DirLightEntity.Components[0].State["Rotation"] = new System.Text.Json.Nodes.JsonArray(-10.0f, -45.0f, 0.0f);
    var DirLightComp = SmoothScene.AddComponent(World.Registry, DirLightEntity.EntityId, "engine.directional-light").Last();
    DirLightComp.State["Intensity"] = 1.5f;

    var SmoothStaticEntity = SmoothScene.CreateEntity(World.Registry, "SmoothStatic");
    var SmoothStaticComp = SmoothScene.AddComponent(World.Registry, SmoothStaticEntity.EntityId, "engine.static-mesh").Last();
    SmoothStaticComp.State["Mesh"] = "project://meshes/smooth-tri";

    var FlatStaticEntity = SmoothScene.CreateEntity(World.Registry, "FlatStatic");
    FlatStaticEntity.Components[0].State["Position"] = new System.Text.Json.Nodes.JsonArray(3.0f, 0.0f, 0.0f);
    var FlatStaticComp = SmoothScene.AddComponent(World.Registry, FlatStaticEntity.EntityId, "engine.static-mesh").Last();
    FlatStaticComp.State["Mesh"] = "project://meshes/flat-tri";

    var SmoothLimbEntity = SmoothScene.CreateEntity(World.Registry, "SmoothLimb");
    SmoothLimbEntity.Components[0].State["Position"] = new System.Text.Json.Nodes.JsonArray(-2.5f, 0.0f, 0.0f);
    var SmoothLimbComp = SmoothScene.AddComponent(World.Registry, SmoothLimbEntity.EntityId, "engine.skeletal-mesh").Last();
    SmoothLimbComp.State["Mesh"] = "project://meshes/limb-smooth";
    SmoothLimbComp.State["Animation"] = "project://animations/limb-swing";
    SmoothLimbComp.State["AnimationTime"] = 0.0f;

    var FlatLimbEntity = SmoothScene.CreateEntity(World.Registry, "FlatLimb");
    FlatLimbEntity.Components[0].State["Position"] = new System.Text.Json.Nodes.JsonArray(-5.0f, 0.0f, 0.0f);
    var FlatLimbComp = SmoothScene.AddComponent(World.Registry, FlatLimbEntity.EntityId, "engine.skeletal-mesh").Last();
    FlatLimbComp.State["Mesh"] = "project://meshes/limb-flat";

    var SmoothWorld = new WorldDocument(SmoothScene, World.Registry);
    SceneRenderPreparation.Prepare(SmoothWorld, SkinningRegistry);
    var SmoothGpuFrame = GpuSceneBuilder.BuildFrame(SmoothWorld, Bounds, SkinningRegistry);

    var SmoothStaticInst = SmoothGpuFrame.Instances.Single(I => I.EntityId == SmoothStaticEntity.EntityId);
    var FlatStaticInst = SmoothGpuFrame.Instances.Single(I => I.EntityId == FlatStaticEntity.EntityId);
    var SmoothLimbInst = SmoothGpuFrame.Instances.Single(I => I.EntityId == SmoothLimbEntity.EntityId);
    var FlatLimbInst = SmoothGpuFrame.Instances.Single(I => I.EntityId == FlatLimbEntity.EntityId);

    Check(SmoothStaticInst.Mesh.Vertices.Count == 3 &&
        Vector3.Distance(SmoothStaticInst.Mesh.Vertices[0].Normal, Vector3.Normalize(new Vector3(-0.6f, 0.0f, 0.8f))) < 0.001f &&
        Vector3.Distance(SmoothStaticInst.Mesh.Vertices[1].Normal, Vector3.Normalize(new Vector3(0.6f, 0.0f, 0.8f))) < 0.001f &&
        Vector3.Distance(SmoothStaticInst.Mesh.Vertices[2].Normal, Vector3.Normalize(new Vector3(0.0f, 0.6f, 0.8f))) < 0.001f,
        "Static GpuMeshPayload must preserve authored smooth per-vertex normals");
    Check(SmoothStaticInst.Mesh.Vertices.All(V =>
        MathF.Abs(new Vector3(V.Tangent.X, V.Tangent.Y, V.Tangent.Z).Length() - 1.0f) < 0.001f &&
        MathF.Abs(Vector3.Dot(V.Normal, new Vector3(V.Tangent.X, V.Tangent.Y, V.Tangent.Z))) < 0.001f),
        "Smooth-normal GpuMeshPayload tangents must stay orthonormal to each corner normal");
    Check(FlatStaticInst.Mesh.Vertices.All(V =>
        Vector3.Distance(V.Normal, Vector3.UnitZ) < 0.001f),
        "Static mesh with null Normals must fall back to flat triangle face normals");
    Check(SmoothStaticInst.Mesh.ContentHash != FlatStaticInst.Mesh.ContentHash,
        "HashStatic must differentiate authored smooth normals from flat fallback");

    Check(SmoothLimbInst.Mesh.Vertices.Count == 6 &&
        Vector3.Distance(SmoothLimbInst.Mesh.Vertices[0].Normal, Vector3.Normalize(new Vector3(-0.6f, 0.0f, 0.8f))) < 0.001f &&
        Vector3.Distance(SmoothLimbInst.Mesh.Vertices[4].Normal, Vector3.Normalize(new Vector3(0.6f, 0.0f, 0.8f))) < 0.001f &&
        Vector3.Distance(SmoothLimbInst.Mesh.Vertices[5].Normal, Vector3.Normalize(new Vector3(0.0f, 0.6f, 0.8f))) < 0.001f,
        "Skeletal GpuMeshPayload must preserve authored smooth per-vertex normals");
    Check(SmoothLimbInst.Mesh.ContentHash != FlatLimbInst.Mesh.ContentHash,
        "HashSkeletal must differentiate authored smooth normals from flat fallback");

    // Verify CPU/Offscreen SceneRenderer smooth + skinned vertex normal shading parity
    var CpuFrameT0 = SceneRenderer.BuildFrame(SmoothWorld, Bounds, SkinningRegistry);
    Check(CpuFrameT0.Triangles.Length >= 3,
        "SceneRenderer must emit triangles for smooth-normal meshes");
    var FirstTriR0 = CpuFrameT0.Triangles[0].R;
    var FirstTriR1 = CpuFrameT0.Triangles[1].R;
    Check(MathF.Abs(FirstTriR0 - FirstTriR1) > 0.05f,
        "SceneRenderer must shade smooth-normal corners distinctly under directional lighting");

    var AnimatedSceneData = SmoothScene.Clone();
    var AnimLimbComp = AnimatedSceneData.Entities
        .Single(E => E.EntityId == SmoothLimbEntity.EntityId)
        .Components.Single(C => C.TypeId == "engine.skeletal-mesh");
    AnimLimbComp.State["LoopAnimation"] = false;
    AnimLimbComp.State["AnimationTime"] = 0.5f;
    var AnimatedWorld = new WorldDocument(AnimatedSceneData, World.Registry);
    SceneRenderPreparation.Prepare(AnimatedWorld, SkinningRegistry);
    var CpuFrameT1 = SceneRenderer.BuildFrame(AnimatedWorld, Bounds, SkinningRegistry);
    var ShadingChangedOnRotate = false;
    var SharedCount = Math.Min(CpuFrameT0.Triangles.Length, CpuFrameT1.Triangles.Length);
    for (var VertexIdx = 0; VertexIdx < SharedCount; VertexIdx++)
    {
        if (MathF.Abs(CpuFrameT0.Triangles[VertexIdx].R - CpuFrameT1.Triangles[VertexIdx].R) > 0.02f)
        {
            ShadingChangedOnRotate = true;
            break;
        }
    }
    Check(ShadingChangedOnRotate,
        "SceneRenderer must transform smooth skeletal normals with active skin matrices");

    // Verify dynamic skinned shadow frustum expansion on animated pose
    var ShadowLightDir = Vector3.Normalize(new Vector3(0.25f, -1.0f, -0.35f));
    var BindLimbInstance = new GpuSceneInstance(
        "bind-limb",
        "bind-limb-comp",
        SmoothLimbInst.Mesh,
        Matrix4x4.Identity,
        Vector4.One,
        [Matrix4x4.Identity, Matrix4x4.Identity],
        Selected: false,
        CastShadow: true);
    var FarLimbOffset = new Vector3(24.0f, 3.0f, -14.0f);
    var AnimatedLimbInstance = new GpuSceneInstance(
        "anim-limb",
        "anim-limb-comp",
        SmoothLimbInst.Mesh,
        Matrix4x4.Identity,
        Vector4.One,
        [Matrix4x4.Identity, Matrix4x4.CreateTranslation(FarLimbOffset)],
        Selected: false,
        CastShadow: true);

    var BindShadowMatrix = GpuSceneBuilder.ComputeDirectionalShadowMatrix(ShadowLightDir, [BindLimbInstance]);
    var AnimatedShadowMatrix = GpuSceneBuilder.ComputeDirectionalShadowMatrix(ShadowLightDir, [AnimatedLimbInstance]);
    Check(AnimatedShadowMatrix != BindShadowMatrix,
        "ComputeDirectionalShadowMatrix must update when active SkinMatrices move limbs");

    var AnimatedTipWorld = new Vector3(0.0f, 1.8f, 0.0f) + FarLimbOffset;
    var BindTipClip = Vector4.Transform(new Vector4(AnimatedTipWorld, 1.0f), BindShadowMatrix);
    var BindTipNdc = new Vector3(BindTipClip.X, BindTipClip.Y, BindTipClip.Z) / BindTipClip.W;
    var BindClippedOut = MathF.Abs(BindTipNdc.X) > 1.0f || MathF.Abs(BindTipNdc.Y) > 1.0f ||
        BindTipNdc.Z < 0.0f || BindTipNdc.Z > 1.0f;
    Check(BindClippedOut,
        "Static bind-pose shadow frustum should not cover an animated limb displaced by 24m");

    var AnimTipClip = Vector4.Transform(new Vector4(AnimatedTipWorld, 1.0f), AnimatedShadowMatrix);
    var AnimTipNdc = new Vector3(AnimTipClip.X, AnimTipClip.Y, AnimTipClip.Z) / AnimTipClip.W;
    Check(float.IsFinite(AnimTipNdc.X) && float.IsFinite(AnimTipNdc.Y) && float.IsFinite(AnimTipNdc.Z) &&
        AnimTipNdc.X >= -1.0f && AnimTipNdc.X <= 1.0f &&
        AnimTipNdc.Y >= -1.0f && AnimTipNdc.Y <= 1.0f &&
        AnimTipNdc.Z >= 0.0f && AnimTipNdc.Z <= 1.0f,
        "Dynamic skinned shadow frustum must keep displaced animated limbs strictly inside shadow NDC");

    // Verify bone-count bounds clamping when SkinMatrices has fewer entries than referenced bone indices
    var ClampedShift = new Vector3(12.0f, 0.0f, 0.0f);
    var TruncatedBoneInstance = new GpuSceneInstance(
        "truncated-bones",
        "truncated-bones-comp",
        SmoothLimbInst.Mesh,
        Matrix4x4.Identity,
        Vector4.One,
        [Matrix4x4.CreateTranslation(ClampedShift)],
        Selected: false,
        CastShadow: true);
    var ClampedShadowMatrix = GpuSceneBuilder.ComputeDirectionalShadowMatrix(ShadowLightDir, [TruncatedBoneInstance]);
    var ClampedTipClip = Vector4.Transform(new Vector4(new Vector3(0.0f, 1.8f, 0.0f) + ClampedShift, 1.0f), ClampedShadowMatrix);
    var ClampedTipNdc = new Vector3(ClampedTipClip.X, ClampedTipClip.Y, ClampedTipClip.Z) / ClampedTipClip.W;
    Check(ClampedShadowMatrix != Matrix4x4.Identity &&
        float.IsFinite(ClampedTipNdc.X) && ClampedTipNdc.X >= -1.0f && ClampedTipNdc.X <= 1.0f &&
        float.IsFinite(ClampedTipNdc.Y) && ClampedTipNdc.Y >= -1.0f && ClampedTipNdc.Y <= 1.0f &&
        float.IsFinite(ClampedTipNdc.Z) && ClampedTipNdc.Z >= 0.0f && ClampedTipNdc.Z <= 1.0f,
        "ComputeDirectionalShadowMatrix must safely clamp out-of-range bone indices to SkinMatrices.Count - 1");

    // Verify Vulkan and OpenGL skinned shaders include explicit weight guards and bone-count clamping
    var ShaderRoot = Path.Combine(Root, "Source", "Engine", "RenderCore", "Shaders");
    var VkSceneSkinned = File.ReadAllText(Path.Combine(ShaderRoot, "SceneSkinned.vert.glsl"));
    var VkShadowSkinned = File.ReadAllText(Path.Combine(ShaderRoot, "ShadowSkinned.vert.glsl"));
    var GlSceneSkinned = File.ReadAllText(Path.Combine(ShaderRoot, "OpenGL", "SceneSkinned.vert.glsl"));
    var GlShadowSkinned = File.ReadAllText(Path.Combine(ShaderRoot, "OpenGL", "ShadowSkinned.vert.glsl"));
    Check(VkSceneSkinned.Contains("if (Weights.x > 0.0)", StringComparison.Ordinal) &&
        VkSceneSkinned.Contains("min(Indices.x, MaxIndex)", StringComparison.Ordinal) &&
        VkShadowSkinned.Contains("if (Weights.x > 0.0)", StringComparison.Ordinal) &&
        VkShadowSkinned.Contains("min(Indices.x, MaxIndex)", StringComparison.Ordinal),
        "Vulkan skinned shaders must guard bone lookups by Weights > 0 and clamp indices to BoneCount - 1");
    Check(GlSceneSkinned.Contains("uniform int BoneCount;", StringComparison.Ordinal) &&
        GlSceneSkinned.Contains("if (Weights.x > 0.0)", StringComparison.Ordinal) &&
        GlSceneSkinned.Contains("255u", StringComparison.Ordinal) &&
        GlShadowSkinned.Contains("uniform int BoneCount;", StringComparison.Ordinal) &&
        GlShadowSkinned.Contains("if (Weights.x > 0.0)", StringComparison.Ordinal) &&
        GlShadowSkinned.Contains("255u", StringComparison.Ordinal),
        "OpenGL skinned shaders must declare BoneCount, guard Weights > 0, and clamp indices < 256u");
}
finally
{
    TempDir.Delete(true);
}

Console.WriteLine($"[GpuSceneValidation] PASS: {Assertions} assertions; " +
    $"instances={Frame.Instances.Count}; sections={Skeletal.Mesh.Sections.Count}; " +
    $"vertices={Skeletal.Mesh.Vertices.Count}; cacheBytes={SecondSnapshot.ResidentBytes}");

sealed class WorldGpuPreviewContent(WorldDocument World, AssetRegistry Assets) : IViewport3DContent
{
    public string ContentId
    {
        get
        {
            return "world-gpu:" + World.Data.WorldId;
        }
    }

    public ViewportFrame Render(ViewportRenderContext Context)
    {
        return new ViewportFrame(Context.Bounds, [], []);
    }

    public bool TryRenderGpu(ViewportRenderContext Context, out ViewportGpuContribution Contribution)
    {
        var Frame = GpuSceneBuilder.BuildPreviewFrame(World, Context.Bounds, Context.Camera, Assets);
        var Lights = Frame.Lights.Select(Light =>
            new ViewportGpuLight(Light.Direction, Light.Radiance)).ToArray();
        var Draws = Frame.Instances.Select(Instance =>
            new ViewportGpuDraw(ViewportGpuMesh.FromPayload(Instance.Mesh),
                Instance.Model, Instance.Color, Instance.SkinMatrices, Instance.Selected,
                CastShadow: Instance.CastShadow, BlendMode: Instance.BlendMode, Unlit: Instance.Unlit,
                EmissiveColor: Instance.EmissiveColor, EmissiveIntensity: Instance.EmissiveIntensity)).ToArray();
        Contribution = new ViewportGpuContribution(Frame.SkyRadiance, Lights, Draws,
            new ViewportFrame(Context.Bounds, [], []), Environment: Frame.Environment,
            PostProcess: Frame.PostProcess);
        return true;
    }
}

sealed class MultiViewportGpuHost : IViewport3DHost
{
    internal ViewportGpuScene? LastScene
    {
        get;
        private set;
    }

    internal ViewportFrame? LastFrame
    {
        get;
        private set;
    }

    public bool SupportsGpuScene
    {
        get
        {
            return true;
        }
    }

    public bool TryGetElementRect(string ElementId, out UiRect Bounds)
    {
        Bounds = new UiRect(0, 0, 640, 480);
        return true;
    }

    public bool TrySubmitViewportGpuScene(string Kind, ViewportGpuScene Scene)
    {
        LastScene = Scene;
        return true;
    }

    public void SubmitViewportFrame(string Kind, ViewportFrame Frame)
    {
        LastFrame = Frame;
    }
}
