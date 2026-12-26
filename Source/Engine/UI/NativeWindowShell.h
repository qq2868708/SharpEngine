#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>

#include <cstdint>
#include <filesystem>
#include <functional>
#include <memory>
#include <string>
#include <string_view>

#include "../ManagedHost.h"
#include "../RenderCore/Public/PreviewRenderer.h"

struct NativeUiCanvasBatch;

// Zero-RmlUi multi-HWND native window shell for Retained UI hosts.
// Manages borderless Win32 windows, per-window RenderBackend surfaces (OpenGL /
// Vulkan / Offscreen), WM_NCHITTEST caption regions, raw Win32 input routing,
// interleaved 3D ViewportSlot rendering, and MCP observation/input/readback.
class NativeWindowShell
{
public:
    using CanvasPointerCallback = std::function<uint32_t(
        const char* HostId,
        const char* SlotId,
        uint32_t EventKind,
        int32_t X,
        int32_t Y,
        uint32_t Button,
        uint32_t Buttons,
        uint32_t Modifiers,
        float WheelX,
        float WheelY,
        const char* ExpectedElementId,
        uint8_t* OutAccepted,
        uint8_t* OutHandled,
        char* ResultFragment,
        uint32_t FragmentCapacity)>;

    using CanvasKeyCallback = std::function<uint32_t(
        const char* HostId,
        const char* SlotId,
        uint32_t EventKind,
        uint32_t KeyCode,
        uint32_t Modifiers,
        const char* TextUtf8,
        uint8_t* OutAccepted,
        uint8_t* OutHandled,
        char* ResultFragment,
        uint32_t FragmentCapacity)>;

    NativeWindowShell();
    ~NativeWindowShell();

    NativeWindowShell(const NativeWindowShell&) = delete;
    NativeWindowShell& operator=(const NativeWindowShell&) = delete;

    // Primary mode: owns the main HWND ("main") with zero RmlUi.
    bool Initialize(
        HWND MainWindow,
        const std::filesystem::path& EngineRoot,
        RenderBackendType Backend = RenderBackendType::OpenGL,
        bool EnableVSync = true,
        bool EnableValidation = false,
        bool VSyncExplicit = false);

    // Secondary mode: coexists alongside an external shell on MainWindow and owns
    // standalone retained secondary windows (e.g. settings.*, source.create, etc.).
    bool InitializeSecondary(
        HWND MainWindow,
        const std::filesystem::path& EngineRoot,
        RenderBackendType Backend = RenderBackendType::OpenGL,
        bool EnableVSync = true,
        bool EnableValidation = false,
        bool VSyncExplicit = false);

    void Shutdown();
    bool IsInitialized() const;
    bool OwnsMainWindow() const;
    void ShowWindows();

    HWND CreateWindowHost(
        std::string_view RootId,
        std::string_view HostId,
        const char* TitleUtf8,
        bool TopLevelEditor = false,
        int Width = 0,
        int Height = 0);
    bool DestroyWindowHost(std::string_view HostId);
    bool DestroyEditorWindow(std::string_view RootId);
    bool SetWindowTitle(std::string_view HostId, const char* TitleUtf8);

    bool HasHost(std::string_view HostId) const;
    HWND GetHostWindow(std::string_view HostId) const;

    bool SetWindowCaptionRegions(
        std::string_view HostId,
        const NativeUiRectF* CaptionRect,
        const NativeUiRectF* ExclusionRects,
        uint32_t ExclusionCount);
    bool InvokeWindowCommand(std::string_view HostId, uint32_t Command);
    bool GetWindowClientSize(
        std::string_view HostId,
        float& OutWidth,
        float& OutHeight,
        uint8_t* OutMaximized = nullptr) const;
    bool GetHostElementRect(
        std::string_view HostId,
        std::string_view ElementId,
        NativeUiRectF& OutRect) const;

    bool SetHostUiCanvas(
        std::string_view HostId,
        std::string_view SlotId,
        const NativeUiCanvasBatch* Batch);
    void PublishHostUiSnapshot(
        std::string_view HostId,
        std::string_view SlotId,
        const char* SnapshotJsonUtf8);
    bool SetHostUiViewportSlots(
        std::string_view HostId,
        std::string_view SlotId,
        const char* SlotKindsUtf8);

    void SubmitScene(
        const UiSceneVertex* Triangles,
        int TriangleVertices,
        const UiSceneVertex* Lines,
        int LineVertices);
    void SubmitTimelineScene(
        const UiSceneVertex* Triangles,
        int TriangleVertices,
        const UiSceneVertex* Lines,
        int LineVertices);
    void SubmitHostScene(
        std::string_view HostId,
        std::string_view Kind,
        const UiSceneVertex* Triangles,
        int TriangleVertices,
        const UiSceneVertex* Lines,
        int LineVertices);
    bool EnsureGpuMesh(const GpuMeshUpload* Upload);
    bool EnsureGpuTexture(const GpuTextureUpload* Upload);
    bool SubmitGpuScene(const GpuSceneFrame* Frame);
    bool SupportsHostGpuScene(std::string_view HostId) const;
    bool EnsureHostGpuMesh(std::string_view HostId, const GpuMeshUpload* Upload);
    bool EnsureHostGpuTexture(std::string_view HostId, const GpuTextureUpload* Upload);
    bool SubmitHostGpuScene(
        std::string_view HostId,
        std::string_view Kind,
        const GpuSceneFrame* Frame);
    bool GetRenderStats(RenderStats& Stats) const;

    bool SetGameplayInputCapture(bool Enabled);
    bool IsGameplayInputCaptured() const;
    bool SetCursorMode(uint32_t Mode);
    uint32_t GetCursorMode() const;
    bool SetWindowMode(uint32_t Mode);
    uint32_t GetWindowMode() const;

    bool Render(bool ObserveUi = false, uint64_t ForcedFrameId = 0);
    bool RenderAndPinForFrame(uint64_t FrameId);
    bool CaptureScreenshot(const std::filesystem::path& Path);

    // Comma-separated JSON host objects (no surrounding brackets) for hybrid merging.
    std::string BuildHostsJson() const;
    std::string DescribeUi(
        uint64_t LayoutRevision,
        uint64_t DocumentRevision,
        bool Refresh = true);
    std::string PointerInput(
        std::string_view HostId,
        uint32_t Event,
        int32_t X,
        int32_t Y,
        uint32_t Button,
        uint32_t Buttons,
        uint32_t Modifiers,
        uint32_t PointerId,
        uint64_t ExpectedFrameId,
        float WheelX,
        float WheelY,
        std::string_view ExpectedElementId);
    std::string KeyInput(
        std::string_view HostId,
        uint32_t Event,
        uint32_t Key,
        uint32_t Modifiers,
        std::string_view Text,
        uint64_t ExpectedFrameId);
    uint32_t ReadFrame(
        uint64_t FrameId,
        std::string_view HostId,
        unsigned char* Pixels,
        uint32_t Capacity,
        uint32_t& Width,
        uint32_t& Height) const;

    uint64_t CurrentFrameId() const;
    uint64_t CurrentStateRevision() const;
    void SyncMinimumFrameId(uint64_t FrameId);

    void SetActionHandler(std::function<void(const char* HostId, const char* Action)> Handler);
    void SetInputEventHandler(std::function<void(
        const char*, uint32_t, uint32_t, int32_t, int32_t,
        float, float, uint32_t, uint32_t, bool, bool)> Handler);
    void SetCanvasPointerCallback(CanvasPointerCallback Handler);
    void SetCanvasKeyCallback(CanvasKeyCallback Handler);

private:
    static LRESULT CALLBACK WindowProcedure(HWND Window, UINT Message, WPARAM WParam, LPARAM LParam);
    struct Impl;
    std::unique_ptr<Impl> State;
};
