#pragma once

#include "../NativeUiRenderer.h"
#include "SharpVulkanContext.h"
#include <cstdint>
#include <memory>
#include <vector>

class NativeVulkanSurface final : public INativeUiRenderer
{
public:
    NativeVulkanSurface();
    ~NativeVulkanSurface() override;

    NativeVulkanSurface(const NativeVulkanSurface&) = delete;
    NativeVulkanSurface& operator=(const NativeVulkanSurface&) = delete;

    bool Initialize(void* WindowHandle, uint32_t Width, uint32_t Height,
        bool EnableVSync, bool EnableValidation);
    void Shutdown();

    bool IsReady() const;
    bool IsSwapchainValid() const;
    bool IsVSyncEnabled() const;
    bool IsValidationEnabled() const;

    bool GetDeviceContext(SharpVulkanDeviceContext& OutContext) const;
    bool GetFrameContext(SharpVulkanFrameContext& OutContext) const;

    void Resize(uint32_t Width, uint32_t Height);
    void BeginFrame();
    void EndFrame();
    bool WasPresented() const;

    void RequestReadback();
    bool ReadPixels(std::vector<unsigned char>& Pixels, uint32_t& Width, uint32_t& Height);

    uint32_t GetUiDrawCalls() const;

    void RenderGeometryWithDepth(NativeUiGeometryHandle Geometry,
        float TranslateX, float TranslateY);

    NativeUiGeometryHandle CompileGeometry(
        const NativeUiVertex* Vertices,
        uint32_t VertexCount,
        const int32_t* Indices,
        uint32_t IndexCount) override;
    void ReleaseGeometry(NativeUiGeometryHandle Handle) override;
    NativeUiTextureHandle CreateTexture(
        const uint8_t* PremultipliedRgba,
        int32_t Width,
        int32_t Height) override;
    void ReleaseTexture(NativeUiTextureHandle Handle) override;
    void SetScissor(bool Enabled, const NativeUiScissorRect& Rect) override;
    void SetTransform(const float* Matrix4x4ColMajorOrNull) override;
    void DrawGeometry(
        NativeUiGeometryHandle Geometry,
        float TranslateX,
        float TranslateY,
        NativeUiTextureHandle Texture) override;

private:
    struct Impl;
    std::unique_ptr<Impl> State;
};
