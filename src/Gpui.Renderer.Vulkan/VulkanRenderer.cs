using Gpui.Renderer.Software;
using Gpui.Renderer.Vulkan.Interop;

namespace Gpui.Renderer.Vulkan;

/// <summary>
/// Renders <see cref="Scene"/>s offscreen with Vulkan and reads the pixels back into a
/// <see cref="Framebuffer"/> (premultiplied BGRA, the software renderer's format). Used for
/// tests, screenshots and comparing against <see cref="SoftwareRenderer"/>.
/// </summary>
public sealed unsafe class VulkanRenderer : IDisposable
{
    private const VkFormat TargetFormat = VkFormat.B8G8R8A8Unorm;

    private readonly bool _ownsDevice;
    private readonly SceneRenderer _scene;
    private GpuImage? _target;
    // The opaque pass's depth buffer (ScenePipelines.DepthFormat), the target's size.
    private GpuImage? _depth;
    private VkFramebuffer _framebuffer;
    private MappedBuffer? _readback;
    private bool _disposed;

    public VulkanRenderer(VulkanDevice device, bool ownsDevice = false)
    {
        Device = device;
        _ownsDevice = ownsDevice;
        Atlas = new VulkanAtlas(device);
        try
        {
            _scene = new SceneRenderer(device, Atlas, TargetFormat, VkImageLayout.TransferSrcOptimal);
        }
        catch
        {
            Atlas.Dispose();
            throw;
        }
    }

    /// <summary>Creates a renderer on a new device; false (with a reason) when Vulkan is unavailable.</summary>
    public static bool TryCreate(out VulkanRenderer? renderer, out string? error, VulkanDeviceOptions? options = null)
    {
        renderer = null;
        if (!VulkanDevice.TryCreate(options ?? new VulkanDeviceOptions(), out VulkanDevice? device, out error))
        {
            return false;
        }
        try
        {
            renderer = new VulkanRenderer(device!, ownsDevice: true);
            return true;
        }
        catch (VulkanException e)
        {
            device!.Dispose();
            error = e.Message;
            return false;
        }
    }

    public VulkanDevice Device { get; }

    public VulkanAtlas Atlas { get; }

    /// <summary>Background the target is cleared to (premultiplied 0xAARRGGBB), as <see cref="SoftwareRenderer.ClearColor"/>.</summary>
    public uint ClearColor { get; set; } = 0xFFFFFFFF;

    /// <summary>Whether subpixel sprites draw as subpixel text: the device has dual-source blending (Rust's <c>supports_dual_source_blending</c>).</summary>
    public bool SupportsSubpixelRendering => Device.SupportsDualSourceBlending;

    /// <summary>Whether the panel's subpixels are blue-green-red (Rust's <c>set_subpixel_layout</c>).</summary>
    public bool SubpixelLayoutIsBgr { get; set; }

    /// <summary>How many opaque rectangles the last frame drew in its opaque pass (see <see cref="ScenePipelines"/>).</summary>
    public int OpaqueQuadsDrawn => _scene.OpaqueQuadsDrawn;

    /// <summary>Renders <paramref name="scene"/> at <paramref name="target"/>'s size and reads the result into it.</summary>
    public void Draw(Scene scene, Framebuffer target)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        uint width = (uint)target.Width;
        uint height = (uint)target.Height;
        FrameResources frame = _scene.BeginFrame();
        EnsureTarget(width, height);
        _scene.SubpixelLayoutIsBgr = SubpixelLayoutIsBgr;
        _scene.Record(frame, scene, _framebuffer, width, height, ClearColor, _target!.Image);

        VkDeviceApi api = Device.Api;
        VkCommandBuffer cmd = frame.CommandBuffer;
        var region = new VkBufferImageCopy
        {
            BufferRowLength = width,
            BufferImageHeight = height,
            ImageSubresource = VkImageSubresourceLayers.Color,
            ImageExtent = new VkExtent3D { Width = width, Height = height, Depth = 1 },
        };
        // SAFETY: the render pass left the image in TRANSFER_SRC; the readback buffer holds width*height*4 bytes.
        api.CmdCopyImageToBuffer(cmd, _target!.Image, VkImageLayout.TransferSrcOptimal, _readback!.Buffer, 1, &region);
        var toHost = new VkMemoryBarrier { SType = VkStructureType.MemoryBarrier, SrcAccessMask = VkAccessFlags.TransferWrite, DstAccessMask = VkAccessFlags.HostRead };
        api.CmdPipelineBarrier(cmd, VkPipelineStageFlags.Transfer, VkPipelineStageFlags.Host, 0, 1, &toHost, 0, null, 0, null);
        _scene.Submit(frame, default, VkPipelineStageFlags.ColorAttachmentOutput, default);
        frame.Wait();

        // SAFETY: the copy finished (fence waited) and the mapping is host-coherent.
        new ReadOnlySpan<uint>(_readback.Mapped, (int)(width * height)).CopyTo(target.Pixels);
    }

    private void EnsureTarget(uint width, uint height)
    {
        if (_target is { } t && t.Width == width && t.Height == height)
        {
            return;
        }
        // The old target may still be referenced by the other frame's (finished or pending) work.
        _scene.WaitIdle();
        DestroyTarget();
        VkDeviceApi api = Device.Api;
        _target = new GpuImage(Device, width, height, TargetFormat, VkImageUsageFlags.ColorAttachment | VkImageUsageFlags.TransferSrc);
        _depth = new GpuImage(Device, width, height, ScenePipelines.DepthFormat, VkImageUsageFlags.DepthStencilAttachment);
        VkImageView* views = stackalloc VkImageView[2] { _target.View, _depth.View };
        var info = new VkFramebufferCreateInfo
        {
            SType = VkStructureType.FramebufferCreateInfo,
            RenderPass = _scene.Pipelines.RenderPass,
            AttachmentCount = 2,
            PAttachments = views,
            Width = width,
            Height = height,
            Layers = 1,
        };
        VkFramebuffer framebuffer;
        // SAFETY: stack locals for the call.
        api.CreateFramebuffer(Device.Device, &info, null, &framebuffer).Check("vkCreateFramebuffer");
        _framebuffer = framebuffer;
        _readback = new MappedBuffer(Device, (ulong)width * height * 4, VkBufferUsageFlags.TransferDst, VkMemoryPropertyFlags.HostCached);
    }

    private void DestroyTarget()
    {
        if (!_framebuffer.IsNull)
        {
            // SAFETY: callers wait for the GPU first.
            Device.Api.DestroyFramebuffer(Device.Device, _framebuffer, null);
            _framebuffer = default;
        }
        _target?.Dispose();
        _target = null;
        _depth?.Dispose();
        _depth = null;
        _readback?.Dispose();
        _readback = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Device.WaitIdle();
        DestroyTarget();
        _scene.Dispose();
        Atlas.Dispose();
        if (_ownsDevice)
        {
            Device.Dispose();
        }
    }
}
