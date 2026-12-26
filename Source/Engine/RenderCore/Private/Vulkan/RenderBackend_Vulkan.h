#pragma once
#include "../RenderBackend.h"
#include <memory>

class RenderBackend_Vulkan : public RenderBackend
{
public:
    RenderBackend_Vulkan();
    ~RenderBackend_Vulkan() override;

    bool Initialize(const RenderInitDesc* Desc) override;
    void Shutdown() override;

    void BeginFrame() override;
    void SubmitFrame(const RenderFrame* Frame) override;
    bool EnsureGpuMesh(const GpuMeshUpload* Upload) override;
    bool EnsureGpuTexture(const GpuTextureUpload* Upload) override;
    bool SubmitGpuScene(const GpuSceneFrame* Frame) override;
    bool SupportsGpuScene() const override;
    void EndFrame() override;

    void Resize(uint32_t Width, uint32_t Height) override;
    void RequestScreenshot(const wchar_t* Path) override;
    INativeUiRenderer* GetNativeUiRenderer() override;
#ifndef SHARPENGINE_GAME
    Rml::RenderInterface* GetUiRenderer() override;
#endif
    bool MakeCurrent() override;
    uint32_t GetUiDrawCalls() const override;
    bool WasPresented() const override;
    void RequestReadback() override;
    bool ReadPixels(std::vector<unsigned char>& Pixels, uint32_t& Width, uint32_t& Height) override;
    RenderBackendStats GetStats() const override { return Stats; }

private:
    struct Surface;
    std::unique_ptr<Surface> State;
    RenderBackendStats Stats;
};
