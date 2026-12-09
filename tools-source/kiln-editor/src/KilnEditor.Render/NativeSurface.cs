using System.ComponentModel;
using System.Runtime.InteropServices;

namespace KilnEditor.Render;

/// <summary>
/// Creates the plain Win32 child window that the GPU swapchain draws into. The Avalonia UI
/// returns this handle from its <c>NativeControlHost</c>; the renderer never touches UI types.
/// Windows only for v1 (the editor publishes win-x64).
/// </summary>
public static class NativeSurface
{
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_VISIBLE = 0x10000000;
    private const uint WS_CLIPSIBLINGS = 0x04000000;
    private const uint WS_CLIPCHILDREN = 0x02000000;
    private const uint WS_EX_NOACTIVATE = 0x08000000;



    private const string WindowClassName = "KilnEditorViewport";
    private static readonly IntPtr DarkBrush = CreateSolidBrush(0x121014);
    private static bool _classRegistered;

    /// <summary>Creates a non-activating child window under <paramref name="parentHandle"/>.</summary>
    public static IntPtr CreateChildWindow(IntPtr parentHandle)
    {
        if (parentHandle == IntPtr.Zero)
            throw new ArgumentException("A valid parent window handle is required.", nameof(parentHandle));

        RegisterClass();

        var width = 1;
        var height = 1;
        if (GetClientRect(parentHandle, out var clientRect))
        {
            width = Math.Max(1, clientRect.Right - clientRect.Left);
            height = Math.Max(1, clientRect.Bottom - clientRect.Top);
        }

        // Mouse messages are handled directly on this child by NativeViewportInput; it must be
        // hit-testable so button presses and drags are delivered here.
        var handle = CreateWindowExW(
            WS_EX_NOACTIVATE,
            WindowClassName,
            string.Empty,
            WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS | WS_CLIPCHILDREN,
            0,
            0,
            width,
            height,
            parentHandle,
            IntPtr.Zero,
            GetModuleHandleW(null),
            IntPtr.Zero);

        if (handle == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, "Could not create the viewport child window (error " + error + ").");
        }

        return handle;
    }

    public static void DestroyChildWindow(IntPtr childHandle)
    {
        if (childHandle == IntPtr.Zero || !IsWindow(childHandle))
            return;

        DestroyWindow(childHandle);
    }

    /// <summary>Returns the child window's current client size in physical pixels.</summary>
    public static (int Width, int Height) GetClientSize(IntPtr childHandle)
    {
        if (childHandle == IntPtr.Zero || !IsWindow(childHandle) ||
            !GetClientRect(childHandle, out var rect))
            return (0, 0);

        return (rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    /// <summary>
    /// Returns the child window's current position relative to its parent's client area.
    /// Avalonia's NativeControlHost owns placement; reading the real HWND rect avoids the stale
    /// bounds that make the swapchain paint over adjacent docks while a splitter is dragged.
    /// </summary>
    public static (int X, int Y) GetChildPosition(IntPtr childHandle, IntPtr parentHandle)
    {
        if (childHandle == IntPtr.Zero || parentHandle == IntPtr.Zero ||
            !IsWindow(childHandle) || !IsWindow(parentHandle))
            return (0, 0);

        var origin = new NativePoint { X = 0, Y = 0 };
        if (!GetWindowRect(childHandle, out var child) || !ClientToScreen(parentHandle, ref origin))
            return (0, 0);

        return (child.Left - origin.X, child.Top - origin.Y);
    }

    /// <summary>
    /// Places the child window inside its parent. Avalonia normally does this through
    /// NativeControlHost, but doing it explicitly as well makes the swapchain track the viewport
    /// slot even when the host does not get an arrange pass before the renderer starts.
    /// </summary>
    /// <param name="screenX">Control's top-left X in screen coordinates.</param>
    /// <param name="screenY">Control's top-left Y in screen coordinates.</param>
    public static void PositionChildWindow(
        IntPtr childHandle, IntPtr parentHandle, double screenX, double screenY, int width, int height)
    {
        if (childHandle == IntPtr.Zero || parentHandle == IntPtr.Zero || !IsWindow(childHandle))
            return;

        var origin = new NativePoint { X = 0, Y = 0 };
        if (!ClientToScreen(parentHandle, ref origin))
            return;

        var x = (int)Math.Round(screenX - origin.X);
        var y = (int)Math.Round(screenY - origin.Y);
        SetWindowPos(
            childHandle,
            IntPtr.Zero,
            x,
            y,
            Math.Max(1, width),
            Math.Max(1, height),
            SWP_NOZORDER | SWP_NOACTIVATE);
    }

    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0008;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private static void RegisterClass()
    {
        if (_classRegistered)
            return;

        var wc = new WindowClass
        {
            Style = 0,
            WindowProc = DefWindowProc,
            Instance = GetModuleHandleW(null),
            Background = DarkBrush,
            ClassName = WindowClassName,
        };

        if (RegisterClassW(ref wc) == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            // ERROR_CLASS_ALREADY_EXISTS is harmless (another instance registered it).
            if (error != 1410)
                throw new Win32Exception(error, "Could not register the viewport window class.");
        }

        _classRegistered = true;
    }

    private delegate IntPtr WindowProcDelegate(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public WindowProcDelegate WindowProc;
        public int ClassExtra;
        public int WindowExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public string MenuName;
        public string ClassName;
    }

    [DllImport("user32.dll", EntryPoint = "RegisterClassW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterClassW(ref WindowClass windowClass);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProc(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint color);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint extendedStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parentHandle,
        IntPtr menuHandle,
        IntPtr instanceHandle,
        IntPtr parameter);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr windowHandle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr windowHandle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr windowHandle, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr windowHandle, out Rect rect);



    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr windowHandle, ref NativePoint point);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr windowHandle,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);
}
