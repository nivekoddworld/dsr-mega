using System.Runtime.InteropServices;
using Veldrid;

namespace KilnEditor.Render.Vulkan;

/// <summary>Best-effort adapter naming for the status bar (Veldrid 4.8 does not expose it).</summary>
internal static class AdapterProbe
{
    public static string? TryGetName(GraphicsDevice device)
    {
        try
        {
            return device.BackendType switch
            {
                GraphicsBackend.Vulkan => GetVulkanName(device.GetVulkanInfo().PhysicalDevice),
                GraphicsBackend.Direct3D11 => GetD3D11Name(device.GetD3D11Info().Adapter),
                _ => null,
            };
        }
        catch
        {
            // Adapter naming is cosmetic; never fail device creation over it.
            return null;
        }
    }

    private static string? GetVulkanName(IntPtr physicalDevice)
    {
        if (physicalDevice == IntPtr.Zero)
            return null;

        if (!NativeLibrary.TryLoad("vulkan-1.dll", out var handle))
            return null;

        try
        {
            if (!NativeLibrary.TryGetExport(handle, "vkGetPhysicalDeviceProperties", out var export))
                return null;

            var getProperties = Marshal.GetDelegateForFunctionPointer<GetPhysicalDeviceProperties>(export);
            var buffer = Marshal.AllocHGlobal(1024);
            try
            {
                // VkPhysicalDeviceProperties: 4 apiVersion + 4 driverVersion + 4 vendorID +
                // 4 deviceID + 4 deviceType, then char deviceName[256].
                getProperties(physicalDevice, buffer);
                var name = Marshal.PtrToStringUTF8(buffer + 20);
                return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    private static string? GetD3D11Name(IntPtr adapter)
    {
        if (adapter == IntPtr.Zero)
            return null;

        // IDXGIAdapter::GetDesc is the 9th entry (index 8) of the COM vtable.
        var vtable = Marshal.ReadIntPtr(adapter);
        var getDescPointer = Marshal.ReadIntPtr(vtable, 8 * IntPtr.Size);
        if (getDescPointer == IntPtr.Zero)
            return null;

        var getDesc = Marshal.GetDelegateForFunctionPointer<DxgiGetDesc>(getDescPointer);
        var desc = Marshal.AllocHGlobal(512);
        try
        {
            if (getDesc(adapter, desc) != 0)
                return null;

            var name = Marshal.PtrToStringUni(desc);
            return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        }
        finally
        {
            Marshal.FreeHGlobal(desc);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void GetPhysicalDeviceProperties(IntPtr physicalDevice, IntPtr properties);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int DxgiGetDesc(IntPtr adapter, IntPtr description);
}
