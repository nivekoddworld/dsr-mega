using System.Runtime.InteropServices;
using Veldrid;

namespace KilnEditor.Render.Vulkan;

internal sealed class DeviceCreationResult
{
    public DeviceCreationResult(GraphicsDevice device, RenderBackend backend, string description)
    {
        Device = device;
        Backend = backend;
        Description = description;
    }

    public GraphicsDevice Device { get; }

    public RenderBackend Backend { get; }

    public string Description { get; }
}

/// <summary>
/// Creates the Veldrid device: Vulkan first, Direct3D 11 when Vulkan is unavailable. The chosen
/// backend is reported back so the UI can show it.
/// </summary>
internal static class GraphicsDeviceFactory
{
    public static GraphicsDeviceOptions CreateOptions(bool withSwapchainDepth)
    {
        // PreferDepthRangeZeroToOne keeps Vulkan's clip-space Y direction identical to D3D11, so
        // the same projection renders the same image on both backends.
        return new GraphicsDeviceOptions(
            debug: false,
            swapchainDepthFormat: withSwapchainDepth ? PixelFormat.D32_Float_S8_UInt : null,
            // The UI timer already paces rendering. Blocking on vsync here halves the frame rate
            // on 60 Hz displays (16 ms timer + 16.7 ms present = every other refresh).
            syncToVerticalBlank: false,
            resourceBindingModel: ResourceBindingModel.Improved,
            preferStandardClipSpaceYDirection: true,
            preferDepthRangeZeroToOne: true);
    }

    public static SwapchainDescription CreateSwapchainDescription(IntPtr windowHandle, int width, int height) =>
        new(
            SwapchainSource.CreateWin32(windowHandle, GetModuleHandleW(null)),
            (uint)Math.Max(1, width),
            (uint)Math.Max(1, height),
            PixelFormat.D32_Float_S8_UInt,
            syncToVerticalBlank: false,
            colorSrgb: false);

    public static DeviceCreationResult CreateWithSwapchain(IntPtr windowHandle, int width, int height, Action<string> log)
    {
        var options = CreateOptions(withSwapchainDepth: true);
        var description = CreateSwapchainDescription(windowHandle, width, height);

        Exception? vulkanError = null;
        try
        {
            var device = GraphicsDevice.CreateVulkan(options, description);
            log($"Vulkan device created ({AdapterProbe.TryGetName(device) ?? "adapter name unavailable"}).");
            return new DeviceCreationResult(device, RenderBackend.Vulkan, Describe(RenderBackend.Vulkan, device));
        }
        catch (Exception ex)
        {
            vulkanError = ex;
            log("Vulkan swapchain device failed: " + Flatten(ex) + " Falling back to Direct3D 11.");
        }

        try
        {
            var device = GraphicsDevice.CreateD3D11(options, description);
            log($"Direct3D 11 device created ({AdapterProbe.TryGetName(device) ?? "adapter name unavailable"}).");
            return new DeviceCreationResult(device, RenderBackend.Direct3D11, Describe(RenderBackend.Direct3D11, device));
        }
        catch (Exception d3dError)
        {
            throw new InvalidOperationException(
                "Could not create a GPU device for the viewport. " +
                "Vulkan: " + Flatten(vulkanError!) + " Direct3D 11: " + Flatten(d3dError),
                new AggregateException(vulkanError!, d3dError));
        }
    }

    /// <summary>No swapchain: used by the offscreen self-test.</summary>
    public static DeviceCreationResult CreateOffscreen(bool preferVulkan, Action<string> log)
    {
        var options = CreateOptions(withSwapchainDepth: false);
        Exception? vulkanError = null;

        if (preferVulkan)
        {
            try
            {
                var device = GraphicsDevice.CreateVulkan(options);
                return new DeviceCreationResult(device, RenderBackend.Vulkan, Describe(RenderBackend.Vulkan, device));
            }
            catch (Exception ex)
            {
                vulkanError = ex;
                log("Vulkan offscreen device failed: " + Flatten(ex) + " Falling back to Direct3D 11.");
            }
        }

        try
        {
            var device = GraphicsDevice.CreateD3D11(options);
            return new DeviceCreationResult(device, RenderBackend.Direct3D11, Describe(RenderBackend.Direct3D11, device));
        }
        catch (Exception d3dError)
        {
            var prefix = vulkanError == null ? string.Empty : "Vulkan: " + Flatten(vulkanError) + " ";
            throw new InvalidOperationException(
                "Could not create an offscreen GPU device. " + prefix + "Direct3D 11: " + Flatten(d3dError),
                vulkanError == null ? d3dError : new AggregateException(vulkanError, d3dError));
        }
    }

    public static string Describe(RenderBackend backend, GraphicsDevice device)
    {
        var backendName = backend switch
        {
            RenderBackend.Vulkan => "Vulkan",
            RenderBackend.Direct3D11 => "Direct3D 11",
            RenderBackend.OpenGL => "OpenGL",
            _ => backend.ToString(),
        };

        var adapter = AdapterProbe.TryGetName(device);
        return string.IsNullOrWhiteSpace(adapter) ? backendName : backendName + " \u2014 " + adapter;
    }

    public static string Flatten(Exception exception)
    {
        var message = exception.GetType().Name + ": " + exception.Message;
        if (exception.InnerException != null)
            message += " -> " + Flatten(exception.InnerException);
        return message.Replace("\r", " ").Replace("\n", " ");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);
}
