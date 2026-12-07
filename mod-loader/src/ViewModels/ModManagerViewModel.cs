using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.IO;
using DarkSoulsModLoader.Services;
using DS1MegaRando.IO;

namespace DarkSoulsModLoader.ViewModels;

/// <summary>
/// ViewModel for the mod browser/manager page.
/// Exposes discovered mods, handles enable/disable, configuration.
/// </summary>
public class ModManagerViewModel : INotifyPropertyChanged
{
    private readonly ModService _modService;
    private ModItemViewModel? _selectedMod;
    private ConfigEditorViewModel? _configEditor;
    private bool _showConfigEditor;

    public ObservableCollection<ModItemViewModel> Mods { get; } = new();
    public ObservableCollection<ContentModItemViewModel> ContentMods { get; } = new();

    private string _statusMessage = "";
    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public bool HasContentMods => ContentMods.Count > 0;
    private string? _pendingForceUninstallId;

    public ModItemViewModel? SelectedMod
    {
        get => _selectedMod;
        set
        {
            if (SetProperty(ref _selectedMod, value))
            {
                if (value != null)
                {
                    ShowConfigEditor = true;
                    _ = _configEditor?.LoadConfigAsync(value.Name);
                }
            }
        }
    }

    public ConfigEditorViewModel? ConfigEditor
    {
        get => _configEditor;
        set => SetProperty(ref _configEditor, value);
    }

    public bool ShowConfigEditor
    {
        get => _showConfigEditor;
        set => SetProperty(ref _showConfigEditor, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ModManagerViewModel(ModService modService, ConfigService configService = null!)
    {
        _modService = modService;
        _configEditor = new ConfigEditorViewModel(modService);
    }

    public async Task LoadModsAsync()
    {
        var discoveredMods = await _modService.DiscoverModsAsync();
        var excludedSet = new HashSet<string>(_modService.ExcludedMods, StringComparer.OrdinalIgnoreCase);

        Mods.Clear();
        foreach (var mod in discoveredMods.OrderBy(m => m.Name))
        {
            if (!excludedSet.Contains(mod.Name))
            {
                Mods.Add(new ModItemViewModel(mod, _modService));
            }
        }
    }

    public async Task RefreshAsync()
    {
        await LoadModsAsync();
        LoadContentMods();
    }

    // ── Content mods (loose game files) ───────────────────────────────────────

    private ContentModService? GetContentService() =>
        string.IsNullOrWhiteSpace(_modService.GameDirectory) ? null : new ContentModService(_modService.GameDirectory);

    public void LoadContentMods()
    {
        ContentMods.Clear();
        var svc = GetContentService();
        if (svc != null)
        {
            foreach (var m in svc.GetInstalled())
                ContentMods.Add(new ContentModItemViewModel(m));
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasContentMods)));
    }

    public void InstallContentMod(string zipPath)
    {
        var svc = GetContentService();
        if (svc == null) { StatusMessage = "Set the game directory in Settings first."; return; }

        var result = svc.Install(zipPath);
        LoadContentMods();

        if (result.Success)
            StatusMessage = $"Installed {result.Mod!.Info.Name} ({result.Mod.Files.Count} file(s)). It is applied when you launch from the Launch page and removed when the game closes.";
        else
            StatusMessage = "Install failed: " + result.Error +
                (result.Conflicts.Count > 0 ? "  Conflicts: " + string.Join("; ", result.Conflicts.Take(3)) : "");
    }

    /// <summary>First click warns if files changed since install; clicking again forces the restore.</summary>
    public void UninstallContentMod(string id)
    {
        var svc = GetContentService();
        if (svc == null) return;

        bool force = _pendingForceUninstallId == id;
        var result = svc.Uninstall(id, force);

        if (!result.Success && result.ModifiedSinceInstall.Count > 0)
        {
            _pendingForceUninstallId = id;
            StatusMessage = $"{result.ModifiedSinceInstall.Count} file(s) changed since install (e.g. {result.ModifiedSinceInstall[0]}). " +
                            "Uninstall will overwrite them with the originals — click ✕ again to continue.";
            return;
        }

        _pendingForceUninstallId = null;
        StatusMessage = result.Success ? "Content mod uninstalled." : "Uninstall failed: " + result.Error;
        LoadContentMods();
    }

    public async Task UninstallModAsync(string modName)
    {
        try
        {
            await _modService.DeleteModAsync(modName);
            await LoadModsAsync();
            ShowConfigEditor = false;
            SelectedMod = null;
            StatusMessage = $"Removed {modName}.";
        }
        catch (Exception ex)
        {
            // Most common cause: the DLL is locked because the game is running.
            StatusMessage = $"Could not remove {modName}: {ex.Message}";
        }
    }

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (!Equals(field, value))
        {
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
            return true;
        }
        return false;
    }
}

public class ContentModItemViewModel
{
    public string Id { get; }
    public string Title { get; }
    public string Detail { get; }

    public ContentModItemViewModel(ContentModService.InstalledMod m)
    {
        Id = m.Id;
        string ver = string.IsNullOrWhiteSpace(m.Info.Version) ? "" : $" v{m.Info.Version}";
        string by  = string.IsNullOrWhiteSpace(m.Info.Author)  ? "" : $" — {m.Info.Author}";
        Title  = m.Info.Name + ver + by;
        Detail = (m.Applied ? "ACTIVE · " : "") + $"{m.Files.Count} file(s)" + (string.IsNullOrWhiteSpace(m.Info.Description) ? "" : $" · {m.Info.Description}");
    }
}

/// <summary>
/// ViewModel for an individual mod item in the list.
/// </summary>
public class ModItemViewModel : INotifyPropertyChanged
{
    private readonly ModService _modService;
    private ModInfo _modInfo;
    private bool _isEnabled;

    public string Name => _modInfo.Name;
    public string DllPath => _modInfo.DllPath;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled != value)
            {
                _isEnabled = value;
                _modInfo.IsEnabled = value;
                OnPropertyChanged();
                _ = _modService.SetModEnabledAsync(Name, value);
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ModItemViewModel(ModInfo modInfo, ModService modService)
    {
        _modInfo = modInfo;
        _isEnabled = modInfo.IsEnabled;
        _modService = modService;
    }

    public async Task SaveConfigAsync(Dictionary<string, object> config)
    {
        await _modService.SaveConfigAsync(Name, config);
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
