using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using DarkSoulsModLoader.Services;
using DarkSoulsModLoader.Services.Saves;

namespace DarkSoulsModLoader.ViewModels;

/// <summary>
/// Saves page. All save state is owned by the running GUI: commands go through
/// <see cref="SaveCommandGateway"/>, which either executes here or forwards to the owner.
/// </summary>
public class SavesPageViewModel : INotifyPropertyChanged
{
    private readonly ConfigService _configService;

    private string _profileRoot = "";
    private string _backupRoot = "";
    private string _liveSaveOverride = "";
    private string _backupRetentionText = SavePathRules.DefaultBackupRetention.ToString(CultureInfo.InvariantCulture);
    private string _selectedProfile = "default";
    private string _selectedFolder = "";
    private SaveStateItem? _selectedState;
    private SaveBackupItem? _selectedBackup;
    private string _liveSavePath = "(detecting...)";
    private string _liveSaveStatus = "";
    private string _gameRunningText = "";
    private string _lastWriteText = "";
    private string _statusText = "Loading...";
    private string _errorMessage = "";
    private bool _hasError;
    private bool _suppressSelection;
    private bool _refreshing;
    private bool _refreshPending;
    private bool _initialized;

    public SavesPageViewModel(ConfigService configService)
    {
        _configService = configService;
        SaveUiState.PageLoaded = true;
        SaveUiState.StateChanged += OnSaveStateChanged;
        _ = InitializeAsync();
    }

    public ObservableCollection<string> Profiles { get; } = new();
    public ObservableCollection<SaveStateItem> States { get; } = new();
    public ObservableCollection<SaveBackupItem> Backups { get; } = new();

    public string ProfileRoot
    {
        get => _profileRoot;
        set => SetProperty(ref _profileRoot, value);
    }

    public string BackupRoot
    {
        get => _backupRoot;
        set => SetProperty(ref _backupRoot, value);
    }

    public string LiveSaveOverride
    {
        get => _liveSaveOverride;
        set => SetProperty(ref _liveSaveOverride, value);
    }

    public string BackupRetentionText
    {
        get => _backupRetentionText;
        set => SetProperty(ref _backupRetentionText, value);
    }

    public string SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            if (!SetProperty(ref _selectedProfile, value)) return;
            if (!_initialized || _suppressSelection) return;
            _selectedFolder = "";
            OnPropertyChanged(nameof(SelectedFolder));
            _ = RefreshAsync();
        }
    }

    public string SelectedFolder
    {
        get => _selectedFolder;
        set => SetProperty(ref _selectedFolder, value);
    }

    public SaveStateItem? SelectedState
    {
        get => _selectedState;
        set => SetProperty(ref _selectedState, value);
    }

    public SaveBackupItem? SelectedBackup
    {
        get => _selectedBackup;
        set => SetProperty(ref _selectedBackup, value);
    }

    public string LiveSavePath
    {
        get => _liveSavePath;
        set => SetProperty(ref _liveSavePath, value);
    }

    public string LiveSaveStatus
    {
        get => _liveSaveStatus;
        set => SetProperty(ref _liveSaveStatus, value);
    }

    public string GameRunningText
    {
        get => _gameRunningText;
        set => SetProperty(ref _gameRunningText, value);
    }

    public string LastWriteText
    {
        get => _lastWriteText;
        set => SetProperty(ref _lastWriteText, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        set => SetProperty(ref _errorMessage, value);
    }

    public bool HasError
    {
        get => _hasError;
        set => SetProperty(ref _hasError, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private async Task InitializeAsync()
    {
        try
        {
            var config = await _configService.LoadConfigAsync();
            ProfileRoot = config.SaveProfileRoot ?? SavePathRules.DefaultProfileRoot;
            BackupRoot = config.SaveBackupRoot ?? "";
            LiveSaveOverride = config.SaveLivePath ?? "";
            BackupRetentionText = (config.SaveBackupRetention > 0
                ? config.SaveBackupRetention
                : SavePathRules.DefaultBackupRetention).ToString(CultureInfo.InvariantCulture);
            _suppressSelection = true;
            SelectedProfile = config.SaveProfile ?? "default";
            SelectedFolder = config.SaveFolder ?? "";
            _suppressSelection = false;
            _initialized = true;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            SetError(ex.Message);
        }
    }

    private void OnSaveStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() => _ = RefreshAsync());
    }

    public async Task RefreshAsync()
    {
        if (_refreshing)
        {
            _refreshPending = true;
            return;
        }

        _refreshing = true;
        try
        {
            do
            {
                _refreshPending = false;
                await RefreshOnceAsync();
            }
            while (_refreshPending);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private async Task RefreshOnceAsync()
    {
        try
        {
            ClearError();

            var listResponse = await SaveCommandGateway.ExecuteAsync(BaseRequest("list"));
            var list = Parse<ListPayload>(listResponse);
            if (list == null || !list.Success)
                SetError(list?.Error ?? ParseError(listResponse));
            else
                ApplyList(list);

            var statusResponse = await SaveCommandGateway.ExecuteAsync(BaseRequest("status"));
            var status = Parse<StatusPayload>(statusResponse);
            if (status == null || !status.Success)
            {
                if (!HasError) SetError(status?.Error ?? ParseError(statusResponse));
            }
            else
            {
                ApplyStatus(status);
            }

            var backupsResponse = await SaveCommandGateway.ExecuteAsync(BaseRequest("backup-list"));
            var backups = Parse<BackupListPayload>(backupsResponse);
            if (backups == null || !backups.Success)
            {
                if (!HasError) SetError(backups?.Error ?? ParseError(backupsResponse));
            }
            else
            {
                ApplyBackups(backups);
            }

            if (!HasError)
                StatusText = "Ready.";
        }
        catch (SaveOwnerUnavailableException ex)
        {
            SetError(ex.Message);
        }
        catch (Exception ex)
        {
            SetError(ex.Message);
        }
    }

    // ── Actions ───────────────────────────────────────────────────────────────

    public async Task ImportAsync(string? name)
    {
        var request = BaseRequest("import");
        request.Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        var response = await RunAsync(request);
        if (response == null) return;
        var stateName = ExtractStateName(response);
        StatusText = stateName == null ? "Imported the live save." : $"Imported savestate {stateName}.";
        await RefreshAsync();
    }

    public async Task LoadSelectedAsync()
    {
        if (SelectedState == null)
        {
            SetError("Select a savestate in the list first.");
            return;
        }

        var request = BaseRequest("load");
        request.Profile = SelectedState.Profile;
        request.Folder = SelectedState.Folder;
        request.Name = SelectedState.Name;
        var response = await RunAsync(request);
        if (response == null) return;

        var warning = ExtractString(response.Json, "warning");
        StatusText = warning == null
            ? $"Loaded {SelectedState.DisplayName} over the live save. A backup was written first."
            : warning;
        await RefreshAsync();
    }

    public async Task LoadBackupAsync()
    {
        if (SelectedBackup == null)
        {
            SetError("Select a backup in the list first.");
            return;
        }

        var request = BaseRequest("load");
        request.Name = null;
        request.Backup = SelectedBackup.Id;
        var response = await RunAsync(request);
        if (response == null) return;

        var warning = ExtractString(response.Json, "warning");
        StatusText = warning == null
            ? $"Loaded backup {SelectedBackup.Id} over the live save. A new backup was written first."
            : warning;
        await RefreshAsync();
    }

    public async Task RenameSelectedAsync(string? newName)
    {
        if (SelectedState == null)
        {
            SetError("Select a savestate in the list first.");
            return;
        }
        if (string.IsNullOrWhiteSpace(newName))
        {
            SetError("Type a new name for the savestate.");
            return;
        }

        var request = BaseRequest("rename");
        request.Profile = SelectedState.Profile;
        request.Folder = SelectedState.Folder;
        request.Name = SelectedState.Name;
        request.NewName = newName.Trim();
        var response = await RunAsync(request);
        if (response == null) return;
        StatusText = $"Renamed {SelectedState.Name} -> {newName.Trim()}.";
        await RefreshAsync();
    }

    public async Task DeleteSelectedAsync()
    {
        if (SelectedState == null)
        {
            SetError("Select a savestate in the list first.");
            return;
        }

        var request = BaseRequest("delete");
        request.Profile = SelectedState.Profile;
        request.Folder = SelectedState.Folder;
        request.Name = SelectedState.Name;
        var response = await RunAsync(request);
        if (response == null) return;
        StatusText = $"Deleted {SelectedState.DisplayName}.";
        SelectedState = null;
        await RefreshAsync();
    }

    public async Task CreateProfileAsync(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            SetError("Type a profile name first.");
            return;
        }

        var request = BaseRequest("create-profile");
        request.Profile = name.Trim();
        request.Folder = "";
        var response = await RunAsync(request);
        if (response == null) return;

        _suppressSelection = true;
        SelectedProfile = request.Profile;
        SelectedFolder = "";
        _suppressSelection = false;
        StatusText = $"Profile ready: {request.Profile}.";
        await RefreshAsync();
    }

    public async Task SaveSettingsAsync()
    {
        var request = BaseRequest("configure");
        request.ProfileRoot = NullIfEmpty(ProfileRoot);
        request.BackupRoot = NullIfEmpty(BackupRoot);
        request.LivePath = NullIfEmpty(LiveSaveOverride);
        request.BackupRetention = ParseRetention();
        request.Profile = string.IsNullOrWhiteSpace(SelectedProfile) ? null : SelectedProfile;
        request.Folder = SelectedFolder ?? "";

        var response = await RunAsync(request);
        if (response == null) return;
        StatusText = "Save manager settings updated.";
        await RefreshAsync();
    }

    public async Task<string?> GetProfileFolderForOpenAsync()
    {
        var request = BaseRequest("create-profile");
        request.Profile = string.IsNullOrWhiteSpace(SelectedProfile) ? null : SelectedProfile;
        request.Folder = "";
        var response = await RunAsync(request);
        if (response == null) return null;
        await RefreshAsync();
        return Path.Combine(ProfileRoot, SelectedProfile);
    }

    private async Task<SaveResponse?> RunAsync(SaveRequest request)
    {
        try
        {
            ClearError();
            var response = await SaveCommandGateway.ExecuteAsync(request);
            if (response.ExitCode != 0)
            {
                SetError(ParseError(response));
                return null;
            }
            return response;
        }
        catch (SaveOwnerUnavailableException ex)
        {
            SetError(ex.Message);
            return null;
        }
        catch (Exception ex)
        {
            SetError(ex.Message);
            return null;
        }
    }

    // ── Applying payloads ─────────────────────────────────────────────────────

    private void ApplyList(ListPayload list)
    {
        var previousState = SelectedState?.RelativePath;

        if (!string.IsNullOrWhiteSpace(list.ProfileRoot))
            ProfileRoot = list.ProfileRoot;
        if (!string.IsNullOrWhiteSpace(list.BackupRoot))
            BackupRoot = list.BackupRoot;
        if (list.BackupRetention is int retention && retention > 0)
            BackupRetentionText = retention.ToString(CultureInfo.InvariantCulture);

        _suppressSelection = true;
        Profiles.Clear();
        foreach (var profile in list.Profiles ?? new())
            Profiles.Add(profile.Name);

        if (!string.IsNullOrWhiteSpace(list.SelectedProfile) && !Profiles.Contains(list.SelectedProfile))
            Profiles.Add(list.SelectedProfile);
        if (Profiles.Count == 0)
            Profiles.Add("default");

        SelectedProfile = list.SelectedProfile ?? SelectedProfile;
        SelectedFolder = list.SelectedFolder ?? "";
        _suppressSelection = false;

        States.Clear();
        foreach (var state in list.States ?? new())
            States.Add(new SaveStateItem(state));

        SelectedState = previousState == null
            ? null
            : States.FirstOrDefault(s => string.Equals(s.RelativePath, previousState, StringComparison.OrdinalIgnoreCase));

        // ItemsSource changes can transiently clear the ComboBox selection; push the owner's
        // selection back to the binding once the collection has settled.
        Dispatcher.UIThread.Post(() =>
        {
            OnPropertyChanged(nameof(SelectedProfile));
            OnPropertyChanged(nameof(SelectedFolder));
        });
    }

    private void ApplyStatus(StatusPayload status)
    {
        LiveSavePath = string.IsNullOrWhiteSpace(status.LiveSavePath) ? "(not found)" : status.LiveSavePath!;
        LiveSaveStatus = status.LiveSaveExists
            ? $"{FormatSize(status.LiveSaveSize)}  -  live save found"
            : "not found - use the override below for OneDrive or a custom install";
        GameRunningText = status.GameRunning
            ? "Game: RUNNING - a load applies only at the main menu"
            : "Game: not running";
        LastWriteText = status.LiveSaveLastWriteUtc == null
            ? "Last write: -"
            : "Last write: " + FormatTimestamp(status.LiveSaveLastWriteUtc);
    }

    private void ApplyBackups(BackupListPayload payload)
    {
        var previousId = SelectedBackup?.Id;

        Backups.Clear();
        foreach (var backup in payload.Backups ?? new())
            Backups.Add(new SaveBackupItem(backup));

        SelectedBackup = previousId == null
            ? null
            : Backups.FirstOrDefault(b => string.Equals(b.Id, previousId, StringComparison.OrdinalIgnoreCase));
    }

    // ── Requests and formatting ───────────────────────────────────────────────

    private SaveRequest BaseRequest(string command) => new()
    {
        Command = command,
        ProfileRoot = NullIfEmpty(ProfileRoot),
        BackupRoot = NullIfEmpty(BackupRoot),
        BackupRetention = ParseRetention(),
        LivePath = NullIfEmpty(LiveSaveOverride),
        Profile = string.IsNullOrWhiteSpace(SelectedProfile) ? null : SelectedProfile,
        Folder = SelectedFolder ?? "",
        ClientPid = Environment.ProcessId,
    };

    private int ParseRetention() =>
        int.TryParse(BackupRetentionText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value > 0
            ? SavePathRules.NormalizeRetention(value)
            : SavePathRules.DefaultBackupRetention;

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static T? Parse<T>(SaveResponse response) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(
                response.Json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch
        {
            return null;
        }
    }

    private static string ParseError(SaveResponse response)
    {
        try
        {
            using var document = JsonDocument.Parse(response.Json);
            if (document.RootElement.TryGetProperty("error", out var error))
                return error.GetString() ?? response.Human;
        }
        catch { }
        return string.IsNullOrWhiteSpace(response.Human) ? "Save command failed." : response.Human;
    }

    private static string? ExtractStateName(SaveResponse response)
    {
        try
        {
            using var document = JsonDocument.Parse(response.Json);
            if (document.RootElement.TryGetProperty("state", out var state) &&
                state.ValueKind == JsonValueKind.Object &&
                state.TryGetProperty("name", out var name))
                return name.GetString();
        }
        catch { }
        return null;
    }

    private static string? ExtractString(string json, string property)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty(property, out var value) &&
                value.ValueKind == JsonValueKind.String)
                return value.GetString();
        }
        catch { }
        return null;
    }

    private static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB" };
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.0} {units[unit]}";
    }

    private static string FormatTimestamp(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return "-";
        return DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
            ? dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
            : iso;
    }

    private void SetError(string message)
    {
        ErrorMessage = message;
        HasError = true;
    }

    private void ClearError()
    {
        ErrorMessage = "";
        HasError = false;
    }

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    // ── Payload DTOs ──────────────────────────────────────────────────────────

    public sealed class ProfilePayload
    {
        public string Name { get; set; } = "";
        public int StateCount { get; set; }
    }

    public sealed class StatePayload
    {
        public string Name { get; set; } = "";
        public string Profile { get; set; } = "";
        public string Folder { get; set; } = "";
        public string RelativePath { get; set; } = "";
        public string File { get; set; } = "";
        public long Size { get; set; }
        public string? LastWriteLocal { get; set; }
    }

    public sealed class BackupPayload
    {
        public string Id { get; set; } = "";
        public string File { get; set; } = "";
        public long Size { get; set; }
        public string? CreatedLocal { get; set; }
    }

    public sealed class ListPayload
    {
        public bool Success { get; set; }
        public string? Error { get; set; }
        public string? ProfileRoot { get; set; }
        public string? BackupRoot { get; set; }
        public int? BackupRetention { get; set; }
        public string? SelectedProfile { get; set; }
        public string? SelectedFolder { get; set; }
        public List<ProfilePayload>? Profiles { get; set; }
        public List<StatePayload>? States { get; set; }
        public int StateCount { get; set; }
    }

    public sealed class StatusPayload
    {
        public bool Success { get; set; }
        public string? Error { get; set; }
        public bool GameRunning { get; set; }
        public string? LiveSavePath { get; set; }
        public bool LiveSaveExists { get; set; }
        public long LiveSaveSize { get; set; }
        public string? LiveSaveLastWriteUtc { get; set; }
    }

    public sealed class BackupListPayload
    {
        public bool Success { get; set; }
        public string? Error { get; set; }
        public string? BackupRoot { get; set; }
        public int? BackupRetention { get; set; }
        public List<BackupPayload>? Backups { get; set; }
        public int BackupCount { get; set; }
    }

    public sealed class SaveStateItem
    {
        private readonly StatePayload _payload;
        public SaveStateItem(StatePayload payload) { _payload = payload; }

        public string Name => _payload.Name;
        public string Profile => _payload.Profile;
        public string Folder => _payload.Folder;
        public string RelativePath => _payload.RelativePath;
        public string DisplayName => string.IsNullOrEmpty(_payload.Folder)
            ? _payload.Name
            : $"{_payload.Folder}/{_payload.Name}";
        public string Details => $"{FormatSize(_payload.Size)}  -  {FormatTimestamp(_payload.LastWriteLocal)}";
    }

    public sealed class SaveBackupItem
    {
        private readonly BackupPayload _payload;
        public SaveBackupItem(BackupPayload payload) { _payload = payload; }

        public string Id => _payload.Id;
        public string DisplayName => _payload.Id;
        public string Details => $"{FormatSize(_payload.Size)}  -  {FormatTimestamp(_payload.CreatedLocal)}";
    }
}
