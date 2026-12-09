using System;
using Avalonia;
using Avalonia.Controls;
using KilnEditor.ViewModels;

namespace KilnEditor.Views;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _viewModel;
    private bool _closeConfirmed;

    public MainWindow()
    {
        InitializeComponent();
    }

    /// <summary>Wires the shell to its view model and to the renderer's native viewport.</summary>
    public void Initialize(MainWindowViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;

        Viewport.Ready += OnViewportReady;
        Viewport.Failed += OnViewportFailed;
        Viewport.HostDetached += OnViewportHostDetached;
        Viewport.Resized += OnViewportResized;
        Viewport.Gesture += OnViewportGesture;

        viewModel.ExitRequested += OnExitRequested;
        PropertyChanged += OnWindowPropertyChanged;
        Closing += OnClosing;
        Closed += OnClosed;

        viewModel.SetViewportActive(IsVisible && WindowState != WindowState.Minimized);
    }

    /// <summary>Asks about unsaved edits before closing, then closes again once confirmed.</summary>
    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed || _viewModel is null || !_viewModel.IsDirty)
            return;

        e.Cancel = true;

        bool close;
        try
        {
            close = await _viewModel.ConfirmCloseChangesAsync();
        }
        catch
        {
            close = false;
        }

        if (!close)
            return;

        _closeConfirmed = true;
        Close();
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == WindowStateProperty)
            _viewModel?.SetViewportActive(IsVisible && WindowState != WindowState.Minimized);
    }

    private void OnViewportReady(object? sender, ViewportReadyEventArgs e) =>
        _viewModel?.AttachViewport(e.WindowHandle, e.Width, e.Height);

    private void OnViewportFailed(object? sender, ViewportFailureEventArgs e) =>
        _viewModel?.ReportViewportFailure(e.Exception);

    private void OnViewportHostDetached(object? sender, EventArgs e) =>
        _viewModel?.DetachViewport();

    private void OnViewportResized(object? sender, ViewportReadyEventArgs e) =>
        _viewModel?.ResizeViewport(e.Width, e.Height);

    private void OnViewportGesture(object? sender, ViewportGestureEventArgs e)
    {
        if (_viewModel is null)
            return;

        switch (e.Kind)
        {
            case ViewportGestureKind.Orbit:
                _viewModel.OrbitViewport(e.DeltaX, e.DeltaY);
                break;
            case ViewportGestureKind.Pan:
                _viewModel.PanViewport(e.DeltaX, e.DeltaY);
                break;
            case ViewportGestureKind.Zoom:
                _viewModel.ZoomViewport(e.DeltaY);
                break;
        }
    }

    private void OnExitRequested(object? sender, EventArgs e) => Close();

    private void OnClosed(object? sender, EventArgs e)
    {
        Viewport.Ready -= OnViewportReady;
        Viewport.Failed -= OnViewportFailed;
        Viewport.HostDetached -= OnViewportHostDetached;
        Viewport.Resized -= OnViewportResized;
        Viewport.Gesture -= OnViewportGesture;
        PropertyChanged -= OnWindowPropertyChanged;
        Closing -= OnClosing;

        if (_viewModel is not null)
        {
            _viewModel.ExitRequested -= OnExitRequested;
            _viewModel.Dispose();
            _viewModel = null;
        }
    }
}
