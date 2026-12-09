using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KilnEditor.Render;

namespace KilnEditor.Views;

public enum ViewportGestureKind
{
    Orbit,
    Pan,
    Zoom,
}

public sealed class ViewportGestureEventArgs : EventArgs
{
    public ViewportGestureEventArgs(ViewportGestureKind kind, float deltaX, float deltaY)
    {
        Kind = kind;
        DeltaX = deltaX;
        DeltaY = deltaY;
    }

    public ViewportGestureKind Kind { get; }

    public float DeltaX { get; }

    public float DeltaY { get; }
}

public sealed class ViewportReadyEventArgs : EventArgs
{
    public ViewportReadyEventArgs(IntPtr windowHandle, int width, int height)
    {
        WindowHandle = windowHandle;
        Width = width;
        Height = height;
    }

    public IntPtr WindowHandle { get; }

    public int Width { get; }

    public int Height { get; }
}

public sealed class ViewportFailureEventArgs : EventArgs
{
    public ViewportFailureEventArgs(Exception exception) => Exception = exception;

    public Exception Exception { get; }
}

/// <summary>
/// Slot for the renderer's Win32 child window. The native child is input-transparent by design:
/// Avalonia keeps pointer input here and raises <see cref="Gesture"/> for orbit/pan/zoom.
/// </summary>
public sealed class ViewportControl : NativeControlHost
{
    private enum GestureMode
    {
        None,
        Orbit,
        Pan,
    }

    private IntPtr _childWindow;
    private IntPtr _parentHandle;
    private NativeViewportInput? _input;
    private int _lastWidth = -1;
    private int _lastHeight = -1;
    private bool _ownsChildWindow;
    private GestureMode _gesture;
    private Point _lastPointerPosition;

    public ViewportControl()
    {
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        LayoutUpdated += OnLayoutUpdated;
    }

    /// <summary>Raised after the child window exists and has been parented (posted to the UI thread).</summary>
    public event EventHandler<ViewportReadyEventArgs>? Ready;

    /// <summary>Raised when the child window could not be created; the shell shows an overlay.</summary>
    public event EventHandler<ViewportFailureEventArgs>? Failed;

    /// <summary>Raised when the control leaves the visual tree so the renderer can be disposed.</summary>
    public event EventHandler? HostDetached;

    /// <summary>Raised for orbit/pan/zoom gestures; the view model forwards them to the renderer.</summary>
    public event EventHandler<ViewportGestureEventArgs>? Gesture;

    /// <summary>Raised when the hosted area changes size while a child window is alive.</summary>
    public event EventHandler<ViewportReadyEventArgs>? Resized;

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        try
        {
            _parentHandle = parent.Handle;
            _childWindow = NativeSurface.CreateChildWindow(_parentHandle);
            _ownsChildWindow = _childWindow != IntPtr.Zero;
            if (_ownsChildWindow)
            {
                _input = NativeViewportInput.Attach(_childWindow);
                _input.Gesture += OnNativeGesture;
            }

            var handle = new PlatformHandle(_childWindow, "HWND");

            // Bounds are still 0x0 here (layout has not run yet), so never capture them. Read
            // them on the next dispatcher turn, after the host has parented the child and the
            // first arrange pass has produced a real size.
            Dispatcher.UIThread.Post(() =>
            {
                if (!_ownsChildWindow)
                    return;

                var (width, height) = GetViewportSize();
                _lastWidth = width;
                _lastHeight = height;
                Ready?.Invoke(this, new ViewportReadyEventArgs(_childWindow, width, height));
            });

            return handle;
        }
        catch (Exception ex)
        {
            // A missing renderer must never crash the shell; report and stand down.
            _childWindow = IntPtr.Zero;
            _ownsChildWindow = false;
            Dispatcher.UIThread.Post(() => Failed?.Invoke(this, new ViewportFailureEventArgs(ex)));

            // A zero HWND is tolerated by the Win32 attachment (SetParent/MoveWindow are no-ops).
            return new PlatformHandle(IntPtr.Zero, "HWND");
        }
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        var childWindow = _childWindow;
        var owned = _ownsChildWindow;
        var input = _input;
        _childWindow = IntPtr.Zero;
        _parentHandle = IntPtr.Zero;
        _input = null;
        _ownsChildWindow = false;

        if (input is not null)
        {
            input.Gesture -= OnNativeGesture;
            input.Dispose();
        }

        if (!owned || childWindow == IntPtr.Zero)
            return;

        try
        {
            NativeSurface.DestroyChildWindow(childWindow);
        }
        catch
        {
            // NativeSurface owns the window; teardown failures are not fatal here.
        }

        // Intentionally not calling base: the child window is owned by NativeSurface, not by
        // Avalonia's default destroyable handle implementation.
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        LayoutUpdated -= OnLayoutUpdated;

        // Let the shell dispose the renderer before the child window is destroyed.
        HostDetached?.Invoke(this, EventArgs.Empty);
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>
    /// Announces the final size on every layout pass. This closes the gap where the first real
    /// bounds arrive before the renderer is attached and the resize is otherwise discarded.
    /// </summary>
    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (!_ownsChildWindow)
            return;

        AnnounceSize();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property != BoundsProperty || !_ownsChildWindow)
            return;

        AnnounceSize();
    }

    /// <summary>Announces a resize only when the physical size actually changed.</summary>
    private void AnnounceSize()
    {
        var (width, height) = GetViewportSize();
        if (width == _lastWidth && height == _lastHeight)
            return;

        _lastWidth = width;
        _lastHeight = height;
        Resized?.Invoke(this, new ViewportReadyEventArgs(_childWindow, width, height));
    }

    /// <summary>Returns the viewport size in physical pixels (the swapchain's unit).</summary>
    private (int Width, int Height) GetViewportSize()
    {
        var scaling = VisualRoot?.RenderScaling ?? 1;
        return (
            Math.Max(1, (int)Math.Round(Bounds.Width * scaling)),
            Math.Max(1, (int)Math.Round(Bounds.Height * scaling)));
    }

    private void OnNativeGesture(NativeViewportGestureKind kind, float deltaX, float deltaY)
    {
        var mapped = kind switch
        {
            NativeViewportGestureKind.Orbit => ViewportGestureKind.Orbit,
            NativeViewportGestureKind.Pan => ViewportGestureKind.Pan,
            _ => ViewportGestureKind.Zoom,
        };

        Gesture?.Invoke(this, new ViewportGestureEventArgs(mapped, deltaX, deltaY));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        // The Win32 hook is the primary input source; these handlers are a fallback only.
        if (_input is not null)
            return;

        var point = e.GetCurrentPoint(this);
        GestureMode mode;

        if (point.Properties.IsLeftButtonPressed)
            mode = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? GestureMode.Pan : GestureMode.Orbit;
        else if (point.Properties.IsMiddleButtonPressed || point.Properties.IsRightButtonPressed)
            mode = GestureMode.Pan;
        else
            return;

        _gesture = mode;
        _lastPointerPosition = point.Position;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (_input is not null)
            return;

        if (_gesture == GestureMode.None)
            return;

        var position = e.GetPosition(this);
        var deltaX = (float)(position.X - _lastPointerPosition.X);
        var deltaY = (float)(position.Y - _lastPointerPosition.Y);
        _lastPointerPosition = position;

        if (deltaX == 0f && deltaY == 0f)
            return;

        var kind = _gesture == GestureMode.Orbit ? ViewportGestureKind.Orbit : ViewportGestureKind.Pan;
        Gesture?.Invoke(this, new ViewportGestureEventArgs(kind, deltaX, deltaY));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (_input is not null)
            return;

        if (_gesture == GestureMode.None)
            return;

        _gesture = GestureMode.None;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_input is not null)
            return;

        _gesture = GestureMode.None;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);

        if (_input is not null)
            return;

        if (e.Delta.Y == 0)
            return;

        Gesture?.Invoke(this, new ViewportGestureEventArgs(ViewportGestureKind.Zoom, 0f, (float)e.Delta.Y));
        e.Handled = true;
    }
}
