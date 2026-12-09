namespace KilnEditor.Core.Editing;

/// <summary>
/// One reversible document change. Commands capture the values they replace and restore them
/// in <see cref="Revert"/>; they never depend on the UI or on previous commands.
/// </summary>
public interface IEditCommand
{
    /// <summary>Short human-readable description, e.g. "Rename mesh".</summary>
    string Name { get; }

    void Apply();

    void Revert();
}

/// <summary>Undo/redo stack. Executing a new command clears the redo branch.</summary>
public sealed class EditHistory
{
    private readonly Stack<IEditCommand> _undo = new();
    private readonly Stack<IEditCommand> _redo = new();

    /// <summary>Raised whenever the undo/redo availability changes.</summary>
    public event EventHandler? Changed;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public string? UndoName => _undo.Count > 0 ? _undo.Peek().Name : null;

    public string? RedoName => _redo.Count > 0 ? _redo.Peek().Name : null;

    public void Execute(IEditCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        command.Apply();
        _undo.Push(command);
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Undo()
    {
        if (_undo.Count == 0)
            return;

        var command = _undo.Pop();
        command.Revert();
        _redo.Push(command);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Redo()
    {
        if (_redo.Count == 0)
            return;

        var command = _redo.Pop();
        command.Apply();
        _undo.Push(command);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
