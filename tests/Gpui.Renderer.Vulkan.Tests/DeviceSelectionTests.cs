namespace Gpui.Renderer.Vulkan.Tests;

/// <summary>Device selection errors (port of gpui_renderer_wgpu's b145184).</summary>
public sealed class DeviceSelectionTests
{
    [Fact]
    public void NoDeviceErrorNamesEachRejectedDeviceAndWhy()
    {
        Assert.Equal(
            "no Vulkan device can render:\n- llvmpipe (LLVM 20.1.2, 256 bits) (Cpu): no queue family supports graphics\n- Compute Only (DiscreteGpu): no queue family supports graphics",
            VulkanDevice.NoDeviceMessage([
                ("llvmpipe (LLVM 20.1.2, 256 bits) (Cpu)", "no queue family supports graphics"),
                ("Compute Only (DiscreteGpu)", "no queue family supports graphics"),
            ]));
    }
}
