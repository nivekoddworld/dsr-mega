using System.Threading.Tasks;

namespace KilnEditor.Services;

/// <summary>Result of a confirmation dialog. Closing the dialog counts as Cancel.</summary>
public enum ConfirmResult
{
    Cancel = 0,
    Primary = 1,
    Secondary = 2,
}

/// <summary>
/// Shell dialogs and file pickers. Implemented by the view so the view model never touches
/// Avalonia windows directly.
/// </summary>
public interface IDialogService
{
    /// <summary>Shows the open picker; returns the chosen local path or null when cancelled.</summary>
    Task<string?> OpenDocumentAsync();

    /// <summary>Shows the save-as picker; returns the chosen local path or null when cancelled.</summary>
    Task<string?> SaveDocumentAsync(string suggestedFileName);

    Task ShowErrorAsync(string title, string message);

    /// <summary>
    /// Shows a confirmation with a primary action, an optional secondary action and Cancel.
    /// Closing the dialog returns <see cref="ConfirmResult.Cancel"/>.
    /// </summary>
    Task<ConfirmResult> ConfirmAsync(
        string title, string message, string primaryLabel, string? secondaryLabel = null);

    Task ShowAboutAsync();

    /// <summary>Shows the Preferences window; returns the edited copy only when Save was clicked.</summary>
    Task<EditorPreferences?> ShowPreferencesAsync(EditorPreferences current);
}
