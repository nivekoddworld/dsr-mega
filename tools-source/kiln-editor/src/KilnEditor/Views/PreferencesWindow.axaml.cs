using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using KilnEditor.Services;
using KilnEditor.ViewModels;

namespace KilnEditor.Views;

public partial class PreferencesWindow : Window
{
    private readonly PreferencesViewModel _preferences;

    private PreferencesWindow(PreferencesViewModel preferences)
    {
        InitializeComponent();
        _preferences = preferences;
        DataContext = preferences;
    }

    /// <summary>Shows the dialog and returns the edited preferences only when Save was clicked.</summary>
    public static Task<EditorPreferences?> ShowAsync(Window owner, EditorPreferences current)
    {
        var window = new PreferencesWindow(new PreferencesViewModel(current));
        return window.ShowDialog<EditorPreferences?>(owner);
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        _preferences.Apply();
        Close(_preferences.Source);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
