using System.Numerics;
using SharpEngine.Assets;
using SharpEngine.Rendering;
using SharpEngine.UI;

namespace SharpEngine.Editor;

/// <summary>Small material-specific content layer composed with the ordinary 3D viewport.</summary>
internal sealed class MaterialPreviewContent : IViewport3DContent
{
    private static readonly Vector3 LightDirection = Vector3.Normalize(
        new Vector3(0.35f, 0.8f, 0.45f));
    private readonly StaticMeshAsset Mesh;
    private readonly Func<MaterialAssetDescription> ReadMaterial;
    private readonly ViewportGpuMesh GpuMesh;

    public MaterialPreviewContent(string ContentId, StaticMeshAsset Mesh,
        Func<MaterialAssetDescription> ReadMaterial)
    {
        this.ContentId = ContentId;
        this.Mesh = Mesh;
        this.ReadMaterial = ReadMaterial;
        var Positions = Mesh.Positions.Select(Position =>
            new Vector3(Position.X, Position.Y, Position.Z)).ToArray();
        GpuMesh = ViewportGpuMesh.CreateStatic("material-preview:" + ContentId,
            Positions, Mesh.Indices);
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
        return MaterialPreviewRenderer.BuildMeshFrame(Mesh.Positions, Mesh.Indices,
            Context.Bounds, Color, Context.Camera);
    }

    public bool TryRenderGpu(ViewportRenderContext Context, out ViewportGpuContribution Contribution)
    {
        var Material = ReadMaterial();
        var Color = new Vector4(Material.BaseColor.R, Material.BaseColor.G,
            Material.BaseColor.B, Material.BaseColor.A);
        var Lights = new[]
        {
            new ViewportGpuLight(-LightDirection, new Vector3(0.78f)),
        };
        var Draws = new[]
        {
            new ViewportGpuDraw(GpuMesh, Matrix4x4.Identity, Color),
        };
        Contribution = new ViewportGpuContribution(new Vector3(0.22f), Lights, Draws,
            new ViewportFrame(Context.Bounds, [], []));
        return true;
    }
}
