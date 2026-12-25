#pragma once

#include <memory>

struct GpuMeshUpload;
struct GpuTextureUpload;
struct GpuSceneFrame;
struct RmlUiVulkanDeviceContext;
struct RmlUiVulkanFrameContext;

class GpuSceneRenderer_Vulkan
{
public:
    GpuSceneRenderer_Vulkan();
    ~GpuSceneRenderer_Vulkan();

    void SetDeviceContext(const RmlUiVulkanDeviceContext* DeviceContext);
    void BeginFrame();
    bool EnsureMesh(const RmlUiVulkanFrameContext& Context,
        const GpuMeshUpload* Upload);
    bool EnsureTexture(const RmlUiVulkanFrameContext& Context,
        const GpuTextureUpload* Upload);
    bool Render(const RmlUiVulkanFrameContext& Context,
        const GpuSceneFrame* Frame);
    void Shutdown();

private:
    struct Impl;
    std::unique_ptr<Impl> State;
};
