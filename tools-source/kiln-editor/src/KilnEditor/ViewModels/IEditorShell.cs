using System;
using System.Threading.Tasks;
using KilnEditor.Core.Documents;
using KilnEditor.Core.Editing;

namespace KilnEditor.ViewModels;

/// <summary>
/// The editing surface the inspector view models use. Implemented by
/// <see cref="MainWindowViewModel"/>; every edit goes through the shell's
/// <see cref="EditHistory"/> so undo/redo and the tree refresh stay consistent.
/// </summary>
public interface IEditorShell
{
    FlverDocument Document { get; }

    /// <summary>
    /// Builds the commands, executes them as one undo step and reports the resulting status.
    /// Returns null on success, or the error text (also written to the status bar) on failure.
    /// </summary>
    string? TryExecute(string successMessage, params Func<IEditCommand>[] factories);

    /// <summary>Confirms, then deletes a mesh. Selection is dropped because the row disappears.</summary>
    Task DeleteMeshAsync(int meshIndex);

    /// <summary>Moves a mesh by <paramref name="offset"/> and keeps it selected at its new index.</summary>
    void MoveMesh(int meshIndex, int offset);

    void SetStatus(string message);
}

public enum InspectorKind
{
    Mesh,
    Material,
    Bone,
    Dummy,
}
