using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using KilnEditor.Services;

namespace KilnEditor.Views;

/// <summary>
/// Small reusable confirmation window. Buttons are supplied by the caller, so the same dialog
/// covers Delete/Cancel and Save/Discard/Cancel. Closing without a choice returns Cancel.
/// </summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog()
    {
        InitializeComponent();
    }

    public ConfirmDialog(string title, string message,
        IReadOnlyList<(string Label, ConfirmResult Result)> buttons) : this()
    {
        Title = title;
        MessageText.Text = message;

        foreach (var (label, result) in buttons)
        {
            var button = new Button
            {
                Content = label,
                MinWidth = 96,
                IsDefault = result == ConfirmResult.Primary,
                IsCancel = result == ConfirmResult.Cancel,
            };

            var captured = result;
            button.Click += (_, _) => Close(captured);
            ButtonPanel.Children.Add(button);
        }
    }

    public static Task<ConfirmResult> ShowAsync(
        Window owner, string title, string message,
        params (string Label, ConfirmResult Result)[] buttons) =>
        new ConfirmDialog(title, message, buttons).ShowDialog<ConfirmResult>(owner);
}
