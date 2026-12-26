#pragma once

#include <cstdint>

using NativeUiGeometryHandle = uint64_t;
using NativeUiTextureHandle = uint64_t;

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

static_assert(sizeof(NativeUiVertex) == 20, "NativeUiVertex must match managed 20-byte layout");

struct NativeUiScissorRect
{
    int32_t X;
    int32_t Y;
    int32_t Width;
    int32_t Height;
};

class INativeUiRenderer
{
public:
    virtual ~INativeUiRenderer() = default;

    virtual NativeUiGeometryHandle CompileGeometry(
        const NativeUiVertex* Vertices,
        uint32_t VertexCount,
        const int32_t* Indices,
        uint32_t IndexCount) = 0;

    virtual void ReleaseGeometry(NativeUiGeometryHandle Handle) = 0;

    virtual NativeUiTextureHandle CreateTexture(
        const uint8_t* PremultipliedRgba,
        int32_t Width,
        int32_t Height) = 0;

    virtual void ReleaseTexture(NativeUiTextureHandle Handle) = 0;

    virtual void SetScissor(bool Enabled, const NativeUiScissorRect& Rect) = 0;

    virtual void SetTransform(const float* Matrix4x4ColMajorOrNull) { (void)Matrix4x4ColMajorOrNull; }

    virtual void DrawGeometry(
        NativeUiGeometryHandle Geometry,
        float TranslateX,
        float TranslateY,
        NativeUiTextureHandle Texture) = 0;
};
