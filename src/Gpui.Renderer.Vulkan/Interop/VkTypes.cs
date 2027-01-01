using System.Runtime.InteropServices;

// Hand-written Vulkan 1.0 (+ KHR surface/swapchain, EXT debug utils) declarations: only what the
// renderer uses. Layouts follow vulkan_core.h on 64-bit targets: dispatchable handles are
// pointers, non-dispatchable handles are 64-bit integers, VkBool32 and enums are 32-bit.
#pragma warning disable CA1069 // enum values may repeat across Vulkan aliases
namespace Gpui.Renderer.Vulkan.Interop;

// ---- Handles ------------------------------------------------------------------------------

public readonly record struct VkInstance(nint Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkPhysicalDevice(nint Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkDevice(nint Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkQueue(nint Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkCommandBuffer(nint Handle) { public bool IsNull => Handle == 0; }

public readonly record struct VkBuffer(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkDeviceMemory(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkImage(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkImageView(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkSampler(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkShaderModule(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkPipeline(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkPipelineLayout(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkDescriptorSetLayout(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkDescriptorPool(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkDescriptorSet(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkRenderPass(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkFramebuffer(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkCommandPool(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkFence(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkSemaphore(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkSurfaceKHR(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkSwapchainKHR(ulong Handle) { public bool IsNull => Handle == 0; }
public readonly record struct VkDebugUtilsMessengerEXT(ulong Handle) { public bool IsNull => Handle == 0; }

// ---- Enums --------------------------------------------------------------------------------

public enum VkResult
{
    Success = 0,
    NotReady = 1,
    Timeout = 2,
    Incomplete = 5,
    ErrorOutOfHostMemory = -1,
    ErrorOutOfDeviceMemory = -2,
    ErrorInitializationFailed = -3,
    ErrorDeviceLost = -4,
    ErrorMemoryMapFailed = -5,
    ErrorLayerNotPresent = -6,
    ErrorExtensionNotPresent = -7,
    ErrorFeatureNotPresent = -8,
    ErrorIncompatibleDriver = -9,
    ErrorFormatNotSupported = -11,
    ErrorSurfaceLostKhr = -1000000000,
    ErrorNativeWindowInUseKhr = -1000000001,
    SuboptimalKhr = 1000001003,
    ErrorOutOfDateKhr = -1000001004,
}

public enum VkStructureType
{
    PhysicalDeviceProperties2 = 1000059001,
    PhysicalDeviceDriverProperties = 1000196000,
    ApplicationInfo = 0,
    InstanceCreateInfo = 1,
    DeviceQueueCreateInfo = 2,
    DeviceCreateInfo = 3,
    SubmitInfo = 4,
    MemoryAllocateInfo = 5,
    FenceCreateInfo = 8,
    SemaphoreCreateInfo = 9,
    BufferCreateInfo = 12,
    ImageCreateInfo = 14,
    ImageViewCreateInfo = 15,
    ShaderModuleCreateInfo = 16,
    PipelineShaderStageCreateInfo = 18,
    PipelineVertexInputStateCreateInfo = 19,
    PipelineInputAssemblyStateCreateInfo = 20,
    PipelineViewportStateCreateInfo = 22,
    PipelineRasterizationStateCreateInfo = 23,
    PipelineMultisampleStateCreateInfo = 24,
    PipelineDepthStencilStateCreateInfo = 25,
    PipelineColorBlendStateCreateInfo = 26,
    PipelineDynamicStateCreateInfo = 27,
    GraphicsPipelineCreateInfo = 28,
    PipelineLayoutCreateInfo = 30,
    SamplerCreateInfo = 31,
    DescriptorSetLayoutCreateInfo = 32,
    DescriptorPoolCreateInfo = 33,
    DescriptorSetAllocateInfo = 34,
    WriteDescriptorSet = 35,
    FramebufferCreateInfo = 37,
    RenderPassCreateInfo = 38,
    CommandPoolCreateInfo = 39,
    CommandBufferAllocateInfo = 40,
    CommandBufferBeginInfo = 42,
    RenderPassBeginInfo = 43,
    ImageMemoryBarrier = 45,
    MemoryBarrier = 46,
    SwapchainCreateInfoKhr = 1000001000,
    ImageFormatListCreateInfo = 1000147000,
    PresentInfoKhr = 1000001001,
    XlibSurfaceCreateInfoKhr = 1000004000,
    WaylandSurfaceCreateInfoKhr = 1000006000,
    AndroidSurfaceCreateInfoKhr = 1000008000,
    Win32SurfaceCreateInfoKhr = 1000009000,
    DebugUtilsMessengerCallbackDataExt = 1000128003,
    DebugUtilsMessengerCreateInfoExt = 1000128004,
}

public enum VkFormat
{
    Undefined = 0,
    R8Unorm = 9,
    R8G8B8A8Unorm = 37,
    R8G8B8A8Srgb = 43,
    B8G8R8A8Unorm = 44,
    B8G8R8A8Srgb = 50,
    A8B8G8R8UnormPack32 = 51,
    A8B8G8R8SrgbPack32 = 57,
    A2B10G10R10UnormPack32 = 64,
    D32Sfloat = 126,
}

public enum VkImageLayout
{
    Undefined = 0,
    General = 1,
    ColorAttachmentOptimal = 2,
    DepthStencilAttachmentOptimal = 3,
    ShaderReadOnlyOptimal = 5,
    TransferSrcOptimal = 6,
    TransferDstOptimal = 7,
    PresentSrcKhr = 1000001002,
}

public enum VkPhysicalDeviceType
{
    Other = 0,
    IntegratedGpu = 1,
    DiscreteGpu = 2,
    VirtualGpu = 3,
    Cpu = 4,
}

public enum VkDescriptorType
{
    Sampler = 0,
    CombinedImageSampler = 1,
    UniformBuffer = 6,
    StorageBuffer = 7,
}

public enum VkPresentModeKhr
{
    Immediate = 0,
    Mailbox = 1,
    Fifo = 2,
    FifoRelaxed = 3,
}

public enum VkColorSpaceKhr
{
    SrgbNonlinear = 0,
}

[Flags]
public enum VkBufferUsageFlags : uint
{
    TransferSrc = 0x1,
    TransferDst = 0x2,
    UniformBuffer = 0x10,
    StorageBuffer = 0x20,
}

[Flags]
public enum VkImageUsageFlags : uint
{
    TransferSrc = 0x1,
    TransferDst = 0x2,
    Sampled = 0x4,
    ColorAttachment = 0x10,
    DepthStencilAttachment = 0x20,
}

[Flags]
public enum VkMemoryPropertyFlags : uint
{
    DeviceLocal = 0x1,
    HostVisible = 0x2,
    HostCoherent = 0x4,
    HostCached = 0x8,
}

[Flags]
public enum VkShaderStageFlags : uint
{
    Vertex = 0x1,
    Fragment = 0x10,
}

[Flags]
public enum VkPipelineStageFlags : uint
{
    TopOfPipe = 0x1,
    VertexShader = 0x8,
    FragmentShader = 0x80,
    EarlyFragmentTests = 0x100,
    LateFragmentTests = 0x200,
    ColorAttachmentOutput = 0x400,
    Transfer = 0x1000,
    BottomOfPipe = 0x2000,
    Host = 0x4000,
    AllCommands = 0x10000,
}

[Flags]
public enum VkAccessFlags : uint
{
    None = 0,
    ShaderRead = 0x20,
    ColorAttachmentRead = 0x80,
    ColorAttachmentWrite = 0x100,
    DepthStencilAttachmentRead = 0x200,
    DepthStencilAttachmentWrite = 0x400,
    TransferRead = 0x800,
    TransferWrite = 0x1000,
    HostRead = 0x2000,
    HostWrite = 0x4000,
    MemoryRead = 0x8000,
}

[Flags]
public enum VkQueueFlags : uint
{
    Graphics = 0x1,
    Compute = 0x2,
    Transfer = 0x4,
}

[Flags]
public enum VkDebugUtilsMessageSeverityFlagsExt : uint
{
    Verbose = 0x1,
    Info = 0x10,
    Warning = 0x100,
    Error = 0x1000,
}

[Flags]
public enum VkDebugUtilsMessageTypeFlagsExt : uint
{
    General = 0x1,
    Validation = 0x2,
    Performance = 0x4,
}

public static class VkConst
{
    public const uint ApiVersion10 = 1u << 22;
    public const uint ApiVersion11 = (1u << 22) | (1u << 12);
    public const uint ApiVersion12 = (1u << 22) | (2u << 12);
    public const uint SwapchainCreateMutableFormat = 0x4;
    public const uint QueueFamilyIgnored = ~0u;
    public const uint SubpassExternal = ~0u;
    public const ulong WholeSize = ~0ul;
    public const uint ImageAspectColor = 0x1;
    public const uint ImageAspectDepth = 0x2;
    public const uint CompareOpGreater = 4;
    public const uint ImageType2D = 1;
    public const uint ImageViewType2D = 1;
    public const uint ImageTilingOptimal = 0;
    public const uint SharingModeExclusive = 0;
    public const uint SampleCount1 = 1;
    public const uint FilterNearest = 0;
    public const uint FilterLinear = 1;
    public const uint SamplerAddressModeClampToEdge = 2;
    public const uint CommandPoolCreateResetCommandBuffer = 0x2;
    public const uint CommandBufferLevelPrimary = 0;
    public const uint CommandBufferUsageOneTimeSubmit = 0x1;
    public const uint FenceCreateSignaled = 0x1;
    public const uint PipelineBindPointGraphics = 0;
    public const uint AttachmentLoadOpLoad = 0;
    public const uint AttachmentLoadOpClear = 1;
    public const uint AttachmentLoadOpDontCare = 2;
    public const uint AttachmentStoreOpStore = 0;
    public const uint AttachmentStoreOpDontCare = 1;
    public const uint PrimitiveTopologyTriangleStrip = 4;
    public const uint PolygonModeFill = 0;
    public const uint CullModeNone = 0;
    public const uint FrontFaceCounterClockwise = 0;
    public const uint BlendFactorZero = 0;
    public const uint BlendFactorOne = 1;
    public const uint BlendFactorOneMinusSrcAlpha = 7;
    public const uint BlendFactorSrc1Color = 15;
    public const uint BlendFactorOneMinusSrc1Color = 16;
    public const uint BlendOpAdd = 0;
    public const uint ColorComponentRgba = 0xF;
    public const uint ColorComponentRgb = 0x7;
    public const uint DynamicStateViewport = 0;
    public const uint DynamicStateScissor = 1;
    public const uint SubpassContentsInline = 0;
    public const uint CompositeAlphaOpaque = 0x1;
    public const uint CompositeAlphaPreMultiplied = 0x2;
    public const uint CompositeAlphaPostMultiplied = 0x4;
    public const uint CompositeAlphaInherit = 0x8;
    public const uint SurfaceTransformIdentity = 0x1;
}

// ---- Structs ------------------------------------------------------------------------------

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkApplicationInfo
{
    public VkStructureType SType;
    public void* PNext;
    public byte* PApplicationName;
    public uint ApplicationVersion;
    public byte* PEngineName;
    public uint EngineVersion;
    public uint ApiVersion;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkInstanceCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public VkApplicationInfo* PApplicationInfo;
    public uint EnabledLayerCount;
    public byte** PpEnabledLayerNames;
    public uint EnabledExtensionCount;
    public byte** PpEnabledExtensionNames;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkExtensionProperties
{
    public fixed byte ExtensionName[256];
    public uint SpecVersion;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkLayerProperties
{
    public fixed byte LayerName[256];
    public uint SpecVersion;
    public uint ImplementationVersion;
    public fixed byte Description[256];
}

/// <summary>
/// The leading fields of <c>VkPhysicalDeviceProperties</c>, followed by enough space for the
/// rest (limits and sparse properties: 528 bytes on 64-bit targets). Limits are read by offset.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkPhysicalDeviceProperties
{
    public uint ApiVersion;
    public uint DriverVersion;
    public uint VendorId;
    public uint DeviceId;
    public VkPhysicalDeviceType DeviceType;
    public fixed byte DeviceName[256];
    public fixed byte PipelineCacheUuid[16];
    private readonly uint _alignLimits;
    /// <summary>VkPhysicalDeviceLimits (504 bytes) + VkPhysicalDeviceSparseProperties (20 bytes) + tail padding, with slack.</summary>
    public fixed byte LimitsAndSparse[640];

    /// <summary><c>limits.maxImageDimension2D</c>, the second field of the limits.</summary>
    public readonly uint MaxImageDimension2D
    {
        get
        {
            fixed (byte* p = LimitsAndSparse)
            {
                return ((uint*)p)[1];
            }
        }
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct VkExtent2D
{
    public uint Width;
    public uint Height;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkExtent3D
{
    public uint Width;
    public uint Height;
    public uint Depth;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkOffset2D
{
    public int X;
    public int Y;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkOffset3D
{
    public int X;
    public int Y;
    public int Z;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkRect2D
{
    public VkOffset2D Offset;
    public VkExtent2D Extent;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkQueueFamilyProperties
{
    public VkQueueFlags QueueFlags;
    public uint QueueCount;
    public uint TimestampValidBits;
    public VkExtent3D MinImageTransferGranularity;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkMemoryType
{
    public VkMemoryPropertyFlags PropertyFlags;
    public uint HeapIndex;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkMemoryHeap
{
    public ulong Size;
    public uint Flags;
    private readonly uint _pad;
}

[System.Runtime.CompilerServices.InlineArray(32)]
public struct VkMemoryTypeArray
{
    private VkMemoryType _element0;
}

[System.Runtime.CompilerServices.InlineArray(16)]
public struct VkMemoryHeapArray
{
    private VkMemoryHeap _element0;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkPhysicalDeviceMemoryProperties
{
    public uint MemoryTypeCount;
    public VkMemoryTypeArray MemoryTypes;
    public uint MemoryHeapCount;
    public VkMemoryHeapArray MemoryHeaps;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkDeviceQueueCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint QueueFamilyIndex;
    public uint QueueCount;
    public float* PQueuePriorities;
}

/// <summary><c>VkPhysicalDeviceProperties2</c> (Vulkan 1.1).</summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkPhysicalDeviceProperties2
{
    public VkStructureType SType;
    public void* PNext;
    public VkPhysicalDeviceProperties Properties;
}

/// <summary><c>VkPhysicalDeviceDriverProperties</c> (Vulkan 1.2 / VK_KHR_driver_properties).</summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkPhysicalDeviceDriverProperties
{
    public VkStructureType SType;
    public void* PNext;
    public uint DriverId;
    public fixed byte DriverName[256];
    public fixed byte DriverInfo[256];
    public uint ConformanceVersion;
}

/// <summary><c>VkPhysicalDeviceFeatures</c>: 55 VkBool32 fields in declaration order.</summary>
[System.Runtime.CompilerServices.InlineArray(Count)]
public struct VkPhysicalDeviceFeatures
{
    public const int Count = 55;

    /// <summary>Index of <c>dualSrcBlend</c>.</summary>
    public const int DualSrcBlend = 7;

    private uint _element;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkDeviceCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint QueueCreateInfoCount;
    public VkDeviceQueueCreateInfo* PQueueCreateInfos;
    public uint EnabledLayerCount;
    public byte** PpEnabledLayerNames;
    public uint EnabledExtensionCount;
    public byte** PpEnabledExtensionNames;
    public void* PEnabledFeatures;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkCommandPoolCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint QueueFamilyIndex;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkCommandBufferAllocateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public VkCommandPool CommandPool;
    public uint Level;
    public uint CommandBufferCount;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkCommandBufferBeginInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public void* PInheritanceInfo;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkSubmitInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint WaitSemaphoreCount;
    public VkSemaphore* PWaitSemaphores;
    public VkPipelineStageFlags* PWaitDstStageMask;
    public uint CommandBufferCount;
    public VkCommandBuffer* PCommandBuffers;
    public uint SignalSemaphoreCount;
    public VkSemaphore* PSignalSemaphores;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkFenceCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkSemaphoreCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkBufferCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public ulong Size;
    public VkBufferUsageFlags Usage;
    public uint SharingMode;
    public uint QueueFamilyIndexCount;
    public uint* PQueueFamilyIndices;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkMemoryRequirements
{
    public ulong Size;
    public ulong Alignment;
    public uint MemoryTypeBits;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkMemoryAllocateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public ulong AllocationSize;
    public uint MemoryTypeIndex;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkImageCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint ImageType;
    public VkFormat Format;
    public VkExtent3D Extent;
    public uint MipLevels;
    public uint ArrayLayers;
    public uint Samples;
    public uint Tiling;
    public VkImageUsageFlags Usage;
    public uint SharingMode;
    public uint QueueFamilyIndexCount;
    public uint* PQueueFamilyIndices;
    public VkImageLayout InitialLayout;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkComponentMapping
{
    public uint R;
    public uint G;
    public uint B;
    public uint A;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkImageSubresourceRange
{
    public uint AspectMask;
    public uint BaseMipLevel;
    public uint LevelCount;
    public uint BaseArrayLayer;
    public uint LayerCount;

    public static VkImageSubresourceRange Color => new() { AspectMask = VkConst.ImageAspectColor, LevelCount = 1, LayerCount = 1 };

    public static VkImageSubresourceRange Depth => new() { AspectMask = VkConst.ImageAspectDepth, LevelCount = 1, LayerCount = 1 };
}

[StructLayout(LayoutKind.Sequential)]
public struct VkImageSubresourceLayers
{
    public uint AspectMask;
    public uint MipLevel;
    public uint BaseArrayLayer;
    public uint LayerCount;

    public static VkImageSubresourceLayers Color => new() { AspectMask = VkConst.ImageAspectColor, LayerCount = 1 };
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkImageViewCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public VkImage Image;
    public uint ViewType;
    public VkFormat Format;
    public VkComponentMapping Components;
    public VkImageSubresourceRange SubresourceRange;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkSamplerCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint MagFilter;
    public uint MinFilter;
    public uint MipmapMode;
    public uint AddressModeU;
    public uint AddressModeV;
    public uint AddressModeW;
    public float MipLodBias;
    public uint AnisotropyEnable;
    public float MaxAnisotropy;
    public uint CompareEnable;
    public uint CompareOp;
    public float MinLod;
    public float MaxLod;
    public uint BorderColor;
    public uint UnnormalizedCoordinates;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkShaderModuleCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public nuint CodeSize;
    public uint* PCode;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkDescriptorSetLayoutBinding
{
    public uint Binding;
    public VkDescriptorType DescriptorType;
    public uint DescriptorCount;
    public VkShaderStageFlags StageFlags;
    public VkSampler* PImmutableSamplers;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkDescriptorSetLayoutCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint BindingCount;
    public VkDescriptorSetLayoutBinding* PBindings;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkPushConstantRange
{
    public VkShaderStageFlags StageFlags;
    public uint Offset;
    public uint Size;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkPipelineLayoutCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint SetLayoutCount;
    public VkDescriptorSetLayout* PSetLayouts;
    public uint PushConstantRangeCount;
    public VkPushConstantRange* PPushConstantRanges;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkDescriptorPoolSize
{
    public VkDescriptorType Type;
    public uint DescriptorCount;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkDescriptorPoolCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint MaxSets;
    public uint PoolSizeCount;
    public VkDescriptorPoolSize* PPoolSizes;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkDescriptorSetAllocateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public VkDescriptorPool DescriptorPool;
    public uint DescriptorSetCount;
    public VkDescriptorSetLayout* PSetLayouts;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkDescriptorBufferInfo
{
    public VkBuffer Buffer;
    public ulong Offset;
    public ulong Range;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkDescriptorImageInfo
{
    public VkSampler Sampler;
    public VkImageView ImageView;
    public VkImageLayout ImageLayout;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkWriteDescriptorSet
{
    public VkStructureType SType;
    public void* PNext;
    public VkDescriptorSet DstSet;
    public uint DstBinding;
    public uint DstArrayElement;
    public uint DescriptorCount;
    public VkDescriptorType DescriptorType;
    public VkDescriptorImageInfo* PImageInfo;
    public VkDescriptorBufferInfo* PBufferInfo;
    public void* PTexelBufferView;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkAttachmentDescription
{
    public uint Flags;
    public VkFormat Format;
    public uint Samples;
    public uint LoadOp;
    public uint StoreOp;
    public uint StencilLoadOp;
    public uint StencilStoreOp;
    public VkImageLayout InitialLayout;
    public VkImageLayout FinalLayout;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkAttachmentReference
{
    public uint Attachment;
    public VkImageLayout Layout;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkSubpassDescription
{
    public uint Flags;
    public uint PipelineBindPoint;
    public uint InputAttachmentCount;
    public VkAttachmentReference* PInputAttachments;
    public uint ColorAttachmentCount;
    public VkAttachmentReference* PColorAttachments;
    public VkAttachmentReference* PResolveAttachments;
    public VkAttachmentReference* PDepthStencilAttachment;
    public uint PreserveAttachmentCount;
    public uint* PPreserveAttachments;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkSubpassDependency
{
    public uint SrcSubpass;
    public uint DstSubpass;
    public VkPipelineStageFlags SrcStageMask;
    public VkPipelineStageFlags DstStageMask;
    public VkAccessFlags SrcAccessMask;
    public VkAccessFlags DstAccessMask;
    public uint DependencyFlags;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkRenderPassCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint AttachmentCount;
    public VkAttachmentDescription* PAttachments;
    public uint SubpassCount;
    public VkSubpassDescription* PSubpasses;
    public uint DependencyCount;
    public VkSubpassDependency* PDependencies;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkFramebufferCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public VkRenderPass RenderPass;
    public uint AttachmentCount;
    public VkImageView* PAttachments;
    public uint Width;
    public uint Height;
    public uint Layers;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkClearColorValue
{
    public float R;
    public float G;
    public float B;
    public float A;
}

/// <summary>VkClearValue: a color, or a depth (and stencil) in the same 16 bytes.</summary>
[StructLayout(LayoutKind.Explicit, Size = 16)]
public struct VkClearValue
{
    [FieldOffset(0)]
    public VkClearColorValue Color;

    [FieldOffset(0)]
    public float Depth;

    [FieldOffset(4)]
    public uint Stencil;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkStencilOpState
{
    public uint FailOp;
    public uint PassOp;
    public uint DepthFailOp;
    public uint CompareOp;
    public uint CompareMask;
    public uint WriteMask;
    public uint Reference;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkPipelineDepthStencilStateCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint DepthTestEnable;
    public uint DepthWriteEnable;
    public uint DepthCompareOp;
    public uint DepthBoundsTestEnable;
    public uint StencilTestEnable;
    public VkStencilOpState Front;
    public VkStencilOpState Back;
    public float MinDepthBounds;
    public float MaxDepthBounds;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkRenderPassBeginInfo
{
    public VkStructureType SType;
    public void* PNext;
    public VkRenderPass RenderPass;
    public VkFramebuffer Framebuffer;
    public VkRect2D RenderArea;
    public uint ClearValueCount;
    public VkClearValue* PClearValues;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkPipelineShaderStageCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public VkShaderStageFlags Stage;
    public VkShaderModule Module;
    public byte* PName;
    public void* PSpecializationInfo;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkPipelineVertexInputStateCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint VertexBindingDescriptionCount;
    public void* PVertexBindingDescriptions;
    public uint VertexAttributeDescriptionCount;
    public void* PVertexAttributeDescriptions;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkPipelineInputAssemblyStateCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint Topology;
    public uint PrimitiveRestartEnable;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkViewport
{
    public float X;
    public float Y;
    public float Width;
    public float Height;
    public float MinDepth;
    public float MaxDepth;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkPipelineViewportStateCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint ViewportCount;
    public VkViewport* PViewports;
    public uint ScissorCount;
    public VkRect2D* PScissors;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkPipelineRasterizationStateCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint DepthClampEnable;
    public uint RasterizerDiscardEnable;
    public uint PolygonMode;
    public uint CullMode;
    public uint FrontFace;
    public uint DepthBiasEnable;
    public float DepthBiasConstantFactor;
    public float DepthBiasClamp;
    public float DepthBiasSlopeFactor;
    public float LineWidth;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkPipelineMultisampleStateCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint RasterizationSamples;
    public uint SampleShadingEnable;
    public float MinSampleShading;
    public uint* PSampleMask;
    public uint AlphaToCoverageEnable;
    public uint AlphaToOneEnable;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkPipelineColorBlendAttachmentState
{
    public uint BlendEnable;
    public uint SrcColorBlendFactor;
    public uint DstColorBlendFactor;
    public uint ColorBlendOp;
    public uint SrcAlphaBlendFactor;
    public uint DstAlphaBlendFactor;
    public uint AlphaBlendOp;
    public uint ColorWriteMask;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkPipelineColorBlendStateCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint LogicOpEnable;
    public uint LogicOp;
    public uint AttachmentCount;
    public VkPipelineColorBlendAttachmentState* PAttachments;
    public fixed float BlendConstants[4];
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkPipelineDynamicStateCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint DynamicStateCount;
    public uint* PDynamicStates;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkGraphicsPipelineCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public uint StageCount;
    public VkPipelineShaderStageCreateInfo* PStages;
    public VkPipelineVertexInputStateCreateInfo* PVertexInputState;
    public VkPipelineInputAssemblyStateCreateInfo* PInputAssemblyState;
    public void* PTessellationState;
    public VkPipelineViewportStateCreateInfo* PViewportState;
    public VkPipelineRasterizationStateCreateInfo* PRasterizationState;
    public VkPipelineMultisampleStateCreateInfo* PMultisampleState;
    public void* PDepthStencilState;
    public VkPipelineColorBlendStateCreateInfo* PColorBlendState;
    public VkPipelineDynamicStateCreateInfo* PDynamicState;
    public VkPipelineLayout Layout;
    public VkRenderPass RenderPass;
    public uint Subpass;
    public VkPipeline BasePipelineHandle;
    public int BasePipelineIndex;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkImageCopy
{
    public VkImageSubresourceLayers SrcSubresource;
    public VkOffset3D SrcOffset;
    public VkImageSubresourceLayers DstSubresource;
    public VkOffset3D DstOffset;
    public VkExtent3D Extent;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkClearAttachment
{
    public uint AspectMask;
    public uint ColorAttachment;
    public VkClearValue ClearValue;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkClearRect
{
    public VkRect2D Rect;
    public uint BaseArrayLayer;
    public uint LayerCount;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkBufferImageCopy
{
    public ulong BufferOffset;
    public uint BufferRowLength;
    public uint BufferImageHeight;
    public VkImageSubresourceLayers ImageSubresource;
    public VkOffset3D ImageOffset;
    public VkExtent3D ImageExtent;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkMemoryBarrier
{
    public VkStructureType SType;
    public void* PNext;
    public VkAccessFlags SrcAccessMask;
    public VkAccessFlags DstAccessMask;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkImageMemoryBarrier
{
    public VkStructureType SType;
    public void* PNext;
    public VkAccessFlags SrcAccessMask;
    public VkAccessFlags DstAccessMask;
    public VkImageLayout OldLayout;
    public VkImageLayout NewLayout;
    public uint SrcQueueFamilyIndex;
    public uint DstQueueFamilyIndex;
    public VkImage Image;
    public VkImageSubresourceRange SubresourceRange;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkSurfaceCapabilitiesKhr
{
    public uint MinImageCount;
    public uint MaxImageCount;
    public VkExtent2D CurrentExtent;
    public VkExtent2D MinImageExtent;
    public VkExtent2D MaxImageExtent;
    public uint MaxImageArrayLayers;
    public uint SupportedTransforms;
    public uint CurrentTransform;
    public uint SupportedCompositeAlpha;
    public VkImageUsageFlags SupportedUsageFlags;
}

[StructLayout(LayoutKind.Sequential)]
public struct VkSurfaceFormatKhr
{
    public VkFormat Format;
    public VkColorSpaceKhr ColorSpace;
}

/// <summary>VkImageFormatListCreateInfo (VK_KHR_image_format_list): the formats a mutable-format swapchain's views may use.</summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkImageFormatListCreateInfo
{
    public VkStructureType SType;
    public void* PNext;
    public uint ViewFormatCount;
    public VkFormat* PViewFormats;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkSwapchainCreateInfoKhr
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public VkSurfaceKHR Surface;
    public uint MinImageCount;
    public VkFormat ImageFormat;
    public VkColorSpaceKhr ImageColorSpace;
    public VkExtent2D ImageExtent;
    public uint ImageArrayLayers;
    public VkImageUsageFlags ImageUsage;
    public uint ImageSharingMode;
    public uint QueueFamilyIndexCount;
    public uint* PQueueFamilyIndices;
    public uint PreTransform;
    public uint CompositeAlpha;
    public VkPresentModeKhr PresentMode;
    public uint Clipped;
    public VkSwapchainKHR OldSwapchain;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkPresentInfoKhr
{
    public VkStructureType SType;
    public void* PNext;
    public uint WaitSemaphoreCount;
    public VkSemaphore* PWaitSemaphores;
    public uint SwapchainCount;
    public VkSwapchainKHR* PSwapchains;
    public uint* PImageIndices;
    public VkResult* PResults;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkXlibSurfaceCreateInfoKhr
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    /// <summary><c>Display*</c>.</summary>
    public nint Dpy;
    /// <summary>X11 <c>Window</c> (an <c>unsigned long</c> XID).</summary>
    public nuint Window;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkWaylandSurfaceCreateInfoKhr
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    /// <summary><c>struct wl_display*</c>.</summary>
    public nint Display;
    /// <summary><c>struct wl_surface*</c>.</summary>
    public nint Surface;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkAndroidSurfaceCreateInfoKhr
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    /// <summary><c>struct ANativeWindow*</c>.</summary>
    public nint Window;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkDebugUtilsMessengerCreateInfoExt
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public VkDebugUtilsMessageSeverityFlagsExt MessageSeverity;
    public VkDebugUtilsMessageTypeFlagsExt MessageType;
    public delegate* unmanaged<VkDebugUtilsMessageSeverityFlagsExt, VkDebugUtilsMessageTypeFlagsExt, VkDebugUtilsMessengerCallbackDataExt*, void*, uint> PfnUserCallback;
    public void* PUserData;
}

/// <summary>The leading fields of <c>VkDebugUtilsMessengerCallbackDataEXT</c> (we only read the message).</summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct VkDebugUtilsMessengerCallbackDataExt
{
    public VkStructureType SType;
    public void* PNext;
    public uint Flags;
    public byte* PMessageIdName;
    public int MessageIdNumber;
    public byte* PMessage;
}
