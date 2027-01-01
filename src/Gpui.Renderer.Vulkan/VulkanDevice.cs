using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Gpui.Renderer.Vulkan.Interop;

namespace Gpui.Renderer.Vulkan;

/// <summary>Options for creating a <see cref="VulkanDevice"/>.</summary>
public sealed record VulkanDeviceOptions
{
    /// <summary>Enables <c>VK_LAYER_KHRONOS_validation</c> when installed; messages land in <see cref="VulkanDevice.ValidationMessages"/>.</summary>
    public bool Validation { get; init; } = Environment.GetEnvironmentVariable("GPUI_VULKAN_VALIDATION") is "1" or "true";

    /// <summary>Prefer the first device whose name contains this text (<c>GPUI_VULKAN_DEVICE</c>).</summary>
    public string? PreferredDeviceName { get; init; } = Environment.GetEnvironmentVariable("GPUI_VULKAN_DEVICE");

    /// <summary>Leaves <c>dualSrcBlend</c> off even where the device has it (tests: grayscale text on a GPU).</summary>
    public bool DisableDualSourceBlending { get; init; }
}

/// <summary>
/// A Vulkan instance, the chosen physical device (discrete GPUs first; software rasterizers such
/// as lavapipe are accepted) and a logical device with one graphics queue.
/// </summary>
public sealed unsafe class VulkanDevice : IDisposable
{
    private static readonly Lock SharedLock = new();
    private static VulkanDevice? _shared;
    private static string? _sharedError;

    private readonly Lock _queueLock = new();
    private readonly VkPhysicalDeviceMemoryProperties _memory;
    private VkDebugUtilsMessengerEXT _messenger;
    private GCHandle _self;
    private bool _disposed;
    private bool _wasShared;

    internal VkInstanceApi InstanceApi { get; }

    internal VkDeviceApi Api { get; }

    public VkInstance Instance { get; }

    public VkPhysicalDevice PhysicalDevice { get; }

    public VkDevice Device { get; }

    public VkQueue Queue { get; }

    public uint QueueFamily { get; }

    public string DeviceName { get; }

    public VkPhysicalDeviceType DeviceType { get; }

    /// <summary>The driver's name (Vulkan 1.2 driver properties; "" before 1.2), as wgpu's adapter <c>driver</c>.</summary>
    public string DriverName { get; } = "";

    /// <summary>The driver's version information (as wgpu's adapter <c>driver_info</c>; "" before 1.2).</summary>
    public string DriverInfo { get; } = "";

    public uint MaxImageDimension2D { get; }

    /// <summary>Instance extensions that were enabled.</summary>
    public IReadOnlySet<string> InstanceExtensions { get; }

    public bool SupportsSwapchain { get; }

    /// <summary>The options this device was created with (a replacement after device loss uses them too).</summary>
    public VulkanDeviceOptions Options { get; private init; } = new();

    /// <summary>
    /// VK_KHR_swapchain_mutable_format is enabled: an sRGB-only surface can be drawn through a
    /// UNORM view, so the shaders' sRGB-encoded output is not encoded a second time.
    /// </summary>
    public bool SupportsMutableSwapchainFormat { get; }

    public bool ValidationEnabled { get; }

    /// <summary>
    /// The <c>dualSrcBlend</c> feature is enabled, which subpixel text needs (Rust's
    /// <c>supports_dual_source_blending</c>); without it glyphs are drawn grayscale.
    /// </summary>
    public bool SupportsDualSourceBlending { get; }

    /// <summary>Validation warnings and errors reported by the debug messenger.</summary>
    public ConcurrentQueue<string> ValidationMessages { get; } = new();

    /// <summary>Validation errors only.</summary>
    public ConcurrentQueue<string> ValidationErrors { get; } = new();

    private VulkanDevice(VkInstanceApi instanceApi, VkInstance instance, VkPhysicalDevice physical, uint family, HashSet<string> instanceExtensions, bool validation, VkPhysicalDeviceProperties* props, string[] deviceExtensions, VulkanDeviceOptions options)
    {
        InstanceApi = instanceApi;
        Instance = instance;
        PhysicalDevice = physical;
        QueueFamily = family;
        InstanceExtensions = instanceExtensions;
        ValidationEnabled = validation;
        DeviceName = Utf8(props->DeviceName, 256);
        if (props->ApiVersion >= VkConst.ApiVersion12 && instanceApi.GetPhysicalDeviceProperties2 != null)
        {
            VkPhysicalDeviceDriverProperties driver = default;
            driver.SType = VkStructureType.PhysicalDeviceDriverProperties;
            VkPhysicalDeviceProperties2 properties2 = default;
            properties2.SType = VkStructureType.PhysicalDeviceProperties2;
            properties2.PNext = &driver;
            // SAFETY: both structs live on the stack for the call; the device is Vulkan 1.2, which has driver properties.
            instanceApi.GetPhysicalDeviceProperties2(physical, &properties2);
            DriverName = Utf8(driver.DriverName, 256);
            DriverInfo = Utf8(driver.DriverInfo, 256);
        }
        DeviceType = props->DeviceType;
        MaxImageDimension2D = props->MaxImageDimension2D;
        if (validation && instanceApi.CreateDebugUtilsMessengerExt != null)
        {
            _self = GCHandle.Alloc(this, GCHandleType.Weak);
            var info = new VkDebugUtilsMessengerCreateInfoExt
            {
                SType = VkStructureType.DebugUtilsMessengerCreateInfoExt,
                MessageSeverity = VkDebugUtilsMessageSeverityFlagsExt.Warning | VkDebugUtilsMessageSeverityFlagsExt.Error,
                MessageType = VkDebugUtilsMessageTypeFlagsExt.General | VkDebugUtilsMessageTypeFlagsExt.Validation | VkDebugUtilsMessageTypeFlagsExt.Performance,
                PfnUserCallback = &DebugCallback,
                PUserData = (void*)GCHandle.ToIntPtr(_self),
            };
            VkDebugUtilsMessengerEXT messenger;
            // SAFETY: info and messenger live on the stack for the call; the user data is a GCHandle
            // that stays allocated until the messenger is destroyed in Dispose.
            if (instanceApi.CreateDebugUtilsMessengerExt(instance, &info, null, &messenger) == VkResult.Success)
            {
                _messenger = messenger;
            }
        }

        VkPhysicalDeviceMemoryProperties memory;
        // SAFETY: memory is a correctly laid out out-parameter on the stack.
        instanceApi.GetPhysicalDeviceMemoryProperties(physical, &memory);
        _memory = memory;

        float priority = 1f;
        var queueInfo = new VkDeviceQueueCreateInfo
        {
            SType = VkStructureType.DeviceQueueCreateInfo,
            QueueFamilyIndex = family,
            QueueCount = 1,
            PQueuePriorities = &priority,
        };
        VkPhysicalDeviceFeatures available = default;
        // SAFETY: available is a correctly sized out-parameter on the stack.
        instanceApi.GetPhysicalDeviceFeatures(physical, &available);
        VkPhysicalDeviceFeatures enabled = default;
        enabled[VkPhysicalDeviceFeatures.DualSrcBlend] = available[VkPhysicalDeviceFeatures.DualSrcBlend];
        SupportsDualSourceBlending = enabled[VkPhysicalDeviceFeatures.DualSrcBlend] != 0 && !options.DisableDualSourceBlending;
        if (!SupportsDualSourceBlending)
        {
            enabled[VkPhysicalDeviceFeatures.DualSrcBlend] = 0;
        }
        using var names = new Utf8Array(deviceExtensions);
        var deviceInfo = new VkDeviceCreateInfo
        {
            PEnabledFeatures = &enabled,
            SType = VkStructureType.DeviceCreateInfo,
            QueueCreateInfoCount = 1,
            PQueueCreateInfos = &queueInfo,
            EnabledExtensionCount = (uint)deviceExtensions.Length,
            PpEnabledExtensionNames = names.Pointers,
        };
        VkDevice device;
        // SAFETY: every pointer in deviceInfo refers to stack locals or to `names`, alive for the call.
        instanceApi.CreateDevice(physical, &deviceInfo, null, &device).Check("vkCreateDevice");
        Device = device;
        Api = new VkDeviceApi(instanceApi, device);
        SupportsSwapchain = deviceExtensions.Contains("VK_KHR_swapchain") && Api.HasSwapchain;
        // Vulkan 1.1 has maintenance2; the extension also needs image_format_list (core only in 1.2).
        SupportsMutableSwapchainFormat = SupportsSwapchain && deviceExtensions.Contains("VK_KHR_swapchain_mutable_format") && deviceExtensions.Contains("VK_KHR_image_format_list");
        VkQueue queue;
        // SAFETY: family/index 0 were requested at device creation.
        Api.GetDeviceQueue(device, family, 0, &queue);
        Queue = queue;
    }

    /// <summary>
    /// A process-wide device shared by windows, created on first use. Returns null (with the
    /// reason in <paramref name="error"/>) when Vulkan is unavailable.
    /// </summary>
    public static VulkanDevice? Shared(out string? error)
    {
        lock (SharedLock)
        {
            if (_shared is null && _sharedError is null)
            {
                if (!TryCreate(new VulkanDeviceOptions(), out _shared, out _sharedError))
                {
                    _shared = null;
                }
                else
                {
                    _shared!._wasShared = true;
                }
            }
            error = _sharedError;
            return _shared;
        }
    }

    /// <summary>
    /// A device to use instead of <paramref name="lost"/> after it reported VK_ERROR_DEVICE_LOST.
    /// If <paramref name="lost"/> is (or was) the shared device, the shared device is recreated
    /// once and every window adopts it (<paramref name="owned"/> false; the lost one is left for
    /// the process to release, since other windows may still hold resources on it). Otherwise a
    /// new device is created with the same options and the caller owns it. Null if no device can
    /// be created (the GPU may need longer to come back, e.g. after resume).
    /// </summary>
    public static VulkanDevice? Replace(VulkanDevice lost, out bool owned, out string? error)
    {
        lock (SharedLock)
        {
            if (ReferenceEquals(_shared, lost) || lost._wasShared)
            {
                owned = false;
                if (_shared is null || ReferenceEquals(_shared, lost))
                {
                    _shared = TryCreate(lost.Options, out VulkanDevice? replacement, out _sharedError) ? replacement : null;
                    if (_shared is not null)
                    {
                        _shared._wasShared = true;
                    }
                }
                error = _sharedError;
                return _shared;
            }
        }
        owned = true;
        return TryCreate(lost.Options, out VulkanDevice? device, out error) ? device : null;
    }

    /// <summary>Creates an instance and device. Never throws for a missing loader or device.</summary>
    public static bool TryCreate(VulkanDeviceOptions options, out VulkanDevice? device, out string? error)
    {
        device = null;
        try
        {
            device = Create(options);
            error = null;
            return true;
        }
        catch (Exception e) when (e is VulkanException or DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            error = e.Message;
            return false;
        }
    }

    private static VulkanDevice Create(VulkanDeviceOptions options)
    {
        if (!VkLoader.IsAvailable)
        {
            throw new InvalidOperationException("The Vulkan loader was not found.");
        }
        var api = new VkInstanceApi();
        if (!api.HasGlobals)
        {
            throw new InvalidOperationException("The Vulkan loader has no vkCreateInstance.");
        }

        HashSet<string> available = EnumerateInstanceExtensions(api);
        var extensions = new HashSet<string>();
        foreach (string wanted in (ReadOnlySpan<string>)["VK_KHR_surface", "VK_KHR_xlib_surface", "VK_KHR_wayland_surface", "VK_KHR_android_surface", "VK_KHR_win32_surface", "VK_EXT_metal_surface", "VK_KHR_portability_enumeration"])
        {
            if (available.Contains(wanted))
            {
                extensions.Add(wanted);
            }
        }
        bool validation = options.Validation && HasLayer(api, "VK_LAYER_KHRONOS_validation");
        if (validation && available.Contains("VK_EXT_debug_utils"))
        {
            extensions.Add("VK_EXT_debug_utils");
        }

        using var appName = new Utf8Array(["GPUI"]);
        var app = new VkApplicationInfo
        {
            SType = VkStructureType.ApplicationInfo,
            PApplicationName = appName.Pointers[0],
            PEngineName = appName.Pointers[0],
            ApiVersion = VkConst.ApiVersion11,
        };
        string[] extensionList = [.. extensions];
        using var extensionNames = new Utf8Array(extensionList);
        using var layerNames = new Utf8Array(validation ? ["VK_LAYER_KHRONOS_validation"] : []);
        var info = new VkInstanceCreateInfo
        {
            SType = VkStructureType.InstanceCreateInfo,
            // VK_INSTANCE_CREATE_ENUMERATE_PORTABILITY_BIT_KHR, for MoltenVK.
            Flags = extensions.Contains("VK_KHR_portability_enumeration") ? 1u : 0u,
            PApplicationInfo = &app,
            EnabledExtensionCount = (uint)extensionList.Length,
            PpEnabledExtensionNames = extensionNames.Pointers,
            EnabledLayerCount = validation ? 1u : 0u,
            PpEnabledLayerNames = layerNames.Pointers,
        };
        VkInstance instance;
        // SAFETY: info points at stack locals and Utf8Arrays that outlive the call.
        api.CreateInstance(&info, null, &instance).Check("vkCreateInstance");
        try
        {
            api.LoadInstance(instance);
            (VkPhysicalDevice physical, uint family, VkPhysicalDeviceProperties props) = PickDevice(api, instance, options.PreferredDeviceName);
            HashSet<string> deviceAvailable = EnumerateDeviceExtensions(api, physical);
            var deviceExtensions = new List<string>();
            foreach (string wanted in (ReadOnlySpan<string>)["VK_KHR_swapchain", "VK_KHR_portability_subset", "VK_KHR_image_format_list", "VK_KHR_swapchain_mutable_format"])
            {
                if (deviceAvailable.Contains(wanted))
                {
                    deviceExtensions.Add(wanted);
                }
            }
            if (!deviceExtensions.Contains("VK_KHR_image_format_list") || !deviceExtensions.Contains("VK_KHR_swapchain"))
            {
                // VK_KHR_swapchain_mutable_format depends on both (and on maintenance2, core in 1.1).
                deviceExtensions.Remove("VK_KHR_swapchain_mutable_format");
            }
            return new VulkanDevice(api, instance, physical, family, extensions, validation, &props, [.. deviceExtensions], options) { Options = options };
        }
        catch
        {
            // SAFETY: nothing else was created from the instance yet, or it was already destroyed.
            if (api.DestroyInstance != null)
            {
                api.DestroyInstance(instance, null);
            }
            throw;
        }
    }

    private static (VkPhysicalDevice, uint, VkPhysicalDeviceProperties) PickDevice(VkInstanceApi api, VkInstance instance, string? preferred)
    {
        uint count = 0;
        // SAFETY: count query, then fill a stack buffer of that size.
        api.EnumeratePhysicalDevices(instance, &count, null).Check("vkEnumeratePhysicalDevices");
        if (count == 0)
        {
            throw new VulkanException(VkResult.ErrorInitializationFailed, "no Vulkan physical devices: the Vulkan loader found no driver (ICD) that lists a device");
        }
        var devices = new VkPhysicalDevice[count];
        fixed (VkPhysicalDevice* p = devices)
        {
            api.EnumeratePhysicalDevices(instance, &count, p).Check("vkEnumeratePhysicalDevices");
        }
        int bestScore = -1;
        (VkPhysicalDevice, uint, VkPhysicalDeviceProperties) best = default;
        var rejected = new List<(string Device, string Reason)>();
        for (int i = 0; i < count; i++)
        {
            VkPhysicalDeviceProperties props;
            api.GetPhysicalDeviceProperties(devices[i], &props);
            uint familyCount = 0;
            api.GetPhysicalDeviceQueueFamilyProperties(devices[i], &familyCount, null);
            var families = new VkQueueFamilyProperties[familyCount];
            fixed (VkQueueFamilyProperties* f = families)
            {
                api.GetPhysicalDeviceQueueFamilyProperties(devices[i], &familyCount, f);
            }
            int family = Array.FindIndex(families, f => (f.QueueFlags & VkQueueFlags.Graphics) != 0 && f.QueueCount > 0);
            if (family < 0)
            {
                rejected.Add(($"{Utf8(props.DeviceName, 256)} ({props.DeviceType})", "no queue family supports graphics"));
                continue;
            }
            int score = props.DeviceType switch
            {
                VkPhysicalDeviceType.DiscreteGpu => 40,
                VkPhysicalDeviceType.IntegratedGpu => 30,
                VkPhysicalDeviceType.VirtualGpu => 20,
                VkPhysicalDeviceType.Cpu => 10,
                VkPhysicalDeviceType.Other => 0,
                _ => 0,
            };
            if (preferred is { Length: > 0 } && Utf8(props.DeviceName, 256).Contains(preferred, StringComparison.OrdinalIgnoreCase))
            {
                score += 100;
            }
            if (score > bestScore)
            {
                bestScore = score;
                best = (devices[i], (uint)family, props);
            }
        }
        return bestScore >= 0 ? best : throw new VulkanException(VkResult.ErrorInitializationFailed, NoDeviceMessage(rejected));
    }

    /// <summary>
    /// The error when every device was rejected, one line per device with the reason (Rust's b145184: the reasons were
    /// only logged, so an app without a logger couldn't tell what went wrong).
    /// </summary>
    internal static string NoDeviceMessage(IReadOnlyList<(string Device, string Reason)> rejected)
    {
        var message = new System.Text.StringBuilder("no Vulkan device can render:");
        foreach ((string device, string reason) in rejected)
        {
            message.Append("\n- ").Append(device).Append(": ").Append(reason);
        }
        return message.ToString();
    }

    private static HashSet<string> EnumerateInstanceExtensions(VkInstanceApi api)
    {
        uint count = 0;
        // SAFETY: count query, then fill an array of that size.
        api.EnumerateInstanceExtensionProperties(null, &count, null).Check("vkEnumerateInstanceExtensionProperties");
        var props = new VkExtensionProperties[count];
        fixed (VkExtensionProperties* p = props)
        {
            api.EnumerateInstanceExtensionProperties(null, &count, p).Check("vkEnumerateInstanceExtensionProperties");
        }
        var set = new HashSet<string>();
        for (int i = 0; i < count; i++)
        {
            fixed (VkExtensionProperties* e = &props[i])
            {
                set.Add(Utf8(e->ExtensionName, 256));
            }
        }
        return set;
    }

    private static HashSet<string> EnumerateDeviceExtensions(VkInstanceApi api, VkPhysicalDevice device)
    {
        uint count = 0;
        // SAFETY: count query, then fill an array of that size.
        api.EnumerateDeviceExtensionProperties(device, null, &count, null).Check("vkEnumerateDeviceExtensionProperties");
        var props = new VkExtensionProperties[count];
        fixed (VkExtensionProperties* p = props)
        {
            api.EnumerateDeviceExtensionProperties(device, null, &count, p).Check("vkEnumerateDeviceExtensionProperties");
        }
        var set = new HashSet<string>();
        for (int i = 0; i < count; i++)
        {
            fixed (VkExtensionProperties* e = &props[i])
            {
                set.Add(Utf8(e->ExtensionName, 256));
            }
        }
        return set;
    }

    private static bool HasLayer(VkInstanceApi api, string name)
    {
        uint count = 0;
        // SAFETY: count query, then fill an array of that size.
        if (api.EnumerateInstanceLayerProperties(&count, null) != VkResult.Success || count == 0)
        {
            return false;
        }
        var props = new VkLayerProperties[count];
        fixed (VkLayerProperties* p = props)
        {
            if (api.EnumerateInstanceLayerProperties(&count, p) < 0)
            {
                return false;
            }
        }
        for (int i = 0; i < count; i++)
        {
            fixed (VkLayerProperties* l = &props[i])
            {
                if (Utf8(l->LayerName, 256) == name)
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal static string Utf8(byte* text, int max)
    {
        int length = 0;
        while (length < max && text[length] != 0)
        {
            length++;
        }
        return Encoding.UTF8.GetString(text, length);
    }

    [UnmanagedCallersOnly]
    private static uint DebugCallback(VkDebugUtilsMessageSeverityFlagsExt severity, VkDebugUtilsMessageTypeFlagsExt types, VkDebugUtilsMessengerCallbackDataExt* data, void* user)
    {
        // SAFETY: the loader passes valid callback data for the duration of the call; user is our GCHandle.
        string message = data != null && data->PMessage != null ? Utf8(data->PMessage, 1 << 16) : "(no message)";
        if (GCHandle.FromIntPtr((nint)user).Target is VulkanDevice device)
        {
            device.ValidationMessages.Enqueue($"[{severity}] {message}");
            if ((severity & VkDebugUtilsMessageSeverityFlagsExt.Error) != 0)
            {
                device.ValidationErrors.Enqueue(message);
            }
        }
        return 0;
    }

    // ---- Helpers --------------------------------------------------------------------------

    internal uint FindMemoryType(uint typeBits, VkMemoryPropertyFlags required, VkMemoryPropertyFlags preferred = 0)
    {
        VkPhysicalDeviceMemoryProperties memory = _memory;
        for (int pass = 0; pass < 2; pass++)
        {
            VkMemoryPropertyFlags wanted = pass == 0 ? required | preferred : required;
            for (uint i = 0; i < memory.MemoryTypeCount; i++)
            {
                if ((typeBits & (1u << (int)i)) != 0 && (memory.MemoryTypes[(int)i].PropertyFlags & wanted) == wanted)
                {
                    return i;
                }
            }
        }
        throw new VulkanException(VkResult.ErrorOutOfDeviceMemory, $"no memory type for {required}");
    }

    /// <summary>Submits under the queue lock (Vulkan queues need external synchronization).</summary>
    internal void Submit(in VkSubmitInfo info, VkFence fence)
    {
        lock (_queueLock)
        {
            fixed (VkSubmitInfo* p = &info)
            {
                // SAFETY: p and the arrays it references are owned by the caller for the call.
                Api.QueueSubmit(Queue, 1, p, fence).Check("vkQueueSubmit");
            }
        }
    }

    internal VkResult Present(in VkPresentInfoKhr info)
    {
        lock (_queueLock)
        {
            fixed (VkPresentInfoKhr* p = &info)
            {
                // SAFETY: as for Submit.
                return Api.QueuePresentKhr(Queue, p);
            }
        }
    }

    internal void WaitIdle()
    {
        lock (_queueLock)
        {
            // SAFETY: the device is live until Dispose.
            Api.DeviceWaitIdle(Device);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        lock (SharedLock)
        {
            if (ReferenceEquals(_shared, this))
            {
                _shared = null;
            }
        }
        // SAFETY: owners (renderers, atlases) are disposed first; waiting idle makes that safe.
        Api.DeviceWaitIdle(Device);
        Api.DestroyDevice(Device, null);
        if (!_messenger.IsNull)
        {
            InstanceApi.DestroyDebugUtilsMessengerExt(Instance, _messenger, null);
        }
        if (_self.IsAllocated)
        {
            _self.Free();
        }
        InstanceApi.DestroyInstance(Instance, null);
    }
}

/// <summary>An array of NUL-terminated UTF-8 strings in native memory, for <c>ppEnabled*Names</c>.</summary>
internal unsafe struct Utf8Array : IDisposable
{
    public byte** Pointers;
    private readonly int _count;

    public Utf8Array(ReadOnlySpan<string> strings)
    {
        _count = strings.Length;
        Pointers = (byte**)NativeMemory.AllocZeroed((nuint)Math.Max(1, strings.Length), (nuint)sizeof(byte*));
        for (int i = 0; i < strings.Length; i++)
        {
            int length = Encoding.UTF8.GetByteCount(strings[i]);
            byte* s = (byte*)NativeMemory.Alloc((nuint)length + 1);
            Encoding.UTF8.GetBytes(strings[i], new Span<byte>(s, length));
            s[length] = 0;
            Pointers[i] = s;
        }
    }

    public void Dispose()
    {
        if (Pointers == null)
        {
            return;
        }
        for (int i = 0; i < _count; i++)
        {
            NativeMemory.Free(Pointers[i]);
        }
        NativeMemory.Free(Pointers);
        Pointers = null;
    }
}
