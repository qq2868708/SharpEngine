using System.Numerics;
using SharpEngine.Rendering;

namespace SharpEngine.UI;

public readonly record struct ViewportRenderContext(UiRect Bounds, Camera3D Camera);

public readonly record struct ViewportGpuContribution(
    Vector3 SkyRadiance,
    IReadOnlyList<ViewportGpuLight> Lights,
    IReadOnlyList<ViewportGpuDraw> Draws,
    ViewportFrame Overlay);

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
