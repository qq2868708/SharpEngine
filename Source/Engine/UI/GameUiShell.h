#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <filesystem>
#include <functional>
#include <memory>
#include <string>
#include <string_view>

namespace Rml
{
    class RenderInterface;
}

struct NativeUiCanvasBatch;

// Pure-C# retained UI renders into this ultra-thin native canvas + FreeType backend.
// Runtime UI contains zero RmlUi documents, contexts, or stylesheets.
class GameUiShell
{
public:
    using PointerCallback = std::function<uint32_t(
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

    using KeyCallback = std::function<uint32_t(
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

    GameUiShell();
    ~GameUiShell();

    bool Initialize(
        HWND Window,
        const std::filesystem::path& Root,
        Rml::RenderInterface* Renderer,
        uint32_t Width,
        uint32_t Height);
    void Shutdown();

    bool SetCanvasBatch(const NativeUiCanvasBatch* Batch);
    bool ClearCanvas();
    void PublishSnapshot(std::string_view SemanticJson);
    bool HasDocument() const;

    void Update(uint32_t Width, uint32_t Height);
    void Render();
    bool HandleMessage(UINT Message, WPARAM WParam, LPARAM LParam, bool GameplayCaptured = false);
    bool IsFocused() const;
    uint32_t InputModifiers(uint32_t NativeModifiers) const;

    void SetPresentHandler(std::function<bool()> Handler);
    void SetInputHandler(std::function<void(UINT, WPARAM, LPARAM)> Handler);
    void SetActionHandler(std::function<void(const char*, const char*)> Handler);
    void SetPointerCallback(PointerCallback Handler);
    void SetKeyCallback(KeyCallback Handler);

    void CommitPresentation();
    std::string DescribeUi(uint64_t LayoutRevision, uint64_t DocumentRevision);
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

private:
    struct Impl;
    std::unique_ptr<Impl> State;
};
