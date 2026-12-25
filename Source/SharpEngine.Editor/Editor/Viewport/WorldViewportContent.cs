using SharpEngine.Assets;
using SharpEngine.Rendering;
using SharpEngine.UI;
using SharpEngine.World;

namespace SharpEngine.Editor;

/// <summary>Adapts a World to generic 3D content. It observes the supplied camera and never edits World cameras.</summary>
public sealed class WorldViewportContent : IViewport3DContent
{
    public WorldViewportContent(WorldDocument World, AssetRegistry? Assets = null)
    {
        this.World = World;
        this.Assets = Assets;
    }

    public WorldDocument World
    {
        get;
    }
    public AssetRegistry? Assets
    {
        get;
    }
    public string ContentId
    {
        get
        {
            return "world:" + World.Data.WorldId;
        }
    }
    public string? SelectedEntityId
    {
        get;
        set;
    }
    public Func<ViewportRenderContext, ViewportFrame, ViewportFrame>? Overlay
    {
        get;
        set;
    }

    public ViewportFrame Render(ViewportRenderContext Context)
    {
        var Frame = WorldViewportRenderer.BuildPreviewFrame(World, Context.Bounds, Context.Camera, Assets);
        return Overlay is null ? Frame : Overlay(Context, Frame);
    }

    public bool TryRenderGpu(ViewportRenderContext Context, out ViewportGpuContribution Contribution)
    {
        if (Assets is null)
        {
            Contribution = default;
            return false;
        }
        var GpuFrame = GpuSceneBuilder.BuildPreviewFrame(World, Context.Bounds, Context.Camera,
            Assets, SelectedEntityId);
        ViewportFrame OverlayFrame = WorldViewportRenderer.BuildPreviewOverlayFrame(World,
            Context.Bounds, Context.Camera, Assets: Assets) with
        {
            Diagnostics = GpuFrame.Diagnostics,
        };
        if (Overlay is not null)
        {
            OverlayFrame = Overlay(Context, OverlayFrame);
        }
        if (OverlayFrame.Triangles.Length != 0)
        {
            Contribution = default;
            return false;
        }
        var Lights = new ViewportGpuLight[GpuFrame.Lights.Count];
        for (var Index = 0; Index < GpuFrame.Lights.Count; Index++)
        {
            var Light = GpuFrame.Lights[Index];
            Lights[Index] = new ViewportGpuLight(
                Light.Direction,
                Light.Radiance,
                Light.CastShadows,
                Light.ShadowBias,
                Light.ShadowNormalBias);
        }
        var Draws = new ViewportGpuDraw[GpuFrame.Instances.Count];
        for (var Index = 0; Index < GpuFrame.Instances.Count; Index++)
        {
            var Instance = GpuFrame.Instances[Index];
            Draws[Index] = new ViewportGpuDraw(
                ViewportGpuMesh.FromPayload(Instance.Mesh),
                Instance.Model,
                Instance.Color,
                Instance.SkinMatrices,
                Instance.Selected,
                Instance.Metallic,
                Instance.Roughness,
                Instance.NormalScale,
                Instance.AlbedoTexture,
                Instance.NormalTexture,
                Instance.MetallicRoughnessTexture,
                Instance.CastShadow,
                Instance.BlendMode,
                Instance.Unlit,
                Instance.EmissiveColor,
                Instance.EmissiveIntensity);
        }
        Contribution = new ViewportGpuContribution(
            GpuFrame.SkyRadiance,
            Lights,
            Draws,
            OverlayFrame,
            GpuFrame.PointLights,
            GpuFrame.SpotLights,
            GpuFrame.ShadowViewProjection,
            GpuFrame.ShadowEnabled,
            GpuFrame.ShadowMapSize,
            GpuFrame.ShadowNormalBias,
            GpuFrame.Environment,
            GpuFrame.PostProcess);
        return true;
    }
}
