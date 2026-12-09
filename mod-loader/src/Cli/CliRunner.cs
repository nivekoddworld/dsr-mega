using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using DarkSoulsModLoader.Services;
using DarkSoulsModLoader.Services.Saves;
using DS1MegaRando.IO;

namespace DarkSoulsModLoader.Cli;

/// <summary>Runs a parsed command line without any UI. Returns the process exit code.</summary>
public class CliRunner
{
    private static readonly JsonSerializerOptions JsonOut = new() { WriteIndented = true };

    private readonly CliOptions _o;
    private StreamWriter? _log;

    public CliRunner(CliOptions options) { _o = options; }

    // ── Output ────────────────────────────────────────────────────────────────

    /// <summary>Progress line: stdout normally, stderr with --json, nothing with --quiet; always to --log-file.</summary>
    public void Progress(string message)
    {
        _log?.WriteLine($"{DateTime.Now:HH:mm:ss} {message}");
        if (_o.Quiet) return;
        if (_o.Json) Console.Error.WriteLine(message); else Console.WriteLine(message);
    }

    /// <summary>Finds the built AutoLoad mod: next to the exe (bundled-mods/), or in the repo build output.</summary>
    private static string? FindAutoLoadMod()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            foreach (var rel in new[] { "bundled-mods/DS1Mod.AutoLoad", "bundled-mods/DS1Mod.AutoLoad/bin/Release/net10.0-windows" })
            {
                var c = Path.Combine(dir.FullName, rel);
                if (File.Exists(Path.Combine(c, "DS1Mod.AutoLoad.dll"))) return c;
            }
            dir = dir.Parent;
        }
        return null;
    }

    private int Fail(string message, int code = 1)
    {
        _log?.WriteLine($"{DateTime.Now:HH:mm:ss} ERROR {message}");
        if (_o.Json) Console.Out.WriteLine(JsonSerializer.Serialize(new { success = false, error = message }, JsonOut));
        else Console.Error.WriteLine("error: " + message);
        return code;
    }

    private void Result(object json, string humanSummary)
    {
        if (_o.Json) Console.Out.WriteLine(JsonSerializer.Serialize(json, JsonOut));
        else if (!_o.Quiet) Console.WriteLine(humanSummary);
    }

    // ── Entry ─────────────────────────────────────────────────────────────────

    public async Task<int> RunAsync()
    {
        try
        {
            if (_o.LogFile != null)
                _log = new StreamWriter(_o.LogFile, append: true) { AutoFlush = true };

            if (_o.Error != null) return Fail(_o.Error, 2);
            if (_o.Help) { Console.Out.WriteLine(CliOptions.HelpText); return 0; }
            if (_o.Version)
            {
                Console.Out.WriteLine(Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0");
                return 0;
            }

            if (_o.IsSaveAction)
                return await RunSaveAsync();

            string? gameDir = await ResolveGameDirAsync();
            if (gameDir == null)
                return Fail("Game folder not found. Pass --game-dir <path> or set it once in the GUI.", 1);

            if (_o.SaveGameDir)
            {
                await new ConfigService().SetGameDirectoryAsync(gameDir);
                Progress($"Saved game folder: {gameDir}");
                bool hasExe = File.Exists(Path.Combine(gameDir, "DarkSoulsRemastered.exe"));
                if (!_o.List && !_o.Validate && !_o.Revert && !_o.WantsLaunch)
                {
                    Result(new { success = true, savedGameDir = gameDir, looksLikeDsr = hasExe },
                           $"Saved game folder: {gameDir}" + (hasExe ? "" : "\nwarning: DarkSoulsRemastered.exe not found there - is this the right folder?"));
                    return 0;
                }
            }

            var modService = new ModService(gameDir);
            var launcher = new GameLaunchService(gameDir, modService);
            launcher.RecoverIfGameClosed(); // undo anything a crashed revert-on-close session left behind

            if (_o.List) return await ListAsync(gameDir, modService, launcher);
            if (_o.Validate) return Validate(gameDir);
            if (_o.Revert) return Revert(launcher, gameDir);
            return await LaunchAsync(gameDir, modService, launcher);
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
        finally
        {
            _log?.Dispose();
        }
    }

    private async Task<string?> ResolveGameDirAsync()
    {
        if (!string.IsNullOrWhiteSpace(_o.GameDir))
            return Directory.Exists(_o.GameDir) ? Path.GetFullPath(_o.GameDir) : null;

        var config = new ConfigService();
        await config.InitializeAsync();
        var saved = await config.GetGameDirectoryAsync();
        if (!string.IsNullOrWhiteSpace(saved) && Directory.Exists(saved)) return saved;

        return GameLaunchService.FindDarkSoulsRemastered();
    }

    // ── Saves ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Save commands do not need a game folder. They either go to the running owner (one writer)
    /// or run standalone under the config lock; a broken owner is a failure, never a fallback.
    /// </summary>
    private async Task<int> RunSaveAsync()
    {
        var request = new SaveRequest
        {
            Command = _o.SaveCommand ?? "",
            ProfileRoot = _o.SaveProfileRoot,
            BackupRoot = _o.SaveBackupRoot,
            BackupRetention = _o.SaveBackupKeep,
            LivePath = _o.SaveLivePath,
            Profile = _o.SaveProfile,
            Folder = _o.SaveFolder,
            Name = _o.SaveName,
            NewName = _o.SaveNewName,
            Backup = _o.SaveBackup,
            ClientPid = Environment.ProcessId,
        };

        try
        {
            _log?.WriteLine($"{DateTime.Now:HH:mm:ss} save {request.Command}");

            var response = await SaveCommandGateway.ExecuteAsync(request);

            if (_o.Json) Console.Out.WriteLine(response.Json);
            else if (!_o.Quiet) Console.WriteLine(response.Human);

            _log?.WriteLine($"{DateTime.Now:HH:mm:ss} save {request.Command} exit {response.ExitCode} ({response.Json.Length} bytes of JSON)");
            return response.ExitCode;
        }
        catch (SaveOwnerUnavailableException ex)
        {
            return Fail(ex.Message, 1);
        }
        catch (Exception ex)
        {
            return Fail(ex.Message, 1);
        }
    }

    // ── Launch ────────────────────────────────────────────────────────────────

    private async Task<int> LaunchAsync(string gameDir, ModService modService, GameLaunchService launcher)
    {
        var lo = new LaunchOptions
        {
            UseSteam = _o.UseSteam,
            IncludeInstalled = _o.IncludeInstalled,
            RevertOnClose = _o.RevertOnGameClose,
            NoLaunch = _o.NoLaunch,
            Wait = !_o.NoWait,
            SteamStartTimeout = TimeSpan.FromSeconds(_o.SteamTimeoutSeconds),
            Log = Progress,
        };
        lo.ContentMods.AddRange(_o.ContentMods.Select(Path.GetFullPath));
        lo.CodeMods.AddRange(_o.CodeMods.Select(Path.GetFullPath));
        lo.HotReload = _o.HotReload;
        if (_o.AutoLoadCharacter != null)
        {
            var al = FindAutoLoadMod();
            if (al == null) return Fail("AutoLoad mod not found. Build bundled-mods/DS1Mod.AutoLoad (dotnet build -c Release) or place it in bundled-mods/DS1Mod.AutoLoad next to the loader.");
            lo.CodeMods.Add(al);
            lo.AutoLoadCharacter = _o.AutoLoadCharacter;
        }

        Progress($"Game folder: {gameDir}");
        var r = await launcher.LaunchAsync(lo);

        var json = new
        {
            success = r.IsSuccess,
            message = r.Message,
            gameDir,
            launched = !_o.NoLaunch && r.IsSuccess,
            usedSteam = r.UsedSteam,
            pid = r.Pid,
            gameExitCode = r.ExitCode,
            contentMods = r.ContentMods,
            codeMods = r.CodeMods,
            frameworkDeployed = r.FrameworkDeployed,
            revertedOnClose = r.Reverted,
        };

        if (!r.IsSuccess) return Fail(r.Message);
        Result(json, r.Message);
        return 0;
    }

    // ── Revert ────────────────────────────────────────────────────────────────

    private int Revert(GameLaunchService launcher, string gameDir)
    {
        var errors = launcher.CleanupAll();
        if (errors.Count > 0) return Fail("Revert problems: " + string.Join("; ", errors));
        Result(new { success = true, message = "All content/code mod changes reverted.", gameDir },
               "All content mod, code mod and framework changes reverted.");
        return 0;
    }

    // ── Validate ──────────────────────────────────────────────────────────────

    private int Validate(string gameDir)
    {
        var content = new ContentModService(gameDir);
        bool allOk = true;
        var items = new List<object>();

        foreach (var path in _o.ContentMods.Select(Path.GetFullPath))
        {
            var rep = content.Validate(path);
            allOk &= rep.Valid;
            items.Add(new
            {
                kind = "content", path, valid = rep.Valid,
                name = rep.Info?.Name, version = rep.Info?.Version,
                errors = rep.Errors, warnings = rep.Warnings,
                newFiles = rep.NewFiles, overwrittenFiles = rep.OverwrittenFiles, conflicts = rep.Conflicts,
            });

            Progress($"[content] {path}: {(rep.Valid ? "OK" : "INVALID")}" + (rep.Info != null ? $"  ({rep.Info.Name})" : ""));
            foreach (var e in rep.Errors) Progress("   error:   " + e);
            foreach (var w in rep.Warnings) Progress("   warning: " + w);
            Progress($"   {rep.NewFiles.Count} new file(s), {rep.OverwrittenFiles.Count} overwritten");
            foreach (var f in rep.OverwrittenFiles.Take(20)) Progress("   overwrites " + f);
        }

        foreach (var path in _o.CodeMods.Select(Path.GetFullPath))
        {
            var err = CodeModSessionService.ValidatePath(path);
            allOk &= err == null;
            items.Add(new { kind = "code", path, valid = err == null, errors = err == null ? Array.Empty<string>() : new[] { err } });
            Progress($"[code] {path}: {(err == null ? "OK" : "INVALID — " + err)}");
        }

        if (_o.Json) Console.Out.WriteLine(JsonSerializer.Serialize(new { success = allOk, results = items }, JsonOut));
        return allOk ? 0 : 1;
    }

    // ── List / status ─────────────────────────────────────────────────────────

    private async Task<int> ListAsync(string gameDir, ModService modService, GameLaunchService launcher)
    {
        var content = new ContentModService(gameDir).GetInstalled();
        var code = await modService.DiscoverModsAsync();
        var excluded = new HashSet<string>(modService.ExcludedMods, StringComparer.OrdinalIgnoreCase);

        var info = new
        {
            success = true,
            gameDir,
            gameExeFound = File.Exists(Path.Combine(gameDir, "DarkSoulsRemastered.exe")),
            steamInstalled = GameLaunchService.FindSteamRoot() != null,
            steamCopy = launcher.ShouldLaunchViaSteam(),
            gameRunning = System.Diagnostics.Process.GetProcessesByName("DarkSoulsRemastered").Length > 0,
            frameworkDeployed = new FrameworkDeployService(gameDir).IsDeployed,
            codeSessionActive = new CodeModSessionService(gameDir, modService.ExcludedMods).IsActive,
            contentMods = content.Select(m => new
            {
                id = m.Id, name = m.Info.Name, version = m.Info.Version, author = m.Info.Author,
                applied = m.Applied, session = m.Session, files = m.Files.Select(f => f.Path).ToList(),
            }),
            codeMods = code.Where(m => !excluded.Contains(m.Name)).Select(m => new { name = m.Name, enabled = m.IsEnabled, path = m.DllPath }),
        };

        if (_o.Json) { Console.Out.WriteLine(JsonSerializer.Serialize(info, JsonOut)); return 0; }

        Console.WriteLine($"Game folder:   {info.gameDir}  (exe {(info.gameExeFound ? "found" : "MISSING")})");
        Console.WriteLine($"Steam:         {(info.steamInstalled ? "installed" : "not found")}; this copy {(info.steamCopy ? "will launch via Steam" : "will launch via exe")}");
        Console.WriteLine($"Game running:  {info.gameRunning}");
        Console.WriteLine($"Framework:     {(info.frameworkDeployed ? "deployed" : "not deployed")}");
        Console.WriteLine($"Content mods:  {content.Count}");
        foreach (var m in content) Console.WriteLine($"  - {m.Info.Name} [{m.Id}] {(m.Applied ? "APPLIED" : "inactive")}{(m.Session ? " (session)" : "")}  {m.Files.Count} file(s)");
        var codeShown = code.Where(m => !excluded.Contains(m.Name)).ToList();
        Console.WriteLine($"Code mods:     {codeShown.Count}");
        foreach (var m in codeShown) Console.WriteLine($"  - {m.Name} {(m.IsEnabled ? "enabled" : "disabled")}");
        return 0;
    }
}
