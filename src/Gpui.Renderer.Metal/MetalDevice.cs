using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gpui.Renderer.Metal.Interop;

namespace Gpui.Renderer.Metal;

/// <summary>Rust's device choice (<c>MetalRenderer::create_device</c>), as pure logic.</summary>
internal static class MetalDeviceSelection
{
    /// <summary>
    /// Whether CPU-written resources use shared storage (Rust's <c>is_unified_memory</c>/<c>supports_shared_storage</c>):
    /// always on iOS, which has no managed storage (its simulator may report a non-unified host GPU), else where the
    /// device has unified memory (buffers) or is an Apple GPU (textures, which only Apple GPUs share on macOS).
    /// </summary>
    public static bool UsesSharedStorage(bool isIos, bool deviceSaysShared) => isIos || deviceSaysShared;

    /// <summary>
    /// The index of the device to use among <paramref name="devices"/>, or -1 for none: the first that minimizes
    /// (removable, not low power) — built-in before external GPUs, then the low-power (integrated) GPU of an Intel Mac,
    /// as Rust's <c>min_by_key(|device| (device.isRemovable(), !device.isLowPower()))</c>. On Apple silicon there is one GPU.
    /// </summary>
    public static int Choose(ReadOnlySpan<(bool IsRemovable, bool IsLowPower)> devices)
    {
        int best = -1;
        int bestKey = int.MaxValue;
        for (int i = 0; i < devices.Length; i++)
        {
            int key = (devices[i].IsRemovable ? 2 : 0) + (devices[i].IsLowPower ? 0 : 1);
            if (key < bestKey)
            {
                best = i;
                bestKey = key;
            }
        }
        return best;
    }
}

/// <summary>
/// A Metal device with its command queue and the scene pipelines compiled for it. One is shared by every window of the
/// process (<see cref="Shared"/>), so the shader source compiles once.
/// </summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
public sealed unsafe partial class MetalDevice : IDisposable
{
    private const string MetalLib = "/System/Library/Frameworks/Metal.framework/Metal";

    [LibraryImport(MetalLib)] private static partial nint MTLCreateSystemDefaultDevice();
    [LibraryImport(MetalLib)] private static partial nint MTLCopyAllDevices();

    private static readonly Lock s_sharedLock = new();
    private static MetalDevice? s_shared;
    private static string? s_sharedError;
    private bool _disposed;

    private MetalDevice(nint device)
    {
        Handle = device;
        Name = Objc.ToManagedString(Objc.Send(device, Sel.Name)) ?? "Metal device";
        // Shared memory only where CPU and GPU share it; only Apple GPUs create shared-storage textures on macOS.
        HasUnifiedMemory = MetalDeviceSelection.UsesSharedStorage(OperatingSystem.IsIOS(), Objc.SendReturnBool(device, Sel.HasUnifiedMemory));
        IsAppleGpu = Objc.SendReturnBool(device, Sel.SupportsFamily, (long)MTLGpuFamily.Apple1);
        SharesTextures = MetalDeviceSelection.UsesSharedStorage(OperatingSystem.IsIOS(), IsAppleGpu);
        CommandQueue = Objc.Send(device, Sel.NewCommandQueue);
        if (CommandQueue == 0)
        {
            throw new MetalException("creating command queue");
        }
        try
        {
            Pipelines = new MetalPipelines(this);
        }
        catch
        {
            Objc.Release(CommandQueue);
            throw;
        }
    }

    /// <summary>The <c>id&lt;MTLDevice&gt;</c> (retained).</summary>
    public nint Handle { get; }

    public string Name { get; }

    /// <summary>CPU and GPU share memory, so buffers use shared storage (always on iOS).</summary>
    public bool HasUnifiedMemory { get; }

    /// <summary>CPU-written textures use shared storage: on Apple GPUs and always on iOS (Rust's <c>supports_shared_storage</c>).</summary>
    public bool SharesTextures { get; }

    /// <summary>An Apple GPU (Apple silicon): shared-storage textures and memoryless depth buffers.</summary>
    public bool IsAppleGpu { get; }

    internal nint CommandQueue { get; }

    internal MetalPipelines Pipelines { get; }

    /// <summary>Storage for textures the CPU writes or reads: shared on Apple GPUs, managed on others (Intel and AMD Macs).</summary>
    internal MTLStorageMode CpuTextureStorage => SharesTextures ? MTLStorageMode.Shared : MTLStorageMode.Managed;

    /// <summary>The device every window renders with, created on first use; null (with <paramref name="error"/>) without Metal.</summary>
    public static MetalDevice? Shared(out string? error)
    {
        lock (s_sharedLock)
        {
            if (s_shared is null && s_sharedError is null)
            {
                if (TryCreate(out MetalDevice? device, out string? message))
                {
                    s_shared = device;
                }
                else
                {
                    s_sharedError = message;
                }
            }
            error = s_sharedError;
            return s_shared;
        }
    }

    /// <summary>Creates a device with its pipelines; false (with a reason) without a usable Metal device.</summary>
    public static bool TryCreate(out MetalDevice? device, out string? error)
    {
        device = null;
        error = null;
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsIOS())
        {
            error = "Metal needs macOS or iOS";
            return false;
        }
        using var pool = new AutoreleasePool();
        nint handle;
        try
        {
            handle = ChooseDevice();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            error = e.Message;
            return false;
        }
        if (handle == 0)
        {
            error = "no Metal device";
            return false;
        }
        try
        {
            device = new MetalDevice(handle);
            return true;
        }
        catch (MetalException e)
        {
            Objc.Release(handle);
            error = e.Message;
            return false;
        }
    }

    /// <summary>Rust's <c>create_device</c>: the preferred device of <c>MTLCopyAllDevices</c>, else the system default; the system default on iOS (retained).</summary>
    private static nint ChooseDevice()
    {
        if (OperatingSystem.IsIOS())
        {
            // iOS has one GPU and no MTLCopyAllDevices (Rust's iOS create_device).
            return MTLCreateSystemDefaultDevice();
        }
        nint all = MTLCopyAllDevices();
        if (all != 0)
        {
            int count = (int)Objc.SendReturnUInt(all, Sel.Count);
            Span<(bool, bool)> keys = count <= 16 ? stackalloc (bool, bool)[count] : new (bool, bool)[count];
            for (int i = 0; i < count; i++)
            {
                nint d = Objc.SendIndex(all, Sel.ObjectAtIndex, (nuint)i);
                keys[i] = (Objc.SendReturnBool(d, Sel.IsRemovable), Objc.SendReturnBool(d, Sel.IsLowPower));
            }
            int chosen = MetalDeviceSelection.Choose(keys);
            nint device = chosen >= 0 ? Objc.Retain(Objc.SendIndex(all, Sel.ObjectAtIndex, (nuint)chosen)) : 0;
            Objc.Release(all);
            if (device != 0)
            {
                return device;
            }
        }
        // MTLCopyAllDevices can return an empty list (zed-industries/zed#37689): fall back to the default device.
        Console.Error.WriteLine("GPUI: unable to enumerate Metal devices; using the system default device.");
        return MTLCreateSystemDefaultDevice();
    }

    /// <summary>What the window reports as its GPU (Rust's <c>gpu_specs</c>): Metal drivers ship with the OS, so its version names the driver.</summary>
    public GpuSpecs GpuSpecs
    {
        get
        {
            using var pool = new AutoreleasePool();
            nint processInfo = Objc.Send(Objc.Class("NSProcessInfo"), Sel.ProcessInfo);
            string version = Objc.ToManagedString(Objc.Send(processInfo, Sel.OperatingSystemVersionString)) ?? "";
            return new GpuSpecs(false, Name, "Metal", version);
        }
    }

    /// <summary>A new texture (+1), or 0 when Metal can't allocate it.</summary>
    internal nint NewTexture(MTLPixelFormat format, int width, int height, MTLTextureUsage usage, MTLStorageMode storage)
    {
        using var pool = new AutoreleasePool();
        nint descriptor = Objc.SendTextureDescriptor(format, (nuint)width, (nuint)height);
        Objc.SendULong(descriptor, Sel.SetUsage, (ulong)usage);
        Objc.SendULong(descriptor, Sel.SetStorageMode, (ulong)storage);
        return Objc.Send(Handle, Sel.NewTextureWithDescriptor, descriptor);
    }

    public void Dispose()
    {
        if (_disposed || ReferenceEquals(this, s_shared))
        {
            return;
        }
        _disposed = true;
        Pipelines.Dispose();
        Objc.Release(CommandQueue);
        Objc.Release(Handle);
    }
}

/// <summary>A Metal call failed (no device, a shader that doesn't compile, an allocation).</summary>
public sealed class MetalException(string message) : Exception(message);
