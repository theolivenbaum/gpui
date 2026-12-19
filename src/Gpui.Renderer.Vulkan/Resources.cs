using Gpui.Renderer.Vulkan.Interop;

namespace Gpui.Renderer.Vulkan;

/// <summary>A buffer in host-visible, host-coherent memory, persistently mapped.</summary>
internal sealed unsafe class MappedBuffer : IDisposable
{
    private readonly VulkanDevice _device;

    public MappedBuffer(VulkanDevice device, ulong size, VkBufferUsageFlags usage, VkMemoryPropertyFlags preferred = VkMemoryPropertyFlags.DeviceLocal)
    {
        _device = device;
        Size = Math.Max(size, 16);
        Usage = usage;
        VkDeviceApi api = device.Api;
        var info = new VkBufferCreateInfo
        {
            SType = VkStructureType.BufferCreateInfo,
            Size = Size,
            Usage = usage,
            SharingMode = VkConst.SharingModeExclusive,
        };
        VkBuffer buffer;
        // SAFETY: info and buffer are stack locals for the call.
        api.CreateBuffer(device.Device, &info, null, &buffer).Check("vkCreateBuffer");
        Buffer = buffer;
        VkMemoryRequirements requirements;
        api.GetBufferMemoryRequirements(device.Device, buffer, &requirements);
        var alloc = new VkMemoryAllocateInfo
        {
            SType = VkStructureType.MemoryAllocateInfo,
            AllocationSize = requirements.Size,
            MemoryTypeIndex = device.FindMemoryType(requirements.MemoryTypeBits, VkMemoryPropertyFlags.HostVisible | VkMemoryPropertyFlags.HostCoherent, preferred),
        };
        VkDeviceMemory memory;
        api.AllocateMemory(device.Device, &alloc, null, &memory).Check("vkAllocateMemory");
        Memory = memory;
        api.BindBufferMemory(device.Device, buffer, memory, 0).Check("vkBindBufferMemory");
        void* mapped;
        api.MapMemory(device.Device, memory, 0, VkConst.WholeSize, 0, &mapped).Check("vkMapMemory");
        Mapped = (byte*)mapped;
    }

    public VkBuffer Buffer { get; }

    public VkDeviceMemory Memory { get; }

    public ulong Size { get; }

    public VkBufferUsageFlags Usage { get; }

    /// <summary>The mapping, valid until <see cref="Dispose"/>. Host-coherent: no flushes needed.</summary>
    public byte* Mapped { get; private set; }

    public Span<T> AsSpan<T>(int count) where T : unmanaged
    {
        if ((ulong)count * (ulong)sizeof(T) > Size)
        {
            throw new ArgumentOutOfRangeException(nameof(count));
        }
        // SAFETY: the mapping is at least Size bytes and stays mapped while this object lives.
        return new Span<T>(Mapped, count);
    }

    public void Dispose()
    {
        if (Mapped == null)
        {
            return;
        }
        Mapped = null;
        VkDeviceApi api = _device.Api;
        // SAFETY: callers only dispose buffers no pending command buffer uses.
        api.UnmapMemory(_device.Device, Memory);
        api.DestroyBuffer(_device.Device, Buffer, null);
        api.FreeMemory(_device.Device, Memory, null);
    }
}

/// <summary>
/// A growable per-frame buffer: reallocated (doubling) only when a frame needs more room, so the
/// steady state allocates nothing.
/// </summary>
internal sealed class GrowableBuffer(VulkanDevice device, VkBufferUsageFlags usage, ulong initialSize) : IDisposable
{
    public MappedBuffer Current { get; private set; } = new(device, initialSize, usage);

    /// <summary>Ensures capacity; returns true when the buffer was replaced (descriptors must be rewritten).</summary>
    public bool Ensure(ulong bytes)
    {
        if (bytes <= Current.Size)
        {
            return false;
        }
        ulong size = Current.Size;
        while (size < bytes)
        {
            size *= 2;
        }
        Current.Dispose();
        Current = new MappedBuffer(device, size, usage);
        return true;
    }

    public void Dispose() => Current.Dispose();
}

/// <summary>A 2D image with its own memory and a color view.</summary>
internal sealed unsafe class GpuImage : IDisposable
{
    private readonly VulkanDevice _device;
    private bool _disposed;

    public GpuImage(VulkanDevice device, uint width, uint height, VkFormat format, VkImageUsageFlags usage)
    {
        _device = device;
        Width = width;
        Height = height;
        Format = format;
        VkDeviceApi api = device.Api;
        var info = new VkImageCreateInfo
        {
            SType = VkStructureType.ImageCreateInfo,
            ImageType = VkConst.ImageType2D,
            Format = format,
            Extent = new VkExtent3D { Width = width, Height = height, Depth = 1 },
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = VkConst.SampleCount1,
            Tiling = VkConst.ImageTilingOptimal,
            Usage = usage,
            SharingMode = VkConst.SharingModeExclusive,
            InitialLayout = VkImageLayout.Undefined,
        };
        VkImage image;
        // SAFETY: stack locals for each call; handles are destroyed in Dispose.
        api.CreateImage(device.Device, &info, null, &image).Check("vkCreateImage");
        Image = image;
        VkMemoryRequirements requirements;
        api.GetImageMemoryRequirements(device.Device, image, &requirements);
        var alloc = new VkMemoryAllocateInfo
        {
            SType = VkStructureType.MemoryAllocateInfo,
            AllocationSize = requirements.Size,
            MemoryTypeIndex = device.FindMemoryType(requirements.MemoryTypeBits, VkMemoryPropertyFlags.DeviceLocal),
        };
        VkDeviceMemory memory;
        api.AllocateMemory(device.Device, &alloc, null, &memory).Check("vkAllocateMemory");
        Memory = memory;
        api.BindImageMemory(device.Device, image, memory, 0).Check("vkBindImageMemory");
        View = CreateView(device, image, format, (usage & VkImageUsageFlags.DepthStencilAttachment) != 0 ? VkImageSubresourceRange.Depth : VkImageSubresourceRange.Color);
    }

    public VkImage Image { get; }

    public VkDeviceMemory Memory { get; }

    public VkImageView View { get; }

    public uint Width { get; }

    public uint Height { get; }

    public VkFormat Format { get; }

    /// <summary>The layout the last recorded command left the image in.</summary>
    public VkImageLayout Layout { get; set; } = VkImageLayout.Undefined;

    internal static VkImageView CreateView(VulkanDevice device, VkImage image, VkFormat format) =>
        CreateView(device, image, format, VkImageSubresourceRange.Color);

    internal static VkImageView CreateView(VulkanDevice device, VkImage image, VkFormat format, VkImageSubresourceRange range)
    {
        var info = new VkImageViewCreateInfo
        {
            SType = VkStructureType.ImageViewCreateInfo,
            Image = image,
            ViewType = VkConst.ImageViewType2D,
            Format = format,
            SubresourceRange = range,
        };
        VkImageView view;
        // SAFETY: stack locals for the call.
        device.Api.CreateImageView(device.Device, &info, null, &view).Check("vkCreateImageView");
        return view;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        VkDeviceApi api = _device.Api;
        // SAFETY: callers dispose images only once no pending command buffer uses them.
        api.DestroyImageView(_device.Device, View, null);
        api.DestroyImage(_device.Device, Image, null);
        api.FreeMemory(_device.Device, Memory, null);
    }
}

internal static unsafe class Barriers
{
    public static void Image(VulkanDevice device, VkCommandBuffer cmd, VkImage image, VkImageLayout from, VkImageLayout to,
        VkAccessFlags srcAccess, VkAccessFlags dstAccess, VkPipelineStageFlags srcStage, VkPipelineStageFlags dstStage)
    {
        var barrier = new VkImageMemoryBarrier
        {
            SType = VkStructureType.ImageMemoryBarrier,
            SrcAccessMask = srcAccess,
            DstAccessMask = dstAccess,
            OldLayout = from,
            NewLayout = to,
            SrcQueueFamilyIndex = VkConst.QueueFamilyIgnored,
            DstQueueFamilyIndex = VkConst.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = VkImageSubresourceRange.Color,
        };
        // SAFETY: barrier is a stack local; cmd is recording.
        device.Api.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
    }
}
