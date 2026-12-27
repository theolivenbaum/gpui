using System.Runtime.InteropServices;
using System.Text;

namespace Gpui.Renderer.Vulkan.Interop;

/// <summary>Thrown when a Vulkan call fails.</summary>
public class VulkanException(VkResult result, string call) : Exception($"{call} failed: {result}")
{
    public VkResult Result { get; } = result;
}

/// <summary>Thrown when the device was lost; the renderer must be recreated.</summary>
public sealed class VulkanDeviceLostException(string call) : VulkanException(VkResult.ErrorDeviceLost, call);

internal static class VkCheck
{
    public static void Check(this VkResult result, string call)
    {
        if (result == VkResult.ErrorDeviceLost)
        {
            throw new VulkanDeviceLostException(call);
        }
        if (result < 0)
        {
            throw new VulkanException(result, call);
        }
    }
}

/// <summary>
/// The Vulkan loader (<c>libvulkan.so.1</c>, Android's <c>libvulkan.so</c>, <c>vulkan-1.dll</c>, <c>libvulkan.1.dylib</c>) and
/// its global entry points. Every other function is fetched through
/// <c>vkGetInstanceProcAddr</c>/<c>vkGetDeviceProcAddr</c>.
/// </summary>
internal static unsafe class VkLoader
{
    private static readonly Lazy<nint> Library = new(LoadLibrary);

    private static nint LoadLibrary()
    {
        string[] names = OperatingSystem.IsWindows() ? ["vulkan-1.dll"]
            : OperatingSystem.IsMacOS() ? ["libvulkan.1.dylib", "libvulkan.dylib", "libMoltenVK.dylib"]
            // Android's loader has no versioned name.
            : OperatingSystem.IsAndroid() ? ["libvulkan.so"]
            : ["libvulkan.so.1", "libvulkan.so"];
        foreach (string name in names)
        {
            if (NativeLibrary.TryLoad(name, out nint handle))
            {
                return handle;
            }
        }
        return 0;
    }

    public static bool IsAvailable => Library.Value != 0 && GetInstanceProcAddr != null;

    public static delegate* unmanaged<VkInstance, byte*, nint> GetInstanceProcAddr =>
        Library.Value != 0 && NativeLibrary.TryGetExport(Library.Value, "vkGetInstanceProcAddr", out nint p)
            ? (delegate* unmanaged<VkInstance, byte*, nint>)p
            : null;

    public static nint Load(VkInstance instance, string name)
    {
        delegate* unmanaged<VkInstance, byte*, nint> gipa = GetInstanceProcAddr;
        if (gipa == null)
        {
            return 0;
        }
        Span<byte> utf8 = stackalloc byte[128];
        int length = Encoding.ASCII.GetBytes(name, utf8);
        utf8[length] = 0;
        fixed (byte* p = utf8)
        {
            // SAFETY: p is a NUL-terminated ASCII name valid for the call.
            return gipa(instance, p);
        }
    }
}

/// <summary>Global and instance-level functions.</summary>
internal sealed unsafe class VkInstanceApi
{
    public readonly delegate* unmanaged<VkInstanceCreateInfo*, void*, VkInstance*, VkResult> CreateInstance;
    public readonly delegate* unmanaged<byte*, uint*, VkExtensionProperties*, VkResult> EnumerateInstanceExtensionProperties;
    public readonly delegate* unmanaged<uint*, VkLayerProperties*, VkResult> EnumerateInstanceLayerProperties;

    public delegate* unmanaged<VkInstance, void*, void> DestroyInstance;
    public delegate* unmanaged<VkInstance, uint*, VkPhysicalDevice*, VkResult> EnumeratePhysicalDevices;
    public delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceProperties*, void> GetPhysicalDeviceProperties;
    public delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceFeatures*, void> GetPhysicalDeviceFeatures;
    public delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceProperties2*, void> GetPhysicalDeviceProperties2;
    public delegate* unmanaged<VkPhysicalDevice, uint*, VkQueueFamilyProperties*, void> GetPhysicalDeviceQueueFamilyProperties;
    public delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceMemoryProperties*, void> GetPhysicalDeviceMemoryProperties;
    public delegate* unmanaged<VkPhysicalDevice, byte*, uint*, VkExtensionProperties*, VkResult> EnumerateDeviceExtensionProperties;
    public delegate* unmanaged<VkPhysicalDevice, VkDeviceCreateInfo*, void*, VkDevice*, VkResult> CreateDevice;
    public delegate* unmanaged<VkDevice, byte*, nint> GetDeviceProcAddr;
    public delegate* unmanaged<VkInstance, VkSurfaceKHR, void*, void> DestroySurfaceKhr;
    public delegate* unmanaged<VkPhysicalDevice, uint, VkSurfaceKHR, uint*, VkResult> GetPhysicalDeviceSurfaceSupportKhr;
    public delegate* unmanaged<VkPhysicalDevice, VkSurfaceKHR, VkSurfaceCapabilitiesKhr*, VkResult> GetPhysicalDeviceSurfaceCapabilitiesKhr;
    public delegate* unmanaged<VkPhysicalDevice, VkSurfaceKHR, uint*, VkSurfaceFormatKhr*, VkResult> GetPhysicalDeviceSurfaceFormatsKhr;
    public delegate* unmanaged<VkPhysicalDevice, VkSurfaceKHR, uint*, VkPresentModeKhr*, VkResult> GetPhysicalDeviceSurfacePresentModesKhr;
    public delegate* unmanaged<VkInstance, VkXlibSurfaceCreateInfoKhr*, void*, VkSurfaceKHR*, VkResult> CreateXlibSurfaceKhr;
    public delegate* unmanaged<VkInstance, VkWaylandSurfaceCreateInfoKhr*, void*, VkSurfaceKHR*, VkResult> CreateWaylandSurfaceKhr;
    public delegate* unmanaged<VkInstance, VkAndroidSurfaceCreateInfoKhr*, void*, VkSurfaceKHR*, VkResult> CreateAndroidSurfaceKhr;
    public delegate* unmanaged<VkInstance, VkDebugUtilsMessengerCreateInfoExt*, void*, VkDebugUtilsMessengerEXT*, VkResult> CreateDebugUtilsMessengerExt;
    public delegate* unmanaged<VkInstance, VkDebugUtilsMessengerEXT, void*, void> DestroyDebugUtilsMessengerExt;

    public VkInstanceApi()
    {
        CreateInstance = (delegate* unmanaged<VkInstanceCreateInfo*, void*, VkInstance*, VkResult>)VkLoader.Load(default, "vkCreateInstance");
        EnumerateInstanceExtensionProperties = (delegate* unmanaged<byte*, uint*, VkExtensionProperties*, VkResult>)VkLoader.Load(default, "vkEnumerateInstanceExtensionProperties");
        EnumerateInstanceLayerProperties = (delegate* unmanaged<uint*, VkLayerProperties*, VkResult>)VkLoader.Load(default, "vkEnumerateInstanceLayerProperties");
    }

    public bool HasGlobals => CreateInstance != null && EnumerateInstanceExtensionProperties != null && EnumerateInstanceLayerProperties != null;

    /// <summary>Loads the instance-level functions. Extension functions stay null when not enabled.</summary>
    public void LoadInstance(VkInstance i)
    {
        DestroyInstance = (delegate* unmanaged<VkInstance, void*, void>)Require(i, "vkDestroyInstance");
        EnumeratePhysicalDevices = (delegate* unmanaged<VkInstance, uint*, VkPhysicalDevice*, VkResult>)Require(i, "vkEnumeratePhysicalDevices");
        GetPhysicalDeviceProperties = (delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceProperties*, void>)Require(i, "vkGetPhysicalDeviceProperties");
        GetPhysicalDeviceFeatures = (delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceFeatures*, void>)Require(i, "vkGetPhysicalDeviceFeatures");
        GetPhysicalDeviceProperties2 = (delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceProperties2*, void>)VkLoader.Load(i, "vkGetPhysicalDeviceProperties2");
        GetPhysicalDeviceQueueFamilyProperties = (delegate* unmanaged<VkPhysicalDevice, uint*, VkQueueFamilyProperties*, void>)Require(i, "vkGetPhysicalDeviceQueueFamilyProperties");
        GetPhysicalDeviceMemoryProperties = (delegate* unmanaged<VkPhysicalDevice, VkPhysicalDeviceMemoryProperties*, void>)Require(i, "vkGetPhysicalDeviceMemoryProperties");
        EnumerateDeviceExtensionProperties = (delegate* unmanaged<VkPhysicalDevice, byte*, uint*, VkExtensionProperties*, VkResult>)Require(i, "vkEnumerateDeviceExtensionProperties");
        CreateDevice = (delegate* unmanaged<VkPhysicalDevice, VkDeviceCreateInfo*, void*, VkDevice*, VkResult>)Require(i, "vkCreateDevice");
        GetDeviceProcAddr = (delegate* unmanaged<VkDevice, byte*, nint>)Require(i, "vkGetDeviceProcAddr");
        DestroySurfaceKhr = (delegate* unmanaged<VkInstance, VkSurfaceKHR, void*, void>)VkLoader.Load(i, "vkDestroySurfaceKHR");
        GetPhysicalDeviceSurfaceSupportKhr = (delegate* unmanaged<VkPhysicalDevice, uint, VkSurfaceKHR, uint*, VkResult>)VkLoader.Load(i, "vkGetPhysicalDeviceSurfaceSupportKHR");
        GetPhysicalDeviceSurfaceCapabilitiesKhr = (delegate* unmanaged<VkPhysicalDevice, VkSurfaceKHR, VkSurfaceCapabilitiesKhr*, VkResult>)VkLoader.Load(i, "vkGetPhysicalDeviceSurfaceCapabilitiesKHR");
        GetPhysicalDeviceSurfaceFormatsKhr = (delegate* unmanaged<VkPhysicalDevice, VkSurfaceKHR, uint*, VkSurfaceFormatKhr*, VkResult>)VkLoader.Load(i, "vkGetPhysicalDeviceSurfaceFormatsKHR");
        GetPhysicalDeviceSurfacePresentModesKhr = (delegate* unmanaged<VkPhysicalDevice, VkSurfaceKHR, uint*, VkPresentModeKhr*, VkResult>)VkLoader.Load(i, "vkGetPhysicalDeviceSurfacePresentModesKHR");
        CreateXlibSurfaceKhr = (delegate* unmanaged<VkInstance, VkXlibSurfaceCreateInfoKhr*, void*, VkSurfaceKHR*, VkResult>)VkLoader.Load(i, "vkCreateXlibSurfaceKHR");
        CreateWaylandSurfaceKhr = (delegate* unmanaged<VkInstance, VkWaylandSurfaceCreateInfoKhr*, void*, VkSurfaceKHR*, VkResult>)VkLoader.Load(i, "vkCreateWaylandSurfaceKHR");
        CreateAndroidSurfaceKhr = (delegate* unmanaged<VkInstance, VkAndroidSurfaceCreateInfoKhr*, void*, VkSurfaceKHR*, VkResult>)VkLoader.Load(i, "vkCreateAndroidSurfaceKHR");
        CreateDebugUtilsMessengerExt = (delegate* unmanaged<VkInstance, VkDebugUtilsMessengerCreateInfoExt*, void*, VkDebugUtilsMessengerEXT*, VkResult>)VkLoader.Load(i, "vkCreateDebugUtilsMessengerEXT");
        DestroyDebugUtilsMessengerExt = (delegate* unmanaged<VkInstance, VkDebugUtilsMessengerEXT, void*, void>)VkLoader.Load(i, "vkDestroyDebugUtilsMessengerEXT");
    }

    private static nint Require(VkInstance instance, string name)
    {
        nint p = VkLoader.Load(instance, name);
        return p != 0 ? p : throw new VulkanException(VkResult.ErrorInitializationFailed, $"vkGetInstanceProcAddr({name})");
    }
}

/// <summary>Device-level functions, loaded with <c>vkGetDeviceProcAddr</c>.</summary>
internal sealed unsafe class VkDeviceApi
{
    public readonly delegate* unmanaged<VkDevice, void*, void> DestroyDevice;
    public readonly delegate* unmanaged<VkDevice, uint, uint, VkQueue*, void> GetDeviceQueue;
    public readonly delegate* unmanaged<VkDevice, VkResult> DeviceWaitIdle;
    public readonly delegate* unmanaged<VkQueue, uint, VkSubmitInfo*, VkFence, VkResult> QueueSubmit;
    public readonly delegate* unmanaged<VkDevice, VkCommandPoolCreateInfo*, void*, VkCommandPool*, VkResult> CreateCommandPool;
    public readonly delegate* unmanaged<VkDevice, VkCommandPool, void*, void> DestroyCommandPool;
    public readonly delegate* unmanaged<VkDevice, VkCommandBufferAllocateInfo*, VkCommandBuffer*, VkResult> AllocateCommandBuffers;
    public readonly delegate* unmanaged<VkDevice, VkCommandPool, uint, VkCommandBuffer*, void> FreeCommandBuffers;
    public readonly delegate* unmanaged<VkCommandBuffer, VkCommandBufferBeginInfo*, VkResult> BeginCommandBuffer;
    public readonly delegate* unmanaged<VkCommandBuffer, VkResult> EndCommandBuffer;
    public readonly delegate* unmanaged<VkCommandBuffer, uint, VkResult> ResetCommandBuffer;
    public readonly delegate* unmanaged<VkDevice, VkFenceCreateInfo*, void*, VkFence*, VkResult> CreateFence;
    public readonly delegate* unmanaged<VkDevice, VkFence, void*, void> DestroyFence;
    public readonly delegate* unmanaged<VkDevice, uint, VkFence*, uint, ulong, VkResult> WaitForFences;
    public readonly delegate* unmanaged<VkDevice, uint, VkFence*, VkResult> ResetFences;
    public readonly delegate* unmanaged<VkDevice, VkSemaphoreCreateInfo*, void*, VkSemaphore*, VkResult> CreateSemaphore;
    public readonly delegate* unmanaged<VkDevice, VkSemaphore, void*, void> DestroySemaphore;
    public readonly delegate* unmanaged<VkDevice, VkBufferCreateInfo*, void*, VkBuffer*, VkResult> CreateBuffer;
    public readonly delegate* unmanaged<VkDevice, VkBuffer, void*, void> DestroyBuffer;
    public readonly delegate* unmanaged<VkDevice, VkBuffer, VkMemoryRequirements*, void> GetBufferMemoryRequirements;
    public readonly delegate* unmanaged<VkDevice, VkMemoryAllocateInfo*, void*, VkDeviceMemory*, VkResult> AllocateMemory;
    public readonly delegate* unmanaged<VkDevice, VkDeviceMemory, void*, void> FreeMemory;
    public readonly delegate* unmanaged<VkDevice, VkBuffer, VkDeviceMemory, ulong, VkResult> BindBufferMemory;
    public readonly delegate* unmanaged<VkDevice, VkDeviceMemory, ulong, ulong, uint, void**, VkResult> MapMemory;
    public readonly delegate* unmanaged<VkDevice, VkDeviceMemory, void> UnmapMemory;
    public readonly delegate* unmanaged<VkDevice, VkImageCreateInfo*, void*, VkImage*, VkResult> CreateImage;
    public readonly delegate* unmanaged<VkDevice, VkImage, void*, void> DestroyImage;
    public readonly delegate* unmanaged<VkDevice, VkImage, VkMemoryRequirements*, void> GetImageMemoryRequirements;
    public readonly delegate* unmanaged<VkDevice, VkImage, VkDeviceMemory, ulong, VkResult> BindImageMemory;
    public readonly delegate* unmanaged<VkDevice, VkImageViewCreateInfo*, void*, VkImageView*, VkResult> CreateImageView;
    public readonly delegate* unmanaged<VkDevice, VkImageView, void*, void> DestroyImageView;
    public readonly delegate* unmanaged<VkDevice, VkSamplerCreateInfo*, void*, VkSampler*, VkResult> CreateSampler;
    public readonly delegate* unmanaged<VkDevice, VkSampler, void*, void> DestroySampler;
    public readonly delegate* unmanaged<VkDevice, VkShaderModuleCreateInfo*, void*, VkShaderModule*, VkResult> CreateShaderModule;
    public readonly delegate* unmanaged<VkDevice, VkShaderModule, void*, void> DestroyShaderModule;
    public readonly delegate* unmanaged<VkDevice, VkDescriptorSetLayoutCreateInfo*, void*, VkDescriptorSetLayout*, VkResult> CreateDescriptorSetLayout;
    public readonly delegate* unmanaged<VkDevice, VkDescriptorSetLayout, void*, void> DestroyDescriptorSetLayout;
    public readonly delegate* unmanaged<VkDevice, VkPipelineLayoutCreateInfo*, void*, VkPipelineLayout*, VkResult> CreatePipelineLayout;
    public readonly delegate* unmanaged<VkDevice, VkPipelineLayout, void*, void> DestroyPipelineLayout;
    public readonly delegate* unmanaged<VkDevice, ulong, uint, VkGraphicsPipelineCreateInfo*, void*, VkPipeline*, VkResult> CreateGraphicsPipelines;
    public readonly delegate* unmanaged<VkDevice, VkPipeline, void*, void> DestroyPipeline;
    public readonly delegate* unmanaged<VkDevice, VkDescriptorPoolCreateInfo*, void*, VkDescriptorPool*, VkResult> CreateDescriptorPool;
    public readonly delegate* unmanaged<VkDevice, VkDescriptorPool, void*, void> DestroyDescriptorPool;
    public readonly delegate* unmanaged<VkDevice, VkDescriptorSetAllocateInfo*, VkDescriptorSet*, VkResult> AllocateDescriptorSets;
    public readonly delegate* unmanaged<VkDevice, VkDescriptorPool, uint, VkDescriptorSet*, VkResult> FreeDescriptorSets;
    public readonly delegate* unmanaged<VkDevice, uint, VkWriteDescriptorSet*, uint, void*, void> UpdateDescriptorSets;
    public readonly delegate* unmanaged<VkDevice, VkRenderPassCreateInfo*, void*, VkRenderPass*, VkResult> CreateRenderPass;
    public readonly delegate* unmanaged<VkDevice, VkRenderPass, void*, void> DestroyRenderPass;
    public readonly delegate* unmanaged<VkDevice, VkFramebufferCreateInfo*, void*, VkFramebuffer*, VkResult> CreateFramebuffer;
    public readonly delegate* unmanaged<VkDevice, VkFramebuffer, void*, void> DestroyFramebuffer;
    public readonly delegate* unmanaged<VkCommandBuffer, VkRenderPassBeginInfo*, uint, void> CmdBeginRenderPass;
    public readonly delegate* unmanaged<VkCommandBuffer, void> CmdEndRenderPass;
    public readonly delegate* unmanaged<VkCommandBuffer, uint, VkPipeline, void> CmdBindPipeline;
    public readonly delegate* unmanaged<VkCommandBuffer, uint, VkPipelineLayout, uint, uint, VkDescriptorSet*, uint, uint*, void> CmdBindDescriptorSets;
    public readonly delegate* unmanaged<VkCommandBuffer, VkPipelineLayout, VkShaderStageFlags, uint, uint, void*, void> CmdPushConstants;
    public readonly delegate* unmanaged<VkCommandBuffer, uint, uint, VkViewport*, void> CmdSetViewport;
    public readonly delegate* unmanaged<VkCommandBuffer, uint, uint, VkRect2D*, void> CmdSetScissor;
    public readonly delegate* unmanaged<VkCommandBuffer, uint, uint, uint, uint, void> CmdDraw;
    public readonly delegate* unmanaged<VkCommandBuffer, VkBuffer, VkImage, VkImageLayout, uint, VkBufferImageCopy*, void> CmdCopyBufferToImage;
    public readonly delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkBuffer, uint, VkBufferImageCopy*, void> CmdCopyImageToBuffer;
    public readonly delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkClearColorValue*, uint, VkImageSubresourceRange*, void> CmdClearColorImage;
    public readonly delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkImage, VkImageLayout, uint, VkImageCopy*, void> CmdCopyImage;
    public readonly delegate* unmanaged<VkCommandBuffer, uint, VkClearAttachment*, uint, VkClearRect*, void> CmdClearAttachments;
    public readonly delegate* unmanaged<VkCommandBuffer, VkPipelineStageFlags, VkPipelineStageFlags, uint, uint, VkMemoryBarrier*, uint, void*, uint, VkImageMemoryBarrier*, void> CmdPipelineBarrier;
    public readonly delegate* unmanaged<VkDevice, VkSwapchainCreateInfoKhr*, void*, VkSwapchainKHR*, VkResult> CreateSwapchainKhr;
    public readonly delegate* unmanaged<VkDevice, VkSwapchainKHR, void*, void> DestroySwapchainKhr;
    public readonly delegate* unmanaged<VkDevice, VkSwapchainKHR, uint*, VkImage*, VkResult> GetSwapchainImagesKhr;
    public readonly delegate* unmanaged<VkDevice, VkSwapchainKHR, ulong, VkSemaphore, VkFence, uint*, VkResult> AcquireNextImageKhr;
    public readonly delegate* unmanaged<VkQueue, VkPresentInfoKhr*, VkResult> QueuePresentKhr;

    public VkDeviceApi(VkInstanceApi instance, VkDevice device)
    {
        nint Load(string name, bool required = true)
        {
            Span<byte> utf8 = stackalloc byte[128];
            int length = Encoding.ASCII.GetBytes(name, utf8);
            utf8[length] = 0;
            nint p;
            fixed (byte* n = utf8)
            {
                // SAFETY: n is a NUL-terminated name valid for the call; device is live.
                p = instance.GetDeviceProcAddr(device, n);
            }
            return p != 0 || !required ? p : throw new VulkanException(VkResult.ErrorInitializationFailed, $"vkGetDeviceProcAddr({name})");
        }

        DestroyDevice = (delegate* unmanaged<VkDevice, void*, void>)Load("vkDestroyDevice");
        GetDeviceQueue = (delegate* unmanaged<VkDevice, uint, uint, VkQueue*, void>)Load("vkGetDeviceQueue");
        DeviceWaitIdle = (delegate* unmanaged<VkDevice, VkResult>)Load("vkDeviceWaitIdle");
        QueueSubmit = (delegate* unmanaged<VkQueue, uint, VkSubmitInfo*, VkFence, VkResult>)Load("vkQueueSubmit");
        CreateCommandPool = (delegate* unmanaged<VkDevice, VkCommandPoolCreateInfo*, void*, VkCommandPool*, VkResult>)Load("vkCreateCommandPool");
        DestroyCommandPool = (delegate* unmanaged<VkDevice, VkCommandPool, void*, void>)Load("vkDestroyCommandPool");
        AllocateCommandBuffers = (delegate* unmanaged<VkDevice, VkCommandBufferAllocateInfo*, VkCommandBuffer*, VkResult>)Load("vkAllocateCommandBuffers");
        FreeCommandBuffers = (delegate* unmanaged<VkDevice, VkCommandPool, uint, VkCommandBuffer*, void>)Load("vkFreeCommandBuffers");
        BeginCommandBuffer = (delegate* unmanaged<VkCommandBuffer, VkCommandBufferBeginInfo*, VkResult>)Load("vkBeginCommandBuffer");
        EndCommandBuffer = (delegate* unmanaged<VkCommandBuffer, VkResult>)Load("vkEndCommandBuffer");
        ResetCommandBuffer = (delegate* unmanaged<VkCommandBuffer, uint, VkResult>)Load("vkResetCommandBuffer");
        CreateFence = (delegate* unmanaged<VkDevice, VkFenceCreateInfo*, void*, VkFence*, VkResult>)Load("vkCreateFence");
        DestroyFence = (delegate* unmanaged<VkDevice, VkFence, void*, void>)Load("vkDestroyFence");
        WaitForFences = (delegate* unmanaged<VkDevice, uint, VkFence*, uint, ulong, VkResult>)Load("vkWaitForFences");
        ResetFences = (delegate* unmanaged<VkDevice, uint, VkFence*, VkResult>)Load("vkResetFences");
        CreateSemaphore = (delegate* unmanaged<VkDevice, VkSemaphoreCreateInfo*, void*, VkSemaphore*, VkResult>)Load("vkCreateSemaphore");
        DestroySemaphore = (delegate* unmanaged<VkDevice, VkSemaphore, void*, void>)Load("vkDestroySemaphore");
        CreateBuffer = (delegate* unmanaged<VkDevice, VkBufferCreateInfo*, void*, VkBuffer*, VkResult>)Load("vkCreateBuffer");
        DestroyBuffer = (delegate* unmanaged<VkDevice, VkBuffer, void*, void>)Load("vkDestroyBuffer");
        GetBufferMemoryRequirements = (delegate* unmanaged<VkDevice, VkBuffer, VkMemoryRequirements*, void>)Load("vkGetBufferMemoryRequirements");
        AllocateMemory = (delegate* unmanaged<VkDevice, VkMemoryAllocateInfo*, void*, VkDeviceMemory*, VkResult>)Load("vkAllocateMemory");
        FreeMemory = (delegate* unmanaged<VkDevice, VkDeviceMemory, void*, void>)Load("vkFreeMemory");
        BindBufferMemory = (delegate* unmanaged<VkDevice, VkBuffer, VkDeviceMemory, ulong, VkResult>)Load("vkBindBufferMemory");
        MapMemory = (delegate* unmanaged<VkDevice, VkDeviceMemory, ulong, ulong, uint, void**, VkResult>)Load("vkMapMemory");
        UnmapMemory = (delegate* unmanaged<VkDevice, VkDeviceMemory, void>)Load("vkUnmapMemory");
        CreateImage = (delegate* unmanaged<VkDevice, VkImageCreateInfo*, void*, VkImage*, VkResult>)Load("vkCreateImage");
        DestroyImage = (delegate* unmanaged<VkDevice, VkImage, void*, void>)Load("vkDestroyImage");
        GetImageMemoryRequirements = (delegate* unmanaged<VkDevice, VkImage, VkMemoryRequirements*, void>)Load("vkGetImageMemoryRequirements");
        BindImageMemory = (delegate* unmanaged<VkDevice, VkImage, VkDeviceMemory, ulong, VkResult>)Load("vkBindImageMemory");
        CreateImageView = (delegate* unmanaged<VkDevice, VkImageViewCreateInfo*, void*, VkImageView*, VkResult>)Load("vkCreateImageView");
        DestroyImageView = (delegate* unmanaged<VkDevice, VkImageView, void*, void>)Load("vkDestroyImageView");
        CreateSampler = (delegate* unmanaged<VkDevice, VkSamplerCreateInfo*, void*, VkSampler*, VkResult>)Load("vkCreateSampler");
        DestroySampler = (delegate* unmanaged<VkDevice, VkSampler, void*, void>)Load("vkDestroySampler");
        CreateShaderModule = (delegate* unmanaged<VkDevice, VkShaderModuleCreateInfo*, void*, VkShaderModule*, VkResult>)Load("vkCreateShaderModule");
        DestroyShaderModule = (delegate* unmanaged<VkDevice, VkShaderModule, void*, void>)Load("vkDestroyShaderModule");
        CreateDescriptorSetLayout = (delegate* unmanaged<VkDevice, VkDescriptorSetLayoutCreateInfo*, void*, VkDescriptorSetLayout*, VkResult>)Load("vkCreateDescriptorSetLayout");
        DestroyDescriptorSetLayout = (delegate* unmanaged<VkDevice, VkDescriptorSetLayout, void*, void>)Load("vkDestroyDescriptorSetLayout");
        CreatePipelineLayout = (delegate* unmanaged<VkDevice, VkPipelineLayoutCreateInfo*, void*, VkPipelineLayout*, VkResult>)Load("vkCreatePipelineLayout");
        DestroyPipelineLayout = (delegate* unmanaged<VkDevice, VkPipelineLayout, void*, void>)Load("vkDestroyPipelineLayout");
        CreateGraphicsPipelines = (delegate* unmanaged<VkDevice, ulong, uint, VkGraphicsPipelineCreateInfo*, void*, VkPipeline*, VkResult>)Load("vkCreateGraphicsPipelines");
        DestroyPipeline = (delegate* unmanaged<VkDevice, VkPipeline, void*, void>)Load("vkDestroyPipeline");
        CreateDescriptorPool = (delegate* unmanaged<VkDevice, VkDescriptorPoolCreateInfo*, void*, VkDescriptorPool*, VkResult>)Load("vkCreateDescriptorPool");
        DestroyDescriptorPool = (delegate* unmanaged<VkDevice, VkDescriptorPool, void*, void>)Load("vkDestroyDescriptorPool");
        AllocateDescriptorSets = (delegate* unmanaged<VkDevice, VkDescriptorSetAllocateInfo*, VkDescriptorSet*, VkResult>)Load("vkAllocateDescriptorSets");
        FreeDescriptorSets = (delegate* unmanaged<VkDevice, VkDescriptorPool, uint, VkDescriptorSet*, VkResult>)Load("vkFreeDescriptorSets");
        UpdateDescriptorSets = (delegate* unmanaged<VkDevice, uint, VkWriteDescriptorSet*, uint, void*, void>)Load("vkUpdateDescriptorSets");
        CreateRenderPass = (delegate* unmanaged<VkDevice, VkRenderPassCreateInfo*, void*, VkRenderPass*, VkResult>)Load("vkCreateRenderPass");
        DestroyRenderPass = (delegate* unmanaged<VkDevice, VkRenderPass, void*, void>)Load("vkDestroyRenderPass");
        CreateFramebuffer = (delegate* unmanaged<VkDevice, VkFramebufferCreateInfo*, void*, VkFramebuffer*, VkResult>)Load("vkCreateFramebuffer");
        DestroyFramebuffer = (delegate* unmanaged<VkDevice, VkFramebuffer, void*, void>)Load("vkDestroyFramebuffer");
        CmdBeginRenderPass = (delegate* unmanaged<VkCommandBuffer, VkRenderPassBeginInfo*, uint, void>)Load("vkCmdBeginRenderPass");
        CmdEndRenderPass = (delegate* unmanaged<VkCommandBuffer, void>)Load("vkCmdEndRenderPass");
        CmdBindPipeline = (delegate* unmanaged<VkCommandBuffer, uint, VkPipeline, void>)Load("vkCmdBindPipeline");
        CmdBindDescriptorSets = (delegate* unmanaged<VkCommandBuffer, uint, VkPipelineLayout, uint, uint, VkDescriptorSet*, uint, uint*, void>)Load("vkCmdBindDescriptorSets");
        CmdPushConstants = (delegate* unmanaged<VkCommandBuffer, VkPipelineLayout, VkShaderStageFlags, uint, uint, void*, void>)Load("vkCmdPushConstants");
        CmdSetViewport = (delegate* unmanaged<VkCommandBuffer, uint, uint, VkViewport*, void>)Load("vkCmdSetViewport");
        CmdSetScissor = (delegate* unmanaged<VkCommandBuffer, uint, uint, VkRect2D*, void>)Load("vkCmdSetScissor");
        CmdDraw = (delegate* unmanaged<VkCommandBuffer, uint, uint, uint, uint, void>)Load("vkCmdDraw");
        CmdCopyBufferToImage = (delegate* unmanaged<VkCommandBuffer, VkBuffer, VkImage, VkImageLayout, uint, VkBufferImageCopy*, void>)Load("vkCmdCopyBufferToImage");
        CmdCopyImageToBuffer = (delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkBuffer, uint, VkBufferImageCopy*, void>)Load("vkCmdCopyImageToBuffer");
        CmdClearColorImage = (delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkClearColorValue*, uint, VkImageSubresourceRange*, void>)Load("vkCmdClearColorImage");
        CmdCopyImage = (delegate* unmanaged<VkCommandBuffer, VkImage, VkImageLayout, VkImage, VkImageLayout, uint, VkImageCopy*, void>)Load("vkCmdCopyImage");
        CmdClearAttachments = (delegate* unmanaged<VkCommandBuffer, uint, VkClearAttachment*, uint, VkClearRect*, void>)Load("vkCmdClearAttachments");
        CmdPipelineBarrier = (delegate* unmanaged<VkCommandBuffer, VkPipelineStageFlags, VkPipelineStageFlags, uint, uint, VkMemoryBarrier*, uint, void*, uint, VkImageMemoryBarrier*, void>)Load("vkCmdPipelineBarrier");
        CreateSwapchainKhr = (delegate* unmanaged<VkDevice, VkSwapchainCreateInfoKhr*, void*, VkSwapchainKHR*, VkResult>)Load("vkCreateSwapchainKHR", required: false);
        DestroySwapchainKhr = (delegate* unmanaged<VkDevice, VkSwapchainKHR, void*, void>)Load("vkDestroySwapchainKHR", required: false);
        GetSwapchainImagesKhr = (delegate* unmanaged<VkDevice, VkSwapchainKHR, uint*, VkImage*, VkResult>)Load("vkGetSwapchainImagesKHR", required: false);
        AcquireNextImageKhr = (delegate* unmanaged<VkDevice, VkSwapchainKHR, ulong, VkSemaphore, VkFence, uint*, VkResult>)Load("vkAcquireNextImageKHR", required: false);
        QueuePresentKhr = (delegate* unmanaged<VkQueue, VkPresentInfoKhr*, VkResult>)Load("vkQueuePresentKHR", required: false);
    }

    public bool HasSwapchain => CreateSwapchainKhr != null && QueuePresentKhr != null;
}
