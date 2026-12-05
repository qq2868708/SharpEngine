#pragma once

#include <cstdint>
#include <memory>
#include <vector>

struct NativeUiGlyphMetric
{
    uint32_t Codepoint;
    float AdvanceX;
    float BearingX;
    float BearingY;
    float Width;
    float Height;
    float U0;
    float V0;
    float U1;
    float V1;
};

class UiFontAtlas
{
public:
    static UiFontAtlas& Shared();

    UiFontAtlas();
    ~UiFontAtlas();

    UiFontAtlas(const UiFontAtlas&) = delete;
    UiFontAtlas& operator=(const UiFontAtlas&) = delete;

    bool Initialize();
    void Shutdown();

    bool QueryGlyphs(
        uint32_t FontRole,
        float PixelSize,
        const uint32_t* Codepoints,
        uint32_t Count,
        NativeUiGlyphMetric* OutMetrics,
        float* OutLineHeight,
        float* OutAscender);

    uint64_t Revision() const { return CurrentRevision; }
    int AtlasWidth() const { return WidthValue; }
    int AtlasHeight() const { return HeightValue; }
    const std::vector<uint8_t>& Pixels() const { return AtlasPixels; }

private:
    struct Impl;
    std::unique_ptr<Impl> State;
    uint64_t CurrentRevision = 0;
    int WidthValue = 2048;
    int HeightValue = 2048;
    std::vector<uint8_t> AtlasPixels;
};
