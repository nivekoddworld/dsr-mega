using System.Diagnostics;
using KilnEditor.Core.Documents;
using KilnEditor.Render.Scene;
using KilnEditor.Render.Vulkan;
using Veldrid;

namespace KilnEditor.Render;

public enum RenderBackend
{
    Unknown,
    Vulkan,
    Direct3D11,
    OpenGL,
}

/// <summary>
/// Owns the GPU device, swapchain and scene. Constructed with the child HWND supplied by the
/// Avalonia <c>NativeControlHost</c>; never references Avalonia itself.
/// </summary>
/// <remarks>All members must be used from a single thread (the UI thread).</remarks>
public sealed class ViewportRenderer : IDisposable
{
    private static readonly RgbaFloat ClearColor = new(0.09f, 0.10f, 0.12f, 1f);

    private readonly IntPtr _windowHandle;
    private readonly GraphicsDevice _graphicsDevice;
    private readonly SceneRendererCore _core;
    private CommandList _commandList;
    private Swapchain? _swapchain;
    private GpuScene? _gpuScene;
    private IRenderScene _scene = SceneSnapshot.Empty;
    private readonly OrbitCamera _camera = new();
    private int _width;
    private int _height;
    private bool _disposed;
    private bool _recovering;
    private bool _renderErrorReported;
    private readonly Queue<long> _frameTimes = new();
    private int _swapchainResizes;
    private double _averageRenderMs;

    public ViewportRenderer(IntPtr windowHandle, int width, int height)
    {
        _windowHandle = windowHandle;
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);

        var result = GraphicsDeviceFactory.CreateWithSwapchain(windowHandle, _width, _height, Log);
        _graphicsDevice = result.Device;
        Backend = result.Backend;
        BackendDescription = result.Description;

        _swapchain = _graphicsDevice.MainSwapchain
                      ?? _graphicsDevice.ResourceFactory.CreateSwapchain(
                          GraphicsDeviceFactory.CreateSwapchainDescription(windowHandle, _width, _height));

        _core = new SceneRendererCore(_graphicsDevice);
        _commandList = _graphicsDevice.ResourceFactory.CreateCommandList();

        _camera.SetAspect(Aspect);
        _camera.Reset();

        Log($"Viewport ready: {BackendDescription} ({_width}x{_height}).");
    }

    public RenderBackend Backend { get; }

    /// <summary>Adapter / backend description for the status bar, e.g. "Vulkan — NVIDIA RTX 3060".</summary>
    public string BackendDescription { get; }

    public bool ShowTextures { get; set; } = true;

    public bool ShowWireframe { get; set; }

    public bool ShowBones { get; set; }

    public bool ShowDummies { get; set; }

    public bool ShowGrid { get; set; } = true;

    /// <summary>Last message logged (device fallback, recovery, render failure or readiness).</summary>
    public string? LastDiagnostic { get; private set; }

    /// <summary>Raised for every diagnostic line so a UI log panel can mirror it.</summary>
    public event Action<string>? Logged;

    public bool HasScene => _gpuScene is { Meshes.Count: > 0 };

    /// <summary>Frames successfully presented since this renderer was created.</summary>
    public int FramesRendered { get; private set; }

    /// <summary>Frames per second over a rolling one-second window.</summary>
    public double FramesPerSecond { get; private set; }

    /// <summary>Swapchain size changes; a constantly climbing count means the size is oscillating.</summary>
    public int SwapchainResizes => _swapchainResizes;

    /// <summary>Exponentially averaged CPU time spent in one render call, including present.</summary>
    public double AverageRenderMilliseconds => _averageRenderMs;

    /// <summary>Current swapchain dimensions in physical pixels.</summary>
    public int Width => _width;

    /// <summary>Current swapchain dimensions in physical pixels.</summary>
    public int Height => _height;

    /// <summary>Camera angles in degrees, surfaced for the status bar and input verification.</summary>
    public (float Yaw, float Pitch) CameraAngles =>
        (_camera.Yaw * 180f / MathF.PI, _camera.Pitch * 180f / MathF.PI);

    /// <summary>Replaces the whole scene. Safe to call every time the document changes.</summary>
    public void SetScene(IRenderScene scene)
    {
        if (_disposed)
            return;

        _scene = scene ?? SceneSnapshot.Empty;
        var hadGeometry = HasScene;

        RebuildScene();

        if (!hadGeometry && HasScene)
            FrameScene();
    }

    public void Resize(int width, int height)
    {
        if (_disposed)
            return;

        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width == _width && height == _height)
            return;

        _width = width;
        _height = height;
        _swapchainResizes++;
        _camera.SetAspect(Aspect);

        try
        {
            _swapchain?.Resize((uint)width, (uint)height);
        }
        catch (Exception ex)
        {
            Log("Swapchain resize failed: " + GraphicsDeviceFactory.Flatten(ex));
            RecreateSwapchain();
        }
    }

    /// <summary>Draws one frame. Called from the UI timer.</summary>
    public void Render()
    {
        if (_disposed)
            return;

        var started = Stopwatch.GetTimestamp();
        try
        {
            RenderCore();
        }
        finally
        {
            var milliseconds = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            _averageRenderMs = _averageRenderMs <= 0
                ? milliseconds
                : _averageRenderMs * 0.9 + milliseconds * 0.1;
        }
    }

    private void RenderCore()
    {
        // The child HWND is the authoritative size. Event ordering between Avalonia's first
        // layout pass and NativeControlHost.Ready can otherwise leave the swapchain at its
        // initial 1x1 placeholder forever, which looks like a blank viewport with one live pixel.
        SyncSizeToWindow();

        if (_swapchain == null)
        {
            RecreateSwapchain();
            if (_swapchain == null)
                return;
        }

        try
        {
            var settings = new ViewSettings
            {
                Textures = ShowTextures,
                Wireframe = ShowWireframe,
                Bones = ShowBones,
                Dummies = ShowDummies,
                Grid = ShowGrid,
            };

            _core.Prepare(_gpuScene, settings);

            _commandList.Begin();
            _core.Draw(_commandList, _swapchain.Framebuffer, _camera.ViewProjection, _gpuScene, settings, ClearColor);
            _commandList.End();

            _graphicsDevice.SubmitCommands(_commandList);
            _graphicsDevice.SwapBuffers(_swapchain);
            _renderErrorReported = false;
            FramesRendered++;
            RecordFrame();
        }
        catch (Exception ex) when (IsDeviceLost(ex))
        {
            Log("GPU device lost while rendering: " + GraphicsDeviceFactory.Flatten(ex));
            RecoverFromDeviceLoss();
        }
        catch (VeldridException ex)
        {
            if (!_renderErrorReported)
            {
                _renderErrorReported = true;
                Log("Veldrid reported a transient failure: " + GraphicsDeviceFactory.Flatten(ex));
                RecoverFromDeviceLoss();
            }
        }
        catch (Exception ex)
        {
            if (!_renderErrorReported)
            {
                _renderErrorReported = true;
                Log("Render failed: " + GraphicsDeviceFactory.Flatten(ex));
            }

            // A frame that failed mid-recording leaves the command list open; start clean.
            ResetCommandList();
        }
    }

    public void Orbit(float deltaX, float deltaY) => _camera.Orbit(deltaX, deltaY);

    public void Pan(float deltaX, float deltaY) => _camera.Pan(deltaX, deltaY, _height);

    public void Zoom(float delta) => _camera.Zoom(delta);

    public void ResetCamera() => _camera.Reset();

    public void FrameScene()
    {
        _camera.SetAspect(Aspect);
        _camera.Frame(_gpuScene?.Bounds ?? SceneBounds.Empty, Aspect);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        try
        {
            _graphicsDevice.WaitForIdle();
        }
        catch
        {
            // Device may already be gone; disposal continues best-effort.
        }

        _gpuScene?.Dispose();
        _gpuScene = null;
        _core.Dispose();
        _commandList.Dispose();

        try
        {
            _swapchain?.Dispose();
        }
        catch
        {
            // Ignore double-dispose of the main swapchain.
        }

        _swapchain = null;

        try
        {
            _graphicsDevice.Dispose();
        }
        catch
        {
            // Ignore device disposal failures on shutdown.
        }
    }

    private float Aspect => (float)_width / Math.Max(1, _height);

    /// <summary>Updates the rolling one-second FPS average from a successfully presented frame.</summary>
    private void RecordFrame()
    {
        var now = Stopwatch.GetTimestamp();
        _frameTimes.Enqueue(now);

        var cutoff = now - Stopwatch.Frequency;
        while (_frameTimes.Count > 2 && _frameTimes.Peek() < cutoff)
            _frameTimes.Dequeue();

        var span = now - _frameTimes.Peek();
        if (span > 0)
            FramesPerSecond = (_frameTimes.Count - 1) * (double)Stopwatch.Frequency / span;
    }

    /// <summary>Matches the swapchain to the native child window's client area.</summary>
    private void SyncSizeToWindow()
    {
        var (width, height) = NativeSurface.GetClientSize(_windowHandle);
        if (width > 0 && height > 0 && (width != _width || height != _height))
            Resize(width, height);
    }

    private void RebuildScene()
    {
        _gpuScene?.Dispose();
        _gpuScene = null;

        try
        {
            _gpuScene = new GpuScene(
                _graphicsDevice,
                _core.MeshLayout,
                _core.FrameBuffer,
                _core.Sampler,
                _core.WhiteView,
                _scene);
        }
        catch (Exception ex)
        {
            Log("Scene upload failed: " + GraphicsDeviceFactory.Flatten(ex));
        }
    }

    private void RecoverFromDeviceLoss()
    {
        if (_recovering)
            return;

        _recovering = true;
        try
        {
            _graphicsDevice.WaitForIdle();
        }
        catch
        {
            // The device may be unrecoverable; the rebuild below will report it.
        }

        try
        {
            _gpuScene?.Dispose();
            _gpuScene = null;
            ResetCommandList();

            RecreateSwapchain();
            RebuildScene();

            Log("Recovered after device loss (swapchain and scene rebuilt once).");
        }
        catch (Exception ex)
        {
            Log("Recovery after device loss failed: " + GraphicsDeviceFactory.Flatten(ex));
        }
        finally
        {
            _recovering = false;
        }
    }

    private void ResetCommandList()
    {
        try
        {
            _commandList.Dispose();
        }
        catch
        {
            // Ignore: a lost command list cannot always be disposed cleanly.
        }

        try
        {
            _commandList = _graphicsDevice.ResourceFactory.CreateCommandList();
        }
        catch (Exception ex)
        {
            Log("Command list recreation failed: " + GraphicsDeviceFactory.Flatten(ex));
        }
    }

    private void RecreateSwapchain()
    {
        try
        {
            _swapchain?.Dispose();
        }
        catch
        {
            // Ignore: the old swapchain may be the main one already disposed by the backend.
        }

        _swapchain = null;

        try
        {
            _swapchain = _graphicsDevice.ResourceFactory.CreateSwapchain(
                GraphicsDeviceFactory.CreateSwapchainDescription(_windowHandle, _width, _height));
        }
        catch (Exception ex)
        {
            Log("Swapchain recreation failed: " + GraphicsDeviceFactory.Flatten(ex));
        }
    }

    private static bool IsDeviceLost(Exception exception)
    {
        for (var current = exception; current != null; current = current.InnerException)
        {
            var name = current.GetType().Name;
            if (name.Contains("DeviceLost", StringComparison.Ordinal))
                return true;

            var message = current.Message ?? string.Empty;
            if (message.Contains("device lost", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("device removed", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("device reset", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("DXGI_ERROR_DEVICE", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private void Log(string message)
    {
        LastDiagnostic = message;
        Trace.WriteLine("[KilnEditor.Render] " + message);

        try
        {
            Logged?.Invoke(message);
        }
        catch
        {
            // A broken log subscriber must not take the viewport down.
        }
    }
}
