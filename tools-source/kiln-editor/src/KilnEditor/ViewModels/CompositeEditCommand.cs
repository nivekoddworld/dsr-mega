using System.Collections.Generic;
using KilnEditor.Core.Editing;

namespace KilnEditor.ViewModels;

/// <summary>
/// Groups several Core edit commands into one undo step, so a single inspector Apply
/// (e.g. name + translation + rotation + scale) is one Ctrl+Z. Reverts in reverse order.
/// </summary>
internal sealed class CompositeEditCommand : IEditCommand
{
    private readonly IReadOnlyList<IEditCommand> _commands;

    public CompositeEditCommand(IReadOnlyList<IEditCommand> commands) => _commands = commands;

    public string Name => _commands.Count == 1 ? _commands[0].Name : $"Edit ({_commands.Count} changes)";

    public void Apply()
    {
        var applied = 0;
        try
        {
            foreach (var command in _commands)
            {
                command.Apply();
                applied++;
            }
        }
        catch
        {
            // Leave the document as it was if a later command fails mid-apply.
            for (var i = applied - 1; i >= 0; i--)
                _commands[i].Revert();
            throw;
        }
    }

    public void Revert()
    {
        for (var i = _commands.Count - 1; i >= 0; i--)
            _commands[i].Revert();
    }
}
