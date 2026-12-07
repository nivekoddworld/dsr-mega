# DarkSoulsModLoader — command line (for scripts and AI agents)

`DarkSoulsModLoader.exe` is both the GUI and a CLI. With no arguments it opens the GUI. Add `--headless`
(or any action such as `--list`) and it runs the command, prints a result, and exits with a code.

```
DarkSoulsModLoader --help        # full option reference
```

## Typical agent workflows

```powershell
# Check a mod before using it (changes nothing)
DarkSoulsModLoader --headless --validate --content-mod ./my-mod --json

# Try a mod, then leave the game folder exactly as it was
DarkSoulsModLoader --headless --content-mod ./my-mod --revert-on-game-close --json

# Code + content mod, no Steam
DarkSoulsModLoader --headless --no-steam --code-mod ./bin/Release/MyMod.dll --content-mod ./data --revert-on-game-close

# Prepare files without launching, then undo later
DarkSoulsModLoader --headless --no-launch --content-mod ./my-mod
DarkSoulsModLoader --headless --revert

# What is installed / what would happen?
DarkSoulsModLoader --headless --list --json
```

## Game path (read before your first run)

The loader finds the Dark Souls Remastered folder in this order:

1. `--game-dir <path>` on the command line. If that folder does not exist the run fails (no fallback).
2. The saved setting `GameDirectory` in `%APPDATA%\DarkSoulsModLoader\config.json` (written by the GUI).
3. Steam auto-detect (searches the Steam libraries).

`--game-dir` is **per command** unless you add `--save-game-dir`, which writes it to the saved setting once:
`DarkSoulsModLoader --headless --game-dir "<path>" --save-game-dir`. After that, `--game-dir` can be omitted. If nothing is found the command exits 1 with an error; ask the user for the path.
The folder must be UXM-extracted. Check what was resolved first:

```
DarkSoulsModLoader --headless --list --json --game-dir "<path>"
```

Steam vs exe launch is auto-detected from the game folder; force it with `--steam` / `--no-steam`.

## Options

| Option | Meaning |
|---|---|
| `--launch` | Launch with only the mods named on the command line (none = vanilla). |
| `--steam` / `--no-steam` | Force launching via Steam, or start `DarkSoulsRemastered.exe` directly. Default: auto — Steam copy (`steam_api64.dll` present) **and** Steam installed ⇒ Steam, otherwise the exe. A Steam copy started by exe fails with "Failed to initialize Steam". |
| `--content-mod <path>` | Loose-file content mod: a `.zip` or a folder (see format). Repeatable. |
| `--code-mod <path>` | Code mod: a `.dll` or a folder of mod files. Repeatable. |
| `--include-installed` | Also use mods installed via the GUI. **Default is isolation**: only the mods given on the command line are active (other code mods are paused as `X.dll.paused`, other applied content mods are reverted). |
| `--revert-on-game-close` | After the game exits, undo **all** content-mod and code-mod changes and the deployed framework, then exit. Without it, changes stay applied until `--revert`. Not allowed with `--no-wait` or `--no-launch`. |
| `--no-launch` / `--apply-only` | Apply mods, don't start the game. |
| `--no-wait` | Return once the game is running (changes stay applied). |
| `--steam-timeout <s>` | How long to wait for Steam to start the game (default 120). |
| `--revert` | Undo everything: applied content mods, CLI-installed mods, the code-mod session, the framework. |
| `--validate` | Check `--content-mod`/`--code-mod` paths without changing anything. |
| `--list` / `--status` | Show game folder, Steam detection, installed mods, whether the game is running. |
| `--headless` | No GUI. Without it, launch options open the GUI and run the launch inside it (and `--revert-on-game-close` closes the window afterwards). |
| `--save-game-dir` | Remember `--game-dir` as the saved default (needs `--game-dir`). Alone: saves and exits; combined with other flags: saves, then runs them. |
| `--game-dir <path>` | DSR folder. Per command unless `--save-game-dir` is also given. Default: the GUI's saved setting, then Steam auto-detect (see Game path). |
| `--json` | One JSON object on stdout; progress goes to stderr. |
| `--quiet`, `--log-file <path>` | Silence progress / tee it to a file. |

Exit codes: `0` success · `1` failure · `2` usage error. The game's own exit code is in the JSON (`gameExitCode`).

## What a launch does

1. Installs `--content-mod`s as *session* mods and applies them (originals backed up under `<game>/mods/content/<id>/backup/`).
2. Copies `--code-mod`s into `<game>/mods/` (overwritten files backed up) and pauses other code mods (unless `--include-installed`).
3. If at least one code mod is active, deploys the framework (`dinput8.dll`, `DS1Mod.*.dll`, `tools/`) into the game folder from `framework/` next to the exe (or `publish/framework`). With no code mods the framework is **not** deployed.
4. Starts the game (Steam or exe), waits for it to exit.
5. With `--revert-on-game-close`: restores every file, removes CLI-installed mods, un-pauses code mods, removes the framework.

If the loader dies mid-session, the next run of the loader (GUI or CLI) cleans up automatically — but only for sessions started with `--revert-on-game-close`, and only when the game is not running.

## Content mod format

```
my-mod/                      (or the same layout inside a .zip)
  mod.json                   {"name":"My Mod","version":"1.0","author":"me","description":"..."}
  files/                     mirrors the game folder
    chr/c2509.chrbnd.dcx     replaces <game>/chr/c2509.chrbnd.dcx
    msg/ENGLISH/item.msgbnd.dcx
```

* `name` is required; its slug is the mod id. Reinstalling the same name replaces it.
* Paths under `mods/` and `dinput8.dll` are rejected, as are `..` and absolute paths.
* Two content mods may not contain the same file (reported as a conflict). Files are replaced whole — there is no merging.
* The game folder must be UXM-extracted so loose files are read.
* A working example is in `examples/content-mod-example/` (`src/` is the folder form, `cyan-hollow.zip` the zip form).

## Code mod notes

* A `.dll` is copied as-is. A folder is copied recursively (minus `.pdb`) — include any dependencies the mod needs.
* Mods run **inside the game process**; an unhandled exception crashes the game. See `DS1Mod/README.md`.
* The loader does not rebuild mods. Build first, then pass the output path.
