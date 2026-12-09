using System;
using CommunityToolkit.Mvvm.ComponentModel;
using KilnEditor.Services;

namespace KilnEditor.ViewModels;

/// <summary>Editable copy of the preferences owned by the Preferences window.</summary>
public sealed partial class PreferencesViewModel : ObservableObject
{
    public EditorPreferences Source { get; }

    [ObservableProperty]
    private int _maxFps;

    [ObservableProperty]
    private bool _showGrid;

    [ObservableProperty]
    private bool _dedicatedRenderThread;

    public PreferencesViewModel(EditorPreferences source)
    {
        Source = source;
        _maxFps = source.MaxFps;
        _showGrid = source.ShowGrid;
        _dedicatedRenderThread = source.DedicatedRenderThread;
    }

    /// <summary>Commits the edits and returns whether anything changed.</summary>
    public bool Apply()
    {
        var changed = Source.MaxFps != MaxFps || Source.ShowGrid != ShowGrid ||
                      Source.DedicatedRenderThread != DedicatedRenderThread;
        Source.MaxFps = MaxFps;
        Source.ShowGrid = ShowGrid;
        Source.DedicatedRenderThread = DedicatedRenderThread;
        if (changed)
            Source.Save();

        return changed;
    }
}
