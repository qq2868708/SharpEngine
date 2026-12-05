#pragma once

#include <RmlUi/Core/Types.h>
#include <cstdint>
#include <filesystem>
#include <functional>
#include <memory>
#include <string>
#include <string_view>
#include <vector>

namespace Rml
{
    class RenderInterface;
}

struct NativeUiVertex
{
    float X;
    float Y;
    float U;
    float V;
    uint8_t R;
    uint8_t G;
    uint8_t B;
    uint8_t A;
};

struct NativeUiDrawCommand
{
    int32_t IndexOffset;
    int32_t IndexCount;
    int32_t TextureId;
    int32_t ScissorEnabled;
    int32_t ScissorX;
    int32_t ScissorY;
    int32_t ScissorWidth;
    int32_t ScissorHeight;
    int32_t ViewportSlotIndex;
};

struct NativeUiCanvasBatch
{
    const NativeUiVertex* Vertices;
    const int32_t* Indices;
    const NativeUiDrawCommand* Commands;
    int32_t VertexCount;
    int32_t IndexCount;
    int32_t CommandCount;
    int32_t Reserved;
    float Width;
    float Height;
};

class NativeUiTextureRegistry
{
public:
    static NativeUiTextureRegistry& Shared();

    struct TextureRecord
    {
        int32_t Id = 0;
        int32_t Width = 0;
        int32_t Height = 0;
        uint64_t Revision = 0;
        std::vector<uint8_t> PremultipliedRgba;
    };

    int32_t RegisterFromPathOrUri(
        std::string_view KeyOrPath,
        const std::filesystem::path& EngineRoot,
        const std::filesystem::path& ProjectRoot,
        int32_t* OutWidth = nullptr,
        int32_t* OutHeight = nullptr);

    int32_t RegisterPixels(
        std::string_view Key,
        int32_t Width,
        int32_t Height,
        const uint8_t* PremultipliedRgba,
        size_t ByteCount);

    const TextureRecord* Find(int32_t TextureId) const;
    void Clear();

private:
    NativeUiTextureRegistry() = default;
    struct Impl;
    std::unique_ptr<Impl> State;
    void EnsureState();
};

struct NativeUiClipRect
{
    int32_t X;
    int32_t Y;
    int32_t Width;
    int32_t Height;
};

struct NativeUiRejection
{
    std::string Code;
    std::string Field;
    std::string Expected;
    std::string Actual;
    bool Retryable = true;
};

bool TryParseNativeUiRejection(std::string_view Payload, NativeUiRejection& Out);

struct NativeUiSnapshotParts
{
    std::string ElementsArrayContent;
    std::string FocusedElementId;
    std::string HoveredElementId;
    std::string CaptureElementId;
};

bool ParseAndOffsetNativeUiSnapshot(
    std::string_view RawSnapshotUtf8,
    float OffsetX,
    float OffsetY,
    NativeUiSnapshotParts& Out);

class NativeUiCanvasSurface
{
public:
    NativeUiCanvasSurface();
    ~NativeUiCanvasSurface();

    NativeUiCanvasSurface(const NativeUiCanvasSurface&) = delete;
    NativeUiCanvasSurface& operator=(const NativeUiCanvasSurface&) = delete;

    void SetBatch(const NativeUiCanvasBatch* Batch);
    void Clear();
    bool HasBatch() const;
    void ReleaseResources(Rml::RenderInterface* Renderer);

    using ViewportCallback = std::function<void(int32_t SlotIndex, float OriginX, float OriginY, const NativeUiDrawCommand& Command)>;

    void Render(
        Rml::RenderInterface* Renderer,
        float OriginX,
        float OriginY,
        const ViewportCallback& OnViewportSlot = {},
        const NativeUiClipRect* ClipBounds = nullptr);

private:
    struct Impl;
    std::unique_ptr<Impl> State;
};
