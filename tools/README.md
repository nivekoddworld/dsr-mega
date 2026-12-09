# tools

Ready-to-run developer tools. Sources live in [`../tools-source/`](../tools-source/); rebuild everything with
`powershell -File scripts/build-tools.ps1`.

| Tool | Purpose |
|---|---|
| `emevd_decompile.exe` | EMEVD decompiler. See `tools-source/event_tools/README.md` for usage and `ds1emedf.json`. |
| `menu_esd_dump.exe` | Dumps DSR menu ESDs (research tool). |
| `lagbar_chain.exe` | Out-of-process pointer walker for the HP lag-bar chain (diagnostic). |
| `luac50`, `luac50.exe` | Lua 5.0.3 compiler (Linux / Windows), used by the AI Lua build tooling. |
| `make_code_mod.py`, `make_content_mod.py` | Scaffold a new code mod (into `example-mods/` or any `--out` folder) / content mod. |
| `ds1eval.py` | Client for the in-game `DS1Mod.Eval` REPL. |
| `scripts/generate_textures.csx` | `dotnet-script` texture generator. |

The .NET exes are framework-dependent single files (need the .NET 10 runtime).
