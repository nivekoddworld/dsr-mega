using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace KilnEditor.Views;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = "Version " + (typeof(AboutWindow).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");
    }

    public static Task ShowAsync(Window owner) => new AboutWindow().ShowDialog(owner);

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
