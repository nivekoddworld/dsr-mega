using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;

namespace KilnEditor.ViewModels;

/// <summary>One read-only "name: value" row in the inspector.</summary>
public sealed record InspectorProperty(string Name, string Value);

/// <summary>
/// Base for the editable inspector panels. Each concrete view model snapshots one tree item and
/// turns its fields into Core <c>DocumentCommands</c> through <see cref="IEditorShell"/>; the shell
/// owns undo/redo and the tree refresh. A successful edit replaces the whole inspector, so the
/// displayed values always come from the document.
/// </summary>
public abstract partial class InspectorViewModel : ObservableObject
{
    protected InspectorViewModel(IEditorShell shell) => Shell = shell;

    protected IEditorShell Shell { get; }

    public abstract string Kind { get; }

    public abstract int Index { get; }

    public abstract string Title { get; }

    public abstract string Subtitle { get; }

    public abstract IReadOnlyList<InspectorProperty> Stats { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorMessage = string.Empty;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    protected void ClearError() => ErrorMessage = string.Empty;

    /// <summary>Shows a failure that the shell already reported in the status bar.</summary>
    protected void ShowError(string message) => ErrorMessage = message;

    /// <summary>Shows a parse error detected before the shell ran, mirroring it to the status bar.</summary>
    protected void Fail(string message)
    {
        ErrorMessage = message;
        Shell.SetStatus(message);
    }

    public static string FormatVector(Vector3 value) =>
        string.Format(CultureInfo.InvariantCulture, "({0:0.####}, {1:0.####}, {2:0.####})",
            value.X, value.Y, value.Z);
}
