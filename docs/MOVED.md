# Where things moved

The repo was reorganized so each top-level folder has one job. Old path → new path:

| Old | New |
|---|---|
| `src/` | `randomizer/` |
| `DarkSoulsModLoader/` | `mod-loader/` |
| `DS1Mod/framework/` | `mod-framework/` |
| `DS1Mod/mods/` | `bundled-mods/` |
| `DS1Mod/DS1Mod.Framework.slnx` | `mod-framework/DS1Mod.Framework.slnx` |
| `DS1Mod/DS1Mod.Mods.slnx` (old subset duplicate, deleted) | `bundled-mods/DS1Mod.Mods.slnx` |
| `DS1Mod/README.md` | `docs/mod-framework-architecture.md` |
| `DS1Mod/MM2_RESEARCH.md` | `docs/research/MM2_RESEARCH.md` |
| `lib/` | `vendor/` |
| `plans/`, `UI_REDESIGN_PLAN.md` | `docs/plans/` |
| `AVALONIA_*` | `docs/avalonia/` |
| `*_dump.txt` (ESD dumps) | `docs/research/esd-dumps/` |
| `boss_overrides.json` | `config/boss_overrides.json` |
| `build.bat`, `uninstall.bat` | `scripts/` |
| `generate_textures.csx` | `tools/scripts/generate_textures.csx` |
| `test_mods/`, `tmp_check.csx`, `DarkSoulsModLoader/qml` | `scratch/` |

Unchanged: `gamedata/`, `reference/`, `tools/`, `examples/`, `skills/`. Namespaces and assembly names (e.g. `DarkSoulsModLoader`, `DS1MegaRando.*`, `DS1Mod.*`) did not change.
