# Kiln Editor — Plan

A modern, cross-platform, Avalonia-based FLVER editor for the Dark Souls family of games,
replacing the WinForms/MonoGame FLVER Editor. Kiln Editor is a separate program: it reuses
the file-format knowledge and workflow ideas of `tools-source/flver-editor` but shares no code.

## Architecture

```
KilnEditor (Avalonia app)  ──references──▶  KilnEditor.Core (documents, editing, textures, interchange)
        │                                            ▲
        └────────references──▶ KilnEditor.Render ────┘  (scene data types only)
```

* **`KilnEditor.Core`** — no UI, no GPU. Opens/saves FLVER (loose, `.flver.dcx`, BND3/BND4
  `.partsbnd`/`.chrbnd`), edits document data through commands, decodes TPF/DDS to RGBA, and
  imports/exports glTF. Everything here is unit-testable.
* **`KilnEditor.Render`** — Vulkan-capable viewport. No Avalonia dependency. Consumes
  `IRenderScene` from Core and renders orbit/pan/zoom, textures, wireframe, bones and dummies.
* **`KilnEditor`** — Avalonia shell only: startup, trees, inspector, dialogs and the
  `NativeControlHost` viewport slot. Editing logic never lives here.

Containers are preserved on save: a FLVER opened from a BND3/BND4 is written back into the
same binder (same file order, IDs and names), then the binder is re-serialized with the
compression type it was read with. A loose `.flver.dcx` keeps its DCX compression. No
decryption or extraction step is added.

## Old editor → Kiln Editor map

| Old file / area | New home | Notes |
|---|---|---|
| `Program.cs` open/save flow, `ReadBinder` | `Core/Documents/FlverDocument.cs` | detect DCX → FLVER / BND3 / BND4 |
| `TpfTextureDecoder.cs` | `Core/Textures/TextureDecoder.cs` | `TPF.Texture.Headerize()` → DDS → RGBA |
| `ProgramMeshUI.cs` | `Core/Editing/*MeshCommands.cs` + UI trees | delete/reorder; mesh rename maps to its material name (FLVER meshes have no name) |
| `ProgramNodesUI.cs` | `Core/Editing/*BoneCommands.cs` | rename + transform edits |
| `ProgramDummiesUI.cs` | `Core/Editing/*DummyCommands.cs` | position/orientation/reference edits |
| `Mono3D.cs` (camera, mesh upload, overlays) | `Render/Scene/*`, `Render/Vulkan/*` | rewritten on Veldrid |
| `ProgramFbxImport.cs` / `ProgramFbxExport.cs` | `Core/Interchange/` | glTF first; FBX only if a managed path is feasible |
| `Cloth*`, `Hkx*`, `Clm2` | — | out of scope for v1 |

## Deliberate decisions

* **FLVER2 only.** DS1 and DS2 both use FLVER2. `FLVER0` (Armored Core / pre-DS1) is out of
  scope for v1; it is rejected with a clear message.
* **Veldrid, not raw Silk.NET Vulkan.** Veldrid gives a Vulkan swapchain through the same
  `NativeControlHost` HWND, with a D3D11 fallback if Vulkan is unavailable, in a fraction of
  the code. The renderer requests the Vulkan backend first and reports which backend it got.
  Shaders are GLSL, compiled to SPIR-V with `Veldrid.SPIRV` (no Vulkan SDK install needed).
  `libveldrid-spirv.dll` is the only native file that may sit beside the published exe.
* **glTF is the interchange format.** `SharpGLTF.Toolkit` is pure managed. FBX is attempted
  only if it can be done without adding a large native dependency to the publish output.
* **Textures** decode through `Pfim` (DDS) with `BCnEncoder.Net` as the fallback for formats
  Pfim does not cover. Decoded data is RGBA8, ready to upload.
* **Undo/redo** is a command stack in `Core/Editing`; commands capture old values and revert
  through the same document mutators, so the UI only knows `Execute`/`Undo`/`Redo`.

## Phases

0. Lead: solution, projects, shared contracts, this plan.
1. Parallel: Documents, Render, UI, Editing agents (one folder each).
2. Lead: integrate real documents into UI + viewport, build and run.
3. Parallel: Interchange, roundtrip tests, read-only review.

## Verification

* `dotnet build KilnEditor.slnx` after every phase.
* `dotnet run --project src/KilnEditor` opens a real `.partsbnd.dcx` / `.chrbnd.dcx`.
* Roundtrip: open → save to a temp path → reopen → compare meshes, materials, bones, dummies,
  and material texture paths. Tests skip cleanly when no sample path is supplied.
* `build.ps1` publishes one `tools/KilnEditor.exe` with `SelfContained=false`.
