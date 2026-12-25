using System.Numerics;
using SharpEngine.Rendering;
using SharpEngine.World;

namespace SharpEngine.UI;

public readonly record struct ViewportRenderContext(UiRect Bounds, Camera3D Camera);

public readonly record struct ViewportGpuContribution(
    Vector3 SkyRadiance,
    IReadOnlyList<ViewportGpuLight> Lights,
    IReadOnlyList<ViewportGpuDraw> Draws,
    ViewportFrame Overlay,
    IReadOnlyList<GpuPointLight>? PointLights = null,
    IReadOnlyList<GpuSpotLight>? SpotLights = null,
    Matrix4x4 ShadowViewProjection = default,
    bool ShadowEnabled = false,
    uint ShadowMapSize = 2048u,
    float ShadowNormalBias = 0.02f,
    GpuEnvironmentSettings Environment = default,
    GpuPostProcessSettings? PostProcess = null);

public interface IViewport3DContent
{
    string ContentId
    {
        get;
    }

    ViewportFrame Render(ViewportRenderContext Context);

    bool TryRenderGpu(ViewportRenderContext Context, out ViewportGpuContribution Contribution)
    {
        Contribution = default;
        return false;
    }
}

public interface IViewport3DHost
{
    bool TryGetElementRect(string ElementId, out UiRect Bounds);
    void SubmitViewportFrame(string Kind, ViewportFrame Frame);

    bool SupportsGpuScene
    {
        get
        {
            return false;
        }
    }

    bool TrySubmitViewportGpuScene(string Kind, ViewportGpuScene Scene)
    {
        return false;
    }
}
