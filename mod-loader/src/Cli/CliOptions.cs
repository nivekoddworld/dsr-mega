using System;
using System.Collections.Generic;
using System.Linq;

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
    public bool RevertOnGameClose { get; set; }
    public bool NoLaunch { get; set; }
    public bool NoWait { get; set; }
    public int SteamTimeoutSeconds { get; set; } = 120;

    // Actions
    public bool Revert { get; set; }
    public bool Validate { get; set; }
    public bool List { get; set; }

    public string? Error { get; set; }

    /// <summary>True when the command line asks for a launch (or apply-only) run.</summary>
    public bool WantsLaunch =>
        !Revert && !Validate && !List && !Help && !Version &&
        (Launch || UseSteam != null || ContentMods.Count > 0 || CodeMods.Count > 0 ||
         RevertOnGameClose || NoLaunch || NoWait || IncludeInstalled);

    /// <summary>True when any non-GUI action was requested (these never open a window).</summary>
    public bool IsAction => Revert || Validate || List || Help || Version || SaveGameDir;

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
";
}
