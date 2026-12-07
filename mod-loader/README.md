# Dark Souls Mod Loader

`DarkSoulsModLoader` is the Avalonia **mod manager + launcher + CLI** for Dark Souls Remastered.
It installs code mods and content mods, launches DSR through Steam or the exe, reverts changes,
and keeps named whole-file save states with automatic backups.

The assembly and namespace are still `DarkSoulsModLoader`.

## Project structure

```
mod-loader/
├── src/
│   ├── Program.cs                  # GUI or CLI entry point
│   ├── Cli/                        # CliOptions (flags + --help) and CliRunner
│   ├── Services/
│   │   ├── ModService.cs           # mod discovery / install / config I/O
│   │   ├── GameLaunchService.cs    # DSR launch, apply, wait, revert
│   │   ├── ConfigService.cs        # %APPDATA%\DarkSoulsModLoader\config.json
│   │   ├── FrameworkDeployService.cs
│   │   ├── CodeModSessionService.cs
│   │   └── Saves/                  # save-state repository, coordination, live-save locator
│   ├── ViewModels/                 # Mods, Launch, Browse, Saves, Settings, Debug
│   └── Views/                      # Avalonia .axaml pages
├── tests/
│   └── save-roundtrip.ps1          # temp-dir save-manager round-trip
├── CLI.md                          # full CLI reference
└── DarkSoulsModLoader.csproj
```

## Pages

- **Mods** — installed code/content mods, enable/pause, install, remove.
- **Launch** — game folder, mod status, launch.
- **Browse** — mod browser/manifest.
- **Saves** — live save status, profiles/folders, savestates, backups, storage settings.
- **Settings** — game directory, manifest URL, cache.
- **Debug** — loader log.

## Building

```sh
dotnet build mod-loader/DarkSoulsModLoader.csproj
dotnet run --project mod-loader
```

The app targets `net10.0` (Avalonia 11).

## CLI

Running the exe with no arguments opens the GUI. With an action such as `--list` or `--save-status`
it runs as a short-lived CLI process and exits. See [`CLI.md`](CLI.md) or `--help` for all options.

```powershell
# Install/apply mods and revert when the game closes
DarkSoulsModLoader --headless --content-mod .\my-mod --revert-on-game-close --json

# Check what is installed
DarkSoulsModLoader --headless --list --json

# Put the game back to vanilla
DarkSoulsModLoader --headless --revert
```

Exit codes: `0` success, `1` failure, `2` usage error.

## Save manager

Savestates are opaque whole-file copies of `DRAKS0005.sl2`; nothing is decrypted or parsed.

```
%APPDATA%\DarkSoulsModLoader\saves\<profile>\<folder>\<name>.sl2
%APPDATA%\DarkSoulsModLoader\saves-backups\<timestamp>.sl2    (default, 10 kept)
```

```powershell
DarkSoulsModLoader --save-status --json
DarkSoulsModLoader --save-import --save-profile test --save-name pre-boss --json
DarkSoulsModLoader --save-load --save-profile test --save-name pre-boss --json
DarkSoulsModLoader --save-backup-list --json
```

- The live save is auto-detected under `Documents\NBGI\DARK SOULS REMASTERED\` (including OneDrive);
  `--save-live <file|folder>` overrides.
- Every `--save-load` backs up the live save first, then copies the source over it. Backups are
  browsable and loadable with `--save-load --save-backup <id>`.
- While the GUI is open it is the single owner of save state. CLI save commands forward to it and
  print the same JSON/exit code; the Saves page refreshes. With no GUI they run standalone under a
  config lock. A broken owner exits `1`; it never falls back to a second writer.
- Loads take effect at the DSR main menu. Quit to the menu (or close the game) before loading.
- The save manager never writes the game folder or `mods/`.

Headless check without touching the real save:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File mod-loader/tests/save-roundtrip.ps1
```

## Mod configuration

Mods expose configuration as JSON files in `<game>/mods/settings/`:

```
mods/
├── settings/
│   ├── EnemyRandomizer.json
│   ├── HpLogger.json
│   └── FogLogger.json
├── EnemyRandomizer.dll
├── HpLogger.dll
└── FogLogger.dll
```

The loader reads these configs, displays UI controls, and saves changes back to the same location.

## Related docs

- [`CLI.md`](CLI.md) — full CLI reference, launch rules and save-manager coordination.
- [`../docs/mod-framework-architecture.md`](../docs/mod-framework-architecture.md) — DS1Mod internals.
- [`../docs/how-to-make-a-code-mod.md`](../docs/how-to-make-a-code-mod.md) and
  [`../docs/how-to-make-a-content-mod.md`](../docs/how-to-make-a-content-mod.md) — mod authoring.
