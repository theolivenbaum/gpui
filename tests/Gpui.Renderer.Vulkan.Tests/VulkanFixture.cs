using System.Text;

[assembly: AssemblyFixture(typeof(Gpui.Renderer.Vulkan.Tests.VulkanFixture))]

namespace Gpui.Renderer.Vulkan.Tests;

/// <summary>
/// One Vulkan device for the whole test assembly, with validation on when the Khronos layer is
/// installed. Tests skip when no Vulkan device exists.
/// </summary>
public sealed class VulkanFixture : IDisposable
{
    public VulkanFixture()
    {
        if (VulkanDevice.TryCreate(new VulkanDeviceOptions { Validation = true }, out VulkanDevice? device, out string? error))
        {
            Device = device;
        }
        else
        {
            Error = error;
        }
    }

    private VulkanRenderer? _renderer;

    public VulkanDevice? Device { get; }

    /// <summary>Guards the shared renderer, which tests in different classes use in parallel.</summary>
    public static Lock RendererLock { get; } = new();

    /// <summary>One offscreen renderer for comparisons, so pipelines compile once per run.</summary>
    public VulkanRenderer SharedRenderer()
    {
        VulkanDevice device = Require();
        lock (RendererLock)
        {
            return _renderer ??= new VulkanRenderer(device);
        }
    }

    public string? Error { get; }

    public VulkanDevice Require()
    {
        Assert.SkipWhen(Device is null, $"No Vulkan device: {Error}");
        return Device!;
    }

    /// <summary>Fails the test if the validation layer reported errors since the last call.</summary>
    public void AssertNoValidationErrors()
    {
        if (Device is null)
        {
            return;
        }
        var errors = new StringBuilder();
        while (Device.ValidationErrors.TryDequeue(out string? message))
        {
            errors.AppendLine(message);
        }
        Assert.True(errors.Length == 0, $"Vulkan validation errors:\n{errors}");
    }

    public void Dispose()
    {
        _renderer?.Dispose();
        Device?.Dispose();
    }
}

/// <summary>Per-channel comparison of two BGRA framebuffers.</summary>
public readonly record struct DiffStats(int Pixels, int Differing, int MaxChannelDelta, double MeanChannelDelta)
{
    public double DifferingFraction => Pixels == 0 ? 0 : (double)Differing / Pixels;

    public override string ToString() =>
        $"{Differing}/{Pixels} pixels differ by more than the tolerance ({DifferingFraction:P3}); max channel delta {MaxChannelDelta}, mean {MeanChannelDelta:0.000}";

    public static DiffStats Compute(Framebuffer a, Framebuffer b, int tolerance)
    {
        Assert.Equal(a.Width, b.Width);
        Assert.Equal(a.Height, b.Height);
        ReadOnlySpan<uint> pa = a.Pixels;
        ReadOnlySpan<uint> pb = b.Pixels;
        int differing = 0;
        int max = 0;
        long sum = 0;
        for (int i = 0; i < pa.Length; i++)
        {
            int worst = 0;
            for (int shift = 0; shift < 32; shift += 8)
            {
                int d = Math.Abs((int)((pa[i] >> shift) & 0xFF) - (int)((pb[i] >> shift) & 0xFF));
                worst = Math.Max(worst, d);
                sum += d;
            }
            max = Math.Max(max, worst);
            if (worst > tolerance)
            {
                differing++;
            }
        }
        return new DiffStats(pa.Length, differing, max, sum / (4.0 * pa.Length));
    }
}
