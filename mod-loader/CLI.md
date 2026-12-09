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

# Save manager: poll status, list, import the current save, load it back later
DarkSoulsModLoader --save-status --json
DarkSoulsModLoader --save-list --save-profile main --save-folder before-boss --json
DarkSoulsModLoader --save-import --save-profile main --save-folder before-boss --save-name ornstein --json
DarkSoulsModLoader --save-load --save-profile main --save-folder before-boss --save-name ornstein --json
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

### Save manager options

| Option | Meaning |
|---|---|
| `--save-list` | List profiles and savestates in the selected profile/folder. |
| `--save-status` | Game running state, live save path, last-write time, state/backup counts. Cheap to poll. |
| `--save-import` | Copy the live save into the selected profile/folder. Optional `--save-name`. |
| `--save-load` | Copy a savestate (or `--save-backup <id>`) over the live save. **Writes the live save.** |
| `--save-rename` | Rename a savestate (needs `--save-name` and `--save-new-name`). |
| `--save-delete` | Delete a savestate (needs `--save-name`). |
| `--save-backup-list` | List the bounded backup area, newest first. |
| `--save-profile <name>` | Profile directory. Persists as the owner's selection. |
| `--save-folder <path>` | Relative folder inside the profile, e.g. `slot1/bosses`. |
| `--save-name <name>` | Savestate name for import/load/rename/delete. |
| `--save-new-name <name>` | New name for `--save-rename`. |
| `--save-backup <id>` | Load a backup instead of a savestate (with `--save-load`). |
| `--save-profile-root <path>` | Profile root for this command. Default `%APPDATA%\DarkSoulsModLoader\saves`. |
| `--save-backup-root <path>` | Backup area for this command. Default `<profile-root>-backups`. |
| `--save-backup-keep <n>` | Keep the newest `n` backups after a load. Default 10, range 1-1000. |
| `--save-live <path>` | `DRAKS0005.sl2` or its folder. Overrides Documents/OneDrive auto-detect. |

Exit codes: `0` success · `1` failure · `2` usage error. The game's own exit code is in the JSON (`gameExitCode`).

## What a launch does

1. Installs `--content-mod`s as *session* mods and applies them (originals backed up under `<game>/mods/content/<id>/backup/`).
2. Copies `--code-mod`s into `<game>/mods/` (overwritten files backed up) and pauses other code mods (unless `--include-installed`).
3. If at least one code mod is active, deploys the framework (`dinput8.dll`, `DS1Mod.*.dll`, `tools/`) into the game folder from `framework/` next to the exe (or `publish/framework`). With no code mods the framework is **not** deployed.
4. Starts the game (Steam or exe), waits for it to exit.
5. With `--revert-on-game-close`: restores every file, removes CLI-installed mods, un-pauses code mods, removes the framework.

If the loader dies mid-session, the next run of the loader (GUI or CLI) cleans up automatically — but only for sessions started with `--revert-on-game-close`, and only when the game is not running.

## Save manager

Savestates are opaque whole-file copies of `DRAKS0005.sl2`. Nothing is decrypted or parsed.

```
%APPDATA%\DarkSoulsModLoader\saves\<profile>\<folder>\<name>.sl2
%APPDATA%\DarkSoulsModLoader\saves-backups\<timestamp>.sl2    (default backup area)
```

A profile is a directory. `--save-folder` selects a nested folder inside it; without one, the
profile root is used. `--save-profile-root` and `--save-backup-root` override the defaults for a
single command (the GUI's Storage section can persist them).

The live save is auto-detected under `Documents\NBGI\DARK SOULS REMASTERED\` (including a Steam
ID subfolder and OneDrive-redirected Documents). If the folder is custom or auto-detect fails,
pass `--save-live <DRAKS0005.sl2 or its folder>`. Check what was resolved with `--save-status`.

### One owner, many callers

The open GUI is the single owner of save state: config, selected profile, savestates and backups.
It starts a named-pipe command server at process start.

* A CLI command in a second process detects the owner, forwards the command, waits, prints the
  owner's identical JSON and exits with the owner's exit code. The owner applies it and refreshes
  the open **Saves** page without a restart.
* With no GUI running, the command runs standalone against disk under a config lock file.
* If an owner exists but the pipe fails or the owner dies mid-command, the CLI exits `1` with a
  clear error. It does **not** fall back to a second writer.
* `--save-profile` and `--save-folder` update the owner's persisted selection.

`--json` includes `servedBy` (`owner` or `standalone`), `ownerPid`, `clientPid`,
`appliedOnUiThread`, and (when the owner handled it) `savesPageLoaded` / `savesPageRefreshes`.

### Loads are reversible

Every `--save-load` first writes a timestamped backup of the live save to the backup area, then
copies the source over the live save. The backup area is pruned to `--save-backup-keep` (default
10). `--save-backup-list` lists backups newest first, and `--save-load --save-backup <id>` loads
one back. If the game is running, the load still happens but the JSON/status warns that it takes
effect only at the main menu; close the game if you do not want it overwriting the save on exit.

```powershell
# Import the current save, then load it back later
DarkSoulsModLoader --save-import --save-profile main --save-name before-boss --json
DarkSoulsModLoader --save-load --save-profile main --save-name before-boss --json

# Backups
DarkSoulsModLoader --save-backup-list --json
DarkSoulsModLoader --save-load --save-backup 20261207-153000-123 --json

# Profile and folder switching, rename, delete
DarkSoulsModLoader --save-list --save-profile main --save-folder slot1/bosses --json
DarkSoulsModLoader --save-rename --save-name before-boss --save-new-name before-boss-2 --json
DarkSoulsModLoader --save-delete --save-name before-boss-2 --json

# Custom live save (OneDrive or a non-default install)
DarkSoulsModLoader --save-status --save-live "D:\Saves\DARK SOULS REMASTERED" --json
```

The repo includes a repeatable headless round-trip that uses only temp directories and a dummy
save (it never touches the real save):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File mod-loader/tests/save-roundtrip.ps1
```

For isolated manual tests, set `DARKSOULSMODLOADER_DATA_DIR` to a temp folder for both the GUI and
the CLI. It moves config, the owner lock/pipe name and `saves/` under that folder, so the real
`%APPDATA%\DarkSoulsModLoader` and real save are untouched.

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

### Auto-load a character (skip logos + menus)

`--auto-load-character <0-9>` deploys the `DS1Mod.AutoLoad` code mod and writes `mods/autoload.json` (`{"row": N}`) for the session. The game skips the logos, bypasses "press any key", closes the unclean-exit/offline dialogs in-process (no OS input) and loads that character slot straight into the world. Undone by `--revert` / `--revert-on-game-close`. Needs `bundled-mods/DS1Mod.AutoLoad` built (Release). Combine with `--save-load` for a fixed starting state.

```sh
DarkSoulsModLoader --headless --auto-load-character 2 --revert-on-game-close
```

### Hot reload (no relaunch)

`--hot-reload` makes the in-game host watch `<game>/mods/*.dll`. Launch once with it, then iterate: rebuild the mod and copy the new DLL over the one in `<game>/mods/`. The host debounces, loads the new DLL from bytes (so the file is never locked), calls the old mod's `OnUnload`, unloads its context, then calls `OnLoad` on the new one and logs whether the old version was fully collected. A failed load keeps the old version. Mods must undo hooks/threads/timers/patches in `OnUnload`, or the old version leaks and may double-patch. Game *patchers* (`IGamePatcher`) are not re-applied on reload. Opt-in only (`mods/.hotreload`, removed on revert, or env `DS1MOD_HOTRELOAD=1`).

```sh
DarkSoulsModLoader --headless --hot-reload --auto-load-character 0 --code-mod ./bin/MyMod --revert-on-game-close
# then, while the game runs:
dotnet build -c Release; copy bin\Release
et10.0-windows\MyMod.dll "<game>\mods\"
```
