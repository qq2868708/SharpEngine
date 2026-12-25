#include "GpuSceneRenderer_OpenGL.h"
#include "../../../Logging/EngineLog.h"
#include <RmlUi_Include_GL3.h>
#include <SceneShaders.generated.h>
#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstring>
#include <string>
#include <unordered_map>
#include <vector>

namespace
{
    constexpr uint32_t MaximumDirectionalLights = 8;
    constexpr uint32_t MaximumPointLights = 32;
    constexpr uint32_t MaximumSpotLights = 16;
    constexpr uint32_t MaximumBones = 256;
    constexpr uint32_t MaximumTextureDimension = 8192;
    constexpr uint64_t TextureEvictionFrames = 180;

    uint32_t GetBlendMode(uint32_t MaterialFlags)
    {
        return (MaterialFlags & MaterialFlagBlendMask) >> MaterialFlagBlendShift;
    }

    bool IsTransparentBlendMode(uint32_t BlendMode)
    {
        return BlendMode == MaterialBlendAlphaBlend ||
            BlendMode == MaterialBlendAdditive;
    }

    void SetIdentityMatrix(float Out[16])
    {
        std::memset(Out, 0, sizeof(float) * 16);
        Out[0] = 1.0f;
        Out[5] = 1.0f;
        Out[10] = 1.0f;
        Out[15] = 1.0f;
    }

    bool InvertMatrix4x4(const float Source[16], float Out[16])
    {
        double M[16]{};
        for (int Index = 0; Index < 16; ++Index)
        {
            if (!std::isfinite(Source[Index]))
            {
                SetIdentityMatrix(Out);
                return false;
            }
            M[Index] = static_cast<double>(Source[Index]);
        }

        double Inv[16]{};
        Inv[0] = M[5] * M[10] * M[15] -
            M[5] * M[11] * M[14] -
            M[9] * M[6] * M[15] +
            M[9] * M[7] * M[14] +
            M[13] * M[6] * M[11] -
            M[13] * M[7] * M[10];

        Inv[4] = -M[4] * M[10] * M[15] +
            M[4] * M[11] * M[14] +
            M[8] * M[6] * M[15] -
            M[8] * M[7] * M[14] -
            M[12] * M[6] * M[11] +
            M[12] * M[7] * M[10];

        Inv[8] = M[4] * M[9] * M[15] -
            M[4] * M[11] * M[13] -
            M[8] * M[5] * M[15] +
            M[8] * M[7] * M[13] +
            M[12] * M[5] * M[11] -
            M[12] * M[7] * M[9];

        Inv[12] = -M[4] * M[9] * M[14] +
            M[4] * M[10] * M[13] +
            M[8] * M[5] * M[14] -
            M[8] * M[6] * M[13] -
            M[12] * M[5] * M[10] +
            M[12] * M[6] * M[9];

        Inv[1] = -M[1] * M[10] * M[15] +
            M[1] * M[11] * M[14] +
            M[9] * M[2] * M[15] -
            M[9] * M[3] * M[14] -
            M[13] * M[2] * M[11] +
            M[13] * M[3] * M[10];

        Inv[5] = M[0] * M[10] * M[15] -
            M[0] * M[11] * M[14] -
            M[8] * M[2] * M[15] +
            M[8] * M[3] * M[14] +
            M[12] * M[2] * M[11] -
            M[12] * M[3] * M[10];

        Inv[9] = -M[0] * M[9] * M[15] +
            M[0] * M[11] * M[13] +
            M[8] * M[1] * M[15] -
            M[8] * M[3] * M[13] -
            M[12] * M[1] * M[11] +
            M[12] * M[3] * M[9];

        Inv[13] = M[0] * M[9] * M[14] -
            M[0] * M[10] * M[13] -
            M[8] * M[1] * M[14] +
            M[8] * M[2] * M[13] +
            M[12] * M[1] * M[10] -
            M[12] * M[2] * M[9];

        Inv[2] = M[1] * M[6] * M[15] -
            M[1] * M[7] * M[14] -
            M[5] * M[2] * M[15] +
            M[5] * M[3] * M[14] +
            M[13] * M[2] * M[7] -
            M[13] * M[3] * M[6];

        Inv[6] = -M[0] * M[6] * M[15] +
            M[0] * M[7] * M[14] +
            M[4] * M[2] * M[15] -
            M[4] * M[3] * M[14] -
            M[12] * M[2] * M[7] +
            M[12] * M[3] * M[6];

        Inv[10] = M[0] * M[5] * M[15] -
            M[0] * M[7] * M[13] -
            M[4] * M[1] * M[15] +
            M[4] * M[3] * M[13] +
            M[12] * M[1] * M[7] -
            M[12] * M[3] * M[5];

        Inv[14] = -M[0] * M[5] * M[14] +
            M[0] * M[6] * M[13] +
            M[4] * M[1] * M[14] -
            M[4] * M[2] * M[13] -
            M[12] * M[1] * M[6] +
            M[12] * M[2] * M[5];

        Inv[3] = -M[1] * M[6] * M[11] +
            M[1] * M[7] * M[10] +
            M[5] * M[2] * M[11] -
            M[5] * M[3] * M[10] -
            M[9] * M[2] * M[7] +
            M[9] * M[3] * M[6];

        Inv[7] = M[0] * M[6] * M[11] -
            M[0] * M[7] * M[10] -
            M[4] * M[2] * M[11] +
            M[4] * M[3] * M[10] +
            M[8] * M[2] * M[7] -
            M[8] * M[3] * M[6];

        Inv[11] = -M[0] * M[5] * M[11] +
            M[0] * M[7] * M[9] +
            M[4] * M[1] * M[11] -
            M[4] * M[3] * M[9] -
            M[8] * M[1] * M[7] +
            M[8] * M[3] * M[5];

        Inv[15] = M[0] * M[5] * M[10] -
            M[0] * M[6] * M[9] -
            M[4] * M[1] * M[10] +
            M[4] * M[2] * M[9] +
            M[8] * M[1] * M[6] -
            M[8] * M[2] * M[5];

        const double Det = M[0] * Inv[0] + M[1] * Inv[4] + M[2] * Inv[8] + M[3] * Inv[12];
        if (!std::isfinite(Det) || std::abs(Det) <= 1e-12)
        {
            SetIdentityMatrix(Out);
            return false;
        }
        const double InvDet = 1.0 / Det;
        for (int Index = 0; Index < 16; ++Index)
        {
            Out[Index] = static_cast<float>(Inv[Index] * InvDet);
        }
        return true;
    }

    struct TransparentDrawItem
    {
        const GpuSceneDraw* Draw = nullptr;
        uint32_t OriginalIndex = 0;
        uint32_t BlendMode = MaterialBlendOpaque;
        float DistanceSq = 0.0f;
        bool Skinned = false;
    };

    struct ResourceHash
    {
        size_t operator()(const GpuResourceId& Resource) const
        {
            const size_t First = std::hash<uint64_t>{}(Resource.High);
            const size_t Second = std::hash<uint64_t>{}(Resource.Low);
            const size_t Third = std::hash<uint32_t>{}(Resource.Section);
            return First ^ (Second << 1) ^ (Third << 2);
        }
    };

    struct StaticBatchKey
    {
        GpuResourceId Mesh;
        GpuResourceId Albedo;
        GpuResourceId Normal;
        GpuResourceId MetallicRoughness;

        bool operator==(const StaticBatchKey& Other) const
        {
            return Mesh == Other.Mesh &&
                Albedo == Other.Albedo &&
                Normal == Other.Normal &&
                MetallicRoughness == Other.MetallicRoughness;
        }
    };

    struct StaticBatchKeyHash
    {
        size_t operator()(const StaticBatchKey& Key) const
        {
            const ResourceHash Hasher{};
            size_t Seed = Hasher(Key.Mesh);
            Seed ^= Hasher(Key.Albedo) + 0x9e3779b9u + (Seed << 6) + (Seed >> 2);
            Seed ^= Hasher(Key.Normal) + 0x9e3779b9u + (Seed << 6) + (Seed >> 2);
            Seed ^= Hasher(Key.MetallicRoughness) + 0x9e3779b9u + (Seed << 6) + (Seed >> 2);
            return Seed;
        }
    };

    struct alignas(16) FrameData
    {
        float ViewProjection[16];
        float ShadowViewProjection[16];
        float CameraPosition[4];
        float SkyRadiance[4];
        float ShadowParams[4];
        int32_t Counts[4];
        float DirLightDirections[MaximumDirectionalLights][4];
        float DirLightRadiances[MaximumDirectionalLights][4];
        float PointLightPosRange[MaximumPointLights][4];
        float PointLightRadiances[MaximumPointLights][4];
        float SpotLightPosRange[MaximumSpotLights][4];
        float SpotLightDirInner[MaximumSpotLights][4];
        float SpotLightRadOuter[MaximumSpotLights][4];
        float InverseViewProjection[16];
        float SkyZenith[4];
        float SkyHorizon[4];
        float SkyGround[4];
        float FogColorDensity[4];
        float PostProcessParams0[4];
        float PostProcessParams1[4];
        float PostProcessParams2[4];
        float ViewportParams[4];
    };

    struct InstanceData
    {
        float Model[16];
        float Color[4];
        float Material[4];
        float Emissive[4];
    };

    static_assert(sizeof(FrameData) == 2432);
    static_assert(sizeof(InstanceData) == 112);

    GLenum ToGlWrap(uint32_t Wrap)
    {
        switch (static_cast<GpuTextureWrap>(Wrap))
        {
        case GpuTextureWrap::ClampToEdge:
            return GL_CLAMP_TO_EDGE;
        case GpuTextureWrap::MirroredRepeat:
            return GL_MIRRORED_REPEAT;
        default:
            return GL_REPEAT;
        }
    }

    GLuint CompileShader(GLenum Type, const char* Source)
    {
        const GLuint Shader = glCreateShader(Type);
        glShaderSource(Shader, 1, &Source, nullptr);
        glCompileShader(Shader);
        GLint Compiled = GL_FALSE;
        glGetShaderiv(Shader, GL_COMPILE_STATUS, &Compiled);
        if (Compiled == GL_TRUE)
        {
            return Shader;
        }
        GLint Length = 0;
        glGetShaderiv(Shader, GL_INFO_LOG_LENGTH, &Length);
        std::string Message(static_cast<size_t>((std::max)(Length, 1)), '\0');
        glGetShaderInfoLog(Shader, Length, nullptr, Message.data());
        EngineLog::Error("RenderCore", "OpenGL scene shader compile failed: " + Message);
        glDeleteShader(Shader);
        return 0;
    }

    GLuint LinkProgram(const char* VertexSource, const char* FragmentSource)
    {
        const GLuint Vertex = CompileShader(GL_VERTEX_SHADER, VertexSource);
        const GLuint Fragment = CompileShader(GL_FRAGMENT_SHADER, FragmentSource);
        if (!Vertex || !Fragment)
        {
            if (Vertex)
            {
                glDeleteShader(Vertex);
            }
            if (Fragment)
            {
                glDeleteShader(Fragment);
            }
            return 0;
        }
        const GLuint Program = glCreateProgram();
        glAttachShader(Program, Vertex);
        glAttachShader(Program, Fragment);
        glLinkProgram(Program);
        glDeleteShader(Vertex);
        glDeleteShader(Fragment);
        GLint Linked = GL_FALSE;
        glGetProgramiv(Program, GL_LINK_STATUS, &Linked);
        if (Linked == GL_TRUE)
        {
            return Program;
        }
        GLint Length = 0;
        glGetProgramiv(Program, GL_INFO_LOG_LENGTH, &Length);
        std::string Message(static_cast<size_t>((std::max)(Length, 1)), '\0');
        glGetProgramInfoLog(Program, Length, nullptr, Message.data());
        EngineLog::Error("RenderCore", "OpenGL scene program link failed: " + Message);
        glDeleteProgram(Program);
        return 0;
    }

    GLuint CreateSolidTexture(GLint InternalFormat, const std::array<uint8_t, 4>& Pixel)
    {
        GLuint Handle = 0;
        glGenTextures(1, &Handle);
        if (!Handle)
        {
            return 0;
        }
        glBindTexture(GL_TEXTURE_2D, Handle);
        glPixelStorei(GL_UNPACK_ALIGNMENT, 1);
        glTexImage2D(GL_TEXTURE_2D, 0, InternalFormat, 1, 1, 0,
            GL_RGBA, GL_UNSIGNED_BYTE, Pixel.data());
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_REPEAT);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_REPEAT);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
        return Handle;
    }

    GLuint CreateDefaultShadowTexture()
    {
        GLuint Handle = 0;
        glGenTextures(1, &Handle);
        if (!Handle)
        {
            return 0;
        }
        const float DepthValue = 1.0f;
        glBindTexture(GL_TEXTURE_2D, Handle);
        glPixelStorei(GL_UNPACK_ALIGNMENT, 1);
        glTexImage2D(GL_TEXTURE_2D, 0, GL_DEPTH_COMPONENT24, 1, 1, 0,
            GL_DEPTH_COMPONENT, GL_FLOAT, &DepthValue);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_BORDER);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_BORDER);
        const float BorderColor[4] =
        {
            1.0f, 1.0f, 1.0f, 1.0f
        };
        glTexParameterfv(GL_TEXTURE_2D, GL_TEXTURE_BORDER_COLOR, BorderColor);
        return Handle;
    }

    GLuint CreateDefaultSsaoTexture()
    {
        GLuint Handle = 0;
        glGenTextures(1, &Handle);
        if (!Handle)
        {
            return 0;
        }
        const uint8_t WhitePixel = 255;
        glBindTexture(GL_TEXTURE_2D, Handle);
        glPixelStorei(GL_UNPACK_ALIGNMENT, 1);
        glTexImage2D(GL_TEXTURE_2D, 0, GL_R8, 1, 1, 0,
            GL_RED, GL_UNSIGNED_BYTE, &WhitePixel);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
        return Handle;
    }

    GLuint CreateDefaultBlackHdrTexture()
    {
        GLuint Handle = 0;
        glGenTextures(1, &Handle);
        if (!Handle)
        {
            return 0;
        }
        const float BlackPixel[4] =
        {
            0.0f, 0.0f, 0.0f, 0.0f
        };
        glBindTexture(GL_TEXTURE_2D, Handle);
        glPixelStorei(GL_UNPACK_ALIGNMENT, 1);
        glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA16F, 1, 1, 0,
            GL_RGBA, GL_FLOAT, BlackPixel);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
        return Handle;
    }

    bool CreateColorTarget(uint32_t Width, uint32_t Height, GLint InternalFormat,
        GLenum Format, GLenum Type, GLuint& OutFbo, GLuint& OutTexture)
    {
        glGenFramebuffers(1, &OutFbo);
        glGenTextures(1, &OutTexture);
        if (!OutFbo || !OutTexture)
        {
            return false;
        }
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_2D, OutTexture);
        glTexImage2D(GL_TEXTURE_2D, 0, InternalFormat,
            static_cast<GLsizei>(Width), static_cast<GLsizei>(Height), 0,
            Format, Type, nullptr);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);

        glBindFramebuffer(GL_FRAMEBUFFER, OutFbo);
        glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0,
            GL_TEXTURE_2D, OutTexture, 0);
        glDrawBuffer(GL_COLOR_ATTACHMENT0);
        const GLenum Status = glCheckFramebufferStatus(GL_FRAMEBUFFER);
        if (Status != GL_FRAMEBUFFER_COMPLETE)
        {
            EngineLog::Error("RenderCore", "OpenGL post-process framebuffer incomplete");
            return false;
        }
        return true;
    }

    void SetSamplerUniform(GLuint Program, const char* Name, GLint Unit)
    {
        const GLint Location = glGetUniformLocation(Program, Name);
        if (Location >= 0)
        {
            glUniform1i(Location, Unit);
        }
    }

    uint32_t ClampShadowSize(uint32_t Requested)
    {
        if (Requested == 0)
        {
            return 2048;
        }
        return (std::clamp)(Requested, 512u, 4096u);
    }

    bool BindUniformBlock(GLuint Program, const char* Name, GLuint BindingPoint)
    {
        const GLuint BlockIndex = glGetUniformBlockIndex(Program, Name);
        if (BlockIndex == GL_INVALID_INDEX)
        {
            EngineLog::Error("RenderCore", std::string("OpenGL uniform block unavailable: ") + Name);
            return false;
        }
        glUniformBlockBinding(Program, BlockIndex, BindingPoint);
        return true;
    }

    void ConfigureProgramSamplers(GLuint Program)
    {
        glUseProgram(Program);
        const GLint AlbedoLoc = glGetUniformLocation(Program, "AlbedoMap");
        if (AlbedoLoc >= 0)
        {
            glUniform1i(AlbedoLoc, 0);
        }
        const GLint NormalLoc = glGetUniformLocation(Program, "NormalMap");
        if (NormalLoc >= 0)
        {
            glUniform1i(NormalLoc, 1);
        }
        const GLint MrLoc = glGetUniformLocation(Program, "MetallicRoughnessMap");
        if (MrLoc >= 0)
        {
            glUniform1i(MrLoc, 2);
        }
        const GLint ShadowLoc = glGetUniformLocation(Program, "ShadowMap");
        if (ShadowLoc >= 0)
        {
            glUniform1i(ShadowLoc, 3);
        }
    }
}

struct GpuSceneRenderer_OpenGL::Impl
{
    struct Mesh
    {
        GLuint VertexArray = 0;
        GLuint VertexBuffer = 0;
        uint32_t VertexCount = 0;
        bool Skinned = false;
        uint64_t LastUsedFrame = 0;
    };

    struct Texture
    {
        GLuint Handle = 0;
        uint64_t LastUsedFrame = 0;
    };

    struct PassTargets
    {
        uint32_t Width = 0;
        uint32_t Height = 0;
        uint64_t LastUsedFrame = 0;

        GLuint HdrFbo = 0;
        GLuint HdrColorTexture = 0;
        GLuint HdrDepthTexture = 0;

        GLuint SsaoFbo = 0;
        GLuint SsaoTexture = 0;
        GLuint SsaoBlurTempFbo = 0;
        GLuint SsaoBlurTempTexture = 0;
        GLuint SsaoBlurFbo = 0;
        GLuint SsaoBlurTexture = 0;

        std::array<GLuint, 4> BloomFbos{};
        std::array<GLuint, 4> BloomTextures{};
        std::array<uint32_t, 4> BloomWidths{};
        std::array<uint32_t, 4> BloomHeights{};
    };

    GLuint StaticProgram = 0;
    GLuint SkinnedProgram = 0;
    GLuint ShadowStaticProgram = 0;
    GLuint ShadowSkinnedProgram = 0;
    GLuint SkyProgram = 0;
    GLuint SsaoProgram = 0;
    GLuint SsaoBlurProgram = 0;
    GLuint BloomPrefilterProgram = 0;
    GLuint BloomDownsampleProgram = 0;
    GLuint BloomUpsampleProgram = 0;
    GLuint CompositeProgram = 0;
    GLint SsaoBlurStepLoc = -1;
    GLint BloomPrefilterTexelLoc = -1;
    GLint BloomDownsampleTexelLoc = -1;
    GLint BloomUpsampleTexelLoc = -1;
    GLuint SkyVao = 0;
    GLuint InstanceBuffer = 0;
    GLuint BoneBuffer = 0;
    GLuint FrameBuffer = 0;
    GLuint DefaultWhiteTexture = 0;
    GLuint DefaultNormalTexture = 0;
    GLuint DefaultMetallicRoughnessTexture = 0;
    GLuint DefaultShadowTexture = 0;
    GLuint DefaultSsaoTexture = 0;
    GLuint DefaultBlackHdrTexture = 0;
    GLuint ShadowFbo = 0;
    GLuint ShadowDepthTexture = 0;
    uint32_t ShadowTextureSize = 0;
    uint64_t FrameNumber = 0;
    uint32_t CurrentPass = 0;
    std::vector<PassTargets> PassTargetPool;
    std::unordered_map<GpuResourceId, Mesh, ResourceHash> Meshes;
    std::unordered_map<GpuResourceId, Texture, ResourceHash> Textures;

    void DestroyPassTargets(PassTargets& Target)
    {
        if (Target.HdrFbo)
        {
            glDeleteFramebuffers(1, &Target.HdrFbo);
        }
        if (Target.HdrColorTexture)
        {
            glDeleteTextures(1, &Target.HdrColorTexture);
        }
        if (Target.HdrDepthTexture)
        {
            glDeleteTextures(1, &Target.HdrDepthTexture);
        }
        if (Target.SsaoFbo)
        {
            glDeleteFramebuffers(1, &Target.SsaoFbo);
        }
        if (Target.SsaoTexture)
        {
            glDeleteTextures(1, &Target.SsaoTexture);
        }
        if (Target.SsaoBlurTempFbo)
        {
            glDeleteFramebuffers(1, &Target.SsaoBlurTempFbo);
        }
        if (Target.SsaoBlurTempTexture)
        {
            glDeleteTextures(1, &Target.SsaoBlurTempTexture);
        }
        if (Target.SsaoBlurFbo)
        {
            glDeleteFramebuffers(1, &Target.SsaoBlurFbo);
        }
        if (Target.SsaoBlurTexture)
        {
            glDeleteTextures(1, &Target.SsaoBlurTexture);
        }
        for (uint32_t Mip = 0; Mip < 4; ++Mip)
        {
            if (Target.BloomFbos[Mip])
            {
                glDeleteFramebuffers(1, &Target.BloomFbos[Mip]);
            }
            if (Target.BloomTextures[Mip])
            {
                glDeleteTextures(1, &Target.BloomTextures[Mip]);
            }
        }
        Target = {};
    }

    bool EnsurePassTargets(PassTargets& Target, uint32_t Width, uint32_t Height,
        bool NeedSsao, bool NeedBloom)
    {
        if (Target.Width != Width || Target.Height != Height)
        {
            DestroyPassTargets(Target);
            Target.Width = Width;
            Target.Height = Height;
        }

        if (!Target.HdrFbo)
        {
            glGenFramebuffers(1, &Target.HdrFbo);
            glGenTextures(1, &Target.HdrColorTexture);
            glGenTextures(1, &Target.HdrDepthTexture);
            if (!Target.HdrFbo || !Target.HdrColorTexture || !Target.HdrDepthTexture)
            {
                DestroyPassTargets(Target);
                return false;
            }
            glActiveTexture(GL_TEXTURE0);
            glBindTexture(GL_TEXTURE_2D, Target.HdrColorTexture);
            glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA16F,
                static_cast<GLsizei>(Width), static_cast<GLsizei>(Height), 0,
                GL_RGBA, GL_FLOAT, nullptr);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);

            glBindTexture(GL_TEXTURE_2D, Target.HdrDepthTexture);
            glTexImage2D(GL_TEXTURE_2D, 0, GL_DEPTH_COMPONENT32F,
                static_cast<GLsizei>(Width), static_cast<GLsizei>(Height), 0,
                GL_DEPTH_COMPONENT, GL_FLOAT, nullptr);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);

            glBindFramebuffer(GL_FRAMEBUFFER, Target.HdrFbo);
            glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0,
                GL_TEXTURE_2D, Target.HdrColorTexture, 0);
            glFramebufferTexture2D(GL_FRAMEBUFFER, GL_DEPTH_ATTACHMENT,
                GL_TEXTURE_2D, Target.HdrDepthTexture, 0);
            glDrawBuffer(GL_COLOR_ATTACHMENT0);
            const GLenum Status = glCheckFramebufferStatus(GL_FRAMEBUFFER);
            if (Status != GL_FRAMEBUFFER_COMPLETE)
            {
                EngineLog::Error("RenderCore", "OpenGL HDR scene framebuffer incomplete");
                DestroyPassTargets(Target);
                return false;
            }
        }

        if (NeedSsao && !Target.SsaoFbo)
        {
            const bool SsaoOk =
                CreateColorTarget(Width, Height, GL_R8, GL_RED, GL_UNSIGNED_BYTE,
                    Target.SsaoFbo, Target.SsaoTexture) &&
                CreateColorTarget(Width, Height, GL_R8, GL_RED, GL_UNSIGNED_BYTE,
                    Target.SsaoBlurTempFbo, Target.SsaoBlurTempTexture) &&
                CreateColorTarget(Width, Height, GL_R8, GL_RED, GL_UNSIGNED_BYTE,
                    Target.SsaoBlurFbo, Target.SsaoBlurTexture);
            if (!SsaoOk)
            {
                DestroyPassTargets(Target);
                return false;
            }
        }

        if (NeedBloom && !Target.BloomFbos[0])
        {
            uint32_t MipWidth = Width;
            uint32_t MipHeight = Height;
            for (uint32_t Mip = 0; Mip < 4; ++Mip)
            {
                MipWidth = (std::max)(1u, MipWidth / 2u);
                MipHeight = (std::max)(1u, MipHeight / 2u);
                Target.BloomWidths[Mip] = MipWidth;
                Target.BloomHeights[Mip] = MipHeight;
                const bool MipOk = CreateColorTarget(MipWidth, MipHeight,
                    GL_RGBA16F, GL_RGBA, GL_FLOAT,
                    Target.BloomFbos[Mip], Target.BloomTextures[Mip]);
                if (!MipOk)
                {
                    DestroyPassTargets(Target);
                    return false;
                }
            }
        }

        Target.LastUsedFrame = FrameNumber;
        return true;
    }

    void DestroyMesh(Mesh& Value)
    {
        if (Value.VertexBuffer)
        {
            glDeleteBuffers(1, &Value.VertexBuffer);
        }
        if (Value.VertexArray)
        {
            glDeleteVertexArrays(1, &Value.VertexArray);
        }
        Value = {};
    }

    void DestroyShadowResources()
    {
        if (ShadowFbo)
        {
            glDeleteFramebuffers(1, &ShadowFbo);
        }
        if (ShadowDepthTexture)
        {
            glDeleteTextures(1, &ShadowDepthTexture);
        }
        ShadowFbo = 0;
        ShadowDepthTexture = 0;
        ShadowTextureSize = 0;
    }

    bool EnsureShadowTarget(uint32_t Size)
    {
        if (ShadowFbo && ShadowDepthTexture && ShadowTextureSize == Size)
        {
            return true;
        }
        DestroyShadowResources();
        glGenFramebuffers(1, &ShadowFbo);
        glGenTextures(1, &ShadowDepthTexture);
        if (!ShadowFbo || !ShadowDepthTexture)
        {
            DestroyShadowResources();
            return false;
        }
        glActiveTexture(GL_TEXTURE3);
        glBindTexture(GL_TEXTURE_2D, ShadowDepthTexture);
        glTexImage2D(GL_TEXTURE_2D, 0, GL_DEPTH_COMPONENT24,
            static_cast<GLsizei>(Size), static_cast<GLsizei>(Size), 0,
            GL_DEPTH_COMPONENT, GL_FLOAT, nullptr);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_BORDER);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_BORDER);
        const float BorderColor[4] =
        {
            1.0f, 1.0f, 1.0f, 1.0f
        };
        glTexParameterfv(GL_TEXTURE_2D, GL_TEXTURE_BORDER_COLOR, BorderColor);

        glBindFramebuffer(GL_FRAMEBUFFER, ShadowFbo);
        glFramebufferTexture2D(GL_FRAMEBUFFER, GL_DEPTH_ATTACHMENT,
            GL_TEXTURE_2D, ShadowDepthTexture, 0);
        glDrawBuffer(GL_NONE);
        glReadBuffer(GL_NONE);
        const GLenum Status = glCheckFramebufferStatus(GL_FRAMEBUFFER);
        if (Status != GL_FRAMEBUFFER_COMPLETE)
        {
            EngineLog::Error("RenderCore", "OpenGL shadow framebuffer incomplete");
            DestroyShadowResources();
            return false;
        }
        ShadowTextureSize = Size;
        return true;
    }

    GLuint ResolveTexture(const GpuResourceId& Id, GLuint Fallback, bool& Found)
    {
        Found = false;
        if (Id.IsZero())
        {
            return Fallback;
        }
        auto Iterator = Textures.find(Id);
        if (Iterator == Textures.end())
        {
            return Fallback;
        }
        Iterator->second.LastUsedFrame = FrameNumber;
        Found = true;
        return Iterator->second.Handle;
    }

    uint32_t ComputeEffectiveMaterialFlags(const GpuSceneDraw& Draw,
        GLuint& OutAlbedo, GLuint& OutNormal, GLuint& OutMr)
    {
        bool HasAlbedo = false;
        bool HasNormal = false;
        bool HasMr = false;
        OutAlbedo = ResolveTexture(Draw.AlbedoTexture, DefaultWhiteTexture, HasAlbedo);
        OutNormal = ResolveTexture(Draw.NormalTexture, DefaultNormalTexture, HasNormal);
        OutMr = ResolveTexture(Draw.MetallicRoughnessTexture,
            DefaultMetallicRoughnessTexture, HasMr);
        uint32_t EffectiveFlags = Draw.MaterialFlags;
        if (!HasAlbedo)
        {
            EffectiveFlags &= ~MaterialFlagHasAlbedo;
        }
        if (!HasNormal)
        {
            EffectiveFlags &= ~MaterialFlagHasNormal;
        }
        if (!HasMr)
        {
            EffectiveFlags &= ~MaterialFlagHasMetallicRoughness;
        }
        return EffectiveFlags;
    }

    void BindMaterialTextures(GLuint AlbedoHandle, GLuint NormalHandle, GLuint MrHandle)
    {
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_2D, AlbedoHandle);
        glActiveTexture(GL_TEXTURE1);
        glBindTexture(GL_TEXTURE_2D, NormalHandle);
        glActiveTexture(GL_TEXTURE2);
        glBindTexture(GL_TEXTURE_2D, MrHandle);
    }

    void ConfigureInstanceAttributes()
    {
        glBindBuffer(GL_ARRAY_BUFFER, InstanceBuffer);
        constexpr GLsizei Stride = sizeof(InstanceData);
        for (GLuint Column = 0; Column < 4; ++Column)
        {
            const GLuint Attribute = 4 + Column;
            glEnableVertexAttribArray(Attribute);
            glVertexAttribPointer(Attribute, 4, GL_FLOAT, GL_FALSE, Stride,
                reinterpret_cast<const void*>(sizeof(float) * 4 * Column));
            glVertexAttribDivisor(Attribute, 1);
        }
        glEnableVertexAttribArray(8);
        glVertexAttribPointer(8, 4, GL_FLOAT, GL_FALSE, Stride,
            reinterpret_cast<const void*>(offsetof(InstanceData, Color)));
        glVertexAttribDivisor(8, 1);
        glEnableVertexAttribArray(15);
        glVertexAttribPointer(15, 4, GL_FLOAT, GL_FALSE, Stride,
            reinterpret_cast<const void*>(offsetof(InstanceData, Material)));
        glVertexAttribDivisor(15, 1);
        glEnableVertexAttribArray(2);
        glVertexAttribPointer(2, 4, GL_FLOAT, GL_FALSE, Stride,
            reinterpret_cast<const void*>(offsetof(InstanceData, Emissive)));
        glVertexAttribDivisor(2, 1);
    }
};

GpuSceneRenderer_OpenGL::GpuSceneRenderer_OpenGL() :
    State(std::make_unique<Impl>())
{
}

GpuSceneRenderer_OpenGL::~GpuSceneRenderer_OpenGL()
{
    Shutdown();
}

bool GpuSceneRenderer_OpenGL::Initialize()
{
    GLint PreviousProgram = 0;
    GLint PreviousUniformBuffer = 0;
    GLint PreviousActiveTexture = GL_TEXTURE0;
    GLint PreviousTexture2D = 0;
    GLint PreviousUnpackAlignment = 4;
    glGetIntegerv(GL_CURRENT_PROGRAM, &PreviousProgram);
    glGetIntegerv(GL_UNIFORM_BUFFER_BINDING, &PreviousUniformBuffer);
    glGetIntegerv(GL_ACTIVE_TEXTURE, &PreviousActiveTexture);
    glGetIntegerv(GL_TEXTURE_BINDING_2D, &PreviousTexture2D);
    glGetIntegerv(GL_UNPACK_ALIGNMENT, &PreviousUnpackAlignment);

    State->StaticProgram = LinkProgram(OpenGLSceneStaticVert, OpenGLSceneFrag);
    State->SkinnedProgram = LinkProgram(OpenGLSceneSkinnedVert, OpenGLSceneFrag);
    State->ShadowStaticProgram = LinkProgram(OpenGLShadowStaticVert, OpenGLShadowFrag);
    State->ShadowSkinnedProgram = LinkProgram(OpenGLShadowSkinnedVert, OpenGLShadowFrag);
    State->SkyProgram = LinkProgram(OpenGLSkyDomeVert, OpenGLSkyDomeFrag);
    State->SsaoProgram = LinkProgram(OpenGLPostProcessVert, OpenGLSsaoFrag);
    State->SsaoBlurProgram = LinkProgram(OpenGLPostProcessVert, OpenGLSsaoBlurFrag);
    State->BloomPrefilterProgram = LinkProgram(OpenGLPostProcessVert, OpenGLBloomPrefilterFrag);
    State->BloomDownsampleProgram = LinkProgram(OpenGLPostProcessVert, OpenGLBloomDownsampleFrag);
    State->BloomUpsampleProgram = LinkProgram(OpenGLPostProcessVert, OpenGLBloomUpsampleFrag);
    State->CompositeProgram = LinkProgram(OpenGLPostProcessVert, OpenGLCompositeFrag);
    if (!State->StaticProgram || !State->SkinnedProgram ||
        !State->ShadowStaticProgram || !State->ShadowSkinnedProgram ||
        !State->SkyProgram || !State->SsaoProgram || !State->SsaoBlurProgram ||
        !State->BloomPrefilterProgram || !State->BloomDownsampleProgram ||
        !State->BloomUpsampleProgram || !State->CompositeProgram)
    {
        Shutdown();
        glUseProgram(static_cast<GLuint>(PreviousProgram));
        glBindBuffer(GL_UNIFORM_BUFFER, static_cast<GLuint>(PreviousUniformBuffer));
        glActiveTexture(static_cast<GLenum>(PreviousActiveTexture));
        glBindTexture(GL_TEXTURE_2D, static_cast<GLuint>(PreviousTexture2D));
        glPixelStorei(GL_UNPACK_ALIGNMENT, PreviousUnpackAlignment);
        return false;
    }

    glGenVertexArrays(1, &State->SkyVao);
    glGenBuffers(1, &State->InstanceBuffer);
    glGenBuffers(1, &State->BoneBuffer);
    glGenBuffers(1, &State->FrameBuffer);
    std::vector<float> InitialBones(static_cast<size_t>(MaximumBones) * 16, 0.0f);
    for (uint32_t BoneIndex = 0; BoneIndex < MaximumBones; ++BoneIndex)
    {
        SetIdentityMatrix(InitialBones.data() + static_cast<size_t>(BoneIndex) * 16);
    }
    glBindBuffer(GL_UNIFORM_BUFFER, State->BoneBuffer);
    glBufferData(GL_UNIFORM_BUFFER, MaximumBones * sizeof(float) * 16,
        InitialBones.data(), GL_STREAM_DRAW);
    glBindBuffer(GL_UNIFORM_BUFFER, State->FrameBuffer);
    glBufferData(GL_UNIFORM_BUFFER, sizeof(FrameData), nullptr, GL_STREAM_DRAW);

    const bool BlocksBound =
        BindUniformBlock(State->StaticProgram, "FrameData", 1) &&
        BindUniformBlock(State->SkinnedProgram, "FrameData", 1) &&
        BindUniformBlock(State->SkinnedProgram, "BonePalette", 0) &&
        BindUniformBlock(State->ShadowStaticProgram, "FrameData", 1) &&
        BindUniformBlock(State->ShadowSkinnedProgram, "FrameData", 1) &&
        BindUniformBlock(State->ShadowSkinnedProgram, "BonePalette", 0) &&
        BindUniformBlock(State->SkyProgram, "FrameData", 1) &&
        BindUniformBlock(State->SsaoProgram, "FrameData", 1) &&
        BindUniformBlock(State->BloomPrefilterProgram, "FrameData", 1) &&
        BindUniformBlock(State->BloomUpsampleProgram, "FrameData", 1) &&
        BindUniformBlock(State->CompositeProgram, "FrameData", 1);

    ConfigureProgramSamplers(State->StaticProgram);
    ConfigureProgramSamplers(State->SkinnedProgram);

    glUseProgram(State->SsaoProgram);
    SetSamplerUniform(State->SsaoProgram, "SceneDepth", 0);

    glUseProgram(State->SsaoBlurProgram);
    SetSamplerUniform(State->SsaoBlurProgram, "AoInput", 0);
    SetSamplerUniform(State->SsaoBlurProgram, "SceneDepth", 1);
    State->SsaoBlurStepLoc = glGetUniformLocation(State->SsaoBlurProgram, "BlurStep");

    glUseProgram(State->BloomPrefilterProgram);
    SetSamplerUniform(State->BloomPrefilterProgram, "SourceTexture", 0);
    State->BloomPrefilterTexelLoc = glGetUniformLocation(
        State->BloomPrefilterProgram, "SrcTexelSize");

    glUseProgram(State->BloomDownsampleProgram);
    SetSamplerUniform(State->BloomDownsampleProgram, "SourceTexture", 0);
    State->BloomDownsampleTexelLoc = glGetUniformLocation(
        State->BloomDownsampleProgram, "SrcTexelSize");

    glUseProgram(State->BloomUpsampleProgram);
    SetSamplerUniform(State->BloomUpsampleProgram, "SourceTexture", 0);
    State->BloomUpsampleTexelLoc = glGetUniformLocation(
        State->BloomUpsampleProgram, "SrcTexelSize");

    glUseProgram(State->CompositeProgram);
    SetSamplerUniform(State->CompositeProgram, "HdrScene", 0);
    SetSamplerUniform(State->CompositeProgram, "SceneDepth", 1);
    SetSamplerUniform(State->CompositeProgram, "SsaoMap", 2);
    SetSamplerUniform(State->CompositeProgram, "BloomMap", 3);

    glActiveTexture(GL_TEXTURE0);
    State->DefaultWhiteTexture = CreateSolidTexture(GL_SRGB8_ALPHA8,
        {255, 255, 255, 255});
    State->DefaultNormalTexture = CreateSolidTexture(GL_RGBA8,
        {128, 128, 255, 255});
    State->DefaultMetallicRoughnessTexture = CreateSolidTexture(GL_RGBA8,
        {255, 255, 255, 255});
    State->DefaultShadowTexture = CreateDefaultShadowTexture();
    State->DefaultSsaoTexture = CreateDefaultSsaoTexture();
    State->DefaultBlackHdrTexture = CreateDefaultBlackHdrTexture();

    glUseProgram(static_cast<GLuint>(PreviousProgram));
    glBindBuffer(GL_UNIFORM_BUFFER, static_cast<GLuint>(PreviousUniformBuffer));
    glActiveTexture(static_cast<GLenum>(PreviousActiveTexture));
    glBindTexture(GL_TEXTURE_2D, static_cast<GLuint>(PreviousTexture2D));
    glPixelStorei(GL_UNPACK_ALIGNMENT, PreviousUnpackAlignment);

    const bool Ready = BlocksBound &&
        State->SkyVao != 0 &&
        State->InstanceBuffer != 0 &&
        State->BoneBuffer != 0 &&
        State->FrameBuffer != 0 &&
        State->DefaultWhiteTexture != 0 &&
        State->DefaultNormalTexture != 0 &&
        State->DefaultMetallicRoughnessTexture != 0 &&
        State->DefaultShadowTexture != 0 &&
        State->DefaultSsaoTexture != 0 &&
        State->DefaultBlackHdrTexture != 0;
    if (!Ready)
    {
        Shutdown();
        return false;
    }
    return true;
}

void GpuSceneRenderer_OpenGL::Shutdown()
{
    if (!State)
    {
        return;
    }
    for (auto& Pair : State->Meshes)
    {
        State->DestroyMesh(Pair.second);
    }
    State->Meshes.clear();
    for (auto& Pair : State->Textures)
    {
        if (Pair.second.Handle)
        {
            glDeleteTextures(1, &Pair.second.Handle);
        }
    }
    State->Textures.clear();
    for (auto& Target : State->PassTargetPool)
    {
        State->DestroyPassTargets(Target);
    }
    State->PassTargetPool.clear();
    State->DestroyShadowResources();
    if (State->DefaultWhiteTexture)
    {
        glDeleteTextures(1, &State->DefaultWhiteTexture);
    }
    if (State->DefaultNormalTexture)
    {
        glDeleteTextures(1, &State->DefaultNormalTexture);
    }
    if (State->DefaultMetallicRoughnessTexture)
    {
        glDeleteTextures(1, &State->DefaultMetallicRoughnessTexture);
    }
    if (State->DefaultShadowTexture)
    {
        glDeleteTextures(1, &State->DefaultShadowTexture);
    }
    if (State->DefaultSsaoTexture)
    {
        glDeleteTextures(1, &State->DefaultSsaoTexture);
    }
    if (State->DefaultBlackHdrTexture)
    {
        glDeleteTextures(1, &State->DefaultBlackHdrTexture);
    }
    if (State->InstanceBuffer)
    {
        glDeleteBuffers(1, &State->InstanceBuffer);
    }
    if (State->BoneBuffer)
    {
        glDeleteBuffers(1, &State->BoneBuffer);
    }
    if (State->FrameBuffer)
    {
        glDeleteBuffers(1, &State->FrameBuffer);
    }
    if (State->StaticProgram)
    {
        glDeleteProgram(State->StaticProgram);
    }
    if (State->SkinnedProgram)
    {
        glDeleteProgram(State->SkinnedProgram);
    }
    if (State->ShadowStaticProgram)
    {
        glDeleteProgram(State->ShadowStaticProgram);
    }
    if (State->ShadowSkinnedProgram)
    {
        glDeleteProgram(State->ShadowSkinnedProgram);
    }
    if (State->SkyProgram)
    {
        glDeleteProgram(State->SkyProgram);
    }
    if (State->SsaoProgram)
    {
        glDeleteProgram(State->SsaoProgram);
    }
    if (State->SsaoBlurProgram)
    {
        glDeleteProgram(State->SsaoBlurProgram);
    }
    if (State->BloomPrefilterProgram)
    {
        glDeleteProgram(State->BloomPrefilterProgram);
    }
    if (State->BloomDownsampleProgram)
    {
        glDeleteProgram(State->BloomDownsampleProgram);
    }
    if (State->BloomUpsampleProgram)
    {
        glDeleteProgram(State->BloomUpsampleProgram);
    }
    if (State->CompositeProgram)
    {
        glDeleteProgram(State->CompositeProgram);
    }
    if (State->SkyVao)
    {
        glDeleteVertexArrays(1, &State->SkyVao);
    }
    State->DefaultWhiteTexture = 0;
    State->DefaultNormalTexture = 0;
    State->DefaultMetallicRoughnessTexture = 0;
    State->DefaultShadowTexture = 0;
    State->DefaultSsaoTexture = 0;
    State->DefaultBlackHdrTexture = 0;
    State->InstanceBuffer = 0;
    State->BoneBuffer = 0;
    State->FrameBuffer = 0;
    State->StaticProgram = 0;
    State->SkinnedProgram = 0;
    State->ShadowStaticProgram = 0;
    State->ShadowSkinnedProgram = 0;
    State->SkyProgram = 0;
    State->SsaoProgram = 0;
    State->SsaoBlurProgram = 0;
    State->BloomPrefilterProgram = 0;
    State->BloomDownsampleProgram = 0;
    State->BloomUpsampleProgram = 0;
    State->CompositeProgram = 0;
    State->SsaoBlurStepLoc = -1;
    State->BloomPrefilterTexelLoc = -1;
    State->BloomDownsampleTexelLoc = -1;
    State->BloomUpsampleTexelLoc = -1;
    State->SkyVao = 0;
    State->CurrentPass = 0;
}

void GpuSceneRenderer_OpenGL::BeginFrame()
{
    if (!State)
    {
        return;
    }
    ++State->FrameNumber;
    State->CurrentPass = 0;
    while (!State->PassTargetPool.empty())
    {
        auto& Back = State->PassTargetPool.back();
        if (State->FrameNumber > Back.LastUsedFrame + 60)
        {
            State->DestroyPassTargets(Back);
            State->PassTargetPool.pop_back();
        }
        else
        {
            break;
        }
    }
    for (auto Iterator = State->Meshes.begin(); Iterator != State->Meshes.end();)
    {
        if (State->FrameNumber > Iterator->second.LastUsedFrame + 3)
        {
            State->DestroyMesh(Iterator->second);
            Iterator = State->Meshes.erase(Iterator);
        }
        else
        {
            ++Iterator;
        }
    }
    for (auto Iterator = State->Textures.begin(); Iterator != State->Textures.end();)
    {
        if (State->FrameNumber > Iterator->second.LastUsedFrame + TextureEvictionFrames)
        {
            if (Iterator->second.Handle)
            {
                glDeleteTextures(1, &Iterator->second.Handle);
            }
            Iterator = State->Textures.erase(Iterator);
        }
        else
        {
            ++Iterator;
        }
    }
}

bool GpuSceneRenderer_OpenGL::EnsureMesh(const GpuMeshUpload* Upload)
{
    if (!IsReady() || !Upload || !Upload->Vertices || Upload->VertexCount == 0)
    {
        return false;
    }
    auto Existing = State->Meshes.find(Upload->Resource);
    if (Existing != State->Meshes.end())
    {
        Existing->second.LastUsedFrame = State->FrameNumber;
        return true;
    }

    GLint PreviousVertexArray = 0;
    GLint PreviousArrayBuffer = 0;
    glGetIntegerv(GL_VERTEX_ARRAY_BINDING, &PreviousVertexArray);
    glGetIntegerv(GL_ARRAY_BUFFER_BINDING, &PreviousArrayBuffer);

    Impl::Mesh Mesh{};
    Mesh.VertexCount = Upload->VertexCount;
    Mesh.Skinned = Upload->Skinned != 0;
    Mesh.LastUsedFrame = State->FrameNumber;
    glGenVertexArrays(1, &Mesh.VertexArray);
    glGenBuffers(1, &Mesh.VertexBuffer);
    if (!Mesh.VertexArray || !Mesh.VertexBuffer)
    {
        State->DestroyMesh(Mesh);
        glBindVertexArray(static_cast<GLuint>(PreviousVertexArray));
        glBindBuffer(GL_ARRAY_BUFFER, static_cast<GLuint>(PreviousArrayBuffer));
        return false;
    }

    glBindVertexArray(Mesh.VertexArray);
    glBindBuffer(GL_ARRAY_BUFFER, Mesh.VertexBuffer);
    glBufferData(GL_ARRAY_BUFFER,
        static_cast<GLsizeiptr>(sizeof(GpuSceneVertex) * Upload->VertexCount),
        Upload->Vertices, GL_STATIC_DRAW);
    glEnableVertexAttribArray(0);
    glVertexAttribPointer(0, 3, GL_FLOAT, GL_FALSE, sizeof(GpuSceneVertex),
        reinterpret_cast<const void*>(offsetof(GpuSceneVertex, Position)));
    glEnableVertexAttribArray(1);
    glVertexAttribPointer(1, 3, GL_FLOAT, GL_FALSE, sizeof(GpuSceneVertex),
        reinterpret_cast<const void*>(offsetof(GpuSceneVertex, Normal)));
    if (Mesh.Skinned)
    {
        glEnableVertexAttribArray(2);
        glVertexAttribIPointer(2, 4, GL_UNSIGNED_INT, sizeof(GpuSceneVertex),
            reinterpret_cast<const void*>(offsetof(GpuSceneVertex, BoneIndices)));
        glEnableVertexAttribArray(3);
        glVertexAttribPointer(3, 4, GL_FLOAT, GL_FALSE, sizeof(GpuSceneVertex),
            reinterpret_cast<const void*>(offsetof(GpuSceneVertex, BoneWeights)));
        for (GLuint Group = 1; Group < 3; ++Group)
        {
            const GLuint IndexAttribute = 9 + (Group - 1) * 2;
            const GLuint WeightAttribute = IndexAttribute + 1;
            glEnableVertexAttribArray(IndexAttribute);
            glVertexAttribIPointer(IndexAttribute, 4, GL_UNSIGNED_INT,
                sizeof(GpuSceneVertex), reinterpret_cast<const void*>(
                    offsetof(GpuSceneVertex, BoneIndices) + Group * 4 * sizeof(uint32_t)));
            glEnableVertexAttribArray(WeightAttribute);
            glVertexAttribPointer(WeightAttribute, 4, GL_FLOAT, GL_FALSE,
                sizeof(GpuSceneVertex), reinterpret_cast<const void*>(
                    offsetof(GpuSceneVertex, BoneWeights) + Group * 4 * sizeof(float)));
        }
    }
    glEnableVertexAttribArray(13);
    glVertexAttribPointer(13, 2, GL_FLOAT, GL_FALSE, sizeof(GpuSceneVertex),
        reinterpret_cast<const void*>(offsetof(GpuSceneVertex, TexCoord)));
    glEnableVertexAttribArray(14);
    glVertexAttribPointer(14, 4, GL_FLOAT, GL_FALSE, sizeof(GpuSceneVertex),
        reinterpret_cast<const void*>(offsetof(GpuSceneVertex, Tangent)));

    glBindVertexArray(static_cast<GLuint>(PreviousVertexArray));
    glBindBuffer(GL_ARRAY_BUFFER, static_cast<GLuint>(PreviousArrayBuffer));

    State->Meshes.emplace(Upload->Resource, Mesh);
    return glGetError() == GL_NO_ERROR;
}

bool GpuSceneRenderer_OpenGL::EnsureTexture(const GpuTextureUpload* Upload)
{
    if (!IsReady() || !Upload || Upload->Resource.IsZero() || !Upload->Pixels ||
        Upload->Width == 0 || Upload->Height == 0 ||
        Upload->Width > MaximumTextureDimension ||
        Upload->Height > MaximumTextureDimension)
    {
        return false;
    }
    auto Existing = State->Textures.find(Upload->Resource);
    if (Existing != State->Textures.end())
    {
        Existing->second.LastUsedFrame = State->FrameNumber;
        return true;
    }

    GLint PreviousActiveTexture = GL_TEXTURE0;
    GLint PreviousTexture2D = 0;
    GLint PreviousUnpackAlignment = 4;
    glGetIntegerv(GL_ACTIVE_TEXTURE, &PreviousActiveTexture);
    glGetIntegerv(GL_TEXTURE_BINDING_2D, &PreviousTexture2D);
    glGetIntegerv(GL_UNPACK_ALIGNMENT, &PreviousUnpackAlignment);

    GLuint Handle = 0;
    glGenTextures(1, &Handle);
    if (!Handle)
    {
        glActiveTexture(static_cast<GLenum>(PreviousActiveTexture));
        glBindTexture(GL_TEXTURE_2D, static_cast<GLuint>(PreviousTexture2D));
        glPixelStorei(GL_UNPACK_ALIGNMENT, PreviousUnpackAlignment);
        return false;
    }

    glActiveTexture(GL_TEXTURE0);
    glBindTexture(GL_TEXTURE_2D, Handle);
    glPixelStorei(GL_UNPACK_ALIGNMENT, 1);

    const GLint InternalFormat =
        static_cast<GpuTextureFormat>(Upload->Format) == GpuTextureFormat::Rgba8Srgb
        ? GL_SRGB8_ALPHA8
        : GL_RGBA8;
    glTexImage2D(GL_TEXTURE_2D, 0, InternalFormat,
        static_cast<GLsizei>(Upload->Width),
        static_cast<GLsizei>(Upload->Height),
        0, GL_RGBA, GL_UNSIGNED_BYTE, Upload->Pixels);

    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S,
        static_cast<GLint>(ToGlWrap(Upload->WrapU)));
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T,
        static_cast<GLint>(ToGlWrap(Upload->WrapV)));

    const bool Nearest =
        static_cast<GpuTextureFilter>(Upload->Filter) == GpuTextureFilter::Nearest;
    if (Upload->GenerateMipmaps != 0)
    {
        glGenerateMipmap(GL_TEXTURE_2D);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER,
            Nearest ? GL_NEAREST_MIPMAP_NEAREST : GL_LINEAR_MIPMAP_LINEAR);
    }
    else
    {
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER,
            Nearest ? GL_NEAREST : GL_LINEAR);
    }
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER,
        Nearest ? GL_NEAREST : GL_LINEAR);

    const GLenum Error = glGetError();
    glActiveTexture(static_cast<GLenum>(PreviousActiveTexture));
    glBindTexture(GL_TEXTURE_2D, static_cast<GLuint>(PreviousTexture2D));
    glPixelStorei(GL_UNPACK_ALIGNMENT, PreviousUnpackAlignment);

    if (Error != GL_NO_ERROR)
    {
        glDeleteTextures(1, &Handle);
        return false;
    }

    Impl::Texture Entry{};
    Entry.Handle = Handle;
    Entry.LastUsedFrame = State->FrameNumber;
    State->Textures.emplace(Upload->Resource, Entry);
    return true;
}

bool GpuSceneRenderer_OpenGL::Render(const GpuSceneFrame* Frame)
{
    if (!IsReady() || !Frame)
    {
        return false;
    }
    const GLint ViewportX = static_cast<GLint>(Frame->ViewportX);
    const GLint ViewportY = static_cast<GLint>(Frame->ClientHeight -
        Frame->ViewportY - Frame->ViewportHeight);
    const GLsizei ViewportWidth = static_cast<GLsizei>(Frame->ViewportWidth);
    const GLsizei ViewportHeight = static_cast<GLsizei>(Frame->ViewportHeight);
    if (ViewportWidth <= 0 || ViewportHeight <= 0)
    {
        return false;
    }
    for (uint32_t Index = 0; Index < Frame->DrawCount; ++Index)
    {
        const auto& Draw = Frame->Draws[Index];
        auto MeshIterator = State->Meshes.find(Draw.Resource);
        if (MeshIterator == State->Meshes.end())
        {
            return false;
        }
        if (MeshIterator->second.Skinned &&
            (Draw.SkinMatrixCount > MaximumBones ||
             Draw.SkinMatrixOffset + Draw.SkinMatrixCount > Frame->SkinMatrixCount))
        {
            return false;
        }
    }

    GLint PreviousProgram = 0;
    GLint PreviousVertexArray = 0;
    GLint PreviousArrayBuffer = 0;
    GLint PreviousUniformBuffer = 0;
    GLint PreviousDrawFramebuffer = 0;
    GLint PreviousReadFramebuffer = 0;
    GLint PreviousActiveTexture = GL_TEXTURE0;
    std::array<GLint, 4> PreviousTextures{};
    GLint PreviousViewport[4]{};
    GLint PreviousScissor[4]{};
    GLfloat PreviousClearColor[4]{};
    GLboolean PreviousDepthMask = GL_TRUE;
    GLint PreviousDepthFunc = GL_LESS;
    GLint PreviousBlendSrcRgb = GL_ONE;
    GLint PreviousBlendDstRgb = GL_ZERO;
    GLint PreviousBlendSrcAlpha = GL_ONE;
    GLint PreviousBlendDstAlpha = GL_ZERO;
    GLint PreviousBlendEqRgb = GL_FUNC_ADD;
    GLint PreviousBlendEqAlpha = GL_FUNC_ADD;
    glGetIntegerv(GL_CURRENT_PROGRAM, &PreviousProgram);
    glGetIntegerv(GL_VERTEX_ARRAY_BINDING, &PreviousVertexArray);
    glGetIntegerv(GL_ARRAY_BUFFER_BINDING, &PreviousArrayBuffer);
    glGetIntegerv(GL_UNIFORM_BUFFER_BINDING, &PreviousUniformBuffer);
    glGetIntegerv(GL_DRAW_FRAMEBUFFER_BINDING, &PreviousDrawFramebuffer);
    glGetIntegerv(GL_READ_FRAMEBUFFER_BINDING, &PreviousReadFramebuffer);
    glGetIntegerv(GL_ACTIVE_TEXTURE, &PreviousActiveTexture);
    for (uint32_t Unit = 0; Unit < 4; ++Unit)
    {
        glActiveTexture(GL_TEXTURE0 + Unit);
        glGetIntegerv(GL_TEXTURE_BINDING_2D, &PreviousTextures[Unit]);
    }
    glGetIntegerv(GL_VIEWPORT, PreviousViewport);
    glGetIntegerv(GL_SCISSOR_BOX, PreviousScissor);
    glGetFloatv(GL_COLOR_CLEAR_VALUE, PreviousClearColor);
    glGetBooleanv(GL_DEPTH_WRITEMASK, &PreviousDepthMask);
    glGetIntegerv(GL_DEPTH_FUNC, &PreviousDepthFunc);
    glGetIntegerv(GL_BLEND_SRC_RGB, &PreviousBlendSrcRgb);
    glGetIntegerv(GL_BLEND_DST_RGB, &PreviousBlendDstRgb);
    glGetIntegerv(GL_BLEND_SRC_ALPHA, &PreviousBlendSrcAlpha);
    glGetIntegerv(GL_BLEND_DST_ALPHA, &PreviousBlendDstAlpha);
    glGetIntegerv(GL_BLEND_EQUATION_RGB, &PreviousBlendEqRgb);
    glGetIntegerv(GL_BLEND_EQUATION_ALPHA, &PreviousBlendEqAlpha);
    const GLboolean DepthEnabled = glIsEnabled(GL_DEPTH_TEST);
    const GLboolean BlendEnabled = glIsEnabled(GL_BLEND);
    const GLboolean StencilEnabled = glIsEnabled(GL_STENCIL_TEST);
    const GLboolean ScissorEnabled = glIsEnabled(GL_SCISSOR_TEST);
    const GLboolean CullEnabled = glIsEnabled(GL_CULL_FACE);
    const GLboolean PolygonOffsetFillEnabled = glIsEnabled(GL_POLYGON_OFFSET_FILL);

    auto RestoreGlState = [&]()
    {
        glBindFramebuffer(GL_DRAW_FRAMEBUFFER,
            static_cast<GLuint>(PreviousDrawFramebuffer));
        glBindFramebuffer(GL_READ_FRAMEBUFFER,
            static_cast<GLuint>(PreviousReadFramebuffer));
        for (uint32_t Unit = 0; Unit < 4; ++Unit)
        {
            glActiveTexture(GL_TEXTURE0 + Unit);
            glBindTexture(GL_TEXTURE_2D, static_cast<GLuint>(PreviousTextures[Unit]));
        }
        glActiveTexture(static_cast<GLenum>(PreviousActiveTexture));
        glUseProgram(static_cast<GLuint>(PreviousProgram));
        glBindVertexArray(static_cast<GLuint>(PreviousVertexArray));
        glBindBuffer(GL_ARRAY_BUFFER, static_cast<GLuint>(PreviousArrayBuffer));
        glBindBuffer(GL_UNIFORM_BUFFER, static_cast<GLuint>(PreviousUniformBuffer));
        glViewport(PreviousViewport[0], PreviousViewport[1], PreviousViewport[2],
            PreviousViewport[3]);
        glScissor(PreviousScissor[0], PreviousScissor[1], PreviousScissor[2],
            PreviousScissor[3]);
        glClearColor(PreviousClearColor[0], PreviousClearColor[1],
            PreviousClearColor[2], PreviousClearColor[3]);
        glDepthMask(PreviousDepthMask);
        glDepthFunc(static_cast<GLenum>(PreviousDepthFunc));
        glBlendFuncSeparate(static_cast<GLenum>(PreviousBlendSrcRgb),
            static_cast<GLenum>(PreviousBlendDstRgb),
            static_cast<GLenum>(PreviousBlendSrcAlpha),
            static_cast<GLenum>(PreviousBlendDstAlpha));
        glBlendEquationSeparate(static_cast<GLenum>(PreviousBlendEqRgb),
            static_cast<GLenum>(PreviousBlendEqAlpha));
        if (DepthEnabled)
        {
            glEnable(GL_DEPTH_TEST);
        }
        else
        {
            glDisable(GL_DEPTH_TEST);
        }
        if (BlendEnabled)
        {
            glEnable(GL_BLEND);
        }
        else
        {
            glDisable(GL_BLEND);
        }
        if (StencilEnabled)
        {
            glEnable(GL_STENCIL_TEST);
        }
        else
        {
            glDisable(GL_STENCIL_TEST);
        }
        if (ScissorEnabled)
        {
            glEnable(GL_SCISSOR_TEST);
        }
        else
        {
            glDisable(GL_SCISSOR_TEST);
        }
        if (CullEnabled)
        {
            glEnable(GL_CULL_FACE);
        }
        else
        {
            glDisable(GL_CULL_FACE);
        }
        if (PolygonOffsetFillEnabled)
        {
            glEnable(GL_POLYGON_OFFSET_FILL);
        }
        else
        {
            glDisable(GL_POLYGON_OFFSET_FILL);
        }
    };

    const uint32_t TargetWidth = static_cast<uint32_t>(ViewportWidth);
    const uint32_t TargetHeight = static_cast<uint32_t>(ViewportHeight);
    const bool PostBloomEnabled = (Frame->PostProcessFlags & PostProcessFlagBloomEnabled) != 0;
    const bool PostSsaoEnabled = (Frame->PostProcessFlags & PostProcessFlagSsaoEnabled) != 0;

    const uint32_t PassIndex = State->CurrentPass++;
    if (State->PassTargetPool.size() <= PassIndex)
    {
        State->PassTargetPool.resize(static_cast<size_t>(PassIndex) + 1);
    }
    auto& Target = State->PassTargetPool[PassIndex];
    if (!State->EnsurePassTargets(Target, TargetWidth, TargetHeight,
        PostSsaoEnabled, PostBloomEnabled))
    {
        RestoreGlState();
        return false;
    }

    FrameData UniformFrame{};
    std::memcpy(UniformFrame.ViewProjection, Frame->ViewProjection,
        sizeof(UniformFrame.ViewProjection));
    std::memcpy(UniformFrame.ShadowViewProjection, Frame->ShadowViewProjection,
        sizeof(UniformFrame.ShadowViewProjection));
    std::memcpy(UniformFrame.CameraPosition, Frame->CameraPosition,
        sizeof(Frame->CameraPosition));
    std::memcpy(UniformFrame.SkyRadiance, Frame->SkyRadiance,
        sizeof(Frame->SkyRadiance));

    const uint32_t DirCount = (std::min)(Frame->LightCount, MaximumDirectionalLights);
    const uint32_t PointCount = (std::min)(Frame->PointLightCount, MaximumPointLights);
    const uint32_t SpotCount = (std::min)(Frame->SpotLightCount, MaximumSpotLights);
    int32_t ShadowLightIndex = -1;
    float ShadowBias = 0.0015f;
    for (uint32_t Index = 0; Index < DirCount; ++Index)
    {
        const auto& Light = Frame->Lights[Index];
        std::memcpy(UniformFrame.DirLightDirections[Index], Light.Direction,
            sizeof(float) * 3);
        std::memcpy(UniformFrame.DirLightRadiances[Index], Light.Radiance,
            sizeof(float) * 3);
        if (ShadowLightIndex < 0 && Light.CastShadows != 0)
        {
            ShadowLightIndex = static_cast<int32_t>(Index);
            ShadowBias = Light.ShadowBias;
        }
    }
    for (uint32_t Index = 0; Index < PointCount; ++Index)
    {
        const auto& Light = Frame->PointLights[Index];
        std::memcpy(UniformFrame.PointLightPosRange[Index], Light.Position,
            sizeof(float) * 3);
        UniformFrame.PointLightPosRange[Index][3] = Light.Range;
        std::memcpy(UniformFrame.PointLightRadiances[Index], Light.Radiance,
            sizeof(float) * 3);
    }
    for (uint32_t Index = 0; Index < SpotCount; ++Index)
    {
        const auto& Light = Frame->SpotLights[Index];
        std::memcpy(UniformFrame.SpotLightPosRange[Index], Light.Position,
            sizeof(float) * 3);
        UniformFrame.SpotLightPosRange[Index][3] = Light.Range;
        std::memcpy(UniformFrame.SpotLightDirInner[Index], Light.Direction,
            sizeof(float) * 3);
        UniformFrame.SpotLightDirInner[Index][3] = Light.InnerConeCos;
        std::memcpy(UniformFrame.SpotLightRadOuter[Index], Light.Radiance,
            sizeof(float) * 3);
        UniformFrame.SpotLightRadOuter[Index][3] = Light.OuterConeCos;
    }

    const uint32_t ShadowSize = ClampShadowSize(Frame->ShadowMapSize);
    bool ShadowActive = Frame->ShadowEnabled != 0 && ShadowLightIndex >= 0;
    if (ShadowActive && !State->EnsureShadowTarget(ShadowSize))
    {
        ShadowActive = false;
        glBindFramebuffer(GL_DRAW_FRAMEBUFFER,
            static_cast<GLuint>(PreviousDrawFramebuffer));
        glBindFramebuffer(GL_READ_FRAMEBUFFER,
            static_cast<GLuint>(PreviousReadFramebuffer));
    }
    UniformFrame.ShadowParams[0] = ShadowActive ? 1.0f : 0.0f;
    UniformFrame.ShadowParams[1] = ShadowBias;
    UniformFrame.ShadowParams[2] = Frame->ShadowNormalBias;
    UniformFrame.ShadowParams[3] = 1.0f / static_cast<float>(ShadowSize);
    UniformFrame.Counts[0] = static_cast<int32_t>(DirCount);
    UniformFrame.Counts[1] = static_cast<int32_t>(PointCount);
    UniformFrame.Counts[2] = static_cast<int32_t>(SpotCount);
    UniformFrame.Counts[3] = ShadowLightIndex;
    InvertMatrix4x4(Frame->ViewProjection, UniformFrame.InverseViewProjection);
    const bool RenderSkyDome = (Frame->EnvironmentFlags & EnvironmentFlagRenderSkyDome) != 0;
    const bool FogEnabled = (Frame->EnvironmentFlags & EnvironmentFlagFogEnabled) != 0;
    std::memcpy(UniformFrame.SkyZenith, Frame->SkyZenithColor, sizeof(float) * 3);
    UniformFrame.SkyZenith[3] = RenderSkyDome ? 1.0f : 0.0f;
    std::memcpy(UniformFrame.SkyHorizon, Frame->SkyHorizonColor, sizeof(float) * 3);
    UniformFrame.SkyHorizon[3] = FogEnabled ? 1.0f : 0.0f;
    std::memcpy(UniformFrame.SkyGround, Frame->SkyGroundColor, sizeof(float) * 3);
    UniformFrame.SkyGround[3] = Frame->FogStart;
    std::memcpy(UniformFrame.FogColorDensity, Frame->FogColor, sizeof(float) * 3);
    UniformFrame.FogColorDensity[3] = Frame->FogDensity;

    UniformFrame.PostProcessParams0[0] = static_cast<float>(Frame->ToneMappingMode);
    UniformFrame.PostProcessParams0[1] = Frame->Exposure;
    UniformFrame.PostProcessParams0[2] = Frame->VignetteIntensity;
    UniformFrame.PostProcessParams0[3] = Frame->IblIntensity;

    UniformFrame.PostProcessParams1[0] = PostBloomEnabled ? 1.0f : 0.0f;
    UniformFrame.PostProcessParams1[1] = Frame->BloomThreshold;
    UniformFrame.PostProcessParams1[2] = Frame->BloomIntensity;
    UniformFrame.PostProcessParams1[3] = Frame->BloomRadius;

    UniformFrame.PostProcessParams2[0] = PostSsaoEnabled ? 1.0f : 0.0f;
    UniformFrame.PostProcessParams2[1] = Frame->SsaoRadius;
    UniformFrame.PostProcessParams2[2] = Frame->SsaoIntensity;
    UniformFrame.PostProcessParams2[3] = Frame->SsaoBias;

    UniformFrame.ViewportParams[0] = static_cast<float>(TargetWidth);
    UniformFrame.ViewportParams[1] = static_cast<float>(TargetHeight);
    UniformFrame.ViewportParams[2] = 1.0f / static_cast<float>(TargetWidth);
    UniformFrame.ViewportParams[3] = 1.0f / static_cast<float>(TargetHeight);

    glBindBuffer(GL_UNIFORM_BUFFER, State->FrameBuffer);
    glBufferSubData(GL_UNIFORM_BUFFER, 0, sizeof(FrameData), &UniformFrame);
    glBindBufferBase(GL_UNIFORM_BUFFER, 1, State->FrameBuffer);

    std::unordered_map<StaticBatchKey, std::vector<const GpuSceneDraw*>, StaticBatchKeyHash>
        StaticDraws;
    std::unordered_map<GpuResourceId, std::vector<const GpuSceneDraw*>, ResourceHash>
        ShadowStaticDraws;
    std::vector<const GpuSceneDraw*> SkinnedDraws;
    std::vector<TransparentDrawItem> TransparentDraws;
    for (uint32_t Index = 0; Index < Frame->DrawCount; ++Index)
    {
        const auto& Draw = Frame->Draws[Index];
        auto& Mesh = State->Meshes.at(Draw.Resource);
        Mesh.LastUsedFrame = State->FrameNumber;
        const uint32_t BlendMode = GetBlendMode(Draw.MaterialFlags);
        if (IsTransparentBlendMode(BlendMode))
        {
            const float Dx = Draw.Model[12] - Frame->CameraPosition[0];
            const float Dy = Draw.Model[13] - Frame->CameraPosition[1];
            const float Dz = Draw.Model[14] - Frame->CameraPosition[2];
            TransparentDrawItem Item{};
            Item.Draw = &Draw;
            Item.OriginalIndex = Index;
            Item.BlendMode = BlendMode;
            Item.DistanceSq = Dx * Dx + Dy * Dy + Dz * Dz;
            Item.Skinned = Mesh.Skinned;
            TransparentDraws.push_back(Item);
            continue;
        }
        if (Mesh.Skinned)
        {
            SkinnedDraws.push_back(&Draw);
        }
        else
        {
            const StaticBatchKey Key
            {
                Draw.Resource,
                Draw.AlbedoTexture,
                Draw.NormalTexture,
                Draw.MetallicRoughnessTexture
            };
            StaticDraws[Key].push_back(&Draw);
            if ((Draw.MaterialFlags & MaterialFlagCastShadow) != 0)
            {
                ShadowStaticDraws[Draw.Resource].push_back(&Draw);
            }
        }
    }
    std::sort(TransparentDraws.begin(), TransparentDraws.end(),
        [](const TransparentDrawItem& Left, const TransparentDrawItem& Right)
        {
            if (Left.DistanceSq != Right.DistanceSq)
            {
                return Left.DistanceSq > Right.DistanceSq;
            }
            return Left.OriginalIndex < Right.OriginalIndex;
        });

    if (ShadowActive)
    {
        glBindFramebuffer(GL_FRAMEBUFFER, State->ShadowFbo);
        glViewport(0, 0, static_cast<GLsizei>(ShadowSize),
            static_cast<GLsizei>(ShadowSize));
        glDisable(GL_SCISSOR_TEST);
        glEnable(GL_DEPTH_TEST);
        glDepthMask(GL_TRUE);
        glDepthFunc(GL_LEQUAL);
        glDisable(GL_BLEND);
        glDisable(GL_STENCIL_TEST);
        glDisable(GL_CULL_FACE);
        glEnable(GL_POLYGON_OFFSET_FILL);
        glPolygonOffset(1.75f, 1.25f);
        glClear(GL_DEPTH_BUFFER_BIT);

        glUseProgram(State->ShadowStaticProgram);
        for (const auto& Pair : ShadowStaticDraws)
        {
            const auto& Mesh = State->Meshes.at(Pair.first);
            std::vector<InstanceData> Instances;
            Instances.reserve(Pair.second.size());
            for (const auto* Draw : Pair.second)
            {
                InstanceData Instance{};
                std::memcpy(Instance.Model, Draw->Model, sizeof(Instance.Model));
                Instances.push_back(Instance);
            }
            glBindVertexArray(Mesh.VertexArray);
            glBindBuffer(GL_ARRAY_BUFFER, State->InstanceBuffer);
            glBufferData(GL_ARRAY_BUFFER,
                static_cast<GLsizeiptr>(Instances.size() * sizeof(InstanceData)),
                Instances.data(), GL_STREAM_DRAW);
            State->ConfigureInstanceAttributes();
            glDrawArraysInstanced(GL_TRIANGLES, 0,
                static_cast<GLsizei>(Mesh.VertexCount),
                static_cast<GLsizei>(Instances.size()));
        }

        glUseProgram(State->ShadowSkinnedProgram);
        const GLint ShadowModelLoc = glGetUniformLocation(
            State->ShadowSkinnedProgram, "Model");
        const GLint ShadowHasBonesLoc = glGetUniformLocation(
            State->ShadowSkinnedProgram, "HasBones");
        const GLint ShadowBoneCountLoc = glGetUniformLocation(
            State->ShadowSkinnedProgram, "BoneCount");
        for (const auto* Draw : SkinnedDraws)
        {
            if ((Draw->MaterialFlags & MaterialFlagCastShadow) == 0)
            {
                continue;
            }
            const auto& Mesh = State->Meshes.at(Draw->Resource);
            glBindVertexArray(Mesh.VertexArray);
            glUniformMatrix4fv(ShadowModelLoc, 1, GL_FALSE, Draw->Model);
            const uint32_t ClampedBoneCount = (std::min)(Draw->SkinMatrixCount, MaximumBones);
            glUniform1i(ShadowHasBonesLoc, ClampedBoneCount > 0 ? 1 : 0);
            glUniform1i(ShadowBoneCountLoc, static_cast<GLint>(ClampedBoneCount));
            if (ClampedBoneCount > 0)
            {
                glBindBuffer(GL_UNIFORM_BUFFER, State->BoneBuffer);
                glBufferSubData(GL_UNIFORM_BUFFER, 0,
                    static_cast<GLsizeiptr>(ClampedBoneCount * sizeof(float) * 16),
                    Frame->SkinMatrices + static_cast<size_t>(Draw->SkinMatrixOffset) * 16);
                glBindBufferBase(GL_UNIFORM_BUFFER, 0, State->BoneBuffer);
            }
            glDrawArrays(GL_TRIANGLES, 0, static_cast<GLsizei>(Mesh.VertexCount));
        }

        glDisable(GL_POLYGON_OFFSET_FILL);
    }

    glBindFramebuffer(GL_FRAMEBUFFER, Target.HdrFbo);
    glViewport(0, 0, ViewportWidth, ViewportHeight);
    glDisable(GL_SCISSOR_TEST);
    glEnable(GL_DEPTH_TEST);
    glDepthMask(GL_TRUE);
    glDepthFunc(GL_LEQUAL);
    glDisable(GL_BLEND);
    glDisable(GL_STENCIL_TEST);
    glDisable(GL_CULL_FACE);
    glDisable(GL_POLYGON_OFFSET_FILL);
    glClearColor(0.008f, 0.011f, 0.017f, 1.0f);
    glClearDepth(1.0);
    glClear(GL_COLOR_BUFFER_BIT | GL_DEPTH_BUFFER_BIT);

    if (RenderSkyDome)
    {
        glDisable(GL_DEPTH_TEST);
        glDepthMask(GL_FALSE);
        glDisable(GL_BLEND);
        glUseProgram(State->SkyProgram);
        glBindVertexArray(State->SkyVao);
        glDrawArrays(GL_TRIANGLES, 0, 3);
        glEnable(GL_DEPTH_TEST);
        glDepthMask(GL_TRUE);
        glDepthFunc(GL_LEQUAL);
    }

    glActiveTexture(GL_TEXTURE3);
    glBindTexture(GL_TEXTURE_2D,
        ShadowActive ? State->ShadowDepthTexture : State->DefaultShadowTexture);

    const GLint StaticSelectionLoc = glGetUniformLocation(State->StaticProgram, "SelectionPass");
    glUseProgram(State->StaticProgram);
    glUniform1i(StaticSelectionLoc, 0);
    for (const auto& Pair : StaticDraws)
    {
        const auto& Mesh = State->Meshes.at(Pair.first.Mesh);
        GLuint AlbedoHandle = State->DefaultWhiteTexture;
        GLuint NormalHandle = State->DefaultNormalTexture;
        GLuint MrHandle = State->DefaultMetallicRoughnessTexture;
        std::vector<InstanceData> Instances;
        Instances.reserve(Pair.second.size());
        for (const auto* Draw : Pair.second)
        {
            const uint32_t EffectiveFlags = State->ComputeEffectiveMaterialFlags(
                *Draw, AlbedoHandle, NormalHandle, MrHandle);
            InstanceData Instance{};
            std::memcpy(Instance.Model, Draw->Model, sizeof(Instance.Model));
            std::memcpy(Instance.Color, Draw->Color, sizeof(Instance.Color));
            Instance.Material[0] = Draw->Metallic;
            Instance.Material[1] = Draw->Roughness;
            Instance.Material[2] = Draw->NormalScale;
            Instance.Material[3] = static_cast<float>(EffectiveFlags);
            Instance.Emissive[0] = Draw->EmissiveColor[0];
            Instance.Emissive[1] = Draw->EmissiveColor[1];
            Instance.Emissive[2] = Draw->EmissiveColor[2];
            Instance.Emissive[3] = Draw->EmissiveIntensity;
            Instances.push_back(Instance);
        }
        State->BindMaterialTextures(AlbedoHandle, NormalHandle, MrHandle);
        glBindVertexArray(Mesh.VertexArray);
        glBindBuffer(GL_ARRAY_BUFFER, State->InstanceBuffer);
        glBufferData(GL_ARRAY_BUFFER,
            static_cast<GLsizeiptr>(Instances.size() * sizeof(InstanceData)),
            Instances.data(), GL_STREAM_DRAW);
        State->ConfigureInstanceAttributes();
        glDrawArraysInstanced(GL_TRIANGLES, 0,
            static_cast<GLsizei>(Mesh.VertexCount),
            static_cast<GLsizei>(Instances.size()));
    }

    glUseProgram(State->SkinnedProgram);
    const GLint SkinnedSelectionLoc = glGetUniformLocation(
        State->SkinnedProgram, "SelectionPass");
    glUniform1i(SkinnedSelectionLoc, 0);
    const GLint SkinnedModelLoc = glGetUniformLocation(State->SkinnedProgram, "Model");
    const GLint SkinnedColorLoc = glGetUniformLocation(State->SkinnedProgram, "DrawColor");
    const GLint SkinnedMaterialLoc = glGetUniformLocation(State->SkinnedProgram, "DrawMaterial");
    const GLint SkinnedEmissiveLoc = glGetUniformLocation(State->SkinnedProgram, "DrawEmissive");
    const GLint SkinnedHasBonesLoc = glGetUniformLocation(State->SkinnedProgram, "HasBones");
    const GLint SkinnedBoneCountLoc = glGetUniformLocation(State->SkinnedProgram, "BoneCount");
    for (const auto* Draw : SkinnedDraws)
    {
        const auto& Mesh = State->Meshes.at(Draw->Resource);
        GLuint AlbedoHandle = State->DefaultWhiteTexture;
        GLuint NormalHandle = State->DefaultNormalTexture;
        GLuint MrHandle = State->DefaultMetallicRoughnessTexture;
        const uint32_t EffectiveFlags = State->ComputeEffectiveMaterialFlags(
            *Draw, AlbedoHandle, NormalHandle, MrHandle);
        State->BindMaterialTextures(AlbedoHandle, NormalHandle, MrHandle);
        glBindVertexArray(Mesh.VertexArray);
        glUniformMatrix4fv(SkinnedModelLoc, 1, GL_FALSE, Draw->Model);
        glUniform4fv(SkinnedColorLoc, 1, Draw->Color);
        const float MaterialVector[4] =
        {
            Draw->Metallic,
            Draw->Roughness,
            Draw->NormalScale,
            static_cast<float>(EffectiveFlags)
        };
        glUniform4fv(SkinnedMaterialLoc, 1, MaterialVector);
        const float EmissiveVector[4] =
        {
            Draw->EmissiveColor[0],
            Draw->EmissiveColor[1],
            Draw->EmissiveColor[2],
            Draw->EmissiveIntensity
        };
        glUniform4fv(SkinnedEmissiveLoc, 1, EmissiveVector);
        const uint32_t ClampedBoneCount = (std::min)(Draw->SkinMatrixCount, MaximumBones);
        glUniform1i(SkinnedHasBonesLoc, ClampedBoneCount > 0 ? 1 : 0);
        glUniform1i(SkinnedBoneCountLoc, static_cast<GLint>(ClampedBoneCount));
        if (ClampedBoneCount > 0)
        {
            glBindBuffer(GL_UNIFORM_BUFFER, State->BoneBuffer);
            glBufferSubData(GL_UNIFORM_BUFFER, 0,
                static_cast<GLsizeiptr>(ClampedBoneCount * sizeof(float) * 16),
                Frame->SkinMatrices + static_cast<size_t>(Draw->SkinMatrixOffset) * 16);
            glBindBufferBase(GL_UNIFORM_BUFFER, 0, State->BoneBuffer);
        }
        glDrawArrays(GL_TRIANGLES, 0, static_cast<GLsizei>(Mesh.VertexCount));
    }

    if (!TransparentDraws.empty())
    {
        glEnable(GL_DEPTH_TEST);
        glDepthMask(GL_FALSE);
        glDepthFunc(GL_LEQUAL);
        glEnable(GL_BLEND);
        glBlendEquationSeparate(GL_FUNC_ADD, GL_FUNC_ADD);
        uint32_t ActiveBlendMode = MaterialBlendOpaque;
        size_t TransparentIndex = 0;
        while (TransparentIndex < TransparentDraws.size())
        {
            const auto& FirstItem = TransparentDraws[TransparentIndex];
            if (FirstItem.BlendMode != ActiveBlendMode)
            {
                ActiveBlendMode = FirstItem.BlendMode;
                if (ActiveBlendMode == MaterialBlendAdditive)
                {
                    glBlendFuncSeparate(GL_SRC_ALPHA, GL_ONE, GL_ZERO, GL_ONE);
                }
                else
                {
                    glBlendFuncSeparate(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA,
                        GL_ONE, GL_ONE_MINUS_SRC_ALPHA);
                }
            }

            if (!FirstItem.Skinned)
            {
                const StaticBatchKey BatchKey
                {
                    FirstItem.Draw->Resource,
                    FirstItem.Draw->AlbedoTexture,
                    FirstItem.Draw->NormalTexture,
                    FirstItem.Draw->MetallicRoughnessTexture
                };
                size_t BatchEnd = TransparentIndex + 1;
                while (BatchEnd < TransparentDraws.size())
                {
                    const auto& Candidate = TransparentDraws[BatchEnd];
                    if (Candidate.Skinned || Candidate.BlendMode != FirstItem.BlendMode)
                    {
                        break;
                    }
                    const StaticBatchKey CandidateKey
                    {
                        Candidate.Draw->Resource,
                        Candidate.Draw->AlbedoTexture,
                        Candidate.Draw->NormalTexture,
                        Candidate.Draw->MetallicRoughnessTexture
                    };
                    if (!(CandidateKey == BatchKey))
                    {
                        break;
                    }
                    ++BatchEnd;
                }

                const auto& Mesh = State->Meshes.at(FirstItem.Draw->Resource);
                GLuint AlbedoHandle = State->DefaultWhiteTexture;
                GLuint NormalHandle = State->DefaultNormalTexture;
                GLuint MrHandle = State->DefaultMetallicRoughnessTexture;
                std::vector<InstanceData> Instances;
                Instances.reserve(BatchEnd - TransparentIndex);
                for (size_t RunIndex = TransparentIndex; RunIndex < BatchEnd; ++RunIndex)
                {
                    const auto* Draw = TransparentDraws[RunIndex].Draw;
                    const uint32_t EffectiveFlags = State->ComputeEffectiveMaterialFlags(
                        *Draw, AlbedoHandle, NormalHandle, MrHandle);
                    InstanceData Instance{};
                    std::memcpy(Instance.Model, Draw->Model, sizeof(Instance.Model));
                    std::memcpy(Instance.Color, Draw->Color, sizeof(Instance.Color));
                    Instance.Material[0] = Draw->Metallic;
                    Instance.Material[1] = Draw->Roughness;
                    Instance.Material[2] = Draw->NormalScale;
                    Instance.Material[3] = static_cast<float>(EffectiveFlags);
                    Instance.Emissive[0] = Draw->EmissiveColor[0];
                    Instance.Emissive[1] = Draw->EmissiveColor[1];
                    Instance.Emissive[2] = Draw->EmissiveColor[2];
                    Instance.Emissive[3] = Draw->EmissiveIntensity;
                    Instances.push_back(Instance);
                }
                glUseProgram(State->StaticProgram);
                glUniform1i(StaticSelectionLoc, 0);
                State->BindMaterialTextures(AlbedoHandle, NormalHandle, MrHandle);
                glBindVertexArray(Mesh.VertexArray);
                glBindBuffer(GL_ARRAY_BUFFER, State->InstanceBuffer);
                glBufferData(GL_ARRAY_BUFFER,
                    static_cast<GLsizeiptr>(Instances.size() * sizeof(InstanceData)),
                    Instances.data(), GL_STREAM_DRAW);
                State->ConfigureInstanceAttributes();
                glDrawArraysInstanced(GL_TRIANGLES, 0,
                    static_cast<GLsizei>(Mesh.VertexCount),
                    static_cast<GLsizei>(Instances.size()));
                TransparentIndex = BatchEnd;
            }
            else
            {
                const auto* Draw = FirstItem.Draw;
                const auto& Mesh = State->Meshes.at(Draw->Resource);
                GLuint AlbedoHandle = State->DefaultWhiteTexture;
                GLuint NormalHandle = State->DefaultNormalTexture;
                GLuint MrHandle = State->DefaultMetallicRoughnessTexture;
                const uint32_t EffectiveFlags = State->ComputeEffectiveMaterialFlags(
                    *Draw, AlbedoHandle, NormalHandle, MrHandle);
                glUseProgram(State->SkinnedProgram);
                glUniform1i(SkinnedSelectionLoc, 0);
                State->BindMaterialTextures(AlbedoHandle, NormalHandle, MrHandle);
                glBindVertexArray(Mesh.VertexArray);
                glUniformMatrix4fv(SkinnedModelLoc, 1, GL_FALSE, Draw->Model);
                glUniform4fv(SkinnedColorLoc, 1, Draw->Color);
                const float MaterialVector[4] =
                {
                    Draw->Metallic,
                    Draw->Roughness,
                    Draw->NormalScale,
                    static_cast<float>(EffectiveFlags)
                };
                glUniform4fv(SkinnedMaterialLoc, 1, MaterialVector);
                const float EmissiveVector[4] =
                {
                    Draw->EmissiveColor[0],
                    Draw->EmissiveColor[1],
                    Draw->EmissiveColor[2],
                    Draw->EmissiveIntensity
                };
                glUniform4fv(SkinnedEmissiveLoc, 1, EmissiveVector);
                const uint32_t ClampedBoneCount = (std::min)(Draw->SkinMatrixCount, MaximumBones);
                glUniform1i(SkinnedHasBonesLoc, ClampedBoneCount > 0 ? 1 : 0);
                glUniform1i(SkinnedBoneCountLoc, static_cast<GLint>(ClampedBoneCount));
                if (ClampedBoneCount > 0)
                {
                    glBindBuffer(GL_UNIFORM_BUFFER, State->BoneBuffer);
                    glBufferSubData(GL_UNIFORM_BUFFER, 0,
                        static_cast<GLsizeiptr>(ClampedBoneCount * sizeof(float) * 16),
                        Frame->SkinMatrices + static_cast<size_t>(Draw->SkinMatrixOffset) * 16);
                    glBindBufferBase(GL_UNIFORM_BUFFER, 0, State->BoneBuffer);
                }
                glDrawArrays(GL_TRIANGLES, 0, static_cast<GLsizei>(Mesh.VertexCount));
                ++TransparentIndex;
            }
        }
        glDisable(GL_BLEND);
    }

    if (PostSsaoEnabled)
    {
        glDisable(GL_SCISSOR_TEST);
        glDisable(GL_DEPTH_TEST);
        glDepthMask(GL_FALSE);
        glDisable(GL_BLEND);
        glViewport(0, 0, ViewportWidth, ViewportHeight);
        glBindVertexArray(State->SkyVao);

        glBindFramebuffer(GL_FRAMEBUFFER, Target.SsaoFbo);
        glUseProgram(State->SsaoProgram);
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_2D, Target.HdrDepthTexture);
        glDrawArrays(GL_TRIANGLES, 0, 3);

        glBindFramebuffer(GL_FRAMEBUFFER, Target.SsaoBlurTempFbo);
        glUseProgram(State->SsaoBlurProgram);
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_2D, Target.SsaoTexture);
        glActiveTexture(GL_TEXTURE1);
        glBindTexture(GL_TEXTURE_2D, Target.HdrDepthTexture);
        glUniform2f(State->SsaoBlurStepLoc,
            1.0f / static_cast<float>(TargetWidth), 0.0f);
        glDrawArrays(GL_TRIANGLES, 0, 3);

        glBindFramebuffer(GL_FRAMEBUFFER, Target.SsaoBlurFbo);
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_2D, Target.SsaoBlurTempTexture);
        glActiveTexture(GL_TEXTURE1);
        glBindTexture(GL_TEXTURE_2D, Target.HdrDepthTexture);
        glUniform2f(State->SsaoBlurStepLoc,
            0.0f, 1.0f / static_cast<float>(TargetHeight));
        glDrawArrays(GL_TRIANGLES, 0, 3);
    }

    if (PostBloomEnabled)
    {
        glDisable(GL_SCISSOR_TEST);
        glDisable(GL_DEPTH_TEST);
        glDepthMask(GL_FALSE);
        glDisable(GL_BLEND);
        glBindVertexArray(State->SkyVao);

        glBindFramebuffer(GL_FRAMEBUFFER, Target.BloomFbos[0]);
        glViewport(0, 0, static_cast<GLsizei>(Target.BloomWidths[0]),
            static_cast<GLsizei>(Target.BloomHeights[0]));
        glUseProgram(State->BloomPrefilterProgram);
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_2D, Target.HdrColorTexture);
        glUniform2f(State->BloomPrefilterTexelLoc,
            1.0f / static_cast<float>(TargetWidth),
            1.0f / static_cast<float>(TargetHeight));
        glDrawArrays(GL_TRIANGLES, 0, 3);

        glUseProgram(State->BloomDownsampleProgram);
        for (uint32_t Mip = 1; Mip < 4; ++Mip)
        {
            glBindFramebuffer(GL_FRAMEBUFFER, Target.BloomFbos[Mip]);
            glViewport(0, 0, static_cast<GLsizei>(Target.BloomWidths[Mip]),
                static_cast<GLsizei>(Target.BloomHeights[Mip]));
            glActiveTexture(GL_TEXTURE0);
            glBindTexture(GL_TEXTURE_2D, Target.BloomTextures[Mip - 1]);
            glUniform2f(State->BloomDownsampleTexelLoc,
                1.0f / static_cast<float>(Target.BloomWidths[Mip - 1]),
                1.0f / static_cast<float>(Target.BloomHeights[Mip - 1]));
            glDrawArrays(GL_TRIANGLES, 0, 3);
        }

        glEnable(GL_BLEND);
        glBlendEquationSeparate(GL_FUNC_ADD, GL_FUNC_ADD);
        glBlendFuncSeparate(GL_ONE, GL_ONE, GL_ONE, GL_ONE);
        glUseProgram(State->BloomUpsampleProgram);
        for (int Mip = 2; Mip >= 0; --Mip)
        {
            glBindFramebuffer(GL_FRAMEBUFFER, Target.BloomFbos[Mip]);
            glViewport(0, 0, static_cast<GLsizei>(Target.BloomWidths[Mip]),
                static_cast<GLsizei>(Target.BloomHeights[Mip]));
            glActiveTexture(GL_TEXTURE0);
            glBindTexture(GL_TEXTURE_2D, Target.BloomTextures[Mip + 1]);
            glUniform2f(State->BloomUpsampleTexelLoc,
                1.0f / static_cast<float>(Target.BloomWidths[Mip + 1]),
                1.0f / static_cast<float>(Target.BloomHeights[Mip + 1]));
            glDrawArrays(GL_TRIANGLES, 0, 3);
        }
        glDisable(GL_BLEND);
    }

    glBindFramebuffer(GL_DRAW_FRAMEBUFFER,
        static_cast<GLuint>(PreviousDrawFramebuffer));
    glBindFramebuffer(GL_READ_FRAMEBUFFER,
        static_cast<GLuint>(PreviousReadFramebuffer));
    glViewport(ViewportX, ViewportY, ViewportWidth, ViewportHeight);
    glEnable(GL_SCISSOR_TEST);
    glScissor(ViewportX, ViewportY, ViewportWidth, ViewportHeight);
    glDisable(GL_BLEND);
    glEnable(GL_DEPTH_TEST);
    glDepthMask(GL_TRUE);
    glDepthFunc(GL_ALWAYS);
    glDisable(GL_STENCIL_TEST);
    glDisable(GL_CULL_FACE);
    glDisable(GL_POLYGON_OFFSET_FILL);

    glUseProgram(State->CompositeProgram);
    glActiveTexture(GL_TEXTURE0);
    glBindTexture(GL_TEXTURE_2D, Target.HdrColorTexture);
    glActiveTexture(GL_TEXTURE1);
    glBindTexture(GL_TEXTURE_2D, Target.HdrDepthTexture);
    glActiveTexture(GL_TEXTURE2);
    glBindTexture(GL_TEXTURE_2D,
        PostSsaoEnabled ? Target.SsaoBlurTexture : State->DefaultSsaoTexture);
    glActiveTexture(GL_TEXTURE3);
    glBindTexture(GL_TEXTURE_2D,
        PostBloomEnabled ? Target.BloomTextures[0] : State->DefaultBlackHdrTexture);
    glBindVertexArray(State->SkyVao);
    glDrawArrays(GL_TRIANGLES, 0, 3);

    const std::array<float, 4> SelectionColor{1.0f, 0.68f, 0.18f, 1.0f};
    const float ZeroEmissive[4] =
    {
        0.0f, 0.0f, 0.0f, 0.0f
    };
    glEnable(GL_DEPTH_TEST);
    glDepthFunc(GL_LEQUAL);
    glDepthMask(GL_FALSE);
    glPolygonMode(GL_FRONT_AND_BACK, GL_LINE);
    glEnable(GL_POLYGON_OFFSET_LINE);
    glPolygonOffset(-1.0f, -1.0f);
    glLineWidth(1.5f);
    for (uint32_t Index = 0; Index < Frame->DrawCount; ++Index)
    {
        const auto& Draw = Frame->Draws[Index];
        if ((Draw.Flags & 1u) == 0)
        {
            continue;
        }
        const auto& Mesh = State->Meshes.at(Draw.Resource);
        glBindVertexArray(Mesh.VertexArray);
        if (!Mesh.Skinned)
        {
            glUseProgram(State->StaticProgram);
            glUniform1i(StaticSelectionLoc, 1);
            InstanceData Instance{};
            std::memcpy(Instance.Model, Draw.Model, sizeof(Instance.Model));
            std::memcpy(Instance.Color, SelectionColor.data(),
                sizeof(Instance.Color));
            glBindBuffer(GL_ARRAY_BUFFER, State->InstanceBuffer);
            glBufferData(GL_ARRAY_BUFFER, sizeof(Instance), &Instance,
                GL_STREAM_DRAW);
            State->ConfigureInstanceAttributes();
            glDrawArraysInstanced(GL_TRIANGLES, 0,
                static_cast<GLsizei>(Mesh.VertexCount), 1);
        }
        else
        {
            glUseProgram(State->SkinnedProgram);
            glUniform1i(SkinnedSelectionLoc, 1);
            glUniformMatrix4fv(SkinnedModelLoc, 1, GL_FALSE, Draw.Model);
            glUniform4fv(SkinnedColorLoc, 1, SelectionColor.data());
            glUniform4fv(SkinnedEmissiveLoc, 1, ZeroEmissive);
            const uint32_t ClampedBoneCount = (std::min)(Draw.SkinMatrixCount, MaximumBones);
            glUniform1i(SkinnedHasBonesLoc, ClampedBoneCount > 0 ? 1 : 0);
            glUniform1i(SkinnedBoneCountLoc, static_cast<GLint>(ClampedBoneCount));
            if (ClampedBoneCount > 0)
            {
                glBindBuffer(GL_UNIFORM_BUFFER, State->BoneBuffer);
                glBufferSubData(GL_UNIFORM_BUFFER, 0,
                    static_cast<GLsizeiptr>(ClampedBoneCount * sizeof(float) * 16),
                    Frame->SkinMatrices + static_cast<size_t>(Draw.SkinMatrixOffset) * 16);
                glBindBufferBase(GL_UNIFORM_BUFFER, 0, State->BoneBuffer);
            }
            glDrawArrays(GL_TRIANGLES, 0,
                static_cast<GLsizei>(Mesh.VertexCount));
        }
    }
    glLineWidth(1.0f);
    glDisable(GL_POLYGON_OFFSET_LINE);
    glPolygonMode(GL_FRONT_AND_BACK, GL_FILL);

    RestoreGlState();
    return glGetError() == GL_NO_ERROR;
}

bool GpuSceneRenderer_OpenGL::IsReady() const
{
    return State &&
        State->StaticProgram &&
        State->SkinnedProgram &&
        State->ShadowStaticProgram &&
        State->ShadowSkinnedProgram &&
        State->SkyProgram &&
        State->SsaoProgram &&
        State->SsaoBlurProgram &&
        State->BloomPrefilterProgram &&
        State->BloomDownsampleProgram &&
        State->BloomUpsampleProgram &&
        State->CompositeProgram &&
        State->SkyVao &&
        State->InstanceBuffer &&
        State->BoneBuffer &&
        State->FrameBuffer &&
        State->DefaultWhiteTexture &&
        State->DefaultNormalTexture &&
        State->DefaultMetallicRoughnessTexture &&
        State->DefaultShadowTexture &&
        State->DefaultSsaoTexture &&
        State->DefaultBlackHdrTexture;
}
