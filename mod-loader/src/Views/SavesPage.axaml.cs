using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DarkSoulsModLoader.ViewModels;

namespace DarkSoulsModLoader.Views;

public partial class SavesPage : UserControl
{
    public SavesPage()
    {
        InitializeComponent();
    }

    private SavesPageViewModel? Vm => DataContext as SavesPageViewModel;

    private async void OnRefresh(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.RefreshAsync();
    }

    private async void OnImport(object? sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        var name = this.FindControl<TextBox>("ImportNameInput")?.Text;
        await Vm.ImportAsync(name);
    }

    private async void OnLoadSelected(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.LoadSelectedAsync();
    }

    private async void OnLoadBackup(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.LoadBackupAsync();
    }

    private async void OnRename(object? sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        var newName = this.FindControl<TextBox>("RenameNameInput")?.Text;
        await Vm.RenameSelectedAsync(newName);
    }

    private async void OnDelete(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.DeleteSelectedAsync();
    }

    private async void OnCreateProfile(object? sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        var name = this.FindControl<TextBox>("NewProfileInput")?.Text;
        await Vm.CreateProfileAsync(name);
    }

    private async void OnSaveSettings(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.SaveSettingsAsync();
    }

    private async void OnOpenProfileFolder(object? sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        var path = await Vm.GetProfileFolderForOpenAsync();
        if (path == null || !Directory.Exists(path)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    private async void OnBrowseProfileRoot(object? sender, RoutedEventArgs e)
    {
        var folder = await PickFolderAsync("Choose the profile root");
        if (folder != null && Vm != null)
        {
            Vm.ProfileRoot = folder;
            await Vm.SaveSettingsAsync();
        }
    }

    private async void OnBrowseBackupRoot(object? sender, RoutedEventArgs e)
    {
        var folder = await PickFolderAsync("Choose the backup folder");
        if (folder != null && Vm != null)
        {
            Vm.BackupRoot = folder;
            await Vm.SaveSettingsAsync();
        }
    }

    private async void OnBrowseLiveSave(object? sender, RoutedEventArgs e)
    {
        var folder = await PickFolderAsync("Choose the DARK SOULS REMASTERED save folder");
        if (folder != null && Vm != null)
        {
            Vm.LiveSaveOverride = folder;
            await Vm.SaveSettingsAsync();
        }
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        if (this.VisualRoot is not Window window) return null;
        var dialog = new OpenFolderDialog();
        var folder = await dialog.ShowAsync(window);
        return string.IsNullOrWhiteSpace(folder) ? null : folder;
    }
}
