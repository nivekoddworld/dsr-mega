using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using DS1MegaRando.IO;
using Microsoft.Win32;

namespace DarkSoulsModLoader.Services;

/// <summary>Everything that controls one game launch. GUI defaults: installed mods, revert on close, auto Steam.</summary>
public class LaunchOptions
{
    /// <summary>true = force Steam, false = start the exe directly, null = auto-detect.</summary>
    public bool? UseSteam { get; set; }

    /// <summary>Content mod packages (.zip or folder) for this launch only.</summary>
    public List<string> ContentMods { get; } = new();

    /// <summary>Code mod .dll files or folders for this launch only.</summary>
    public List<string> CodeMods { get; } = new();

    /// <summary>Character slot (0-9) for the AutoLoad mod; null = off.</summary>
    public int? AutoLoadCharacter { get; set; }

    /// <summary>Write mods/.hotreload so the in-game host reloads mod DLLs when they change.</summary>
    public bool HotReload { get; set; }

    /// <summary>Also use mods installed through the GUI. False = only the mods listed above (everything else is paused/reverted).</summary>
    public bool IncludeInstalled { get; set; } = true;

    /// <summary>Undo all content/code mod changes when the game closes.</summary>
    public bool RevertOnClose { get; set; } = true;

    /// <summary>Apply mods and stop — do not start the game.</summary>
    public bool NoLaunch { get; set; }

    /// <summary>Wait for the game to exit. False = return once the game process is running.</summary>
    public bool Wait { get; set; } = true;

    public TimeSpan SteamStartTimeout { get; set; } = TimeSpan.FromSeconds(120);

    /// <summary>Progress messages (also raised as StatusChanged).</summary>
    public Action<string>? Log { get; set; }
}

public class GameLaunchService
{
    private const string GameProcessName = "DarkSoulsRemastered";
    private const int SteamAppId = 570940;

    private readonly string _gameDirectory;
    private readonly string _injectorDllPath;
    private readonly string _modsDirectory;
    private readonly string _lockFile;
    private readonly ModService? _modService;
    private Process? _gameProcess;

    public event EventHandler<string>? StatusChanged;

    public GameLaunchService(string gameDirectory, ModService? modService = null)
    {
        _modService = modService;
        _gameDirectory = gameDirectory;
        _injectorDllPath = Path.Combine(gameDirectory, "dinput8.dll");
        _modsDirectory = Path.Combine(gameDirectory, "mods");
        _lockFile = Path.Combine(_modsDirectory, ".launch-lock.json");
    }

    /// <summary>
    /// Validates the game directory and required files before launch.
    /// </summary>
    public ValidationResult ValidateGameDirectory()
    {
        var errors = new List<string>();

        if (!Directory.Exists(_gameDirectory))
            errors.Add($"Game directory not found: {_gameDirectory}");

        var dsrExePath = Path.Combine(_gameDirectory, "DarkSoulsRemastered.exe");
        if (!File.Exists(dsrExePath))
            errors.Add($"DarkSoulsRemastered.exe not found at {dsrExePath}");

        return new ValidationResult
        {
            IsValid = errors.Count == 0,
            Errors = errors,
            InjectorMissing = !IsInjectorPresent
        };
    }

    /// <summary>GUI launch: installed mods, revert on close, Steam auto-detected.</summary>
    public Task<GameLaunchResult> LaunchGameAsync() => LaunchAsync(new LaunchOptions());

    /// <summary>
    /// Applies the requested content/code mods, deploys the code-mod framework only if a code mod is
    /// active, launches the game (Steam or direct exe), and — if RevertOnClose — undoes everything
    /// when the game exits.
    /// </summary>
    public async Task<GameLaunchResult> LaunchAsync(LaunchOptions o)
    {
        var content = new ContentModService(_gameDirectory);
        var framework = new FrameworkDeployService(_gameDirectory);
        var code = new CodeModSessionService(_gameDirectory, _modService?.ExcludedMods ?? Array.Empty<string>());
        var result = new GameLaunchResult();
        bool persistent = false; // true once we deliberately leave changes in place

        void Say(string m) { OnStatusChanged(m); o.Log?.Invoke(m); }
        GameLaunchResult Fail(string msg)
        {
            var errs = CleanupAll(content, code, framework);
            result.IsSuccess = false;
            result.Message = msg + (errs.Count > 0 ? "\n(cleanup problems: " + string.Join("; ", errs) + ")" : "");
            DeleteLock();
            return result;
        }

        try
        {
            var validation = ValidateGameDirectory();
            if (!validation.IsValid)
                return Fail(string.Join("\n", validation.Errors));

            if (!o.NoLaunch && Process.GetProcessesByName(GameProcessName).Length > 0)
                return Fail("Dark Souls Remastered is already running. Close it and try again.");

            if (o.UseSteam == true && FindSteamRoot() == null)
                return Fail("--steam was requested but Steam was not found on this machine.");

            if (o.RevertOnClose && !o.Wait && !o.NoLaunch)
                return Fail("Reverting on game close requires waiting for the game (do not combine with --no-wait).");

            WriteLock(o.RevertOnClose && !o.NoLaunch);

            // ── 1. Content mods ──────────────────────────────────────────────
            var ids = new List<string>();
            if (o.IncludeInstalled)
                ids.AddRange(content.GetInstalled().Select(m => m.Id));

            foreach (var path in o.ContentMods)
            {
                var r = content.Install(path, session: true);
                if (!r.Success)
                    return Fail($"Content mod '{path}': {r.Error}" +
                                (r.Conflicts.Count > 0 ? " Conflicts: " + string.Join("; ", r.Conflicts.Take(5)) : ""));
                ids.Add(r.Mod!.Id);
                result.ContentMods.Add(r.Mod.Info.Name);
            }
            if (o.IncludeInstalled)
                result.ContentMods.AddRange(content.GetInstalled().Where(m => !m.Session && ids.Contains(m.Id)).Select(m => m.Info.Name));

            if (!o.IncludeInstalled)
            {
                // Isolation: anything else still applied from an earlier run is put back to vanilla.
                var others = content.GetInstalled().Where(m => m.Applied && !ids.Contains(m.Id)).Select(m => m.Id).ToList();
                if (others.Count > 0)
                {
                    Say($"Reverting {others.Count} other applied content mod(s) for an isolated launch.");
                    content.RevertAll(others);
                }
            }

            var applyErrors = content.ApplyAll(ids);
            if (applyErrors.Count > 0)
                return Fail("Could not apply content mods: " + string.Join("; ", applyErrors));
            if (result.ContentMods.Count > 0) Say($"Applied {result.ContentMods.Count} content mod(s): {string.Join(", ", result.ContentMods)}");

            // ── 2. Code mods ─────────────────────────────────────────────────
            if (o.CodeMods.Count > 0 || !o.IncludeInstalled || o.HotReload)
            {
                var err = code.Begin(o.CodeMods, isolate: !o.IncludeInstalled, o.AutoLoadCharacter, o.HotReload);
                if (err != null) return Fail(err);
            }

            int codeMods = 0;
            if (_modService != null)
            {
                var excluded = new HashSet<string>(_modService.ExcludedMods, StringComparer.OrdinalIgnoreCase);
                var enabled = (await _modService.GetEnabledModsAsync()).Where(m => !excluded.Contains(m.Name)).ToList();
                codeMods = enabled.Count;
                result.CodeMods.AddRange(enabled.Select(m => m.Name));
            }

            if (codeMods > 0)
            {
                var err = framework.Deploy();
                if (err != null) return Fail(err);
                result.FrameworkDeployed = true;
                Say($"Mod framework deployed ({codeMods} code mod(s): {string.Join(", ", result.CodeMods)}).");
            }
            else
            {
                framework.Remove(); // no code mods → make sure none of our framework files are left behind
                Say("No code mods active — mod framework not deployed.");
            }

            // ── 3. Apply-only mode ───────────────────────────────────────────
            if (o.NoLaunch)
            {
                persistent = true;
                result.IsSuccess = true;
                result.Message = "Mods applied; game not launched.";
                return result;
            }

            // ── 4. Launch ────────────────────────────────────────────────────
            bool viaSteam = o.UseSteam ?? ShouldLaunchViaSteam();
            result.UsedSteam = viaSteam;

            if (viaSteam)
            {
                // Steam copies must be started by Steam, otherwise the game dies with "Failed to initialize Steam."
                Say("Launching Dark Souls Remastered via Steam...");
                Process.Start(new ProcessStartInfo { FileName = $"steam://run/{SteamAppId}", UseShellExecute = true });

                Say("Waiting for the game to start (Steam may need a moment)...");
                _gameProcess = await WaitForGameProcessAsync(o.SteamStartTimeout);
                if (_gameProcess == null)
                    return Fail($"Steam did not start the game within {o.SteamStartTimeout.TotalSeconds:0} seconds.");
            }
            else
            {
                Say("Launching Dark Souls Remastered (direct exe, no Steam)...");
                _gameProcess = Process.Start(new ProcessStartInfo
                {
                    FileName = Path.Combine(_gameDirectory, "DarkSoulsRemastered.exe"),
                    WorkingDirectory = _gameDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }

            if (_gameProcess == null)
                return Fail("Failed to start game process");

            result.Pid = _gameProcess.Id;
            Say($"Game running (PID: {_gameProcess.Id})");

            if (!o.Wait)
            {
                persistent = true;
                result.IsSuccess = true;
                result.Message = "Game started; not waiting for exit. Changes stay applied until you run --revert.";
                return result;
            }

            // ── 5. Wait, then restore ────────────────────────────────────────
            // A process found by name (Steam launch) was not started by us, so Windows refuses to
            // report its exit code — treat that as "unknown" rather than an error.
            int? exitCode = await Task.Run(() =>
            {
                _gameProcess.WaitForExit();
                try { return (int?)_gameProcess.ExitCode; }
                catch (InvalidOperationException) { return null; }
            });
            string exitText = exitCode?.ToString() ?? "unknown";

            result.ExitCode = exitCode;
            result.IsSuccess = true;
            result.Message = "Game exited.";

            if (o.RevertOnClose)
            {
                var errs = CleanupAll(content, code, framework);
                result.Reverted = errs.Count == 0;
                if (errs.Count > 0) result.Message += " Cleanup problems: " + string.Join("; ", errs);
                Say($"Game exited (code {exitText}); mod changes reverted" + (errs.Count > 0 ? " (with problems)" : "") + ".");
            }
            else
            {
                persistent = true;
                Say($"Game exited (code {exitText}); mod changes left in place (run --revert to undo).");
            }
            return result;
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
        finally
        {
            if (persistent || result.IsSuccess) DeleteLock();
        }
    }

    // ── Cleanup / recovery ────────────────────────────────────────────────────

    /// <summary>Undoes everything the loader may have changed: applied content mods, session mods, code session, framework.</summary>
    public List<string> CleanupAll()
    {
        var errors = CleanupAll(new ContentModService(_gameDirectory),
            new CodeModSessionService(_gameDirectory, _modService?.ExcludedMods ?? Array.Empty<string>()),
            new FrameworkDeployService(_gameDirectory));
        DeleteLock();
        return errors;
    }

    private static List<string> CleanupAll(ContentModService content, CodeModSessionService code, FrameworkDeployService framework)
    {
        var errors = new List<string>(content.RevertAll());
        errors.AddRange(content.RemoveSessionMods());
        var ce = code.End(); if (ce != null) errors.Add(ce);
        var fe = framework.Remove(); if (fe != null) errors.Add(fe);
        return errors;
    }

    /// <summary>
    /// Crash safety net: if a previous launch with revert-on-close was interrupted (the loader died),
    /// undo it — but only if that loader is gone and the game is not running.
    /// Launches that deliberately left changes in place are not touched.
    /// </summary>
    public void RecoverIfGameClosed()
    {
        if (string.IsNullOrWhiteSpace(_gameDirectory) || !File.Exists(_lockFile)) return;
        if (Process.GetProcessesByName(GameProcessName).Length > 0) return;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(_lockFile));
            int pid = doc.RootElement.GetProperty("pid").GetInt32();
            bool revert = doc.RootElement.GetProperty("revertOnClose").GetBoolean();
            if (pid != Environment.ProcessId && IsAlive(pid)) return; // another loader still owns the session
            if (revert) CleanupAll();
            else DeleteLock();
        }
        catch { DeleteLock(); }
    }

    private static bool IsAlive(int pid)
    {
        try { return !Process.GetProcessById(pid).HasExited; } catch { return false; }
    }

    private void WriteLock(bool revertOnClose)
    {
        Directory.CreateDirectory(_modsDirectory);
        File.WriteAllText(_lockFile, JsonSerializer.Serialize(new { pid = Environment.ProcessId, revertOnClose }));
    }

    private void DeleteLock() { try { if (File.Exists(_lockFile)) File.Delete(_lockFile); } catch { } }

    // ── Steam detection ───────────────────────────────────────────────────────

    /// <summary>
    /// True when this is a Steam copy of the game and Steam is installed. Anything else
    /// (GOG/no-Steam copy, or Steam missing) falls back to starting the exe directly.
    /// </summary>
    public bool ShouldLaunchViaSteam()
    {
        bool steamCopy =
            File.Exists(Path.Combine(_gameDirectory, "steam_api64.dll")) ||
            _gameDirectory.Replace('\\', '/').Contains("/steamapps/", StringComparison.OrdinalIgnoreCase);

        return steamCopy && FindSteamRoot() != null;
    }

    private static async Task<Process?> WaitForGameProcessAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var p = Process.GetProcessesByName(GameProcessName).FirstOrDefault();
            if (p != null) return p;
            await Task.Delay(1000);
        }
        return null;
    }

    /// <summary>
    /// Get the current game process, if running.
    /// </summary>
    public Process? GetGameProcess() => _gameProcess;

    /// <summary>
    /// Check if the game is currently running.
    /// </summary>
    public bool IsGameRunning => _gameProcess?.HasExited == false;

    /// <summary>
    /// Check if the mod injector is present.
    /// </summary>
    public bool IsInjectorPresent => File.Exists(_injectorDllPath);

    private void OnStatusChanged(string status)
    {
        StatusChanged?.Invoke(this, status);
    }

    /// <summary>
    /// Attempt to auto-detect DSR installation directory from Steam.
    /// </summary>
    public static string? FindDarkSoulsRemastered()
    {
        var steamPath = FindSteamRoot();
        if (string.IsNullOrEmpty(steamPath))
            return null;

        // Check common Steam library locations
        var libraryPaths = new List<string>
        {
            Path.Combine(steamPath, "steamapps", "common", "DARK SOULS REMASTERED"),
            Path.Combine(steamPath, "steamapps", "common", "DARK SOULS Remastered"),
            Path.Combine(steamPath, "steamapps", "common", "DarkSoulsRemastered"),
        };

        foreach (var path in libraryPaths)
        {
            if (Directory.Exists(path) && File.Exists(Path.Combine(path, "DarkSoulsRemastered.exe")))
                return path;
        }

        return null;
    }

    public static string? FindSteamRoot()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            try
            {
                var steamPath = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
                if (!string.IsNullOrEmpty(steamPath) && Directory.Exists(steamPath))
                    return steamPath;
            }
            catch { }

            // Fallback to common paths
            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam")
            };

            return candidates.FirstOrDefault(Directory.Exists);
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var linuxPaths = new[]
        {
            Path.Combine(home, ".steam", "steam"),
            Path.Combine(home, ".local", "share", "Steam"),
            Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam")
        };

        return linuxPaths.FirstOrDefault(Directory.Exists);
    }
}

public class ValidationResult
{
    public bool IsValid { get; set; }
    public List<string> Errors { get; set; } = new();
    public bool InjectorMissing { get; set; }
}

public class GameLaunchResult
{
    public bool IsSuccess { get; set; }
    public string Message { get; set; } = "";
    public int? ExitCode { get; set; }
    public int? Pid { get; set; }
    public bool UsedSteam { get; set; }
    public bool FrameworkDeployed { get; set; }
    public bool Reverted { get; set; }
    public List<string> ContentMods { get; } = new();
    public List<string> CodeMods { get; } = new();

    public static GameLaunchResult SuccessResult(int exitCode) =>
        new() { IsSuccess = true, Message = "Game launched successfully", ExitCode = exitCode };

    public static GameLaunchResult Failed(string message) =>
        new() { IsSuccess = false, Message = message };
}
