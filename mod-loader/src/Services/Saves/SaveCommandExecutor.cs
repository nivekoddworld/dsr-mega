using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DarkSoulsModLoader.Services.Saves;

/// <summary>
/// Executes one save-manager command against disk. Serialization (JSON) and owner/standalone
/// decoration are added by <see cref="SaveCommandGateway"/>.
/// </summary>
public sealed class SaveCommandExecutor
{
    private readonly ConfigService _config;
    private readonly SaveRequest _request;
    private readonly SaveRepository _repository = new();

    public SaveCommandExecutor(ConfigService config, SaveRequest request)
    {
        _config = config;
        _request = request;
    }

    public async Task<SaveOutcome> ExecuteAsync()
    {
        try
        {
            var config = await _config.LoadConfigAsync();
            var settings = await ResolveAndPersistSettingsAsync(config);

            return _request.Command switch
            {
                "status" => Status(settings),
                "list" => List(settings),
                "list-all" => ListAll(settings),
                "import" => Import(settings),
                "load" => Load(settings),
                "rename" => Rename(settings),
                "delete" => Delete(settings),
                "backup-list" => BackupList(settings),
                "create-profile" => CreateProfile(settings),
                "select" => Select(settings),
                "configure" => Configure(settings),
                _ => SaveOutcome.Error($"Unknown save command: {_request.Command}"),
            };
        }
        catch (Exception ex)
        {
            return SaveOutcome.Error(ex.Message);
        }
    }

    // ── Settings ──────────────────────────────────────────────────────────────

    private sealed class Settings
    {
        public string ProfileRoot { get; init; } = "";
        public string BackupRoot { get; init; } = "";
        public int BackupRetention { get; init; }
        public string? LiveOverride { get; init; }
        public string Profile { get; init; } = "default";
        public string Folder { get; init; } = "";
    }

    private async Task<Settings> ResolveAndPersistSettingsAsync(AppConfig config)
    {
        bool dirty = false;

        if (_request.Command == "configure")
        {
            config.SaveProfileRoot = SavePathRules.NormalizeDirectoryOrNull(_request.ProfileRoot);
            config.SaveBackupRoot = SavePathRules.NormalizeDirectoryOrNull(_request.BackupRoot);
            config.SaveLivePath = SavePathRules.NormalizeDirectoryOrNull(_request.LivePath);
            if (_request.BackupRetention is int keep)
                config.SaveBackupRetention = SavePathRules.NormalizeRetention(keep);
            if (_request.Profile != null)
                config.SaveProfile = SavePathRules.NormalizeProfileName(_request.Profile);
            if (_request.Folder != null)
                config.SaveFolder = SavePathRules.NormalizeFolder(_request.Folder);
            dirty = true;
        }
        else
        {
            // A command that names a profile/folder makes that the owner's selection.
            if (!string.IsNullOrWhiteSpace(_request.Profile))
            {
                var selectedProfile = SavePathRules.NormalizeProfileName(_request.Profile);
                if (!string.Equals(config.SaveProfile, selectedProfile, StringComparison.OrdinalIgnoreCase))
                {
                    config.SaveProfile = selectedProfile;
                    dirty = true;
                }
            }

            if (_request.Folder != null)
            {
                var selectedFolder = SavePathRules.NormalizeFolder(_request.Folder);
                if (!string.Equals(config.SaveFolder, selectedFolder, StringComparison.OrdinalIgnoreCase))
                {
                    config.SaveFolder = selectedFolder;
                    dirty = true;
                }
            }
        }

        var profileRoot =
            FirstNonEmpty(
                SavePathRules.NormalizeDirectory(_request.ProfileRoot),
                SavePathRules.NormalizeDirectory(config.SaveProfileRoot)) ??
            SavePathRules.DefaultProfileRoot;

        var backupRoot =
            FirstNonEmpty(
                SavePathRules.NormalizeDirectory(_request.BackupRoot),
                SavePathRules.NormalizeDirectory(config.SaveBackupRoot)) ??
            SavePathRules.DefaultBackupRootFor(profileRoot);

        var retention = _request.BackupRetention
                        ?? (config.SaveBackupRetention > 0
                            ? config.SaveBackupRetention
                            : SavePathRules.DefaultBackupRetention);
        retention = SavePathRules.NormalizeRetention(retention);

        var profile = _request.Profile != null
            ? SavePathRules.NormalizeProfileName(_request.Profile)
            : SavePathRules.NormalizeProfileName(config.SaveProfile ?? "default");

        var folder = _request.Folder != null
            ? SavePathRules.NormalizeFolder(_request.Folder)
            : _request.Profile != null
                ? ""
                : SavePathRules.NormalizeFolder(config.SaveFolder ?? "");

        if (dirty)
            await _config.SaveConfigAsync(config);

        return new Settings
        {
            ProfileRoot = profileRoot,
            BackupRoot = backupRoot,
            BackupRetention = retention,
            LiveOverride = _request.LivePath ?? config.SaveLivePath,
            Profile = profile,
            Folder = folder,
        };
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    // ── Commands ──────────────────────────────────────────────────────────────

    private SaveOutcome Status(Settings s)
    {
        var live = SaveLiveLocator.Locate(s.LiveOverride);
        var gameRunning = SaveProcess.IsGameRunning();
        var profiles = _repository.ListProfiles(s.ProfileRoot, s.BackupRoot);
        var states = _repository.ListStates(s.ProfileRoot, s.Profile);
        var backups = _repository.ListBackups(s.BackupRoot);

        var payload = Start();
        payload["profileRoot"] = s.ProfileRoot;
        payload["backupRoot"] = s.BackupRoot;
        payload["backupRetention"] = s.BackupRetention;
        payload["selectedProfile"] = s.Profile;
        payload["selectedFolder"] = s.Folder;
        payload["profiles"] = profiles;
        payload["stateCount"] = states.Count;
        payload["backupCount"] = backups.Count;
        payload["gameRunning"] = gameRunning;
        payload["liveSavePath"] = live.Path;
        payload["liveSaveExists"] = live.Exists;
        payload["liveSaveSize"] = live.Exists && live.Path != null ? GetLengthSafe(live.Path) : 0;
        payload["liveSaveLastWriteUtc"] = live.Exists && live.Path != null
            ? File.GetLastWriteTimeUtc(live.Path).ToString("o")
            : null;
        payload["liveSaveOverrideUsed"] = live.OverrideUsed;
        payload["searchedLiveSavePaths"] = live.SearchedPaths;
        payload["serverTimeUtc"] = DateTime.UtcNow.ToString("o");

        var human = new List<string>
        {
            $"Live save:    {(live.Exists ? live.Path : "not found")}",
            $"Game running: {gameRunning}",
            $"Profiles:     {s.ProfileRoot}  (selected: {s.Profile}{(string.IsNullOrEmpty(s.Folder) ? "" : "/" + s.Folder)})",
            $"Savestates:   {states.Count}   Backups: {backups.Count} (keep {s.BackupRetention})",
        };
        if (!live.Exists)
            human.Add("Use --save-live <path> if the save is in a OneDrive-redirected or custom folder.");

        return SaveOutcome.Ok(payload, string.Join(Environment.NewLine, human));
    }

    private SaveOutcome List(Settings s)
    {
        var profiles = _repository.ListProfiles(s.ProfileRoot, s.BackupRoot);
        var states = _repository.ListStates(s.ProfileRoot, s.Profile);

        var payload = Start();
        payload["profileRoot"] = s.ProfileRoot;
        payload["backupRoot"] = s.BackupRoot;
        payload["backupRetention"] = s.BackupRetention;
        payload["selectedProfile"] = s.Profile;
        payload["selectedFolder"] = s.Folder;
        payload["profiles"] = profiles.Select(p => new Dictionary<string, object?>
        {
            ["name"] = p,
            ["stateCount"] = _repository.CountStates(s.ProfileRoot, p),
        }).ToList();
        payload["states"] = states.Select(StateJson).ToList();
        payload["stateCount"] = states.Count;

        var lines = new List<string>
        {
            $"Profile: {s.Profile}{(string.IsNullOrEmpty(s.Folder) ? "" : "/" + s.Folder)}  ({states.Count} savestate(s))",
        };
        foreach (var state in states)
            lines.Add($"  - {state.RelativePath}  {FormatSize(state.Size)}  {state.LastWriteUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
        if (states.Count == 0)
            lines.Add("  (none)");

        return SaveOutcome.Ok(payload, string.Join(Environment.NewLine, lines));
    }

    private SaveOutcome ListAll(Settings s)
    {
        var profiles = _repository.ListProfiles(s.ProfileRoot, s.BackupRoot);
        var entries = profiles.Select(p =>
        {
            var st = _repository.ListStates(s.ProfileRoot, p);
            return (name: p, states: st);
        }).ToList();

        var payload = Start();
        payload["profileRoot"] = s.ProfileRoot;
        payload["profiles"] = entries.Select(e => new Dictionary<string, object?>
        {
            ["name"] = e.name,
            ["stateCount"] = e.states.Count,
            ["states"] = e.states.Select(StateJson).ToList(),
        }).ToList();

        var lines = new List<string>();
        foreach (var e in entries)
        {
            lines.Add($"Profile: {e.name}  ({e.states.Count} savestate(s))");
            foreach (var state in e.states)
                lines.Add($"  - {state.RelativePath}  {FormatSize(state.Size)}  {state.LastWriteUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
        }
        if (entries.Count == 0) lines.Add("(no profiles)");
        return SaveOutcome.Ok(payload, string.Join(Environment.NewLine, lines));
    }

    private SaveOutcome BackupList(Settings s)
    {
        var backups = _repository.ListBackups(s.BackupRoot);
        var payload = Start();
        payload["backupRoot"] = s.BackupRoot;
        payload["backupRetention"] = s.BackupRetention;
        payload["backups"] = backups.Select(BackupJson).ToList();
        payload["backupCount"] = backups.Count;

        var lines = new List<string> { $"Backups: {backups.Count} (keep {s.BackupRetention})  {s.BackupRoot}" };
        foreach (var backup in backups)
            lines.Add($"  - {backup.Id}  {FormatSize(backup.Size)}  {backup.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
        if (backups.Count == 0)
            lines.Add("  (none)");

        return SaveOutcome.Ok(payload, string.Join(Environment.NewLine, lines));
    }

    private SaveOutcome Import(Settings s)
    {
        var live = SaveLiveLocator.Locate(s.LiveOverride);
        if (!live.Exists || live.Path == null)
            throw new FileNotFoundException(
                "Live save not found. " + DescribeSearched(live) + " Use --save-live <path> to point at DRAKS0005.sl2 or its folder.");

        var state = _repository.Import(live.Path, s.ProfileRoot, s.Profile, s.Folder, _request.Name);

        var payload = Start();
        payload["profileRoot"] = s.ProfileRoot;
        payload["selectedProfile"] = s.Profile;
        payload["selectedFolder"] = s.Folder;
        payload["liveSavePath"] = live.Path;
        payload["state"] = StateJson(state);

        var human =
            $"Imported {live.Path} -> {s.Profile}/{(string.IsNullOrEmpty(s.Folder) ? "" : s.Folder + "/")}{state.Name}{SavePathRules.SaveExtension} ({FormatSize(state.Size)}).";
        return SaveOutcome.Ok(payload, human);
    }

    private SaveOutcome Load(Settings s)
    {
        var live = SaveLiveLocator.Locate(s.LiveOverride);
        if (live.Path == null)
            throw new FileNotFoundException(
                "Live save path could not be resolved. " + DescribeSearched(live) + " Use --save-live <path>.");

        string sourcePath;
        SaveStateRecord? state = null;
        SaveBackupRecord? sourceBackup = null;

        if (!string.IsNullOrWhiteSpace(_request.Backup))
        {
            var id = SavePathRules.NormalizeBackupId(_request.Backup);
            sourceBackup = _repository.FindBackup(s.BackupRoot, id)
                ?? throw new FileNotFoundException($"Backup not found: {id}{SavePathRules.SaveExtension} in {s.BackupRoot}");
            sourcePath = sourceBackup.FilePath;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(_request.Name))
                throw new ArgumentException("--save-load needs --save-name <name> or --save-backup <id>.");
            var name = SavePathRules.NormalizeStateName(_request.Name);
            sourcePath = SavePathRules.StatePath(s.ProfileRoot, s.Profile, s.Folder, name);
            if (!File.Exists(sourcePath))
                throw new FileNotFoundException(
                    $"Savestate not found: {s.Profile}/{(string.IsNullOrEmpty(s.Folder) ? "" : s.Folder + "/")}{name}{SavePathRules.SaveExtension}");
            state = new SaveStateRecord
            {
                Name = name,
                Profile = s.Profile,
                Folder = s.Folder,
                RelativePath = (string.IsNullOrEmpty(s.Folder) ? "" : s.Folder + "/") + name + SavePathRules.SaveExtension,
                FilePath = sourcePath,
                Size = GetLengthSafe(sourcePath),
                LastWriteUtc = File.GetLastWriteTimeUtc(sourcePath),
            };
        }

        var gameRunning = SaveProcess.IsGameRunning();
        var load = _repository.Load(sourcePath, live.Path, s.BackupRoot, s.BackupRetention);

        var payload = Start();
        payload["profileRoot"] = s.ProfileRoot;
        payload["backupRoot"] = s.BackupRoot;
        payload["backupRetention"] = s.BackupRetention;
        payload["selectedProfile"] = s.Profile;
        payload["selectedFolder"] = s.Folder;
        payload["liveSavePath"] = live.Path;
        payload["sourceKind"] = sourceBackup != null ? "backup" : "savestate";
        payload["state"] = state == null ? null : StateJson(state);
        payload["sourceBackup"] = sourceBackup == null ? null : BackupJson(sourceBackup);
        payload["backupCreated"] = load.Backup != null;
        payload["backup"] = load.Backup == null ? null : BackupJson(load.Backup);
        payload["backupsPruned"] = load.BackupsPruned;
        payload["gameRunning"] = gameRunning;
        payload["warning"] = gameRunning
            ? "Dark Souls Remastered is running. The save change takes effect only at the main menu; do not continue from an in-game state."
            : null;

        var target = sourceBackup != null ? $"backup {sourceBackup.Id}" : $"{s.Profile}/{(string.IsNullOrEmpty(s.Folder) ? "" : s.Folder + "/")}{state!.Name}{SavePathRules.SaveExtension}";
        var human = $"Loaded {target} over {live.Path} ({FormatSize(GetLengthSafe(live.Path))}).";
        if (load.Backup != null)
            human += Environment.NewLine + $"Backup of the previous live save: {load.Backup.Id} (kept {s.BackupRetention}).";
        if (gameRunning)
            human += Environment.NewLine + "warning: the game is running; the change takes effect only at the main menu.";

        return SaveOutcome.Ok(payload, human);
    }

    private SaveOutcome Rename(Settings s)
    {
        if (string.IsNullOrWhiteSpace(_request.Name))
            throw new ArgumentException("--save-rename needs --save-name <name>.");
        if (string.IsNullOrWhiteSpace(_request.NewName))
            throw new ArgumentException("--save-rename needs --save-new-name <name>.");

        var newName = SavePathRules.NormalizeStateName(_request.NewName);
        var oldPath = SavePathRules.StatePath(s.ProfileRoot, s.Profile, s.Folder, _request.Name);
        var oldRecord = new SaveStateRecord
        {
            Name = SavePathRules.NormalizeStateName(_request.Name),
            Profile = s.Profile,
            Folder = s.Folder,
            RelativePath = (string.IsNullOrEmpty(s.Folder) ? "" : s.Folder + "/") +
                           SavePathRules.NormalizeStateName(_request.Name) + SavePathRules.SaveExtension,
            FilePath = oldPath,
            Size = GetLengthSafe(oldPath),
            LastWriteUtc = File.Exists(oldPath) ? File.GetLastWriteTimeUtc(oldPath) : DateTime.MinValue,
        };

        var state = _repository.Rename(s.ProfileRoot, s.Profile, s.Folder, _request.Name, newName);

        var payload = Start();
        payload["profileRoot"] = s.ProfileRoot;
        payload["selectedProfile"] = s.Profile;
        payload["selectedFolder"] = s.Folder;
        payload["old"] = StateJson(oldRecord);
        payload["state"] = StateJson(state);

        return SaveOutcome.Ok(payload, $"Renamed {oldRecord.Name} -> {state.Name}.");
    }

    private SaveOutcome Delete(Settings s)
    {
        if (string.IsNullOrWhiteSpace(_request.Name))
            throw new ArgumentException("--save-delete needs --save-name <name>.");

        var state = _repository.Delete(s.ProfileRoot, s.Profile, s.Folder, _request.Name);

        var payload = Start();
        payload["profileRoot"] = s.ProfileRoot;
        payload["selectedProfile"] = s.Profile;
        payload["selectedFolder"] = s.Folder;
        payload["state"] = StateJson(state);

        return SaveOutcome.Ok(payload, $"Deleted {state.RelativePath}.");
    }

    private SaveOutcome CreateProfile(Settings s)
    {
        _repository.EnsureProfile(s.ProfileRoot, s.Profile);
        var profiles = _repository.ListProfiles(s.ProfileRoot, s.BackupRoot);

        var payload = Start();
        payload["profileRoot"] = s.ProfileRoot;
        payload["selectedProfile"] = s.Profile;
        payload["selectedFolder"] = s.Folder;
        payload["profiles"] = profiles;

        return SaveOutcome.Ok(payload, $"Profile ready: {s.Profile}  ({s.ProfileRoot})");
    }

    private SaveOutcome Select(Settings s)
    {
        var payload = Start();
        payload["profileRoot"] = s.ProfileRoot;
        payload["selectedProfile"] = s.Profile;
        payload["selectedFolder"] = s.Folder;

        return SaveOutcome.Ok(payload, $"Selected profile: {s.Profile}{(string.IsNullOrEmpty(s.Folder) ? "" : "/" + s.Folder)}");
    }

    private SaveOutcome Configure(Settings s)
    {
        var payload = Start();
        payload["profileRoot"] = s.ProfileRoot;
        payload["backupRoot"] = s.BackupRoot;
        payload["backupRetention"] = s.BackupRetention;
        payload["selectedProfile"] = s.Profile;
        payload["selectedFolder"] = s.Folder;
        payload["liveSavePath"] = SaveLiveLocator.Locate(s.LiveOverride).Path;

        return SaveOutcome.Ok(payload, "Save manager settings updated.");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static Dictionary<string, object?> Start() => new() { ["success"] = true };

    private static Dictionary<string, object?> StateJson(SaveStateRecord state) => new()
    {
        ["name"] = state.Name,
        ["profile"] = state.Profile,
        ["folder"] = state.Folder,
        ["relativePath"] = state.RelativePath,
        ["file"] = state.FilePath,
        ["size"] = state.Size,
        ["lastWriteUtc"] = state.LastWriteUtc == DateTime.MinValue ? null : state.LastWriteUtc.ToString("o"),
        ["lastWriteLocal"] = state.LastWriteUtc == DateTime.MinValue ? null : state.LastWriteUtc.ToLocalTime().ToString("o"),
    };

    private static Dictionary<string, object?> BackupJson(SaveBackupRecord backup) => new()
    {
        ["id"] = backup.Id,
        ["file"] = backup.FilePath,
        ["size"] = backup.Size,
        ["createdUtc"] = backup.CreatedUtc.ToString("o"),
        ["createdLocal"] = backup.CreatedUtc.ToLocalTime().ToString("o"),
    };

    private static string DescribeSearched(LiveSaveInfo live) =>
        live.SearchedPaths.Count == 0
            ? ""
            : "Searched: " + string.Join("; ", live.SearchedPaths) + ".";

    private static long GetLengthSafe(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return 0; }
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
}
