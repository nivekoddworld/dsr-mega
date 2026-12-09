# How to make a code mod

A **code mod** is a .NET 10 DLL that runs *inside* the DSR process (via the `dinput8.dll` framework). Use it for
logic: hooks (boss killed, fog gate, death...), memory reads/writes, ImGui overlays, and patching game files
(params, events, text, AI) at startup. For pure asset swaps (textures, models, sounds) use a
[content mod](how-to-make-a-content-mod.md) instead. A mod may do both: ship a DLL and loose files.

A bug in mod code can crash the game. Every mod call is wrapped in try/catch, but still keep hooks small.

## 1. Create the empty mod (always start here)

```sh
python tools/make_code_mod.py "Big Head Mode" --author you --description "Makes heads big"
```

Options: `--gui` (adds `IGuiMod.OnGui()` for an ImGui overlay, targets `net10.0-windows`), `--patcher` (adds
`IGamePatcher.Patch()` and a reference to `DS1Mod.Modding` for editing game files), `--out <dir>` (create it
elsewhere), `--json` (machine-readable output), `--force`.

With `--out` the mod can live in any folder, for example your own mods folder next to the framework checkout. The tool
writes a `Directory.Build.props` there (if none exists above it) so the mod finds the framework through
`DS1_FRAMEWORK_DIR`, or a sibling `FirstFlame-Modding-Framework` or `framework` folder. Mods outside `example-mods/`
are not added to any solution; build them with `dotnet build <mod folder>`.

This creates `example-mods/DS1Mod.BigHeadMode/` with `DS1Mod.BigHeadMode.csproj`, `BigHeadModeMod.cs` and a
README, and registers it in `example-mods/DS1Mod.Mods.slnx` and `DS1Dev.slnx`.

## 2. Write the mod

Edit `example-mods/DS1Mod.<Name>/<Name>Mod.cs`. The class extends `ModBase`:

| Member | When it runs |
|---|---|
| `Name`, `Version`, `Author` | metadata (required) |
| `InitializeConfig(ModConfig)` | optional: declare settings (`config.AddBool("x", true)`) |
| `Patch(IPatchContext)` (`IGamePatcher`) | once at startup, *before* `OnLoad`, to edit game files |
| `OnLoad(IModContext ctx)` | once; subscribe to `ctx.Hooks.*` events here |
| `OnTick()` | about every 500 ms |
| `OnGui()` (`IGuiMod`) | every frame on the render thread |
| `OnUnload()` | when the mod is unloaded |

Hooks: `BossKilled`, `FogGateEntered`, `PlayerDied`, `PlayerLeveledUp`, `ItemUsed`, `EnemyDamaged`
(see `framework/DS1Mod.Core/GameHooks.cs`). Memory access is `GameMemory.Read<T>` (direct pointers).

Copy patterns from working mods: `example-mods/DS1Mod.FogLogger` (hooks), `DS1Mod.HpLogger` (tick polling),
`DS1Mod.ImGuiDemo` (overlay), `DS1Mod.AsylumSlam` / `DS1Mod.GoofyDemon` (patchers).

## 3. Build

```sh
dotnet build example-mods/DS1Mod.BigHeadMode -c Release
```

Output: `example-mods/DS1Mod.BigHeadMode/bin/Release/net10.0*/DS1Mod.BigHeadMode.dll`.

## 4. Test it in the game

Easiest (also what an agent should use): the mod loader CLI. It deploys the framework, loads only your mod,
launches the game, and puts everything back when the game closes.

```sh
dotnet run --project loader -- --headless --code-mod example-mods/DS1Mod.BigHeadMode/bin/Release/net10.0 --revert-on-game-close --json
```

`--code-mod` takes a `.dll` or a folder. Add `--no-steam` to start the exe directly, `--content-mod <path>` to
combine with a content mod. Full flag list: [`loader/CLI.md`](../loader/CLI.md).

Manual alternative: copy the DLL into `<game>/mods/` and launch through DarkSoulsModLoader (GUI).

## 5. Where to read more

- Architecture and lifecycle: [`mod-framework-architecture.md`](mod-framework-architecture.md)
- Editing game files from a mod (`IGamePatcher`): [`writing-a-patcher-mod.md`](writing-a-patcher-mod.md), [`adding-items.md`](adding-items.md), [`emevd-events.md`](emevd-events.md), [`lua-ai-scripts.md`](lua-ai-scripts.md)
- ImGui overlays: [`imgui-overlay.md`](imgui-overlay.md)
- Agent skill cheat sheets: `skills/ds1mod-sdk.SKILL.md`, `skills/ds1mod-modding.SKILL.md`, `skills/ds1mod-memory.SKILL.md`, `skills/ds1mod-examples.SKILL.md`
