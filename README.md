# dsr-mega — FirstFlame dev environment

Workspace for modding Dark Souls Remastered. This repo holds the shared pieces (`vendor/`, `reference/`, `docs/`, `tools/`, `scripts/`) and pulls the project repos in next to them.

| Folder | Repo | What it is |
|---|---|---|
| `framework/` | [FirstFlame-Modding-Framework](https://github.com/TheKilnKeeper/FirstFlame-Modding-Framework) | `dinput8.dll` injector and the .NET host, SDK, core, modding and rendering libraries; AutoLoad and Eval mods; agent skills |
| `loader/` | [FirstFlame-Mod-Loader](https://github.com/TheKilnKeeper/FirstFlame-Mod-Loader) | Mod manager, launcher, save manager and CLI (`DarkSoulsModLoader`) |
| `example-mods/` | [FirstFlame-Example-Mods](https://github.com/TheKilnKeeper/FirstFlame-Example-Mods) | Example and in-progress code mods (`DS1Mod.*`), including FirstPerson |
| `kiln-editor/` | [Kiln-Editor](https://github.com/TheKilnKeeper/Kiln-Editor) | Kiln editor |

The four folders are gitignored here; each has its own git history.

## Setup

```powershell
git clone <this repo> dsr-mega
cd dsr-mega
powershell -File scripts/setup.ps1                        # clones the repos listed in repos.json
powershell -File scripts/setup.ps1 -Workspace "<dir>"     # or links existing local checkouts
dotnet build DS1Dev.slnx
```

Needs the .NET 10 SDK, and MSVC for the C++ injector. The game must be a UXM-extracted Dark Souls Remastered.

## Migrating from the old single repo

Before the split, dsr-mega held everything (`mod-framework/`, `mod-loader/`, `bundled-mods/`, `randomizer/` and more). If you have an old checkout, move it over like this.

1. **Save your work.** Commit or stash anything in the old checkout. If it is not pushed, push it (or copy the folder) first; step 4 deletes the old folders.
2. **Note which old folders hold your changes**, and map them with the table below. Commit and push those changes inside the new repos (step 5), not in dsr-mega.
3. **Switch to the new layout:**

   ```powershell
   git fetch
   git checkout dev-environment
   git pull
   ```

4. **Delete the leftover old folders.** Git removes the tracked files, but ignored build output (`bin/`, `obj/`, `publish/`) stays behind. Remove whichever of these still exist: `mod-framework/`, `mod-loader/`, `bundled-mods/`, `randomizer/`, `config/`, `skills/`, `tools-source/kiln-editor/`. If Windows says a folder is "in use", run `dotnet build-server shutdown`, close any terminal or editor opened in it, and try again (a reboot clears it).
5. **Get the new repos:**

   ```powershell
   powershell -File scripts/setup.ps1
   ```

   If you already have local checkouts of the new repos, link them instead with `-Workspace "<folder that contains them>"`; the folders there must be named like the repos (`FirstFlame-Modding-Framework`, `FirstFlame-Mod-Loader`, `FirstFlame-Example-Mods`, `Kiln-Editor`).
6. **Rebuild** with `dotnet build DS1Dev.slnx`. Delete any old `bin/` and `obj/` folders first if the build complains about stale references.

| Old path | Now |
|---|---|
| `mod-framework/`, `skills/` | `framework/` (FirstFlame-Modding-Framework) |
| `bundled-mods/DS1Mod.AutoLoad`, `DS1Mod.Eval` | `framework/mods/` |
| `mod-loader/` | `loader/` (FirstFlame-Mod-Loader) |
| other `bundled-mods/` | `example-mods/` (FirstFlame-Example-Mods) |
| `tools-source/kiln-editor/` | `kiln-editor/` (Kiln-Editor) |
| `randomizer/`, `config/` | not part of dsr-mega; kept in a separate local repo |
| `DS1MegaRando.slnx` | `DS1Dev.slnx` |
| `scripts/build.bat`, `scripts/uninstall.bat` | removed (see `docs/build-setup.md`) |

Things that changed besides paths:

- Project references now use `$(FrameworkDir)` and `$(SoulsFormatsProject)`, set in each repo's `Directory.Build.props`. They need `vendor/` above them (or `DS1_VENDOR_DIR`) and the framework in a sibling folder (or `DS1_FRAMEWORK_DIR`). `setup.ps1` gives you that layout.
- Mods can live anywhere. `python tools/make_code_mod.py "Name" --out <folder>` writes a `Directory.Build.props` that finds the framework from a sibling `FirstFlame-Modding-Framework` or `framework` folder.
- Namespaces and assembly names did not change (`DS1Mod.*`, `DarkSoulsModLoader`).
- History: the four repos start fresh. The full old history stays in dsr-mega's git log on `main`.

## Working

Edit inside a project folder, then commit and push from that folder. Each repo can also be built on its own from inside its folder.

```powershell
powershell -File scripts/pull-all.ps1      # update dsr-mega and all four repos (fast-forward only)
powershell -File scripts/status-all.ps1    # branch, uncommitted and unpushed work per repo
```

SoulsFormats is found by walking up to `vendor/`, or from `DS1_VENDOR_DIR`. The framework is found from `DS1_FRAMEWORK_DIR` or a sibling `framework/` folder.

## More

- `docs/` — modding guides, research and plans (`docs/mod-toolkit.md` for the shared toolkit)
- `CLAUDE.md` / `AGENTS.md` — agent and developer context (identical copies)
- `tools/`, `tools-source/` — small dev tools
