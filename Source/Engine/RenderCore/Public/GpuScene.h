#pragma once

#include <cstddef>
#include <cstdint>
#include <cstring>
#include <vector>

struct GpuSceneVertex
{
    float Position[3];
    float Normal[3];
    float TexCoord[2];
    float Tangent[4];
    uint32_t BoneIndices[12];
    float BoneWeights[12];
};

struct GpuResourceId
{
    uint64_t High;
    uint64_t Low;
    uint32_t Section;

    bool IsZero() const { return High == 0 && Low == 0 && Section == 0; }

    bool operator==(const GpuResourceId& Other) const
    {
        return High == Other.High && Low == Other.Low && Section == Other.Section;
    }
};

struct GpuMeshUpload
{
    GpuResourceId Resource;
    const GpuSceneVertex* Vertices;
    uint32_t VertexCount;
    uint8_t Skinned;
};

enum class GpuTextureFormat : uint32_t
{
    Rgba8Unorm = 0,
    Rgba8Srgb = 1,
};

enum class GpuTextureWrap : uint32_t
{
    Repeat = 0,
    ClampToEdge = 1,
    MirroredRepeat = 2,
};

enum class GpuTextureFilter : uint32_t
{
    Linear = 0,
    Nearest = 1,
};

struct GpuTextureUpload
{
    GpuResourceId Resource;
    const uint8_t* Pixels;
    uint32_t Width;
    uint32_t Height;
    uint32_t Format;
    uint32_t WrapU;
    uint32_t WrapV;
    uint32_t Filter;
    uint8_t GenerateMipmaps;
    uint8_t Reserved[7];
};

struct GpuDirectionalLight
{
    float Direction[3];
    float ShadowBias;
    float Radiance[3];
    uint32_t CastShadows;
};

struct GpuPointLight
{
    float Position[3];
    float Range;
    float Radiance[3];
    float Padding;
};

struct GpuSpotLight
{
    float Position[3];
    float Range;
    float Direction[3];
    float InnerConeCos;
    float Radiance[3];
    float OuterConeCos;
};

inline constexpr uint32_t MaterialFlagHasAlbedo = 1u << 0;
inline constexpr uint32_t MaterialFlagHasNormal = 1u << 1;
inline constexpr uint32_t MaterialFlagHasMetallicRoughness = 1u << 2;
inline constexpr uint32_t MaterialFlagCastShadow = 1u << 3;
inline constexpr uint32_t MaterialFlagBlendShift = 4u;
inline constexpr uint32_t MaterialFlagBlendMask = 3u << 4;
inline constexpr uint32_t MaterialFlagUnlit = 1u << 6;

inline constexpr uint32_t MaterialBlendOpaque = 0u;
inline constexpr uint32_t MaterialBlendAlphaBlend = 1u;
inline constexpr uint32_t MaterialBlendAdditive = 2u;

inline constexpr uint32_t EnvironmentFlagRenderSkyDome = 1u << 0;
inline constexpr uint32_t EnvironmentFlagFogEnabled = 1u << 1;

inline constexpr uint32_t PostProcessFlagBloomEnabled = 1u << 0;
inline constexpr uint32_t PostProcessFlagSsaoEnabled = 1u << 1;

inline constexpr uint32_t ToneMappingNone = 0u;
inline constexpr uint32_t ToneMappingAcesFilmic = 1u;
inline constexpr uint32_t ToneMappingReinhard = 2u;

struct GpuSceneDraw
{
    GpuResourceId Resource;
    GpuResourceId AlbedoTexture;
    GpuResourceId NormalTexture;
    GpuResourceId MetallicRoughnessTexture;
    float Model[16];
    float Color[4];
    float Metallic;
    float Roughness;
    float NormalScale;
    uint32_t MaterialFlags;
    uint32_t SkinMatrixOffset;
    uint32_t SkinMatrixCount;
    uint32_t Flags;
    uint32_t Padding;
    float EmissiveColor[3];
    float EmissiveIntensity;
};

struct GpuSceneFrame
{
    float ViewportX;
    float ViewportY;
    float ViewportWidth;
    float ViewportHeight;
    float ClientHeight;
    float SkyRadiance[3];
    float CameraPosition[3];
    uint32_t ShadowMapSize;
    float ViewProjection[16];
    float ShadowViewProjection[16];
    const GpuDirectionalLight* Lights;
    uint32_t LightCount;
    uint32_t PointLightCount;
    const GpuPointLight* PointLights;
    const GpuSpotLight* SpotLights;
    uint32_t SpotLightCount;
    uint32_t DrawCount;
    const GpuSceneDraw* Draws;
    const float* SkinMatrices;
    uint32_t SkinMatrixCount;
    uint32_t ShadowEnabled;
    float ShadowNormalBias;
    uint32_t EnvironmentFlags;
    float SkyZenithColor[3];
    float FogStart;
    float SkyHorizonColor[3];
    float FogDensity;
    float SkyGroundColor[3];
    float ReservedEnv0;
    float FogColor[3];
    uint32_t ReservedEnv1;
    uint32_t PostProcessFlags;
    uint32_t ToneMappingMode;
    float Exposure;
    float BloomThreshold;
    float BloomIntensity;
    float BloomRadius;
    float SsaoRadius;
    float SsaoIntensity;
    float SsaoBias;
    float VignetteIntensity;
    float IblIntensity;
    uint32_t ReservedPost0;
};

class GpuSceneFrameStorage
{
public:
    bool Assign(const GpuSceneFrame* Frame)
    {
        if (!Frame || Frame->ViewportWidth <= 0 || Frame->ViewportHeight <= 0 ||
            (Frame->LightCount > 0 && !Frame->Lights) ||
            (Frame->PointLightCount > 0 && !Frame->PointLights) ||
            (Frame->SpotLightCount > 0 && !Frame->SpotLights) ||
            (Frame->DrawCount > 0 && !Frame->Draws) ||
            (Frame->SkinMatrixCount > 0 && !Frame->SkinMatrices))
        {
            Ready = false;
            return false;
        }
        Value = *Frame;
        std::memcpy(ViewProjection, Frame->ViewProjection, sizeof(ViewProjection));
        std::memcpy(ShadowViewProjection, Frame->ShadowViewProjection,
            sizeof(ShadowViewProjection));
        if (Frame->LightCount > 0)
        {
            Lights.assign(Frame->Lights, Frame->Lights + Frame->LightCount);
        }
        else
        {
            Lights.clear();
        }
        if (Frame->PointLightCount > 0)
        {
            PointLights.assign(Frame->PointLights,
                Frame->PointLights + Frame->PointLightCount);
        }
        else
        {
            PointLights.clear();
        }
        if (Frame->SpotLightCount > 0)
        {
            SpotLights.assign(Frame->SpotLights,
                Frame->SpotLights + Frame->SpotLightCount);
        }
        else
        {
            SpotLights.clear();
        }
        if (Frame->DrawCount > 0)
        {
            Draws.assign(Frame->Draws, Frame->Draws + Frame->DrawCount);
        }
        else
        {
            Draws.clear();
        }
        if (Frame->SkinMatrixCount > 0)
        {
            SkinMatrices.assign(Frame->SkinMatrices,
                Frame->SkinMatrices + static_cast<size_t>(Frame->SkinMatrixCount) * 16);
        }
        else
        {
            SkinMatrices.clear();
        }
        Value.Lights = Lights.data();
        Value.PointLights = PointLights.data();
        Value.SpotLights = SpotLights.data();
        Value.Draws = Draws.data();
        Value.SkinMatrices = SkinMatrices.data();
        std::memcpy(Value.ViewProjection, ViewProjection, sizeof(ViewProjection));
        std::memcpy(Value.ShadowViewProjection, ShadowViewProjection,
            sizeof(ShadowViewProjection));
        Ready = true;
        return true;
    }

    const GpuSceneFrame* Get() const { return Ready ? &Value : nullptr; }
    void Clear() { Ready = false; }

private:
    GpuSceneFrame Value{};
    float ViewProjection[16]{};
    float ShadowViewProjection[16]{};
    std::vector<GpuDirectionalLight> Lights;
    std::vector<GpuPointLight> PointLights;
    std::vector<GpuSpotLight> SpotLights;
    std::vector<GpuSceneDraw> Draws;
    std::vector<float> SkinMatrices;
    bool Ready = false;
};

static_assert(sizeof(GpuResourceId) == 24);
static_assert(sizeof(GpuSceneVertex) == 144);
static_assert(offsetof(GpuSceneVertex, TexCoord) == 24);
static_assert(offsetof(GpuSceneVertex, Tangent) == 32);
static_assert(offsetof(GpuSceneVertex, BoneIndices) == 48);
static_assert(offsetof(GpuSceneVertex, BoneWeights) == 96);
static_assert(sizeof(GpuTextureUpload) == 64);
static_assert(offsetof(GpuTextureUpload, Pixels) == 24);
static_assert(offsetof(GpuTextureUpload, Width) == 32);
static_assert(offsetof(GpuTextureUpload, GenerateMipmaps) == 56);
static_assert(sizeof(GpuDirectionalLight) == 32);
static_assert(sizeof(GpuPointLight) == 32);
static_assert(sizeof(GpuSpotLight) == 48);
static_assert(sizeof(GpuSceneDraw) == 224);
static_assert(offsetof(GpuSceneDraw, AlbedoTexture) == 24);
static_assert(offsetof(GpuSceneDraw, NormalTexture) == 48);
static_assert(offsetof(GpuSceneDraw, MetallicRoughnessTexture) == 72);
static_assert(offsetof(GpuSceneDraw, Model) == 96);
static_assert(offsetof(GpuSceneDraw, Color) == 160);
static_assert(offsetof(GpuSceneDraw, Metallic) == 176);
static_assert(offsetof(GpuSceneDraw, SkinMatrixOffset) == 192);
static_assert(offsetof(GpuSceneDraw, EmissiveColor) == 208);
static_assert(offsetof(GpuSceneDraw, EmissiveIntensity) == 220);
static_assert(sizeof(GpuSceneFrame) == 360);
static_assert(offsetof(GpuSceneFrame, SkyRadiance) == 20);
static_assert(offsetof(GpuSceneFrame, CameraPosition) == 32);
static_assert(offsetof(GpuSceneFrame, ShadowMapSize) == 44);
static_assert(offsetof(GpuSceneFrame, ViewProjection) == 48);
static_assert(offsetof(GpuSceneFrame, ShadowViewProjection) == 112);
static_assert(offsetof(GpuSceneFrame, Lights) == 176);
static_assert(offsetof(GpuSceneFrame, PointLights) == 192);
static_assert(offsetof(GpuSceneFrame, SpotLights) == 200);
static_assert(offsetof(GpuSceneFrame, Draws) == 216);
static_assert(offsetof(GpuSceneFrame, SkinMatrices) == 224);
static_assert(offsetof(GpuSceneFrame, ShadowEnabled) == 236);
static_assert(offsetof(GpuSceneFrame, ShadowNormalBias) == 240);
static_assert(offsetof(GpuSceneFrame, EnvironmentFlags) == 244);
static_assert(offsetof(GpuSceneFrame, SkyZenithColor) == 248);
static_assert(offsetof(GpuSceneFrame, FogStart) == 260);
static_assert(offsetof(GpuSceneFrame, SkyHorizonColor) == 264);
static_assert(offsetof(GpuSceneFrame, FogDensity) == 276);
static_assert(offsetof(GpuSceneFrame, SkyGroundColor) == 280);
static_assert(offsetof(GpuSceneFrame, ReservedEnv0) == 292);
static_assert(offsetof(GpuSceneFrame, FogColor) == 296);
static_assert(offsetof(GpuSceneFrame, ReservedEnv1) == 308);
static_assert(offsetof(GpuSceneFrame, PostProcessFlags) == 312);
static_assert(offsetof(GpuSceneFrame, ToneMappingMode) == 316);
static_assert(offsetof(GpuSceneFrame, Exposure) == 320);
static_assert(offsetof(GpuSceneFrame, BloomThreshold) == 324);
static_assert(offsetof(GpuSceneFrame, BloomIntensity) == 328);
static_assert(offsetof(GpuSceneFrame, BloomRadius) == 332);
static_assert(offsetof(GpuSceneFrame, SsaoRadius) == 336);
static_assert(offsetof(GpuSceneFrame, SsaoIntensity) == 340);
static_assert(offsetof(GpuSceneFrame, SsaoBias) == 344);
static_assert(offsetof(GpuSceneFrame, VignetteIntensity) == 348);
static_assert(offsetof(GpuSceneFrame, IblIntensity) == 352);
static_assert(offsetof(GpuSceneFrame, ReservedPost0) == 356);
