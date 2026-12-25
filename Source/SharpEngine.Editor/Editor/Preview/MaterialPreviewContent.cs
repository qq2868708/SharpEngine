using System.Numerics;
using SharpEngine.Assets;
using SharpEngine.Rendering;
using SharpEngine.UI;
using SharpEngine.World;

namespace SharpEngine.Editor;

/// <summary>Small material-specific content layer composed with the ordinary 3D viewport.</summary>
internal sealed class MaterialPreviewContent : IViewport3DContent
{
    private static readonly Vector3 LightDirection = Vector3.Normalize(
        new Vector3(0.35f, 0.8f, 0.45f));
    private readonly StaticMeshAsset Mesh;
    private readonly AssetRegistry? Assets;
    private readonly Func<MaterialAssetDescription> ReadMaterial;
    private readonly ViewportGpuMesh GpuMesh;

    public MaterialPreviewContent(string ContentId, StaticMeshAsset Mesh,
        Func<MaterialAssetDescription> ReadMaterial, AssetRegistry? Assets = null)
    {
        this.ContentId = ContentId;
        this.Mesh = Mesh;
        this.Assets = Assets;
        this.ReadMaterial = ReadMaterial;
        var Positions = Mesh.Positions.Select(Position =>
            new Vector3(Position.X, Position.Y, Position.Z)).ToArray();
        Vector2[]? Uvs = Mesh.Uvs?.Select(Uv => new Vector2(Uv.U, Uv.V)).ToArray();
        GpuMesh = ViewportGpuMesh.CreateStatic("material-preview:" + ContentId,
            Positions, Mesh.Indices, Uvs);
    }

    public string ContentId
    {
        get;
    }

    public ViewportFrame Render(ViewportRenderContext Context)
    {
        var Material = ReadMaterial();
        var Color = new Vector4(Material.BaseColor.R, Material.BaseColor.G,
            Material.BaseColor.B, Material.BaseColor.A);
        var AlbedoTexture = TryDecodeAlbedo(Material.AlbedoMap);
        return MaterialPreviewRenderer.BuildMeshFrame(Mesh.Positions, Mesh.Indices,
            Context.Bounds, Color, Context.Camera, Material.Metallic, Material.Roughness,
            Mesh.Uvs, AlbedoTexture);
    }

    public bool TryRenderGpu(ViewportRenderContext Context, out ViewportGpuContribution Contribution)
    {
        var Material = ReadMaterial();
        var Color = new Vector4(Material.BaseColor.R, Material.BaseColor.G,
            Material.BaseColor.B, Material.BaseColor.A);
        var Diagnostics = new List<string>();
        var AlbedoTexture = TryResolveGpuTexture(Material.AlbedoMap, "albedoMap", Diagnostics);
        var NormalTexture = TryResolveGpuTexture(Material.NormalMap, "normalMap", Diagnostics);
        var MetallicRoughnessTexture = TryResolveGpuTexture(Material.MetallicRoughnessMap,
            "metallicRoughnessMap", Diagnostics);
        var Lights = new[]
        {
            new ViewportGpuLight(-LightDirection, new Vector3(0.78f)),
        };
        var Draws = new[]
        {
            new ViewportGpuDraw(
                GpuMesh,
                Matrix4x4.Identity,
                Color,
                SkinMatrices: null,
                Selected: false,
                Metallic: Material.Metallic,
                Roughness: Material.Roughness,
                NormalScale: Material.NormalScale,
                AlbedoTexture: AlbedoTexture,
                NormalTexture: NormalTexture,
                MetallicRoughnessTexture: MetallicRoughnessTexture,
                CastShadow: false,
                BlendMode: Material.BlendMode),
        };
        var Overlay = new ViewportFrame(Context.Bounds, [], [])
        {
            Diagnostics = Diagnostics.AsReadOnly(),
        };
        Contribution = new ViewportGpuContribution(
            new Vector3(0.22f),
            Lights,
            Draws,
            Overlay,
            Environment: GpuEnvironmentSettings.Default);
        return true;
    }

    private GpuTexturePayload? TryResolveGpuTexture(string? AssetId, string SlotName, List<string> Diagnostics)
    {
        if (Assets is null || string.IsNullOrWhiteSpace(AssetId))
        {
            return null;
        }
        try
        {
            return GpuSceneBuilder.ResolveTexture(Assets, AssetId);
        }
        catch (Exception Exception) when (Exception is IOException or
            InvalidDataException or KeyNotFoundException or ArgumentException or
            InvalidOperationException or System.Text.Json.JsonException or
            UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Diagnostics.Add($"{SlotName}: {Exception.Message}");
            return null;
        }
    }

    private DecodedTextureAsset? TryDecodeAlbedo(string? AssetId)
    {
        if (Assets is null || string.IsNullOrWhiteSpace(AssetId))
        {
            return null;
        }
        try
        {
            return AssetContent.LoadDecodedTexture(Assets, AssetId);
        }
        catch (Exception Exception) when (Exception is IOException or
            InvalidDataException or KeyNotFoundException or ArgumentException or
            InvalidOperationException or System.Text.Json.JsonException or
            UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return null;
        }
    }
}
