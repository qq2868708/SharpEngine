#include "NativeVulkanSurface.h"
#include "../../../Logging/EngineLog.h"
#include <SceneShaders.generated.h>
#include <algorithm>
#include <array>
#include <cstddef>
#include <cstring>
#include <limits>
#include <string>
#include <unordered_map>
#include <vector>

namespace
{
    constexpr uint32_t FrameSlotCount = 3;
    constexpr VkDeviceSize UiBufferPageSize = 4u * 1024u * 1024u;
    constexpr VkDeviceSize UiBufferAlignment = 16u;
    constexpr uint32_t DescriptorPoolBatchSize = 256u;

    struct UiPushConstants
    {
        float Transform[16];
        float Translate[2];
        float ViewportSize[2];
    };

    static_assert(sizeof(UiPushConstants) == 80, "UiPushConstants must be 80 bytes");

    VkDeviceSize AlignUp(VkDeviceSize Value, VkDeviceSize Alignment)
    {
        return (Value + Alignment - 1u) & ~(Alignment - 1u);
    }

    void SetIdentityMatrix(float Out[16])
    {
        std::memset(Out, 0, sizeof(float) * 16u);
        Out[0] = 1.0f;
        Out[5] = 1.0f;
        Out[10] = 1.0f;
        Out[15] = 1.0f;
    }

    uint32_t FindMemoryType(VkPhysicalDevice PhysicalDevice, uint32_t TypeBits,
        VkMemoryPropertyFlags Properties)
    {
        VkPhysicalDeviceMemoryProperties MemoryProperties{};
        vkGetPhysicalDeviceMemoryProperties(PhysicalDevice, &MemoryProperties);
        for (uint32_t Index = 0; Index < MemoryProperties.memoryTypeCount; ++Index)
        {
            const bool TypeMatches = (TypeBits & (1u << Index)) != 0;
            const bool PropertiesMatch =
                (MemoryProperties.memoryTypes[Index].propertyFlags & Properties) == Properties;
            if (TypeMatches && PropertiesMatch)
            {
                return Index;
            }
        }
        return UINT32_MAX;
    }

    VkShaderModule CreateShaderModule(VkDevice Device, const uint32_t* Code, size_t Size)
    {
        VkShaderModuleCreateInfo Info{};
        Info.sType = VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO;
        Info.codeSize = Size;
        Info.pCode = Code;
        VkShaderModule Module = VK_NULL_HANDLE;
        const VkResult Result = vkCreateShaderModule(Device, &Info, nullptr, &Module);
        if (Result != VK_SUCCESS)
        {
            return VK_NULL_HANDLE;
        }
        return Module;
    }

    bool DepthFormatHasStencil(VkFormat Format)
    {
        return Format == VK_FORMAT_D32_SFLOAT_S8_UINT ||
            Format == VK_FORMAT_D24_UNORM_S8_UINT ||
            Format == VK_FORMAT_D16_UNORM_S8_UINT;
    }

    VKAPI_ATTR VkBool32 VKAPI_CALL DebugMessengerCallback(
        VkDebugUtilsMessageSeverityFlagBitsEXT Severity,
        VkDebugUtilsMessageTypeFlagsEXT Type,
        const VkDebugUtilsMessengerCallbackDataEXT* CallbackData,
        void* UserData)
    {
        (void)Type;
        (void)UserData;
        if (!CallbackData || !CallbackData->pMessage)
        {
            return VK_FALSE;
        }
        if ((Severity & VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT) != 0)
        {
            OutputDebugStringA("\n");
            OutputDebugStringA(CallbackData->pMessage);
            OutputDebugStringA("\n");
            EngineLog::Error("RenderCore",
                std::string("[Vulkan][VALIDATION] ") + CallbackData->pMessage);
        }
        else if ((Severity & VK_DEBUG_UTILS_MESSAGE_SEVERITY_WARNING_BIT_EXT) != 0)
        {
            EngineLog::Warning("RenderCore",
                std::string("[Vulkan][WARNING] ") + CallbackData->pMessage);
        }
        return VK_FALSE;
    }

    struct HostBuffer
    {
        VkBuffer Handle = VK_NULL_HANDLE;
        VkDeviceMemory Memory = VK_NULL_HANDLE;
        void* Mapped = nullptr;
        VkDeviceSize Capacity = 0;
    };

    void DestroyHostBuffer(VkDevice Device, HostBuffer& Buffer)
    {
        if (Buffer.Mapped && Buffer.Memory)
        {
            vkUnmapMemory(Device, Buffer.Memory);
        }
        if (Buffer.Handle)
        {
            vkDestroyBuffer(Device, Buffer.Handle, nullptr);
        }
        if (Buffer.Memory)
        {
            vkFreeMemory(Device, Buffer.Memory, nullptr);
        }
        Buffer = {};
    }

    bool CreateHostBuffer(VkPhysicalDevice PhysicalDevice, VkDevice Device,
        VkDeviceSize Capacity, VkBufferUsageFlags Usage, HostBuffer& OutBuffer)
    {
        VkBufferCreateInfo BufferInfo{};
        BufferInfo.sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO;
        BufferInfo.size = Capacity;
        BufferInfo.usage = Usage;
        BufferInfo.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
        if (vkCreateBuffer(Device, &BufferInfo, nullptr, &OutBuffer.Handle) != VK_SUCCESS)
        {
            return false;
        }

        VkMemoryRequirements Requirements{};
        vkGetBufferMemoryRequirements(Device, OutBuffer.Handle, &Requirements);
        const VkMemoryPropertyFlags Properties =
            VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT |
            VK_MEMORY_PROPERTY_HOST_COHERENT_BIT;
        const uint32_t MemoryType = FindMemoryType(
            PhysicalDevice, Requirements.memoryTypeBits, Properties);
        if (MemoryType == UINT32_MAX)
        {
            DestroyHostBuffer(Device, OutBuffer);
            return false;
        }

        VkMemoryAllocateInfo AllocateInfo{};
        AllocateInfo.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
        AllocateInfo.allocationSize = Requirements.size;
        AllocateInfo.memoryTypeIndex = MemoryType;
        if (vkAllocateMemory(Device, &AllocateInfo, nullptr, &OutBuffer.Memory) != VK_SUCCESS)
        {
            DestroyHostBuffer(Device, OutBuffer);
            return false;
        }
        if (vkBindBufferMemory(Device, OutBuffer.Handle, OutBuffer.Memory, 0) != VK_SUCCESS)
        {
            DestroyHostBuffer(Device, OutBuffer);
            return false;
        }
        if (vkMapMemory(Device, OutBuffer.Memory, 0, Capacity, 0, &OutBuffer.Mapped) != VK_SUCCESS)
        {
            DestroyHostBuffer(Device, OutBuffer);
            return false;
        }
        OutBuffer.Capacity = Capacity;
        return true;
    }

    struct UiBufferAllocation
    {
        size_t PageIndex = 0;
        VkBuffer Buffer = VK_NULL_HANDLE;
        uint8_t* Mapped = nullptr;
        VkDeviceSize Offset = 0;
        VkDeviceSize Size = 0;
    };

    class UiBufferPool
    {
    public:
        struct FreeRange
        {
            VkDeviceSize Offset = 0;
            VkDeviceSize Size = 0;
        };

        struct Page
        {
            HostBuffer Buffer;
            std::vector<FreeRange> FreeRanges;
        };

        bool Allocate(VkPhysicalDevice PhysicalDevice, VkDevice Device,
            VkDeviceSize RequiredSize, UiBufferAllocation& OutAlloc)
        {
            const VkDeviceSize AlignedSize = AlignUp(
                (std::max)(RequiredSize, UiBufferAlignment), UiBufferAlignment);
            for (size_t PageIndex = 0; PageIndex < Pages.size(); ++PageIndex)
            {
                auto& PageEntry = Pages[PageIndex];
                for (size_t RangeIndex = 0; RangeIndex < PageEntry.FreeRanges.size(); ++RangeIndex)
                {
                    auto& Range = PageEntry.FreeRanges[RangeIndex];
                    if (Range.Size >= AlignedSize)
                    {
                        OutAlloc.PageIndex = PageIndex;
                        OutAlloc.Buffer = PageEntry.Buffer.Handle;
                        OutAlloc.Mapped = static_cast<uint8_t*>(PageEntry.Buffer.Mapped) + Range.Offset;
                        OutAlloc.Offset = Range.Offset;
                        OutAlloc.Size = AlignedSize;
                        if (Range.Size == AlignedSize)
                        {
                            PageEntry.FreeRanges.erase(PageEntry.FreeRanges.begin() + RangeIndex);
                        }
                        else
                        {
                            Range.Offset += AlignedSize;
                            Range.Size -= AlignedSize;
                        }
                        return true;
                    }
                }
            }

            const VkDeviceSize NewCapacity = (std::max)(
                UiBufferPageSize, AlignUp(AlignedSize, 4096u));
            Page NewPage{};
            const VkBufferUsageFlags Usage =
                VK_BUFFER_USAGE_VERTEX_BUFFER_BIT | VK_BUFFER_USAGE_INDEX_BUFFER_BIT;
            if (!CreateHostBuffer(PhysicalDevice, Device, NewCapacity, Usage, NewPage.Buffer))
            {
                return false;
            }
            if (NewCapacity > AlignedSize)
            {
                NewPage.FreeRanges.push_back(FreeRange{ AlignedSize, NewCapacity - AlignedSize });
            }
            const size_t NewPageIndex = Pages.size();
            OutAlloc.PageIndex = NewPageIndex;
            OutAlloc.Buffer = NewPage.Buffer.Handle;
            OutAlloc.Mapped = static_cast<uint8_t*>(NewPage.Buffer.Mapped);
            OutAlloc.Offset = 0;
            OutAlloc.Size = AlignedSize;
            Pages.push_back(std::move(NewPage));
            return true;
        }

        void Free(const UiBufferAllocation& Alloc)
        {
            if (Alloc.Size == 0 || Alloc.PageIndex >= Pages.size())
            {
                return;
            }
            auto& Ranges = Pages[Alloc.PageIndex].FreeRanges;
            auto InsertPos = Ranges.begin();
            while (InsertPos != Ranges.end() && InsertPos->Offset < Alloc.Offset)
            {
                ++InsertPos;
            }
            auto Inserted = Ranges.insert(InsertPos, FreeRange{ Alloc.Offset, Alloc.Size });
            if (Inserted != Ranges.begin())
            {
                auto Prev = Inserted - 1;
                if (Prev->Offset + Prev->Size == Inserted->Offset)
                {
                    Prev->Size += Inserted->Size;
                    Inserted = Ranges.erase(Inserted) - 1;
                }
            }
            auto Next = Inserted + 1;
            if (Next != Ranges.end() && Inserted->Offset + Inserted->Size == Next->Offset)
            {
                Inserted->Size += Next->Size;
                Ranges.erase(Next);
            }
        }

        void Destroy(VkDevice Device)
        {
            for (auto& PageEntry : Pages)
            {
                DestroyHostBuffer(Device, PageEntry.Buffer);
            }
            Pages.clear();
        }

    private:
        std::vector<Page> Pages;
    };

    class DescriptorPoolAllocator
    {
    public:
        struct PoolEntry
        {
            VkDescriptorPool Pool = VK_NULL_HANDLE;
            uint32_t AllocatedCount = 0;
            uint32_t Capacity = 0;
        };

        bool Allocate(VkDevice Device, VkDescriptorSetLayout Layout,
            VkDescriptorSet& OutSet, size_t& OutPoolIndex)
        {
            for (size_t Index = 0; Index < Pools.size(); ++Index)
            {
                if (Pools[Index].AllocatedCount < Pools[Index].Capacity)
                {
                    VkDescriptorSetAllocateInfo AllocInfo{};
                    AllocInfo.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO;
                    AllocInfo.descriptorPool = Pools[Index].Pool;
                    AllocInfo.descriptorSetCount = 1;
                    AllocInfo.pSetLayouts = &Layout;
                    if (vkAllocateDescriptorSets(Device, &AllocInfo, &OutSet) == VK_SUCCESS)
                    {
                        ++Pools[Index].AllocatedCount;
                        OutPoolIndex = Index;
                        return true;
                    }
                }
            }

            VkDescriptorPoolSize PoolSize{};
            PoolSize.type = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER;
            PoolSize.descriptorCount = DescriptorPoolBatchSize;

            VkDescriptorPoolCreateInfo PoolInfo{};
            PoolInfo.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO;
            PoolInfo.flags = VK_DESCRIPTOR_POOL_CREATE_FREE_DESCRIPTOR_SET_BIT;
            PoolInfo.maxSets = DescriptorPoolBatchSize;
            PoolInfo.poolSizeCount = 1;
            PoolInfo.pPoolSizes = &PoolSize;

            VkDescriptorPool NewPool = VK_NULL_HANDLE;
            if (vkCreateDescriptorPool(Device, &PoolInfo, nullptr, &NewPool) != VK_SUCCESS)
            {
                return false;
            }
            const size_t NewIndex = Pools.size();
            Pools.push_back(PoolEntry{ NewPool, 0, DescriptorPoolBatchSize });

            VkDescriptorSetAllocateInfo AllocInfo{};
            AllocInfo.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO;
            AllocInfo.descriptorPool = NewPool;
            AllocInfo.descriptorSetCount = 1;
            AllocInfo.pSetLayouts = &Layout;
            if (vkAllocateDescriptorSets(Device, &AllocInfo, &OutSet) != VK_SUCCESS)
            {
                return false;
            }
            ++Pools[NewIndex].AllocatedCount;
            OutPoolIndex = NewIndex;
            return true;
        }

        void Free(VkDevice Device, size_t PoolIndex, VkDescriptorSet Set)
        {
            if (Set == VK_NULL_HANDLE || PoolIndex >= Pools.size())
            {
                return;
            }
            vkFreeDescriptorSets(Device, Pools[PoolIndex].Pool, 1, &Set);
            if (Pools[PoolIndex].AllocatedCount > 0)
            {
                --Pools[PoolIndex].AllocatedCount;
            }
        }

        void Destroy(VkDevice Device)
        {
            for (auto& Entry : Pools)
            {
                if (Entry.Pool)
                {
                    vkDestroyDescriptorPool(Device, Entry.Pool, nullptr);
                }
            }
            Pools.clear();
        }

    private:
        std::vector<PoolEntry> Pools;
    };

    struct GeometryRecord
    {
        UiBufferAllocation Allocation{};
        VkDeviceSize VertexOffset = 0;
        VkDeviceSize IndexOffset = 0;
        uint32_t IndexCount = 0;
    };

    struct RetiredGeometry
    {
        UiBufferAllocation Allocation{};
        uint64_t RetireSerial = 0;
    };

    struct TextureRecord
    {
        VkImage Image = VK_NULL_HANDLE;
        VkDeviceMemory Memory = VK_NULL_HANDLE;
        VkImageView View = VK_NULL_HANDLE;
        VkDescriptorSet DescriptorSet = VK_NULL_HANDLE;
        size_t PoolIndex = 0;
    };

    struct RetiredTexture
    {
        TextureRecord Record{};
        uint64_t RetireSerial = 0;
    };

    struct DepthAttachment
    {
        VkImage Image = VK_NULL_HANDLE;
        VkDeviceMemory Memory = VK_NULL_HANDLE;
        VkImageView View = VK_NULL_HANDLE;
    };

    struct FrameSync
    {
        VkCommandPool CommandPool = VK_NULL_HANDLE;
        VkCommandBuffer CommandBuffer = VK_NULL_HANDLE;
        VkFence InFlightFence = VK_NULL_HANDLE;
        VkSemaphore ImageAvailableSemaphore = VK_NULL_HANDLE;
        uint64_t SubmittedSerial = 0;
        HostBuffer ReadbackBuffer;
    };
}

struct NativeVulkanSurface::Impl
{
    HWND Window = nullptr;
    uint32_t RequestedWidth = 0;
    uint32_t RequestedHeight = 0;
    bool RequestedVSync = true;
    bool VSyncEnabled = true;
    bool ValidationEnabled = false;
    bool Ready = false;
    bool SwapchainValid = false;
    bool SwapchainNeedsRecreate = false;
    bool InFrame = false;
    bool Presented = false;

    VkInstance Instance = VK_NULL_HANDLE;
    VkDebugUtilsMessengerEXT DebugMessenger = VK_NULL_HANDLE;
    VkSurfaceKHR Surface = VK_NULL_HANDLE;
    VkPhysicalDevice PhysicalDevice = VK_NULL_HANDLE;
    VkDevice Device = VK_NULL_HANDLE;

    uint32_t GraphicsQueueFamily = UINT32_MAX;
    uint32_t PresentQueueFamily = UINT32_MAX;
    VkQueue GraphicsQueue = VK_NULL_HANDLE;
    VkQueue PresentQueue = VK_NULL_HANDLE;

    VkSwapchainKHR Swapchain = VK_NULL_HANDLE;
    VkSurfaceFormatKHR SwapchainFormat{};
    VkPresentModeKHR PresentMode = VK_PRESENT_MODE_FIFO_KHR;
    VkExtent2D Extent{};
    VkFormat DepthFormat = VK_FORMAT_UNDEFINED;
    VkFormat RenderPassColorFormat = VK_FORMAT_UNDEFINED;
    VkFormat RenderPassDepthFormat = VK_FORMAT_UNDEFINED;
    VkRenderPass RenderPass = VK_NULL_HANDLE;
    uint64_t RenderPassGeneration = 0;

    std::vector<VkImage> SwapchainImages;
    std::vector<VkImageView> SwapchainImageViews;
    std::vector<DepthAttachment> DepthAttachments;
    std::vector<VkFramebuffer> Framebuffers;
    std::vector<VkFence> ImagesInFlight;
    std::vector<VkSemaphore> RenderFinishedSemaphores;

    std::array<FrameSync, FrameSlotCount> Frames{};
    uint32_t CurrentFrameSlot = 0;
    uint32_t CurrentImageIndex = 0;
    VkCommandBuffer CurrentCommandBuffer = VK_NULL_HANDLE;
    uint64_t CurrentSubmitSerial = 0;
    uint64_t CompletedSerial = 0;

    VkCommandPool UploadCommandPool = VK_NULL_HANDLE;
    VkCommandBuffer UploadCommandBuffer = VK_NULL_HANDLE;
    VkFence UploadFence = VK_NULL_HANDLE;

    VkDescriptorSetLayout UiDescriptorSetLayout = VK_NULL_HANDLE;
    VkSampler UiSampler = VK_NULL_HANDLE;
    VkPipelineLayout UiQuadPipelineLayout = VK_NULL_HANDLE;
    VkPipelineLayout UiDepthPipelineLayout = VK_NULL_HANDLE;
    VkPipeline UiQuadPipeline = VK_NULL_HANDLE;
    VkPipeline UiDepthPipeline = VK_NULL_HANDLE;

    DescriptorPoolAllocator DescriptorPools;
    UiBufferPool BufferPool;
    TextureRecord WhiteTexture{};

    uint64_t NextGeometryHandle = 1;
    uint64_t NextTextureHandle = 1;
    std::unordered_map<NativeUiGeometryHandle, GeometryRecord> Geometries;
    std::unordered_map<NativeUiTextureHandle, TextureRecord> Textures;
    std::vector<RetiredGeometry> RetiredGeometries;
    std::vector<RetiredTexture> RetiredTextures;

    VkViewport Viewport{};
    VkRect2D FullScissor{};
    VkRect2D CurrentScissor{};
    NativeUiScissorRect PendingScissorRect{};
    bool ScissorEnabled = false;
    float CurrentTransform[16]{};
    uint32_t UiDrawCalls = 0;

    bool ReadbackRequested = false;
    bool HasReadbackData = false;
    uint32_t LastReadbackSlot = 0;
    uint32_t LastReadbackWidth = 0;
    uint32_t LastReadbackHeight = 0;

    bool CreateInstance(bool EnableValidation)
    {
        uint32_t LayerCount = 0;
        vkEnumerateInstanceLayerProperties(&LayerCount, nullptr);
        std::vector<VkLayerProperties> AvailableLayers(LayerCount);
        if (LayerCount > 0)
        {
            vkEnumerateInstanceLayerProperties(&LayerCount, AvailableLayers.data());
        }

        uint32_t ExtensionCount = 0;
        vkEnumerateInstanceExtensionProperties(nullptr, &ExtensionCount, nullptr);
        std::vector<VkExtensionProperties> AvailableExtensions(ExtensionCount);
        if (ExtensionCount > 0)
        {
            vkEnumerateInstanceExtensionProperties(nullptr, &ExtensionCount, AvailableExtensions.data());
        }

        const auto HasLayer = [&](const char* Name)
        {
            for (const auto& Layer : AvailableLayers)
            {
                if (std::strcmp(Layer.layerName, Name) == 0)
                {
                    return true;
                }
            }
            return false;
        };

        const auto HasExtension = [&](const char* Name)
        {
            for (const auto& Ext : AvailableExtensions)
            {
                if (std::strcmp(Ext.extensionName, Name) == 0)
                {
                    return true;
                }
            }
            return false;
        };

        std::vector<const char*> EnabledLayers;
        std::vector<const char*> EnabledExtensions;
        EnabledExtensions.push_back(VK_KHR_SURFACE_EXTENSION_NAME);
        EnabledExtensions.push_back(VK_KHR_WIN32_SURFACE_EXTENSION_NAME);

        ValidationEnabled = false;
        bool UseDebugUtils = false;
#ifdef _DEBUG
        if (EnableValidation && HasLayer("VK_LAYER_KHRONOS_validation"))
        {
            EnabledLayers.push_back("VK_LAYER_KHRONOS_validation");
            ValidationEnabled = true;
            if (HasExtension(VK_EXT_DEBUG_UTILS_EXTENSION_NAME))
            {
                EnabledExtensions.push_back(VK_EXT_DEBUG_UTILS_EXTENSION_NAME);
                UseDebugUtils = true;
            }
        }
#else
        (void)EnableValidation;
#endif

        VkApplicationInfo AppInfo{};
        AppInfo.sType = VK_STRUCTURE_TYPE_APPLICATION_INFO;
        AppInfo.pApplicationName = "SharpEngine";
        AppInfo.applicationVersion = VK_MAKE_VERSION(0, 2, 0);
        AppInfo.pEngineName = "SharpEngine";
        AppInfo.engineVersion = VK_MAKE_VERSION(0, 2, 0);
        AppInfo.apiVersion = VK_API_VERSION_1_0;

        VkInstanceCreateInfo CreateInfo{};
        CreateInfo.sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO;
        CreateInfo.pApplicationInfo = &AppInfo;
        CreateInfo.enabledLayerCount = static_cast<uint32_t>(EnabledLayers.size());
        CreateInfo.ppEnabledLayerNames = EnabledLayers.empty() ? nullptr : EnabledLayers.data();
        CreateInfo.enabledExtensionCount = static_cast<uint32_t>(EnabledExtensions.size());
        CreateInfo.ppEnabledExtensionNames = EnabledExtensions.data();

        VkDebugUtilsMessengerCreateInfoEXT DebugInfo{};
        if (UseDebugUtils)
        {
            DebugInfo.sType = VK_STRUCTURE_TYPE_DEBUG_UTILS_MESSENGER_CREATE_INFO_EXT;
            DebugInfo.messageSeverity =
                VK_DEBUG_UTILS_MESSAGE_SEVERITY_WARNING_BIT_EXT |
                VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT;
            DebugInfo.messageType =
                VK_DEBUG_UTILS_MESSAGE_TYPE_GENERAL_BIT_EXT |
                VK_DEBUG_UTILS_MESSAGE_TYPE_VALIDATION_BIT_EXT;
            DebugInfo.pfnUserCallback = DebugMessengerCallback;
            CreateInfo.pNext = &DebugInfo;
        }

        if (vkCreateInstance(&CreateInfo, nullptr, &Instance) != VK_SUCCESS)
        {
            EngineLog::Error("RenderCore", "Failed to create Vulkan instance");
            return false;
        }

        if (UseDebugUtils)
        {
            auto CreateDebugMessenger = reinterpret_cast<PFN_vkCreateDebugUtilsMessengerEXT>(
                vkGetInstanceProcAddr(Instance, "vkCreateDebugUtilsMessengerEXT"));
            if (CreateDebugMessenger)
            {
                CreateDebugMessenger(Instance, &DebugInfo, nullptr, &DebugMessenger);
            }
        }
        return true;
    }

    bool CreateWin32Surface()
    {
        VkWin32SurfaceCreateInfoKHR SurfaceInfo{};
        SurfaceInfo.sType = VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR;
        SurfaceInfo.hinstance = GetModuleHandleW(nullptr);
        SurfaceInfo.hwnd = Window;
        if (vkCreateWin32SurfaceKHR(Instance, &SurfaceInfo, nullptr, &Surface) != VK_SUCCESS)
        {
            EngineLog::Error("RenderCore", "Failed to create Win32 Vulkan surface");
            return false;
        }
        return true;
    }

    bool DeviceSupportsSwapchain(VkPhysicalDevice Candidate) const
    {
        uint32_t ExtCount = 0;
        vkEnumerateDeviceExtensionProperties(Candidate, nullptr, &ExtCount, nullptr);
        std::vector<VkExtensionProperties> Extensions(ExtCount);
        if (ExtCount > 0)
        {
            vkEnumerateDeviceExtensionProperties(Candidate, nullptr, &ExtCount, Extensions.data());
        }
        for (const auto& Ext : Extensions)
        {
            if (std::strcmp(Ext.extensionName, VK_KHR_SWAPCHAIN_EXTENSION_NAME) == 0)
            {
                return true;
            }
        }
        return false;
    }

    bool FindQueueFamilies(VkPhysicalDevice Candidate,
        uint32_t& OutGraphics, uint32_t& OutPresent) const
    {
        uint32_t Count = 0;
        vkGetPhysicalDeviceQueueFamilyProperties(Candidate, &Count, nullptr);
        std::vector<VkQueueFamilyProperties> Families(Count);
        if (Count > 0)
        {
            vkGetPhysicalDeviceQueueFamilyProperties(Candidate, &Count, Families.data());
        }
        OutGraphics = UINT32_MAX;
        OutPresent = UINT32_MAX;
        for (uint32_t Index = 0; Index < Count; ++Index)
        {
            const bool HasGraphics = (Families[Index].queueFlags & VK_QUEUE_GRAPHICS_BIT) != 0;
            VkBool32 HasPresent = VK_FALSE;
            vkGetPhysicalDeviceSurfaceSupportKHR(Candidate, Index, Surface, &HasPresent);
            if (HasGraphics && HasPresent == VK_TRUE)
            {
                OutGraphics = Index;
                OutPresent = Index;
                return true;
            }
            if (HasGraphics && OutGraphics == UINT32_MAX)
            {
                OutGraphics = Index;
            }
            if (HasPresent == VK_TRUE && OutPresent == UINT32_MAX)
            {
                OutPresent = Index;
            }
        }
        return OutGraphics != UINT32_MAX && OutPresent != UINT32_MAX;
    }

    bool SelectPhysicalDevice()
    {
        uint32_t DeviceCount = 0;
        vkEnumeratePhysicalDevices(Instance, &DeviceCount, nullptr);
        if (DeviceCount == 0)
        {
            EngineLog::Error("RenderCore", "No Vulkan physical devices found");
            return false;
        }
        std::vector<VkPhysicalDevice> Devices(DeviceCount);
        vkEnumeratePhysicalDevices(Instance, &DeviceCount, Devices.data());

        int BestScore = -1;
        for (VkPhysicalDevice Candidate : Devices)
        {
            if (!DeviceSupportsSwapchain(Candidate))
            {
                continue;
            }
            uint32_t GraphicsIdx = UINT32_MAX;
            uint32_t PresentIdx = UINT32_MAX;
            if (!FindQueueFamilies(Candidate, GraphicsIdx, PresentIdx))
            {
                continue;
            }
            uint32_t FormatCount = 0;
            vkGetPhysicalDeviceSurfaceFormatsKHR(Candidate, Surface, &FormatCount, nullptr);
            uint32_t PresentModeCount = 0;
            vkGetPhysicalDeviceSurfacePresentModesKHR(Candidate, Surface, &PresentModeCount, nullptr);
            if (FormatCount == 0 || PresentModeCount == 0)
            {
                continue;
            }

            VkPhysicalDeviceProperties Props{};
            vkGetPhysicalDeviceProperties(Candidate, &Props);
            int Score = 0;
            if (Props.deviceType == VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU)
            {
                Score = 1000;
            }
            else if (Props.deviceType == VK_PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU)
            {
                Score = 500;
            }
            else if (Props.deviceType == VK_PHYSICAL_DEVICE_TYPE_VIRTUAL_GPU)
            {
                Score = 250;
            }
            else if (Props.deviceType == VK_PHYSICAL_DEVICE_TYPE_CPU)
            {
                Score = 100;
            }
            else
            {
                Score = 50;
            }
            if (GraphicsIdx == PresentIdx)
            {
                Score += 50;
            }
            if (Score > BestScore)
            {
                BestScore = Score;
                PhysicalDevice = Candidate;
                GraphicsQueueFamily = GraphicsIdx;
                PresentQueueFamily = PresentIdx;
            }
        }

        if (PhysicalDevice == VK_NULL_HANDLE)
        {
            EngineLog::Error("RenderCore", "No suitable Vulkan physical device found");
            return false;
        }
        return true;
    }

    bool CreateLogicalDevice()
    {
        const float Priority = 1.0f;
        std::vector<VkDeviceQueueCreateInfo> QueueInfos;
        VkDeviceQueueCreateInfo GraphicsQueueInfo{};
        GraphicsQueueInfo.sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO;
        GraphicsQueueInfo.queueFamilyIndex = GraphicsQueueFamily;
        GraphicsQueueInfo.queueCount = 1;
        GraphicsQueueInfo.pQueuePriorities = &Priority;
        QueueInfos.push_back(GraphicsQueueInfo);

        if (PresentQueueFamily != GraphicsQueueFamily)
        {
            VkDeviceQueueCreateInfo PresentQueueInfo{};
            PresentQueueInfo.sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO;
            PresentQueueInfo.queueFamilyIndex = PresentQueueFamily;
            PresentQueueInfo.queueCount = 1;
            PresentQueueInfo.pQueuePriorities = &Priority;
            QueueInfos.push_back(PresentQueueInfo);
        }

        VkPhysicalDeviceFeatures SupportedFeatures{};
        vkGetPhysicalDeviceFeatures(PhysicalDevice, &SupportedFeatures);
        VkPhysicalDeviceFeatures EnabledFeatures{};
        if (SupportedFeatures.fillModeNonSolid)
        {
            EnabledFeatures.fillModeNonSolid = VK_TRUE;
        }
        if (SupportedFeatures.wideLines)
        {
            EnabledFeatures.wideLines = VK_TRUE;
        }

        const char* DeviceExtensions[] =
        {
            VK_KHR_SWAPCHAIN_EXTENSION_NAME
        };

        VkDeviceCreateInfo DeviceInfo{};
        DeviceInfo.sType = VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO;
        DeviceInfo.queueCreateInfoCount = static_cast<uint32_t>(QueueInfos.size());
        DeviceInfo.pQueueCreateInfos = QueueInfos.data();
        DeviceInfo.enabledExtensionCount = 1;
        DeviceInfo.ppEnabledExtensionNames = DeviceExtensions;
        DeviceInfo.pEnabledFeatures = &EnabledFeatures;

        if (vkCreateDevice(PhysicalDevice, &DeviceInfo, nullptr, &Device) != VK_SUCCESS)
        {
            EngineLog::Error("RenderCore", "Failed to create Vulkan logical device");
            return false;
        }

        vkGetDeviceQueue(Device, GraphicsQueueFamily, 0, &GraphicsQueue);
        vkGetDeviceQueue(Device, PresentQueueFamily, 0, &PresentQueue);
        return true;
    }

    bool CreateUploadTools()
    {
        VkCommandPoolCreateInfo PoolInfo{};
        PoolInfo.sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO;
        PoolInfo.queueFamilyIndex = GraphicsQueueFamily;
        PoolInfo.flags = VK_COMMAND_POOL_CREATE_TRANSIENT_BIT;
        if (vkCreateCommandPool(Device, &PoolInfo, nullptr, &UploadCommandPool) != VK_SUCCESS)
        {
            return false;
        }

        VkCommandBufferAllocateInfo AllocInfo{};
        AllocInfo.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO;
        AllocInfo.commandPool = UploadCommandPool;
        AllocInfo.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
        AllocInfo.commandBufferCount = 1;
        if (vkAllocateCommandBuffers(Device, &AllocInfo, &UploadCommandBuffer) != VK_SUCCESS)
        {
            return false;
        }

        VkFenceCreateInfo FenceInfo{};
        FenceInfo.sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO;
        return vkCreateFence(Device, &FenceInfo, nullptr, &UploadFence) == VK_SUCCESS;
    }

    bool CreateFrameSyncResources()
    {
        for (uint32_t Slot = 0; Slot < FrameSlotCount; ++Slot)
        {
            VkCommandPoolCreateInfo PoolInfo{};
            PoolInfo.sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO;
            PoolInfo.queueFamilyIndex = GraphicsQueueFamily;
            PoolInfo.flags = VK_COMMAND_POOL_CREATE_TRANSIENT_BIT;
            if (vkCreateCommandPool(Device, &PoolInfo, nullptr, &Frames[Slot].CommandPool) != VK_SUCCESS)
            {
                return false;
            }

            VkCommandBufferAllocateInfo AllocInfo{};
            AllocInfo.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO;
            AllocInfo.commandPool = Frames[Slot].CommandPool;
            AllocInfo.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
            AllocInfo.commandBufferCount = 1;
            if (vkAllocateCommandBuffers(Device, &AllocInfo, &Frames[Slot].CommandBuffer) != VK_SUCCESS)
            {
                return false;
            }

            VkFenceCreateInfo FenceInfo{};
            FenceInfo.sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO;
            FenceInfo.flags = VK_FENCE_CREATE_SIGNALED_BIT;
            if (vkCreateFence(Device, &FenceInfo, nullptr, &Frames[Slot].InFlightFence) != VK_SUCCESS)
            {
                return false;
            }

            VkSemaphoreCreateInfo SemaphoreInfo{};
            SemaphoreInfo.sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO;
            if (vkCreateSemaphore(Device, &SemaphoreInfo, nullptr, &Frames[Slot].ImageAvailableSemaphore) != VK_SUCCESS)
            {
                return false;
            }
        }
        return true;
    }

    bool CreateUiStaticResources()
    {
        VkDescriptorSetLayoutBinding SamplerBinding{};
        SamplerBinding.binding = 0;
        SamplerBinding.descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER;
        SamplerBinding.descriptorCount = 1;
        SamplerBinding.stageFlags = VK_SHADER_STAGE_FRAGMENT_BIT;

        VkDescriptorSetLayoutCreateInfo LayoutInfo{};
        LayoutInfo.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO;
        LayoutInfo.bindingCount = 1;
        LayoutInfo.pBindings = &SamplerBinding;
        if (vkCreateDescriptorSetLayout(Device, &LayoutInfo, nullptr, &UiDescriptorSetLayout) != VK_SUCCESS)
        {
            return false;
        }

        VkSamplerCreateInfo SamplerInfo{};
        SamplerInfo.sType = VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO;
        SamplerInfo.magFilter = VK_FILTER_LINEAR;
        SamplerInfo.minFilter = VK_FILTER_LINEAR;
        SamplerInfo.mipmapMode = VK_SAMPLER_MIPMAP_MODE_NEAREST;
        SamplerInfo.addressModeU = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
        SamplerInfo.addressModeV = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
        SamplerInfo.addressModeW = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
        SamplerInfo.maxAnisotropy = 1.0f;
        SamplerInfo.minLod = 0.0f;
        SamplerInfo.maxLod = 0.0f;
        if (vkCreateSampler(Device, &SamplerInfo, nullptr, &UiSampler) != VK_SUCCESS)
        {
            return false;
        }

        VkPushConstantRange PushRange{};
        PushRange.stageFlags = VK_SHADER_STAGE_VERTEX_BIT;
        PushRange.offset = 0;
        PushRange.size = sizeof(UiPushConstants);

        VkPipelineLayoutCreateInfo QuadLayoutInfo{};
        QuadLayoutInfo.sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO;
        QuadLayoutInfo.setLayoutCount = 1;
        QuadLayoutInfo.pSetLayouts = &UiDescriptorSetLayout;
        QuadLayoutInfo.pushConstantRangeCount = 1;
        QuadLayoutInfo.pPushConstantRanges = &PushRange;
        if (vkCreatePipelineLayout(Device, &QuadLayoutInfo, nullptr, &UiQuadPipelineLayout) != VK_SUCCESS)
        {
            return false;
        }

        VkPipelineLayoutCreateInfo DepthLayoutInfo{};
        DepthLayoutInfo.sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO;
        DepthLayoutInfo.setLayoutCount = 0;
        DepthLayoutInfo.pushConstantRangeCount = 1;
        DepthLayoutInfo.pPushConstantRanges = &PushRange;
        if (vkCreatePipelineLayout(Device, &DepthLayoutInfo, nullptr, &UiDepthPipelineLayout) != VK_SUCCESS)
        {
            return false;
        }

        const uint8_t WhitePixels[4] = { 255u, 255u, 255u, 255u };
        if (!CreateTextureRecord(WhitePixels, 1, 1, WhiteTexture))
        {
            return false;
        }
        return true;
    }

    VkSurfaceFormatKHR ChooseSurfaceFormat() const
    {
        uint32_t FormatCount = 0;
        vkGetPhysicalDeviceSurfaceFormatsKHR(PhysicalDevice, Surface, &FormatCount, nullptr);
        std::vector<VkSurfaceFormatKHR> Formats(FormatCount);
        vkGetPhysicalDeviceSurfaceFormatsKHR(PhysicalDevice, Surface, &FormatCount, Formats.data());

        for (const auto& Format : Formats)
        {
            if (Format.format == VK_FORMAT_B8G8R8A8_UNORM &&
                Format.colorSpace == VK_COLOR_SPACE_SRGB_NONLINEAR_KHR)
            {
                return Format;
            }
        }
        for (const auto& Format : Formats)
        {
            if (Format.format == VK_FORMAT_R8G8B8A8_UNORM &&
                Format.colorSpace == VK_COLOR_SPACE_SRGB_NONLINEAR_KHR)
            {
                return Format;
            }
        }
        for (const auto& Format : Formats)
        {
            if (Format.format == VK_FORMAT_B8G8R8A8_UNORM ||
                Format.format == VK_FORMAT_R8G8B8A8_UNORM)
            {
                return Format;
            }
        }
        return Formats[0];
    }

    VkPresentModeKHR ChoosePresentMode(bool EnableVSync) const
    {
        if (EnableVSync)
        {
            return VK_PRESENT_MODE_FIFO_KHR;
        }
        uint32_t ModeCount = 0;
        vkGetPhysicalDeviceSurfacePresentModesKHR(PhysicalDevice, Surface, &ModeCount, nullptr);
        std::vector<VkPresentModeKHR> Modes(ModeCount);
        vkGetPhysicalDeviceSurfacePresentModesKHR(PhysicalDevice, Surface, &ModeCount, Modes.data());

        for (const VkPresentModeKHR Mode : Modes)
        {
            if (Mode == VK_PRESENT_MODE_IMMEDIATE_KHR)
            {
                return Mode;
            }
        }
        for (const VkPresentModeKHR Mode : Modes)
        {
            if (Mode == VK_PRESENT_MODE_MAILBOX_KHR)
            {
                return Mode;
            }
        }
        return VK_PRESENT_MODE_FIFO_KHR;
    }

    VkFormat ChooseDepthFormat() const
    {
        const std::array<VkFormat, 4> Candidates =
        {{
            VK_FORMAT_D32_SFLOAT,
            VK_FORMAT_D32_SFLOAT_S8_UINT,
            VK_FORMAT_D24_UNORM_S8_UINT,
            VK_FORMAT_D16_UNORM
        }};
        for (const VkFormat Candidate : Candidates)
        {
            VkFormatProperties Props{};
            vkGetPhysicalDeviceFormatProperties(PhysicalDevice, Candidate, &Props);
            if ((Props.optimalTilingFeatures & VK_FORMAT_FEATURE_DEPTH_STENCIL_ATTACHMENT_BIT) != 0)
            {
                return Candidate;
            }
        }
        return VK_FORMAT_UNDEFINED;
    }

    bool CreateRenderPassAndPipelines()
    {
        if (RenderPass != VK_NULL_HANDLE &&
            RenderPassColorFormat == SwapchainFormat.format &&
            RenderPassDepthFormat == DepthFormat &&
            UiQuadPipeline != VK_NULL_HANDLE &&
            UiDepthPipeline != VK_NULL_HANDLE)
        {
            return true;
        }

        if (UiQuadPipeline)
        {
            vkDestroyPipeline(Device, UiQuadPipeline, nullptr);
            UiQuadPipeline = VK_NULL_HANDLE;
        }
        if (UiDepthPipeline)
        {
            vkDestroyPipeline(Device, UiDepthPipeline, nullptr);
            UiDepthPipeline = VK_NULL_HANDLE;
        }
        if (RenderPass)
        {
            vkDestroyRenderPass(Device, RenderPass, nullptr);
            RenderPass = VK_NULL_HANDLE;
        }

        std::array<VkAttachmentDescription, 2> Attachments{};
        Attachments[0].format = SwapchainFormat.format;
        Attachments[0].samples = VK_SAMPLE_COUNT_1_BIT;
        Attachments[0].loadOp = VK_ATTACHMENT_LOAD_OP_CLEAR;
        Attachments[0].storeOp = VK_ATTACHMENT_STORE_OP_STORE;
        Attachments[0].stencilLoadOp = VK_ATTACHMENT_LOAD_OP_DONT_CARE;
        Attachments[0].stencilStoreOp = VK_ATTACHMENT_STORE_OP_DONT_CARE;
        Attachments[0].initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
        Attachments[0].finalLayout = VK_IMAGE_LAYOUT_PRESENT_SRC_KHR;

        Attachments[1].format = DepthFormat;
        Attachments[1].samples = VK_SAMPLE_COUNT_1_BIT;
        Attachments[1].loadOp = VK_ATTACHMENT_LOAD_OP_CLEAR;
        Attachments[1].storeOp = VK_ATTACHMENT_STORE_OP_DONT_CARE;
        Attachments[1].stencilLoadOp = VK_ATTACHMENT_LOAD_OP_DONT_CARE;
        Attachments[1].stencilStoreOp = VK_ATTACHMENT_STORE_OP_DONT_CARE;
        Attachments[1].initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
        Attachments[1].finalLayout = VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL;

        VkAttachmentReference ColorRef{};
        ColorRef.attachment = 0;
        ColorRef.layout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;

        VkAttachmentReference DepthRef{};
        DepthRef.attachment = 1;
        DepthRef.layout = VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL;

        VkSubpassDescription Subpass{};
        Subpass.pipelineBindPoint = VK_PIPELINE_BIND_POINT_GRAPHICS;
        Subpass.colorAttachmentCount = 1;
        Subpass.pColorAttachments = &ColorRef;
        Subpass.pDepthStencilAttachment = &DepthRef;

        VkSubpassDependency Dependency{};
        Dependency.srcSubpass = VK_SUBPASS_EXTERNAL;
        Dependency.dstSubpass = 0;
        Dependency.srcStageMask =
            VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT |
            VK_PIPELINE_STAGE_EARLY_FRAGMENT_TESTS_BIT |
            VK_PIPELINE_STAGE_LATE_FRAGMENT_TESTS_BIT;
        Dependency.dstStageMask =
            VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT |
            VK_PIPELINE_STAGE_EARLY_FRAGMENT_TESTS_BIT |
            VK_PIPELINE_STAGE_LATE_FRAGMENT_TESTS_BIT;
        Dependency.srcAccessMask = VK_ACCESS_DEPTH_STENCIL_ATTACHMENT_WRITE_BIT;
        Dependency.dstAccessMask =
            VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT |
            VK_ACCESS_DEPTH_STENCIL_ATTACHMENT_READ_BIT |
            VK_ACCESS_DEPTH_STENCIL_ATTACHMENT_WRITE_BIT;
        Dependency.dependencyFlags = VK_DEPENDENCY_BY_REGION_BIT;

        VkRenderPassCreateInfo RenderPassInfo{};
        RenderPassInfo.sType = VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO;
        RenderPassInfo.attachmentCount = static_cast<uint32_t>(Attachments.size());
        RenderPassInfo.pAttachments = Attachments.data();
        RenderPassInfo.subpassCount = 1;
        RenderPassInfo.pSubpasses = &Subpass;
        RenderPassInfo.dependencyCount = 1;
        RenderPassInfo.pDependencies = &Dependency;

        if (vkCreateRenderPass(Device, &RenderPassInfo, nullptr, &RenderPass) != VK_SUCCESS)
        {
            EngineLog::Error("RenderCore", "Failed to create Vulkan swapchain render pass");
            return false;
        }

        RenderPassColorFormat = SwapchainFormat.format;
        RenderPassDepthFormat = DepthFormat;
        ++RenderPassGeneration;

        VkShaderModule QuadVertModule = CreateShaderModule(Device, UiQuadVert, sizeof(UiQuadVert));
        VkShaderModule QuadFragModule = CreateShaderModule(Device, UiQuadFrag, sizeof(UiQuadFrag));
        VkShaderModule DepthVertModule = CreateShaderModule(Device, UiDepthVert, sizeof(UiDepthVert));
        VkShaderModule DepthFragModule = CreateShaderModule(Device, UiDepthFrag, sizeof(UiDepthFrag));

        const auto DestroyShaders = [&]()
        {
            if (QuadVertModule)
            {
                vkDestroyShaderModule(Device, QuadVertModule, nullptr);
            }
            if (QuadFragModule)
            {
                vkDestroyShaderModule(Device, QuadFragModule, nullptr);
            }
            if (DepthVertModule)
            {
                vkDestroyShaderModule(Device, DepthVertModule, nullptr);
            }
            if (DepthFragModule)
            {
                vkDestroyShaderModule(Device, DepthFragModule, nullptr);
            }
        };

        if (!QuadVertModule || !QuadFragModule || !DepthVertModule || !DepthFragModule)
        {
            DestroyShaders();
            EngineLog::Error("RenderCore", "Failed to create Vulkan UI shader modules");
            return false;
        }

        VkVertexInputBindingDescription Binding{};
        Binding.binding = 0;
        Binding.stride = sizeof(NativeUiVertex);
        Binding.inputRate = VK_VERTEX_INPUT_RATE_VERTEX;

        std::array<VkVertexInputAttributeDescription, 3> Attributes{};
        Attributes[0].binding = 0;
        Attributes[0].location = 0;
        Attributes[0].format = VK_FORMAT_R32G32_SFLOAT;
        Attributes[0].offset = static_cast<uint32_t>(offsetof(NativeUiVertex, X));

        Attributes[1].binding = 0;
        Attributes[1].location = 1;
        Attributes[1].format = VK_FORMAT_R32G32_SFLOAT;
        Attributes[1].offset = static_cast<uint32_t>(offsetof(NativeUiVertex, U));

        Attributes[2].binding = 0;
        Attributes[2].location = 2;
        Attributes[2].format = VK_FORMAT_R8G8B8A8_UNORM;
        Attributes[2].offset = static_cast<uint32_t>(offsetof(NativeUiVertex, R));

        VkPipelineVertexInputStateCreateInfo VertexInput{};
        VertexInput.sType = VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO;
        VertexInput.vertexBindingDescriptionCount = 1;
        VertexInput.pVertexBindingDescriptions = &Binding;
        VertexInput.vertexAttributeDescriptionCount = static_cast<uint32_t>(Attributes.size());
        VertexInput.pVertexAttributeDescriptions = Attributes.data();

        VkPipelineInputAssemblyStateCreateInfo InputAssembly{};
        InputAssembly.sType = VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO;
        InputAssembly.topology = VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST;
        InputAssembly.primitiveRestartEnable = VK_FALSE;

        VkPipelineViewportStateCreateInfo ViewportState{};
        ViewportState.sType = VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO;
        ViewportState.viewportCount = 1;
        ViewportState.scissorCount = 1;

        VkPipelineRasterizationStateCreateInfo Rasterization{};
        Rasterization.sType = VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO;
        Rasterization.depthClampEnable = VK_FALSE;
        Rasterization.rasterizerDiscardEnable = VK_FALSE;
        Rasterization.polygonMode = VK_POLYGON_MODE_FILL;
        Rasterization.cullMode = VK_CULL_MODE_NONE;
        Rasterization.frontFace = VK_FRONT_FACE_COUNTER_CLOCKWISE;
        Rasterization.depthBiasEnable = VK_FALSE;
        Rasterization.lineWidth = 1.0f;

        VkPipelineMultisampleStateCreateInfo Multisample{};
        Multisample.sType = VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO;
        Multisample.rasterizationSamples = VK_SAMPLE_COUNT_1_BIT;

        VkPipelineColorBlendAttachmentState BlendAttachment{};
        BlendAttachment.colorWriteMask =
            VK_COLOR_COMPONENT_R_BIT |
            VK_COLOR_COMPONENT_G_BIT |
            VK_COLOR_COMPONENT_B_BIT |
            VK_COLOR_COMPONENT_A_BIT;
        BlendAttachment.blendEnable = VK_TRUE;
        BlendAttachment.srcColorBlendFactor = VK_BLEND_FACTOR_ONE;
        BlendAttachment.dstColorBlendFactor = VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA;
        BlendAttachment.colorBlendOp = VK_BLEND_OP_ADD;
        BlendAttachment.srcAlphaBlendFactor = VK_BLEND_FACTOR_ONE;
        BlendAttachment.dstAlphaBlendFactor = VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA;
        BlendAttachment.alphaBlendOp = VK_BLEND_OP_ADD;

        VkPipelineColorBlendStateCreateInfo BlendState{};
        BlendState.sType = VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO;
        BlendState.attachmentCount = 1;
        BlendState.pAttachments = &BlendAttachment;

        const std::array<VkDynamicState, 2> DynamicStates =
        {{
            VK_DYNAMIC_STATE_VIEWPORT,
            VK_DYNAMIC_STATE_SCISSOR
        }};
        VkPipelineDynamicStateCreateInfo DynamicState{};
        DynamicState.sType = VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO;
        DynamicState.dynamicStateCount = static_cast<uint32_t>(DynamicStates.size());
        DynamicState.pDynamicStates = DynamicStates.data();

        VkPipelineDepthStencilStateCreateInfo UiDepthStencil{};
        UiDepthStencil.sType = VK_STRUCTURE_TYPE_PIPELINE_DEPTH_STENCIL_STATE_CREATE_INFO;
        UiDepthStencil.depthTestEnable = VK_FALSE;
        UiDepthStencil.depthWriteEnable = VK_FALSE;
        UiDepthStencil.depthCompareOp = VK_COMPARE_OP_ALWAYS;
        UiDepthStencil.stencilTestEnable = VK_FALSE;

        std::array<VkPipelineShaderStageCreateInfo, 2> Stages{};
        Stages[0].sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;
        Stages[0].stage = VK_SHADER_STAGE_VERTEX_BIT;
        Stages[0].module = QuadVertModule;
        Stages[0].pName = "main";

        Stages[1].sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;
        Stages[1].stage = VK_SHADER_STAGE_FRAGMENT_BIT;
        Stages[1].module = QuadFragModule;
        Stages[1].pName = "main";

        VkGraphicsPipelineCreateInfo PipelineInfo{};
        PipelineInfo.sType = VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO;
        PipelineInfo.stageCount = static_cast<uint32_t>(Stages.size());
        PipelineInfo.pStages = Stages.data();
        PipelineInfo.pVertexInputState = &VertexInput;
        PipelineInfo.pInputAssemblyState = &InputAssembly;
        PipelineInfo.pViewportState = &ViewportState;
        PipelineInfo.pRasterizationState = &Rasterization;
        PipelineInfo.pMultisampleState = &Multisample;
        PipelineInfo.pDepthStencilState = &UiDepthStencil;
        PipelineInfo.pColorBlendState = &BlendState;
        PipelineInfo.pDynamicState = &DynamicState;
        PipelineInfo.layout = UiQuadPipelineLayout;
        PipelineInfo.renderPass = RenderPass;
        PipelineInfo.subpass = 0;

        const bool QuadBuilt = vkCreateGraphicsPipelines(
            Device, VK_NULL_HANDLE, 1, &PipelineInfo, nullptr, &UiQuadPipeline) == VK_SUCCESS;

        UiDepthStencil.depthTestEnable = VK_TRUE;
        UiDepthStencil.depthWriteEnable = VK_TRUE;
        UiDepthStencil.depthCompareOp = VK_COMPARE_OP_LESS_OR_EQUAL;
        Stages[0].module = DepthVertModule;
        Stages[1].module = DepthFragModule;
        PipelineInfo.layout = UiDepthPipelineLayout;

        const bool DepthBuilt = QuadBuilt && vkCreateGraphicsPipelines(
            Device, VK_NULL_HANDLE, 1, &PipelineInfo, nullptr, &UiDepthPipeline) == VK_SUCCESS;

        DestroyShaders();
        if (!DepthBuilt)
        {
            EngineLog::Error("RenderCore", "Failed to create Vulkan UI graphics pipelines");
            return false;
        }
        return true;
    }

    void DestroySwapchainViewsAndFramebuffers()
    {
        for (VkFramebuffer Framebuffer : Framebuffers)
        {
            if (Framebuffer)
            {
                vkDestroyFramebuffer(Device, Framebuffer, nullptr);
            }
        }
        Framebuffers.clear();

        for (auto& Depth : DepthAttachments)
        {
            if (Depth.View)
            {
                vkDestroyImageView(Device, Depth.View, nullptr);
            }
            if (Depth.Image)
            {
                vkDestroyImage(Device, Depth.Image, nullptr);
            }
            if (Depth.Memory)
            {
                vkFreeMemory(Device, Depth.Memory, nullptr);
            }
        }
        DepthAttachments.clear();

        for (VkImageView View : SwapchainImageViews)
        {
            if (View)
            {
                vkDestroyImageView(Device, View, nullptr);
            }
        }
        SwapchainImageViews.clear();
        SwapchainImages.clear();
        ImagesInFlight.clear();

        for (VkSemaphore Semaphore : RenderFinishedSemaphores)
        {
            if (Semaphore)
            {
                vkDestroySemaphore(Device, Semaphore, nullptr);
            }
        }
        RenderFinishedSemaphores.clear();
    }

    void DestroyReadbackBuffers()
    {
        for (uint32_t Slot = 0; Slot < FrameSlotCount; ++Slot)
        {
            DestroyHostBuffer(Device, Frames[Slot].ReadbackBuffer);
        }
        HasReadbackData = false;
        LastReadbackWidth = 0;
        LastReadbackHeight = 0;
    }

    bool RecreateSwapchain()
    {
        if (!Device || !Surface)
        {
            return false;
        }
        vkDeviceWaitIdle(Device);
        CompletedSerial = CurrentSubmitSerial;
        FlushRetiredResources();

        VkSurfaceCapabilitiesKHR Capabilities{};
        if (vkGetPhysicalDeviceSurfaceCapabilitiesKHR(PhysicalDevice, Surface, &Capabilities) != VK_SUCCESS)
        {
            SwapchainValid = false;
            return false;
        }

        VkExtent2D NewExtent{};
        if (Capabilities.currentExtent.width != UINT32_MAX &&
            Capabilities.currentExtent.height != UINT32_MAX)
        {
            NewExtent = Capabilities.currentExtent;
        }
        else
        {
            NewExtent.width = (std::clamp)(
                RequestedWidth, Capabilities.minImageExtent.width, Capabilities.maxImageExtent.width);
            NewExtent.height = (std::clamp)(
                RequestedHeight, Capabilities.minImageExtent.height, Capabilities.maxImageExtent.height);
        }

        if (NewExtent.width == 0 || NewExtent.height == 0)
        {
            SwapchainValid = false;
            SwapchainNeedsRecreate = true;
            return false;
        }

        DestroyReadbackBuffers();
        DestroySwapchainViewsAndFramebuffers();

        SwapchainFormat = ChooseSurfaceFormat();
        PresentMode = ChoosePresentMode(RequestedVSync);
        VSyncEnabled = (PresentMode == VK_PRESENT_MODE_FIFO_KHR);
        DepthFormat = ChooseDepthFormat();
        if (DepthFormat == VK_FORMAT_UNDEFINED)
        {
            EngineLog::Error("RenderCore", "No supported Vulkan depth format found");
            SwapchainValid = false;
            return false;
        }

        uint32_t ImageCount = (std::max)(FrameSlotCount, Capabilities.minImageCount);
        if (Capabilities.maxImageCount > 0 && ImageCount > Capabilities.maxImageCount)
        {
            ImageCount = Capabilities.maxImageCount;
        }

        VkSurfaceTransformFlagBitsKHR PreTransform = Capabilities.currentTransform;
        if ((Capabilities.supportedTransforms & VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR) != 0)
        {
            PreTransform = VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR;
        }

        VkCompositeAlphaFlagBitsKHR CompositeAlpha = VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR;
        const std::array<VkCompositeAlphaFlagBitsKHR, 4> AlphaCandidates =
        {{
            VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR,
            VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR,
            VK_COMPOSITE_ALPHA_POST_MULTIPLIED_BIT_KHR,
            VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR
        }};
        for (const VkCompositeAlphaFlagBitsKHR Candidate : AlphaCandidates)
        {
            if ((Capabilities.supportedCompositeAlpha & Candidate) != 0)
            {
                CompositeAlpha = Candidate;
                break;
            }
        }

        VkImageUsageFlags ImageUsage = VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT;
        if ((Capabilities.supportedUsageFlags & VK_IMAGE_USAGE_TRANSFER_SRC_BIT) != 0)
        {
            ImageUsage |= VK_IMAGE_USAGE_TRANSFER_SRC_BIT;
        }

        const uint32_t QueueFamilyIndices[2] = { GraphicsQueueFamily, PresentQueueFamily };
        VkSwapchainKHR OldSwapchain = Swapchain;

        VkSwapchainCreateInfoKHR SwapchainInfo{};
        SwapchainInfo.sType = VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR;
        SwapchainInfo.surface = Surface;
        SwapchainInfo.minImageCount = ImageCount;
        SwapchainInfo.imageFormat = SwapchainFormat.format;
        SwapchainInfo.imageColorSpace = SwapchainFormat.colorSpace;
        SwapchainInfo.imageExtent = NewExtent;
        SwapchainInfo.imageArrayLayers = 1;
        SwapchainInfo.imageUsage = ImageUsage;
        if (GraphicsQueueFamily != PresentQueueFamily)
        {
            SwapchainInfo.imageSharingMode = VK_SHARING_MODE_CONCURRENT;
            SwapchainInfo.queueFamilyIndexCount = 2;
            SwapchainInfo.pQueueFamilyIndices = QueueFamilyIndices;
        }
        else
        {
            SwapchainInfo.imageSharingMode = VK_SHARING_MODE_EXCLUSIVE;
        }
        SwapchainInfo.preTransform = PreTransform;
        SwapchainInfo.compositeAlpha = CompositeAlpha;
        SwapchainInfo.presentMode = PresentMode;
        SwapchainInfo.clipped = VK_TRUE;
        SwapchainInfo.oldSwapchain = OldSwapchain;

        VkSwapchainKHR NewSwapchain = VK_NULL_HANDLE;
        if (vkCreateSwapchainKHR(Device, &SwapchainInfo, nullptr, &NewSwapchain) != VK_SUCCESS)
        {
            EngineLog::Error("RenderCore", "Failed to create Vulkan swapchain");
            SwapchainValid = false;
            return false;
        }
        if (OldSwapchain)
        {
            vkDestroySwapchainKHR(Device, OldSwapchain, nullptr);
        }
        Swapchain = NewSwapchain;
        Extent = NewExtent;

        if (!CreateRenderPassAndPipelines())
        {
            SwapchainValid = false;
            return false;
        }

        uint32_t ActualImageCount = 0;
        vkGetSwapchainImagesKHR(Device, Swapchain, &ActualImageCount, nullptr);
        SwapchainImages.resize(ActualImageCount);
        vkGetSwapchainImagesKHR(Device, Swapchain, &ActualImageCount, SwapchainImages.data());

        SwapchainImageViews.resize(ActualImageCount, VK_NULL_HANDLE);
        DepthAttachments.resize(ActualImageCount);
        Framebuffers.resize(ActualImageCount, VK_NULL_HANDLE);
        ImagesInFlight.assign(ActualImageCount, VK_NULL_HANDLE);
        RenderFinishedSemaphores.resize(ActualImageCount, VK_NULL_HANDLE);

        VkImageAspectFlags DepthAspect = VK_IMAGE_ASPECT_DEPTH_BIT;
        if (DepthFormatHasStencil(DepthFormat))
        {
            DepthAspect |= VK_IMAGE_ASPECT_STENCIL_BIT;
        }

        for (uint32_t Index = 0; Index < ActualImageCount; ++Index)
        {
            VkImageViewCreateInfo ColorViewInfo{};
            ColorViewInfo.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
            ColorViewInfo.image = SwapchainImages[Index];
            ColorViewInfo.viewType = VK_IMAGE_VIEW_TYPE_2D;
            ColorViewInfo.format = SwapchainFormat.format;
            ColorViewInfo.subresourceRange.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
            ColorViewInfo.subresourceRange.baseMipLevel = 0;
            ColorViewInfo.subresourceRange.levelCount = 1;
            ColorViewInfo.subresourceRange.baseArrayLayer = 0;
            ColorViewInfo.subresourceRange.layerCount = 1;
            if (vkCreateImageView(Device, &ColorViewInfo, nullptr, &SwapchainImageViews[Index]) != VK_SUCCESS)
            {
                SwapchainValid = false;
                return false;
            }

            VkImageCreateInfo DepthImageInfo{};
            DepthImageInfo.sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO;
            DepthImageInfo.imageType = VK_IMAGE_TYPE_2D;
            DepthImageInfo.format = DepthFormat;
            DepthImageInfo.extent = { Extent.width, Extent.height, 1 };
            DepthImageInfo.mipLevels = 1;
            DepthImageInfo.arrayLayers = 1;
            DepthImageInfo.samples = VK_SAMPLE_COUNT_1_BIT;
            DepthImageInfo.tiling = VK_IMAGE_TILING_OPTIMAL;
            DepthImageInfo.usage = VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT;
            DepthImageInfo.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
            DepthImageInfo.initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
            if (vkCreateImage(Device, &DepthImageInfo, nullptr, &DepthAttachments[Index].Image) != VK_SUCCESS)
            {
                SwapchainValid = false;
                return false;
            }

            VkMemoryRequirements DepthReqs{};
            vkGetImageMemoryRequirements(Device, DepthAttachments[Index].Image, &DepthReqs);
            uint32_t DepthMemType = FindMemoryType(
                PhysicalDevice, DepthReqs.memoryTypeBits, VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT);
            if (DepthMemType == UINT32_MAX)
            {
                DepthMemType = FindMemoryType(PhysicalDevice, DepthReqs.memoryTypeBits, 0);
            }
            if (DepthMemType == UINT32_MAX)
            {
                SwapchainValid = false;
                return false;
            }

            VkMemoryAllocateInfo DepthAllocInfo{};
            DepthAllocInfo.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
            DepthAllocInfo.allocationSize = DepthReqs.size;
            DepthAllocInfo.memoryTypeIndex = DepthMemType;
            if (vkAllocateMemory(Device, &DepthAllocInfo, nullptr, &DepthAttachments[Index].Memory) != VK_SUCCESS ||
                vkBindImageMemory(Device, DepthAttachments[Index].Image, DepthAttachments[Index].Memory, 0) != VK_SUCCESS)
            {
                SwapchainValid = false;
                return false;
            }

            VkImageViewCreateInfo DepthViewInfo{};
            DepthViewInfo.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
            DepthViewInfo.image = DepthAttachments[Index].Image;
            DepthViewInfo.viewType = VK_IMAGE_VIEW_TYPE_2D;
            DepthViewInfo.format = DepthFormat;
            DepthViewInfo.subresourceRange.aspectMask = DepthAspect;
            DepthViewInfo.subresourceRange.baseMipLevel = 0;
            DepthViewInfo.subresourceRange.levelCount = 1;
            DepthViewInfo.subresourceRange.baseArrayLayer = 0;
            DepthViewInfo.subresourceRange.layerCount = 1;
            if (vkCreateImageView(Device, &DepthViewInfo, nullptr, &DepthAttachments[Index].View) != VK_SUCCESS)
            {
                SwapchainValid = false;
                return false;
            }

            const std::array<VkImageView, 2> FbAttachments =
            {{
                SwapchainImageViews[Index],
                DepthAttachments[Index].View
            }};
            VkFramebufferCreateInfo FbInfo{};
            FbInfo.sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO;
            FbInfo.renderPass = RenderPass;
            FbInfo.attachmentCount = static_cast<uint32_t>(FbAttachments.size());
            FbInfo.pAttachments = FbAttachments.data();
            FbInfo.width = Extent.width;
            FbInfo.height = Extent.height;
            FbInfo.layers = 1;
            if (vkCreateFramebuffer(Device, &FbInfo, nullptr, &Framebuffers[Index]) != VK_SUCCESS)
            {
                SwapchainValid = false;
                return false;
            }

            VkSemaphoreCreateInfo SemaphoreInfo{};
            SemaphoreInfo.sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO;
            if (vkCreateSemaphore(Device, &SemaphoreInfo, nullptr, &RenderFinishedSemaphores[Index]) != VK_SUCCESS)
            {
                SwapchainValid = false;
                return false;
            }
        }

        Viewport.x = 0.0f;
        Viewport.y = 0.0f;
        Viewport.width = static_cast<float>(Extent.width);
        Viewport.height = static_cast<float>(Extent.height);
        Viewport.minDepth = 0.0f;
        Viewport.maxDepth = 1.0f;

        FullScissor.offset = { 0, 0 };
        FullScissor.extent = Extent;
        CurrentScissor = ComputeClampedScissor();

        SwapchainValid = true;
        SwapchainNeedsRecreate = false;
        return true;
    }

    VkRect2D ComputeClampedScissor() const
    {
        if (!ScissorEnabled)
        {
            return FullScissor;
        }
        const int32_t MaxW = static_cast<int32_t>(Extent.width);
        const int32_t MaxH = static_cast<int32_t>(Extent.height);
        const int32_t X0 = (std::clamp)(PendingScissorRect.X, 0, MaxW);
        const int32_t Y0 = (std::clamp)(PendingScissorRect.Y, 0, MaxH);
        const int64_t RawX1 = static_cast<int64_t>(PendingScissorRect.X) +
            static_cast<int64_t>(PendingScissorRect.Width);
        const int64_t RawY1 = static_cast<int64_t>(PendingScissorRect.Y) +
            static_cast<int64_t>(PendingScissorRect.Height);
        const int32_t X1 = static_cast<int32_t>(
            (std::clamp)(RawX1, static_cast<int64_t>(X0), static_cast<int64_t>(MaxW)));
        const int32_t Y1 = static_cast<int32_t>(
            (std::clamp)(RawY1, static_cast<int64_t>(Y0), static_cast<int64_t>(MaxH)));
        VkRect2D Rect{};
        Rect.offset = { X0, Y0 };
        Rect.extent = { static_cast<uint32_t>(X1 - X0), static_cast<uint32_t>(Y1 - Y0) };
        return Rect;
    }

    void DestroyTextureRecord(TextureRecord& Record)
    {
        if (Record.DescriptorSet)
        {
            DescriptorPools.Free(Device, Record.PoolIndex, Record.DescriptorSet);
        }
        if (Record.View)
        {
            vkDestroyImageView(Device, Record.View, nullptr);
        }
        if (Record.Image)
        {
            vkDestroyImage(Device, Record.Image, nullptr);
        }
        if (Record.Memory)
        {
            vkFreeMemory(Device, Record.Memory, nullptr);
        }
        Record = {};
    }

    void FlushRetiredResources()
    {
        size_t WriteGeom = 0;
        for (size_t Index = 0; Index < RetiredGeometries.size(); ++Index)
        {
            if (RetiredGeometries[Index].RetireSerial <= CompletedSerial)
            {
                BufferPool.Free(RetiredGeometries[Index].Allocation);
            }
            else
            {
                if (WriteGeom != Index)
                {
                    RetiredGeometries[WriteGeom] = RetiredGeometries[Index];
                }
                ++WriteGeom;
            }
        }
        RetiredGeometries.resize(WriteGeom);

        size_t WriteTex = 0;
        for (size_t Index = 0; Index < RetiredTextures.size(); ++Index)
        {
            if (RetiredTextures[Index].RetireSerial <= CompletedSerial)
            {
                DestroyTextureRecord(RetiredTextures[Index].Record);
            }
            else
            {
                if (WriteTex != Index)
                {
                    RetiredTextures[WriteTex] = RetiredTextures[Index];
                }
                ++WriteTex;
            }
        }
        RetiredTextures.resize(WriteTex);
    }

    template <typename TFunc>
    bool ExecuteOneTimeUpload(TFunc&& Record)
    {
        if (!Device || !GraphicsQueue || !UploadCommandPool || !UploadCommandBuffer || !UploadFence)
        {
            return false;
        }
        if (vkResetCommandPool(Device, UploadCommandPool, 0) != VK_SUCCESS)
        {
            return false;
        }
        VkCommandBufferBeginInfo BeginInfo{};
        BeginInfo.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO;
        BeginInfo.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
        if (vkBeginCommandBuffer(UploadCommandBuffer, &BeginInfo) != VK_SUCCESS)
        {
            return false;
        }
        Record(UploadCommandBuffer);
        if (vkEndCommandBuffer(UploadCommandBuffer) != VK_SUCCESS)
        {
            return false;
        }
        VkSubmitInfo SubmitInfo{};
        SubmitInfo.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO;
        SubmitInfo.commandBufferCount = 1;
        SubmitInfo.pCommandBuffers = &UploadCommandBuffer;
        if (vkQueueSubmit(GraphicsQueue, 1, &SubmitInfo, UploadFence) != VK_SUCCESS)
        {
            return false;
        }
        const bool Waited = vkWaitForFences(Device, 1, &UploadFence, VK_TRUE, UINT64_MAX) == VK_SUCCESS;
        const bool Reset = Waited && vkResetFences(Device, 1, &UploadFence) == VK_SUCCESS;
        return Reset;
    }

    bool CreateTextureRecord(const uint8_t* PremultipliedRgba, int32_t Width, int32_t Height,
        TextureRecord& OutRecord)
    {
        if (!PremultipliedRgba || Width <= 0 || Height <= 0)
        {
            return false;
        }
        const VkDeviceSize ByteSize =
            static_cast<VkDeviceSize>(Width) * static_cast<VkDeviceSize>(Height) * 4u;

        HostBuffer Staging{};
        if (!CreateHostBuffer(PhysicalDevice, Device, ByteSize,
            VK_BUFFER_USAGE_TRANSFER_SRC_BIT, Staging))
        {
            return false;
        }
        std::memcpy(Staging.Mapped, PremultipliedRgba, static_cast<size_t>(ByteSize));

        VkImageCreateInfo ImageInfo{};
        ImageInfo.sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO;
        ImageInfo.imageType = VK_IMAGE_TYPE_2D;
        ImageInfo.format = VK_FORMAT_R8G8B8A8_UNORM;
        ImageInfo.extent = { static_cast<uint32_t>(Width), static_cast<uint32_t>(Height), 1 };
        ImageInfo.mipLevels = 1;
        ImageInfo.arrayLayers = 1;
        ImageInfo.samples = VK_SAMPLE_COUNT_1_BIT;
        ImageInfo.tiling = VK_IMAGE_TILING_OPTIMAL;
        ImageInfo.usage = VK_IMAGE_USAGE_TRANSFER_DST_BIT | VK_IMAGE_USAGE_SAMPLED_BIT;
        ImageInfo.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
        ImageInfo.initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;

        if (vkCreateImage(Device, &ImageInfo, nullptr, &OutRecord.Image) != VK_SUCCESS)
        {
            DestroyHostBuffer(Device, Staging);
            return false;
        }

        VkMemoryRequirements Requirements{};
        vkGetImageMemoryRequirements(Device, OutRecord.Image, &Requirements);
        uint32_t MemoryType = FindMemoryType(
            PhysicalDevice, Requirements.memoryTypeBits, VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT);
        if (MemoryType == UINT32_MAX)
        {
            MemoryType = FindMemoryType(PhysicalDevice, Requirements.memoryTypeBits, 0);
        }
        if (MemoryType == UINT32_MAX)
        {
            DestroyHostBuffer(Device, Staging);
            DestroyTextureRecord(OutRecord);
            return false;
        }

        VkMemoryAllocateInfo AllocateInfo{};
        AllocateInfo.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
        AllocateInfo.allocationSize = Requirements.size;
        AllocateInfo.memoryTypeIndex = MemoryType;
        if (vkAllocateMemory(Device, &AllocateInfo, nullptr, &OutRecord.Memory) != VK_SUCCESS ||
            vkBindImageMemory(Device, OutRecord.Image, OutRecord.Memory, 0) != VK_SUCCESS)
        {
            DestroyHostBuffer(Device, Staging);
            DestroyTextureRecord(OutRecord);
            return false;
        }

        const bool Uploaded = ExecuteOneTimeUpload([&](VkCommandBuffer Cmd)
        {
            VkImageMemoryBarrier ToTransfer{};
            ToTransfer.sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER;
            ToTransfer.srcAccessMask = 0;
            ToTransfer.dstAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
            ToTransfer.oldLayout = VK_IMAGE_LAYOUT_UNDEFINED;
            ToTransfer.newLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
            ToTransfer.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
            ToTransfer.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
            ToTransfer.image = OutRecord.Image;
            ToTransfer.subresourceRange = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 };
            vkCmdPipelineBarrier(Cmd,
                VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT,
                VK_PIPELINE_STAGE_TRANSFER_BIT,
                0, 0, nullptr, 0, nullptr, 1, &ToTransfer);

            VkBufferImageCopy Region{};
            Region.imageSubresource = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1 };
            Region.imageExtent = { static_cast<uint32_t>(Width), static_cast<uint32_t>(Height), 1 };
            vkCmdCopyBufferToImage(Cmd, Staging.Handle, OutRecord.Image,
                VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &Region);

            VkImageMemoryBarrier ToSample{};
            ToSample.sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER;
            ToSample.srcAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
            ToSample.dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
            ToSample.oldLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
            ToSample.newLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
            ToSample.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
            ToSample.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
            ToSample.image = OutRecord.Image;
            ToSample.subresourceRange = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 };
            vkCmdPipelineBarrier(Cmd,
                VK_PIPELINE_STAGE_TRANSFER_BIT,
                VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT,
                0, 0, nullptr, 0, nullptr, 1, &ToSample);
        });
        DestroyHostBuffer(Device, Staging);
        if (!Uploaded)
        {
            DestroyTextureRecord(OutRecord);
            return false;
        }

        VkImageViewCreateInfo ViewInfo{};
        ViewInfo.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
        ViewInfo.image = OutRecord.Image;
        ViewInfo.viewType = VK_IMAGE_VIEW_TYPE_2D;
        ViewInfo.format = VK_FORMAT_R8G8B8A8_UNORM;
        ViewInfo.subresourceRange = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 };
        if (vkCreateImageView(Device, &ViewInfo, nullptr, &OutRecord.View) != VK_SUCCESS)
        {
            DestroyTextureRecord(OutRecord);
            return false;
        }

        if (!DescriptorPools.Allocate(Device, UiDescriptorSetLayout,
            OutRecord.DescriptorSet, OutRecord.PoolIndex))
        {
            DestroyTextureRecord(OutRecord);
            return false;
        }

        VkDescriptorImageInfo ImageDesc{};
        ImageDesc.sampler = UiSampler;
        ImageDesc.imageView = OutRecord.View;
        ImageDesc.imageLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;

        VkWriteDescriptorSet Write{};
        Write.sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
        Write.dstSet = OutRecord.DescriptorSet;
        Write.dstBinding = 0;
        Write.descriptorCount = 1;
        Write.descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER;
        Write.pImageInfo = &ImageDesc;
        vkUpdateDescriptorSets(Device, 1, &Write, 0, nullptr);
        return true;
    }

    void RecordReadback(VkCommandBuffer Cmd, uint32_t Slot, uint32_t ImageIndex)
    {
        const VkDeviceSize RequiredSize =
            static_cast<VkDeviceSize>(Extent.width) *
            static_cast<VkDeviceSize>(Extent.height) * 4u;
        auto& ReadbackBuffer = Frames[Slot].ReadbackBuffer;
        if (ReadbackBuffer.Capacity < RequiredSize)
        {
            DestroyHostBuffer(Device, ReadbackBuffer);
            if (!CreateHostBuffer(PhysicalDevice, Device, RequiredSize,
                VK_BUFFER_USAGE_TRANSFER_DST_BIT, ReadbackBuffer))
            {
                ReadbackRequested = false;
                return;
            }
        }

        VkImageMemoryBarrier Barrier{};
        Barrier.sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER;
        Barrier.srcAccessMask = VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;
        Barrier.dstAccessMask = VK_ACCESS_TRANSFER_READ_BIT;
        Barrier.oldLayout = VK_IMAGE_LAYOUT_PRESENT_SRC_KHR;
        Barrier.newLayout = VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL;
        Barrier.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        Barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        Barrier.image = SwapchainImages[ImageIndex];
        Barrier.subresourceRange = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1 };
        vkCmdPipelineBarrier(Cmd,
            VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT,
            VK_PIPELINE_STAGE_TRANSFER_BIT,
            0, 0, nullptr, 0, nullptr, 1, &Barrier);

        VkBufferImageCopy Copy{};
        Copy.imageSubresource = { VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1 };
        Copy.imageExtent = { Extent.width, Extent.height, 1 };
        vkCmdCopyImageToBuffer(Cmd, SwapchainImages[ImageIndex],
            VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, ReadbackBuffer.Handle, 1, &Copy);

        Barrier.srcAccessMask = VK_ACCESS_TRANSFER_READ_BIT;
        Barrier.dstAccessMask = 0;
        Barrier.oldLayout = VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL;
        Barrier.newLayout = VK_IMAGE_LAYOUT_PRESENT_SRC_KHR;
        vkCmdPipelineBarrier(Cmd,
            VK_PIPELINE_STAGE_TRANSFER_BIT,
            VK_PIPELINE_STAGE_BOTTOM_OF_PIPE_BIT,
            0, 0, nullptr, 0, nullptr, 1, &Barrier);

        VkBufferMemoryBarrier HostBarrier{};
        HostBarrier.sType = VK_STRUCTURE_TYPE_BUFFER_MEMORY_BARRIER;
        HostBarrier.srcAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
        HostBarrier.dstAccessMask = VK_ACCESS_HOST_READ_BIT;
        HostBarrier.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        HostBarrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        HostBarrier.buffer = ReadbackBuffer.Handle;
        HostBarrier.size = RequiredSize;
        vkCmdPipelineBarrier(Cmd,
            VK_PIPELINE_STAGE_TRANSFER_BIT,
            VK_PIPELINE_STAGE_HOST_BIT,
            0, 0, nullptr, 1, &HostBarrier, 0, nullptr);

        LastReadbackSlot = Slot;
        LastReadbackWidth = Extent.width;
        LastReadbackHeight = Extent.height;
        HasReadbackData = true;
        ReadbackRequested = false;
    }

    void Shutdown()
    {
        if (Device)
        {
            vkDeviceWaitIdle(Device);

            for (auto& Entry : RetiredTextures)
            {
                DestroyTextureRecord(Entry.Record);
            }
            RetiredTextures.clear();

            for (auto& Pair : Textures)
            {
                DestroyTextureRecord(Pair.second);
            }
            Textures.clear();

            DestroyTextureRecord(WhiteTexture);
            RetiredGeometries.clear();
            Geometries.clear();
            BufferPool.Destroy(Device);
            DescriptorPools.Destroy(Device);

            if (UiSampler)
            {
                vkDestroySampler(Device, UiSampler, nullptr);
                UiSampler = VK_NULL_HANDLE;
            }
            if (UiDescriptorSetLayout)
            {
                vkDestroyDescriptorSetLayout(Device, UiDescriptorSetLayout, nullptr);
                UiDescriptorSetLayout = VK_NULL_HANDLE;
            }
            if (UiQuadPipeline)
            {
                vkDestroyPipeline(Device, UiQuadPipeline, nullptr);
                UiQuadPipeline = VK_NULL_HANDLE;
            }
            if (UiDepthPipeline)
            {
                vkDestroyPipeline(Device, UiDepthPipeline, nullptr);
                UiDepthPipeline = VK_NULL_HANDLE;
            }
            if (UiQuadPipelineLayout)
            {
                vkDestroyPipelineLayout(Device, UiQuadPipelineLayout, nullptr);
                UiQuadPipelineLayout = VK_NULL_HANDLE;
            }
            if (UiDepthPipelineLayout)
            {
                vkDestroyPipelineLayout(Device, UiDepthPipelineLayout, nullptr);
                UiDepthPipelineLayout = VK_NULL_HANDLE;
            }

            DestroyReadbackBuffers();
            DestroySwapchainViewsAndFramebuffers();

            if (RenderPass)
            {
                vkDestroyRenderPass(Device, RenderPass, nullptr);
                RenderPass = VK_NULL_HANDLE;
            }
            if (Swapchain)
            {
                vkDestroySwapchainKHR(Device, Swapchain, nullptr);
                Swapchain = VK_NULL_HANDLE;
            }

            for (uint32_t Slot = 0; Slot < FrameSlotCount; ++Slot)
            {
                if (Frames[Slot].ImageAvailableSemaphore)
                {
                    vkDestroySemaphore(Device, Frames[Slot].ImageAvailableSemaphore, nullptr);
                    Frames[Slot].ImageAvailableSemaphore = VK_NULL_HANDLE;
                }
                if (Frames[Slot].InFlightFence)
                {
                    vkDestroyFence(Device, Frames[Slot].InFlightFence, nullptr);
                    Frames[Slot].InFlightFence = VK_NULL_HANDLE;
                }
                if (Frames[Slot].CommandPool)
                {
                    vkDestroyCommandPool(Device, Frames[Slot].CommandPool, nullptr);
                    Frames[Slot].CommandPool = VK_NULL_HANDLE;
                    Frames[Slot].CommandBuffer = VK_NULL_HANDLE;
                }
            }

            if (UploadFence)
            {
                vkDestroyFence(Device, UploadFence, nullptr);
                UploadFence = VK_NULL_HANDLE;
            }
            if (UploadCommandPool)
            {
                vkDestroyCommandPool(Device, UploadCommandPool, nullptr);
                UploadCommandPool = VK_NULL_HANDLE;
                UploadCommandBuffer = VK_NULL_HANDLE;
            }

            vkDestroyDevice(Device, nullptr);
            Device = VK_NULL_HANDLE;
        }

        if (Surface && Instance)
        {
            vkDestroySurfaceKHR(Instance, Surface, nullptr);
            Surface = VK_NULL_HANDLE;
        }

        if (DebugMessenger && Instance)
        {
            auto DestroyDebugMessenger = reinterpret_cast<PFN_vkDestroyDebugUtilsMessengerEXT>(
                vkGetInstanceProcAddr(Instance, "vkDestroyDebugUtilsMessengerEXT"));
            if (DestroyDebugMessenger)
            {
                DestroyDebugMessenger(Instance, DebugMessenger, nullptr);
            }
            DebugMessenger = VK_NULL_HANDLE;
        }

        if (Instance)
        {
            vkDestroyInstance(Instance, nullptr);
            Instance = VK_NULL_HANDLE;
        }

        PhysicalDevice = VK_NULL_HANDLE;
        GraphicsQueue = VK_NULL_HANDLE;
        PresentQueue = VK_NULL_HANDLE;
        CurrentCommandBuffer = VK_NULL_HANDLE;
        Ready = false;
        SwapchainValid = false;
        InFrame = false;
        Presented = false;
    }
};

NativeVulkanSurface::NativeVulkanSurface() : State(std::make_unique<Impl>())
{
    SetIdentityMatrix(State->CurrentTransform);
}

NativeVulkanSurface::~NativeVulkanSurface()
{
    Shutdown();
}

bool NativeVulkanSurface::Initialize(void* WindowHandle, uint32_t Width, uint32_t Height,
    bool EnableVSync, bool EnableValidation)
{
    Shutdown();
    if (!WindowHandle || Width == 0 || Height == 0)
    {
        return false;
    }
    State->Window = static_cast<HWND>(WindowHandle);
    State->RequestedWidth = Width;
    State->RequestedHeight = Height;
    State->RequestedVSync = EnableVSync;
    SetIdentityMatrix(State->CurrentTransform);

    const bool Initialized =
        State->CreateInstance(EnableValidation) &&
        State->CreateWin32Surface() &&
        State->SelectPhysicalDevice() &&
        State->CreateLogicalDevice() &&
        State->CreateUploadTools() &&
        State->CreateFrameSyncResources() &&
        State->CreateUiStaticResources() &&
        State->RecreateSwapchain();
    if (!Initialized)
    {
        State->Shutdown();
        return false;
    }
    State->Ready = true;
    return true;
}

void NativeVulkanSurface::Shutdown()
{
    if (State)
    {
        State->Shutdown();
    }
}

bool NativeVulkanSurface::IsReady() const { return State && State->Ready; }
bool NativeVulkanSurface::IsSwapchainValid() const { return State && State->SwapchainValid; }
bool NativeVulkanSurface::IsVSyncEnabled() const { return State && State->VSyncEnabled; }
bool NativeVulkanSurface::IsValidationEnabled() const { return State && State->ValidationEnabled; }
bool NativeVulkanSurface::WasPresented() const { return State && State->Presented; }
uint32_t NativeVulkanSurface::GetUiDrawCalls() const { return State ? State->UiDrawCalls : 0; }

bool NativeVulkanSurface::GetDeviceContext(SharpVulkanDeviceContext& OutContext) const
{
    if (!State || !State->Ready || !State->GraphicsQueue)
    {
        return false;
    }
    OutContext.GraphicsQueue = State->GraphicsQueue;
    OutContext.GraphicsQueueFamily = State->GraphicsQueueFamily;
    return true;
}

bool NativeVulkanSurface::GetFrameContext(SharpVulkanFrameContext& OutContext) const
{
    if (!State || !State->PhysicalDevice || !State->Device || !State->RenderPass)
    {
        return false;
    }
    OutContext.PhysicalDevice = State->PhysicalDevice;
    OutContext.Device = State->Device;
    OutContext.RenderPass = State->RenderPass;
    OutContext.CommandBuffer = State->CurrentCommandBuffer;
    OutContext.Extent = State->Extent;
    OutContext.Viewport = State->Viewport;
    OutContext.Scissor = State->CurrentScissor;
    OutContext.FrameSlot = State->CurrentFrameSlot;
    OutContext.RenderPassGeneration = State->RenderPassGeneration;
    return true;
}

void NativeVulkanSurface::Resize(uint32_t Width, uint32_t Height)
{
    if (!State || !State->Ready || Width == 0 || Height == 0)
    {
        return;
    }
    State->RequestedWidth = Width;
    State->RequestedHeight = Height;
    if (State->InFrame)
    {
        State->SwapchainNeedsRecreate = true;
        return;
    }
    if (State->SwapchainValid && State->Extent.width == Width && State->Extent.height == Height)
    {
        return;
    }
    State->RecreateSwapchain();
}

void NativeVulkanSurface::BeginFrame()
{
    if (!State || !State->Ready)
    {
        return;
    }
    State->Presented = false;
    State->InFrame = false;
    State->CurrentCommandBuffer = VK_NULL_HANDLE;
    State->UiDrawCalls = 0;

    auto& Frame = State->Frames[State->CurrentFrameSlot];
    if (vkWaitForFences(State->Device, 1, &Frame.InFlightFence, VK_TRUE, UINT64_MAX) != VK_SUCCESS)
    {
        return;
    }
    if (Frame.SubmittedSerial > State->CompletedSerial)
    {
        State->CompletedSerial = Frame.SubmittedSerial;
    }
    State->FlushRetiredResources();

    if (!State->SwapchainValid || State->SwapchainNeedsRecreate)
    {
        if (!State->RecreateSwapchain())
        {
            return;
        }
    }

    uint32_t ImageIndex = 0;
    VkResult AcquireResult = vkAcquireNextImageKHR(
        State->Device, State->Swapchain, UINT64_MAX,
        Frame.ImageAvailableSemaphore, VK_NULL_HANDLE, &ImageIndex);
    if (AcquireResult == VK_ERROR_OUT_OF_DATE_KHR)
    {
        State->SwapchainNeedsRecreate = true;
        if (!State->RecreateSwapchain())
        {
            return;
        }
        AcquireResult = vkAcquireNextImageKHR(
            State->Device, State->Swapchain, UINT64_MAX,
            Frame.ImageAvailableSemaphore, VK_NULL_HANDLE, &ImageIndex);
    }
    if (AcquireResult != VK_SUCCESS && AcquireResult != VK_SUBOPTIMAL_KHR)
    {
        State->SwapchainNeedsRecreate = true;
        return;
    }
    if (AcquireResult == VK_SUBOPTIMAL_KHR)
    {
        State->SwapchainNeedsRecreate = true;
    }

    if (State->ImagesInFlight[ImageIndex] != VK_NULL_HANDLE &&
        State->ImagesInFlight[ImageIndex] != Frame.InFlightFence)
    {
        vkWaitForFences(State->Device, 1, &State->ImagesInFlight[ImageIndex], VK_TRUE, UINT64_MAX);
    }
    State->ImagesInFlight[ImageIndex] = Frame.InFlightFence;

    if (vkResetFences(State->Device, 1, &Frame.InFlightFence) != VK_SUCCESS)
    {
        return;
    }
    if (vkResetCommandPool(State->Device, Frame.CommandPool, 0) != VK_SUCCESS)
    {
        return;
    }

    VkCommandBufferBeginInfo BeginInfo{};
    BeginInfo.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO;
    BeginInfo.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
    if (vkBeginCommandBuffer(Frame.CommandBuffer, &BeginInfo) != VK_SUCCESS)
    {
        return;
    }

    ++State->CurrentSubmitSerial;
    Frame.SubmittedSerial = State->CurrentSubmitSerial;
    State->CurrentImageIndex = ImageIndex;
    State->CurrentCommandBuffer = Frame.CommandBuffer;

    std::array<VkClearValue, 2> ClearValues{};
    ClearValues[0].color = {{ 0.0f, 0.0f, 0.0f, 1.0f }};
    ClearValues[1].depthStencil = { 1.0f, 0 };

    VkRenderPassBeginInfo PassBegin{};
    PassBegin.sType = VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO;
    PassBegin.renderPass = State->RenderPass;
    PassBegin.framebuffer = State->Framebuffers[ImageIndex];
    PassBegin.renderArea.offset = { 0, 0 };
    PassBegin.renderArea.extent = State->Extent;
    PassBegin.clearValueCount = static_cast<uint32_t>(ClearValues.size());
    PassBegin.pClearValues = ClearValues.data();

    vkCmdBeginRenderPass(State->CurrentCommandBuffer, &PassBegin, VK_SUBPASS_CONTENTS_INLINE);

    SetIdentityMatrix(State->CurrentTransform);
    State->ScissorEnabled = false;
    State->CurrentScissor = State->FullScissor;
    vkCmdSetViewport(State->CurrentCommandBuffer, 0, 1, &State->Viewport);
    vkCmdSetScissor(State->CurrentCommandBuffer, 0, 1, &State->CurrentScissor);
    State->InFrame = true;
}

void NativeVulkanSurface::EndFrame()
{
    if (!State || !State->Ready || !State->InFrame || !State->CurrentCommandBuffer)
    {
        return;
    }

    const uint32_t Slot = State->CurrentFrameSlot;
    const uint32_t ImageIndex = State->CurrentImageIndex;
    auto& Frame = State->Frames[Slot];
    VkCommandBuffer Cmd = State->CurrentCommandBuffer;

    vkCmdEndRenderPass(Cmd);
    if (State->ReadbackRequested)
    {
        State->RecordReadback(Cmd, Slot, ImageIndex);
    }

    if (vkEndCommandBuffer(Cmd) != VK_SUCCESS)
    {
        State->InFrame = false;
        State->CurrentCommandBuffer = VK_NULL_HANDLE;
        return;
    }

    const VkPipelineStageFlags WaitStage = VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
    VkSemaphore RenderFinished = State->RenderFinishedSemaphores[ImageIndex];

    VkSubmitInfo SubmitInfo{};
    SubmitInfo.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO;
    SubmitInfo.waitSemaphoreCount = 1;
    SubmitInfo.pWaitSemaphores = &Frame.ImageAvailableSemaphore;
    SubmitInfo.pWaitDstStageMask = &WaitStage;
    SubmitInfo.commandBufferCount = 1;
    SubmitInfo.pCommandBuffers = &Cmd;
    SubmitInfo.signalSemaphoreCount = 1;
    SubmitInfo.pSignalSemaphores = &RenderFinished;

    if (vkQueueSubmit(State->GraphicsQueue, 1, &SubmitInfo, Frame.InFlightFence) != VK_SUCCESS)
    {
        State->InFrame = false;
        State->CurrentCommandBuffer = VK_NULL_HANDLE;
        return;
    }

    VkPresentInfoKHR PresentInfo{};
    PresentInfo.sType = VK_STRUCTURE_TYPE_PRESENT_INFO_KHR;
    PresentInfo.waitSemaphoreCount = 1;
    PresentInfo.pWaitSemaphores = &RenderFinished;
    PresentInfo.swapchainCount = 1;
    PresentInfo.pSwapchains = &State->Swapchain;
    PresentInfo.pImageIndices = &ImageIndex;

    const VkResult PresentResult = vkQueuePresentKHR(State->PresentQueue, &PresentInfo);
    if (PresentResult == VK_ERROR_OUT_OF_DATE_KHR || PresentResult == VK_SUBOPTIMAL_KHR)
    {
        State->SwapchainNeedsRecreate = true;
    }
    State->Presented = (PresentResult == VK_SUCCESS || PresentResult == VK_SUBOPTIMAL_KHR);
    State->InFrame = false;
    State->CurrentCommandBuffer = VK_NULL_HANDLE;
    State->CurrentFrameSlot = (State->CurrentFrameSlot + 1u) % FrameSlotCount;
}

void NativeVulkanSurface::RequestReadback()
{
    if (State && State->Ready)
    {
        State->ReadbackRequested = true;
    }
}

bool NativeVulkanSurface::ReadPixels(std::vector<unsigned char>& Pixels,
    uint32_t& Width, uint32_t& Height)
{
    if (!State || !State->Ready || !State->HasReadbackData ||
        State->LastReadbackWidth == 0 || State->LastReadbackHeight == 0)
    {
        return false;
    }
    const auto& ReadbackBuffer = State->Frames[State->LastReadbackSlot].ReadbackBuffer;
    const size_t RowBytes = static_cast<size_t>(State->LastReadbackWidth) * 4u;
    const size_t TotalBytes = RowBytes * static_cast<size_t>(State->LastReadbackHeight);
    if (!ReadbackBuffer.Mapped || ReadbackBuffer.Capacity < TotalBytes)
    {
        return false;
    }
    if (vkDeviceWaitIdle(State->Device) != VK_SUCCESS)
    {
        return false;
    }

    Pixels.resize(TotalBytes);
    const auto* Source = static_cast<const unsigned char*>(ReadbackBuffer.Mapped);
    for (uint32_t Row = 0; Row < State->LastReadbackHeight; ++Row)
    {
        const size_t DestOffset = static_cast<size_t>(State->LastReadbackHeight - 1u - Row) * RowBytes;
        const size_t SourceOffset = static_cast<size_t>(Row) * RowBytes;
        std::memcpy(Pixels.data() + DestOffset, Source + SourceOffset, RowBytes);
    }

    const bool NeedsSwapRb =
        State->SwapchainFormat.format == VK_FORMAT_R8G8B8A8_UNORM ||
        State->SwapchainFormat.format == VK_FORMAT_R8G8B8A8_SRGB;
    if (NeedsSwapRb)
    {
        for (size_t Offset = 0; Offset < TotalBytes; Offset += 4u)
        {
            std::swap(Pixels[Offset], Pixels[Offset + 2u]);
        }
    }
    for (size_t Offset = 3u; Offset < TotalBytes; Offset += 4u)
    {
        Pixels[Offset] = 0xFFu;
    }

    Width = State->LastReadbackWidth;
    Height = State->LastReadbackHeight;
    return true;
}

NativeUiGeometryHandle NativeVulkanSurface::CompileGeometry(
    const NativeUiVertex* Vertices,
    uint32_t VertexCount,
    const int32_t* Indices,
    uint32_t IndexCount)
{
    if (!State || !State->Ready || !Vertices || VertexCount == 0 || !Indices || IndexCount == 0)
    {
        return 0;
    }
    const VkDeviceSize VertexBytes = static_cast<VkDeviceSize>(VertexCount) * sizeof(NativeUiVertex);
    const VkDeviceSize VertexBytesAligned = AlignUp(VertexBytes, UiBufferAlignment);
    const VkDeviceSize IndexBytes = static_cast<VkDeviceSize>(IndexCount) * sizeof(uint32_t);
    const VkDeviceSize TotalBytes = VertexBytesAligned + IndexBytes;

    UiBufferAllocation Alloc{};
    if (!State->BufferPool.Allocate(State->PhysicalDevice, State->Device, TotalBytes, Alloc))
    {
        return 0;
    }
    std::memcpy(Alloc.Mapped, Vertices, static_cast<size_t>(VertexBytes));
    std::memcpy(Alloc.Mapped + VertexBytesAligned, Indices, static_cast<size_t>(IndexBytes));

    GeometryRecord Record{};
    Record.Allocation = Alloc;
    Record.VertexOffset = Alloc.Offset;
    Record.IndexOffset = Alloc.Offset + VertexBytesAligned;
    Record.IndexCount = IndexCount;

    const NativeUiGeometryHandle Handle = State->NextGeometryHandle++;
    State->Geometries.emplace(Handle, Record);
    return Handle;
}

void NativeVulkanSurface::ReleaseGeometry(NativeUiGeometryHandle Handle)
{
    if (!State || !State->Ready || Handle == 0)
    {
        return;
    }
    auto Iterator = State->Geometries.find(Handle);
    if (Iterator == State->Geometries.end())
    {
        return;
    }
    const UiBufferAllocation Alloc = Iterator->second.Allocation;
    State->Geometries.erase(Iterator);
    if (!State->InFrame && State->CurrentSubmitSerial <= State->CompletedSerial)
    {
        State->BufferPool.Free(Alloc);
    }
    else
    {
        State->RetiredGeometries.push_back(RetiredGeometry{ Alloc, State->CurrentSubmitSerial });
    }
}

NativeUiTextureHandle NativeVulkanSurface::CreateTexture(
    const uint8_t* PremultipliedRgba,
    int32_t Width,
    int32_t Height)
{
    if (!State || !State->Ready)
    {
        return 0;
    }
    TextureRecord Record{};
    if (!State->CreateTextureRecord(PremultipliedRgba, Width, Height, Record))
    {
        return 0;
    }
    const NativeUiTextureHandle Handle = State->NextTextureHandle++;
    State->Textures.emplace(Handle, Record);
    return Handle;
}

void NativeVulkanSurface::ReleaseTexture(NativeUiTextureHandle Handle)
{
    if (!State || !State->Ready || Handle == 0)
    {
        return;
    }
    auto Iterator = State->Textures.find(Handle);
    if (Iterator == State->Textures.end())
    {
        return;
    }
    TextureRecord Record = Iterator->second;
    State->Textures.erase(Iterator);
    if (!State->InFrame && State->CurrentSubmitSerial <= State->CompletedSerial)
    {
        State->DestroyTextureRecord(Record);
    }
    else
    {
        State->RetiredTextures.push_back(RetiredTexture{ Record, State->CurrentSubmitSerial });
    }
}

void NativeVulkanSurface::SetScissor(bool Enabled, const NativeUiScissorRect& Rect)
{
    if (!State || !State->Ready)
    {
        return;
    }
    State->ScissorEnabled = Enabled;
    State->PendingScissorRect = Rect;
    State->CurrentScissor = State->ComputeClampedScissor();
    if (State->InFrame && State->CurrentCommandBuffer)
    {
        vkCmdSetScissor(State->CurrentCommandBuffer, 0, 1, &State->CurrentScissor);
    }
}

void NativeVulkanSurface::SetTransform(const float* Matrix4x4ColMajorOrNull)
{
    if (!State)
    {
        return;
    }
    if (Matrix4x4ColMajorOrNull)
    {
        std::memcpy(State->CurrentTransform, Matrix4x4ColMajorOrNull, sizeof(float) * 16u);
    }
    else
    {
        SetIdentityMatrix(State->CurrentTransform);
    }
}

void NativeVulkanSurface::DrawGeometry(
    NativeUiGeometryHandle Geometry,
    float TranslateX,
    float TranslateY,
    NativeUiTextureHandle Texture)
{
    if (!State || !State->Ready || !State->InFrame || !State->CurrentCommandBuffer || Geometry == 0)
    {
        return;
    }
    auto GeomIt = State->Geometries.find(Geometry);
    if (GeomIt == State->Geometries.end())
    {
        return;
    }
    const auto& Record = GeomIt->second;

    VkDescriptorSet DescriptorSet = State->WhiteTexture.DescriptorSet;
    if (Texture != 0)
    {
        auto TexIt = State->Textures.find(Texture);
        if (TexIt != State->Textures.end())
        {
            DescriptorSet = TexIt->second.DescriptorSet;
        }
    }

    UiPushConstants Push{};
    std::memcpy(Push.Transform, State->CurrentTransform, sizeof(float) * 16u);
    Push.Translate[0] = TranslateX;
    Push.Translate[1] = TranslateY;
    Push.ViewportSize[0] = static_cast<float>(State->Extent.width);
    Push.ViewportSize[1] = static_cast<float>(State->Extent.height);

    VkCommandBuffer Cmd = State->CurrentCommandBuffer;
    vkCmdBindPipeline(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, State->UiQuadPipeline);
    vkCmdBindDescriptorSets(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS,
        State->UiQuadPipelineLayout, 0, 1, &DescriptorSet, 0, nullptr);
    vkCmdPushConstants(Cmd, State->UiQuadPipelineLayout,
        VK_SHADER_STAGE_VERTEX_BIT, 0, sizeof(UiPushConstants), &Push);

    const VkDeviceSize VertexOffset = Record.VertexOffset;
    vkCmdBindVertexBuffers(Cmd, 0, 1, &Record.Allocation.Buffer, &VertexOffset);
    vkCmdBindIndexBuffer(Cmd, Record.Allocation.Buffer, Record.IndexOffset, VK_INDEX_TYPE_UINT32);
    vkCmdDrawIndexed(Cmd, Record.IndexCount, 1, 0, 0, 0);
    ++State->UiDrawCalls;
}

void NativeVulkanSurface::RenderGeometryWithDepth(NativeUiGeometryHandle Geometry,
    float TranslateX, float TranslateY)
{
    if (!State || !State->Ready || !State->InFrame || !State->CurrentCommandBuffer || Geometry == 0)
    {
        return;
    }
    auto GeomIt = State->Geometries.find(Geometry);
    if (GeomIt == State->Geometries.end())
    {
        return;
    }
    const auto& Record = GeomIt->second;

    UiPushConstants Push{};
    SetIdentityMatrix(Push.Transform);
    Push.Translate[0] = TranslateX;
    Push.Translate[1] = TranslateY;
    Push.ViewportSize[0] = static_cast<float>(State->Extent.width);
    Push.ViewportSize[1] = static_cast<float>(State->Extent.height);

    VkCommandBuffer Cmd = State->CurrentCommandBuffer;
    vkCmdBindPipeline(Cmd, VK_PIPELINE_BIND_POINT_GRAPHICS, State->UiDepthPipeline);
    vkCmdPushConstants(Cmd, State->UiDepthPipelineLayout,
        VK_SHADER_STAGE_VERTEX_BIT, 0, sizeof(UiPushConstants), &Push);

    const VkDeviceSize VertexOffset = Record.VertexOffset;
    vkCmdBindVertexBuffers(Cmd, 0, 1, &Record.Allocation.Buffer, &VertexOffset);
    vkCmdBindIndexBuffer(Cmd, Record.Allocation.Buffer, Record.IndexOffset, VK_INDEX_TYPE_UINT32);
    vkCmdDrawIndexed(Cmd, Record.IndexCount, 1, 0, 0, 0);
}
