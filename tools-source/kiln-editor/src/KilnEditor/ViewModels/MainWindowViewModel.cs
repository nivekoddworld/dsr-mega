using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Selection;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KilnEditor.Core.Documents;
using KilnEditor.Core.Editing;
using KilnEditor.Render;
using KilnEditor.Services;

namespace KilnEditor.ViewModels;

/// <summary>
/// State of the editor shell: the open <see cref="FlverDocument"/>, the four tree sources, the
/// inspector selection and the viewport renderer. Tree rows are snapshots, so after every edit
/// the shell rebuilds them and restores the inspector selection by kind + index.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject, IEditorShell, IDisposable
{
    // Windows' default timer granularity is ~15.6 ms, so a 16 ms request lands on every other
    // tick (~31 ms = ~32 fps). Request 8 ms and gate rendering at the user's chosen cap.
    private static readonly TimeSpan RenderInterval = TimeSpan.FromMilliseconds(8);

    private readonly IDialogService _dialogs;
    private readonly DispatcherTimer _renderTimer;
    private Thread? _renderThread;
    private readonly ManualResetEventSlim _renderThreadReady = new(false);
    private readonly ManualResetEventSlim _renderThreadStop = new(false);
    private readonly ConcurrentQueue<Action<ViewportRenderer>> _renderCommands = new();
    private readonly Stopwatch _statusTimer = Stopwatch.StartNew();
    private readonly Stopwatch _frameGate = Stopwatch.StartNew();
    private EditorPreferences _preferences = EditorPreferences.Load();

    private FlverDocument _document;
    private string? _documentPath;
    private ViewportRenderer? _renderer;
    private IntPtr _viewportHandle = IntPtr.Zero;
    private int _viewportWidth = 1;
    private int _viewportHeight = 1;
    private bool _syncingSelection;
    private bool _viewportActive = true;
    private volatile bool _renderThreadRunning;
    private bool _disposed;
    private InspectorKind? _selectedKind;
    private int _selectedIndex = -1;

    /// <summary>Shell constructor: starts with an empty in-memory document until a file is opened.</summary>
    public MainWindowViewModel(IDialogService dialogs)
        : this(dialogs, FlverDocument.CreateEmpty())
    {
    }

    internal MainWindowViewModel(IDialogService dialogs, FlverDocument document)
    {
        _dialogs = dialogs;
        _document = document;
        _documentPath = document.SourcePath;

        History = new EditHistory();
        History.Changed += OnHistoryChanged;

        MeshSource = CreateMeshSource();
        MaterialSource = CreateMaterialSource();
        BoneSource = CreateBoneSource();
        DummySource = CreateDummySource();

        _renderTimer = new DispatcherTimer { Interval = RenderInterval };
        _renderTimer.Tick += OnRenderTick;
        timeBeginPeriod(1); // 1 ms timer granularity for the UI-thread fallback path.

        _document.Changed += OnDocumentChanged;
        ReloadDocumentState();
    }

    /// <summary>Undo/redo stack. Every inspector edit runs through this instance.</summary>
    public EditHistory History { get; }

    public FlverDocument Document => _document;

    public FlatTreeDataGridSource<MeshInfo> MeshSource { get; }

    public FlatTreeDataGridSource<MaterialInfo> MaterialSource { get; }

    public FlatTreeDataGridSource<BoneInfo> BoneSource { get; }

    public FlatTreeDataGridSource<DummyInfo> DummySource { get; }

    public event EventHandler? ExitRequested;

    [ObservableProperty]
    private string _windowTitle = "Kiln Editor";

    [ObservableProperty]
    private string _documentName = "Untitled";

    [ObservableProperty]
    private string _documentSummary = "0 meshes · 0 materials · 0 bones · 0 dummies";

    [ObservableProperty]
    private bool _isDirty;

    [ObservableProperty]
    private bool _isEmptyDocument = true;

    [ObservableProperty]
    private string _statusMessage = "Ready";

    [ObservableProperty]
    private string _rendererStatus = "Renderer: not started";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasViewportError))]
    private string? _viewportError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private InspectorViewModel? _inspector;

    [ObservableProperty]
    private bool _showWireframe;

    [ObservableProperty]
    private bool _showBones;

    [ObservableProperty]
    private bool _showDummies;

    [ObservableProperty]
    private bool _showTextures = true;

    public bool HasViewportError => !string.IsNullOrEmpty(ViewportError);

    public bool HasSelection => Inspector is not null;

    // ---------------------------------------------------------------------
    // File commands
    // ---------------------------------------------------------------------

    [RelayCommand]
    private async Task OpenAsync()
    {
        if (!await ConfirmUnsavedChangesAsync("opening another document"))
            return;

        var path = await _dialogs.OpenDocumentAsync();
        if (string.IsNullOrEmpty(path))
            return;

        FlverDocument opened;
        try
        {
            opened = FlverDocument.Open(path);
        }
        catch (Exception ex)
        {
            StatusMessage = "Open failed";
            await _dialogs.ShowErrorAsync("Open failed",
                $"Could not open \"{Path.GetFileName(path)}\".\n\n{Describe(ex)}");
            return;
        }

        ReplaceDocument(opened, path);
        StatusMessage = $"Opened {Path.GetFileName(path)}";
    }

    [RelayCommand]
    private async Task SaveAsync() => await SaveCoreAsync(forcePicker: false);

    [RelayCommand]
    private async Task SaveAsAsync() => await SaveCoreAsync(forcePicker: true);

    /// <summary>Returns true when the document was written (or there was nothing to do).</summary>
    private async Task<bool> SaveCoreAsync(bool forcePicker)
    {
        var target = forcePicker ? null : _documentPath;
        if (string.IsNullOrEmpty(target))
        {
            var suggested = string.IsNullOrEmpty(_documentPath)
                ? _document.DisplayName
                : Path.GetFileName(_documentPath);

            target = await _dialogs.SaveDocumentAsync(suggested);
            if (string.IsNullOrEmpty(target))
                return false;
        }

        try
        {
            _document.Save(target);
            _documentPath = target;
            UpdateTitleState();
            StatusMessage = $"Saved {Path.GetFileName(target)}";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = "Save failed";
            await _dialogs.ShowErrorAsync("Save failed",
                $"Could not save \"{Path.GetFileName(target)}\".\n\n{Describe(ex)}");
            return false;
        }
    }

    /// <summary>
    /// Asks what to do with unsaved edits. Returns false when the caller must abort (Cancel, or a
    /// cancelled Save As); true when it may continue (no edits, saved, or discarded).
    /// </summary>
    private async Task<bool> ConfirmUnsavedChangesAsync(string action)
    {
        if (!_document.IsDirty)
            return true;

        try
        {
            var choice = await _dialogs.ConfirmAsync("Unsaved changes",
                $"\u201c{DocumentName}\u201d has unsaved changes. Save before {action}?",
                "Save", "Discard");

            return choice switch
            {
                ConfirmResult.Primary => await SaveCoreAsync(forcePicker: string.IsNullOrEmpty(_documentPath)),
                ConfirmResult.Secondary => true,
                _ => false,
            };
        }
        catch
        {
            // A broken dialog must not close the window or discard edits.
            return false;
        }
    }

    /// <summary>Used by the view's Closing handler; false keeps the window open.</summary>
    public Task<bool> ConfirmCloseChangesAsync() => ConfirmUnsavedChangesAsync("closing the editor");

    [RelayCommand]
    private Task AboutAsync() => _dialogs.ShowAboutAsync();

    [RelayCommand]
    private async Task PreferencesAsync()
    {
        var edited = await _dialogs.ShowPreferencesAsync(Preferences);
        if (edited is null)
            return; // Cancel: the dialog works on a copy, so nothing has changed yet.

        var threadChanged = Preferences.DedicatedRenderThread != edited.DedicatedRenderThread;

        Preferences = edited;
        ApplyPreferences();

        if (threadChanged)
        {
            // Switching threading mode needs a fresh device and child-window binding; the
            // viewport control re-attaches on the next layout pass.
            var handle = _viewportHandle;
            if (handle != IntPtr.Zero)
            {
                DetachViewport();
                AttachViewport(handle, _viewportWidth, _viewportHeight);
            }
        }
    }

    [RelayCommand]
    private void Exit() => ExitRequested?.Invoke(this, EventArgs.Empty);

    // ---------------------------------------------------------------------
    // Undo / redo
    // ---------------------------------------------------------------------

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        try
        {
            History.Undo();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Undo failed: {Describe(ex)}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        try
        {
            History.Redo();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Redo failed: {Describe(ex)}";
        }
    }

    private bool CanUndo() => History.CanUndo;

    private bool CanRedo() => History.CanRedo;

    // ---------------------------------------------------------------------
    // Viewport
    // ---------------------------------------------------------------------

    /// <summary>Called by the view once the native child window exists. Failure is not fatal.</summary>
    public void AttachViewport(IntPtr windowHandle, int width, int height)
    {
        if (_disposed || windowHandle == IntPtr.Zero)
            return;

        StopRenderThread();
        _viewportHandle = windowHandle;
        DisposeRenderer();

        // A real resize may have been reported before the renderer existed; remember it so the
        // swapchain is never created at Avalonia's pre-layout 1x1 placeholder size.
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width <= 1 && _viewportWidth > 1)
            width = _viewportWidth;
        if (height <= 1 && _viewportHeight > 1)
            height = _viewportHeight;

        var scene = _document.CreateScene();
        var wireframe = ShowWireframe;
        var bones = ShowBones;
        var dummies = ShowDummies;
        var textures = ShowTextures;
        var grid = Preferences.ShowGrid;

        if (Preferences.DedicatedRenderThread)
        {
            StartRenderThread(windowHandle, width, height, scene, wireframe, bones, dummies, textures, grid);
            return;
        }

        ViewportRenderer? renderer = null;
        try
        {
            renderer = new ViewportRenderer(windowHandle, width, height)
            {
                ShowWireframe = wireframe,
                ShowBones = bones,
                ShowDummies = dummies,
                ShowTextures = textures,
                ShowGrid = grid,
            };

            renderer.SetScene(scene);

            _renderer = renderer;
            _viewportActive = true;
            ViewportError = null;
            UpdateRendererStatus();

            // Start unconditionally: the window may not have raised IsVisible yet when the
            // native child window became ready during initial layout.
            _renderTimer.Start();
        }
        catch (Exception ex)
        {
            try
            {
                renderer?.Dispose();
            }
            catch
            {
                // A failed device teardown must not mask the original error.
            }

            _renderer = null;
            RendererStatus = "Renderer: unavailable";
            ViewportError = "3D viewport unavailable: " + Describe(ex);
        }
    }

    private void StartRenderThread(
        IntPtr handle, int width, int height, IRenderScene scene,
        bool wireframe, bool bones, bool dummies, bool textures, bool grid)
    {
        StopRenderThread();

        Exception? failure = null;
        _renderThreadReady.Reset();
        _renderThreadRunning = true;
        _renderThread = new Thread(() =>
        {
            ViewportRenderer? renderer = null;
            try
            {
                renderer = new ViewportRenderer(handle, width, height)
                {
                    ShowWireframe = wireframe,
                    ShowBones = bones,
                    ShowDummies = dummies,
                    ShowTextures = textures,
                    ShowGrid = grid,
                };
                renderer.SetScene(scene);
                _renderer = renderer;

                Dispatcher.UIThread.Post(() =>
                {
                    ViewportError = null;
                    UpdateRendererStatus();
                });

                _renderThreadReady.Set();
                RenderLoop(renderer);
            }
            catch (Exception ex)
            {
                failure = ex;
                _renderThreadReady.Set();
            }
            finally
            {
                try { renderer?.Dispose(); } catch { /* best effort teardown */ }
                _renderer = null;
            }
        })
        {
            IsBackground = true,
            Name = "KilnEditor.RenderThread",
        };

        _renderThread.Start();
        if (!_renderThreadReady.Wait(TimeSpan.FromSeconds(10)))
        {
            failure = new TimeoutException("The viewport render thread did not start within 10 seconds.");
            StopRenderThread();
        }

        if (failure is not null)
        {
            _renderThreadRunning = false;
            RendererStatus = "Renderer: unavailable";
            ViewportError = "3D viewport unavailable: " + Describe(failure);
        }
    }

    /// <summary>Sleeps between frames instead of using the dispatcher, which the compositor starves.</summary>
    private void RenderLoop(ViewportRenderer renderer)
    {
        var gate = Stopwatch.StartNew();
        var statusClock = Stopwatch.StartNew();

        while (_renderThreadRunning && !_disposed)
        {
            var target = _preferences.FrameIntervalMs;
            if (target > 0)
            {
                var remaining = target - gate.Elapsed.TotalMilliseconds;
                if (remaining > 0.5)
                {
                    Thread.Sleep((int)Math.Min(remaining, 50));
                    continue;
                }
            }

            gate.Restart();

            if (!_viewportActive)
            {
                Thread.Sleep(16);
                continue;
            }

            try
            {
                // All renderer mutations run on this thread, never on the UI thread.
                while (_renderCommands.TryDequeue(out var command))
                    command(renderer);

                renderer.Render();
                if (statusClock.ElapsedMilliseconds >= 500)
                {
                    statusClock.Restart();
                    Dispatcher.UIThread.Post(UpdateRendererStatus);
                }
            }
            catch (Exception ex)
            {
                var message = "Render thread failed: " + Describe(ex);
                Dispatcher.UIThread.Post(() =>
                {
                    _renderThreadRunning = false;
                    ReportViewportFailure(new InvalidOperationException(message, ex));
                });
                return;
            }
        }
    }

    private void StopRenderThread()
    {
        _renderThreadRunning = false;
        var thread = _renderThread;
        _renderThread = null;
        if (thread is null || !thread.IsAlive || Thread.CurrentThread == thread)
            return;

        if (!thread.Join(TimeSpan.FromSeconds(3)))
        {
            // The thread owns the GPU device; do not abandon it mid-frame. Let it finish.
        }
    }

    /// <summary>Called when the native child window could not be created at all.</summary>
    public void ReportViewportFailure(Exception exception)
    {
        _renderTimer.Stop();
        StopRenderThread();
        DisposeRenderer();
        RendererStatus = "Renderer: unavailable";
        ViewportError = "3D viewport unavailable: " + Describe(exception);
    }

    public void ResizeViewport(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        _viewportWidth = width;
        _viewportHeight = height;

        try
        {
            SafeRendererCall(r => r.Resize(width, height));
            // Do NOT refresh status here: the status text contains the live FPS value, and a
            // status change triggers a layout pass which fires Resized again - a feedback loop.
        }
        catch (Exception ex)
        {
            _renderTimer.Stop();
            ReportViewportFailure(ex);
        }
    }

    public void DetachViewport()
    {
        _renderTimer.Stop();
        StopRenderThread();
        DisposeRenderer();
        _viewportWidth = 1;
        _viewportHeight = 1;
    }

    /// <summary>Pauses the render loop while the window is hidden or minimized.</summary>
    public void SetViewportActive(bool active)
    {
        _viewportActive = active;
        if (_renderThread is null)
        {
            if (active && _renderer is not null)
                _renderTimer.Start();
            else
                _renderTimer.Stop();
        }
    }

    public void OrbitViewport(float deltaX, float deltaY) =>
        SafeRendererCall(r => r.Orbit(deltaX, deltaY));

    public void PanViewport(float deltaX, float deltaY) =>
        SafeRendererCall(r => r.Pan(deltaX, deltaY));

    public void ZoomViewport(float delta) => SafeRendererCall(r => r.Zoom(delta));

    [RelayCommand]
    private void FrameScene() => SafeRendererCall(r => r.FrameScene());

    [RelayCommand]
    private void ResetCamera() => SafeRendererCall(r => r.ResetCamera());

    /// <summary>Keyboard camera control; works even when pointer input is captured elsewhere.</summary>
    [RelayCommand]
    private void NudgeCamera(string direction)
    {
        switch (direction)
        {
            case "orbit-left": SafeRendererCall(r => r.Orbit(-18f, 0f)); break;
            case "orbit-right": SafeRendererCall(r => r.Orbit(18f, 0f)); break;
            case "orbit-up": SafeRendererCall(r => r.Orbit(0f, 18f)); break;
            case "orbit-down": SafeRendererCall(r => r.Orbit(0f, -18f)); break;
            case "pan-left": SafeRendererCall(r => r.Pan(-24f, 0f)); break;
            case "pan-right": SafeRendererCall(r => r.Pan(24f, 0f)); break;
            case "pan-up": SafeRendererCall(r => r.Pan(0f, -24f)); break;
            case "pan-down": SafeRendererCall(r => r.Pan(0f, 24f)); break;
            case "zoom-in": SafeRendererCall(r => r.Zoom(1f)); break;
            case "zoom-out": SafeRendererCall(r => r.Zoom(-1f)); break;
            default: return;
        }

        UpdateRendererStatus();
    }

    partial void OnShowWireframeChanged(bool value) => SafeRendererCall(r => r.ShowWireframe = value);

    partial void OnShowBonesChanged(bool value) => SafeRendererCall(r => r.ShowBones = value);

    partial void OnShowDummiesChanged(bool value) => SafeRendererCall(r => r.ShowDummies = value);

    partial void OnShowTexturesChanged(bool value) => SafeRendererCall(r => r.ShowTextures = value);

    // ---------------------------------------------------------------------
    // Document state
    // ---------------------------------------------------------------------

    private void ReplaceDocument(FlverDocument document, string? path)
    {
        var previous = _document;

        previous.Changed -= OnDocumentChanged;
        _document = document;
        _documentPath = path ?? document.SourcePath;
        _document.Changed += OnDocumentChanged;

        // A new document starts a new edit session and has no selected row.
        History.Clear();
        _selectedKind = null;
        _selectedIndex = -1;
        Inspector = null;

        if (!ReferenceEquals(previous, document))
        {
            try
            {
                previous.Dispose();
            }
            catch
            {
                // Disposing a document must never take the shell down.
            }
        }

        ReloadDocumentState();
    }

    private void ReloadDocumentState()
    {
        _syncingSelection = true;
        try
        {
            MeshSource.Items = _document.Meshes;
            MaterialSource.Items = _document.Materials;
            BoneSource.Items = _document.Bones;
            DummySource.Items = _document.Dummies;

            // Row instances were replaced; drop the stale selection models.
            MeshSource.RowSelection?.Clear();
            MaterialSource.RowSelection?.Clear();
            BoneSource.RowSelection?.Clear();
            DummySource.RowSelection?.Clear();

            // Follow the edited/undone item by kind + index; clear it when it is gone.
            if (_selectedKind is not { } kind || !TrySelectRow(kind, _selectedIndex))
            {
                _selectedKind = null;
                _selectedIndex = -1;
            }
        }
        finally
        {
            _syncingSelection = false;
        }

        RefreshInspector();

        var meshCount = _document.Meshes.Count;
        var materialCount = _document.Materials.Count;
        var boneCount = _document.Bones.Count;
        var dummyCount = _document.Dummies.Count;

        DocumentSummary =
            $"{meshCount} meshes · {materialCount} materials · {boneCount} bones · {dummyCount} dummies";
        IsEmptyDocument = meshCount == 0 && materialCount == 0 && boneCount == 0 && dummyCount == 0;

        UpdateTitleState();

        if (_renderer is not null)
        {
            try
            {
                _renderer.SetScene(_document.CreateScene());
            }
            catch (Exception ex)
            {
                ReportViewportFailure(ex);
            }
        }
    }

    private void UpdateTitleState()
    {
        IsDirty = _document.IsDirty;
        DocumentName = string.IsNullOrEmpty(_documentPath) ? "Untitled" : Path.GetFileName(_documentPath);
        WindowTitle = IsDirty
            ? $"{DocumentName} * — Kiln Editor"
            : $"{DocumentName} — Kiln Editor";
    }

    private void OnDocumentChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(ReloadDocumentState);
            return;
        }

        ReloadDocumentState();
    }

    // ---------------------------------------------------------------------
    // Tree sources and selection
    // ---------------------------------------------------------------------

    private FlatTreeDataGridSource<MeshInfo> CreateMeshSource()
    {
        var source = new FlatTreeDataGridSource<MeshInfo>(Array.Empty<MeshInfo>())
        {
            Columns =
            {
                new TextColumn<MeshInfo, int>("#", m => m.Index, new GridLength(36)),
                new TextColumn<MeshInfo, string>("Name / Material", m => m.Name, new GridLength(112)),
                new TextColumn<MeshInfo, int>("Mat", m => m.MaterialIndex, new GridLength(38)),
                new TextColumn<MeshInfo, int>("Verts", m => m.VertexCount, new GridLength(54)),
                new TextColumn<MeshInfo, int>("Tris", m => m.TriangleCount, new GridLength(54)),
            },
        };

        source.RowSelection!.SelectionChanged += (_, _) =>
        {
            if (_syncingSelection || source.RowSelection!.SelectedItem is not { } mesh)
                return;

            ClearOtherSelections(source);
            SetSelection(InspectorKind.Mesh, mesh.Index);
        };

        return source;
    }

    private FlatTreeDataGridSource<MaterialInfo> CreateMaterialSource()
    {
        var source = new FlatTreeDataGridSource<MaterialInfo>(Array.Empty<MaterialInfo>())
        {
            Columns =
            {
                new TextColumn<MaterialInfo, int>("#", m => m.Index, new GridLength(36)),
                new TextColumn<MaterialInfo, string>("Name", m => m.Name, new GridLength(94)),
                new TextColumn<MaterialInfo, string>("MTD", m => m.Mtd, new GridLength(96)),
                new TextColumn<MaterialInfo, int>("Textures", m => m.Textures.Count, new GridLength(52)),
            },
        };

        source.RowSelection!.SelectionChanged += (_, _) =>
        {
            if (_syncingSelection || source.RowSelection!.SelectedItem is not { } material)
                return;

            ClearOtherSelections(source);
            SetSelection(InspectorKind.Material, material.Index);
        };

        return source;
    }

    private FlatTreeDataGridSource<BoneInfo> CreateBoneSource()
    {
        var source = new FlatTreeDataGridSource<BoneInfo>(Array.Empty<BoneInfo>())
        {
            Columns =
            {
                new TextColumn<BoneInfo, int>("#", b => b.Index, new GridLength(36)),
                new TextColumn<BoneInfo, string>("Name", b => b.Name, new GridLength(80)),
                new TextColumn<BoneInfo, string>("Parent", b => ParentText(b), new GridLength(80)),
                new TextColumn<BoneInfo, string>("World position",
                    b => InspectorViewModel.FormatVector(b.WorldPosition),
                    new GridLength(104)),
            },
        };

        source.RowSelection!.SelectionChanged += (_, _) =>
        {
            if (_syncingSelection || source.RowSelection!.SelectedItem is not { } bone)
                return;

            ClearOtherSelections(source);
            SetSelection(InspectorKind.Bone, bone.Index);
        };

        return source;
    }

    private FlatTreeDataGridSource<DummyInfo> CreateDummySource()
    {
        var source = new FlatTreeDataGridSource<DummyInfo>(Array.Empty<DummyInfo>())
        {
            Columns =
            {
                new TextColumn<DummyInfo, int>("#", d => d.Index, new GridLength(36)),
                new TextColumn<DummyInfo, string>("Position",
                    d => InspectorViewModel.FormatVector(d.Position),
                    new GridLength(200)),
                new TextColumn<DummyInfo, int>("Ref ID", d => d.ReferenceId, new GridLength(56)),
            },
        };

        source.RowSelection!.SelectionChanged += (_, _) =>
        {
            if (_syncingSelection || source.RowSelection!.SelectedItem is not { } dummy)
                return;

            ClearOtherSelections(source);
            SetSelection(InspectorKind.Dummy, dummy.Index);
        };

        return source;
    }

    /// <summary>Only one of the four tabs keeps a selection, so the inspector is unambiguous.</summary>
    private void ClearOtherSelections(ITreeDataGridSource keep)
    {
        _syncingSelection = true;
        try
        {
            if (!ReferenceEquals(keep, MeshSource)) MeshSource.RowSelection?.Clear();
            if (!ReferenceEquals(keep, MaterialSource)) MaterialSource.RowSelection?.Clear();
            if (!ReferenceEquals(keep, BoneSource)) BoneSource.RowSelection?.Clear();
            if (!ReferenceEquals(keep, DummySource)) DummySource.RowSelection?.Clear();
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    private string ParentText(BoneInfo bone)
    {
        if (bone.ParentIndex < 0)
            return "(root)";

        var bones = _document.Bones;
        return bone.ParentIndex < bones.Count
            ? $"{bone.ParentIndex}: {bones[bone.ParentIndex].Name}"
            : bone.ParentIndex.ToString(CultureInfo.InvariantCulture);
    }

    private void SetSelection(InspectorKind kind, int index)
    {
        _selectedKind = kind;
        _selectedIndex = index;
        RefreshInspector();
    }

    private void RefreshInspector()
    {
        if (_selectedKind is not { } kind || _selectedIndex < 0 || _selectedIndex >= CountFor(kind))
        {
            _selectedKind = null;
            _selectedIndex = -1;
            Inspector = null;
            return;
        }

        Inspector = kind switch
        {
            InspectorKind.Mesh => new MeshInspectorViewModel(this, _selectedIndex),
            InspectorKind.Material => new MaterialInspectorViewModel(this, _selectedIndex),
            InspectorKind.Bone => new BoneInspectorViewModel(this, _selectedIndex),
            InspectorKind.Dummy => new DummyInspectorViewModel(this, _selectedIndex),
            _ => null,
        };
    }

    private int CountFor(InspectorKind kind) => kind switch
    {
        InspectorKind.Mesh => _document.Meshes.Count,
        InspectorKind.Material => _document.Materials.Count,
        InspectorKind.Bone => _document.Bones.Count,
        InspectorKind.Dummy => _document.Dummies.Count,
        _ => 0,
    };

    private ITreeSelectionModel? SelectionModelFor(InspectorKind kind) => kind switch
    {
        InspectorKind.Mesh => MeshSource.Selection as ITreeSelectionModel,
        InspectorKind.Material => MaterialSource.Selection as ITreeSelectionModel,
        InspectorKind.Bone => BoneSource.Selection as ITreeSelectionModel,
        InspectorKind.Dummy => DummySource.Selection as ITreeSelectionModel,
        _ => null,
    };

    /// <summary>Re-selects the row at <paramref name="index"/> without re-entering the handlers.</summary>
    private bool TrySelectRow(InspectorKind kind, int index)
    {
        var model = SelectionModelFor(kind);
        if (model is null || index < 0 || index >= CountFor(kind))
            return false;

        model.SelectedIndex = new IndexPath(index);
        return true;
    }

    // ---------------------------------------------------------------------
    // Editing (IEditorShell). The inspector view models build Core commands;
    // this section executes them through History and keeps selection in sync.
    // ---------------------------------------------------------------------

    public string? TryExecute(string successMessage, params Func<IEditCommand>[] factories)
    {
        try
        {
            var commands = new List<IEditCommand>(factories.Length);
            foreach (var factory in factories)
                commands.Add(factory());

            if (commands.Count == 0)
            {
                StatusMessage = "Nothing to change.";
                return null;
            }

            IEditCommand command = commands.Count == 1
                ? commands[0]
                : new CompositeEditCommand(commands);

            History.Execute(command);
            StatusMessage = successMessage;
            return null;
        }
        catch (Exception ex)
        {
            var message = Describe(ex);
            StatusMessage = "Edit failed: " + message;
            return message;
        }
    }

    public async Task DeleteMeshAsync(int meshIndex)
    {
        if (meshIndex < 0 || meshIndex >= _document.Meshes.Count)
            return;

        var mesh = _document.Meshes[meshIndex];
        var choice = await _dialogs.ConfirmAsync("Delete mesh",
            $"Delete mesh {meshIndex} (\"{mesh.Name}\")?\n\nThis can be undone with Ctrl+Z.",
            "Delete", null);

        if (choice != ConfirmResult.Primary)
            return;

        // The row disappears, so there is nothing left to keep selected.
        _selectedKind = null;
        _selectedIndex = -1;
        Inspector = null;

        TryExecute($"Deleted mesh {meshIndex}", () => DocumentCommands.DeleteMesh(_document, meshIndex));
    }

    public void MoveMesh(int meshIndex, int offset)
    {
        var target = meshIndex + offset;
        if (meshIndex < 0 || meshIndex >= _document.Meshes.Count ||
            target < 0 || target >= _document.Meshes.Count)
        {
            return;
        }

        // The reload inside Execute restores the selection at the destination index.
        _selectedKind = InspectorKind.Mesh;
        _selectedIndex = target;

        var error = TryExecute(
            offset < 0 ? $"Moved mesh {meshIndex} up" : $"Moved mesh {meshIndex} down",
            () => DocumentCommands.MoveMesh(_document, meshIndex, target));

        if (error is not null)
        {
            // The document did not change, so put the selection back on the original row.
            _selectedKind = InspectorKind.Mesh;
            _selectedIndex = meshIndex;
            RefreshInspector();
        }
    }

    public void SetStatus(string message) => StatusMessage = message;

    // ---------------------------------------------------------------------
    // Renderer helpers
    // ---------------------------------------------------------------------

    /// <summary>Exposes the current preferences to the Preferences window.</summary>
    public EditorPreferences Preferences
    {
        get => _preferences;
        private set => _preferences = value;
    }

    private void ApplyPreferences()
    {
        _frameGate.Restart();
        SafeRendererCall(r => r.ShowGrid = _preferences.ShowGrid);
        OnPropertyChanged(nameof(Preferences));
    }

    private void OnRenderTick(object? sender, EventArgs e)
    {
        var renderer = _renderer;
        if (renderer is null)
        {
            _renderTimer.Stop();
            return;
        }

        if (_frameGate.Elapsed.TotalMilliseconds < _preferences.FrameIntervalMs)
            return;

        _frameGate.Restart();

        try
        {
            renderer.Render();
            if (_statusTimer.ElapsedMilliseconds >= 500)
            {
                _statusTimer.Restart();
                UpdateRendererStatus();
            }
        }
        catch (Exception ex)
        {
            _renderTimer.Stop();
            ReportViewportFailure(ex);
        }
    }

    private void SafeRendererCall(Action<ViewportRenderer> action)
    {
        if (_renderThread is not null)
        {
            if (_renderer is not null)
                _renderCommands.Enqueue(r =>
                {
                    try { action(r); }
                    catch (Exception ex)
                    {
                        Dispatcher.UIThread.Post(() => ReportViewportFailure(ex));
                    }
                });
            return;
        }

        var renderer = _renderer;
        if (renderer is null)
            return;

        try
        {
            action(renderer);
        }
        catch (Exception ex)
        {
            ReportViewportFailure(ex);
        }
    }

    private void DisposeRenderer()
    {
        var renderer = _renderer;
        _renderer = null;
        if (renderer is null)
            return;

        try
        {
            renderer.Dispose();
        }
        catch
        {
            // Renderer teardown must not take the shell down.
        }
    }

    private void UpdateRendererStatus()
    {
        if (_renderer is null)
        {
            RendererStatus = "Renderer: unavailable";
            return;
        }

        var (yaw, pitch) = _renderer.CameraAngles;
        var text = $"Renderer: {DescribeBackend(_renderer)} · {_renderer.Width}x{_renderer.Height}" +
                   $" · yaw {yaw:0}° pitch {pitch:0}°";
        if (_renderer.FramesRendered > 0)
            text += $" · {_renderer.FramesPerSecond:0} fps · {_renderer.AverageRenderMilliseconds:0.0} ms";
        if (_renderer.SwapchainResizes > 0)
            text += $" · {_renderer.SwapchainResizes} resizes";

        var diagnostic = _renderer.LastDiagnostic;
        if (!string.IsNullOrWhiteSpace(diagnostic) &&
            (diagnostic.Contains("fail", StringComparison.OrdinalIgnoreCase) ||
             diagnostic.Contains("lost", StringComparison.OrdinalIgnoreCase) ||
             diagnostic.Contains("error", StringComparison.OrdinalIgnoreCase)))
        {
            text += " · " + diagnostic;
        }

        RendererStatus = text;
    }

    private static string DescribeBackend(ViewportRenderer renderer)
    {
        var description = renderer.BackendDescription;
        return string.IsNullOrWhiteSpace(description)
            ? renderer.Backend.ToString()
            : description;
    }

    private static string Describe(Exception exception)
    {
        var message = exception.Message;
        return string.IsNullOrWhiteSpace(message) ? exception.GetType().Name : message.Trim();
    }

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint period);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint period);

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    // ---------------------------------------------------------------------
    // History
    //
    // Inspector view models never touch FlverDocument mutators: they build
    // Core DocumentCommands and hand them to TryExecute above, which runs them
    // through History. Undo/redo replay those same commands; every document
    // change (apply, undo, redo) reloads the trees, restores the selection and
    // refreshes the viewport through ReloadDocumentState.
    // ---------------------------------------------------------------------

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _document.Changed -= OnDocumentChanged;
        History.Changed -= OnHistoryChanged;

        _renderTimer.Stop();
        _renderTimer.Tick -= OnRenderTick;
        StopRenderThread();
        _renderThreadReady.Dispose();
        _renderThreadStop.Dispose();
        timeEndPeriod(1);
        DisposeRenderer();

        MeshSource.Dispose();
        MaterialSource.Dispose();
        BoneSource.Dispose();
        DummySource.Dispose();

        try
        {
            _document.Dispose();
        }
        catch
        {
            // Ignore document teardown failures on shutdown.
        }
    }
}
