#pragma once

#ifndef SHARPENGINE_GAME

#include "../RenderCore/Private/NativeUiRenderer.h"

#include <RmlUi/Core/Core.h>
#include <RmlUi/Core/FileInterface.h>
#include <RmlUi/Core/RenderInterface.h>

#include <cstdint>
#include <type_traits>
#include <vector>

class RmlUiRenderAdapter final : public Rml::RenderInterface
{
public:
    explicit RmlUiRenderAdapter(INativeUiRenderer* NativeRenderer)
        : Renderer(NativeRenderer)
    {
    }

    void SetRenderer(INativeUiRenderer* NativeRenderer) { Renderer = NativeRenderer; }

    void ResetState()
    {
        ScissorEnabled = false;
        HasScissorRect = false;
        ScissorRect = {};
    }

    Rml::CompiledGeometryHandle CompileGeometry(
        Rml::Span<const Rml::Vertex> Vertices,
        Rml::Span<const int> Indices) override
    {
        if (!Renderer || Vertices.empty() || Indices.empty())
        {
            return 0;
        }
        static_assert(sizeof(int) == sizeof(int32_t), "RmlUi index type must be 32-bit");
        std::vector<NativeUiVertex> NativeVertices(Vertices.size());
        for (size_t Index = 0; Index < Vertices.size(); ++Index)
        {
            const auto& Src = Vertices[Index];
            auto& Dst = NativeVertices[Index];
            Dst.X = Src.position.x;
            Dst.Y = Src.position.y;
            Dst.U = Src.tex_coord.x;
            Dst.V = Src.tex_coord.y;
            Dst.R = Src.colour[0];
            Dst.G = Src.colour[1];
            Dst.B = Src.colour[2];
            Dst.A = Src.colour[3];
        }
        const auto Handle = Renderer->CompileGeometry(
            NativeVertices.data(),
            static_cast<uint32_t>(NativeVertices.size()),
            reinterpret_cast<const int32_t*>(Indices.data()),
            static_cast<uint32_t>(Indices.size()));
        return static_cast<Rml::CompiledGeometryHandle>(Handle);
    }

    void RenderGeometry(
        Rml::CompiledGeometryHandle Geometry,
        Rml::Vector2f Translation,
        Rml::TextureHandle Texture) override
    {
        if (!Renderer || !Geometry)
        {
            return;
        }
        Renderer->DrawGeometry(
            static_cast<NativeUiGeometryHandle>(Geometry),
            Translation.x,
            Translation.y,
            static_cast<NativeUiTextureHandle>(Texture));
    }

    void ReleaseGeometry(Rml::CompiledGeometryHandle Geometry) override
    {
        if (!Renderer || !Geometry)
        {
            return;
        }
        Renderer->ReleaseGeometry(static_cast<NativeUiGeometryHandle>(Geometry));
    }

    Rml::TextureHandle GenerateTexture(
        Rml::Span<const Rml::byte> Source,
        Rml::Vector2i Dimensions) override
    {
        if (!Renderer || Dimensions.x <= 0 || Dimensions.y <= 0)
        {
            return 0;
        }
        const size_t Expected = static_cast<size_t>(Dimensions.x) * static_cast<size_t>(Dimensions.y) * 4u;
        if (Source.size() != Expected)
        {
            return 0;
        }
        const auto Handle = Renderer->CreateTexture(Source.data(), Dimensions.x, Dimensions.y);
        return static_cast<Rml::TextureHandle>(Handle);
    }

    Rml::TextureHandle LoadTexture(Rml::Vector2i& Dimensions, const Rml::String& Source) override
    {
        if (!Renderer)
        {
            return 0;
        }
        auto* Files = Rml::GetFileInterface();
        if (!Files)
        {
            return 0;
        }
        const auto File = Files->Open(Source);
        if (!File)
        {
            return 0;
        }
        Files->Seek(File, 0, SEEK_END);
        const size_t Size = Files->Tell(File);
        Files->Seek(File, 0, SEEK_SET);
        if (Size < 18)
        {
            Files->Close(File);
            return 0;
        }
        std::vector<uint8_t> Bytes(Size);
        const size_t Read = Files->Read(Bytes.data(), Size, File);
        Files->Close(File);
        if (Read != Size)
        {
            return 0;
        }
        const int32_t Width = static_cast<int32_t>(Bytes[12]) | (static_cast<int32_t>(Bytes[13]) << 8);
        const int32_t Height = static_cast<int32_t>(Bytes[14]) | (static_cast<int32_t>(Bytes[15]) << 8);
        const int32_t Channels = static_cast<int32_t>(Bytes[16]) / 8;
        const size_t Start = 18u + static_cast<size_t>(Bytes[0]);
        if (Bytes[1] != 0 || Bytes[2] != 2 || Width <= 0 || Height <= 0 ||
            (Channels != 3 && Channels != 4) ||
            Start + static_cast<size_t>(Width) * static_cast<size_t>(Height) * static_cast<size_t>(Channels) > Size)
        {
            return 0;
        }
        std::vector<uint8_t> Rgba(static_cast<size_t>(Width) * static_cast<size_t>(Height) * 4u);
        for (int32_t Y = 0; Y < Height; ++Y)
        {
            const int32_t SourceY = (Bytes[17] & 32) != 0 ? Y : (Height - 1 - Y);
            for (int32_t X = 0; X < Width; ++X)
            {
                const int32_t SourceX = (Bytes[17] & 16) != 0 ? (Width - 1 - X) : X;
                const size_t Input = Start + (static_cast<size_t>(SourceY) * Width + SourceX) * Channels;
                const size_t Output = (static_cast<size_t>(Y) * Width + X) * 4u;
                const uint8_t Alpha = Channels == 4 ? Bytes[Input + 3] : 255u;
                Rgba[Output + 0] = static_cast<uint8_t>((static_cast<uint32_t>(Bytes[Input + 2]) * Alpha) / 255u);
                Rgba[Output + 1] = static_cast<uint8_t>((static_cast<uint32_t>(Bytes[Input + 1]) * Alpha) / 255u);
                Rgba[Output + 2] = static_cast<uint8_t>((static_cast<uint32_t>(Bytes[Input + 0]) * Alpha) / 255u);
                Rgba[Output + 3] = Alpha;
            }
        }
        Dimensions = Rml::Vector2i(Width, Height);
        const auto Handle = Renderer->CreateTexture(Rgba.data(), Width, Height);
        return static_cast<Rml::TextureHandle>(Handle);
    }

    void ReleaseTexture(Rml::TextureHandle Texture) override
    {
        if (!Renderer || !Texture)
        {
            return;
        }
        Renderer->ReleaseTexture(static_cast<NativeUiTextureHandle>(Texture));
    }

    void EnableScissorRegion(bool Enable) override
    {
        ScissorEnabled = Enable;
        if (!Renderer)
        {
            return;
        }
        if (!Enable)
        {
            Renderer->SetScissor(false, ScissorRect);
        }
        else if (HasScissorRect)
        {
            Renderer->SetScissor(true, ScissorRect);
        }
    }

    void SetScissorRegion(Rml::Rectanglei Region) override
    {
        if (!Region.Valid())
        {
            HasScissorRect = false;
            if (Renderer)
            {
                Renderer->SetScissor(false, {});
            }
            return;
        }
        ScissorRect.X = Region.Left();
        ScissorRect.Y = Region.Top();
        ScissorRect.Width = Region.Width();
        ScissorRect.Height = Region.Height();
        HasScissorRect = true;
        if (Renderer && ScissorEnabled)
        {
            Renderer->SetScissor(true, ScissorRect);
        }
    }

    void SetTransform(const Rml::Matrix4f* Transform) override
    {
        if (!Renderer)
        {
            return;
        }
        if (!Transform)
        {
            Renderer->SetTransform(nullptr);
            return;
        }
        if constexpr (std::is_same_v<Rml::Matrix4f, Rml::ColumnMajorMatrix4f>)
        {
            Renderer->SetTransform(Transform->data());
        }
        else
        {
            const auto Transposed = Transform->Transpose();
            Renderer->SetTransform(Transposed.data());
        }
    }

private:
    INativeUiRenderer* Renderer = nullptr;
    bool ScissorEnabled = false;
    bool HasScissorRect = false;
    NativeUiScissorRect ScissorRect{};
};

#endif
