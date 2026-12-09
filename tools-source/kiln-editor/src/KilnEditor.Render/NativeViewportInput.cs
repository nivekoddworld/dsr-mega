using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace KilnEditor.Render;

public enum NativeViewportGestureKind
{
    Orbit,
    Pan,
    Zoom,
}

/// <summary>
/// Reads orbit/pan/zoom gestures directly from the native child HWND. Avalonia's raw-input path
/// delivers the wheel to the viewport, but button presses are swallowed by the Win32 child window,
/// so the viewport subclasses its own window instead of relying on UI hit-testing.
/// </summary>
/// <remarks>All members are used on the UI thread, the thread that created the child window.</remarks>
public sealed class NativeViewportInput : IDisposable
{
    private const int GWLP_WNDPROC = -4;
    private const int HTCLIENT = 1;
    private const int VK_SHIFT = 0x10;

    private const uint WM_NCHITTEST = 0x0084;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_MBUTTONDOWN = 0x0207;
    private const uint WM_MBUTTONUP = 0x0208;
    private const uint WM_MOUSEWHEEL = 0x020A;
    private const uint WM_CAPTURECHANGED = 0x021D;
    private const uint WM_CANCELMODE = 0x001F;

    // The delegate must stay rooted for the lifetime of every hook.
    private static readonly WndProcDelegate SharedProc = WndProc;
    private static readonly Dictionary<IntPtr, NativeViewportInput> Hooks = new();

    private readonly IntPtr _handle;
    private readonly IntPtr _originalProc;
    private bool _dragging;
    private int _lastX;
    private int _lastY;
    private bool _disposed;

    private NativeViewportInput(IntPtr handle, IntPtr originalProc)
    {
        _handle = handle;
        _originalProc = originalProc;
    }

    /// <summary>Raised for each gesture; deltas are pixel deltas (or wheel notches for zoom).</summary>
    public event Action<NativeViewportGestureKind, float, float>? Gesture;

    public static NativeViewportInput Attach(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
            throw new ArgumentException("A valid child window handle is required.", nameof(handle));

        if (Hooks.TryGetValue(handle, out var existing))
            return existing;

        var original = SetWindowLongPtr(handle, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(SharedProc));
        if (original == IntPtr.Zero)
            throw new InvalidOperationException("Could not subclass the viewport window.");

        var hook = new NativeViewportInput(handle, original);
        Hooks[handle] = hook;
        return hook;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Hooks.Remove(_handle);
        if (_originalProc != IntPtr.Zero)
            SetWindowLongPtr(_handle, GWLP_WNDPROC, _originalProc);
    }

    private static IntPtr WndProc(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (!Hooks.TryGetValue(handle, out var hook))
            return CallWindowProc(IntPtr.Zero, handle, message, wParam, lParam);

        var (handled, result) = hook.HandleMessage(message, wParam, lParam);
        return handled ? result : CallWindowProc(hook._originalProc, handle, message, wParam, lParam);
    }

    private (bool Handled, IntPtr Result) HandleMessage(uint message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            // STATIC controls answer HTTRANSPARENT by default; make the swapchain window a normal
            // hit target so Windows sends it mouse button messages.
            case WM_NCHITTEST:
                return (true, (IntPtr)HTCLIENT);

            case WM_LBUTTONDOWN:
            case WM_RBUTTONDOWN:
            case WM_MBUTTONDOWN:
                _dragging = true;
                _lastX = LoWord(lParam);
                _lastY = HiWord(lParam);
                SetCapture(_handle);
                return (true, IntPtr.Zero);

            case WM_MOUSEMOVE when _dragging:
            {
                var x = LoWord(lParam);
                var y = HiWord(lParam);
                var deltaX = x - _lastX;
                var deltaY = y - _lastY;
                _lastX = x;
                _lastY = y;

                if (deltaX != 0 || deltaY != 0)
                {
                    var shift = (GetKeyState(VK_SHIFT) & 0x8000) != 0;
                    var rightDrag = (GetKeyState(0x02) & 0x8000) != 0 || (GetKeyState(0x04) & 0x8000) != 0;
                    var kind = shift || rightDrag ? NativeViewportGestureKind.Pan : NativeViewportGestureKind.Orbit;
                    Gesture?.Invoke(kind, deltaX, deltaY);
                }

                return (true, IntPtr.Zero);
            }

            case WM_LBUTTONUP:
            case WM_RBUTTONUP:
            case WM_MBUTTONUP:
                EndDrag();
                return (true, IntPtr.Zero);

            case WM_CAPTURECHANGED:
            case WM_CANCELMODE:
                EndDrag();
                return (false, IntPtr.Zero);

            case WM_MOUSEWHEEL:
            {
                var notches = (short)(wParam.ToInt64() >> 16) / 120f;
                Gesture?.Invoke(NativeViewportGestureKind.Zoom, 0f, notches);
                return (true, IntPtr.Zero);
            }

            default:
                return (false, IntPtr.Zero);
        }
    }

    private void EndDrag()
    {
        if (!_dragging)
            return;

        _dragging = false;
        ReleaseCapture();
    }

    private static int LoWord(IntPtr value) => unchecked((short)(value.ToInt64() & 0xFFFF));

    private static int HiWord(IntPtr value) => unchecked((short)((value.ToInt64() >> 16) & 0xFFFF));

    private delegate IntPtr WndProcDelegate(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr handle, int index, IntPtr newProc);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    private static extern IntPtr CallWindowProc(IntPtr previousProc, IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCapture(IntPtr handle);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int virtualKey);
}
