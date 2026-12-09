using System;
using System.Collections.Generic;
using System.Linq;
using DarkSoulsModLoader.Services.Saves;

namespace DarkSoulsModLoader.Cli;

/// <summary>Parsed command line. See <see cref="Help"/> for the full reference.</summary>
public class CliOptions
{
    public bool Help { get; set; }
    public bool Version { get; set; }
    public bool Headless { get; set; }
    public bool Json { get; set; }
    public bool Quiet { get; set; }
    public string? LogFile { get; set; }
    public string? GameDir { get; set; }
    public bool SaveGameDir { get; set; }

    // Launch
    public bool Launch { get; set; }
    public bool? UseSteam { get; set; }
    public List<string> ContentMods { get; } = new();
    public List<string> CodeMods { get; } = new();
    public bool IncludeInstalled { get; set; }
    public int? AutoLoadCharacter { get; set; }
    public bool HotReload { get; set; }
    public bool RevertOnGameClose { get; set; }
    public bool NoLaunch { get; set; }
    public bool NoWait { get; set; }
    public int SteamTimeoutSeconds { get; set; } = 120;

    // Actions
    public bool Revert { get; set; }
    public bool Validate { get; set; }
    public bool List { get; set; }

    // Save manager actions
    public bool SaveList { get; set; }
    public bool SaveListAll { get; set; }
    public bool SaveStatus { get; set; }
    public bool SaveImport { get; set; }
    public bool SaveLoad { get; set; }
    public bool SaveRename { get; set; }
    public bool SaveDelete { get; set; }
    public bool SaveBackupList { get; set; }

    // Save manager selectors / paths
    public string? SaveProfileRoot { get; set; }
    public string? SaveBackupRoot { get; set; }
    public int? SaveBackupKeep { get; set; }
    public string? SaveLivePath { get; set; }
    public string? SaveProfile { get; set; }
    public string? SaveFolder { get; set; }
    public string? SaveName { get; set; }
    public string? SaveNewName { get; set; }
    public string? SaveBackup { get; set; }

    public string? Error { get; set; }

    /// <summary>True when any --save-* action was requested.</summary>
    public bool IsSaveAction =>
        SaveList || SaveListAll || SaveStatus || SaveImport || SaveLoad || SaveRename || SaveDelete || SaveBackupList;

    /// <summary>The name used in the save command request.</summary>
    public string? SaveCommand =>
        SaveList ? "list" :
        SaveListAll ? "list-all" :
        SaveStatus ? "status" :
        SaveImport ? "import" :
        SaveLoad ? "load" :
        SaveRename ? "rename" :
        SaveDelete ? "delete" :
        SaveBackupList ? "backup-list" : null;

    /// <summary>True when any save-manager option (action or selector) was given.</summary>
    public bool HasSaveOptions =>
        IsSaveAction ||
        SaveProfileRoot != null || SaveBackupRoot != null || SaveBackupKeep != null ||
        SaveLivePath != null || SaveProfile != null || SaveFolder != null ||
        SaveName != null || SaveNewName != null || SaveBackup != null;

    /// <summary>True when the command line asks for a launch (or apply-only) run.</summary>
    public bool WantsLaunch =>
        !Revert && !Validate && !List && !Help && !Version && !IsSaveAction &&
        (Launch || AutoLoadCharacter != null || HotReload || UseSteam != null || ContentMods.Count > 0 || CodeMods.Count > 0 ||
         RevertOnGameClose || NoLaunch || NoWait || IncludeInstalled);

    /// <summary>True when any non-GUI action was requested (these never open a window).</summary>
    public bool IsAction => Revert || Validate || List || Help || Version || SaveGameDir || IsSaveAction;

    public static CliOptions Parse(string[] args)
    {
        var o = new CliOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i], key = a;
            string? value = null;
            int eq = a.IndexOf('=');
            if (a.StartsWith("--") && eq > 0) { key = a[..eq]; value = a[(eq + 1)..]; }
            key = key.ToLowerInvariant();

            string? Next()
            {
                if (value != null) return value;
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) return args[++i];
                o.Error ??= $"{key} needs a value.";
                return null;
            }

            switch (key)
            {
                case "-h": case "--help": case "-?": o.Help = true; break;
                case "--version": o.Version = true; break;
                case "--headless": o.Headless = true; break;
                case "--json": o.Json = true; break;
                case "--quiet": case "-q": o.Quiet = true; break;
                case "--log-file": o.LogFile = Next(); break;
                case "--game-dir": o.GameDir = Next(); break;
                case "--save-game-dir": o.SaveGameDir = true; break;

                case "--launch": o.Launch = true; break;
                case "--steam": o.UseSteam = true; break;
                case "--no-steam": o.UseSteam = false; break;
                case "--content-mod": { var v = Next(); if (v != null) o.ContentMods.Add(v); break; }
                case "--code-mod": { var v = Next(); if (v != null) o.CodeMods.Add(v); break; }
                case "--hot-reload": o.HotReload = true; break;
                case "--auto-load-character":
                {
                    var v = Next();
                    if (v == null || !int.TryParse(v, out var slot) || slot < 0 || slot > 9) o.Error = "--auto-load-character needs a slot number 0-9.";
                    else o.AutoLoadCharacter = slot;
                    break;
                }
                case "--include-installed": o.IncludeInstalled = true; break;
                case "--revert-on-game-close": o.RevertOnGameClose = true; break;
                case "--no-launch": case "--apply-only": o.NoLaunch = true; break;
                case "--no-wait": o.NoWait = true; break;
                case "--steam-timeout":
                {
                    var v = Next();
                    if (v != null && int.TryParse(v, out int s) && s > 0) o.SteamTimeoutSeconds = s;
                    else o.Error ??= "--steam-timeout needs a positive number of seconds.";
                    break;
                }

                case "--revert": o.Revert = true; break;
                case "--validate": o.Validate = true; break;
                case "--list": case "--status": o.List = true; break;

                case "--save-list": o.SaveList = true; break;
                case "--save-list-all": o.SaveListAll = true; break;
                case "--save-status": o.SaveStatus = true; break;
                case "--save-import": o.SaveImport = true; break;
                case "--save-load": o.SaveLoad = true; break;
                case "--save-rename": o.SaveRename = true; break;
                case "--save-delete": o.SaveDelete = true; break;
                case "--save-backup-list": o.SaveBackupList = true; break;

                case "--save-profile-root": o.SaveProfileRoot = Next(); break;
                case "--save-backup-root": o.SaveBackupRoot = Next(); break;
                case "--save-live": o.SaveLivePath = Next(); break;
                case "--save-profile": o.SaveProfile = Next(); break;
                case "--save-folder": o.SaveFolder = Next(); break;
                case "--save-name": o.SaveName = Next(); break;
                case "--save-new-name": o.SaveNewName = Next(); break;
                case "--save-backup": o.SaveBackup = Next(); break;
                case "--save-backup-keep":
                {
                    var v = Next();
                    if (v != null && int.TryParse(v, out int keep) && keep > 0 && keep <= SavePathRules.MaxBackupRetention)
                        o.SaveBackupKeep = keep;
                    else
                        o.Error ??= $"--save-backup-keep needs a number from 1 to {SavePathRules.MaxBackupRetention}.";
                    break;
                }

                default: o.Error ??= $"Unknown argument: {a}  (try --help)"; break;
            }
        }

        // Conflicting combinations
        if (o.Error == null && o.RevertOnGameClose && o.NoWait)
            o.Error = "--revert-on-game-close cannot be combined with --no-wait (the loader must wait for the game to close).";
        if (o.Error == null && o.RevertOnGameClose && o.NoLaunch)
            o.Error = "--revert-on-game-close has no effect with --no-launch (there is no game to close). Use --revert later instead.";
        if (o.Error == null && o.Validate && o.ContentMods.Count == 0 && o.CodeMods.Count == 0)
            o.Error = "--validate needs at least one --content-mod or --code-mod to check.";
        if (o.Error == null && o.Revert && (o.ContentMods.Count > 0 || o.CodeMods.Count > 0))
            o.Error = "--revert undoes changes and cannot be combined with --content-mod/--code-mod.";

        if (o.Error == null && o.SaveGameDir && string.IsNullOrWhiteSpace(o.GameDir))
            o.Error = "--save-game-dir needs --game-dir <path> (the folder to remember).";

        // Save manager combinations. These are usage errors (exit 2), not runtime failures.
        int saveActions = new[]
        {
            o.SaveList, o.SaveListAll, o.SaveStatus, o.SaveImport, o.SaveLoad,
            o.SaveRename, o.SaveDelete, o.SaveBackupList,
        }.Count(x => x);

        if (o.Error == null && saveActions > 1)
            o.Error = "Use only one --save-* action per command.";

        if (o.Error == null && o.HasSaveOptions && saveActions == 0)
            o.Error = "Save options need an action: --save-list, --save-list-all, --save-status, --save-import, --save-load, --save-rename, --save-delete or --save-backup-list.";

        if (o.Error == null && o.IsSaveAction)
        {
            if (o.Revert || o.Validate || o.List || o.SaveGameDir ||
                o.Launch || o.AutoLoadCharacter != null || o.HotReload || o.UseSteam != null || o.ContentMods.Count > 0 || o.CodeMods.Count > 0 ||
                o.RevertOnGameClose || o.NoLaunch || o.NoWait || o.IncludeInstalled)
                o.Error = "Save commands cannot be combined with launch, revert, validate or mod-list options.";

            if (o.Error == null && o.SaveLoad && o.SaveName != null && o.SaveBackup != null)
                o.Error = "--save-load takes --save-name or --save-backup, not both.";
            if (o.Error == null && o.SaveLoad && o.SaveName == null && o.SaveBackup == null)
                o.Error = "--save-load needs --save-name <name> or --save-backup <id>.";
            if (o.Error == null && o.SaveRename && string.IsNullOrWhiteSpace(o.SaveName))
                o.Error = "--save-rename needs --save-name <name>.";
            if (o.Error == null && o.SaveRename && string.IsNullOrWhiteSpace(o.SaveNewName))
                o.Error = "--save-rename needs --save-new-name <name>.";
            if (o.Error == null && o.SaveDelete && string.IsNullOrWhiteSpace(o.SaveName))
                o.Error = "--save-delete needs --save-name <name>.";
            if (o.Error == null && o.SaveBackup != null && !o.SaveLoad)
                o.Error = "--save-backup is only valid with --save-load.";
            if (o.Error == null && o.SaveNewName != null && !o.SaveRename)
                o.Error = "--save-new-name is only valid with --save-rename.";
        }

        if (o.Error == null && o.HasSaveOptions)
        {
            try
            {
                if (o.SaveProfile != null) SavePathRules.NormalizeProfileName(o.SaveProfile);
                if (o.SaveFolder != null) SavePathRules.NormalizeFolder(o.SaveFolder);
                if (o.SaveName != null) SavePathRules.NormalizeStateName(o.SaveName);
                if (o.SaveNewName != null) SavePathRules.NormalizeStateName(o.SaveNewName);
                if (o.SaveBackup != null) SavePathRules.NormalizeBackupId(o.SaveBackup);
            }
            catch (ArgumentException ex)
            {
                o.Error = ex.Message;
            }
        }

        return o;
    }


    public static string HelpText => @"DarkSoulsModLoader — Dark Souls Remastered mod loader (GUI + CLI)

USAGE
  DarkSoulsModLoader                         open the GUI
  DarkSoulsModLoader [options]               run from the command line (add --headless for no GUI)

LAUNCH OPTIONS  (a launch happens when any of these are given, or with --launch)
  --launch                    launch the game with only the mods named below (none = vanilla)
  --steam | --no-steam        force launching through Steam, or start the exe directly.
                              Default: auto (Steam copy + Steam installed => Steam, else exe)
  --content-mod <path>        a loose-file content mod: a .zip or a folder with mod.json + files/.
                              Repeat the option to load several.
  --auto-load-character <0-9> skip logos/menus and load this character slot straight into the world
                              (deploys the AutoLoad mod; undone by --revert / --revert-on-game-close)
  --hot-reload                reload code mods in the running game when their .dll in mods/ changes
                              (rebuild, copy the dll into <game>/mods, no relaunch). Undone on revert.
  --code-mod <path>           a code mod: a .dll, or a folder of mod files. Repeatable.
  --include-installed         also use mods installed via the GUI. Default: ONLY the mods given
                              on the command line (other code mods are paused, other content
                              mods reverted) so every run is reproducible.
  --revert-on-game-close      when the game closes, undo ALL content + code mod changes (and the
                              framework), then exit. Without it, changes stay in place until
                              --revert is run.
  --no-launch | --apply-only  apply the mods but do not start the game
  --no-wait                   return as soon as the game is running (changes stay applied)
  --steam-timeout <seconds>   how long to wait for Steam to start the game (default 120)

SAVE MANAGER  (whole-file copies of DRAKS0005.sl2, no decryption or parsing)
  --save-list-all             every profile with all of its savestates (JSON: one object per profile)
  --save-list                 list profiles and savestates in the selected profile/folder
  --save-status               game running state, live save path, last write time
  --save-import               copy the live save into the selected profile/folder
  --save-load                 copy a savestate (or --save-backup) over the live save.
                              Always writes a timestamped backup of the live save first.
  --save-rename               rename a savestate (needs --save-name and --save-new-name)
  --save-delete               delete a savestate (needs --save-name)
  --save-backup-list          list the bounded backup area (newest first)
  --save-profile <name>       profile directory to use (persists as the owner's selection)
  --save-folder <path>        nested folder inside the profile, e.g. slot1/bosses
  --save-name <name>          savestate name for import/load/rename/delete
  --save-new-name <name>      new name for --save-rename
  --save-backup <id>          load a backup instead of a savestate (with --save-load)
  --save-profile-root <path>  profile root for this command (default %APPDATA%\DarkSoulsModLoader\saves)
  --save-backup-root <path>   backup area for this command (default <profile-root>-backups)
  --save-backup-keep <n>      keep the newest n backups after a load (default 10, 1-1000)
  --save-live <path>          DRAKS0005.sl2 or its folder; overrides Documents/OneDrive auto-detect

  Save commands coordinate through the running GUI: exactly one instance owns config,
  profile selection, savestates and backups. A second process forwards its command to the
  owner and prints the same JSON/exit code. With no GUI running the command runs standalone
  under a config lock. If an owner exists but the pipe fails, the command exits 1 and does
  NOT fall back to a second writer. Passing --save-profile or --save-folder updates the open
  Saves page through the owner's UI thread.

OTHER ACTIONS  (these never open a window)
  --revert                    undo everything: applied content mods, session mods, code-mod
                              session, deployed framework
  --validate                  check the --content-mod / --code-mod paths without changing
                              anything (reports files added/overwritten, conflicts, errors)
  --list | --status           show game folder, Steam detection, installed content/code mods
  --version                   print the version
  -h, --help                  this help

GENERAL
  --headless                  no GUI; run the command and exit
  --game-dir <path>           DSR folder for THIS command (default: saved setting, then Steam auto-detect)
  --save-game-dir             remember --game-dir as the default for future runs (saved in
                              %APPDATA%\DarkSoulsModLoader\config.json). Alone it just saves and exits.
  --json                      machine-readable result on stdout (progress goes to stderr)
  --quiet, -q                 no progress output
  --log-file <path>           also write progress to a file

EXIT CODES
  0 success    1 failure (details on stderr / in JSON)    2 usage error

CONTENT MOD FORMAT
  my-mod/
    mod.json                  {""name"":""My Mod"",""version"":""1.0"",""author"":""me"",""description"":""...""}
    files/                    mirrors the game folder, e.g. files/chr/c2509.chrbnd.dcx
  (or the same layout inside a .zip). Files under mods/ and dinput8.dll are not allowed.

EXAMPLES
  # Test a content mod, then restore vanilla when the game closes
  DarkSoulsModLoader --headless --content-mod ./cyan-hollow --revert-on-game-close

  # Test a code mod + a content mod without Steam
  DarkSoulsModLoader --headless --no-steam --code-mod ./bin/MyMod.dll --content-mod ./data --revert-on-game-close

  # Check a mod folder before using it
  DarkSoulsModLoader --headless --validate --content-mod ./my-mod --json

  # Remember the game folder once, then omit --game-dir afterwards
  DarkSoulsModLoader --headless --game-dir ""D:\Games\DARK SOULS REMASTERED"" --save-game-dir

  # Put the game back to vanilla
  DarkSoulsModLoader --headless --revert

  # Save manager (safe to poll; --json is one object on stdout)
  DarkSoulsModLoader --save-status --json
  DarkSoulsModLoader --save-list --save-profile main --save-folder before-boss --json
  DarkSoulsModLoader --save-import --save-profile main --save-folder before-boss --save-name ornstein --json
  DarkSoulsModLoader --save-load --save-profile main --save-folder before-boss --save-name ornstein --json
  DarkSoulsModLoader --save-load --save-backup 20261207-153000-123 --json
  DarkSoulsModLoader --save-rename --save-name ornstein --save-new-name ornstein-2 --json
  DarkSoulsModLoader --save-delete --save-name ornstein-2 --json
  DarkSoulsModLoader --save-backup-list --json
";
}
