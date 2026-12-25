using System.Numerics;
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

Check(NativeGpuSceneAbi.MinimumApiVersion == 24, "GPU scene ABI requires NativeEngineApiTable v24");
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
Check(NativeGpuSceneAbi.DrawSize == 208, "GpuSceneDraw ABI must be 208 bytes");
Check(NativeGpuSceneAbi.FrameSize == 248 && NativeGpuSceneAbi.FrameShadowNormalBiasOffset == 240,
    "GpuSceneFrame ABI must be 248 bytes with ShadowNormalBias at offset 240");
Check(GpuSceneBuilder.PayloadVersion == 4, "GPU mesh payload cache version must be 4");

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
        MathF.Abs(LoadedMaterial.Metallic - 0.25f) < 0.0001f,
        "Material v2 schema must load PBR texture maps and normalScale cleanly");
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
                Instance.Model, Instance.Color, Instance.SkinMatrices, Instance.Selected)).ToArray();
        Contribution = new ViewportGpuContribution(Frame.SkyRadiance, Lights, Draws,
            new ViewportFrame(Context.Bounds, [], []));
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
