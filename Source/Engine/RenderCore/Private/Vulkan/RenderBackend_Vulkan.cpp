#include "RenderBackend_Vulkan.h"
#include "GpuSceneRenderer_Vulkan.h"
#include "NativeVulkanSurface.h"
#include "../../../Logging/EngineLog.h"
#include "../RenderCapture.h"
#ifndef SHARPENGINE_GAME
#include "../../../UI/RmlUiRenderAdapter.h"
#endif
#include <algorithm>
#include <cmath>
#include <string>
#include <vector>

namespace
{
    unsigned char ToByte(float Value)
    {
        const float Clamped = (std::max)(0.0f, (std::min)(1.0f, Value));
        return static_cast<unsigned char>(std::lround(Clamped * 255.0f));
    }

    NativeUiVertex MakeVertex(const RenderVertex& Source, float X, float Y)
    {
        const unsigned char Alpha = ToByte(Source.A);
        const float AlphaScale = static_cast<float>(Alpha) / 255.0f;
        NativeUiVertex Vertex{};
        Vertex.X = X;
        Vertex.Y = Y;
        Vertex.U = Source.Z;
        Vertex.V = 0.0f;
        Vertex.R = static_cast<uint8_t>(std::lround(ToByte(Source.R) * AlphaScale));
        Vertex.G = static_cast<uint8_t>(std::lround(ToByte(Source.G) * AlphaScale));
        Vertex.B = static_cast<uint8_t>(std::lround(ToByte(Source.B) * AlphaScale));
        Vertex.A = Alpha;
        return Vertex;
    }

    void AppendSceneGeometry(const RenderDrawList& List,
        std::vector<NativeUiVertex>& Vertices, std::vector<int32_t>& Indices)
    {
        if (!List.Vertices || List.VertexCount < 3)
        {
            return;
        }
        const int32_t Base = static_cast<int32_t>(Vertices.size());
        Vertices.reserve(Vertices.size() + List.VertexCount);
        for (uint32_t Index = 0; Index < List.VertexCount; ++Index)
        {
            const auto& Source = List.Vertices[Index];
            Vertices.push_back(MakeVertex(Source, Source.X, Source.Y));
        }
        Indices.reserve(Indices.size() + (List.VertexCount / 3u) * 3u);
        for (uint32_t Index = 0; Index + 2u < List.VertexCount; Index += 3u)
        {
            Indices.push_back(Base + static_cast<int32_t>(Index));
            Indices.push_back(Base + static_cast<int32_t>(Index + 1u));
            Indices.push_back(Base + static_cast<int32_t>(Index + 2u));
        }
    }

    void AppendLineGeometry(const RenderDrawList& List,
        std::vector<NativeUiVertex>& Vertices, std::vector<int32_t>& Indices)
    {
        if (!List.Vertices || List.VertexCount < 2)
        {
            return;
        }
        constexpr float LineWidth = 1.5f;
        for (uint32_t Index = 0; Index + 1u < List.VertexCount; Index += 2u)
        {
            const auto& Start = List.Vertices[Index];
            const auto& End = List.Vertices[Index + 1u];
            const float Dx = End.X - Start.X;
            const float Dy = End.Y - Start.Y;
            const float Length = std::sqrt(Dx * Dx + Dy * Dy);
            if (Length < 0.001f)
            {
                continue;
            }
            const float Nx = -Dy / Length * LineWidth * 0.5f;
            const float Ny = Dx / Length * LineWidth * 0.5f;
            const int32_t Base = static_cast<int32_t>(Vertices.size());
            Vertices.push_back(MakeVertex(Start, Start.X + Nx, Start.Y + Ny));
            Vertices.push_back(MakeVertex(Start, Start.X - Nx, Start.Y - Ny));
            Vertices.push_back(MakeVertex(End, End.X - Nx, End.Y - Ny));
            Vertices.push_back(MakeVertex(End, End.X + Nx, End.Y + Ny));
            Indices.insert(Indices.end(),
            {
                Base, Base + 1, Base + 2, Base, Base + 2, Base + 3
            });
        }
    }

    VkRect2D ClampViewportScissor(const RenderFrame& Frame, VkExtent2D Extent)
    {
        const int32_t MaxW = static_cast<int32_t>(Extent.width);
        const int32_t MaxH = static_cast<int32_t>(Extent.height);
        const int32_t RawX = static_cast<int32_t>(Frame.ViewportX);
        const int32_t RawY = static_cast<int32_t>(Frame.ViewportY);
        const int32_t X0 = (std::clamp)(RawX, 0, MaxW);
        const int32_t Y0 = (std::clamp)(RawY, 0, MaxH);
        const int64_t RawX1 = static_cast<int64_t>(RawX) + static_cast<int64_t>(Frame.ViewportWidth);
        const int64_t RawY1 = static_cast<int64_t>(RawY) + static_cast<int64_t>(Frame.ViewportHeight);
        const int32_t X1 = static_cast<int32_t>(
            (std::clamp)(RawX1, static_cast<int64_t>(X0), static_cast<int64_t>(MaxW)));
        const int32_t Y1 = static_cast<int32_t>(
            (std::clamp)(RawY1, static_cast<int64_t>(Y0), static_cast<int64_t>(MaxH)));
        VkRect2D Scissor{};
        Scissor.offset = { X0, Y0 };
        Scissor.extent = { static_cast<uint32_t>(X1 - X0), static_cast<uint32_t>(Y1 - Y0) };
        return Scissor;
    }
}

struct RenderBackend_Vulkan::Surface
{
    NativeVulkanSurface VulkanSurface;
#ifndef SHARPENGINE_GAME
    RmlUiRenderAdapter UiAdapter;
#endif
    GpuSceneRenderer_Vulkan SceneRenderer;
    SharpVulkanDeviceContext DeviceContext{};
    bool Ready = false;
    bool Presented = false;
    bool GpuSceneRendered = false;

    Surface()
#ifndef SHARPENGINE_GAME
        : UiAdapter(&VulkanSurface)
#endif
    {
    }

    ~Surface()
    {
        if (Ready)
        {
            SceneRenderer.Shutdown();
            VulkanSurface.Shutdown();
        }
    }
};

RenderBackend_Vulkan::RenderBackend_Vulkan() = default;
RenderBackend_Vulkan::~RenderBackend_Vulkan() { Shutdown(); }

bool RenderBackend_Vulkan::Initialize(const RenderInitDesc* Desc)
{
    if (!Desc || !Desc->WindowHandle || !Desc->Width || !Desc->Height)
    {
        return false;
    }
#ifndef _DEBUG
    if (Desc->EnableValidation)
    {
        EngineLog::Error("RenderCore",
            "Vulkan validation is only available in Debug builds");
        return false;
    }
#endif
    State = std::make_unique<Surface>();
    const bool Ready = State->VulkanSurface.Initialize(
        Desc->WindowHandle, Desc->Width, Desc->Height,
        Desc->EnableVSync, Desc->EnableValidation);
    if (!Ready)
    {
        State.reset();
        return false;
    }
    if (State->VulkanSurface.GetDeviceContext(State->DeviceContext))
    {
        State->SceneRenderer.SetDeviceContext(&State->DeviceContext);
    }
    State->Ready = true;
    Stats.Width = Desc->Width;
    Stats.Height = Desc->Height;
    Stats.HasFramebuffer = true;
    Stats.VSyncEnabled = State->VulkanSurface.IsVSyncEnabled();
    Stats.ValidationEnabled = State->VulkanSurface.IsValidationEnabled();
    if (!Desc->EnableVSync && Stats.VSyncEnabled)
    {
        if (Desc->VSyncExplicit)
        {
            EngineLog::Error("RenderCore",
                "Vulkan cannot disable VSync: immediate/mailbox present is unavailable");
            State.reset();
            return false;
        }
        EngineLog::Warning("RenderCore",
            "Vulkan immediate/mailbox present is unavailable; continuing with FIFO VSync");
    }
    if (Desc->EnableValidation && !Stats.ValidationEnabled)
    {
        EngineLog::Error("RenderCore",
            "Vulkan validation layer is unavailable");
        State.reset();
        return false;
    }
    EngineLog::Info("RenderCore", std::string(
        "Graphics backend initialized: vulkan; vsync=") +
        (Stats.VSyncEnabled ? "on" : "off") + "; validation=" +
        (Stats.ValidationEnabled ? "on" : "off"));
    return State->VulkanSurface.IsSwapchainValid();
}

void RenderBackend_Vulkan::Shutdown() { State.reset(); }
bool RenderBackend_Vulkan::MakeCurrent() { return State && State->Ready; }
INativeUiRenderer* RenderBackend_Vulkan::GetNativeUiRenderer() { return State ? &State->VulkanSurface : nullptr; }
#ifndef SHARPENGINE_GAME
Rml::RenderInterface* RenderBackend_Vulkan::GetUiRenderer() { return State ? &State->UiAdapter : nullptr; }
#endif
uint32_t RenderBackend_Vulkan::GetUiDrawCalls() const { return State ? State->VulkanSurface.GetUiDrawCalls() : 0; }
bool RenderBackend_Vulkan::WasPresented() const { return State && State->Presented; }

void RenderBackend_Vulkan::RequestReadback()
{
    if (State && State->Ready)
    {
        State->VulkanSurface.RequestReadback();
    }
}

void RenderBackend_Vulkan::BeginFrame()
{
    if (!MakeCurrent())
    {
        return;
    }
    ++Stats.FramesBegun;
    State->Presented = false;
    State->GpuSceneRendered = false;
#ifndef SHARPENGINE_GAME
    State->UiAdapter.ResetState();
#endif
    State->VulkanSurface.BeginFrame();
    State->SceneRenderer.BeginFrame();
}

void RenderBackend_Vulkan::SubmitFrame(const RenderFrame* Frame)
{
    if (!State || !State->Ready || !Frame || Frame->ViewportWidth <= 0 || Frame->ViewportHeight <= 0)
    {
        return;
    }
    ++Stats.FramesSubmitted;
    Stats.TriangleVertices += Frame->Triangles.VertexCount;
    Stats.LineVertices += Frame->Lines.VertexCount;
    std::vector<NativeUiVertex> Vertices;
    std::vector<int32_t> Indices;
    const RenderVertex Background[] =
    {
        { 0, 0, 1, 0.055f, 0.065f, 0.08f, 1 },
        { Frame->ViewportWidth, 0, 1, 0.055f, 0.065f, 0.08f, 1 },
        { Frame->ViewportWidth, Frame->ViewportHeight, 1, 0.055f, 0.065f, 0.08f, 1 },
        { 0, 0, 1, 0.055f, 0.065f, 0.08f, 1 },
        { Frame->ViewportWidth, Frame->ViewportHeight, 1, 0.055f, 0.065f, 0.08f, 1 },
        { 0, Frame->ViewportHeight, 1, 0.055f, 0.065f, 0.08f, 1 }
    };
    const RenderDrawList BackgroundList
    {
        Background, 6
    };
    const bool GpuSceneRendered = State->GpuSceneRendered;
    State->GpuSceneRendered = false;
    if (!GpuSceneRendered || Frame->Triangles.VertexCount > 0)
    {
        AppendSceneGeometry(BackgroundList, Vertices, Indices);
    }
    AppendSceneGeometry(Frame->Triangles, Vertices, Indices);
    AppendLineGeometry(Frame->Lines, Vertices, Indices);
    if (Vertices.empty() || Indices.empty())
    {
        return;
    }
    auto& Surface = State->VulkanSurface;
    const NativeUiGeometryHandle Geometry = Surface.CompileGeometry(
        Vertices.data(), static_cast<uint32_t>(Vertices.size()),
        Indices.data(), static_cast<uint32_t>(Indices.size()));
    if (!Geometry)
    {
        return;
    }
    SharpVulkanFrameContext Context{};
    const bool HasContext = Surface.GetFrameContext(Context) && Context.CommandBuffer != VK_NULL_HANDLE;
    if (HasContext)
    {
        const VkRect2D SceneScissor = ClampViewportScissor(*Frame, Context.Extent);
        vkCmdSetViewport(Context.CommandBuffer, 0, 1, &Context.Viewport);
        vkCmdSetScissor(Context.CommandBuffer, 0, 1, &SceneScissor);
    }
    Surface.RenderGeometryWithDepth(Geometry, Frame->ViewportX, Frame->ViewportY);
    if (HasContext)
    {
        vkCmdSetViewport(Context.CommandBuffer, 0, 1, &Context.Viewport);
        vkCmdSetScissor(Context.CommandBuffer, 0, 1, &Context.Scissor);
    }
    Surface.ReleaseGeometry(Geometry);
}

bool RenderBackend_Vulkan::EnsureGpuMesh(const GpuMeshUpload* Upload)
{
    if (!State || !State->Ready || !MakeCurrent())
    {
        return false;
    }
    SharpVulkanFrameContext Context{};
    return State->VulkanSurface.GetFrameContext(Context) &&
        State->SceneRenderer.EnsureMesh(Context, Upload);
}

bool RenderBackend_Vulkan::EnsureGpuTexture(const GpuTextureUpload* Upload)
{
    if (!State || !State->Ready || !MakeCurrent())
    {
        return false;
    }
    SharpVulkanFrameContext Context{};
    return State->VulkanSurface.GetFrameContext(Context) &&
        State->SceneRenderer.EnsureTexture(Context, Upload);
}

bool RenderBackend_Vulkan::SubmitGpuScene(const GpuSceneFrame* Frame)
{
    if (!State || !State->Ready || !MakeCurrent())
    {
        return false;
    }
    SharpVulkanFrameContext Context{};
    State->GpuSceneRendered = State->VulkanSurface.GetFrameContext(Context) &&
        State->SceneRenderer.Render(Context, Frame);
    return State->GpuSceneRendered;
}

bool RenderBackend_Vulkan::SupportsGpuScene() const
{
    return State && State->Ready;
}

void RenderBackend_Vulkan::EndFrame()
{
    if (!State || !State->Ready)
    {
        return;
    }
    State->VulkanSurface.EndFrame();
    State->Presented = State->VulkanSurface.WasPresented();
}

void RenderBackend_Vulkan::Resize(uint32_t Width, uint32_t Height)
{
    if (!Width || !Height || !MakeCurrent())
    {
        return;
    }
    if (Stats.Width == Width && Stats.Height == Height)
    {
        return;
    }
    State->VulkanSurface.Resize(Width, Height);
    Stats.Width = Width;
    Stats.Height = Height;
}

bool RenderBackend_Vulkan::ReadPixels(std::vector<unsigned char>& Pixels,
    uint32_t& Width, uint32_t& Height)
{
    if (!MakeCurrent() || !State->Presented)
    {
        return false;
    }
    return State->VulkanSurface.ReadPixels(Pixels, Width, Height);
}

void RenderBackend_Vulkan::RequestScreenshot(const wchar_t* Path)
{
    std::vector<unsigned char> Pixels;
    uint32_t Width = 0;
    uint32_t Height = 0;
    if (Path && ReadPixels(Pixels, Width, Height) && WriteRenderCapture(Path, Pixels, Width, Height))
    {
        return;
    }
    EngineLog::Error("RenderCore", "Vulkan screenshot failed");
}
