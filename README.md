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
