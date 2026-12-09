# Agent Mod Pipeline

How an AI agent iterates on a DS1 mod quickly: restore a known save, launch the game with the mod under test, drop straight into a character with no menus, then revert everything. All of it goes through the `DarkSoulsModLoader` CLI. Full flag reference: `mod-loader/CLI.md` (or `--help`). Build prerequisites: `docs/build-setup.md`.

In the examples, `DarkSoulsModLoader` stands for `dotnet run --no-build --project mod-loader --` from the repo root (or the built exe).

## Rules for agents

- **Always use `--revert-on-game-close`** (or run `--revert` afterwards). That is what keeps game files untouched: content mods are applied as loose files and backed up, code mods are copied into `<game>/mods/` with anything overwritten backed up, and the revert restores it all. Never copy files into the game folder by hand.
- **Always pass `--headless`.** Without it the GUI opens instead of running the CLI.
- **Input goes to the game process only.** AutoLoad writes game memory in-process. Never send keystrokes or clicks to the OS.
- **Load saves with the game closed or at the main menu.** DSR keeps its own state in memory and can overwrite a loaded file on exit.

## One-time setup (first run only)

Point the loader at the game folder and persist it:

```sh
DarkSoulsModLoader --headless --no-launch --game-dir "C:\path\to\DARK SOULS REMASTERED" --save-game-dir
```

Save states are checkpoints. Create one at each location you may want to jump to quickly (a boss arena, a bonfire, an area entrance), using one name per location. With the game closed or at the main menu, import the live save as a state:

```sh
DarkSoulsModLoader --save-import --save-profile test --save-name firelink --json
```

Repeat with a different `--save-name` for each location.

## Every run after that

### 1. Jump to a location (restore a save state)

```sh
DarkSoulsModLoader --save-load --save-profile test --save-name firelink --json
```

- Every load first backs up the live save into a timestamped backup (10 kept), so it is reversible.
- See every state at once: `--save-list-all --json` returns one object per profile (`name`, `stateCount`, `states[]`). Other listings: `--save-list` (selected profile), `--save-status`, `--save-backup-list`.
- Undo a load: `--save-load --save-backup <id>`.
- Saves are opaque file copies of `DRAKS0005.sl2`; they are never parsed or decrypted.

### 2. Launch with your mods and the auto character loader

```sh
DarkSoulsModLoader --headless --no-steam `
  --auto-load-character 0 `
  --code-mod ./bin/MyMod.dll `
  --content-mod ./my-content-mod `
  --revert-on-game-close
```

- `--auto-load-character <0-9>`: character slot to load. It skips the logos, bypasses "press any key", closes the unclean-exit and offline-mode dialogs if they appear, and loads the slot straight into the world.
- `--code-mod <dll|folder>`: a code mod; repeatable. A folder is copied in whole (except `.pdb`) and must contain at least one top-level `.dll`.
- `--content-mod <zip|folder>`: a content mod (`mod.json` + `files/` mirroring the game folder); repeatable.
- `--revert-on-game-close`: undoes the content mods, the code mods, the deployed framework files and `autoload.json` when the game exits.
- By default only the listed mods run (other installed code mods are paused for the session). Add `--include-installed` to keep mods installed through the GUI active.
- `--steam` / `--no-steam` chooses how the game is started.

To check mod paths without launching: `--validate --code-mod <path> --content-mod <path>`.

### 3. Test

- Read the mod's own log and `mods/autoload.log` in the game folder (AutoLoad writes its progress there).
- The slot index is the character's position in the Load Game list. If the wrong character loads, adjust the slot.

### 4. Clean up

If the game closed normally with `--revert-on-game-close`, nothing is left to do. If the run crashed or was killed, revert explicitly:

```sh
DarkSoulsModLoader --headless --revert
```

`--revert` cannot be combined with `--content-mod` or `--code-mod`. To go to a different location for the next run, load another state (step 1).

## Typical loop

1. `--save-load` the state for the location under test.
2. Build the mod (`dotnet build -c Release`).
3. Launch with `--auto-load-character N --code-mod <build output> --revert-on-game-close`.
4. Read the logs, fix, go back to 1.

## Limits

- AutoLoad uses hard-coded offsets for DSR 1.3.1. Other exe versions will not work.
- If a run hangs on a dialog, check `mods/autoload.log` for the controller state it was stuck in.

## Live C# REPL inside the game (DS1Mod.Eval)

`bundled-mods/DS1Mod.Eval` listens on `127.0.0.1:47600`; it compiles C# with Roslyn inside the game process and returns the result. Use it to read/scan/write game memory without rebuilding or relaunching.

```sh
dotnet build bundled-mods/DS1Mod.Eval -c Release
# load it with the game (or hot-copy DS1Mod.Eval.dll + Microsoft.CodeAnalysis*.dll + DS1Mod.Eval.deps.json into <game>/mods/ while --hot-reload is on)
python tools/ds1eval.py -e 'Floats(PosData()+0x10, 3)'      # player x,y,z
python tools/ds1eval.py -f scan.csx                          # run a script file
```

Helpers: `Print`, `Base`, `Read<T>/Write<T>`, `Bytes/Hex/Floats`, `Rel` (address -> `exe+0x...`), `PlayerChr`, `PosData()` (+0x04 angle, +0x10 xyz), `FindBytes`, `FindMatrices(pred)`, `ForEachMemory`, `Watch/Unwatch` (hits logged in `ds1mod.log`), `OnRender(() => ...)`. Variables persist between calls (`#reset` clears). It is a dev tool with no authentication: anything on localhost can run code in the game.
