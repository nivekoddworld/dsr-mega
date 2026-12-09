using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace KilnEditor.Views;

public partial class MessageDialog : Window
{
    public MessageDialog()
    {
        InitializeComponent();
    }

    public MessageDialog(string title, string message) : this()
    {
        Title = title;
        MessageText.Text = message;
    }

    public static Task ShowAsync(Window owner, string title, string message) =>
        new MessageDialog(title, message).ShowDialog(owner);

    private void OnOk(object? sender, RoutedEventArgs e) => Close();
}
