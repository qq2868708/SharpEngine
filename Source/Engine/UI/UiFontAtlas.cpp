#include "UiFontAtlas.h"
#include "../Logging/EngineLog.h"

#include <ft2build.h>
#include FT_FREETYPE_H

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <Windows.h>

#include <algorithm>
#include <cmath>
#include <filesystem>
#include <unordered_map>

namespace
{
    constexpr int AtlasDimension = 2048;

    uint64_t MakeGlyphKey(uint32_t Role, int PixelSize, uint32_t Codepoint)
    {
        return (static_cast<uint64_t>(Role & 0xFu) << 44)
            | (static_cast<uint64_t>(PixelSize & 0xFFFu) << 32)
            | static_cast<uint64_t>(Codepoint);
    }

    uint32_t MakeLineKey(uint32_t Role, int PixelSize)
    {
        return ((Role & 0xFFFFu) << 16) | static_cast<uint32_t>(PixelSize & 0xFFFF);
    }

    std::filesystem::path FindExistingFont(std::initializer_list<const wchar_t*> Candidates)
    {
        wchar_t WindowsDir[MAX_PATH]{};
        const UINT Len = GetWindowsDirectoryW(WindowsDir, MAX_PATH);
        std::filesystem::path FontsDir = Len > 0 && Len < MAX_PATH
            ? std::filesystem::path(WindowsDir) / L"Fonts"
            : std::filesystem::path(L"C:\\Windows\\Fonts");

        for (const auto* Name : Candidates)
        {
            const auto Full = FontsDir / Name;
            std::error_code Error;
            if (std::filesystem::exists(Full, Error))
            {
                return Full;
            }
        }
        return {};
    }
}

struct UiFontAtlas::Impl
{
    struct LineInfo
    {
        float LineHeight = 18.0f;
        float Ascender = 14.0f;
    };

    FT_Library Library = nullptr;
    FT_Face RoleFaces[3]{};
    std::vector<FT_Face> FallbackFaces;
    std::unordered_map<uint64_t, NativeUiGlyphMetric> Glyphs;
    std::unordered_map<uint32_t, LineInfo> LineMetrics;
    int CursorX = 4;
    int CursorY = 4;
    int ShelfHeight = 0;
    bool Initialized = false;

    FT_Face LoadFace(const std::filesystem::path& Path)
    {
        if (Path.empty() || !Library)
        {
            return nullptr;
        }
        const auto Utf8 = Path.u8string();
        FT_Face Face = nullptr;
        const FT_Error Error = FT_New_Face(
            Library,
            reinterpret_cast<const char*>(Utf8.c_str()),
            0,
            &Face);
        if (Error != 0 || !Face)
        {
            return nullptr;
        }
        FT_Select_Charmap(Face, FT_ENCODING_UNICODE);
        return Face;
    }

    FT_Face ResolveFaceForCodepoint(uint32_t Role, uint32_t Codepoint, FT_UInt& OutGlyphIndex)
    {
        const uint32_t ClampedRole = Role < 3 ? Role : 0;
        FT_Face Primary = RoleFaces[ClampedRole] ? RoleFaces[ClampedRole] : RoleFaces[0];
        if (Primary)
        {
            const FT_UInt Index = FT_Get_Char_Index(Primary, Codepoint);
            if (Index != 0)
            {
                OutGlyphIndex = Index;
                return Primary;
            }
        }
        for (FT_Face Fallback : FallbackFaces)
        {
            if (!Fallback)
            {
                continue;
            }
            const FT_UInt Index = FT_Get_Char_Index(Fallback, Codepoint);
            if (Index != 0)
            {
                OutGlyphIndex = Index;
                return Fallback;
            }
        }
        OutGlyphIndex = Primary ? FT_Get_Char_Index(Primary, static_cast<FT_ULong>('?')) : 0;
        return Primary;
    }

    LineInfo ComputeLineInfo(uint32_t Role, int PixelSize)
    {
        const uint32_t Key = MakeLineKey(Role, PixelSize);
        const auto Found = LineMetrics.find(Key);
        if (Found != LineMetrics.end())
        {
            return Found->second;
        }
        const uint32_t ClampedRole = Role < 3 ? Role : 0;
        FT_Face Face = RoleFaces[ClampedRole] ? RoleFaces[ClampedRole] : RoleFaces[0];
        LineInfo Info{};
        if (Face)
        {
            FT_Set_Pixel_Sizes(Face, 0, static_cast<FT_UInt>(PixelSize));
            const float RawHeight = static_cast<float>(Face->size->metrics.height) / 64.0f;
            const float RawAscender = static_cast<float>(Face->size->metrics.ascender) / 64.0f;
            Info.LineHeight = (std::max)(RawHeight, static_cast<float>(PixelSize) * 1.15f);
            Info.Ascender = RawAscender > 0.0f ? RawAscender : static_cast<float>(PixelSize) * 0.85f;
        }
        else
        {
            Info.LineHeight = static_cast<float>(PixelSize) * 1.25f;
            Info.Ascender = static_cast<float>(PixelSize) * 0.85f;
        }
        LineMetrics.emplace(Key, Info);
        return Info;
    }

    void ResetPacking(std::vector<uint8_t>& Pixels, uint64_t& Revision)
    {
        Glyphs.clear();
        std::fill(Pixels.begin(), Pixels.end(), 0);
        UiFontAtlas::WriteWhiteBlock(Pixels);
        CursorX = 4;
        CursorY = 4;
        ShelfHeight = 0;
        ++Revision;
    }

    NativeUiGlyphMetric RasterizeAndPack(
        uint32_t Role,
        int PixelSize,
        uint32_t Codepoint,
        std::vector<uint8_t>& Pixels,
        uint64_t& Revision)
    {
        NativeUiGlyphMetric Metric{};
        Metric.Codepoint = Codepoint;

        FT_UInt GlyphIndex = 0;
        FT_Face Face = ResolveFaceForCodepoint(Role, Codepoint, GlyphIndex);
        if (!Face)
        {
            Metric.AdvanceX = static_cast<float>(PixelSize) * 0.55f;
            return Metric;
        }

        FT_Set_Pixel_Sizes(Face, 0, static_cast<FT_UInt>(PixelSize));
        if (FT_Load_Glyph(Face, GlyphIndex, FT_LOAD_RENDER | FT_LOAD_NO_BITMAP) != 0)
        {
            if (FT_Load_Glyph(Face, GlyphIndex, FT_LOAD_RENDER) != 0)
            {
                Metric.AdvanceX = static_cast<float>(PixelSize) * 0.55f;
                return Metric;
            }
        }

        FT_GlyphSlot Slot = Face->glyph;
        const FT_Bitmap& Bitmap = Slot->bitmap;
        Metric.AdvanceX = static_cast<float>(Slot->advance.x) / 64.0f;
        Metric.BearingX = static_cast<float>(Slot->bitmap_left);
        Metric.BearingY = static_cast<float>(Slot->bitmap_top);
        Metric.Width = static_cast<float>(Bitmap.width);
        Metric.Height = static_cast<float>(Bitmap.rows);

        const int GlyphW = static_cast<int>(Bitmap.width);
        const int GlyphH = static_cast<int>(Bitmap.rows);
        if (GlyphW > 0 && GlyphH > 0)
        {
            if (CursorX + GlyphW + 2 > AtlasDimension)
            {
                CursorX = 4;
                CursorY += ShelfHeight + 2;
                ShelfHeight = 0;
            }
            if (CursorY + GlyphH + 2 > AtlasDimension)
            {
                ResetPacking(Pixels, Revision);
            }

            const int PackX = CursorX;
            const int PackY = CursorY;
            for (int Row = 0; Row < GlyphH; ++Row)
            {
                for (int Col = 0; Col < GlyphW; ++Col)
                {
                    uint8_t Coverage = 0;
                    if (Bitmap.pixel_mode == FT_PIXEL_MODE_GRAY)
                    {
                        Coverage = Bitmap.buffer[Row * Bitmap.pitch + Col];
                    }
                    else if (Bitmap.pixel_mode == FT_PIXEL_MODE_MONO)
                    {
                        const uint8_t ByteValue = Bitmap.buffer[Row * Bitmap.pitch + (Col >> 3)];
                        const uint8_t BitMask = static_cast<uint8_t>(0x80u >> (Col & 7));
                        Coverage = (ByteValue & BitMask) != 0 ? 255 : 0;
                    }
                    const size_t Offset = (static_cast<size_t>(PackY + Row) * AtlasDimension + static_cast<size_t>(PackX + Col)) * 4;
                    Pixels[Offset + 0] = Coverage;
                    Pixels[Offset + 1] = Coverage;
                    Pixels[Offset + 2] = Coverage;
                    Pixels[Offset + 3] = Coverage;
                }
            }

            const float InvDim = 1.0f / static_cast<float>(AtlasDimension);
            Metric.U0 = static_cast<float>(PackX) * InvDim;
            Metric.V0 = static_cast<float>(PackY) * InvDim;
            Metric.U1 = static_cast<float>(PackX + GlyphW) * InvDim;
            Metric.V1 = static_cast<float>(PackY + GlyphH) * InvDim;

            CursorX += GlyphW + 2;
            ShelfHeight = (std::max)(ShelfHeight, GlyphH);
            ++Revision;
        }

        return Metric;
    }
};

UiFontAtlas& UiFontAtlas::Shared()
{
    static UiFontAtlas Instance;
    return Instance;
}

void UiFontAtlas::WriteWhiteBlock(std::vector<uint8_t>& Pixels)
{
    const size_t RequiredBytes = static_cast<size_t>(AtlasDimension) * static_cast<size_t>(AtlasDimension) * 4;
    if (Pixels.size() < RequiredBytes)
    {
        return;
    }
    for (int Row = 0; Row < WhiteBlockSize; ++Row)
    {
        for (int Col = 0; Col < WhiteBlockSize; ++Col)
        {
            const size_t Offset = (static_cast<size_t>(Row) * static_cast<size_t>(AtlasDimension) + static_cast<size_t>(Col)) * 4;
            Pixels[Offset + 0] = 255;
            Pixels[Offset + 1] = 255;
            Pixels[Offset + 2] = 255;
            Pixels[Offset + 3] = 255;
        }
    }
}

UiFontAtlas::UiFontAtlas()
{
    State = std::make_unique<Impl>();
    WidthValue = AtlasDimension;
    HeightValue = AtlasDimension;
    AtlasPixels.resize(static_cast<size_t>(WidthValue) * HeightValue * 4, 0);
    WriteWhiteBlock(AtlasPixels);
    CurrentRevision = 1;
}

UiFontAtlas::~UiFontAtlas()
{
    Shutdown();
}

bool UiFontAtlas::Initialize()
{
    if (State->Initialized)
    {
        return true;
    }
    if (FT_Init_FreeType(&State->Library) != 0)
    {
        EngineLog::Error("UiFontAtlas", "FT_Init_FreeType failed");
        return false;
    }

    const auto RegularPath = FindExistingFont({L"segoeui.ttf", L"arial.ttf", L"tahoma.ttf"});
    const auto BoldPath = FindExistingFont({L"segoeuib.ttf", L"arialbd.ttf", L"tahomabd.ttf"});
    const auto MonoPath = FindExistingFont({L"consola.ttf", L"cour.ttf"});
    const auto CjkPrimary = FindExistingFont({L"msyh.ttc", L"msyh.ttf"});
    const auto CjkSecondary = FindExistingFont({L"simhei.ttf", L"simsun.ttc"});
    const auto SymbolFallback = FindExistingFont({L"seguisym.ttf"});

    State->RoleFaces[0] = State->LoadFace(RegularPath);
    State->RoleFaces[1] = State->LoadFace(BoldPath);
    State->RoleFaces[2] = State->LoadFace(MonoPath);

    FT_Face CjkPrimaryFace = State->LoadFace(CjkPrimary);
    if (CjkPrimaryFace != nullptr)
    {
        State->FallbackFaces.push_back(CjkPrimaryFace);
    }
    FT_Face CjkSecondaryFace = State->LoadFace(CjkSecondary);
    if (CjkSecondaryFace != nullptr)
    {
        State->FallbackFaces.push_back(CjkSecondaryFace);
    }
    FT_Face SymbolFallbackFace = State->LoadFace(SymbolFallback);
    if (SymbolFallbackFace != nullptr)
    {
        State->FallbackFaces.push_back(SymbolFallbackFace);
    }

    if (!State->RoleFaces[0])
    {
        EngineLog::Warning("UiFontAtlas", "Primary system UI font was not found; text metrics will use fallback spacing");
    }

    State->Initialized = true;
    if (CurrentRevision == 0)
    {
        CurrentRevision = 1;
    }
    return true;
}

void UiFontAtlas::Shutdown()
{
    if (!State || !State->Initialized)
    {
        return;
    }
    for (int Index = 0; Index < 3; ++Index)
    {
        if (State->RoleFaces[Index])
        {
            FT_Done_Face(State->RoleFaces[Index]);
            State->RoleFaces[Index] = nullptr;
        }
    }
    for (FT_Face Face : State->FallbackFaces)
    {
        if (Face)
        {
            FT_Done_Face(Face);
        }
    }
    State->FallbackFaces.clear();
    State->Glyphs.clear();
    State->LineMetrics.clear();
    if (State->Library)
    {
        FT_Done_FreeType(State->Library);
        State->Library = nullptr;
    }
    State->Initialized = false;
}

bool UiFontAtlas::QueryGlyphs(
    uint32_t FontRole,
    float PixelSize,
    const uint32_t* Codepoints,
    uint32_t Count,
    NativeUiGlyphMetric* OutMetrics,
    float* OutLineHeight,
    float* OutAscender)
{
    if (!State->Initialized && !Initialize())
    {
        return false;
    }
    const int RoundedSize = std::clamp(static_cast<int>(std::lround(PixelSize)), 8, 128);
    const auto LineInfo = State->ComputeLineInfo(FontRole, RoundedSize);
    if (OutLineHeight)
    {
        *OutLineHeight = LineInfo.LineHeight;
    }
    if (OutAscender)
    {
        *OutAscender = LineInfo.Ascender;
    }
    if (!Codepoints || Count == 0 || !OutMetrics)
    {
        return true;
    }
    for (uint32_t Index = 0; Index < Count; ++Index)
    {
        const uint32_t Codepoint = Codepoints[Index];
        const uint64_t Key = MakeGlyphKey(FontRole, RoundedSize, Codepoint);
        const auto Found = State->Glyphs.find(Key);
        if (Found != State->Glyphs.end())
        {
            OutMetrics[Index] = Found->second;
            continue;
        }
        const auto Metric = State->RasterizeAndPack(
            FontRole,
            RoundedSize,
            Codepoint,
            AtlasPixels,
            CurrentRevision);
        State->Glyphs.emplace(Key, Metric);
        OutMetrics[Index] = Metric;
    }
    return true;
}
