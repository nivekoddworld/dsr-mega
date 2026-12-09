using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using KilnEditor.Views;

namespace KilnEditor.Services;

/// <summary>Window-backed implementation of <see cref="IDialogService"/>.</summary>
public sealed class WindowDialogService : IDialogService
{
    private static readonly FilePickerFileType DocumentFileType = new("FLVER documents")
    {
        Patterns = new[]
        {
            "*.flver", "*.flver.dcx",
            "*.partsbnd", "*.partsbnd.dcx",
            "*.chrbnd", "*.chrbnd.dcx",
            "*.bnd", "*.bnd.dcx",
        },
    };

    private readonly Window _owner;

    public WindowDialogService(Window owner) => _owner = owner;

    public async Task<string?> OpenDocumentAsync()
    {
        var files = await _owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open document",
            AllowMultiple = false,
            FileTypeFilter = new[] { DocumentFileType },
        });

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> SaveDocumentAsync(string suggestedFileName)
    {
        var file = await _owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save document as",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = "flver",
            FileTypeChoices = new[] { DocumentFileType },
            ShowOverwritePrompt = true,
        });

        return file?.TryGetLocalPath();
    }

    public Task ShowErrorAsync(string title, string message) =>
        MessageDialog.ShowAsync(_owner, title, message);

    public Task<ConfirmResult> ConfirmAsync(
        string title, string message, string primaryLabel, string? secondaryLabel = null)
    {
        if (secondaryLabel is null)
        {
            return ConfirmDialog.ShowAsync(_owner, title, message,
                (primaryLabel, ConfirmResult.Primary),
                ("Cancel", ConfirmResult.Cancel));
        }

        return ConfirmDialog.ShowAsync(_owner, title, message,
            (primaryLabel, ConfirmResult.Primary),
            (secondaryLabel, ConfirmResult.Secondary),
            ("Cancel", ConfirmResult.Cancel));
    }

    public Task ShowAboutAsync() => AboutWindow.ShowAsync(_owner);

    public Task<EditorPreferences?> ShowPreferencesAsync(EditorPreferences current) =>
        PreferencesWindow.ShowAsync(_owner, current);
}
