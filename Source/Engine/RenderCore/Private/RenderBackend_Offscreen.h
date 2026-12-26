#pragma once

#include "RenderBackend.h"
#include <vector>

#ifndef SHARPENGINE_GAME
class RmlUiRenderAdapter;
#endif

// A deterministic CPU framebuffer for RenderOffscreen validation. It consumes
// the renderer-neutral scene vertices and does not create a window, GL context,
// Vulkan instance, swapchain, or other native graphics resource.
class RenderBackend_Offscreen final : public RenderBackend
{
public:
    RenderBackend_Offscreen();
    ~RenderBackend_Offscreen() override;
    bool Initialize(const RenderInitDesc* desc) override;
    void Shutdown() override;

    void BeginFrame() override;
    void SubmitFrame(const RenderFrame* frame) override;
    void EndFrame() override;

    void Resize(uint32_t width, uint32_t height) override;
    void RequestScreenshot(const wchar_t* path) override;
    RenderBackendStats GetStats() const override { return Stats; }
    INativeUiRenderer* GetNativeUiRenderer() override;
#ifndef SHARPENGINE_GAME
    Rml::RenderInterface* GetUiRenderer() override;
#endif
    uint32_t GetUiDrawCalls() const override;
    bool ReadPixels(std::vector<unsigned char>& Pixels, uint32_t& Width, uint32_t& Height) override;

private:
    void Clear();
    void DrawTriangle(const RenderVertex& first, const RenderVertex& second,
                      const RenderVertex& third, const RenderFrame& frame);
    void DrawLine(const RenderVertex& first, const RenderVertex& second,
                  const RenderFrame& frame);
    void PutPixel(int x, int y, float depth, float r, float g, float b,
                  float a);

    uint32_t Width = 0;
    uint32_t Height = 0;
    std::vector<uint8_t> Pixels;
    std::vector<float> Depth;
    RenderBackendStats Stats;
    bool Initialized = false;
    class UiRenderer;
    std::unique_ptr<UiRenderer> Ui;
#ifndef SHARPENGINE_GAME
    std::unique_ptr<RmlUiRenderAdapter> RmlAdapter;
#endif
};
