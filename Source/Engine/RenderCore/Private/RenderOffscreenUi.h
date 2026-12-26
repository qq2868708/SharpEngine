#pragma once

#include "NativeUiRenderer.h"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <memory>
#include <unordered_map>
#include <vector>

// Deterministic CPU 2D UI rasterizer implementing INativeUiRenderer with zero
// RmlUi or native graphics API dependencies.
class RenderBackend_Offscreen::UiRenderer final : public INativeUiRenderer
{
public:
    explicit UiRenderer(RenderBackend_Offscreen& TargetBackend)
        : Backend(TargetBackend)
    {
        ResetTransform();
    }

    void BeginFrame()
    {
        DrawCalls = 0;
        ScissorEnabled = false;
        Scissor = {};
        ResetTransform();
    }

    NativeUiGeometryHandle CompileGeometry(
        const NativeUiVertex* Vertices,
        uint32_t VertexCount,
        const int32_t* Indices,
        uint32_t IndexCount) override
    {
        if (!Vertices || VertexCount == 0 || !Indices || IndexCount == 0)
        {
            return 0;
        }
        auto Data = std::make_unique<Geometry>();
        Data->Vertices.assign(Vertices, Vertices + VertexCount);
        Data->Indices.assign(Indices, Indices + IndexCount);
        const auto Handle = reinterpret_cast<NativeUiGeometryHandle>(Data.get());
        Geometries.emplace(Handle, std::move(Data));
        return Handle;
    }

    void ReleaseGeometry(NativeUiGeometryHandle Handle) override { Geometries.erase(Handle); }

    NativeUiTextureHandle CreateTexture(
        const uint8_t* PremultipliedRgba,
        int32_t Width,
        int32_t Height) override
    {
        if (!PremultipliedRgba || Width <= 0 || Height <= 0)
        {
            return 0;
        }
        const size_t ByteCount = static_cast<size_t>(Width) * static_cast<size_t>(Height) * 4u;
        auto Image = std::make_unique<Texture>();
        Image->Width = Width;
        Image->Height = Height;
        Image->Pixels.assign(PremultipliedRgba, PremultipliedRgba + ByteCount);
        const auto Handle = reinterpret_cast<NativeUiTextureHandle>(Image.get());
        Textures.emplace(Handle, std::move(Image));
        return Handle;
    }

    void ReleaseTexture(NativeUiTextureHandle Handle) override { Textures.erase(Handle); }

    void SetScissor(bool Enabled, const NativeUiScissorRect& Rect) override
    {
        ScissorEnabled = Enabled;
        Scissor = Rect;
    }

    void SetTransform(const float* Matrix4x4ColMajorOrNull) override
    {
        if (!Matrix4x4ColMajorOrNull)
        {
            ResetTransform();
            return;
        }
        std::memcpy(Transform.data(), Matrix4x4ColMajorOrNull, sizeof(float) * 16u);
        HasTransform = true;
    }

    void DrawGeometry(
        NativeUiGeometryHandle GeometryHandle,
        float TranslateX,
        float TranslateY,
        NativeUiTextureHandle TextureHandle) override
    {
        const auto Found = Geometries.find(GeometryHandle);
        if (Found == Geometries.end())
        {
            return;
        }
        ++DrawCalls;
        const auto TextureFound = Textures.find(TextureHandle);
        const Texture* Image = TextureFound == Textures.end() ? nullptr : TextureFound->second.get();
        auto& Target = Backend.Pixels;
        const BoundsRect Bounds = ClipBounds();
        if (Bounds.Left >= Bounds.Right || Bounds.Top >= Bounds.Bottom)
        {
            return;
        }

        const auto& Data = *Found->second;
        for (size_t Triangle = 0; Triangle + 2 < Data.Indices.size(); Triangle += 3)
        {
            std::array<NativeUiVertex, 3> Vertices{};
            std::array<Point2, 3> Points{};
            bool Valid = true;
            for (int Index = 0; Index < 3; ++Index)
            {
                const int32_t VertexIndex = Data.Indices[Triangle + Index];
                if (VertexIndex < 0 || static_cast<size_t>(VertexIndex) >= Data.Vertices.size())
                {
                    Valid = false;
                    break;
                }
                Vertices[Index] = Data.Vertices[static_cast<size_t>(VertexIndex)];
                const float Px = Vertices[Index].X + TranslateX;
                const float Py = Vertices[Index].Y + TranslateY;
                if (HasTransform)
                {
                    const float Tx = Transform[0] * Px + Transform[4] * Py + Transform[12];
                    const float Ty = Transform[1] * Px + Transform[5] * Py + Transform[13];
                    const float Tw = Transform[3] * Px + Transform[7] * Py + Transform[15];
                    if (!std::isfinite(Tw) || Tw <= 0.0f)
                    {
                        Valid = false;
                        break;
                    }
                    Points[Index] = Point2{ Tx / Tw, Ty / Tw };
                }
                else
                {
                    Points[Index] = Point2{ Px, Py };
                }
                if (!std::isfinite(Points[Index].X) || !std::isfinite(Points[Index].Y))
                {
                    Valid = false;
                    break;
                }
            }
            if (!Valid)
            {
                continue;
            }

            float Area = Edge(Points[0], Points[1], Points[2]);
            if (std::abs(Area) < 1e-6f)
            {
                continue;
            }
            if (Area < 0.0f)
            {
                std::swap(Points[1], Points[2]);
                std::swap(Vertices[1], Vertices[2]);
                Area = -Area;
            }

            const float MinX = (std::min)({ Points[0].X, Points[1].X, Points[2].X });
            const float MaxX = (std::max)({ Points[0].X, Points[1].X, Points[2].X });
            const float MinY = (std::min)({ Points[0].Y, Points[1].Y, Points[2].Y });
            const float MaxY = (std::max)({ Points[0].Y, Points[1].Y, Points[2].Y });

            const int32_t Left = static_cast<int32_t>((std::max)(static_cast<float>(Bounds.Left), std::floor(MinX)));
            const int32_t Right = static_cast<int32_t>((std::min)(static_cast<float>(Bounds.Right), std::ceil(MaxX)));
            const int32_t Top = static_cast<int32_t>((std::max)(static_cast<float>(Bounds.Top), std::floor(MinY)));
            const int32_t Bottom = static_cast<int32_t>((std::min)(static_cast<float>(Bounds.Bottom), std::ceil(MaxY)));

            for (int32_t Y = Top; Y < Bottom; ++Y)
            {
                for (int32_t X = Left; X < Right; ++X)
                {
                    const Point2 P{ static_cast<float>(X) + 0.5f, static_cast<float>(Y) + 0.5f };
                    const float W0 = Edge(Points[1], Points[2], P);
                    const float W1 = Edge(Points[2], Points[0], P);
                    const float W2 = Edge(Points[0], Points[1], P);
                    if (!Covered(W0, Points[1], Points[2]) ||
                        !Covered(W1, Points[2], Points[0]) ||
                        !Covered(W2, Points[0], Points[1]))
                    {
                        continue;
                    }
                    const float B0 = W0 / Area;
                    const float B1 = W1 / Area;
                    const float B2 = W2 / Area;
                    std::array<float, 4> Source =
                    {
                        B0 * Vertices[0].R + B1 * Vertices[1].R + B2 * Vertices[2].R,
                        B0 * Vertices[0].G + B1 * Vertices[1].G + B2 * Vertices[2].G,
                        B0 * Vertices[0].B + B1 * Vertices[1].B + B2 * Vertices[2].B,
                        B0 * Vertices[0].A + B1 * Vertices[1].A + B2 * Vertices[2].A
                    };
                    if (Image)
                    {
                        const float U = B0 * Vertices[0].U + B1 * Vertices[1].U + B2 * Vertices[2].U;
                        const float V = B0 * Vertices[0].V + B1 * Vertices[1].V + B2 * Vertices[2].V;
                        const auto Texel = Sample(*Image, U, V);
                        for (int Channel = 0; Channel < 4; ++Channel)
                        {
                            Source[Channel] *= Texel[Channel] / 255.0f;
                        }
                    }
                    Blend(Target, static_cast<size_t>(Y) * Backend.Width + static_cast<size_t>(X), Source);
                }
            }
        }
    }

    uint32_t DrawCalls = 0;

private:
    struct Point2
    {
        float X = 0.0f;
        float Y = 0.0f;
    };

    struct BoundsRect
    {
        int32_t Left = 0;
        int32_t Top = 0;
        int32_t Right = 0;
        int32_t Bottom = 0;
    };

    struct Geometry
    {
        std::vector<NativeUiVertex> Vertices;
        std::vector<int32_t> Indices;
    };

    struct Texture
    {
        int32_t Width = 0;
        int32_t Height = 0;
        std::vector<uint8_t> Pixels;
    };

    void ResetTransform()
    {
        Transform =
        {
            1.0f, 0.0f, 0.0f, 0.0f,
            0.0f, 1.0f, 0.0f, 0.0f,
            0.0f, 0.0f, 1.0f, 0.0f,
            0.0f, 0.0f, 0.0f, 1.0f
        };
        HasTransform = false;
    }

    BoundsRect ClipBounds() const
    {
        BoundsRect Bounds{};
        Bounds.Left = 0;
        Bounds.Top = 0;
        Bounds.Right = static_cast<int32_t>(Backend.Width);
        Bounds.Bottom = static_cast<int32_t>(Backend.Height);
        if (ScissorEnabled)
        {
            Bounds.Left = (std::max)(Bounds.Left, Scissor.X);
            Bounds.Top = (std::max)(Bounds.Top, Scissor.Y);
            Bounds.Right = (std::min)(Bounds.Right, Scissor.X + Scissor.Width);
            Bounds.Bottom = (std::min)(Bounds.Bottom, Scissor.Y + Scissor.Height);
        }
        return Bounds;
    }

    static uint8_t Byte(float Value)
    {
        return static_cast<uint8_t>(std::lround(std::clamp(Value, 0.0f, 255.0f)));
    }

    static void Blend(std::vector<uint8_t>& Pixels, size_t Pixel, const std::array<float, 4>& Source)
    {
        const float Inverse = 1.0f - Source[3] / 255.0f;
        for (int Channel = 0; Channel < 4; ++Channel)
        {
            const size_t Offset = Pixel * 4u + static_cast<size_t>(Channel);
            Pixels[Offset] = Byte(Source[Channel] + Pixels[Offset] * Inverse);
        }
    }

    static std::array<float, 4> Sample(const Texture& Image, float U, float V)
    {
        const float X = std::clamp(U * Image.Width - 0.5f, 0.0f, static_cast<float>(Image.Width - 1));
        const float Y = std::clamp(V * Image.Height - 0.5f, 0.0f, static_cast<float>(Image.Height - 1));
        const int32_t X0 = static_cast<int32_t>(X);
        const int32_t Y0 = static_cast<int32_t>(Y);
        const int32_t X1 = (std::min)(X0 + 1, Image.Width - 1);
        const int32_t Y1 = (std::min)(Y0 + 1, Image.Height - 1);
        std::array<float, 4> Result{};
        for (int Channel = 0; Channel < 4; ++Channel)
        {
            const float Top = std::lerp(
                static_cast<float>(Image.Pixels[(static_cast<size_t>(Y0) * Image.Width + X0) * 4u + Channel]),
                static_cast<float>(Image.Pixels[(static_cast<size_t>(Y0) * Image.Width + X1) * 4u + Channel]),
                X - X0);
            const float Bottom = std::lerp(
                static_cast<float>(Image.Pixels[(static_cast<size_t>(Y1) * Image.Width + X0) * 4u + Channel]),
                static_cast<float>(Image.Pixels[(static_cast<size_t>(Y1) * Image.Width + X1) * 4u + Channel]),
                X - X0);
            Result[Channel] = std::lerp(Top, Bottom, Y - Y0);
        }
        return Result;
    }

    static float Edge(Point2 A, Point2 B, Point2 P)
    {
        return (B.X - A.X) * (P.Y - A.Y) - (B.Y - A.Y) * (P.X - A.X);
    }

    static bool Covered(float Value, Point2 A, Point2 B)
    {
        return Value > 0.0f || (Value == 0.0f && (B.Y < A.Y || (B.Y == A.Y && B.X > A.X)));
    }

    RenderBackend_Offscreen& Backend;
    std::array<float, 16> Transform{};
    bool HasTransform = false;
    bool ScissorEnabled = false;
    NativeUiScissorRect Scissor{};
    std::unordered_map<NativeUiGeometryHandle, std::unique_ptr<Geometry>> Geometries;
    std::unordered_map<NativeUiTextureHandle, std::unique_ptr<Texture>> Textures;
};
