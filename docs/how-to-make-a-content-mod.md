# How to make a content mod

A **content mod** is a set of *loose files* laid over the Dark Souls Remastered folder (textures, models, sounds,
params, event scripts, ...). No code runs. The mod loader backs up whatever it overwrites and puts it back
afterwards. Requires a UXM-extracted game (loose files are only read from an unpacked game). For logic use a
[code mod](how-to-make-a-code-mod.md).

## 1. Create the empty mod (always start here)

```sh
python tools/make_content_mod.py "Cyan Hollow" --author you --description "Recolors the Hollow"
```

Options: `--copy-from-game chr/c2509.chrbnd.dcx` (repeatable; copies the vanilla file into `files/` so you can
edit it; uses `--game-dir` or the loader's saved game folder), `--out <dir>` (default `examples/`), `--zip`
(also write `cyan-hollow.zip`), `--json`, `--force`.

Result:

```
examples/cyan-hollow/
  mod.json      {"name": "...", "version": "1.0", "author": "...", "description": "..."}   (name is required)
  files/        mirrors the game folder
```

## 2. Add your files

Put each edited file under `files/` at the same relative path it has in the game folder:

`files/chr/c2509.chrbnd.dcx` replaces `<game>/chr/c2509.chrbnd.dcx`.

Rules (the loader rejects violations): no `..` or absolute paths; nothing under `mods/`; no `dinput8.dll`;
two content mods cannot own the same file. Format help: unpack/repack archives with SoulsFormats
(`vendor/SoulsFormats`), see [`lua-ai-scripts.md`](lua-ai-scripts.md), [`emevd-events.md`](emevd-events.md) and
[`adding-items.md`](adding-items.md). A worked example (texture recolor via BCnEncoder) is
`examples/content-mod-example/`.

## 3. Validate (changes nothing)

```sh
dotnet run --project mod-loader -- --headless --validate --content-mod examples/cyan-hollow --json
```

It reports errors, files added vs overwritten, and conflicts.

## 4. Test in the game

```sh
dotnet run --project mod-loader -- --headless --content-mod examples/cyan-hollow --revert-on-game-close --json
```

This applies the files, launches the game (Steam copy via Steam, otherwise the exe; override with
`--steam` / `--no-steam`), waits, then restores the vanilla files and exits. Without `--revert-on-game-close`
changes stay until `--headless --revert`. Use `--no-launch` to only apply. Full flags:
[`mod-loader/CLI.md`](../mod-loader/CLI.md).

## 5. Ship it

Zip the folder contents so `mod.json` is at the zip root (`--zip` does this), or share the folder. Users
install it from the mod loader's Content Mods section (zip or folder) or load it via `--content-mod`.
