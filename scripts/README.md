# scripts/

- `setup.ps1` — puts every repo listed in `repos.json` into its folder (clones, or links local checkouts with `-Workspace "<dir>"`) and checks the .NET SDK.
- `pull-all.ps1` — fast-forward pulls dsr-mega and every repo; repos with local changes are skipped.
- `status-all.ps1` — one line per repo: branch, changed files, unpushed commits, commits to pull.
- `build-tools.ps1` — rebuilds the dev tools in `tools-source/` into `tools/`.
