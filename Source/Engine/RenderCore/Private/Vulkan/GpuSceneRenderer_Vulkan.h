#pragma once

#include <memory>

struct GpuMeshUpload;
struct GpuTextureUpload;
struct GpuSceneFrame;
struct SharpVulkanDeviceContext;
struct SharpVulkanFrameContext;

class GpuSceneRenderer_Vulkan
{
public:
    GpuSceneRenderer_Vulkan();
    ~GpuSceneRenderer_Vulkan();

    void SetDeviceContext(const SharpVulkanDeviceContext* DeviceContext);
    void BeginFrame();
    bool EnsureMesh(const SharpVulkanFrameContext& Context,
        const GpuMeshUpload* Upload);
    bool EnsureTexture(const SharpVulkanFrameContext& Context,
        const GpuTextureUpload* Upload);
    bool Render(const SharpVulkanFrameContext& Context,
        const GpuSceneFrame* Frame);
    void Shutdown();

private:
    struct Impl;
    std::unique_ptr<Impl> State;
};
