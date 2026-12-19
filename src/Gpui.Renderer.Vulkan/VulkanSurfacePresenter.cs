using Gpui.Renderer.Vulkan.Interop;

namespace Gpui.Renderer.Vulkan;

/// <summary>What a <see cref="VulkanSurfacePresenter.Draw"/> call did.</summary>
public enum PresentOutcome
{
    /// <summary>The frame was rendered and queued for presentation.</summary>
    Presented,

    /// <summary>The surface has no area (e.g. a minimized window) or the swapchain could not be rebuilt yet; nothing was drawn.</summary>
    Skipped,
}

/// <summary>
/// The format of a swapchain's images, and the format GPUI draws into them with (a port of
/// <c>SurfaceFormats</c> in gpui_renderer_wgpu). The shaders write sRGB-encoded colors and
/// blend in that space, so they draw through a non-sRGB view, which stores them unchanged; an
/// sRGB view would encode them a second time and every color would be too light.
/// </summary>
public readonly record struct SurfaceFormats(VkSurfaceFormatKhr Texture, VkFormat View)
{
    /// <summary>True when views differ from the images' format (needs a mutable-format swapchain).</summary>
    public bool NeedsMutableFormat => Texture.Format != View;

    /// <summary>True when colors will be encoded twice (an sRGB-only surface without mutable formats).</summary>
    public bool EncodesTwice => IsSrgb(View);

    /// <summary>
    /// Picks the formats for a surface offering <paramref name="available"/>: 8-bit non-sRGB
    /// formats first, then any non-sRGB format; for an sRGB-only surface, its non-sRGB counterpart
    /// as the view when <paramref name="mutableFormatSupported"/>. Null when nothing is offered.
    /// </summary>
    public static SurfaceFormats? Choose(ReadOnlySpan<VkSurfaceFormatKhr> available, bool mutableFormatSupported)
    {
        if (available.Length == 1 && available[0].Format == VkFormat.Undefined)
        {
            // The surface takes any format.
            return new SurfaceFormats(new VkSurfaceFormatKhr { Format = VkFormat.B8G8R8A8Unorm, ColorSpace = VkColorSpaceKhr.SrgbNonlinear }, VkFormat.B8G8R8A8Unorm);
        }
        foreach (VkFormat wanted in (ReadOnlySpan<VkFormat>)[VkFormat.B8G8R8A8Unorm, VkFormat.R8G8B8A8Unorm])
        {
            foreach (VkSurfaceFormatKhr format in available)
            {
                if (format.Format == wanted)
                {
                    return new SurfaceFormats(format, format.Format);
                }
            }
        }
        foreach (VkSurfaceFormatKhr format in available)
        {
            if (!IsSrgb(format.Format))
            {
                return new SurfaceFormats(format, format.Format);
            }
        }
        if (available.IsEmpty)
        {
            return null;
        }
        VkSurfaceFormatKhr texture = available[0];
        return new SurfaceFormats(texture, mutableFormatSupported ? WithoutSrgb(texture.Format) : texture.Format);
    }

    public static bool IsSrgb(VkFormat format) =>
        format is VkFormat.B8G8R8A8Srgb or VkFormat.R8G8B8A8Srgb or VkFormat.A8B8G8R8SrgbPack32;

    /// <summary>The UNORM format with the same layout as an sRGB format; other formats unchanged.</summary>
    public static VkFormat WithoutSrgb(VkFormat format) => format switch
    {
        VkFormat.B8G8R8A8Srgb => VkFormat.B8G8R8A8Unorm,
        VkFormat.R8G8B8A8Srgb => VkFormat.R8G8B8A8Unorm,
        VkFormat.A8B8G8R8SrgbPack32 => VkFormat.A8B8G8R8UnormPack32,
        _ => format,
    };
}

/// <summary>
/// Presents <see cref="Scene"/>s to a window surface (<c>VK_KHR_xlib_surface</c>,
/// <c>VK_KHR_wayland_surface</c>) through a FIFO swapchain, recreating it when the window size
/// changes or the surface reports it out of date.
/// </summary>
public sealed unsafe class VulkanSurfacePresenter : IDisposable
{
    private readonly VulkanDevice _device;
    private readonly VkSurfaceKHR _surface;
    private SceneRenderer? _scene;
    private VkSwapchainKHR _swapchain;
    private VkExtent2D _extent;
    private VkFormat _format;
    private VkImage[] _images = [];
    private VkImageView[] _views = [];
    private VkFramebuffer[] _framebuffers = [];
    private VkSemaphore[] _renderFinished = [];
    private bool _stale = true;
    private bool _disposed;

    private VulkanSurfacePresenter(VulkanDevice device, VkSurfaceKHR surface)
    {
        _device = device;
        _surface = surface;
        try
        {
            uint supported = 0;
            // SAFETY: surface and physical device are live; supported is a stack out-parameter.
            device.InstanceApi.GetPhysicalDeviceSurfaceSupportKhr(device.PhysicalDevice, device.QueueFamily, surface, &supported).Check("vkGetPhysicalDeviceSurfaceSupportKHR");
            if (supported == 0)
            {
                throw new VulkanException(VkResult.ErrorFeatureNotPresent, "the graphics queue cannot present to this surface");
            }
            Atlas = new VulkanAtlas(device);
        }
        catch
        {
            device.InstanceApi.DestroySurfaceKhr(device.Instance, surface, null);
            throw;
        }
    }

    /// <summary>Creates a presenter for an Xlib window (<c>Display*</c>, <c>Window</c>).</summary>
    public static VulkanSurfacePresenter CreateXlib(VulkanDevice device, nint display, nuint window)
    {
        if (device.InstanceApi.CreateXlibSurfaceKhr == null || !device.SupportsSwapchain)
        {
            throw new VulkanException(VkResult.ErrorExtensionNotPresent, "VK_KHR_xlib_surface/VK_KHR_swapchain");
        }
        var info = new VkXlibSurfaceCreateInfoKhr { SType = VkStructureType.XlibSurfaceCreateInfoKhr, Dpy = display, Window = window };
        VkSurfaceKHR surface;
        // SAFETY: the display connection and window must outlive the presenter (the window owns it).
        device.InstanceApi.CreateXlibSurfaceKhr(device.Instance, &info, null, &surface).Check("vkCreateXlibSurfaceKHR");
        return new VulkanSurfacePresenter(device, surface);
    }

    /// <summary>Creates a presenter for a Wayland surface (<c>wl_display*</c>, <c>wl_surface*</c>).</summary>
    public static VulkanSurfacePresenter CreateWayland(VulkanDevice device, nint display, nint surface)
    {
        if (device.InstanceApi.CreateWaylandSurfaceKhr == null || !device.SupportsSwapchain)
        {
            throw new VulkanException(VkResult.ErrorExtensionNotPresent, "VK_KHR_wayland_surface/VK_KHR_swapchain");
        }
        var info = new VkWaylandSurfaceCreateInfoKhr { SType = VkStructureType.WaylandSurfaceCreateInfoKhr, Display = display, Surface = surface };
        VkSurfaceKHR handle;
        // SAFETY: as for CreateXlib; the wl_surface must outlive the presenter.
        device.InstanceApi.CreateWaylandSurfaceKhr(device.Instance, &info, null, &handle).Check("vkCreateWaylandSurfaceKHR");
        return new VulkanSurfacePresenter(device, handle);
    }

    public VulkanAtlas Atlas { get; } = null!;

    /// <summary>Background the surface is cleared to (premultiplied 0xAARRGGBB).</summary>
    public uint ClearColor { get; set; } = 0xFFFFFFFF;

    /// <summary>The swapchain's current size in pixels (zero before the first frame).</summary>
    public (uint Width, uint Height) Extent => (_extent.Width, _extent.Height);

    /// <summary>The swapchain image format.</summary>
    public VkFormat Format => _format;

    /// <summary>The format the scene is drawn with (a UNORM view of an sRGB-only swapchain).</summary>
    public VkFormat ViewFormat { get; private set; }

    /// <summary>Tests: hides surface formats, e.g. to simulate a surface that offers only sRGB formats.</summary>
    internal Func<VkSurfaceFormatKhr, bool>? SurfaceFormatFilter { get; set; }

    /// <summary>Number of times the swapchain was (re)created; for tests and diagnostics.</summary>
    public int SwapchainGeneration { get; private set; }

    /// <summary>
    /// Renders <paramref name="scene"/> for a window of <paramref name="width"/>×<paramref name="height"/>
    /// device pixels and presents it. Throws <see cref="VulkanDeviceLostException"/> if the device is lost.
    /// </summary>
    public PresentOutcome Draw(Scene scene, uint width, uint height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_stale || _extent.Width != width || _extent.Height != height || _scene is null)
        {
            if (!Recreate(width, height))
            {
                return PresentOutcome.Skipped;
            }
        }
        FrameResources frame = _scene!.BeginFrame();
        uint index;
        VkResult acquired = _device.Api.AcquireNextImageKhr(_device.Device, _swapchain, ulong.MaxValue, frame.ImageAcquired, default, &index);
        if (acquired == VkResult.ErrorOutOfDateKhr)
        {
            _stale = true;
            if (!Recreate(width, height))
            {
                return PresentOutcome.Skipped;
            }
            // Recreating may have replaced the scene renderer (format change); take a fresh frame.
            // Its semaphore is unsignaled: a failed acquire signals nothing.
            frame = _scene!.BeginFrame();
            acquired = _device.Api.AcquireNextImageKhr(_device.Device, _swapchain, ulong.MaxValue, frame.ImageAcquired, default, &index);
        }
        if (acquired == VkResult.ErrorOutOfDateKhr)
        {
            _stale = true;
            return PresentOutcome.Skipped;
        }
        acquired.Check("vkAcquireNextImageKHR");
        if (acquired == VkResult.SuboptimalKhr)
        {
            _stale = true;
        }

        _scene.Record(frame, scene, _framebuffers[index], _extent.Width, _extent.Height, ClearColor);
        VkSemaphore finished = _renderFinished[index];
        _scene.Submit(frame, frame.ImageAcquired, VkPipelineStageFlags.ColorAttachmentOutput, finished);

        VkSwapchainKHR swapchain = _swapchain;
        var present = new VkPresentInfoKhr
        {
            SType = VkStructureType.PresentInfoKhr,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &finished,
            SwapchainCount = 1,
            PSwapchains = &swapchain,
            PImageIndices = &index,
        };
        VkResult presented = _device.Present(present);
        if (presented is VkResult.ErrorOutOfDateKhr or VkResult.SuboptimalKhr)
        {
            _stale = true;
        }
        else
        {
            presented.Check("vkQueuePresentKHR");
        }
        return PresentOutcome.Presented;
    }

    private bool Recreate(uint width, uint height)
    {
        VkInstanceApi vki = _device.InstanceApi;
        VkSurfaceCapabilitiesKhr caps;
        // SAFETY: stack out-parameters; the surface is live.
        vki.GetPhysicalDeviceSurfaceCapabilitiesKhr(_device.PhysicalDevice, _surface, &caps).Check("vkGetPhysicalDeviceSurfaceCapabilitiesKHR");
        VkExtent2D extent = caps.CurrentExtent.Width != uint.MaxValue
            ? caps.CurrentExtent
            : new VkExtent2D
            {
                Width = Math.Clamp(width, caps.MinImageExtent.Width, caps.MaxImageExtent.Width),
                Height = Math.Clamp(height, caps.MinImageExtent.Height, caps.MaxImageExtent.Height),
            };
        if (extent.Width == 0 || extent.Height == 0)
        {
            return false;
        }
        if (!_stale && _scene is not null && _extent.Width == extent.Width && _extent.Height == extent.Height)
        {
            // The window reports a size the surface doesn't have yet; keep the current swapchain.
            return true;
        }

        SurfaceFormats formats = ChooseFormats();
        VkSurfaceFormatKhr surfaceFormat = formats.Texture;
        _device.WaitIdle();
        DestroySwapchainResources();
        if (_scene is not null && _scene.Pipelines.Format != formats.View)
        {
            _scene.Dispose();
            _scene = null;
        }
        _scene ??= new SceneRenderer(_device, Atlas, formats.View, VkImageLayout.PresentSrcKhr);

        uint imageCount = caps.MinImageCount + 1;
        if (caps.MaxImageCount > 0)
        {
            imageCount = Math.Min(imageCount, caps.MaxImageCount);
        }
        uint compositeAlpha = (caps.SupportedCompositeAlpha & VkConst.CompositeAlphaOpaque) != 0 ? VkConst.CompositeAlphaOpaque
            : (caps.SupportedCompositeAlpha & VkConst.CompositeAlphaInherit) != 0 ? VkConst.CompositeAlphaInherit
            : (caps.SupportedCompositeAlpha & VkConst.CompositeAlphaPreMultiplied) != 0 ? VkConst.CompositeAlphaPreMultiplied
            : VkConst.CompositeAlphaPostMultiplied;
        VkSwapchainKHR old = _swapchain;
        var info = new VkSwapchainCreateInfoKhr
        {
            SType = VkStructureType.SwapchainCreateInfoKhr,
            Surface = _surface,
            MinImageCount = imageCount,
            ImageFormat = surfaceFormat.Format,
            ImageColorSpace = surfaceFormat.ColorSpace,
            ImageExtent = extent,
            ImageArrayLayers = 1,
            ImageUsage = VkImageUsageFlags.ColorAttachment,
            ImageSharingMode = VkConst.SharingModeExclusive,
            PreTransform = (caps.SupportedTransforms & VkConst.SurfaceTransformIdentity) != 0 ? VkConst.SurfaceTransformIdentity : caps.CurrentTransform,
            CompositeAlpha = compositeAlpha,
            PresentMode = VkPresentModeKhr.Fifo,
            Clipped = 1,
            OldSwapchain = old,
        };
        // An sRGB-only surface is drawn through UNORM views of its images (VK_KHR_swapchain_mutable_format).
        VkFormat* viewFormats = stackalloc VkFormat[2] { formats.Texture.Format, formats.View };
        var formatList = new VkImageFormatListCreateInfo { SType = VkStructureType.ImageFormatListCreateInfo, ViewFormatCount = 2, PViewFormats = viewFormats };
        if (formats.NeedsMutableFormat)
        {
            info.Flags = VkConst.SwapchainCreateMutableFormat;
            info.PNext = &formatList;
        }
        VkSwapchainKHR swapchain;
        VkDeviceApi api = _device.Api;
        api.CreateSwapchainKhr(_device.Device, &info, null, &swapchain).Check("vkCreateSwapchainKHR");
        if (!old.IsNull)
        {
            // SAFETY: the device is idle, so no acquired image of the old swapchain is in use.
            api.DestroySwapchainKhr(_device.Device, old, null);
        }
        _swapchain = swapchain;
        _extent = extent;
        _format = surfaceFormat.Format;
        ViewFormat = formats.View;

        uint count = 0;
        api.GetSwapchainImagesKhr(_device.Device, swapchain, &count, null).Check("vkGetSwapchainImagesKHR");
        _images = new VkImage[count];
        fixed (VkImage* images = _images)
        {
            api.GetSwapchainImagesKhr(_device.Device, swapchain, &count, images).Check("vkGetSwapchainImagesKHR");
        }
        _views = new VkImageView[count];
        _framebuffers = new VkFramebuffer[count];
        _renderFinished = new VkSemaphore[count];
        for (int i = 0; i < count; i++)
        {
            _views[i] = GpuImage.CreateView(_device, _images[i], formats.View);
            VkImageView view = _views[i];
            var fbInfo = new VkFramebufferCreateInfo
            {
                SType = VkStructureType.FramebufferCreateInfo,
                RenderPass = _scene.Pipelines.RenderPass,
                AttachmentCount = 1,
                PAttachments = &view,
                Width = extent.Width,
                Height = extent.Height,
                Layers = 1,
            };
            VkFramebuffer fb;
            api.CreateFramebuffer(_device.Device, &fbInfo, null, &fb).Check("vkCreateFramebuffer");
            _framebuffers[i] = fb;
            var semaphoreInfo = new VkSemaphoreCreateInfo { SType = VkStructureType.SemaphoreCreateInfo };
            VkSemaphore semaphore;
            api.CreateSemaphore(_device.Device, &semaphoreInfo, null, &semaphore).Check("vkCreateSemaphore");
            _renderFinished[i] = semaphore;
        }
        _stale = false;
        SwapchainGeneration++;
        return true;
    }

    private SurfaceFormats ChooseFormats()
    {
        VkInstanceApi vki = _device.InstanceApi;
        uint count = 0;
        // SAFETY: count query, then fill an array of that size.
        vki.GetPhysicalDeviceSurfaceFormatsKhr(_device.PhysicalDevice, _surface, &count, null).Check("vkGetPhysicalDeviceSurfaceFormatsKHR");
        var formats = new VkSurfaceFormatKhr[Math.Max(count, 1)];
        fixed (VkSurfaceFormatKhr* p = formats)
        {
            vki.GetPhysicalDeviceSurfaceFormatsKhr(_device.PhysicalDevice, _surface, &count, p).Check("vkGetPhysicalDeviceSurfaceFormatsKHR");
        }
        Span<VkSurfaceFormatKhr> available = formats.AsSpan(0, (int)count);
        if (SurfaceFormatFilter is { } filter)
        {
            available = formats.Where(f => filter(f)).ToArray();
        }
        SurfaceFormats chosen = SurfaceFormats.Choose(available, _device.SupportsMutableSwapchainFormat)
            ?? throw new VulkanException(VkResult.ErrorFormatNotSupported, "the surface reports no formats");
        if (chosen.EncodesTwice)
        {
            _device.ValidationMessages.Enqueue($"surface offers only sRGB formats and VK_KHR_swapchain_mutable_format is unavailable: colors will be too light ({chosen.View})");
        }
        return chosen;
    }

    private void DestroySwapchainResources()
    {
        VkDeviceApi api = _device.Api;
        // SAFETY: callers wait for the device to go idle first.
        foreach (VkFramebuffer fb in _framebuffers)
        {
            api.DestroyFramebuffer(_device.Device, fb, null);
        }
        foreach (VkImageView view in _views)
        {
            api.DestroyImageView(_device.Device, view, null);
        }
        foreach (VkSemaphore semaphore in _renderFinished)
        {
            api.DestroySemaphore(_device.Device, semaphore, null);
        }
        _framebuffers = [];
        _views = [];
        _renderFinished = [];
        _images = [];
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _device.WaitIdle();
        DestroySwapchainResources();
        if (!_swapchain.IsNull)
        {
            // SAFETY: device idle; the swapchain is destroyed before its surface.
            _device.Api.DestroySwapchainKhr(_device.Device, _swapchain, null);
        }
        _scene?.Dispose();
        Atlas.Dispose();
        _device.InstanceApi.DestroySurfaceKhr(_device.Instance, _surface, null);
    }
}
