# Kiln Editor

A modern Avalonia editor for FromSoftware **FLVER** models (Dark Souls Remastered, Dark Souls 2
and later). Open a model directly, inspect meshes, materials, bones and dummy points in a
textured 3D viewport, edit it, and write it back to the original `.flver`, BND3/BND4
(`.partsbnd` / `.chrbnd`) or DCX container.

## Features

- Open `.flver`, `.flver.dcx`, `.partsbnd(.dcx)`, `.chrbnd(.dcx)` and generic BND3/BND4.
- 3D viewport with orbit / pan / zoom, TPF textures, wireframe, bone and dummy overlays.
- Virtualized trees for meshes, materials, bones and dummies, with a property inspector.
- Edit names, materials and texture paths, bones and dummies; delete and reorder meshes;
  undo/redo everything.
- glTF 2.0 import/export (`.glb` with embedded PNG base-colour textures). FBX is out of scope
  for v1: there is no managed library that would keep the single-file publish small.
- Saves back into the original container and compression format.
- Publishes as one `KilnEditor.exe` (needs the .NET 10 Desktop Runtime).

## Layout

| Project | Purpose |
|---|---|
| `src/KilnEditor` | Avalonia app — startup, views, view models, viewport host |
| `src/KilnEditor.Core` | Documents, editing commands, textures, interchange — no UI or GPU |
| `src/KilnEditor.Render` | Veldrid/Vulkan viewport — no Avalonia dependency |
| `tests/KilnEditor.Tests` | Open/save/reopen roundtrip tests |

## Build

```sh
dotnet build KilnEditor.slnx
dotnet run --project src/KilnEditor
```

Publish a single executable to `tools/KilnEditor.exe`:

```sh
powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1
```

The renderer uses Veldrid and requests Vulkan first, falling back to Direct3D 11. GLSL shaders
are compiled to SPIR-V at runtime, so no Vulkan SDK is needed. `libveldrid-spirv.dll` is bundled
into the single executable and extracted on first run; no native file is shipped beside it.

### Tests

```sh
dotnet test tests/KilnEditor.Tests
```

Real-file roundtrip tests activate when `KILN_FLVER_SAMPLES` names one or more FLVER / BND files
(separated by `;`); without it they do nothing. No game assets are committed.

## Credits

Kiln Editor is inspired by **FLVER_Editor** by asasasasasbc
(https://github.com/asasasasasbc/FLVER_Editor) — its workflows and file-format research showed
what an FLVER editor needs to do. Kiln Editor is a new implementation and shares no code with it.

Model, binder, DCX and TPF I/O uses the vendored **SoulsFormats** library by Joseph Anderson.
