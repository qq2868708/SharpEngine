#include "NativeUiCanvas.h"
#include "EngineResourcePath.h"
#include "UiFontAtlas.h"
#include "../Logging/EngineLog.h"

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <Windows.h>
#include <wincodec.h>

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fstream>
#include <unordered_map>

#pragma comment(lib, "windowscodecs.lib")

namespace
{
    bool DecodeTgaPremultipliedRgba(const std::vector<uint8_t>& Bytes, int32_t& OutWidth, int32_t& OutHeight, std::vector<uint8_t>& OutRgba)
    {
        if (Bytes.size() < 18)
        {
            return false;
        }
        const int Width = static_cast<int>(Bytes[12]) | (static_cast<int>(Bytes[13]) << 8);
        const int Height = static_cast<int>(Bytes[14]) | (static_cast<int>(Bytes[15]) << 8);
        const int Channels = static_cast<int>(Bytes[16]) / 8;
        const size_t Start = 18 + static_cast<size_t>(Bytes[0]);
        if (Bytes[1] != 0 || Bytes[2] != 2 || Width <= 0 || Height <= 0 || (Channels != 3 && Channels != 4))
        {
            return false;
        }
        const size_t Required = Start + static_cast<size_t>(Width) * static_cast<size_t>(Height) * static_cast<size_t>(Channels);
        if (Required > Bytes.size())
        {
            return false;
        }
        OutWidth = Width;
        OutHeight = Height;
        OutRgba.resize(static_cast<size_t>(Width) * static_cast<size_t>(Height) * 4);
        for (int Y = 0; Y < Height; ++Y)
        {
            const int SourceY = (Bytes[17] & 32) != 0 ? Y : (Height - 1 - Y);
            for (int X = 0; X < Width; ++X)
            {
                const int SourceX = (Bytes[17] & 16) != 0 ? (Width - 1 - X) : X;
                const size_t Input = Start + (static_cast<size_t>(SourceY) * Width + SourceX) * Channels;
                const size_t Output = (static_cast<size_t>(Y) * Width + X) * 4;
                const uint8_t Alpha = Channels == 4 ? Bytes[Input + 3] : 255;
                OutRgba[Output + 0] = static_cast<uint8_t>((static_cast<uint32_t>(Bytes[Input + 2]) * Alpha) / 255u);
                OutRgba[Output + 1] = static_cast<uint8_t>((static_cast<uint32_t>(Bytes[Input + 1]) * Alpha) / 255u);
                OutRgba[Output + 2] = static_cast<uint8_t>((static_cast<uint32_t>(Bytes[Input + 0]) * Alpha) / 255u);
                OutRgba[Output + 3] = Alpha;
            }
        }
        return true;
    }

    bool DecodeWicPremultipliedRgba(const std::filesystem::path& FilePath, int32_t& OutWidth, int32_t& OutHeight, std::vector<uint8_t>& OutRgba)
    {
        const HRESULT InitHr = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
        const bool ShouldUninit = SUCCEEDED(InitHr);

        IWICImagingFactory* Factory = nullptr;
        HRESULT Hr = CoCreateInstance(
            CLSID_WICImagingFactory,
            nullptr,
            CLSCTX_INPROC_SERVER,
            IID_PPV_ARGS(&Factory));
        if (FAILED(Hr) || !Factory)
        {
            if (ShouldUninit)
            {
                CoUninitialize();
            }
            return false;
        }

        IWICBitmapDecoder* Decoder = nullptr;
        Hr = Factory->CreateDecoderFromFilename(
            FilePath.c_str(),
            nullptr,
            GENERIC_READ,
            WICDecodeMetadataCacheOnDemand,
            &Decoder);

        IWICBitmapFrameDecode* Frame = nullptr;
        if (SUCCEEDED(Hr) && Decoder)
        {
            Hr = Decoder->GetFrame(0, &Frame);
        }

        IWICFormatConverter* Converter = nullptr;
        if (SUCCEEDED(Hr) && Frame)
        {
            Hr = Factory->CreateFormatConverter(&Converter);
        }
        if (SUCCEEDED(Hr) && Converter)
        {
            Hr = Converter->Initialize(
                Frame,
                GUID_WICPixelFormat32bppPBGRA,
                WICBitmapDitherTypeNone,
                nullptr,
                0.0,
                WICBitmapPaletteTypeCustom);
        }

        UINT W = 0;
        UINT H = 0;
        if (SUCCEEDED(Hr) && Converter)
        {
            Hr = Converter->GetSize(&W, &H);
        }

        bool Success = false;
        if (SUCCEEDED(Hr) && W > 0 && H > 0)
        {
            const UINT Stride = W * 4;
            const UINT ByteCount = Stride * H;
            OutRgba.resize(ByteCount);
            Hr = Converter->CopyPixels(nullptr, Stride, ByteCount, OutRgba.data());
            if (SUCCEEDED(Hr))
            {
                for (size_t Offset = 0; Offset + 3 < OutRgba.size(); Offset += 4)
                {
                    std::swap(OutRgba[Offset + 0], OutRgba[Offset + 2]);
                }
                OutWidth = static_cast<int32_t>(W);
                OutHeight = static_cast<int32_t>(H);
                Success = true;
            }
            else
            {
                OutRgba.clear();
            }
        }

        if (Converter)
        {
            Converter->Release();
        }
        if (Frame)
        {
            Frame->Release();
        }
        if (Decoder)
        {
            Decoder->Release();
        }
        Factory->Release();
        if (ShouldUninit)
        {
            CoUninitialize();
        }
        return Success;
    }
}

struct NativeUiTextureRegistry::Impl
{
    int32_t NextId = 1;
    std::unordered_map<std::string, int32_t> KeyToId;
    std::unordered_map<int32_t, TextureRecord> Records;
};

NativeUiTextureRegistry& NativeUiTextureRegistry::Shared()
{
    static NativeUiTextureRegistry Instance;
    return Instance;
}

void NativeUiTextureRegistry::EnsureState()
{
    if (!State)
    {
        State = std::make_unique<Impl>();
    }
}

int32_t NativeUiTextureRegistry::RegisterFromPathOrUri(
    std::string_view KeyOrPath,
    const std::filesystem::path& EngineRoot,
    const std::filesystem::path& ProjectRoot,
    int32_t* OutWidth,
    int32_t* OutHeight)
{
    EnsureState();
    if (KeyOrPath.empty())
    {
        return 0;
    }
    const std::string Key(KeyOrPath);
    const auto Existing = State->KeyToId.find(Key);
    if (Existing != State->KeyToId.end())
    {
        const auto RecordFound = State->Records.find(Existing->second);
        if (RecordFound != State->Records.end())
        {
            if (OutWidth)
            {
                *OutWidth = RecordFound->second.Width;
            }
            if (OutHeight)
            {
                *OutHeight = RecordFound->second.Height;
            }
            return RecordFound->second.Id;
        }
    }

    auto FilePath = EngineResourcePath::Resolve(
        EngineRoot,
        ProjectRoot.empty() ? EngineResourcePath::ProjectRootFromEnvironment() : ProjectRoot,
        KeyOrPath);
    if (FilePath.empty())
    {
        return 0;
    }
    if (FilePath.is_relative() && !ProjectRoot.empty())
    {
        const auto InProject = (ProjectRoot / FilePath).lexically_normal();
        std::error_code Error;
        if (std::filesystem::exists(InProject, Error))
        {
            FilePath = InProject;
        }
        else if (!EngineRoot.empty())
        {
            FilePath = (EngineRoot / FilePath).lexically_normal();
        }
    }
    else if (FilePath.is_relative() && !EngineRoot.empty())
    {
        FilePath = (EngineRoot / FilePath).lexically_normal();
    }

    std::error_code ExistsError;
    if (!std::filesystem::exists(FilePath, ExistsError))
    {
        return 0;
    }

    int32_t Width = 0;
    int32_t Height = 0;
    std::vector<uint8_t> Pixels;
    bool Decoded = false;

    const auto Extension = FilePath.extension().wstring();
    if (_wcsicmp(Extension.c_str(), L".tga") == 0)
    {
        std::ifstream Input(FilePath, std::ios::binary);
        if (Input)
        {
            Input.seekg(0, std::ios::end);
            const auto Size = static_cast<size_t>(Input.tellg());
            Input.seekg(0, std::ios::beg);
            std::vector<uint8_t> Bytes(Size);
            if (Size > 0)
            {
                Input.read(reinterpret_cast<char*>(Bytes.data()), static_cast<std::streamsize>(Size));
                Decoded = DecodeTgaPremultipliedRgba(Bytes, Width, Height, Pixels);
            }
        }
    }
    else
    {
        Decoded = DecodeWicPremultipliedRgba(FilePath, Width, Height, Pixels);
    }

    if (!Decoded || Width <= 0 || Height <= 0 || Pixels.empty())
    {
        EngineLog::Warning("NativeUiCanvas", "Failed to decode UI texture: " + FilePath.string());
        return 0;
    }

    const int32_t Id = RegisterPixels(Key, Width, Height, Pixels.data(), Pixels.size());
    if (Id > 0)
    {
        if (OutWidth)
        {
            *OutWidth = Width;
        }
        if (OutHeight)
        {
            *OutHeight = Height;
        }
    }
    return Id;
}

int32_t NativeUiTextureRegistry::RegisterPixels(
    std::string_view Key,
    int32_t Width,
    int32_t Height,
    const uint8_t* PremultipliedRgba,
    size_t ByteCount)
{
    EnsureState();
    if (Key.empty() || Width <= 0 || Height <= 0 || !PremultipliedRgba)
    {
        return 0;
    }
    const size_t Expected = static_cast<size_t>(Width) * static_cast<size_t>(Height) * 4;
    if (ByteCount < Expected)
    {
        return 0;
    }
    const std::string KeyStr(Key);
    const auto Existing = State->KeyToId.find(KeyStr);
    if (Existing != State->KeyToId.end())
    {
        auto& Record = State->Records[Existing->second];
        Record.Width = Width;
        Record.Height = Height;
        Record.PremultipliedRgba.assign(PremultipliedRgba, PremultipliedRgba + Expected);
        ++Record.Revision;
        return Record.Id;
    }

    const int32_t Id = State->NextId++;
    TextureRecord Record;
    Record.Id = Id;
    Record.Width = Width;
    Record.Height = Height;
    Record.Revision = 1;
    Record.PremultipliedRgba.assign(PremultipliedRgba, PremultipliedRgba + Expected);
    State->KeyToId.emplace(KeyStr, Id);
    State->Records.emplace(Id, std::move(Record));
    return Id;
}

const NativeUiTextureRegistry::TextureRecord* NativeUiTextureRegistry::Find(int32_t TextureId) const
{
    if (!State || TextureId <= 0)
    {
        return nullptr;
    }
    const auto Found = State->Records.find(TextureId);
    return Found == State->Records.end() ? nullptr : &Found->second;
}

void NativeUiTextureRegistry::Clear()
{
    if (!State)
    {
        return;
    }
    State->KeyToId.clear();
    State->Records.clear();
    State->NextId = 1;
}

struct NativeUiCanvasSurface::Impl
{
    struct CompiledCommand
    {
        NativeUiDrawCommand Command{};
        NativeUiGeometryHandle Geometry = 0;
    };

    struct SurfaceTexture
    {
        NativeUiTextureHandle Handle = 0;
        uint64_t UploadedRevision = 0;
    };

    std::vector<NativeUiVertex> Vertices;
    std::vector<int32_t> Indices;
    std::vector<NativeUiDrawCommand> Commands;
    std::vector<CompiledCommand> Compiled;
    std::unordered_map<int32_t, SurfaceTexture> Textures;
    NativeUiTextureHandle FontAtlasTexture = 0;
    uint64_t UploadedAtlasRevision = 0;
    INativeUiRenderer* BoundRenderer = nullptr;
    bool GeometryDirty = false;
    float Width = 0.0f;
    float Height = 0.0f;

    void ReleaseCompiledGeometry(INativeUiRenderer* Renderer)
    {
        if (Renderer)
        {
            for (auto& Entry : Compiled)
            {
                if (Entry.Geometry)
                {
                    Renderer->ReleaseGeometry(Entry.Geometry);
                    Entry.Geometry = 0;
                }
            }
        }
        Compiled.clear();
    }

    void ReleaseAll(INativeUiRenderer* Renderer)
    {
        ReleaseCompiledGeometry(Renderer);
        if (Renderer)
        {
            if (FontAtlasTexture)
            {
                Renderer->ReleaseTexture(FontAtlasTexture);
            }
            for (const auto& Pair : Textures)
            {
                if (Pair.second.Handle)
                {
                    Renderer->ReleaseTexture(Pair.second.Handle);
                }
            }
        }
        FontAtlasTexture = 0;
        UploadedAtlasRevision = 0;
        Textures.clear();
        BoundRenderer = nullptr;
    }

    NativeUiTextureHandle ResolveTexture(INativeUiRenderer* Renderer, int32_t TextureId)
    {
        if (TextureId == 0)
        {
            return 0;
        }
        if (TextureId == -1)
        {
            auto& Atlas = UiFontAtlas::Shared();
            const uint64_t Rev = Atlas.Revision();
            if (Rev != 0 && (FontAtlasTexture == 0 || UploadedAtlasRevision != Rev))
            {
                if (FontAtlasTexture)
                {
                    Renderer->ReleaseTexture(FontAtlasTexture);
                    FontAtlasTexture = 0;
                }
                const auto& Pixels = Atlas.Pixels();
                if (!Pixels.empty())
                {
                    FontAtlasTexture = Renderer->CreateTexture(
                        Pixels.data(),
                        Atlas.AtlasWidth(),
                        Atlas.AtlasHeight());
                    UploadedAtlasRevision = Rev;
                }
            }
            return FontAtlasTexture;
        }

        const auto* Record = NativeUiTextureRegistry::Shared().Find(TextureId);
        if (!Record || Record->PremultipliedRgba.empty())
        {
            return 0;
        }
        auto& Entry = Textures[TextureId];
        if (!Entry.Handle || Entry.UploadedRevision != Record->Revision)
        {
            if (Entry.Handle)
            {
                Renderer->ReleaseTexture(Entry.Handle);
                Entry.Handle = 0;
            }
            Entry.Handle = Renderer->CreateTexture(
                Record->PremultipliedRgba.data(),
                Record->Width,
                Record->Height);
            Entry.UploadedRevision = Record->Revision;
        }
        return Entry.Handle;
    }

    void RebuildGeometry(INativeUiRenderer* Renderer)
    {
        ReleaseCompiledGeometry(Renderer);
        GeometryDirty = false;
        if (!Renderer || Commands.empty() || Vertices.empty() || Indices.empty())
        {
            return;
        }

        std::vector<int32_t> Remapped(Vertices.size(), -1);
        std::vector<uint32_t> RemapStamp(Vertices.size(), 0);
        uint32_t CurrentStamp = 0;
        std::vector<NativeUiVertex> SliceVertices;
        std::vector<int32_t> SliceIndices;
        Compiled.reserve(Commands.size());

        for (const auto& Cmd : Commands)
        {
            CompiledCommand Entry{};
            Entry.Command = Cmd;
            if (Cmd.ViewportSlotIndex < 0 && Cmd.IndexOffset >= 0 && Cmd.IndexCount > 0 &&
                static_cast<size_t>(Cmd.IndexOffset) + static_cast<size_t>(Cmd.IndexCount) <= Indices.size())
            {
                SliceVertices.clear();
                SliceIndices.clear();
                ++CurrentStamp;
                if (CurrentStamp == 0)
                {
                    std::fill(RemapStamp.begin(), RemapStamp.end(), 0u);
                    CurrentStamp = 1;
                }
                const size_t End = static_cast<size_t>(Cmd.IndexOffset) + static_cast<size_t>(Cmd.IndexCount);
                for (size_t Pos = static_cast<size_t>(Cmd.IndexOffset); Pos < End; ++Pos)
                {
                    const int32_t SrcIndex = Indices[Pos];
                    if (SrcIndex < 0 || static_cast<size_t>(SrcIndex) >= Vertices.size())
                    {
                        continue;
                    }
                    const size_t SrcPos = static_cast<size_t>(SrcIndex);
                    int32_t Mapped = -1;
                    if (RemapStamp[SrcPos] == CurrentStamp)
                    {
                        Mapped = Remapped[SrcPos];
                    }
                    else
                    {
                        Mapped = static_cast<int32_t>(SliceVertices.size());
                        RemapStamp[SrcPos] = CurrentStamp;
                        Remapped[SrcPos] = Mapped;
                        SliceVertices.push_back(Vertices[SrcPos]);
                    }
                    SliceIndices.push_back(Mapped);
                }
                if (!SliceVertices.empty() && SliceIndices.size() >= 3)
                {
                    Entry.Geometry = Renderer->CompileGeometry(
                        SliceVertices.data(),
                        static_cast<uint32_t>(SliceVertices.size()),
                        SliceIndices.data(),
                        static_cast<uint32_t>(SliceIndices.size()));
                }
            }
            Compiled.push_back(Entry);
        }
    }
};

NativeUiCanvasSurface::NativeUiCanvasSurface()
{
    State = std::make_unique<Impl>();
}

NativeUiCanvasSurface::~NativeUiCanvasSurface()
{
    Clear();
}

void NativeUiCanvasSurface::SetBatch(const NativeUiCanvasBatch* Batch)
{
    auto& S = *State;
    S.ReleaseCompiledGeometry(S.BoundRenderer);
    S.Vertices.clear();
    S.Indices.clear();
    S.Commands.clear();
    S.Width = 0.0f;
    S.Height = 0.0f;
    if (!Batch)
    {
        S.GeometryDirty = false;
        return;
    }

    S.Width = Batch->Width;
    S.Height = Batch->Height;
    if (Batch->Vertices && Batch->VertexCount > 0)
    {
        S.Vertices.assign(Batch->Vertices, Batch->Vertices + Batch->VertexCount);
    }
    if (Batch->Indices && Batch->IndexCount > 0)
    {
        S.Indices.assign(Batch->Indices, Batch->Indices + Batch->IndexCount);
    }
    if (Batch->Commands && Batch->CommandCount > 0)
    {
        S.Commands.assign(Batch->Commands, Batch->Commands + Batch->CommandCount);
    }
    S.GeometryDirty = true;
}

void NativeUiCanvasSurface::Clear()
{
    if (!State)
    {
        return;
    }
    State->ReleaseCompiledGeometry(State->BoundRenderer);
    State->Vertices.clear();
    State->Indices.clear();
    State->Commands.clear();
    State->GeometryDirty = false;
}

bool NativeUiCanvasSurface::HasBatch() const
{
    return State && !State->Commands.empty();
}

void NativeUiCanvasSurface::ReleaseResources(INativeUiRenderer* Renderer)
{
    if (!State)
    {
        return;
    }
    State->ReleaseAll(Renderer ? Renderer : State->BoundRenderer);
}

void NativeUiCanvasSurface::Render(
    INativeUiRenderer* Renderer,
    float OriginX,
    float OriginY,
    const ViewportCallback& OnViewportSlot,
    const NativeUiClipRect* ClipBounds)
{
    if (!State || !Renderer)
    {
        return;
    }
    auto& S = *State;
    if (S.BoundRenderer != Renderer)
    {
        if (S.BoundRenderer)
        {
            S.ReleaseAll(S.BoundRenderer);
        }
        S.BoundRenderer = Renderer;
        S.GeometryDirty = !S.Commands.empty();
    }
    if (S.GeometryDirty)
    {
        S.RebuildGeometry(Renderer);
    }
    if (S.Compiled.empty())
    {
        return;
    }

    Renderer->SetTransform(nullptr);
    Renderer->SetScissor(false, {});
    const int32_t OriginXi = static_cast<int32_t>(std::lround(OriginX));
    const int32_t OriginYi = static_cast<int32_t>(std::lround(OriginY));

    for (const auto& Entry : S.Compiled)
    {
        const auto& Cmd = Entry.Command;
        if (Cmd.ViewportSlotIndex >= 0)
        {
            Renderer->SetScissor(false, {});
            if (OnViewportSlot)
            {
                OnViewportSlot(Cmd.ViewportSlotIndex, OriginX, OriginY, Cmd);
            }
            Renderer->SetTransform(nullptr);
            continue;
        }
        if (!Entry.Geometry)
        {
            continue;
        }
        if (Cmd.ScissorEnabled != 0 || ClipBounds != nullptr)
        {
            int32_t RawLeft = Cmd.ScissorEnabled != 0 ? (OriginXi + Cmd.ScissorX) : 0;
            int32_t RawTop = Cmd.ScissorEnabled != 0 ? (OriginYi + Cmd.ScissorY) : 0;
            int32_t RawRight = Cmd.ScissorEnabled != 0 ? (RawLeft + Cmd.ScissorWidth) : 1000000;
            int32_t RawBottom = Cmd.ScissorEnabled != 0 ? (RawTop + Cmd.ScissorHeight) : 1000000;
            if (ClipBounds != nullptr)
            {
                RawLeft = (std::max)(RawLeft, ClipBounds->X);
                RawTop = (std::max)(RawTop, ClipBounds->Y);
                RawRight = (std::min)(RawRight, ClipBounds->X + ClipBounds->Width);
                RawBottom = (std::min)(RawBottom, ClipBounds->Y + ClipBounds->Height);
            }
            const int32_t ClampedLeft = (std::max)(0, RawLeft);
            const int32_t ClampedTop = (std::max)(0, RawTop);
            const int32_t ScissorW = (std::max)(0, RawRight - ClampedLeft);
            const int32_t ScissorH = (std::max)(0, RawBottom - ClampedTop);
            if (ScissorW <= 0 || ScissorH <= 0)
            {
                continue;
            }
            const NativeUiScissorRect ScissorRect
            {
                ClampedLeft,
                ClampedTop,
                ScissorW,
                ScissorH
            };
            Renderer->SetScissor(true, ScissorRect);
        }
        else
        {
            Renderer->SetScissor(false, {});
        }
        const NativeUiTextureHandle Tex = S.ResolveTexture(Renderer, Cmd.TextureId);
        Renderer->DrawGeometry(Entry.Geometry, OriginX, OriginY, Tex);
    }
    Renderer->SetScissor(false, {});
}

namespace
{
    bool ExtractJsonStringField(std::string_view Json, std::string_view Key, std::string& Out)
    {
        Out.clear();
        const std::string Pattern = "\"" + std::string(Key) + "\":";
        const size_t Pos = Json.find(Pattern);
        if (Pos == std::string_view::npos)
        {
            return false;
        }
        size_t Cursor = Pos + Pattern.size();
        while (Cursor < Json.size() && (Json[Cursor] == ' ' || Json[Cursor] == '\t'))
        {
            ++Cursor;
        }
        if (Cursor >= Json.size() || Json[Cursor] != '"')
        {
            return false;
        }
        ++Cursor;
        while (Cursor < Json.size())
        {
            const char Ch = Json[Cursor++];
            if (Ch == '"')
            {
                return true;
            }
            if (Ch == '\\' && Cursor < Json.size())
            {
                Out.push_back(Json[Cursor++]);
            }
            else
            {
                Out.push_back(Ch);
            }
        }
        Out.clear();
        return false;
    }

    size_t FindMatchingJsonDelimiter(std::string_view Json, size_t OpenPos, char OpenChar, char CloseChar)
    {
        if (OpenPos >= Json.size() || Json[OpenPos] != OpenChar)
        {
            return std::string_view::npos;
        }
        int Depth = 0;
        bool InString = false;
        bool Escaped = false;
        for (size_t Index = OpenPos; Index < Json.size(); ++Index)
        {
            const char Ch = Json[Index];
            if (InString)
            {
                if (Escaped)
                {
                    Escaped = false;
                }
                else if (Ch == '\\')
                {
                    Escaped = true;
                }
                else if (Ch == '"')
                {
                    InString = false;
                }
                continue;
            }
            if (Ch == '"')
            {
                InString = true;
            }
            else if (Ch == OpenChar)
            {
                ++Depth;
            }
            else if (Ch == CloseChar)
            {
                --Depth;
                if (Depth == 0)
                {
                    return Index;
                }
            }
        }
        return std::string_view::npos;
    }

    bool ExtractJsonObjectField(std::string_view Json, std::string_view Key, std::string& Out)
    {
        Out.clear();
        const std::string Pattern = "\"" + std::string(Key) + "\":";
        const size_t Pos = Json.find(Pattern);
        if (Pos == std::string_view::npos)
        {
            return false;
        }
        size_t Cursor = Pos + Pattern.size();
        while (Cursor < Json.size() &&
               (Json[Cursor] == ' ' || Json[Cursor] == '\t' || Json[Cursor] == '\r' || Json[Cursor] == '\n'))
        {
            ++Cursor;
        }
        if (Cursor >= Json.size() || Json[Cursor] != '{')
        {
            return false;
        }
        const size_t ClosePos = FindMatchingJsonDelimiter(Json, Cursor, '{', '}');
        if (ClosePos == std::string_view::npos)
        {
            return false;
        }
        Out.assign(Json.substr(Cursor, ClosePos - Cursor + 1));
        return true;
    }

    std::string OffsetRectField(std::string_view Input, std::string_view FieldPrefix, float OffsetX, float OffsetY)
    {
        if (std::abs(OffsetX) < 0.001f && std::abs(OffsetY) < 0.001f)
        {
            return std::string(Input);
        }
        std::string Output;
        Output.reserve(Input.size() + 64);
        size_t Cursor = 0;
        while (Cursor < Input.size())
        {
            const size_t Match = Input.find(FieldPrefix, Cursor);
            if (Match == std::string_view::npos)
            {
                Output.append(Input.substr(Cursor));
                break;
            }
            const size_t ValueStart = Match + FieldPrefix.size();
            Output.append(Input.substr(Cursor, ValueStart - Cursor));
            const std::string NumberSlice(Input.substr(ValueStart, 32));
            char* EndPtrX = nullptr;
            const float X = std::strtof(NumberSlice.c_str(), &EndPtrX);
            if (!EndPtrX || EndPtrX == NumberSlice.c_str())
            {
                Cursor = ValueStart;
                continue;
            }
            const size_t CommaAfterX = Input.find(",\"y\":", ValueStart);
            if (CommaAfterX == std::string_view::npos || CommaAfterX > ValueStart + 32)
            {
                Cursor = ValueStart;
                continue;
            }
            const size_t YStart = CommaAfterX + 5;
            const size_t YEnd = Input.find_first_of(",}", YStart);
            if (YEnd == std::string_view::npos)
            {
                Cursor = ValueStart;
                continue;
            }
            const float Y = std::strtof(std::string(Input.substr(YStart, YEnd - YStart)).c_str(), nullptr);
            char Formatted[64]{};
            std::snprintf(Formatted, sizeof(Formatted), "%.2f,\"y\":%.2f", X + OffsetX, Y + OffsetY);
            Output.append(Formatted);
            Cursor = YEnd;
        }
        return Output;
    }
}

bool TryParseNativeUiRejection(std::string_view Payload, NativeUiRejection& Out)
{
    size_t Start = 0;
    std::string Parts[5];
    int Count = 0;
    while (Count < 4)
    {
        const size_t Bar = Payload.find('|', Start);
        if (Bar == std::string_view::npos)
        {
            break;
        }
        Parts[Count++] = std::string(Payload.substr(Start, Bar - Start));
        Start = Bar + 1;
    }
    if (Count != 4)
    {
        return false;
    }
    Parts[4] = std::string(Payload.substr(Start));
    Out.Code = std::move(Parts[0]);
    Out.Field = std::move(Parts[1]);
    Out.Expected = std::move(Parts[2]);
    Out.Actual = std::move(Parts[3]);
    Out.Retryable = Parts[4] != "0";
    return !Out.Code.empty();
}

bool ParseAndOffsetNativeUiSnapshot(
    std::string_view RawSnapshotUtf8,
    float OffsetX,
    float OffsetY,
    NativeUiSnapshotParts& Out)
{
    Out = {};
    if (RawSnapshotUtf8.empty())
    {
        return false;
    }
    std::string_view ElementsView;
    if (RawSnapshotUtf8.front() == '[' && RawSnapshotUtf8.back() == ']')
    {
        if (RawSnapshotUtf8.size() <= 2)
        {
            return true;
        }
        ElementsView = RawSnapshotUtf8.substr(1, RawSnapshotUtf8.size() - 2);
    }
    else if (RawSnapshotUtf8.front() == '{')
    {
        const size_t ElementsPos = RawSnapshotUtf8.find("\"elements\":[");
        if (ElementsPos != std::string_view::npos)
        {
            const std::string_view Header = RawSnapshotUtf8.substr(0, ElementsPos);
            ExtractJsonStringField(Header, "focusedElementId", Out.FocusedElementId);
            ExtractJsonStringField(Header, "hoveredElementId", Out.HoveredElementId);
            ExtractJsonStringField(Header, "captureElementId", Out.CaptureElementId);
            const size_t ArrayOpen = ElementsPos + 11;
            const size_t ArrayStart = ArrayOpen + 1;
            const size_t ArrayEnd = FindMatchingJsonDelimiter(RawSnapshotUtf8, ArrayOpen, '[', ']');
            if (ArrayEnd != std::string_view::npos && ArrayEnd >= ArrayStart)
            {
                ElementsView = RawSnapshotUtf8.substr(ArrayStart, ArrayEnd - ArrayStart);
                if (!ExtractJsonObjectField(Header, "interaction", Out.InteractionJson) &&
                    ArrayEnd + 1 < RawSnapshotUtf8.size())
                {
                    const std::string_view Tail = RawSnapshotUtf8.substr(ArrayEnd + 1);
                    ExtractJsonObjectField(Tail, "interaction", Out.InteractionJson);
                }
            }
            else
            {
                ExtractJsonObjectField(Header, "interaction", Out.InteractionJson);
            }
        }
    }
    else
    {
        return false;
    }

    if (!ElementsView.empty())
    {
        std::string Pass1 = OffsetRectField(ElementsView, "\"bounds\":{\"x\":", OffsetX, OffsetY);
        Out.ElementsArrayContent = OffsetRectField(Pass1, "\"clip\":{\"x\":", OffsetX, OffsetY);
    }
    return true;
}
