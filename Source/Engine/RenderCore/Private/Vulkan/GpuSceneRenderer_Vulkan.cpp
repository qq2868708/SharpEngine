#include "GpuSceneRenderer_Vulkan.h"
#include "../../../Logging/EngineLog.h"
#include "../../Public/GpuScene.h"
#include <RmlUi_Renderer_VK.h>
#include <SceneShaders.generated.h>
#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <exception>
#include <string>
#include <unordered_map>
#include <vector>

namespace
{
    constexpr uint32_t MaximumDirectionalLights = 8;
    constexpr uint32_t MaximumPointLights = 32;
    constexpr uint32_t MaximumSpotLights = 16;
    constexpr uint32_t MaximumTextureDimension = 8192;
    constexpr uint32_t FrameSlotCount = 3;
    constexpr uint32_t BloomMipCount = 4;
    constexpr uint64_t TextureEvictionFrames = 180;

    enum class PipelineBlendKind
    {
        Opaque,
        AlphaBlend,
        Additive
    };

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

    struct MaterialKey
    {
        GpuResourceId Albedo;
        GpuResourceId Normal;
        GpuResourceId MetallicRoughness;

        bool operator==(const MaterialKey& Other) const
        {
            return Albedo == Other.Albedo &&
                Normal == Other.Normal &&
                MetallicRoughness == Other.MetallicRoughness;
        }
    };

    struct MaterialKeyHash
    {
        size_t operator()(const MaterialKey& Key) const
        {
            const ResourceHash Hasher{};
            size_t Seed = Hasher(Key.Albedo);
            Seed ^= Hasher(Key.Normal) + 0x9e3779b9u + (Seed << 6) + (Seed >> 2);
            Seed ^= Hasher(Key.MetallicRoughness) + 0x9e3779b9u + (Seed << 6) + (Seed >> 2);
            return Seed;
        }
    };

    struct StaticBatchKey
    {
        GpuResourceId Mesh;
        MaterialKey Material;

        bool operator==(const StaticBatchKey& Other) const
        {
            return Mesh == Other.Mesh && Material == Other.Material;
        }
    };

    struct StaticBatchKeyHash
    {
        size_t operator()(const StaticBatchKey& Key) const
        {
            const ResourceHash MeshHasher{};
            const MaterialKeyHash MatHasher{};
            const size_t First = MeshHasher(Key.Mesh);
            const size_t Second = MatHasher(Key.Material);
            return First ^ (Second + 0x9e3779b9u + (First << 6) + (First >> 2));
        }
    };

    struct Buffer
    {
        VkBuffer Handle = VK_NULL_HANDLE;
        VkDeviceMemory Memory = VK_NULL_HANDLE;
        void* Mapped = nullptr;
        VkDeviceSize Capacity = 0;
    };

    struct TextureResource
    {
        VkImage Image = VK_NULL_HANDLE;
        VkDeviceMemory Memory = VK_NULL_HANDLE;
        VkImageView View = VK_NULL_HANDLE;
        VkSampler Sampler = VK_NULL_HANDLE;
        uint32_t MipLevels = 1;
        uint64_t LastUsedFrame = 0;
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

    struct alignas(16) InstanceData
    {
        float Model[16];
        float Color[4];
        float Material[4];
        uint32_t BoneOffset;
        uint32_t BoneCount;
        uint32_t Flags;
        uint32_t MaterialFlags;
        float Emissive[4];
    };

    struct RenderTarget2D
    {
        VkImage Image = VK_NULL_HANDLE;
        VkDeviceMemory Memory = VK_NULL_HANDLE;
        VkImageView View = VK_NULL_HANDLE;
        VkFramebuffer Framebuffer = VK_NULL_HANDLE;
        uint32_t Width = 0;
        uint32_t Height = 0;
    };

    struct StaticBatch
    {
        GpuResourceId Resource{};
        MaterialKey Material{};
        std::vector<const GpuSceneDraw*> Draws;
        uint32_t FirstInstance = 0;
        uint32_t ShadowCount = 0;
    };

    struct DrawRecord
    {
        GpuResourceId Resource{};
        MaterialKey Material{};
        const GpuSceneDraw* Draw = nullptr;
        uint32_t InstanceIndex = 0;
        uint32_t BlendMode = MaterialBlendOpaque;
        bool Skinned = false;
    };

    struct TransparentSortRecord
    {
        GpuResourceId Resource{};
        MaterialKey Material{};
        const GpuSceneDraw* Draw = nullptr;
        uint32_t OriginalIndex = 0;
        uint32_t BlendMode = MaterialBlendOpaque;
        float DistanceSq = 0.0f;
        bool Skinned = false;
    };

    static_assert(sizeof(FrameData) == 2432);
    static_assert(sizeof(InstanceData) == 128);

    bool ResultSucceeded(VkResult Result, const char* Operation)
    {
        if (Result == VK_ERROR_DEVICE_LOST)
        {
            EngineLog::Error("RenderCore", std::string(
                "Vulkan device lost during ") + Operation);
            std::terminate();
        }
        return Result == VK_SUCCESS;
    }

    uint32_t ClampShadowSize(uint32_t Requested)
    {
        if (Requested == 0)
        {
            return 2048;
        }
        return (std::clamp)(Requested, 512u, 4096u);
    }

    VkSamplerAddressMode ToVkAddressMode(uint32_t Wrap)
    {
        switch (static_cast<GpuTextureWrap>(Wrap))
        {
        case GpuTextureWrap::ClampToEdge:
            return VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
        case GpuTextureWrap::MirroredRepeat:
            return VK_SAMPLER_ADDRESS_MODE_MIRRORED_REPEAT;
        default:
            return VK_SAMPLER_ADDRESS_MODE_REPEAT;
        }
    }

    uint32_t FindMemoryType(VkPhysicalDevice PhysicalDevice,
        uint32_t TypeBits, VkMemoryPropertyFlags Properties)
    {
        VkPhysicalDeviceMemoryProperties MemoryProperties{};
        vkGetPhysicalDeviceMemoryProperties(PhysicalDevice, &MemoryProperties);
        for (uint32_t Index = 0; Index < MemoryProperties.memoryTypeCount; ++Index)
        {
            const bool TypeMatches = (TypeBits & (1u << Index)) != 0;
            const bool PropertiesMatch =
                (MemoryProperties.memoryTypes[Index].propertyFlags & Properties) ==
                Properties;
            if (TypeMatches && PropertiesMatch)
            {
                return Index;
            }
        }
        return UINT32_MAX;
    }

    void DestroyBuffer(VkDevice Device, Buffer& Value)
    {
        if (Value.Mapped)
        {
            vkUnmapMemory(Device, Value.Memory);
        }
        if (Value.Handle)
        {
            vkDestroyBuffer(Device, Value.Handle, nullptr);
        }
        if (Value.Memory)
        {
            vkFreeMemory(Device, Value.Memory, nullptr);
        }
        Value = {};
    }

    void DestroyTextureResource(VkDevice Device, TextureResource& Value)
    {
        if (Value.Sampler)
        {
            vkDestroySampler(Device, Value.Sampler, nullptr);
        }
        if (Value.View)
        {
            vkDestroyImageView(Device, Value.View, nullptr);
        }
        if (Value.Image)
        {
            vkDestroyImage(Device, Value.Image, nullptr);
        }
        if (Value.Memory)
        {
            vkFreeMemory(Device, Value.Memory, nullptr);
        }
        Value = {};
    }

    void DestroyRenderTarget2D(VkDevice Device, RenderTarget2D& Target)
    {
        if (Target.Framebuffer)
        {
            vkDestroyFramebuffer(Device, Target.Framebuffer, nullptr);
        }
        if (Target.View)
        {
            vkDestroyImageView(Device, Target.View, nullptr);
        }
        if (Target.Image)
        {
            vkDestroyImage(Device, Target.Image, nullptr);
        }
        if (Target.Memory)
        {
            vkFreeMemory(Device, Target.Memory, nullptr);
        }
        Target = {};
    }

    bool CreateBuffer(const RmlUiVulkanFrameContext& Context,
        VkDeviceSize Capacity, VkBufferUsageFlags Usage, Buffer& Result)
    {
        VkBufferCreateInfo BufferInfo{};
        BufferInfo.sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO;
        BufferInfo.size = Capacity;
        BufferInfo.usage = Usage;
        BufferInfo.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
        if (!ResultSucceeded(vkCreateBuffer(Context.device, &BufferInfo, nullptr,
            &Result.Handle), "scene buffer creation"))
        {
            return false;
        }

        VkMemoryRequirements Requirements{};
        vkGetBufferMemoryRequirements(Context.device, Result.Handle, &Requirements);
        const VkMemoryPropertyFlags Properties =
            VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT |
            VK_MEMORY_PROPERTY_HOST_COHERENT_BIT;
        const uint32_t MemoryType = FindMemoryType(Context.physical_device,
            Requirements.memoryTypeBits, Properties);
        if (MemoryType == UINT32_MAX)
        {
            DestroyBuffer(Context.device, Result);
            return false;
        }

        VkMemoryAllocateInfo AllocateInfo{};
        AllocateInfo.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
        AllocateInfo.allocationSize = Requirements.size;
        AllocateInfo.memoryTypeIndex = MemoryType;
        const bool Allocated = ResultSucceeded(vkAllocateMemory(Context.device,
            &AllocateInfo, nullptr, &Result.Memory), "scene memory allocation");
        const bool Bound = Allocated && ResultSucceeded(vkBindBufferMemory(
            Context.device, Result.Handle, Result.Memory, 0),
            "scene buffer binding");
        const bool Mapped = Bound && ResultSucceeded(vkMapMemory(Context.device,
            Result.Memory, 0, Capacity, 0, &Result.Mapped),
            "scene buffer mapping");
        if (!Mapped)
        {
            DestroyBuffer(Context.device, Result);
            return false;
        }
        Result.Capacity = Capacity;
        return true;
    }

    bool EnsureBuffer(const RmlUiVulkanFrameContext& Context,
        VkDeviceSize Required, VkBufferUsageFlags Usage, Buffer& Value)
    {
        if (Value.Capacity >= Required)
        {
            return true;
        }
        DestroyBuffer(Context.device, Value);
        VkDeviceSize Capacity = 256;
        while (Capacity < Required)
        {
            Capacity *= 2;
        }
        return CreateBuffer(Context, Capacity, Usage, Value);
    }

    VkShaderModule CreateShaderModule(VkDevice Device, const uint32_t* Code,
        size_t Size)
    {
        VkShaderModuleCreateInfo Info{};
        Info.sType = VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO;
        Info.codeSize = Size;
        Info.pCode = Code;
        VkShaderModule Module = VK_NULL_HANDLE;
        if (!ResultSucceeded(vkCreateShaderModule(Device, &Info, nullptr,
            &Module), "scene shader module creation"))
        {
            return VK_NULL_HANDLE;
        }
        return Module;
    }

    VkFormat ChooseShadowDepthFormat(VkPhysicalDevice PhysicalDevice)
    {
        const std::array<VkFormat, 2> Candidates
        {{
            VK_FORMAT_D32_SFLOAT,
            VK_FORMAT_D16_UNORM,
        }};
        const VkFormatFeatureFlags Required =
            VK_FORMAT_FEATURE_DEPTH_STENCIL_ATTACHMENT_BIT |
            VK_FORMAT_FEATURE_SAMPLED_IMAGE_BIT;
        for (const VkFormat Format : Candidates)
        {
            VkFormatProperties Properties{};
            vkGetPhysicalDeviceFormatProperties(PhysicalDevice, Format, &Properties);
            if ((Properties.optimalTilingFeatures & Required) == Required)
            {
                return Format;
            }
        }
        return VK_FORMAT_UNDEFINED;
    }
}

struct GpuSceneRenderer_Vulkan::Impl
{
    struct Mesh
    {
        Buffer VertexBuffer;
        uint32_t VertexCount = 0;
        bool Skinned = false;
        uint64_t LastUsedFrame = 0;
    };

    struct PassResources
    {
        Buffer FrameBuffer;
        Buffer BoneBuffer;
        Buffer InstanceBuffer;
        VkDescriptorSet DescriptorSet = VK_NULL_HANDLE;
        VkDescriptorSet ShadowDescriptorSet = VK_NULL_HANDLE;
        VkImage ShadowImage = VK_NULL_HANDLE;
        VkDeviceMemory ShadowMemory = VK_NULL_HANDLE;
        VkImageView ShadowView = VK_NULL_HANDLE;
        VkFramebuffer ShadowFramebuffer = VK_NULL_HANDLE;
        uint32_t ShadowSize = 0;
        VkCommandPool OffscreenCommandPool = VK_NULL_HANDLE;
        VkCommandBuffer OffscreenCommandBuffer = VK_NULL_HANDLE;
        VkFence OffscreenFence = VK_NULL_HANDLE;

        uint32_t TargetWidth = 0;
        uint32_t TargetHeight = 0;
        VkImage HdrColorImage = VK_NULL_HANDLE;
        VkDeviceMemory HdrColorMemory = VK_NULL_HANDLE;
        VkImageView HdrColorView = VK_NULL_HANDLE;
        VkImage HdrDepthImage = VK_NULL_HANDLE;
        VkDeviceMemory HdrDepthMemory = VK_NULL_HANDLE;
        VkImageView HdrDepthView = VK_NULL_HANDLE;
        VkFramebuffer HdrFramebuffer = VK_NULL_HANDLE;
        RenderTarget2D SsaoTarget;
        RenderTarget2D SsaoBlurTempTarget;
        std::array<RenderTarget2D, BloomMipCount> BloomMips;

        VkDescriptorSet SsaoSet = VK_NULL_HANDLE;
        VkDescriptorSet SsaoBlurHSet = VK_NULL_HANDLE;
        VkDescriptorSet SsaoBlurVSet = VK_NULL_HANDLE;
        VkDescriptorSet BloomPrefilterSet = VK_NULL_HANDLE;
        std::array<VkDescriptorSet, BloomMipCount - 1> BloomDownsampleSets{};
        std::array<VkDescriptorSet, BloomMipCount - 1> BloomUpsampleSets{};
        VkDescriptorSet CompositeSet = VK_NULL_HANDLE;
    };

    struct FrameSlot
    {
        std::vector<PassResources> Passes;
        std::vector<VkDescriptorSet> MaterialSets;
        size_t UsedMaterialSets = 0;
    };

    VkPhysicalDevice PhysicalDevice = VK_NULL_HANDLE;
    VkDevice Device = VK_NULL_HANDLE;
    VkQueue GraphicsQueue = VK_NULL_HANDLE;
    uint32_t GraphicsQueueFamily = 0;
    bool HasGraphicsQueue = false;

    VkDescriptorSetLayout DescriptorSetLayout = VK_NULL_HANDLE;
    VkDescriptorSetLayout MaterialDescriptorSetLayout = VK_NULL_HANDLE;
    VkDescriptorSetLayout ShadowDescriptorSetLayout = VK_NULL_HANDLE;
    VkDescriptorSetLayout PostTextureSetLayout = VK_NULL_HANDLE;
    std::vector<VkDescriptorPool> DescriptorPools;
    std::vector<VkDescriptorPool> MaterialDescriptorPools;
    std::vector<VkDescriptorPool> PostDescriptorPools;
    VkPipelineLayout PipelineLayout = VK_NULL_HANDLE;
    VkPipelineLayout ShadowPipelineLayout = VK_NULL_HANDLE;
    VkPipelineLayout SkyPipelineLayout = VK_NULL_HANDLE;
    VkPipelineLayout PostProcessPipelineLayout = VK_NULL_HANDLE;
    VkRenderPass ShadowRenderPass = VK_NULL_HANDLE;
    VkRenderPass HdrSceneRenderPass = VK_NULL_HANDLE;
    VkRenderPass SsaoRenderPass = VK_NULL_HANDLE;
    VkRenderPass BloomWriteRenderPass = VK_NULL_HANDLE;
    VkRenderPass BloomAdditiveRenderPass = VK_NULL_HANDLE;
    VkFormat ShadowDepthFormat = VK_FORMAT_UNDEFINED;
    VkPipeline StaticPipeline = VK_NULL_HANDLE;
    VkPipeline SkinnedPipeline = VK_NULL_HANDLE;
    VkPipeline StaticSelectionPipeline = VK_NULL_HANDLE;
    VkPipeline SkinnedSelectionPipeline = VK_NULL_HANDLE;
    VkPipeline SkyDomePipeline = VK_NULL_HANDLE;
    VkPipeline StaticAlphaBlendPipeline = VK_NULL_HANDLE;
    VkPipeline SkinnedAlphaBlendPipeline = VK_NULL_HANDLE;
    VkPipeline StaticAdditivePipeline = VK_NULL_HANDLE;
    VkPipeline SkinnedAdditivePipeline = VK_NULL_HANDLE;
    VkPipeline ShadowStaticPipeline = VK_NULL_HANDLE;
    VkPipeline ShadowSkinnedPipeline = VK_NULL_HANDLE;
    VkPipeline SsaoPipeline = VK_NULL_HANDLE;
    VkPipeline SsaoBlurPipeline = VK_NULL_HANDLE;
    VkPipeline BloomPrefilterPipeline = VK_NULL_HANDLE;
    VkPipeline BloomDownsamplePipeline = VK_NULL_HANDLE;
    VkPipeline BloomUpsamplePipeline = VK_NULL_HANDLE;
    VkPipeline CompositePipeline = VK_NULL_HANDLE;

    VkCommandPool UploadCommandPool = VK_NULL_HANDLE;
    VkCommandBuffer UploadCommandBuffer = VK_NULL_HANDLE;
    VkFence UploadFence = VK_NULL_HANDLE;

    TextureResource DefaultWhiteTexture;
    TextureResource DefaultBlackTexture;
    TextureResource DefaultNormalTexture;
    TextureResource DefaultMetallicRoughnessTexture;
    VkImage DefaultShadowImage = VK_NULL_HANDLE;
    VkDeviceMemory DefaultShadowMemory = VK_NULL_HANDLE;
    VkImageView DefaultShadowView = VK_NULL_HANDLE;
    VkSampler ShadowSampler = VK_NULL_HANDLE;
    VkSampler LinearClampSampler = VK_NULL_HANDLE;
    VkSampler NearestClampSampler = VK_NULL_HANDLE;

    uint64_t PipelineGeneration = 0;
    uint64_t FrameNumber = 0;
    size_t CurrentPass = 0;
    size_t SetsInLastPool = 0;
    size_t SetsInLastMaterialPool = 0;
    size_t SetsInLastPostPool = 0;
    static constexpr uint32_t PoolSetCount = 32;
    static constexpr uint32_t MaterialPoolSetCount = 64;
    static constexpr uint32_t PostPoolSetCount = 128;
    std::array<FrameSlot, FrameSlotCount> Frames;
    std::unordered_map<GpuResourceId, Mesh, ResourceHash> Meshes;
    std::unordered_map<GpuResourceId, TextureResource, ResourceHash> Textures;

    template <typename TFunc>
    bool ExecuteOneTimeCommands(TFunc&& Record)
    {
        if (!Device || !GraphicsQueue || !UploadCommandPool ||
            !UploadCommandBuffer || !UploadFence)
        {
            return false;
        }
        if (!ResultSucceeded(vkResetCommandPool(Device, UploadCommandPool, 0),
            "upload command pool reset"))
        {
            return false;
        }
        VkCommandBufferBeginInfo BeginInfo{};
        BeginInfo.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO;
        BeginInfo.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
        if (!ResultSucceeded(vkBeginCommandBuffer(UploadCommandBuffer, &BeginInfo),
            "upload command buffer begin"))
        {
            return false;
        }
        Record(UploadCommandBuffer);
        if (!ResultSucceeded(vkEndCommandBuffer(UploadCommandBuffer),
            "upload command buffer end"))
        {
            return false;
        }
        VkSubmitInfo SubmitInfo{};
        SubmitInfo.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO;
        SubmitInfo.commandBufferCount = 1;
        SubmitInfo.pCommandBuffers = &UploadCommandBuffer;
        if (!ResultSucceeded(vkQueueSubmit(GraphicsQueue, 1, &SubmitInfo, UploadFence),
            "upload queue submit"))
        {
            return false;
        }
        const bool Waited = ResultSucceeded(
            vkWaitForFences(Device, 1, &UploadFence, VK_TRUE, UINT64_MAX),
            "upload fence wait");
        const bool Reset = Waited && ResultSucceeded(
            vkResetFences(Device, 1, &UploadFence), "upload fence reset");
        return Reset;
    }

    bool CreateUploadTools()
    {
        if (!HasGraphicsQueue || !GraphicsQueue)
        {
            return false;
        }
        VkCommandPoolCreateInfo PoolInfo{};
        PoolInfo.sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO;
        PoolInfo.queueFamilyIndex = GraphicsQueueFamily;
        PoolInfo.flags = VK_COMMAND_POOL_CREATE_TRANSIENT_BIT;
        if (!ResultSucceeded(vkCreateCommandPool(Device, &PoolInfo, nullptr,
            &UploadCommandPool), "upload command pool creation"))
        {
            return false;
        }
        VkCommandBufferAllocateInfo AllocInfo{};
        AllocInfo.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO;
        AllocInfo.commandPool = UploadCommandPool;
        AllocInfo.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
        AllocInfo.commandBufferCount = 1;
        if (!ResultSucceeded(vkAllocateCommandBuffers(Device, &AllocInfo,
            &UploadCommandBuffer), "upload command buffer allocation"))
        {
            return false;
        }
        VkFenceCreateInfo FenceInfo{};
        FenceInfo.sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO;
        return ResultSucceeded(vkCreateFence(Device, &FenceInfo, nullptr,
            &UploadFence), "upload fence creation");
    }

    bool CreateShadowRenderPass()
    {
        ShadowDepthFormat = ChooseShadowDepthFormat(PhysicalDevice);
        if (ShadowDepthFormat == VK_FORMAT_UNDEFINED)
        {
            return false;
        }
        VkAttachmentDescription DepthAttachment{};
        DepthAttachment.format = ShadowDepthFormat;
        DepthAttachment.samples = VK_SAMPLE_COUNT_1_BIT;
        DepthAttachment.loadOp = VK_ATTACHMENT_LOAD_OP_CLEAR;
        DepthAttachment.storeOp = VK_ATTACHMENT_STORE_OP_STORE;
        DepthAttachment.stencilLoadOp = VK_ATTACHMENT_LOAD_OP_DONT_CARE;
        DepthAttachment.stencilStoreOp = VK_ATTACHMENT_STORE_OP_DONT_CARE;
        DepthAttachment.initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
        DepthAttachment.finalLayout = VK_IMAGE_LAYOUT_DEPTH_STENCIL_READ_ONLY_OPTIMAL;

        VkAttachmentReference DepthRef{};
        DepthRef.attachment = 0;
        DepthRef.layout = VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL;

        VkSubpassDescription Subpass{};
        Subpass.pipelineBindPoint = VK_PIPELINE_BIND_POINT_GRAPHICS;
        Subpass.pDepthStencilAttachment = &DepthRef;

        std::array<VkSubpassDependency, 2> Dependencies{};
        Dependencies[0].srcSubpass = VK_SUBPASS_EXTERNAL;
        Dependencies[0].dstSubpass = 0;
        Dependencies[0].srcStageMask = VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT;
        Dependencies[0].dstStageMask = VK_PIPELINE_STAGE_EARLY_FRAGMENT_TESTS_BIT;
        Dependencies[0].srcAccessMask = VK_ACCESS_SHADER_READ_BIT;
        Dependencies[0].dstAccessMask = VK_ACCESS_DEPTH_STENCIL_ATTACHMENT_WRITE_BIT;
        Dependencies[0].dependencyFlags = VK_DEPENDENCY_BY_REGION_BIT;

        Dependencies[1].srcSubpass = 0;
        Dependencies[1].dstSubpass = VK_SUBPASS_EXTERNAL;
        Dependencies[1].srcStageMask = VK_PIPELINE_STAGE_LATE_FRAGMENT_TESTS_BIT;
        Dependencies[1].dstStageMask = VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT;
        Dependencies[1].srcAccessMask = VK_ACCESS_DEPTH_STENCIL_ATTACHMENT_WRITE_BIT;
        Dependencies[1].dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
        Dependencies[1].dependencyFlags = VK_DEPENDENCY_BY_REGION_BIT;

        VkRenderPassCreateInfo RenderPassInfo{};
        RenderPassInfo.sType = VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO;
        RenderPassInfo.attachmentCount = 1;
        RenderPassInfo.pAttachments = &DepthAttachment;
        RenderPassInfo.subpassCount = 1;
        RenderPassInfo.pSubpasses = &Subpass;
        RenderPassInfo.dependencyCount = static_cast<uint32_t>(Dependencies.size());
        RenderPassInfo.pDependencies = Dependencies.data();
        return ResultSucceeded(vkCreateRenderPass(Device, &RenderPassInfo, nullptr,
            &ShadowRenderPass), "shadow render pass creation");
    }

    bool CreateOffscreenRenderPasses()
    {
        // HDR Scene Render Pass: RGBA16F color + D32F depth -> SHADER_READ_ONLY_OPTIMAL
        std::array<VkAttachmentDescription, 2> HdrAttachments{};
        HdrAttachments[0].format = VK_FORMAT_R16G16B16A16_SFLOAT;
        HdrAttachments[0].samples = VK_SAMPLE_COUNT_1_BIT;
        HdrAttachments[0].loadOp = VK_ATTACHMENT_LOAD_OP_CLEAR;
        HdrAttachments[0].storeOp = VK_ATTACHMENT_STORE_OP_STORE;
        HdrAttachments[0].stencilLoadOp = VK_ATTACHMENT_LOAD_OP_DONT_CARE;
        HdrAttachments[0].stencilStoreOp = VK_ATTACHMENT_STORE_OP_DONT_CARE;
        HdrAttachments[0].initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
        HdrAttachments[0].finalLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;

        HdrAttachments[1].format = ShadowDepthFormat;
        HdrAttachments[1].samples = VK_SAMPLE_COUNT_1_BIT;
        HdrAttachments[1].loadOp = VK_ATTACHMENT_LOAD_OP_CLEAR;
        HdrAttachments[1].storeOp = VK_ATTACHMENT_STORE_OP_STORE;
        HdrAttachments[1].stencilLoadOp = VK_ATTACHMENT_LOAD_OP_DONT_CARE;
        HdrAttachments[1].stencilStoreOp = VK_ATTACHMENT_STORE_OP_DONT_CARE;
        HdrAttachments[1].initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
        HdrAttachments[1].finalLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;

        VkAttachmentReference HdrColorRef{};
        HdrColorRef.attachment = 0;
        HdrColorRef.layout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;

        VkAttachmentReference HdrDepthRef{};
        HdrDepthRef.attachment = 1;
        HdrDepthRef.layout = VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL;

        VkSubpassDescription HdrSubpass{};
        HdrSubpass.pipelineBindPoint = VK_PIPELINE_BIND_POINT_GRAPHICS;
        HdrSubpass.colorAttachmentCount = 1;
        HdrSubpass.pColorAttachments = &HdrColorRef;
        HdrSubpass.pDepthStencilAttachment = &HdrDepthRef;

        std::array<VkSubpassDependency, 2> HdrDependencies{};
        HdrDependencies[0].srcSubpass = VK_SUBPASS_EXTERNAL;
        HdrDependencies[0].dstSubpass = 0;
        HdrDependencies[0].srcStageMask = VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT;
        HdrDependencies[0].dstStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT |
            VK_PIPELINE_STAGE_EARLY_FRAGMENT_TESTS_BIT;
        HdrDependencies[0].srcAccessMask = VK_ACCESS_SHADER_READ_BIT;
        HdrDependencies[0].dstAccessMask = VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT |
            VK_ACCESS_DEPTH_STENCIL_ATTACHMENT_WRITE_BIT;
        HdrDependencies[0].dependencyFlags = 0;

        HdrDependencies[1].srcSubpass = 0;
        HdrDependencies[1].dstSubpass = VK_SUBPASS_EXTERNAL;
        HdrDependencies[1].srcStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT |
            VK_PIPELINE_STAGE_LATE_FRAGMENT_TESTS_BIT;
        HdrDependencies[1].dstStageMask = VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT;
        HdrDependencies[1].srcAccessMask = VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT |
            VK_ACCESS_DEPTH_STENCIL_ATTACHMENT_WRITE_BIT;
        HdrDependencies[1].dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
        HdrDependencies[1].dependencyFlags = 0;

        VkRenderPassCreateInfo HdrPassInfo{};
        HdrPassInfo.sType = VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO;
        HdrPassInfo.attachmentCount = static_cast<uint32_t>(HdrAttachments.size());
        HdrPassInfo.pAttachments = HdrAttachments.data();
        HdrPassInfo.subpassCount = 1;
        HdrPassInfo.pSubpasses = &HdrSubpass;
        HdrPassInfo.dependencyCount = static_cast<uint32_t>(HdrDependencies.size());
        HdrPassInfo.pDependencies = HdrDependencies.data();
        if (!ResultSucceeded(vkCreateRenderPass(Device, &HdrPassInfo, nullptr,
            &HdrSceneRenderPass), "hdr scene render pass creation"))
        {
            return false;
        }

        const auto CreateSingleColorPass = [&](VkFormat Format,
            VkAttachmentLoadOp LoadOp, VkImageLayout InitialLayout,
            bool AdditiveLoad, VkRenderPass& OutPass, const char* Label) -> bool
        {
            VkAttachmentDescription ColorAttachment{};
            ColorAttachment.format = Format;
            ColorAttachment.samples = VK_SAMPLE_COUNT_1_BIT;
            ColorAttachment.loadOp = LoadOp;
            ColorAttachment.storeOp = VK_ATTACHMENT_STORE_OP_STORE;
            ColorAttachment.stencilLoadOp = VK_ATTACHMENT_LOAD_OP_DONT_CARE;
            ColorAttachment.stencilStoreOp = VK_ATTACHMENT_STORE_OP_DONT_CARE;
            ColorAttachment.initialLayout = InitialLayout;
            ColorAttachment.finalLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;

            VkAttachmentReference ColorRef{};
            ColorRef.attachment = 0;
            ColorRef.layout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;

            VkSubpassDescription Subpass{};
            Subpass.pipelineBindPoint = VK_PIPELINE_BIND_POINT_GRAPHICS;
            Subpass.colorAttachmentCount = 1;
            Subpass.pColorAttachments = &ColorRef;

            std::array<VkSubpassDependency, 2> Dependencies{};
            Dependencies[0].srcSubpass = VK_SUBPASS_EXTERNAL;
            Dependencies[0].dstSubpass = 0;
            Dependencies[0].srcStageMask = AdditiveLoad
                ? (VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT | VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT)
                : VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT;
            Dependencies[0].dstStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
            Dependencies[0].srcAccessMask = AdditiveLoad
                ? (VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT | VK_ACCESS_SHADER_READ_BIT)
                : VK_ACCESS_SHADER_READ_BIT;
            Dependencies[0].dstAccessMask = AdditiveLoad
                ? (VK_ACCESS_COLOR_ATTACHMENT_READ_BIT | VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT)
                : VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;
            Dependencies[0].dependencyFlags = 0;

            Dependencies[1].srcSubpass = 0;
            Dependencies[1].dstSubpass = VK_SUBPASS_EXTERNAL;
            Dependencies[1].srcStageMask = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
            Dependencies[1].dstStageMask = VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT;
            Dependencies[1].srcAccessMask = VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;
            Dependencies[1].dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
            Dependencies[1].dependencyFlags = 0;

            VkRenderPassCreateInfo PassInfo{};
            PassInfo.sType = VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO;
            PassInfo.attachmentCount = 1;
            PassInfo.pAttachments = &ColorAttachment;
            PassInfo.subpassCount = 1;
            PassInfo.pSubpasses = &Subpass;
            PassInfo.dependencyCount = static_cast<uint32_t>(Dependencies.size());
            PassInfo.pDependencies = Dependencies.data();
            return ResultSucceeded(vkCreateRenderPass(Device, &PassInfo, nullptr,
                &OutPass), Label);
        };

        return CreateSingleColorPass(VK_FORMAT_R8_UNORM,
                VK_ATTACHMENT_LOAD_OP_DONT_CARE, VK_IMAGE_LAYOUT_UNDEFINED,
                false, SsaoRenderPass, "ssao render pass creation") &&
            CreateSingleColorPass(VK_FORMAT_R16G16B16A16_SFLOAT,
                VK_ATTACHMENT_LOAD_OP_DONT_CARE, VK_IMAGE_LAYOUT_UNDEFINED,
                false, BloomWriteRenderPass, "bloom write render pass creation") &&
            CreateSingleColorPass(VK_FORMAT_R16G16B16A16_SFLOAT,
                VK_ATTACHMENT_LOAD_OP_LOAD, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL,
                true, BloomAdditiveRenderPass, "bloom additive render pass creation");
    }

    bool CreateImage2D(uint32_t Width, uint32_t Height, VkFormat Format,
        VkImageUsageFlags Usage, VkImageAspectFlags AspectMask,
        VkImage& OutImage, VkDeviceMemory& OutMemory, VkImageView& OutView,
        const char* Label)
    {
        VkImageCreateInfo ImageInfo{};
        ImageInfo.sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO;
        ImageInfo.imageType = VK_IMAGE_TYPE_2D;
        ImageInfo.format = Format;
        ImageInfo.extent = {Width, Height, 1};
        ImageInfo.mipLevels = 1;
        ImageInfo.arrayLayers = 1;
        ImageInfo.samples = VK_SAMPLE_COUNT_1_BIT;
        ImageInfo.tiling = VK_IMAGE_TILING_OPTIMAL;
        ImageInfo.usage = Usage;
        ImageInfo.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
        ImageInfo.initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
        if (!ResultSucceeded(vkCreateImage(Device, &ImageInfo, nullptr, &OutImage), Label))
        {
            return false;
        }

        VkMemoryRequirements Requirements{};
        vkGetImageMemoryRequirements(Device, OutImage, &Requirements);
        uint32_t MemoryType = FindMemoryType(PhysicalDevice,
            Requirements.memoryTypeBits, VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT);
        if (MemoryType == UINT32_MAX)
        {
            MemoryType = FindMemoryType(PhysicalDevice, Requirements.memoryTypeBits, 0);
        }
        if (MemoryType == UINT32_MAX)
        {
            vkDestroyImage(Device, OutImage, nullptr);
            OutImage = VK_NULL_HANDLE;
            return false;
        }

        VkMemoryAllocateInfo AllocInfo{};
        AllocInfo.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
        AllocInfo.allocationSize = Requirements.size;
        AllocInfo.memoryTypeIndex = MemoryType;
        if (!ResultSucceeded(vkAllocateMemory(Device, &AllocInfo, nullptr, &OutMemory), Label) ||
            !ResultSucceeded(vkBindImageMemory(Device, OutImage, OutMemory, 0), Label))
        {
            vkDestroyImage(Device, OutImage, nullptr);
            OutImage = VK_NULL_HANDLE;
            if (OutMemory)
            {
                vkFreeMemory(Device, OutMemory, nullptr);
                OutMemory = VK_NULL_HANDLE;
            }
            return false;
        }

        VkImageViewCreateInfo ViewInfo{};
        ViewInfo.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
        ViewInfo.image = OutImage;
        ViewInfo.viewType = VK_IMAGE_VIEW_TYPE_2D;
        ViewInfo.format = Format;
        ViewInfo.subresourceRange.aspectMask = AspectMask;
        ViewInfo.subresourceRange.baseMipLevel = 0;
        ViewInfo.subresourceRange.levelCount = 1;
        ViewInfo.subresourceRange.baseArrayLayer = 0;
        ViewInfo.subresourceRange.layerCount = 1;
        if (!ResultSucceeded(vkCreateImageView(Device, &ViewInfo, nullptr, &OutView), Label))
        {
            vkDestroyImage(Device, OutImage, nullptr);
            vkFreeMemory(Device, OutMemory, nullptr);
            OutImage = VK_NULL_HANDLE;
            OutMemory = VK_NULL_HANDLE;
            return false;
        }
        return true;
    }

    bool CreatePostSamplers()
    {
        VkSamplerCreateInfo LinearInfo{};
        LinearInfo.sType = VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO;
        LinearInfo.magFilter = VK_FILTER_LINEAR;
        LinearInfo.minFilter = VK_FILTER_LINEAR;
        LinearInfo.mipmapMode = VK_SAMPLER_MIPMAP_MODE_NEAREST;
        LinearInfo.addressModeU = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
        LinearInfo.addressModeV = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
        LinearInfo.addressModeW = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
        LinearInfo.anisotropyEnable = VK_FALSE;
        LinearInfo.maxAnisotropy = 1.0f;
        LinearInfo.compareEnable = VK_FALSE;
        LinearInfo.minLod = 0.0f;
        LinearInfo.maxLod = 1.0f;
        if (!ResultSucceeded(vkCreateSampler(Device, &LinearInfo, nullptr,
            &LinearClampSampler), "linear clamp sampler creation"))
        {
            return false;
        }

        VkSamplerCreateInfo NearestInfo = LinearInfo;
        NearestInfo.magFilter = VK_FILTER_NEAREST;
        NearestInfo.minFilter = VK_FILTER_NEAREST;
        return ResultSucceeded(vkCreateSampler(Device, &NearestInfo, nullptr,
            &NearestClampSampler), "nearest clamp sampler creation");
    }

    bool CreateShadowDepthImage(uint32_t Size, VkImage& OutImage,
        VkDeviceMemory& OutMemory, VkImageView& OutView)
    {
        VkImageCreateInfo ImageInfo{};
        ImageInfo.sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO;
        ImageInfo.imageType = VK_IMAGE_TYPE_2D;
        ImageInfo.format = ShadowDepthFormat;
        ImageInfo.extent = {Size, Size, 1};
        ImageInfo.mipLevels = 1;
        ImageInfo.arrayLayers = 1;
        ImageInfo.samples = VK_SAMPLE_COUNT_1_BIT;
        ImageInfo.tiling = VK_IMAGE_TILING_OPTIMAL;
        ImageInfo.usage = VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT |
            VK_IMAGE_USAGE_SAMPLED_BIT;
        ImageInfo.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
        ImageInfo.initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
        if (!ResultSucceeded(vkCreateImage(Device, &ImageInfo, nullptr, &OutImage),
            "shadow depth image creation"))
        {
            return false;
        }

        VkMemoryRequirements Requirements{};
        vkGetImageMemoryRequirements(Device, OutImage, &Requirements);
        uint32_t MemoryType = FindMemoryType(PhysicalDevice,
            Requirements.memoryTypeBits, VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT);
        if (MemoryType == UINT32_MAX)
        {
            MemoryType = FindMemoryType(PhysicalDevice, Requirements.memoryTypeBits, 0);
        }
        if (MemoryType == UINT32_MAX)
        {
            vkDestroyImage(Device, OutImage, nullptr);
            OutImage = VK_NULL_HANDLE;
            return false;
        }
        VkMemoryAllocateInfo AllocInfo{};
        AllocInfo.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
        AllocInfo.allocationSize = Requirements.size;
        AllocInfo.memoryTypeIndex = MemoryType;
        if (!ResultSucceeded(vkAllocateMemory(Device, &AllocInfo, nullptr, &OutMemory),
            "shadow depth memory allocation") ||
            !ResultSucceeded(vkBindImageMemory(Device, OutImage, OutMemory, 0),
                "shadow depth image binding"))
        {
            vkDestroyImage(Device, OutImage, nullptr);
            OutImage = VK_NULL_HANDLE;
            if (OutMemory)
            {
                vkFreeMemory(Device, OutMemory, nullptr);
                OutMemory = VK_NULL_HANDLE;
            }
            return false;
        }

        VkImageViewCreateInfo ViewInfo{};
        ViewInfo.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
        ViewInfo.image = OutImage;
        ViewInfo.viewType = VK_IMAGE_VIEW_TYPE_2D;
        ViewInfo.format = ShadowDepthFormat;
        ViewInfo.subresourceRange.aspectMask = VK_IMAGE_ASPECT_DEPTH_BIT;
        ViewInfo.subresourceRange.baseMipLevel = 0;
        ViewInfo.subresourceRange.levelCount = 1;
        ViewInfo.subresourceRange.baseArrayLayer = 0;
        ViewInfo.subresourceRange.layerCount = 1;
        if (!ResultSucceeded(vkCreateImageView(Device, &ViewInfo, nullptr, &OutView),
            "shadow depth view creation"))
        {
            vkDestroyImage(Device, OutImage, nullptr);
            vkFreeMemory(Device, OutMemory, nullptr);
            OutImage = VK_NULL_HANDLE;
            OutMemory = VK_NULL_HANDLE;
            return false;
        }
        return true;
    }

    bool CreateShadowSamplerAndDefault()
    {
        VkSamplerCreateInfo SamplerInfo{};
        SamplerInfo.sType = VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO;
        SamplerInfo.magFilter = VK_FILTER_NEAREST;
        SamplerInfo.minFilter = VK_FILTER_NEAREST;
        SamplerInfo.mipmapMode = VK_SAMPLER_MIPMAP_MODE_NEAREST;
        SamplerInfo.addressModeU = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_BORDER;
        SamplerInfo.addressModeV = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_BORDER;
        SamplerInfo.addressModeW = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_BORDER;
        SamplerInfo.anisotropyEnable = VK_FALSE;
        SamplerInfo.maxAnisotropy = 1.0f;
        SamplerInfo.compareEnable = VK_FALSE;
        SamplerInfo.minLod = 0.0f;
        SamplerInfo.maxLod = 1.0f;
        SamplerInfo.borderColor = VK_BORDER_COLOR_FLOAT_OPAQUE_WHITE;
        if (!ResultSucceeded(vkCreateSampler(Device, &SamplerInfo, nullptr,
            &ShadowSampler), "shadow sampler creation"))
        {
            return false;
        }

        if (!CreateShadowDepthImage(1, DefaultShadowImage, DefaultShadowMemory,
            DefaultShadowView))
        {
            return false;
        }

        VkFramebuffer TempFramebuffer = VK_NULL_HANDLE;
        VkFramebufferCreateInfo FbInfo{};
        FbInfo.sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO;
        FbInfo.renderPass = ShadowRenderPass;
        FbInfo.attachmentCount = 1;
        FbInfo.pAttachments = &DefaultShadowView;
        FbInfo.width = 1;
        FbInfo.height = 1;
        FbInfo.layers = 1;
        if (!ResultSucceeded(vkCreateFramebuffer(Device, &FbInfo, nullptr,
            &TempFramebuffer), "default shadow framebuffer creation"))
        {
            return false;
        }

        const bool Cleared = ExecuteOneTimeCommands([&](VkCommandBuffer Cmd)
        {
            VkClearValue ClearValue{};
            ClearValue.depthStencil = {1.0f, 0};
            VkRenderPassBeginInfo PassBegin{};
            PassBegin.sType = VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO;
            PassBegin.renderPass = ShadowRenderPass;
            PassBegin.framebuffer = TempFramebuffer;
            PassBegin.renderArea.extent = {1, 1};
            PassBegin.clearValueCount = 1;
            PassBegin.pClearValues = &ClearValue;
            vkCmdBeginRenderPass(Cmd, &PassBegin, VK_SUBPASS_CONTENTS_INLINE);
            vkCmdEndRenderPass(Cmd);
        });
        vkDestroyFramebuffer(Device, TempFramebuffer, nullptr);
        return Cleared;
    }

    bool UploadTextureResource(const RmlUiVulkanFrameContext& Context,
        const uint8_t* Pixels, uint32_t Width, uint32_t Height,
        GpuTextureFormat FormatKind, uint32_t WrapU, uint32_t WrapV,
        uint32_t FilterKind, bool GenerateMipmaps, TextureResource& Result)
    {
        const VkFormat Format = FormatKind == GpuTextureFormat::Rgba8Srgb
            ? VK_FORMAT_R8G8B8A8_SRGB
            : VK_FORMAT_R8G8B8A8_UNORM;
        uint32_t MipLevels = 1;
        if (GenerateMipmaps)
        {
            VkFormatProperties FormatProps{};
            vkGetPhysicalDeviceFormatProperties(PhysicalDevice, Format, &FormatProps);
            const VkFormatFeatureFlags BlitFlags =
                VK_FORMAT_FEATURE_SAMPLED_IMAGE_FILTER_LINEAR_BIT |
                VK_FORMAT_FEATURE_BLIT_SRC_BIT |
                VK_FORMAT_FEATURE_BLIT_DST_BIT;
            if ((FormatProps.optimalTilingFeatures & BlitFlags) == BlitFlags)
            {
                const uint32_t MaxDim = (std::max)(Width, Height);
                MipLevels = static_cast<uint32_t>(std::floor(std::log2(MaxDim))) + 1;
            }
        }

        const VkDeviceSize ByteSize =
            static_cast<VkDeviceSize>(Width) * static_cast<VkDeviceSize>(Height) * 4;
        Buffer Staging{};
        if (!CreateBuffer(Context, ByteSize, VK_BUFFER_USAGE_TRANSFER_SRC_BIT, Staging))
        {
            return false;
        }
        std::memcpy(Staging.Mapped, Pixels, static_cast<size_t>(ByteSize));

        VkImageCreateInfo ImageInfo{};
        ImageInfo.sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO;
        ImageInfo.imageType = VK_IMAGE_TYPE_2D;
        ImageInfo.format = Format;
        ImageInfo.extent = {Width, Height, 1};
        ImageInfo.mipLevels = MipLevels;
        ImageInfo.arrayLayers = 1;
        ImageInfo.samples = VK_SAMPLE_COUNT_1_BIT;
        ImageInfo.tiling = VK_IMAGE_TILING_OPTIMAL;
        ImageInfo.usage = VK_IMAGE_USAGE_TRANSFER_DST_BIT | VK_IMAGE_USAGE_SAMPLED_BIT;
        if (MipLevels > 1)
        {
            ImageInfo.usage |= VK_IMAGE_USAGE_TRANSFER_SRC_BIT;
        }
        ImageInfo.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
        ImageInfo.initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;

        if (!ResultSucceeded(vkCreateImage(Device, &ImageInfo, nullptr, &Result.Image),
            "texture image creation"))
        {
            DestroyBuffer(Device, Staging);
            return false;
        }

        VkMemoryRequirements Requirements{};
        vkGetImageMemoryRequirements(Device, Result.Image, &Requirements);
        uint32_t MemoryType = FindMemoryType(PhysicalDevice,
            Requirements.memoryTypeBits, VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT);
        if (MemoryType == UINT32_MAX)
        {
            MemoryType = FindMemoryType(PhysicalDevice, Requirements.memoryTypeBits, 0);
        }
        if (MemoryType == UINT32_MAX)
        {
            DestroyBuffer(Device, Staging);
            DestroyTextureResource(Device, Result);
            return false;
        }

        VkMemoryAllocateInfo AllocInfo{};
        AllocInfo.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
        AllocInfo.allocationSize = Requirements.size;
        AllocInfo.memoryTypeIndex = MemoryType;
        if (!ResultSucceeded(vkAllocateMemory(Device, &AllocInfo, nullptr, &Result.Memory),
            "texture memory allocation") ||
            !ResultSucceeded(vkBindImageMemory(Device, Result.Image, Result.Memory, 0),
                "texture memory binding"))
        {
            DestroyBuffer(Device, Staging);
            DestroyTextureResource(Device, Result);
            return false;
        }

        const bool Uploaded = ExecuteOneTimeCommands([&](VkCommandBuffer Cmd)
        {
            VkImageMemoryBarrier Barrier{};
            Barrier.sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER;
            Barrier.image = Result.Image;
            Barrier.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
            Barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
            Barrier.subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
            Barrier.subresourceRange.baseMipLevel = 0;
            Barrier.subresourceRange.levelCount = MipLevels;
            Barrier.subresourceRange.baseArrayLayer = 0;
            Barrier.subresourceRange.layerCount = 1;
            Barrier.oldLayout = VK_IMAGE_LAYOUT_UNDEFINED;
            Barrier.newLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
            Barrier.srcAccessMask = 0;
            Barrier.dstAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
            vkCmdPipelineBarrier(Cmd,
                VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT,
                VK_PIPELINE_STAGE_TRANSFER_BIT,
                0, 0, nullptr, 0, nullptr, 1, &Barrier);

            VkBufferImageCopy CopyRegion{};
            CopyRegion.imageSubresource.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
            CopyRegion.imageSubresource.mipLevel = 0;
            CopyRegion.imageSubresource.baseArrayLayer = 0;
            CopyRegion.imageSubresource.layerCount = 1;
            CopyRegion.imageExtent = {Width, Height, 1};
            vkCmdCopyBufferToImage(Cmd, Staging.Handle, Result.Image,
                VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &CopyRegion);

            int32_t MipWidth = static_cast<int32_t>(Width);
            int32_t MipHeight = static_cast<int32_t>(Height);
            for (uint32_t Level = 1; Level < MipLevels; ++Level)
            {
                Barrier.subresourceRange.baseMipLevel = Level - 1;
                Barrier.subresourceRange.levelCount = 1;
                Barrier.oldLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
                Barrier.newLayout = VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL;
                Barrier.srcAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
                Barrier.dstAccessMask = VK_ACCESS_TRANSFER_READ_BIT;
                vkCmdPipelineBarrier(Cmd,
                    VK_PIPELINE_STAGE_TRANSFER_BIT,
                    VK_PIPELINE_STAGE_TRANSFER_BIT,
                    0, 0, nullptr, 0, nullptr, 1, &Barrier);

                const int32_t NextWidth = MipWidth > 1 ? MipWidth / 2 : 1;
                const int32_t NextHeight = MipHeight > 1 ? MipHeight / 2 : 1;
                VkImageBlit Blit{};
                Blit.srcOffsets[0] = {0, 0, 0};
                Blit.srcOffsets[1] = {MipWidth, MipHeight, 1};
                Blit.srcSubresource.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
                Blit.srcSubresource.mipLevel = Level - 1;
                Blit.srcSubresource.baseArrayLayer = 0;
                Blit.srcSubresource.layerCount = 1;
                Blit.dstOffsets[0] = {0, 0, 0};
                Blit.dstOffsets[1] = {NextWidth, NextHeight, 1};
                Blit.dstSubresource.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
                Blit.dstSubresource.mipLevel = Level;
                Blit.dstSubresource.baseArrayLayer = 0;
                Blit.dstSubresource.layerCount = 1;
                vkCmdBlitImage(Cmd,
                    Result.Image, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL,
                    Result.Image, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL,
                    1, &Blit, VK_FILTER_LINEAR);

                Barrier.oldLayout = VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL;
                Barrier.newLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
                Barrier.srcAccessMask = VK_ACCESS_TRANSFER_READ_BIT;
                Barrier.dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
                vkCmdPipelineBarrier(Cmd,
                    VK_PIPELINE_STAGE_TRANSFER_BIT,
                    VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT,
                    0, 0, nullptr, 0, nullptr, 1, &Barrier);

                MipWidth = NextWidth;
                MipHeight = NextHeight;
            }

            Barrier.subresourceRange.baseMipLevel = MipLevels - 1;
            Barrier.subresourceRange.levelCount = 1;
            Barrier.oldLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
            Barrier.newLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
            Barrier.srcAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
            Barrier.dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
            vkCmdPipelineBarrier(Cmd,
                VK_PIPELINE_STAGE_TRANSFER_BIT,
                VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT,
                0, 0, nullptr, 0, nullptr, 1, &Barrier);
        });
        DestroyBuffer(Device, Staging);
        if (!Uploaded)
        {
            DestroyTextureResource(Device, Result);
            return false;
        }

        VkImageViewCreateInfo ViewInfo{};
        ViewInfo.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
        ViewInfo.image = Result.Image;
        ViewInfo.viewType = VK_IMAGE_VIEW_TYPE_2D;
        ViewInfo.format = Format;
        ViewInfo.subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
        ViewInfo.subresourceRange.baseMipLevel = 0;
        ViewInfo.subresourceRange.levelCount = MipLevels;
        ViewInfo.subresourceRange.baseArrayLayer = 0;
        ViewInfo.subresourceRange.layerCount = 1;
        if (!ResultSucceeded(vkCreateImageView(Device, &ViewInfo, nullptr, &Result.View),
            "texture view creation"))
        {
            DestroyTextureResource(Device, Result);
            return false;
        }

        const bool Nearest =
            static_cast<GpuTextureFilter>(FilterKind) == GpuTextureFilter::Nearest;
        VkSamplerCreateInfo SamplerInfo{};
        SamplerInfo.sType = VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO;
        SamplerInfo.magFilter = Nearest ? VK_FILTER_NEAREST : VK_FILTER_LINEAR;
        SamplerInfo.minFilter = Nearest ? VK_FILTER_NEAREST : VK_FILTER_LINEAR;
        SamplerInfo.mipmapMode = Nearest
            ? VK_SAMPLER_MIPMAP_MODE_NEAREST
            : VK_SAMPLER_MIPMAP_MODE_LINEAR;
        SamplerInfo.addressModeU = ToVkAddressMode(WrapU);
        SamplerInfo.addressModeV = ToVkAddressMode(WrapV);
        SamplerInfo.addressModeW = VK_SAMPLER_ADDRESS_MODE_REPEAT;
        SamplerInfo.anisotropyEnable = VK_FALSE;
        SamplerInfo.maxAnisotropy = 1.0f;
        SamplerInfo.compareEnable = VK_FALSE;
        SamplerInfo.minLod = 0.0f;
        SamplerInfo.maxLod = static_cast<float>(MipLevels);
        if (!ResultSucceeded(vkCreateSampler(Device, &SamplerInfo, nullptr, &Result.Sampler),
            "texture sampler creation"))
        {
            DestroyTextureResource(Device, Result);
            return false;
        }

        Result.MipLevels = MipLevels;
        Result.LastUsedFrame = FrameNumber;
        return true;
    }

    bool CreateDefaultTextures(const RmlUiVulkanFrameContext& Context)
    {
        const uint8_t WhitePixel[4] = {255, 255, 255, 255};
        const uint8_t BlackPixel[4] = {0, 0, 0, 255};
        const uint8_t NormalPixel[4] = {128, 128, 255, 255};
        const uint8_t MrPixel[4] = {255, 255, 255, 255};
        return UploadTextureResource(Context, WhitePixel, 1, 1,
                GpuTextureFormat::Rgba8Srgb, 0, 0, 1, false, DefaultWhiteTexture) &&
            UploadTextureResource(Context, BlackPixel, 1, 1,
                GpuTextureFormat::Rgba8Unorm, 1, 1, 0, false, DefaultBlackTexture) &&
            UploadTextureResource(Context, NormalPixel, 1, 1,
                GpuTextureFormat::Rgba8Unorm, 0, 0, 1, false, DefaultNormalTexture) &&
            UploadTextureResource(Context, MrPixel, 1, 1,
                GpuTextureFormat::Rgba8Unorm, 0, 0, 1, false, DefaultMetallicRoughnessTexture);
    }

    bool EnsureDevice(const RmlUiVulkanFrameContext& Context)
    {
        if (Device == Context.device && PhysicalDevice == Context.physical_device)
        {
            return DescriptorSetLayout && MaterialDescriptorSetLayout &&
                ShadowDescriptorSetLayout && PostTextureSetLayout &&
                PipelineLayout && ShadowPipelineLayout && SkyPipelineLayout &&
                PostProcessPipelineLayout && ShadowRenderPass &&
                HdrSceneRenderPass && SsaoRenderPass && BloomWriteRenderPass &&
                BloomAdditiveRenderPass && LinearClampSampler && NearestClampSampler &&
                DefaultWhiteTexture.View && DefaultBlackTexture.View && DefaultShadowView;
        }
        if (Device)
        {
            return false;
        }
        Device = Context.device;
        PhysicalDevice = Context.physical_device;
        return CreateUploadTools() &&
            CreateDescriptorResources() &&
            CreateShadowRenderPass() &&
            CreateOffscreenRenderPasses() &&
            CreateShadowSamplerAndDefault() &&
            CreatePostSamplers() &&
            CreateDefaultTextures(Context);
    }

    bool CreateDescriptorPool()
    {
        const std::array<VkDescriptorPoolSize, 3> PoolSizes
        {{
            {VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER, PoolSetCount * 2},
            {VK_DESCRIPTOR_TYPE_STORAGE_BUFFER, PoolSetCount * 4},
            {VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, PoolSetCount},
        }};
        VkDescriptorPoolCreateInfo PoolInfo{};
        PoolInfo.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO;
        PoolInfo.maxSets = PoolSetCount * 2;
        PoolInfo.poolSizeCount = static_cast<uint32_t>(PoolSizes.size());
        PoolInfo.pPoolSizes = PoolSizes.data();
        VkDescriptorPool Pool = VK_NULL_HANDLE;
        if (!ResultSucceeded(vkCreateDescriptorPool(Device, &PoolInfo, nullptr,
            &Pool), "scene descriptor pool creation"))
        {
            return false;
        }
        DescriptorPools.push_back(Pool);
        SetsInLastPool = 0;
        return true;
    }

    bool CreateMaterialDescriptorPool()
    {
        const VkDescriptorPoolSize PoolSize
        {
            VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
            MaterialPoolSetCount * 3
        };
        VkDescriptorPoolCreateInfo PoolInfo{};
        PoolInfo.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO;
        PoolInfo.maxSets = MaterialPoolSetCount;
        PoolInfo.poolSizeCount = 1;
        PoolInfo.pPoolSizes = &PoolSize;
        VkDescriptorPool Pool = VK_NULL_HANDLE;
        if (!ResultSucceeded(vkCreateDescriptorPool(Device, &PoolInfo, nullptr,
            &Pool), "material descriptor pool creation"))
        {
            return false;
        }
        MaterialDescriptorPools.push_back(Pool);
        SetsInLastMaterialPool = 0;
        return true;
    }

    bool CreatePostDescriptorPool()
    {
        const VkDescriptorPoolSize PoolSize
        {
            VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
            PostPoolSetCount * 4
        };
        VkDescriptorPoolCreateInfo PoolInfo{};
        PoolInfo.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO;
        PoolInfo.maxSets = PostPoolSetCount;
        PoolInfo.poolSizeCount = 1;
        PoolInfo.pPoolSizes = &PoolSize;
        VkDescriptorPool Pool = VK_NULL_HANDLE;
        if (!ResultSucceeded(vkCreateDescriptorPool(Device, &PoolInfo, nullptr,
            &Pool), "post descriptor pool creation"))
        {
            return false;
        }
        PostDescriptorPools.push_back(Pool);
        SetsInLastPostPool = 0;
        return true;
    }

    bool CreateDescriptorResources()
    {
        std::array<VkDescriptorSetLayoutBinding, 4> FrameBindings{};
        FrameBindings[0] = {0, VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER, 1,
            VK_SHADER_STAGE_VERTEX_BIT | VK_SHADER_STAGE_FRAGMENT_BIT, nullptr};
        FrameBindings[1] = {1, VK_DESCRIPTOR_TYPE_STORAGE_BUFFER, 1,
            VK_SHADER_STAGE_VERTEX_BIT, nullptr};
        FrameBindings[2] = {2, VK_DESCRIPTOR_TYPE_STORAGE_BUFFER, 1,
            VK_SHADER_STAGE_VERTEX_BIT, nullptr};
        FrameBindings[3] = {3, VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, 1,
            VK_SHADER_STAGE_FRAGMENT_BIT, nullptr};
        VkDescriptorSetLayoutCreateInfo LayoutInfo{};
        LayoutInfo.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO;
        LayoutInfo.bindingCount = static_cast<uint32_t>(FrameBindings.size());
        LayoutInfo.pBindings = FrameBindings.data();
        if (!ResultSucceeded(vkCreateDescriptorSetLayout(Device, &LayoutInfo,
            nullptr, &DescriptorSetLayout),
            "scene descriptor layout creation"))
        {
            return false;
        }

        std::array<VkDescriptorSetLayoutBinding, 3> MaterialBindings{};
        MaterialBindings[0] = {0, VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, 1,
            VK_SHADER_STAGE_FRAGMENT_BIT, nullptr};
        MaterialBindings[1] = {1, VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, 1,
            VK_SHADER_STAGE_FRAGMENT_BIT, nullptr};
        MaterialBindings[2] = {2, VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, 1,
            VK_SHADER_STAGE_FRAGMENT_BIT, nullptr};
        VkDescriptorSetLayoutCreateInfo MaterialLayoutInfo{};
        MaterialLayoutInfo.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO;
        MaterialLayoutInfo.bindingCount = static_cast<uint32_t>(MaterialBindings.size());
        MaterialLayoutInfo.pBindings = MaterialBindings.data();
        if (!ResultSucceeded(vkCreateDescriptorSetLayout(Device, &MaterialLayoutInfo,
            nullptr, &MaterialDescriptorSetLayout),
            "material descriptor layout creation"))
        {
            return false;
        }

        std::array<VkDescriptorSetLayoutBinding, 3> ShadowBindings{};
        ShadowBindings[0] = {0, VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER, 1,
            VK_SHADER_STAGE_VERTEX_BIT, nullptr};
        ShadowBindings[1] = {1, VK_DESCRIPTOR_TYPE_STORAGE_BUFFER, 1,
            VK_SHADER_STAGE_VERTEX_BIT, nullptr};
        ShadowBindings[2] = {2, VK_DESCRIPTOR_TYPE_STORAGE_BUFFER, 1,
            VK_SHADER_STAGE_VERTEX_BIT, nullptr};
        VkDescriptorSetLayoutCreateInfo ShadowLayoutInfo{};
        ShadowLayoutInfo.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO;
        ShadowLayoutInfo.bindingCount = static_cast<uint32_t>(ShadowBindings.size());
        ShadowLayoutInfo.pBindings = ShadowBindings.data();
        if (!ResultSucceeded(vkCreateDescriptorSetLayout(Device, &ShadowLayoutInfo,
            nullptr, &ShadowDescriptorSetLayout),
            "shadow descriptor layout creation"))
        {
            return false;
        }

        const std::array<VkDescriptorSetLayout, 2> MainSetLayouts
        {{
            DescriptorSetLayout,
            MaterialDescriptorSetLayout,
        }};
        VkPushConstantRange PushRange{};
        PushRange.stageFlags = VK_SHADER_STAGE_FRAGMENT_BIT;
        PushRange.size = sizeof(uint32_t);
        VkPipelineLayoutCreateInfo PipelineLayoutInfo{};
        PipelineLayoutInfo.sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO;
        PipelineLayoutInfo.setLayoutCount = static_cast<uint32_t>(MainSetLayouts.size());
        PipelineLayoutInfo.pSetLayouts = MainSetLayouts.data();
        PipelineLayoutInfo.pushConstantRangeCount = 1;
        PipelineLayoutInfo.pPushConstantRanges = &PushRange;
        if (!ResultSucceeded(vkCreatePipelineLayout(Device, &PipelineLayoutInfo,
            nullptr, &PipelineLayout), "scene pipeline layout creation"))
        {
            return false;
        }

        VkPipelineLayoutCreateInfo ShadowPipelineLayoutInfo{};
        ShadowPipelineLayoutInfo.sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO;
        ShadowPipelineLayoutInfo.setLayoutCount = 1;
        ShadowPipelineLayoutInfo.pSetLayouts = &ShadowDescriptorSetLayout;
        if (!ResultSucceeded(vkCreatePipelineLayout(Device, &ShadowPipelineLayoutInfo,
            nullptr, &ShadowPipelineLayout), "shadow pipeline layout creation"))
        {
            return false;
        }

        VkPipelineLayoutCreateInfo SkyPipelineLayoutInfo{};
        SkyPipelineLayoutInfo.sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO;
        SkyPipelineLayoutInfo.setLayoutCount = 1;
        SkyPipelineLayoutInfo.pSetLayouts = &DescriptorSetLayout;
        if (!ResultSucceeded(vkCreatePipelineLayout(Device, &SkyPipelineLayoutInfo,
            nullptr, &SkyPipelineLayout), "sky pipeline layout creation"))
        {
            return false;
        }

        std::array<VkDescriptorSetLayoutBinding, 4> PostBindings{};
        for (uint32_t Index = 0; Index < PostBindings.size(); ++Index)
        {
            PostBindings[Index] = {Index, VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
                1, VK_SHADER_STAGE_FRAGMENT_BIT, nullptr};
        }
        VkDescriptorSetLayoutCreateInfo PostLayoutInfo{};
        PostLayoutInfo.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO;
        PostLayoutInfo.bindingCount = static_cast<uint32_t>(PostBindings.size());
        PostLayoutInfo.pBindings = PostBindings.data();
        if (!ResultSucceeded(vkCreateDescriptorSetLayout(Device, &PostLayoutInfo,
            nullptr, &PostTextureSetLayout), "post descriptor layout creation"))
        {
            return false;
        }

        const std::array<VkDescriptorSetLayout, 2> PostSetLayouts
        {{
            DescriptorSetLayout,
            PostTextureSetLayout,
        }};
        VkPushConstantRange PostPushRange{};
        PostPushRange.stageFlags = VK_SHADER_STAGE_FRAGMENT_BIT;
        PostPushRange.offset = 0;
        PostPushRange.size = sizeof(float) * 4;
        VkPipelineLayoutCreateInfo PostPipelineLayoutInfo{};
        PostPipelineLayoutInfo.sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO;
        PostPipelineLayoutInfo.setLayoutCount = static_cast<uint32_t>(PostSetLayouts.size());
        PostPipelineLayoutInfo.pSetLayouts = PostSetLayouts.data();
        PostPipelineLayoutInfo.pushConstantRangeCount = 1;
        PostPipelineLayoutInfo.pPushConstantRanges = &PostPushRange;
        if (!ResultSucceeded(vkCreatePipelineLayout(Device, &PostPipelineLayoutInfo,
            nullptr, &PostProcessPipelineLayout), "post pipeline layout creation"))
        {
            return false;
        }

        return CreateDescriptorPool() &&
            CreateMaterialDescriptorPool() &&
            CreatePostDescriptorPool();
    }

    bool AllocatePostDescriptorSet(VkDescriptorSet& OutSet)
    {
        if ((PostDescriptorPools.empty() || SetsInLastPostPool >= PostPoolSetCount) &&
            !CreatePostDescriptorPool())
        {
            return false;
        }
        VkDescriptorSetAllocateInfo AllocInfo{};
        AllocInfo.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO;
        AllocInfo.descriptorPool = PostDescriptorPools.back();
        AllocInfo.descriptorSetCount = 1;
        AllocInfo.pSetLayouts = &PostTextureSetLayout;
        VkResult Result = vkAllocateDescriptorSets(Device, &AllocInfo, &OutSet);
        if (Result != VK_SUCCESS && Result != VK_ERROR_DEVICE_LOST)
        {
            if (!CreatePostDescriptorPool())
            {
                return false;
            }
            AllocInfo.descriptorPool = PostDescriptorPools.back();
            Result = vkAllocateDescriptorSets(Device, &AllocInfo, &OutSet);
        }
        if (!ResultSucceeded(Result, "post descriptor allocation"))
        {
            return false;
        }
        ++SetsInLastPostPool;
        return true;
    }

    void UpdatePostDescriptorSet(VkDescriptorSet Set,
        VkSampler Sampler0, VkImageView View0,
        VkSampler Sampler1, VkImageView View1,
        VkSampler Sampler2, VkImageView View2,
        VkSampler Sampler3, VkImageView View3)
    {
        const std::array<VkDescriptorImageInfo, 4> ImageInfos
        {{
            {Sampler0, View0, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL},
            {Sampler1, View1, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL},
            {Sampler2, View2, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL},
            {Sampler3, View3, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL},
        }};
        std::array<VkWriteDescriptorSet, 4> Writes{};
        for (uint32_t Index = 0; Index < Writes.size(); ++Index)
        {
            Writes[Index].sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
            Writes[Index].dstSet = Set;
            Writes[Index].dstBinding = Index;
            Writes[Index].descriptorCount = 1;
            Writes[Index].descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER;
            Writes[Index].pImageInfo = &ImageInfos[Index];
        }
        vkUpdateDescriptorSets(Device, static_cast<uint32_t>(Writes.size()),
            Writes.data(), 0, nullptr);
    }

    bool AllocateFromFramePools(VkDescriptorSetLayout Layout, VkDescriptorSet& OutSet)
    {
        if ((DescriptorPools.empty() || SetsInLastPool >= PoolSetCount * 2) &&
            !CreateDescriptorPool())
        {
            return false;
        }
        VkDescriptorSetAllocateInfo AllocateInfo{};
        AllocateInfo.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO;
        AllocateInfo.descriptorPool = DescriptorPools.back();
        AllocateInfo.descriptorSetCount = 1;
        AllocateInfo.pSetLayouts = &Layout;
        VkResult Result = vkAllocateDescriptorSets(Device, &AllocateInfo, &OutSet);
        if (Result != VK_SUCCESS && Result != VK_ERROR_DEVICE_LOST)
        {
            if (!CreateDescriptorPool())
            {
                return false;
            }
            AllocateInfo.descriptorPool = DescriptorPools.back();
            Result = vkAllocateDescriptorSets(Device, &AllocateInfo, &OutSet);
        }
        if (!ResultSucceeded(Result, "scene descriptor allocation"))
        {
            return false;
        }
        ++SetsInLastPool;
        return true;
    }

    VkDescriptorSet AcquireMaterialDescriptorSet(FrameSlot& Slot,
        const TextureResource& Albedo, const TextureResource& Normal,
        const TextureResource& MetallicRoughness)
    {
        if (Slot.UsedMaterialSets >= Slot.MaterialSets.size())
        {
            if ((MaterialDescriptorPools.empty() ||
                 SetsInLastMaterialPool >= MaterialPoolSetCount) &&
                !CreateMaterialDescriptorPool())
            {
                return VK_NULL_HANDLE;
            }
            VkDescriptorSet Set = VK_NULL_HANDLE;
            VkDescriptorSetAllocateInfo AllocInfo{};
            AllocInfo.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO;
            AllocInfo.descriptorPool = MaterialDescriptorPools.back();
            AllocInfo.descriptorSetCount = 1;
            AllocInfo.pSetLayouts = &MaterialDescriptorSetLayout;
            VkResult Result = vkAllocateDescriptorSets(Device, &AllocInfo, &Set);
            if (Result != VK_SUCCESS && Result != VK_ERROR_DEVICE_LOST)
            {
                if (!CreateMaterialDescriptorPool())
                {
                    return VK_NULL_HANDLE;
                }
                AllocInfo.descriptorPool = MaterialDescriptorPools.back();
                Result = vkAllocateDescriptorSets(Device, &AllocInfo, &Set);
            }
            if (!ResultSucceeded(Result, "material descriptor allocation"))
            {
                return VK_NULL_HANDLE;
            }
            ++SetsInLastMaterialPool;
            Slot.MaterialSets.push_back(Set);
        }

        const VkDescriptorSet Set = Slot.MaterialSets[Slot.UsedMaterialSets++];
        const std::array<VkDescriptorImageInfo, 3> ImageInfos
        {{
            {Albedo.Sampler, Albedo.View, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL},
            {Normal.Sampler, Normal.View, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL},
            {MetallicRoughness.Sampler, MetallicRoughness.View,
                VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL},
        }};
        std::array<VkWriteDescriptorSet, 3> Writes{};
        for (uint32_t Index = 0; Index < Writes.size(); ++Index)
        {
            Writes[Index].sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
            Writes[Index].dstSet = Set;
            Writes[Index].dstBinding = Index;
            Writes[Index].descriptorCount = 1;
            Writes[Index].descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER;
            Writes[Index].pImageInfo = &ImageInfos[Index];
        }
        vkUpdateDescriptorSets(Device, static_cast<uint32_t>(Writes.size()),
            Writes.data(), 0, nullptr);
        return Set;
    }

    void DestroyPassShadowResources(PassResources& Pass)
    {
        if (Pass.ShadowFramebuffer)
        {
            vkDestroyFramebuffer(Device, Pass.ShadowFramebuffer, nullptr);
        }
        if (Pass.ShadowView)
        {
            vkDestroyImageView(Device, Pass.ShadowView, nullptr);
        }
        if (Pass.ShadowImage)
        {
            vkDestroyImage(Device, Pass.ShadowImage, nullptr);
        }
        if (Pass.ShadowMemory)
        {
            vkFreeMemory(Device, Pass.ShadowMemory, nullptr);
        }
        Pass.ShadowFramebuffer = VK_NULL_HANDLE;
        Pass.ShadowView = VK_NULL_HANDLE;
        Pass.ShadowImage = VK_NULL_HANDLE;
        Pass.ShadowMemory = VK_NULL_HANDLE;
        Pass.ShadowSize = 0;
    }

    bool EnsurePassShadowTarget(PassResources& Pass, uint32_t Size)
    {
        if (Pass.ShadowFramebuffer && Pass.ShadowView && Pass.ShadowSize == Size)
        {
            return true;
        }
        if (Pass.ShadowFramebuffer)
        {
            ResultSucceeded(vkDeviceWaitIdle(Device), "shadow target resize wait idle");
        }
        DestroyPassShadowResources(Pass);
        if (!CreateShadowDepthImage(Size, Pass.ShadowImage, Pass.ShadowMemory,
            Pass.ShadowView))
        {
            return false;
        }
        VkFramebufferCreateInfo FbInfo{};
        FbInfo.sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO;
        FbInfo.renderPass = ShadowRenderPass;
        FbInfo.attachmentCount = 1;
        FbInfo.pAttachments = &Pass.ShadowView;
        FbInfo.width = Size;
        FbInfo.height = Size;
        FbInfo.layers = 1;
        if (!ResultSucceeded(vkCreateFramebuffer(Device, &FbInfo, nullptr,
            &Pass.ShadowFramebuffer), "pass shadow framebuffer creation"))
        {
            DestroyPassShadowResources(Pass);
            return false;
        }
        Pass.ShadowSize = Size;
        return true;
    }

    void DestroyPassRenderTargets(PassResources& Pass)
    {
        if (Pass.HdrFramebuffer)
        {
            vkDestroyFramebuffer(Device, Pass.HdrFramebuffer, nullptr);
        }
        if (Pass.HdrColorView)
        {
            vkDestroyImageView(Device, Pass.HdrColorView, nullptr);
        }
        if (Pass.HdrColorImage)
        {
            vkDestroyImage(Device, Pass.HdrColorImage, nullptr);
        }
        if (Pass.HdrColorMemory)
        {
            vkFreeMemory(Device, Pass.HdrColorMemory, nullptr);
        }
        if (Pass.HdrDepthView)
        {
            vkDestroyImageView(Device, Pass.HdrDepthView, nullptr);
        }
        if (Pass.HdrDepthImage)
        {
            vkDestroyImage(Device, Pass.HdrDepthImage, nullptr);
        }
        if (Pass.HdrDepthMemory)
        {
            vkFreeMemory(Device, Pass.HdrDepthMemory, nullptr);
        }
        Pass.HdrFramebuffer = VK_NULL_HANDLE;
        Pass.HdrColorView = VK_NULL_HANDLE;
        Pass.HdrColorImage = VK_NULL_HANDLE;
        Pass.HdrColorMemory = VK_NULL_HANDLE;
        Pass.HdrDepthView = VK_NULL_HANDLE;
        Pass.HdrDepthImage = VK_NULL_HANDLE;
        Pass.HdrDepthMemory = VK_NULL_HANDLE;

        DestroyRenderTarget2D(Device, Pass.SsaoTarget);
        DestroyRenderTarget2D(Device, Pass.SsaoBlurTempTarget);
        for (RenderTarget2D& Mip : Pass.BloomMips)
        {
            DestroyRenderTarget2D(Device, Mip);
        }
        Pass.TargetWidth = 0;
        Pass.TargetHeight = 0;
    }

    bool CreateSingleColorRenderTarget(uint32_t Width, uint32_t Height,
        VkFormat Format, VkRenderPass RenderPass, RenderTarget2D& OutTarget,
        const char* Label)
    {
        if (!CreateImage2D(Width, Height, Format,
            VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_SAMPLED_BIT,
            VK_IMAGE_ASPECT_COLOR_BIT,
            OutTarget.Image, OutTarget.Memory, OutTarget.View, Label))
        {
            DestroyRenderTarget2D(Device, OutTarget);
            return false;
        }
        VkFramebufferCreateInfo FbInfo{};
        FbInfo.sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO;
        FbInfo.renderPass = RenderPass;
        FbInfo.attachmentCount = 1;
        FbInfo.pAttachments = &OutTarget.View;
        FbInfo.width = Width;
        FbInfo.height = Height;
        FbInfo.layers = 1;
        if (!ResultSucceeded(vkCreateFramebuffer(Device, &FbInfo, nullptr,
            &OutTarget.Framebuffer), Label))
        {
            DestroyRenderTarget2D(Device, OutTarget);
            return false;
        }
        OutTarget.Width = Width;
        OutTarget.Height = Height;
        return true;
    }

    bool EnsurePassRenderTargets(PassResources& Pass, uint32_t Width, uint32_t Height)
    {
        if (Pass.HdrFramebuffer &&
            Pass.TargetWidth == Width &&
            Pass.TargetHeight == Height)
        {
            return true;
        }
        if (Pass.HdrFramebuffer)
        {
            ResultSucceeded(vkDeviceWaitIdle(Device), "hdr target resize wait idle");
        }
        DestroyPassRenderTargets(Pass);

        if (!CreateImage2D(Width, Height, VK_FORMAT_R16G16B16A16_SFLOAT,
            VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_SAMPLED_BIT,
            VK_IMAGE_ASPECT_COLOR_BIT,
            Pass.HdrColorImage, Pass.HdrColorMemory, Pass.HdrColorView,
            "hdr color image creation") ||
            !CreateImage2D(Width, Height, ShadowDepthFormat,
                VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT | VK_IMAGE_USAGE_SAMPLED_BIT,
                VK_IMAGE_ASPECT_DEPTH_BIT,
                Pass.HdrDepthImage, Pass.HdrDepthMemory, Pass.HdrDepthView,
                "hdr depth image creation"))
        {
            DestroyPassRenderTargets(Pass);
            return false;
        }

        const std::array<VkImageView, 2> HdrViews
        {{
            Pass.HdrColorView,
            Pass.HdrDepthView,
        }};
        VkFramebufferCreateInfo HdrFbInfo{};
        HdrFbInfo.sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO;
        HdrFbInfo.renderPass = HdrSceneRenderPass;
        HdrFbInfo.attachmentCount = static_cast<uint32_t>(HdrViews.size());
        HdrFbInfo.pAttachments = HdrViews.data();
        HdrFbInfo.width = Width;
        HdrFbInfo.height = Height;
        HdrFbInfo.layers = 1;
        if (!ResultSucceeded(vkCreateFramebuffer(Device, &HdrFbInfo, nullptr,
            &Pass.HdrFramebuffer), "hdr framebuffer creation"))
        {
            DestroyPassRenderTargets(Pass);
            return false;
        }

        if (!CreateSingleColorRenderTarget(Width, Height, VK_FORMAT_R8_UNORM,
            SsaoRenderPass, Pass.SsaoTarget, "ssao render target creation") ||
            !CreateSingleColorRenderTarget(Width, Height, VK_FORMAT_R8_UNORM,
                SsaoRenderPass, Pass.SsaoBlurTempTarget, "ssao blur target creation"))
        {
            DestroyPassRenderTargets(Pass);
            return false;
        }

        uint32_t MipWidth = (std::max)(1u, Width / 2u);
        uint32_t MipHeight = (std::max)(1u, Height / 2u);
        for (uint32_t Index = 0; Index < BloomMipCount; ++Index)
        {
            if (!CreateSingleColorRenderTarget(MipWidth, MipHeight,
                VK_FORMAT_R16G16B16A16_SFLOAT, BloomWriteRenderPass,
                Pass.BloomMips[Index], "bloom mip render target creation"))
            {
                DestroyPassRenderTargets(Pass);
                return false;
            }
            MipWidth = (std::max)(1u, MipWidth / 2u);
            MipHeight = (std::max)(1u, MipHeight / 2u);
        }

        const VkImageView BlackView = DefaultBlackTexture.View;
        UpdatePostDescriptorSet(Pass.SsaoSet,
            NearestClampSampler, Pass.HdrDepthView,
            LinearClampSampler, BlackView,
            LinearClampSampler, BlackView,
            LinearClampSampler, BlackView);
        UpdatePostDescriptorSet(Pass.SsaoBlurHSet,
            LinearClampSampler, Pass.SsaoTarget.View,
            NearestClampSampler, Pass.HdrDepthView,
            LinearClampSampler, BlackView,
            LinearClampSampler, BlackView);
        UpdatePostDescriptorSet(Pass.SsaoBlurVSet,
            LinearClampSampler, Pass.SsaoBlurTempTarget.View,
            NearestClampSampler, Pass.HdrDepthView,
            LinearClampSampler, BlackView,
            LinearClampSampler, BlackView);
        UpdatePostDescriptorSet(Pass.BloomPrefilterSet,
            LinearClampSampler, Pass.HdrColorView,
            LinearClampSampler, BlackView,
            LinearClampSampler, BlackView,
            LinearClampSampler, BlackView);
        for (uint32_t Index = 0; Index < BloomMipCount - 1; ++Index)
        {
            UpdatePostDescriptorSet(Pass.BloomDownsampleSets[Index],
                LinearClampSampler, Pass.BloomMips[Index].View,
                LinearClampSampler, BlackView,
                LinearClampSampler, BlackView,
                LinearClampSampler, BlackView);
            const uint32_t UpsampleSource = (BloomMipCount - 1) - Index;
            UpdatePostDescriptorSet(Pass.BloomUpsampleSets[Index],
                LinearClampSampler, Pass.BloomMips[UpsampleSource].View,
                LinearClampSampler, BlackView,
                LinearClampSampler, BlackView,
                LinearClampSampler, BlackView);
        }

        Pass.TargetWidth = Width;
        Pass.TargetHeight = Height;
        return true;
    }

    PassResources* AcquirePassResources(const RmlUiVulkanFrameContext& Context)
    {
        FrameSlot& Slot = Frames[Context.frame_slot % FrameSlotCount];
        if (CurrentPass == 0)
        {
            Slot.UsedMaterialSets = 0;
        }
        while (Slot.Passes.size() <= CurrentPass)
        {
            PassResources Pass{};
            bool SetsAllocated =
                AllocateFromFramePools(DescriptorSetLayout, Pass.DescriptorSet) &&
                AllocateFromFramePools(ShadowDescriptorSetLayout, Pass.ShadowDescriptorSet) &&
                AllocatePostDescriptorSet(Pass.SsaoSet) &&
                AllocatePostDescriptorSet(Pass.SsaoBlurHSet) &&
                AllocatePostDescriptorSet(Pass.SsaoBlurVSet) &&
                AllocatePostDescriptorSet(Pass.BloomPrefilterSet) &&
                AllocatePostDescriptorSet(Pass.CompositeSet);
            for (uint32_t Index = 0; Index < BloomMipCount - 1; ++Index)
            {
                SetsAllocated = SetsAllocated &&
                    AllocatePostDescriptorSet(Pass.BloomDownsampleSets[Index]) &&
                    AllocatePostDescriptorSet(Pass.BloomUpsampleSets[Index]);
            }
            if (!SetsAllocated)
            {
                return nullptr;
            }
            VkCommandPoolCreateInfo PoolInfo{};
            PoolInfo.sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO;
            PoolInfo.queueFamilyIndex = GraphicsQueueFamily;
            PoolInfo.flags = VK_COMMAND_POOL_CREATE_TRANSIENT_BIT;
            if (!ResultSucceeded(vkCreateCommandPool(Device, &PoolInfo, nullptr,
                &Pass.OffscreenCommandPool), "offscreen command pool creation"))
            {
                return nullptr;
            }
            VkCommandBufferAllocateInfo AllocInfo{};
            AllocInfo.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO;
            AllocInfo.commandPool = Pass.OffscreenCommandPool;
            AllocInfo.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
            AllocInfo.commandBufferCount = 1;
            if (!ResultSucceeded(vkAllocateCommandBuffers(Device, &AllocInfo,
                &Pass.OffscreenCommandBuffer), "offscreen command buffer allocation"))
            {
                vkDestroyCommandPool(Device, Pass.OffscreenCommandPool, nullptr);
                return nullptr;
            }
            VkFenceCreateInfo FenceInfo{};
            FenceInfo.sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO;
            if (!ResultSucceeded(vkCreateFence(Device, &FenceInfo, nullptr,
                &Pass.OffscreenFence), "offscreen fence creation"))
            {
                vkDestroyCommandPool(Device, Pass.OffscreenCommandPool, nullptr);
                return nullptr;
            }
            Slot.Passes.push_back(Pass);
        }
        PassResources* Resources = &Slot.Passes[CurrentPass];
        ++CurrentPass;
        return Resources;
    }

    void DestroyFinalPipelines()
    {
        if (CompositePipeline)
        {
            vkDestroyPipeline(Device, CompositePipeline, nullptr);
        }
        if (StaticSelectionPipeline)
        {
            vkDestroyPipeline(Device, StaticSelectionPipeline, nullptr);
        }
        if (SkinnedSelectionPipeline)
        {
            vkDestroyPipeline(Device, SkinnedSelectionPipeline, nullptr);
        }
        CompositePipeline = VK_NULL_HANDLE;
        StaticSelectionPipeline = VK_NULL_HANDLE;
        SkinnedSelectionPipeline = VK_NULL_HANDLE;
    }

    void DestroyOffscreenPipelines()
    {
        const auto DestroyPipe = [&](VkPipeline& Pipe)
        {
            if (Pipe)
            {
                vkDestroyPipeline(Device, Pipe, nullptr);
                Pipe = VK_NULL_HANDLE;
            }
        };
        DestroyPipe(ShadowStaticPipeline);
        DestroyPipe(ShadowSkinnedPipeline);
        DestroyPipe(StaticPipeline);
        DestroyPipe(SkinnedPipeline);
        DestroyPipe(SkyDomePipeline);
        DestroyPipe(StaticAlphaBlendPipeline);
        DestroyPipe(SkinnedAlphaBlendPipeline);
        DestroyPipe(StaticAdditivePipeline);
        DestroyPipe(SkinnedAdditivePipeline);
        DestroyPipe(SsaoPipeline);
        DestroyPipe(SsaoBlurPipeline);
        DestroyPipe(BloomPrefilterPipeline);
        DestroyPipe(BloomDownsamplePipeline);
        DestroyPipe(BloomUpsamplePipeline);
    }

    bool CreatePipeline(VkRenderPass RenderPass,
        VkShaderModule VertexShader, VkShaderModule FragmentShader,
        bool Wireframe, PipelineBlendKind BlendKind, VkPipeline& Result)
    {
        std::array<VkPipelineShaderStageCreateInfo, 2> ShaderStages{};
        ShaderStages[0].sType =
            VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;
        ShaderStages[0].stage = VK_SHADER_STAGE_VERTEX_BIT;
        ShaderStages[0].module = VertexShader;
        ShaderStages[0].pName = "main";
        ShaderStages[1].sType =
            VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;
        ShaderStages[1].stage = VK_SHADER_STAGE_FRAGMENT_BIT;
        ShaderStages[1].module = FragmentShader;
        ShaderStages[1].pName = "main";

        VkVertexInputBindingDescription Binding{};
        Binding.binding = 0;
        Binding.stride = sizeof(GpuSceneVertex);
        Binding.inputRate = VK_VERTEX_INPUT_RATE_VERTEX;
        const std::array<VkVertexInputAttributeDescription, 10> Attributes
        {{
            {0, 0, VK_FORMAT_R32G32B32_SFLOAT,
                static_cast<uint32_t>(offsetof(GpuSceneVertex, Position))},
            {1, 0, VK_FORMAT_R32G32B32_SFLOAT,
                static_cast<uint32_t>(offsetof(GpuSceneVertex, Normal))},
            {2, 0, VK_FORMAT_R32G32B32A32_UINT,
                static_cast<uint32_t>(offsetof(GpuSceneVertex, BoneIndices))},
            {3, 0, VK_FORMAT_R32G32B32A32_SFLOAT,
                static_cast<uint32_t>(offsetof(GpuSceneVertex, BoneWeights))},
            {9, 0, VK_FORMAT_R32G32B32A32_UINT,
                static_cast<uint32_t>(offsetof(GpuSceneVertex, BoneIndices) + 4 * sizeof(uint32_t))},
            {10, 0, VK_FORMAT_R32G32B32A32_SFLOAT,
                static_cast<uint32_t>(offsetof(GpuSceneVertex, BoneWeights) + 4 * sizeof(float))},
            {11, 0, VK_FORMAT_R32G32B32A32_UINT,
                static_cast<uint32_t>(offsetof(GpuSceneVertex, BoneIndices) + 8 * sizeof(uint32_t))},
            {12, 0, VK_FORMAT_R32G32B32A32_SFLOAT,
                static_cast<uint32_t>(offsetof(GpuSceneVertex, BoneWeights) + 8 * sizeof(float))},
            {13, 0, VK_FORMAT_R32G32_SFLOAT,
                static_cast<uint32_t>(offsetof(GpuSceneVertex, TexCoord))},
            {14, 0, VK_FORMAT_R32G32B32A32_SFLOAT,
                static_cast<uint32_t>(offsetof(GpuSceneVertex, Tangent))},
        }};
        VkPipelineVertexInputStateCreateInfo VertexInput{};
        VertexInput.sType = VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO;
        VertexInput.vertexBindingDescriptionCount = 1;
        VertexInput.pVertexBindingDescriptions = &Binding;
        VertexInput.vertexAttributeDescriptionCount =
            static_cast<uint32_t>(Attributes.size());
        VertexInput.pVertexAttributeDescriptions = Attributes.data();

        VkPipelineInputAssemblyStateCreateInfo InputAssembly{};
        InputAssembly.sType =
            VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO;
        InputAssembly.topology = VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST;
        VkPipelineViewportStateCreateInfo ViewportState{};
        ViewportState.sType = VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO;
        ViewportState.viewportCount = 1;
        ViewportState.scissorCount = 1;
        VkPipelineRasterizationStateCreateInfo Rasterization{};
        Rasterization.sType =
            VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO;
        Rasterization.depthClampEnable = VK_FALSE;
        Rasterization.polygonMode = Wireframe ? VK_POLYGON_MODE_LINE :
            VK_POLYGON_MODE_FILL;
        Rasterization.cullMode = VK_CULL_MODE_NONE;
        Rasterization.frontFace = VK_FRONT_FACE_COUNTER_CLOCKWISE;
        Rasterization.lineWidth = Wireframe ? 1.5f : 1.0f;
        Rasterization.depthBiasEnable = Wireframe ? VK_TRUE : VK_FALSE;
        Rasterization.depthBiasConstantFactor = Wireframe ? -1.0f : 0.0f;
        Rasterization.depthBiasSlopeFactor = Wireframe ? -1.0f : 0.0f;
        VkPipelineMultisampleStateCreateInfo Multisample{};
        Multisample.sType =
            VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO;
        Multisample.rasterizationSamples = VK_SAMPLE_COUNT_1_BIT;
        VkPipelineDepthStencilStateCreateInfo DepthStencil{};
        DepthStencil.sType =
            VK_STRUCTURE_TYPE_PIPELINE_DEPTH_STENCIL_STATE_CREATE_INFO;
        DepthStencil.depthTestEnable = VK_TRUE;
        DepthStencil.depthWriteEnable =
            (Wireframe || BlendKind != PipelineBlendKind::Opaque) ? VK_FALSE : VK_TRUE;
        DepthStencil.depthCompareOp = VK_COMPARE_OP_LESS_OR_EQUAL;
        VkPipelineColorBlendAttachmentState BlendAttachment{};
        BlendAttachment.colorWriteMask = VK_COLOR_COMPONENT_R_BIT |
            VK_COLOR_COMPONENT_G_BIT | VK_COLOR_COMPONENT_B_BIT |
            VK_COLOR_COMPONENT_A_BIT;
        if (BlendKind == PipelineBlendKind::AlphaBlend)
        {
            BlendAttachment.blendEnable = VK_TRUE;
            BlendAttachment.srcColorBlendFactor = VK_BLEND_FACTOR_SRC_ALPHA;
            BlendAttachment.dstColorBlendFactor = VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA;
            BlendAttachment.colorBlendOp = VK_BLEND_OP_ADD;
            BlendAttachment.srcAlphaBlendFactor = VK_BLEND_FACTOR_ONE;
            BlendAttachment.dstAlphaBlendFactor = VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA;
            BlendAttachment.alphaBlendOp = VK_BLEND_OP_ADD;
        }
        else if (BlendKind == PipelineBlendKind::Additive)
        {
            BlendAttachment.blendEnable = VK_TRUE;
            BlendAttachment.srcColorBlendFactor = VK_BLEND_FACTOR_SRC_ALPHA;
            BlendAttachment.dstColorBlendFactor = VK_BLEND_FACTOR_ONE;
            BlendAttachment.colorBlendOp = VK_BLEND_OP_ADD;
            BlendAttachment.srcAlphaBlendFactor = VK_BLEND_FACTOR_ZERO;
            BlendAttachment.dstAlphaBlendFactor = VK_BLEND_FACTOR_ONE;
            BlendAttachment.alphaBlendOp = VK_BLEND_OP_ADD;
        }
        else
        {
            BlendAttachment.blendEnable = VK_FALSE;
        }
        VkPipelineColorBlendStateCreateInfo Blend{};
        Blend.sType = VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO;
        Blend.attachmentCount = 1;
        Blend.pAttachments = &BlendAttachment;
        const std::array<VkDynamicState, 2> DynamicStates
        {{
            VK_DYNAMIC_STATE_VIEWPORT,
            VK_DYNAMIC_STATE_SCISSOR,
        }};
        VkPipelineDynamicStateCreateInfo Dynamic{};
        Dynamic.sType = VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO;
        Dynamic.dynamicStateCount = static_cast<uint32_t>(DynamicStates.size());
        Dynamic.pDynamicStates = DynamicStates.data();

        VkGraphicsPipelineCreateInfo PipelineInfo{};
        PipelineInfo.sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO;
        PipelineInfo.stageCount = static_cast<uint32_t>(ShaderStages.size());
        PipelineInfo.pStages = ShaderStages.data();
        PipelineInfo.pVertexInputState = &VertexInput;
        PipelineInfo.pInputAssemblyState = &InputAssembly;
        PipelineInfo.pViewportState = &ViewportState;
        PipelineInfo.pRasterizationState = &Rasterization;
        PipelineInfo.pMultisampleState = &Multisample;
        PipelineInfo.pDepthStencilState = &DepthStencil;
        PipelineInfo.pColorBlendState = &Blend;
        PipelineInfo.pDynamicState = &Dynamic;
        PipelineInfo.layout = PipelineLayout;
        PipelineInfo.renderPass = RenderPass;
        PipelineInfo.subpass = 0;
        return ResultSucceeded(vkCreateGraphicsPipelines(Device, VK_NULL_HANDLE,
            1, &PipelineInfo, nullptr, &Result),
            "scene graphics pipeline creation");
    }

    bool CreateSkyDomePipeline(VkRenderPass RenderPass,
        VkShaderModule VertexShader, VkShaderModule FragmentShader,
        VkPipeline& Result)
    {
        std::array<VkPipelineShaderStageCreateInfo, 2> ShaderStages{};
        ShaderStages[0].sType =
            VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;
        ShaderStages[0].stage = VK_SHADER_STAGE_VERTEX_BIT;
        ShaderStages[0].module = VertexShader;
        ShaderStages[0].pName = "main";
        ShaderStages[1].sType =
            VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;
        ShaderStages[1].stage = VK_SHADER_STAGE_FRAGMENT_BIT;
        ShaderStages[1].module = FragmentShader;
        ShaderStages[1].pName = "main";

        VkPipelineVertexInputStateCreateInfo VertexInput{};
        VertexInput.sType = VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO;
        VertexInput.vertexBindingDescriptionCount = 0;
        VertexInput.pVertexBindingDescriptions = nullptr;
        VertexInput.vertexAttributeDescriptionCount = 0;
        VertexInput.pVertexAttributeDescriptions = nullptr;

        VkPipelineInputAssemblyStateCreateInfo InputAssembly{};
        InputAssembly.sType =
            VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO;
        InputAssembly.topology = VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST;
        VkPipelineViewportStateCreateInfo ViewportState{};
        ViewportState.sType = VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO;
        ViewportState.viewportCount = 1;
        ViewportState.scissorCount = 1;
        VkPipelineRasterizationStateCreateInfo Rasterization{};
        Rasterization.sType =
            VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO;
        Rasterization.depthClampEnable = VK_FALSE;
        Rasterization.polygonMode = VK_POLYGON_MODE_FILL;
        Rasterization.cullMode = VK_CULL_MODE_NONE;
        Rasterization.frontFace = VK_FRONT_FACE_COUNTER_CLOCKWISE;
        Rasterization.lineWidth = 1.0f;
        Rasterization.depthBiasEnable = VK_FALSE;
        VkPipelineMultisampleStateCreateInfo Multisample{};
        Multisample.sType =
            VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO;
        Multisample.rasterizationSamples = VK_SAMPLE_COUNT_1_BIT;
        VkPipelineDepthStencilStateCreateInfo DepthStencil{};
        DepthStencil.sType =
            VK_STRUCTURE_TYPE_PIPELINE_DEPTH_STENCIL_STATE_CREATE_INFO;
        DepthStencil.depthTestEnable = VK_FALSE;
        DepthStencil.depthWriteEnable = VK_FALSE;
        DepthStencil.depthCompareOp = VK_COMPARE_OP_ALWAYS;
        VkPipelineColorBlendAttachmentState BlendAttachment{};
        BlendAttachment.blendEnable = VK_FALSE;
        BlendAttachment.colorWriteMask = VK_COLOR_COMPONENT_R_BIT |
            VK_COLOR_COMPONENT_G_BIT | VK_COLOR_COMPONENT_B_BIT |
            VK_COLOR_COMPONENT_A_BIT;
        VkPipelineColorBlendStateCreateInfo Blend{};
        Blend.sType = VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO;
        Blend.attachmentCount = 1;
        Blend.pAttachments = &BlendAttachment;
        const std::array<VkDynamicState, 2> DynamicStates
        {{
            VK_DYNAMIC_STATE_VIEWPORT,
            VK_DYNAMIC_STATE_SCISSOR,
        }};
        VkPipelineDynamicStateCreateInfo Dynamic{};
        Dynamic.sType = VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO;
        Dynamic.dynamicStateCount = static_cast<uint32_t>(DynamicStates.size());
        Dynamic.pDynamicStates = DynamicStates.data();

        VkGraphicsPipelineCreateInfo PipelineInfo{};
        PipelineInfo.sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO;
        PipelineInfo.stageCount = static_cast<uint32_t>(ShaderStages.size());
        PipelineInfo.pStages = ShaderStages.data();
        PipelineInfo.pVertexInputState = &VertexInput;
        PipelineInfo.pInputAssemblyState = &InputAssembly;
        PipelineInfo.pViewportState = &ViewportState;
        PipelineInfo.pRasterizationState = &Rasterization;
        PipelineInfo.pMultisampleState = &Multisample;
        PipelineInfo.pDepthStencilState = &DepthStencil;
        PipelineInfo.pColorBlendState = &Blend;
        PipelineInfo.pDynamicState = &Dynamic;
        PipelineInfo.layout = SkyPipelineLayout;
        PipelineInfo.renderPass = RenderPass;
        PipelineInfo.subpass = 0;
        return ResultSucceeded(vkCreateGraphicsPipelines(Device, VK_NULL_HANDLE,
            1, &PipelineInfo, nullptr, &Result),
            "sky dome graphics pipeline creation");
    }

    bool CreatePostPipeline(VkRenderPass RenderPass,
        VkShaderModule VertexShader, VkShaderModule FragmentShader,
        bool WriteDepth, bool AdditiveBlend, VkPipeline& Result,
        const char* Label)
    {
        std::array<VkPipelineShaderStageCreateInfo, 2> ShaderStages{};
        ShaderStages[0].sType =
            VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;
        ShaderStages[0].stage = VK_SHADER_STAGE_VERTEX_BIT;
        ShaderStages[0].module = VertexShader;
        ShaderStages[0].pName = "main";
        ShaderStages[1].sType =
            VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;
        ShaderStages[1].stage = VK_SHADER_STAGE_FRAGMENT_BIT;
        ShaderStages[1].module = FragmentShader;
        ShaderStages[1].pName = "main";

        VkPipelineVertexInputStateCreateInfo VertexInput{};
        VertexInput.sType = VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO;

        VkPipelineInputAssemblyStateCreateInfo InputAssembly{};
        InputAssembly.sType =
            VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO;
        InputAssembly.topology = VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST;

        VkPipelineViewportStateCreateInfo ViewportState{};
        ViewportState.sType = VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO;
        ViewportState.viewportCount = 1;
        ViewportState.scissorCount = 1;

        VkPipelineRasterizationStateCreateInfo Rasterization{};
        Rasterization.sType =
            VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO;
        Rasterization.depthClampEnable = VK_FALSE;
        Rasterization.polygonMode = VK_POLYGON_MODE_FILL;
        Rasterization.cullMode = VK_CULL_MODE_NONE;
        Rasterization.frontFace = VK_FRONT_FACE_COUNTER_CLOCKWISE;
        Rasterization.lineWidth = 1.0f;
        Rasterization.depthBiasEnable = VK_FALSE;

        VkPipelineMultisampleStateCreateInfo Multisample{};
        Multisample.sType =
            VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO;
        Multisample.rasterizationSamples = VK_SAMPLE_COUNT_1_BIT;

        VkPipelineDepthStencilStateCreateInfo DepthStencil{};
        DepthStencil.sType =
            VK_STRUCTURE_TYPE_PIPELINE_DEPTH_STENCIL_STATE_CREATE_INFO;
        DepthStencil.depthTestEnable = WriteDepth ? VK_TRUE : VK_FALSE;
        DepthStencil.depthWriteEnable = WriteDepth ? VK_TRUE : VK_FALSE;
        DepthStencil.depthCompareOp = VK_COMPARE_OP_ALWAYS;

        VkPipelineColorBlendAttachmentState BlendAttachment{};
        BlendAttachment.colorWriteMask = VK_COLOR_COMPONENT_R_BIT |
            VK_COLOR_COMPONENT_G_BIT | VK_COLOR_COMPONENT_B_BIT |
            VK_COLOR_COMPONENT_A_BIT;
        if (AdditiveBlend)
        {
            BlendAttachment.blendEnable = VK_TRUE;
            BlendAttachment.srcColorBlendFactor = VK_BLEND_FACTOR_ONE;
            BlendAttachment.dstColorBlendFactor = VK_BLEND_FACTOR_ONE;
            BlendAttachment.colorBlendOp = VK_BLEND_OP_ADD;
            BlendAttachment.srcAlphaBlendFactor = VK_BLEND_FACTOR_ONE;
            BlendAttachment.dstAlphaBlendFactor = VK_BLEND_FACTOR_ONE;
            BlendAttachment.alphaBlendOp = VK_BLEND_OP_ADD;
        }
        else
        {
            BlendAttachment.blendEnable = VK_FALSE;
        }
        VkPipelineColorBlendStateCreateInfo Blend{};
        Blend.sType = VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO;
        Blend.attachmentCount = 1;
        Blend.pAttachments = &BlendAttachment;

        const std::array<VkDynamicState, 2> DynamicStates
        {{
            VK_DYNAMIC_STATE_VIEWPORT,
            VK_DYNAMIC_STATE_SCISSOR,
        }};
        VkPipelineDynamicStateCreateInfo Dynamic{};
        Dynamic.sType = VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO;
        Dynamic.dynamicStateCount = static_cast<uint32_t>(DynamicStates.size());
        Dynamic.pDynamicStates = DynamicStates.data();

        VkGraphicsPipelineCreateInfo PipelineInfo{};
        PipelineInfo.sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO;
        PipelineInfo.stageCount = static_cast<uint32_t>(ShaderStages.size());
        PipelineInfo.pStages = ShaderStages.data();
        PipelineInfo.pVertexInputState = &VertexInput;
        PipelineInfo.pInputAssemblyState = &InputAssembly;
        PipelineInfo.pViewportState = &ViewportState;
        PipelineInfo.pRasterizationState = &Rasterization;
        PipelineInfo.pMultisampleState = &Multisample;
        PipelineInfo.pDepthStencilState = &DepthStencil;
        PipelineInfo.pColorBlendState = &Blend;
        PipelineInfo.pDynamicState = &Dynamic;
        PipelineInfo.layout = PostProcessPipelineLayout;
        PipelineInfo.renderPass = RenderPass;
        PipelineInfo.subpass = 0;
        return ResultSucceeded(vkCreateGraphicsPipelines(Device, VK_NULL_HANDLE,
            1, &PipelineInfo, nullptr, &Result), Label);
    }

    bool CreateShadowPipeline(VkShaderModule VertexShader, bool Skinned,
        VkPipeline& Result)
    {
        VkPipelineShaderStageCreateInfo VertexStage{};
        VertexStage.sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;
        VertexStage.stage = VK_SHADER_STAGE_VERTEX_BIT;
        VertexStage.module = VertexShader;
        VertexStage.pName = "main";

        VkVertexInputBindingDescription Binding{};
        Binding.binding = 0;
        Binding.stride = sizeof(GpuSceneVertex);
        Binding.inputRate = VK_VERTEX_INPUT_RATE_VERTEX;

        std::vector<VkVertexInputAttributeDescription> Attributes;
        Attributes.push_back({0, 0, VK_FORMAT_R32G32B32_SFLOAT,
            static_cast<uint32_t>(offsetof(GpuSceneVertex, Position))});
        if (Skinned)
        {
            Attributes.push_back({2, 0, VK_FORMAT_R32G32B32A32_UINT,
                static_cast<uint32_t>(offsetof(GpuSceneVertex, BoneIndices))});
            Attributes.push_back({3, 0, VK_FORMAT_R32G32B32A32_SFLOAT,
                static_cast<uint32_t>(offsetof(GpuSceneVertex, BoneWeights))});
            Attributes.push_back({9, 0, VK_FORMAT_R32G32B32A32_UINT,
                static_cast<uint32_t>(offsetof(GpuSceneVertex, BoneIndices) + 4 * sizeof(uint32_t))});
            Attributes.push_back({10, 0, VK_FORMAT_R32G32B32A32_SFLOAT,
                static_cast<uint32_t>(offsetof(GpuSceneVertex, BoneWeights) + 4 * sizeof(float))});
            Attributes.push_back({11, 0, VK_FORMAT_R32G32B32A32_UINT,
                static_cast<uint32_t>(offsetof(GpuSceneVertex, BoneIndices) + 8 * sizeof(uint32_t))});
            Attributes.push_back({12, 0, VK_FORMAT_R32G32B32A32_SFLOAT,
                static_cast<uint32_t>(offsetof(GpuSceneVertex, BoneWeights) + 8 * sizeof(float))});
        }
        VkPipelineVertexInputStateCreateInfo VertexInput{};
        VertexInput.sType = VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO;
        VertexInput.vertexBindingDescriptionCount = 1;
        VertexInput.pVertexBindingDescriptions = &Binding;
        VertexInput.vertexAttributeDescriptionCount =
            static_cast<uint32_t>(Attributes.size());
        VertexInput.pVertexAttributeDescriptions = Attributes.data();

        VkPipelineInputAssemblyStateCreateInfo InputAssembly{};
        InputAssembly.sType =
            VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO;
        InputAssembly.topology = VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST;
        VkPipelineViewportStateCreateInfo ViewportState{};
        ViewportState.sType = VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO;
        ViewportState.viewportCount = 1;
        ViewportState.scissorCount = 1;
        VkPipelineRasterizationStateCreateInfo Rasterization{};
        Rasterization.sType =
            VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO;
        Rasterization.depthClampEnable = VK_FALSE;
        Rasterization.polygonMode = VK_POLYGON_MODE_FILL;
        Rasterization.cullMode = VK_CULL_MODE_NONE;
        Rasterization.frontFace = VK_FRONT_FACE_COUNTER_CLOCKWISE;
        Rasterization.lineWidth = 1.0f;
        Rasterization.depthBiasEnable = VK_TRUE;
        Rasterization.depthBiasConstantFactor = 1.25f;
        Rasterization.depthBiasSlopeFactor = 1.75f;
        VkPipelineMultisampleStateCreateInfo Multisample{};
        Multisample.sType =
            VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO;
        Multisample.rasterizationSamples = VK_SAMPLE_COUNT_1_BIT;
        VkPipelineDepthStencilStateCreateInfo DepthStencil{};
        DepthStencil.sType =
            VK_STRUCTURE_TYPE_PIPELINE_DEPTH_STENCIL_STATE_CREATE_INFO;
        DepthStencil.depthTestEnable = VK_TRUE;
        DepthStencil.depthWriteEnable = VK_TRUE;
        DepthStencil.depthCompareOp = VK_COMPARE_OP_LESS_OR_EQUAL;
        VkPipelineColorBlendStateCreateInfo Blend{};
        Blend.sType = VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO;
        Blend.attachmentCount = 0;
        const std::array<VkDynamicState, 2> DynamicStates
        {{
            VK_DYNAMIC_STATE_VIEWPORT,
            VK_DYNAMIC_STATE_SCISSOR,
        }};
        VkPipelineDynamicStateCreateInfo Dynamic{};
        Dynamic.sType = VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO;
        Dynamic.dynamicStateCount = static_cast<uint32_t>(DynamicStates.size());
        Dynamic.pDynamicStates = DynamicStates.data();

        VkGraphicsPipelineCreateInfo PipelineInfo{};
        PipelineInfo.sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO;
        PipelineInfo.stageCount = 1;
        PipelineInfo.pStages = &VertexStage;
        PipelineInfo.pVertexInputState = &VertexInput;
        PipelineInfo.pInputAssemblyState = &InputAssembly;
        PipelineInfo.pViewportState = &ViewportState;
        PipelineInfo.pRasterizationState = &Rasterization;
        PipelineInfo.pMultisampleState = &Multisample;
        PipelineInfo.pDepthStencilState = &DepthStencil;
        PipelineInfo.pColorBlendState = &Blend;
        PipelineInfo.pDynamicState = &Dynamic;
        PipelineInfo.layout = ShadowPipelineLayout;
        PipelineInfo.renderPass = ShadowRenderPass;
        PipelineInfo.subpass = 0;
        return ResultSucceeded(vkCreateGraphicsPipelines(Device, VK_NULL_HANDLE,
            1, &PipelineInfo, nullptr, &Result),
            "shadow graphics pipeline creation");
    }

    bool EnsurePipelines(const RmlUiVulkanFrameContext& Context)
    {
        const auto DestroyShader = [&](VkShaderModule& Module)
        {
            if (Module)
            {
                vkDestroyShaderModule(Device, Module, nullptr);
                Module = VK_NULL_HANDLE;
            }
        };

        const bool OffscreenReady =
            ShadowStaticPipeline && ShadowSkinnedPipeline &&
            StaticPipeline && SkinnedPipeline && SkyDomePipeline &&
            StaticAlphaBlendPipeline && SkinnedAlphaBlendPipeline &&
            StaticAdditivePipeline && SkinnedAdditivePipeline &&
            SsaoPipeline && SsaoBlurPipeline &&
            BloomPrefilterPipeline && BloomDownsamplePipeline && BloomUpsamplePipeline;
        if (!OffscreenReady)
        {
            DestroyOffscreenPipelines();
            VkShaderModule ShadowStaticShader = CreateShaderModule(Device,
                ShadowStaticVert, sizeof(ShadowStaticVert));
            VkShaderModule ShadowSkinnedShader = CreateShaderModule(Device,
                ShadowSkinnedVert, sizeof(ShadowSkinnedVert));
            VkShaderModule StaticShader = CreateShaderModule(Device,
                SceneStaticVert, sizeof(SceneStaticVert));
            VkShaderModule SkinnedShader = CreateShaderModule(Device,
                SceneSkinnedVert, sizeof(SceneSkinnedVert));
            VkShaderModule FragmentShader = CreateShaderModule(Device,
                SceneFrag, sizeof(SceneFrag));
            VkShaderModule SkyVertShader = CreateShaderModule(Device,
                SkyDomeVert, sizeof(SkyDomeVert));
            VkShaderModule SkyFragShader = CreateShaderModule(Device,
                SkyDomeFrag, sizeof(SkyDomeFrag));
            VkShaderModule PostVertShader = CreateShaderModule(Device,
                PostProcessVert, sizeof(PostProcessVert));
            VkShaderModule SsaoFragShader = CreateShaderModule(Device,
                SsaoFrag, sizeof(SsaoFrag));
            VkShaderModule SsaoBlurFragShader = CreateShaderModule(Device,
                SsaoBlurFrag, sizeof(SsaoBlurFrag));
            VkShaderModule BloomPrefilterShader = CreateShaderModule(Device,
                BloomPrefilterFrag, sizeof(BloomPrefilterFrag));
            VkShaderModule BloomDownsampleShader = CreateShaderModule(Device,
                BloomDownsampleFrag, sizeof(BloomDownsampleFrag));
            VkShaderModule BloomUpsampleShader = CreateShaderModule(Device,
                BloomUpsampleFrag, sizeof(BloomUpsampleFrag));

            const bool ShadersReady = ShadowStaticShader && ShadowSkinnedShader &&
                StaticShader && SkinnedShader && FragmentShader &&
                SkyVertShader && SkyFragShader && PostVertShader &&
                SsaoFragShader && SsaoBlurFragShader &&
                BloomPrefilterShader && BloomDownsampleShader && BloomUpsampleShader;

            const bool Built = ShadersReady &&
                CreateShadowPipeline(ShadowStaticShader, false, ShadowStaticPipeline) &&
                CreateShadowPipeline(ShadowSkinnedShader, true, ShadowSkinnedPipeline) &&
                CreatePipeline(HdrSceneRenderPass, StaticShader, FragmentShader, false,
                    PipelineBlendKind::Opaque, StaticPipeline) &&
                CreatePipeline(HdrSceneRenderPass, SkinnedShader, FragmentShader, false,
                    PipelineBlendKind::Opaque, SkinnedPipeline) &&
                CreateSkyDomePipeline(HdrSceneRenderPass, SkyVertShader, SkyFragShader,
                    SkyDomePipeline) &&
                CreatePipeline(HdrSceneRenderPass, StaticShader, FragmentShader, false,
                    PipelineBlendKind::AlphaBlend, StaticAlphaBlendPipeline) &&
                CreatePipeline(HdrSceneRenderPass, SkinnedShader, FragmentShader, false,
                    PipelineBlendKind::AlphaBlend, SkinnedAlphaBlendPipeline) &&
                CreatePipeline(HdrSceneRenderPass, StaticShader, FragmentShader, false,
                    PipelineBlendKind::Additive, StaticAdditivePipeline) &&
                CreatePipeline(HdrSceneRenderPass, SkinnedShader, FragmentShader, false,
                    PipelineBlendKind::Additive, SkinnedAdditivePipeline) &&
                CreatePostPipeline(SsaoRenderPass, PostVertShader, SsaoFragShader,
                    false, false, SsaoPipeline, "ssao pipeline creation") &&
                CreatePostPipeline(SsaoRenderPass, PostVertShader, SsaoBlurFragShader,
                    false, false, SsaoBlurPipeline, "ssao blur pipeline creation") &&
                CreatePostPipeline(BloomWriteRenderPass, PostVertShader, BloomPrefilterShader,
                    false, false, BloomPrefilterPipeline, "bloom prefilter pipeline creation") &&
                CreatePostPipeline(BloomWriteRenderPass, PostVertShader, BloomDownsampleShader,
                    false, false, BloomDownsamplePipeline, "bloom downsample pipeline creation") &&
                CreatePostPipeline(BloomAdditiveRenderPass, PostVertShader, BloomUpsampleShader,
                    false, true, BloomUpsamplePipeline, "bloom upsample pipeline creation");

            DestroyShader(ShadowStaticShader);
            DestroyShader(ShadowSkinnedShader);
            DestroyShader(StaticShader);
            DestroyShader(SkinnedShader);
            DestroyShader(FragmentShader);
            DestroyShader(SkyVertShader);
            DestroyShader(SkyFragShader);
            DestroyShader(PostVertShader);
            DestroyShader(SsaoFragShader);
            DestroyShader(SsaoBlurFragShader);
            DestroyShader(BloomPrefilterShader);
            DestroyShader(BloomDownsampleShader);
            DestroyShader(BloomUpsampleShader);

            if (!Built)
            {
                DestroyOffscreenPipelines();
                EngineLog::Error("RenderCore", "Vulkan offscreen HDR pipeline creation failed");
                return false;
            }
        }

        const bool Current =
            PipelineGeneration == Context.render_pass_generation &&
            CompositePipeline && StaticSelectionPipeline && SkinnedSelectionPipeline;
        if (Current)
        {
            return true;
        }
        DestroyFinalPipelines();
        VkShaderModule StaticShader = CreateShaderModule(Device,
            SceneStaticVert, sizeof(SceneStaticVert));
        VkShaderModule SkinnedShader = CreateShaderModule(Device,
            SceneSkinnedVert, sizeof(SceneSkinnedVert));
        VkShaderModule FragmentShader = CreateShaderModule(Device,
            SceneFrag, sizeof(SceneFrag));
        VkShaderModule PostVertShader = CreateShaderModule(Device,
            PostProcessVert, sizeof(PostProcessVert));
        VkShaderModule CompositeFragShader = CreateShaderModule(Device,
            CompositeFrag, sizeof(CompositeFrag));

        const bool ShadersReady = StaticShader && SkinnedShader && FragmentShader &&
            PostVertShader && CompositeFragShader;
        const bool PipelinesReady = ShadersReady &&
            CreatePostPipeline(Context.render_pass, PostVertShader, CompositeFragShader,
                true, false, CompositePipeline, "composite pipeline creation") &&
            CreatePipeline(Context.render_pass, StaticShader, FragmentShader, true,
                PipelineBlendKind::Opaque, StaticSelectionPipeline) &&
            CreatePipeline(Context.render_pass, SkinnedShader, FragmentShader, true,
                PipelineBlendKind::Opaque, SkinnedSelectionPipeline);

        DestroyShader(StaticShader);
        DestroyShader(SkinnedShader);
        DestroyShader(FragmentShader);
        DestroyShader(PostVertShader);
        DestroyShader(CompositeFragShader);

        if (!PipelinesReady)
        {
            DestroyFinalPipelines();
            EngineLog::Error("RenderCore", "Vulkan final composite/selection pipeline creation failed");
            return false;
        }
        PipelineGeneration = Context.render_pass_generation;
        return true;
    }

    const TextureResource& ResolveTexture(const GpuResourceId& Id,
        const TextureResource& Fallback, bool& Found)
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
        return Iterator->second;
    }

    uint32_t ComputeEffectiveMaterialFlags(const GpuSceneDraw& Draw)
    {
        bool HasAlbedo = false;
        bool HasNormal = false;
        bool HasMr = false;
        ResolveTexture(Draw.AlbedoTexture, DefaultWhiteTexture, HasAlbedo);
        ResolveTexture(Draw.NormalTexture, DefaultNormalTexture, HasNormal);
        ResolveTexture(Draw.MetallicRoughnessTexture,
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

    bool UpdatePassBuffersAndShadowDescriptor(
        const RmlUiVulkanFrameContext& Context,
        PassResources& Resources,
        const GpuSceneFrame& Frame,
        const FrameData& Data,
        const std::vector<InstanceData>& Instances,
        VkDeviceSize& OutBoneBytes,
        VkDeviceSize& OutInstanceBytes)
    {
        OutBoneBytes = (std::max)(VkDeviceSize(64),
            static_cast<VkDeviceSize>(Frame.SkinMatrixCount) * sizeof(float) * 16);
        OutInstanceBytes = (std::max)(
            VkDeviceSize(sizeof(InstanceData)),
            static_cast<VkDeviceSize>(Instances.size()) * sizeof(InstanceData));
        const bool BuffersReady = EnsureBuffer(Context, sizeof(FrameData),
                VK_BUFFER_USAGE_UNIFORM_BUFFER_BIT, Resources.FrameBuffer) &&
            EnsureBuffer(Context, OutBoneBytes, VK_BUFFER_USAGE_STORAGE_BUFFER_BIT,
                Resources.BoneBuffer) &&
            EnsureBuffer(Context, OutInstanceBytes,
                VK_BUFFER_USAGE_STORAGE_BUFFER_BIT, Resources.InstanceBuffer);
        if (!BuffersReady)
        {
            return false;
        }

        std::memcpy(Resources.FrameBuffer.Mapped, &Data, sizeof(Data));
        if (Frame.SkinMatrixCount > 0)
        {
            std::memcpy(Resources.BoneBuffer.Mapped, Frame.SkinMatrices,
                static_cast<size_t>(Frame.SkinMatrixCount) * sizeof(float) * 16);
        }
        else
        {
            float IdentityMatrix[16];
            SetIdentityMatrix(IdentityMatrix);
            std::memcpy(Resources.BoneBuffer.Mapped, IdentityMatrix, sizeof(IdentityMatrix));
        }
        if (!Instances.empty())
        {
            std::memcpy(Resources.InstanceBuffer.Mapped, Instances.data(),
                Instances.size() * sizeof(InstanceData));
        }
        else
        {
            InstanceData FallbackInstance{};
            SetIdentityMatrix(FallbackInstance.Model);
            std::memcpy(Resources.InstanceBuffer.Mapped, &FallbackInstance, sizeof(FallbackInstance));
        }

        const std::array<VkDescriptorBufferInfo, 3> BufferInfos
        {{
            {Resources.FrameBuffer.Handle, 0, sizeof(FrameData)},
            {Resources.BoneBuffer.Handle, 0, OutBoneBytes},
            {Resources.InstanceBuffer.Handle, 0, OutInstanceBytes},
        }};
        std::array<VkWriteDescriptorSet, 3> Writes{};
        for (uint32_t Index = 0; Index < Writes.size(); ++Index)
        {
            Writes[Index].sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
            Writes[Index].dstSet = Resources.ShadowDescriptorSet;
            Writes[Index].dstBinding = Index;
            Writes[Index].descriptorCount = 1;
            Writes[Index].descriptorType = Index == 0
                ? VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER
                : VK_DESCRIPTOR_TYPE_STORAGE_BUFFER;
            Writes[Index].pBufferInfo = &BufferInfos[Index];
        }
        vkUpdateDescriptorSets(Device, static_cast<uint32_t>(Writes.size()),
            Writes.data(), 0, nullptr);
        return true;
    }

    void UpdateMainDescriptorSet(PassResources& Resources,
        VkDeviceSize BoneBytes, VkDeviceSize InstanceBytes,
        VkImageView ShadowView)
    {
        const std::array<VkDescriptorBufferInfo, 3> BufferInfos
        {{
            {Resources.FrameBuffer.Handle, 0, sizeof(FrameData)},
            {Resources.BoneBuffer.Handle, 0, BoneBytes},
            {Resources.InstanceBuffer.Handle, 0, InstanceBytes},
        }};
        const VkDescriptorImageInfo ShadowInfo
        {
            ShadowSampler,
            ShadowView,
            VK_IMAGE_LAYOUT_DEPTH_STENCIL_READ_ONLY_OPTIMAL
        };
        std::array<VkWriteDescriptorSet, 4> Writes{};
        for (uint32_t Index = 0; Index < 3; ++Index)
        {
            Writes[Index].sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
            Writes[Index].dstSet = Resources.DescriptorSet;
            Writes[Index].dstBinding = Index;
            Writes[Index].descriptorCount = 1;
            Writes[Index].descriptorType = Index == 0
                ? VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER
                : VK_DESCRIPTOR_TYPE_STORAGE_BUFFER;
            Writes[Index].pBufferInfo = &BufferInfos[Index];
        }
        Writes[3].sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
        Writes[3].dstSet = Resources.DescriptorSet;
        Writes[3].dstBinding = 3;
        Writes[3].descriptorCount = 1;
        Writes[3].descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER;
        Writes[3].pImageInfo = &ShadowInfo;
        vkUpdateDescriptorSets(Device, static_cast<uint32_t>(Writes.size()),
            Writes.data(), 0, nullptr);
    }

    bool ExecuteOffscreenPasses(
        PassResources& Pass,
        bool ShadowActive,
        uint32_t ShadowSize,
        bool RenderSkyDome,
        bool SsaoEnabled,
        bool BloomEnabled,
        float BloomRadius,
        uint32_t ViewportWidth,
        uint32_t ViewportHeight,
        const std::vector<StaticBatch>& StaticBatches,
        const std::vector<DrawRecord>& DrawRecords,
        const std::vector<DrawRecord>& TransparentRecords,
        const std::unordered_map<MaterialKey, VkDescriptorSet, MaterialKeyHash>& MaterialSets)
    {
        if (!ResultSucceeded(vkResetCommandPool(Device, Pass.OffscreenCommandPool, 0),
            "offscreen command pool reset"))
        {
            return false;
        }
        VkCommandBufferBeginInfo BeginInfo{};
        BeginInfo.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO;
        BeginInfo.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
        VkCommandBuffer Cmd = Pass.OffscreenCommandBuffer;
        if (!ResultSucceeded(vkBeginCommandBuffer(Cmd, &BeginInfo),
            "offscreen command buffer begin"))
        {
            return false;
        }

        const auto SetDynamicExtent = [&](uint32_t Width, uint32_t Height)
        {
            VkViewport Viewport{};
            Viewport.x = 0.0f;
            Viewport.y = 0.0f;
            Viewport.width = static_cast<float>(Width);
            Viewport.height = static_cast<float>(Height);
            Viewport.minDepth = 0.0f;
            Viewport.maxDepth = 1.0f;
            const VkRect2D Scissor{{0, 0}, {Width, Height}};
            vkCmdSetViewport(Cmd, 0, 1, &Viewport);
            vkCmdSetScissor(Cmd, 0, 1, &Scissor);
        };

        // 1. Shadow Pass
        if (ShadowActive)
        {
            VkClearValue ShadowClear{};
            ShadowClear.depthStencil = {1.0f, 0};
            VkRenderPassBeginInfo ShadowPassBegin{};
            ShadowPassBegin.sType = VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO;
            ShadowPassBegin.renderPass = ShadowRenderPass;
            ShadowPassBegin.framebuffer = Pass.ShadowFramebuffer;
            ShadowPassBegin.renderArea.offset = {0, 0};
            ShadowPassBegin.renderArea.extent = {ShadowSize, ShadowSize};
            ShadowPassBegin.clearValueCount = 1;
            ShadowPassBegin.pClearValues = &ShadowClear;
            vkCmdBeginRenderPass(Cmd, &ShadowPassBegin, VK_SUBPASS_CONTENTS_INLINE);

            SetDynamicExtent(ShadowSize, ShadowSize);
            vkCmdBindDescriptorSets(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS,
                ShadowPipelineLayout, 0, 1, &Pass.ShadowDescriptorSet, 0, nullptr);

            vkCmdBindPipeline(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, ShadowStaticPipeline);
            for (const StaticBatch& Batch : StaticBatches)
            {
                if (Batch.ShadowCount == 0)
                {
                    continue;
                }
                const auto& Mesh = Meshes.at(Batch.Resource);
                const VkDeviceSize Offset = 0;
                vkCmdBindVertexBuffers(Cmd, 0, 1, &Mesh.VertexBuffer.Handle, &Offset);
                vkCmdDraw(Cmd, Mesh.VertexCount, Batch.ShadowCount, 0, Batch.FirstInstance);
            }

            vkCmdBindPipeline(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, ShadowSkinnedPipeline);
            for (const DrawRecord& Record : DrawRecords)
            {
                if (!Record.Skinned ||
                    Record.BlendMode != MaterialBlendOpaque ||
                    (Record.Draw->MaterialFlags & MaterialFlagCastShadow) == 0)
                {
                    continue;
                }
                const auto& Mesh = Meshes.at(Record.Resource);
                const VkDeviceSize Offset = 0;
                vkCmdBindVertexBuffers(Cmd, 0, 1, &Mesh.VertexBuffer.Handle, &Offset);
                vkCmdDraw(Cmd, Mesh.VertexCount, 1, 0, Record.InstanceIndex);
            }

            vkCmdEndRenderPass(Cmd);
        }

        // 2. HDR Scene Pass (RGBA16F color + D32F depth -> SHADER_READ_ONLY_OPTIMAL)
        std::array<VkClearValue, 2> HdrClears{};
        HdrClears[0].color.float32[0] = 0.008f;
        HdrClears[0].color.float32[1] = 0.011f;
        HdrClears[0].color.float32[2] = 0.017f;
        HdrClears[0].color.float32[3] = 1.0f;
        HdrClears[1].depthStencil = {1.0f, 0};
        VkRenderPassBeginInfo HdrPassBegin{};
        HdrPassBegin.sType = VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO;
        HdrPassBegin.renderPass = HdrSceneRenderPass;
        HdrPassBegin.framebuffer = Pass.HdrFramebuffer;
        HdrPassBegin.renderArea.offset = {0, 0};
        HdrPassBegin.renderArea.extent = {ViewportWidth, ViewportHeight};
        HdrPassBegin.clearValueCount = static_cast<uint32_t>(HdrClears.size());
        HdrPassBegin.pClearValues = HdrClears.data();
        vkCmdBeginRenderPass(Cmd, &HdrPassBegin, VK_SUBPASS_CONTENTS_INLINE);

        SetDynamicExtent(ViewportWidth, ViewportHeight);

        if (RenderSkyDome)
        {
            vkCmdBindPipeline(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, SkyDomePipeline);
            vkCmdBindDescriptorSets(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS,
                SkyPipelineLayout, 0, 1, &Pass.DescriptorSet, 0, nullptr);
            vkCmdDraw(Cmd, 3, 1, 0, 0);
        }

        vkCmdBindDescriptorSets(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS,
            PipelineLayout, 0, 1, &Pass.DescriptorSet, 0, nullptr);
        const uint32_t FillPass = 0;
        vkCmdPushConstants(Cmd, PipelineLayout, VK_SHADER_STAGE_FRAGMENT_BIT,
            0, sizeof(FillPass), &FillPass);

        vkCmdBindPipeline(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, StaticPipeline);
        for (const StaticBatch& Batch : StaticBatches)
        {
            const VkDescriptorSet MatSet = MaterialSets.at(Batch.Material);
            vkCmdBindDescriptorSets(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS,
                PipelineLayout, 1, 1, &MatSet, 0, nullptr);
            const auto& Mesh = Meshes.at(Batch.Resource);
            const VkDeviceSize Offset = 0;
            vkCmdBindVertexBuffers(Cmd, 0, 1, &Mesh.VertexBuffer.Handle, &Offset);
            vkCmdDraw(Cmd, Mesh.VertexCount,
                static_cast<uint32_t>(Batch.Draws.size()), 0, Batch.FirstInstance);
        }

        vkCmdBindPipeline(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, SkinnedPipeline);
        for (const DrawRecord& Record : DrawRecords)
        {
            if (!Record.Skinned || Record.BlendMode != MaterialBlendOpaque)
            {
                continue;
            }
            const VkDescriptorSet MatSet = MaterialSets.at(Record.Material);
            vkCmdBindDescriptorSets(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS,
                PipelineLayout, 1, 1, &MatSet, 0, nullptr);
            const auto& Mesh = Meshes.at(Record.Resource);
            const VkDeviceSize Offset = 0;
            vkCmdBindVertexBuffers(Cmd, 0, 1, &Mesh.VertexBuffer.Handle, &Offset);
            vkCmdDraw(Cmd, Mesh.VertexCount, 1, 0, Record.InstanceIndex);
        }

        if (!TransparentRecords.empty())
        {
            VkPipeline BoundPipeline = VK_NULL_HANDLE;
            size_t TransparentIndex = 0;
            while (TransparentIndex < TransparentRecords.size())
            {
                const DrawRecord& First = TransparentRecords[TransparentIndex];
                VkPipeline TargetPipeline = VK_NULL_HANDLE;
                if (First.BlendMode == MaterialBlendAdditive)
                {
                    TargetPipeline = First.Skinned
                        ? SkinnedAdditivePipeline
                        : StaticAdditivePipeline;
                }
                else
                {
                    TargetPipeline = First.Skinned
                        ? SkinnedAlphaBlendPipeline
                        : StaticAlphaBlendPipeline;
                }
                if (TargetPipeline != BoundPipeline)
                {
                    vkCmdBindPipeline(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, TargetPipeline);
                    BoundPipeline = TargetPipeline;
                }
                const VkDescriptorSet MatSet = MaterialSets.at(First.Material);
                vkCmdBindDescriptorSets(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS,
                    PipelineLayout, 1, 1, &MatSet, 0, nullptr);
                const auto& Mesh = Meshes.at(First.Resource);
                const VkDeviceSize Offset = 0;
                vkCmdBindVertexBuffers(Cmd, 0, 1, &Mesh.VertexBuffer.Handle, &Offset);

                size_t RunEnd = TransparentIndex + 1;
                if (!First.Skinned)
                {
                    while (RunEnd < TransparentRecords.size())
                    {
                        const DrawRecord& Candidate = TransparentRecords[RunEnd];
                        if (Candidate.Skinned ||
                            Candidate.BlendMode != First.BlendMode ||
                            !(Candidate.Resource == First.Resource) ||
                            !(Candidate.Material == First.Material) ||
                            Candidate.InstanceIndex != First.InstanceIndex +
                                static_cast<uint32_t>(RunEnd - TransparentIndex))
                        {
                            break;
                        }
                        ++RunEnd;
                    }
                }
                vkCmdDraw(Cmd, Mesh.VertexCount,
                    static_cast<uint32_t>(RunEnd - TransparentIndex), 0,
                    First.InstanceIndex);
                TransparentIndex = RunEnd;
            }
        }

        vkCmdEndRenderPass(Cmd);

        const auto DrawPostPass = [&](VkRenderPass RenderPass,
            VkFramebuffer Framebuffer, uint32_t Width, uint32_t Height,
            VkPipeline Pipeline, VkDescriptorSet TextureSet,
            const float PushParams[4])
        {
            VkRenderPassBeginInfo PostBegin{};
            PostBegin.sType = VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO;
            PostBegin.renderPass = RenderPass;
            PostBegin.framebuffer = Framebuffer;
            PostBegin.renderArea.offset = {0, 0};
            PostBegin.renderArea.extent = {Width, Height};
            vkCmdBeginRenderPass(Cmd, &PostBegin, VK_SUBPASS_CONTENTS_INLINE);
            SetDynamicExtent(Width, Height);
            vkCmdBindPipeline(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, Pipeline);
            const std::array<VkDescriptorSet, 2> Sets
            {{
                Pass.DescriptorSet,
                TextureSet,
            }};
            vkCmdBindDescriptorSets(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS,
                PostProcessPipelineLayout, 0, static_cast<uint32_t>(Sets.size()),
                Sets.data(), 0, nullptr);
            if (PushParams != nullptr)
            {
                vkCmdPushConstants(Cmd, PostProcessPipelineLayout,
                    VK_SHADER_STAGE_FRAGMENT_BIT, 0, sizeof(float) * 4, PushParams);
            }
            vkCmdDraw(Cmd, 3, 1, 0, 0);
            vkCmdEndRenderPass(Cmd);
        };

        // 3. SSAO + Separable Bilateral Blur
        if (SsaoEnabled)
        {
            DrawPostPass(SsaoRenderPass, Pass.SsaoTarget.Framebuffer,
                ViewportWidth, ViewportHeight, SsaoPipeline, Pass.SsaoSet, nullptr);
            const float BlurHParams[4] =
            {
                1.0f / static_cast<float>(ViewportWidth),
                0.0f,
                0.0f,
                0.0f,
            };
            DrawPostPass(SsaoRenderPass, Pass.SsaoBlurTempTarget.Framebuffer,
                ViewportWidth, ViewportHeight, SsaoBlurPipeline,
                Pass.SsaoBlurHSet, BlurHParams);
            const float BlurVParams[4] =
            {
                0.0f,
                1.0f / static_cast<float>(ViewportHeight),
                0.0f,
                0.0f,
            };
            DrawPostPass(SsaoRenderPass, Pass.SsaoTarget.Framebuffer,
                ViewportWidth, ViewportHeight, SsaoBlurPipeline,
                Pass.SsaoBlurVSet, BlurVParams);
        }

        // 4. 4-Mip HDR Bloom
        if (BloomEnabled)
        {
            const float PrefilterParams[4] =
            {
                1.0f / static_cast<float>(ViewportWidth),
                1.0f / static_cast<float>(ViewportHeight),
                0.0f,
                0.0f,
            };
            DrawPostPass(BloomWriteRenderPass, Pass.BloomMips[0].Framebuffer,
                Pass.BloomMips[0].Width, Pass.BloomMips[0].Height,
                BloomPrefilterPipeline, Pass.BloomPrefilterSet, PrefilterParams);

            for (uint32_t Index = 1; Index < BloomMipCount; ++Index)
            {
                const RenderTarget2D& SrcMip = Pass.BloomMips[Index - 1];
                const RenderTarget2D& DstMip = Pass.BloomMips[Index];
                const float DownParams[4] =
                {
                    1.0f / static_cast<float>(SrcMip.Width),
                    1.0f / static_cast<float>(SrcMip.Height),
                    0.0f,
                    0.0f,
                };
                DrawPostPass(BloomWriteRenderPass, DstMip.Framebuffer,
                    DstMip.Width, DstMip.Height, BloomDownsamplePipeline,
                    Pass.BloomDownsampleSets[Index - 1], DownParams);
            }

            for (uint32_t Step = 0; Step < BloomMipCount - 1; ++Step)
            {
                const uint32_t SrcIndex = (BloomMipCount - 1) - Step;
                const uint32_t DstIndex = SrcIndex - 1;
                const RenderTarget2D& SrcMip = Pass.BloomMips[SrcIndex];
                const RenderTarget2D& DstMip = Pass.BloomMips[DstIndex];
                const float UpParams[4] =
                {
                    1.0f / static_cast<float>(SrcMip.Width),
                    1.0f / static_cast<float>(SrcMip.Height),
                    BloomRadius,
                    0.0f,
                };
                DrawPostPass(BloomAdditiveRenderPass, DstMip.Framebuffer,
                    DstMip.Width, DstMip.Height, BloomUpsamplePipeline,
                    Pass.BloomUpsampleSets[Step], UpParams);
            }
        }

        if (!ResultSucceeded(vkEndCommandBuffer(Cmd), "offscreen command buffer end"))
        {
            return false;
        }

        VkSubmitInfo SubmitInfo{};
        SubmitInfo.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO;
        SubmitInfo.commandBufferCount = 1;
        SubmitInfo.pCommandBuffers = &Cmd;
        if (!ResultSucceeded(vkQueueSubmit(GraphicsQueue, 1, &SubmitInfo,
            Pass.OffscreenFence), "offscreen queue submit"))
        {
            return false;
        }
        const bool Waited = ResultSucceeded(
            vkWaitForFences(Device, 1, &Pass.OffscreenFence, VK_TRUE, UINT64_MAX),
            "offscreen fence wait");
        const bool Reset = Waited && ResultSucceeded(
            vkResetFences(Device, 1, &Pass.OffscreenFence), "offscreen fence reset");
        return Reset;
    }

    void DestroyMesh(Mesh& Value)
    {
        DestroyBuffer(Device, Value.VertexBuffer);
        Value = {};
    }
};

GpuSceneRenderer_Vulkan::GpuSceneRenderer_Vulkan() :
    State(std::make_unique<Impl>())
{
}

GpuSceneRenderer_Vulkan::~GpuSceneRenderer_Vulkan()
{
    Shutdown();
}

void GpuSceneRenderer_Vulkan::SetDeviceContext(
    const RmlUiVulkanDeviceContext* DeviceContext)
{
    if (!State || !DeviceContext)
    {
        return;
    }
    State->GraphicsQueue = DeviceContext->queue_graphics;
    State->GraphicsQueueFamily = DeviceContext->queue_index_graphics;
    State->HasGraphicsQueue = State->GraphicsQueue != VK_NULL_HANDLE;
}

void GpuSceneRenderer_Vulkan::BeginFrame()
{
    if (!State)
    {
        return;
    }
    State->CurrentPass = 0;
    if (!State->Device)
    {
        return;
    }
    ++State->FrameNumber;
    for (auto Iterator = State->Meshes.begin(); Iterator != State->Meshes.end();)
    {
        if (State->FrameNumber > Iterator->second.LastUsedFrame + FrameSlotCount)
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
            DestroyTextureResource(State->Device, Iterator->second);
            Iterator = State->Textures.erase(Iterator);
        }
        else
        {
            ++Iterator;
        }
    }
}

bool GpuSceneRenderer_Vulkan::EnsureMesh(
    const RmlUiVulkanFrameContext& Context, const GpuMeshUpload* Upload)
{
    if (!Upload || !Upload->Vertices || Upload->VertexCount == 0 ||
        !State->EnsureDevice(Context))
    {
        return false;
    }
    auto Existing = State->Meshes.find(Upload->Resource);
    if (Existing != State->Meshes.end())
    {
        Existing->second.LastUsedFrame = State->FrameNumber;
        return true;
    }
    Impl::Mesh Mesh{};
    const VkDeviceSize Size =
        static_cast<VkDeviceSize>(Upload->VertexCount) * sizeof(GpuSceneVertex);
    if (!CreateBuffer(Context, Size, VK_BUFFER_USAGE_VERTEX_BUFFER_BIT,
        Mesh.VertexBuffer))
    {
        return false;
    }
    std::memcpy(Mesh.VertexBuffer.Mapped, Upload->Vertices,
        static_cast<size_t>(Size));
    Mesh.VertexCount = Upload->VertexCount;
    Mesh.Skinned = Upload->Skinned != 0;
    Mesh.LastUsedFrame = State->FrameNumber;
    State->Meshes.emplace(Upload->Resource, std::move(Mesh));
    return true;
}

bool GpuSceneRenderer_Vulkan::EnsureTexture(
    const RmlUiVulkanFrameContext& Context, const GpuTextureUpload* Upload)
{
    if (!Upload || Upload->Resource.IsZero() || !Upload->Pixels ||
        Upload->Width == 0 || Upload->Height == 0 ||
        Upload->Width > MaximumTextureDimension ||
        Upload->Height > MaximumTextureDimension ||
        !State->EnsureDevice(Context))
    {
        return false;
    }
    auto Existing = State->Textures.find(Upload->Resource);
    if (Existing != State->Textures.end())
    {
        Existing->second.LastUsedFrame = State->FrameNumber;
        return true;
    }
    TextureResource Resource{};
    if (!State->UploadTextureResource(Context, Upload->Pixels,
        Upload->Width, Upload->Height,
        static_cast<GpuTextureFormat>(Upload->Format),
        Upload->WrapU, Upload->WrapV, Upload->Filter,
        Upload->GenerateMipmaps != 0, Resource))
    {
        return false;
    }
    State->Textures.emplace(Upload->Resource, Resource);
    return true;
}

bool GpuSceneRenderer_Vulkan::Render(
    const RmlUiVulkanFrameContext& Context, const GpuSceneFrame* Frame)
{
    if (!Frame || !Context.command_buffer || !State->EnsureDevice(Context) ||
        !State->EnsurePipelines(Context))
    {
        return false;
    }
    for (uint32_t Index = 0; Index < Frame->DrawCount; ++Index)
    {
        const GpuSceneDraw& Draw = Frame->Draws[Index];
        if (!State->Meshes.contains(Draw.Resource) ||
            Draw.SkinMatrixOffset + Draw.SkinMatrixCount > Frame->SkinMatrixCount)
        {
            return false;
        }
    }

    const int32_t ViewportX = static_cast<int32_t>(Frame->ViewportX);
    const int32_t ViewportY = static_cast<int32_t>(Frame->ViewportY);
    const uint32_t ViewportWidth = static_cast<uint32_t>(Frame->ViewportWidth);
    const uint32_t ViewportHeight = static_cast<uint32_t>(Frame->ViewportHeight);
    const bool ViewportValid = ViewportX >= 0 && ViewportY >= 0 &&
        ViewportWidth > 0 && ViewportHeight > 0 &&
        static_cast<uint32_t>(ViewportX) + ViewportWidth <= Context.extent.width &&
        static_cast<uint32_t>(ViewportY) + ViewportHeight <= Context.extent.height;
    if (!ViewportValid)
    {
        return false;
    }

    std::vector<StaticBatch> StaticBatches;
    std::unordered_map<StaticBatchKey, size_t, StaticBatchKeyHash> StaticBatchIndices;
    std::vector<DrawRecord> SkinnedRecords;
    std::vector<TransparentSortRecord> TransparentItems;
    for (uint32_t Index = 0; Index < Frame->DrawCount; ++Index)
    {
        const GpuSceneDraw& Draw = Frame->Draws[Index];
        const auto& Mesh = State->Meshes.at(Draw.Resource);
        const MaterialKey MatKey
        {
            Draw.AlbedoTexture,
            Draw.NormalTexture,
            Draw.MetallicRoughnessTexture
        };
        const uint32_t BlendMode = GetBlendMode(Draw.MaterialFlags);
        if (IsTransparentBlendMode(BlendMode))
        {
            const float Dx = Draw.Model[12] - Frame->CameraPosition[0];
            const float Dy = Draw.Model[13] - Frame->CameraPosition[1];
            const float Dz = Draw.Model[14] - Frame->CameraPosition[2];
            TransparentSortRecord Item{};
            Item.Resource = Draw.Resource;
            Item.Material = MatKey;
            Item.Draw = &Draw;
            Item.OriginalIndex = Index;
            Item.BlendMode = BlendMode;
            Item.DistanceSq = Dx * Dx + Dy * Dy + Dz * Dz;
            Item.Skinned = Mesh.Skinned;
            TransparentItems.push_back(Item);
            continue;
        }
        if (Mesh.Skinned)
        {
            SkinnedRecords.push_back({Draw.Resource, MatKey, &Draw, 0, MaterialBlendOpaque, true});
            continue;
        }
        const StaticBatchKey BatchKey{Draw.Resource, MatKey};
        auto Iterator = StaticBatchIndices.find(BatchKey);
        if (Iterator == StaticBatchIndices.end())
        {
            const size_t BatchIndex = StaticBatches.size();
            StaticBatchIndices.emplace(BatchKey, BatchIndex);
            StaticBatches.push_back({Draw.Resource, MatKey, {}, 0, 0});
            Iterator = StaticBatchIndices.find(BatchKey);
        }
        StaticBatches[Iterator->second].Draws.push_back(&Draw);
    }
    std::sort(TransparentItems.begin(), TransparentItems.end(),
        [](const TransparentSortRecord& Left, const TransparentSortRecord& Right)
        {
            if (Left.DistanceSq != Right.DistanceSq)
            {
                return Left.DistanceSq > Right.DistanceSq;
            }
            return Left.OriginalIndex < Right.OriginalIndex;
        });

    std::vector<InstanceData> Instances;
    Instances.reserve(Frame->DrawCount);
    std::vector<DrawRecord> DrawRecords;
    DrawRecords.reserve(Frame->DrawCount);
    std::vector<DrawRecord> TransparentRecords;
    TransparentRecords.reserve(TransparentItems.size());
    const auto AppendInstance = [&](const GpuSceneDraw& Draw,
        const GpuResourceId& Resource, const MaterialKey& MatKey,
        uint32_t BlendMode, bool Skinned) -> uint32_t
    {
        InstanceData Instance{};
        std::memcpy(Instance.Model, Draw.Model, sizeof(Instance.Model));
        std::memcpy(Instance.Color, Draw.Color, sizeof(Instance.Color));
        Instance.Material[0] = Draw.Metallic;
        Instance.Material[1] = Draw.Roughness;
        Instance.Material[2] = Draw.NormalScale;
        Instance.Material[3] = 0.0f;
        Instance.BoneOffset = Draw.SkinMatrixOffset;
        Instance.BoneCount = Draw.SkinMatrixCount;
        Instance.Flags = Draw.Flags;
        Instance.MaterialFlags = State->ComputeEffectiveMaterialFlags(Draw);
        Instance.Emissive[0] = Draw.EmissiveColor[0];
        Instance.Emissive[1] = Draw.EmissiveColor[1];
        Instance.Emissive[2] = Draw.EmissiveColor[2];
        Instance.Emissive[3] = Draw.EmissiveIntensity;
        const uint32_t InstanceIndex = static_cast<uint32_t>(Instances.size());
        Instances.push_back(Instance);
        DrawRecords.push_back({Resource, MatKey, &Draw, InstanceIndex, BlendMode, Skinned});
        return InstanceIndex;
    };

    for (StaticBatch& Batch : StaticBatches)
    {
        Batch.FirstInstance = static_cast<uint32_t>(Instances.size());
        Batch.ShadowCount = 0;
        for (const GpuSceneDraw* Draw : Batch.Draws)
        {
            if ((Draw->MaterialFlags & MaterialFlagCastShadow) != 0)
            {
                AppendInstance(*Draw, Batch.Resource, Batch.Material,
                    MaterialBlendOpaque, false);
                ++Batch.ShadowCount;
            }
        }
        for (const GpuSceneDraw* Draw : Batch.Draws)
        {
            if ((Draw->MaterialFlags & MaterialFlagCastShadow) == 0)
            {
                AppendInstance(*Draw, Batch.Resource, Batch.Material,
                    MaterialBlendOpaque, false);
            }
        }
    }
    for (DrawRecord& Record : SkinnedRecords)
    {
        AppendInstance(*Record.Draw, Record.Resource, Record.Material,
            MaterialBlendOpaque, true);
    }
    for (const TransparentSortRecord& Item : TransparentItems)
    {
        const uint32_t InstanceIndex = AppendInstance(*Item.Draw, Item.Resource,
            Item.Material, Item.BlendMode, Item.Skinned);
        TransparentRecords.push_back({Item.Resource, Item.Material, Item.Draw,
            InstanceIndex, Item.BlendMode, Item.Skinned});
    }

    FrameData Data{};
    std::memcpy(Data.ViewProjection, Frame->ViewProjection,
        sizeof(Data.ViewProjection));
    std::memcpy(Data.ShadowViewProjection, Frame->ShadowViewProjection,
        sizeof(Data.ShadowViewProjection));
    std::memcpy(Data.CameraPosition, Frame->CameraPosition,
        sizeof(Frame->CameraPosition));
    std::memcpy(Data.SkyRadiance, Frame->SkyRadiance,
        sizeof(Frame->SkyRadiance));
    const uint32_t DirCount = (std::min)(Frame->LightCount, MaximumDirectionalLights);
    const uint32_t PointCount = (std::min)(Frame->PointLightCount, MaximumPointLights);
    const uint32_t SpotCount = (std::min)(Frame->SpotLightCount, MaximumSpotLights);
    int32_t ShadowLightIndex = -1;
    float ShadowBias = 0.0015f;
    for (uint32_t Index = 0; Index < DirCount; ++Index)
    {
        const auto& Light = Frame->Lights[Index];
        std::memcpy(Data.DirLightDirections[Index], Light.Direction, sizeof(float) * 3);
        std::memcpy(Data.DirLightRadiances[Index], Light.Radiance, sizeof(float) * 3);
        if (ShadowLightIndex < 0 && Light.CastShadows != 0)
        {
            ShadowLightIndex = static_cast<int32_t>(Index);
            ShadowBias = Light.ShadowBias;
        }
    }
    for (uint32_t Index = 0; Index < PointCount; ++Index)
    {
        const auto& Light = Frame->PointLights[Index];
        std::memcpy(Data.PointLightPosRange[Index], Light.Position, sizeof(float) * 3);
        Data.PointLightPosRange[Index][3] = Light.Range;
        std::memcpy(Data.PointLightRadiances[Index], Light.Radiance, sizeof(float) * 3);
    }
    for (uint32_t Index = 0; Index < SpotCount; ++Index)
    {
        const auto& Light = Frame->SpotLights[Index];
        std::memcpy(Data.SpotLightPosRange[Index], Light.Position, sizeof(float) * 3);
        Data.SpotLightPosRange[Index][3] = Light.Range;
        std::memcpy(Data.SpotLightDirInner[Index], Light.Direction, sizeof(float) * 3);
        Data.SpotLightDirInner[Index][3] = Light.InnerConeCos;
        std::memcpy(Data.SpotLightRadOuter[Index], Light.Radiance, sizeof(float) * 3);
        Data.SpotLightRadOuter[Index][3] = Light.OuterConeCos;
    }

    const uint32_t ShadowSize = ClampShadowSize(Frame->ShadowMapSize);
    bool ShadowActive = Frame->ShadowEnabled != 0 && ShadowLightIndex >= 0;
    Data.ShadowParams[0] = ShadowActive ? 1.0f : 0.0f;
    Data.ShadowParams[1] = ShadowBias;
    Data.ShadowParams[2] = Frame->ShadowNormalBias;
    Data.ShadowParams[3] = 1.0f / static_cast<float>(ShadowSize);
    Data.Counts[0] = static_cast<int32_t>(DirCount);
    Data.Counts[1] = static_cast<int32_t>(PointCount);
    Data.Counts[2] = static_cast<int32_t>(SpotCount);
    Data.Counts[3] = ShadowLightIndex;
    InvertMatrix4x4(Frame->ViewProjection, Data.InverseViewProjection);
    const bool RenderSkyDome = (Frame->EnvironmentFlags & EnvironmentFlagRenderSkyDome) != 0;
    const bool FogEnabled = (Frame->EnvironmentFlags & EnvironmentFlagFogEnabled) != 0;
    std::memcpy(Data.SkyZenith, Frame->SkyZenithColor, sizeof(float) * 3);
    Data.SkyZenith[3] = RenderSkyDome ? 1.0f : 0.0f;
    std::memcpy(Data.SkyHorizon, Frame->SkyHorizonColor, sizeof(float) * 3);
    Data.SkyHorizon[3] = FogEnabled ? 1.0f : 0.0f;
    std::memcpy(Data.SkyGround, Frame->SkyGroundColor, sizeof(float) * 3);
    Data.SkyGround[3] = Frame->FogStart;
    std::memcpy(Data.FogColorDensity, Frame->FogColor, sizeof(float) * 3);
    Data.FogColorDensity[3] = Frame->FogDensity;

    const bool BloomEnabled =
        (Frame->PostProcessFlags & PostProcessFlagBloomEnabled) != 0;
    const bool SsaoEnabled =
        (Frame->PostProcessFlags & PostProcessFlagSsaoEnabled) != 0;
    const float BloomRadius = (std::max)(Frame->BloomRadius, 0.1f);
    Data.PostProcessParams0[0] = static_cast<float>(Frame->ToneMappingMode);
    Data.PostProcessParams0[1] = (std::max)(Frame->Exposure, 0.0f);
    Data.PostProcessParams0[2] = (std::clamp)(Frame->VignetteIntensity, 0.0f, 1.0f);
    Data.PostProcessParams0[3] = (std::max)(Frame->IblIntensity, 0.0f);
    Data.PostProcessParams1[0] = BloomEnabled ? 1.0f : 0.0f;
    Data.PostProcessParams1[1] = (std::max)(Frame->BloomThreshold, 0.0f);
    Data.PostProcessParams1[2] = (std::max)(Frame->BloomIntensity, 0.0f);
    Data.PostProcessParams1[3] = BloomRadius;
    Data.PostProcessParams2[0] = SsaoEnabled ? 1.0f : 0.0f;
    Data.PostProcessParams2[1] = (std::max)(Frame->SsaoRadius, 0.01f);
    Data.PostProcessParams2[2] = (std::max)(Frame->SsaoIntensity, 0.0f);
    Data.PostProcessParams2[3] = (std::max)(Frame->SsaoBias, 0.0001f);
    Data.ViewportParams[0] = static_cast<float>(ViewportWidth);
    Data.ViewportParams[1] = static_cast<float>(ViewportHeight);
    Data.ViewportParams[2] = 1.0f / static_cast<float>(ViewportWidth);
    Data.ViewportParams[3] = 1.0f / static_cast<float>(ViewportHeight);

    Impl::PassResources* Pass = State->AcquirePassResources(Context);
    if (!Pass)
    {
        return false;
    }
    if (!State->EnsurePassRenderTargets(*Pass, ViewportWidth, ViewportHeight))
    {
        return false;
    }
    if (ShadowActive && !State->EnsurePassShadowTarget(*Pass, ShadowSize))
    {
        ShadowActive = false;
        Data.ShadowParams[0] = 0.0f;
    }

    VkDeviceSize BoneBytes = 0;
    VkDeviceSize InstanceBytes = 0;
    if (!State->UpdatePassBuffersAndShadowDescriptor(Context, *Pass, *Frame,
        Data, Instances, BoneBytes, InstanceBytes))
    {
        return false;
    }
    State->UpdateMainDescriptorSet(*Pass, BoneBytes, InstanceBytes,
        ShadowActive ? Pass->ShadowView : State->DefaultShadowView);

    Impl::FrameSlot& Slot = State->Frames[Context.frame_slot % FrameSlotCount];
    std::unordered_map<MaterialKey, VkDescriptorSet, MaterialKeyHash> PassMaterialSets;
    const auto GetMaterialSet = [&](const MaterialKey& Key) -> VkDescriptorSet
    {
        auto Existing = PassMaterialSets.find(Key);
        if (Existing != PassMaterialSets.end())
        {
            return Existing->second;
        }
        bool Ignored = false;
        const auto& Albedo = State->ResolveTexture(Key.Albedo,
            State->DefaultWhiteTexture, Ignored);
        const auto& Normal = State->ResolveTexture(Key.Normal,
            State->DefaultNormalTexture, Ignored);
        const auto& Mr = State->ResolveTexture(Key.MetallicRoughness,
            State->DefaultMetallicRoughnessTexture, Ignored);
        const VkDescriptorSet Set = State->AcquireMaterialDescriptorSet(
            Slot, Albedo, Normal, Mr);
        if (Set != VK_NULL_HANDLE)
        {
            PassMaterialSets.emplace(Key, Set);
        }
        return Set;
    };

    const MaterialKey DefaultMatKey{};
    const VkDescriptorSet DefaultMaterialSet = GetMaterialSet(DefaultMatKey);
    if (DefaultMaterialSet == VK_NULL_HANDLE)
    {
        return false;
    }
    for (const StaticBatch& Batch : StaticBatches)
    {
        if (GetMaterialSet(Batch.Material) == VK_NULL_HANDLE)
        {
            return false;
        }
    }
    for (const DrawRecord& Record : DrawRecords)
    {
        if (GetMaterialSet(Record.Material) == VK_NULL_HANDLE)
        {
            return false;
        }
    }

    for (DrawRecord& Record : DrawRecords)
    {
        State->Meshes.at(Record.Resource).LastUsedFrame = State->FrameNumber;
    }

    if (!State->ExecuteOffscreenPasses(*Pass, ShadowActive, ShadowSize,
        RenderSkyDome, SsaoEnabled, BloomEnabled, BloomRadius,
        ViewportWidth, ViewportHeight, StaticBatches, DrawRecords,
        TransparentRecords, PassMaterialSets))
    {
        return false;
    }

    const VkImageView CompositeSsaoView = SsaoEnabled
        ? Pass->SsaoTarget.View
        : State->DefaultWhiteTexture.View;
    const VkImageView CompositeBloomView = BloomEnabled
        ? Pass->BloomMips[0].View
        : State->DefaultBlackTexture.View;
    State->UpdatePostDescriptorSet(Pass->CompositeSet,
        State->LinearClampSampler, Pass->HdrColorView,
        State->NearestClampSampler, Pass->HdrDepthView,
        State->LinearClampSampler, CompositeSsaoView,
        State->LinearClampSampler, CompositeBloomView);

    VkViewport Viewport{};
    Viewport.x = Frame->ViewportX;
    Viewport.y = Frame->ViewportY;
    Viewport.width = Frame->ViewportWidth;
    Viewport.height = Frame->ViewportHeight;
    Viewport.minDepth = 0.0f;
    Viewport.maxDepth = 1.0f;
    const VkRect2D Scissor{{ViewportX, ViewportY},
        {ViewportWidth, ViewportHeight}};
    vkCmdSetViewport(Context.command_buffer, 0, 1, &Viewport);
    vkCmdSetScissor(Context.command_buffer, 0, 1, &Scissor);

    // 5. Composite & ToneMapping into active Context.render_pass (writes gl_FragDepth)
    vkCmdBindPipeline(Context.command_buffer, VK_PIPELINE_BIND_POINT_GRAPHICS,
        State->CompositePipeline);
    const std::array<VkDescriptorSet, 2> CompositeSets
    {{
        Pass->DescriptorSet,
        Pass->CompositeSet,
    }};
    vkCmdBindDescriptorSets(Context.command_buffer, VK_PIPELINE_BIND_POINT_GRAPHICS,
        State->PostProcessPipelineLayout, 0,
        static_cast<uint32_t>(CompositeSets.size()), CompositeSets.data(), 0, nullptr);
    vkCmdDraw(Context.command_buffer, 3, 1, 0, 0);

    // 6. Selection Wireframe directly on final target (un-bloomed, un-tonemapped)
    vkCmdBindDescriptorSets(Context.command_buffer,
        VK_PIPELINE_BIND_POINT_GRAPHICS, State->PipelineLayout, 0, 1,
        &Pass->DescriptorSet, 0, nullptr);
    const uint32_t SelectionPass = 1;
    vkCmdPushConstants(Context.command_buffer, State->PipelineLayout,
        VK_SHADER_STAGE_FRAGMENT_BIT, 0, sizeof(SelectionPass), &SelectionPass);
    vkCmdBindDescriptorSets(Context.command_buffer,
        VK_PIPELINE_BIND_POINT_GRAPHICS, State->PipelineLayout, 1, 1,
        &DefaultMaterialSet, 0, nullptr);
    for (const DrawRecord& Record : DrawRecords)
    {
        if ((Record.Draw->Flags & 1u) == 0)
        {
            continue;
        }
        const auto& Mesh = State->Meshes.at(Record.Resource);
        const VkPipeline Pipeline = Record.Skinned
            ? State->SkinnedSelectionPipeline
            : State->StaticSelectionPipeline;
        vkCmdBindPipeline(Context.command_buffer, VK_PIPELINE_BIND_POINT_GRAPHICS,
            Pipeline);
        const VkDeviceSize Offset = 0;
        vkCmdBindVertexBuffers(Context.command_buffer, 0, 1,
            &Mesh.VertexBuffer.Handle, &Offset);
        vkCmdDraw(Context.command_buffer, Mesh.VertexCount, 1, 0,
            Record.InstanceIndex);
    }

    vkCmdSetViewport(Context.command_buffer, 0, 1, &Context.viewport);
    vkCmdSetScissor(Context.command_buffer, 0, 1, &Context.scissor);
    return true;
}

void GpuSceneRenderer_Vulkan::Shutdown()
{
    if (!State || !State->Device)
    {
        return;
    }
    ResultSucceeded(vkDeviceWaitIdle(State->Device),
        "scene renderer shutdown");
    for (auto& Pair : State->Meshes)
    {
        State->DestroyMesh(Pair.second);
    }
    State->Meshes.clear();
    for (auto& Pair : State->Textures)
    {
        DestroyTextureResource(State->Device, Pair.second);
    }
    State->Textures.clear();
    DestroyTextureResource(State->Device, State->DefaultWhiteTexture);
    DestroyTextureResource(State->Device, State->DefaultBlackTexture);
    DestroyTextureResource(State->Device, State->DefaultNormalTexture);
    DestroyTextureResource(State->Device, State->DefaultMetallicRoughnessTexture);
    if (State->ShadowSampler)
    {
        vkDestroySampler(State->Device, State->ShadowSampler, nullptr);
    }
    if (State->LinearClampSampler)
    {
        vkDestroySampler(State->Device, State->LinearClampSampler, nullptr);
    }
    if (State->NearestClampSampler)
    {
        vkDestroySampler(State->Device, State->NearestClampSampler, nullptr);
    }
    if (State->DefaultShadowView)
    {
        vkDestroyImageView(State->Device, State->DefaultShadowView, nullptr);
    }
    if (State->DefaultShadowImage)
    {
        vkDestroyImage(State->Device, State->DefaultShadowImage, nullptr);
    }
    if (State->DefaultShadowMemory)
    {
        vkFreeMemory(State->Device, State->DefaultShadowMemory, nullptr);
    }

    for (auto& Slot : State->Frames)
    {
        for (auto& Pass : Slot.Passes)
        {
            DestroyBuffer(State->Device, Pass.FrameBuffer);
            DestroyBuffer(State->Device, Pass.BoneBuffer);
            DestroyBuffer(State->Device, Pass.InstanceBuffer);
            State->DestroyPassShadowResources(Pass);
            State->DestroyPassRenderTargets(Pass);
            if (Pass.OffscreenFence)
            {
                vkDestroyFence(State->Device, Pass.OffscreenFence, nullptr);
            }
            if (Pass.OffscreenCommandPool)
            {
                vkDestroyCommandPool(State->Device, Pass.OffscreenCommandPool, nullptr);
            }
        }
        Slot.Passes.clear();
        Slot.MaterialSets.clear();
        Slot.UsedMaterialSets = 0;
    }

    State->DestroyFinalPipelines();
    State->DestroyOffscreenPipelines();
    if (State->ShadowRenderPass)
    {
        vkDestroyRenderPass(State->Device, State->ShadowRenderPass, nullptr);
    }
    if (State->HdrSceneRenderPass)
    {
        vkDestroyRenderPass(State->Device, State->HdrSceneRenderPass, nullptr);
    }
    if (State->SsaoRenderPass)
    {
        vkDestroyRenderPass(State->Device, State->SsaoRenderPass, nullptr);
    }
    if (State->BloomWriteRenderPass)
    {
        vkDestroyRenderPass(State->Device, State->BloomWriteRenderPass, nullptr);
    }
    if (State->BloomAdditiveRenderPass)
    {
        vkDestroyRenderPass(State->Device, State->BloomAdditiveRenderPass, nullptr);
    }
    if (State->UploadFence)
    {
        vkDestroyFence(State->Device, State->UploadFence, nullptr);
    }
    if (State->UploadCommandPool)
    {
        vkDestroyCommandPool(State->Device, State->UploadCommandPool, nullptr);
    }
    for (VkDescriptorPool Pool : State->DescriptorPools)
    {
        if (Pool)
        {
            vkDestroyDescriptorPool(State->Device, Pool, nullptr);
        }
    }
    State->DescriptorPools.clear();
    for (VkDescriptorPool Pool : State->MaterialDescriptorPools)
    {
        if (Pool)
        {
            vkDestroyDescriptorPool(State->Device, Pool, nullptr);
        }
    }
    State->MaterialDescriptorPools.clear();
    for (VkDescriptorPool Pool : State->PostDescriptorPools)
    {
        if (Pool)
        {
            vkDestroyDescriptorPool(State->Device, Pool, nullptr);
        }
    }
    State->PostDescriptorPools.clear();
    if (State->PipelineLayout)
    {
        vkDestroyPipelineLayout(State->Device, State->PipelineLayout, nullptr);
    }
    if (State->ShadowPipelineLayout)
    {
        vkDestroyPipelineLayout(State->Device, State->ShadowPipelineLayout, nullptr);
    }
    if (State->SkyPipelineLayout)
    {
        vkDestroyPipelineLayout(State->Device, State->SkyPipelineLayout, nullptr);
    }
    if (State->PostProcessPipelineLayout)
    {
        vkDestroyPipelineLayout(State->Device, State->PostProcessPipelineLayout, nullptr);
    }
    if (State->DescriptorSetLayout)
    {
        vkDestroyDescriptorSetLayout(State->Device, State->DescriptorSetLayout,
            nullptr);
    }
    if (State->MaterialDescriptorSetLayout)
    {
        vkDestroyDescriptorSetLayout(State->Device,
            State->MaterialDescriptorSetLayout, nullptr);
    }
    if (State->ShadowDescriptorSetLayout)
    {
        vkDestroyDescriptorSetLayout(State->Device,
            State->ShadowDescriptorSetLayout, nullptr);
    }
    if (State->PostTextureSetLayout)
    {
        vkDestroyDescriptorSetLayout(State->Device,
            State->PostTextureSetLayout, nullptr);
    }
    State = std::make_unique<Impl>();
}
