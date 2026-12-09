# Mod toolkit: hooks, patches, ticks, engine access

Shared code for mods that run inside the DSR process. Everything lives in `DS1Mod.Core` (`Native/`, `TickDispatcher.cs`) and `DS1Mod.SDK` (`ModBase`, `Mem`, `Engine`). The reference user is `example-mods/DS1Mod.FirstPerson`.

## Layout

| Type | Project | Role |
|---|---|---|
| `CaveAllocator` | Core | 64 KB RWX slabs within ±2 GB of the exe, thread-safe 16-byte bump allocation. Memory is never freed (a thread may still be inside it). |
| `HookRegistry` | Core | Chainable code hooks. Many mods can hook one address. |
| `BytePatches` | Core | Owner-tracked byte patches with expected-bytes checks and restore. |
| `CodeGen` | Core | Iced helpers: `Preserving`, `XmmSaved`, `EmitSafeCall`, `Xmm(i)`. |
| `TickDispatcher` | Core | Game-thread and render-thread per-frame loops. |
| `ModBase` | SDK | `OnGameTick`, `OnRenderTick`, `InstallHook`, `PatchBytes`, `UnpatchBytes`, `AllocCave`, `ReleaseNative`. |
| `Mem` | SDK | Fault-safe reads (`SafeBytes/Ptr/Int/Float/Byte`), `Chain`, `Read<T>`, `Write<T>`, `Base`. |
| `Engine` | SDK | Verified RVAs and offsets, character enumeration, action mask, enemy gauge slots. |

`Iced` is a shared assembly (like Core and SDK) so `Assembler` types cross the host/mod boundary.

## Hooks

```csharp
InstallHook(0x24FDDE, a => CodeGen.Preserving(a, done =>
{
    a.mov(r10, dataAddress);
    a.cmp(__byte_ptr[r10], 0); a.je(done);
    // ... emit code ...
}, rax, r10), HookPoint.After);
```

* The target is patched once with `jmp [rip+disp32]` through a pointer cell. The chain is: all `Before` bodies, the displaced original instructions (decoded and relocated by Iced), all `After` bodies, jump back.
* Adding or removing a hook builds a new chain and swaps the cell with one atomic 8-byte write. Removing the last hook restores the original bytes. Overlapping sites are rejected.
* The emit callback runs more than once (size probe, final encode, every chain rebuild): it must be deterministic and create its labels inside.
* A body must preserve every register and flag the original code needs. Use `CodeGen.Preserving` (flags + registers) and `CodeGen.XmmSaved`. To call managed code use `CodeGen.EmitSafeCall` with an `[UnmanagedCallersOnly]` function.
* Iced allows one label per instruction. Do not end a body with a label: jump to the label `Preserving` gives you instead.
* Check the site's bytes before installing (see `SiteMatches` in the first-person mod) so a different game build is never hooked blindly.

## Byte patches

`PatchBytes(rva, bytes, expected)` refuses to write unless the current bytes equal `expected` (or are what another owner already wrote). `UnpatchBytes(rva)` undoes this mod's patch. Toggling is cheap, so patches can follow a setting every tick.

## Ticks

Override in `ModBase`; the host subscribes a mod only for the loops it overrides.

* `OnGameTick`: main simulation thread, at the entry of `PlayerMoveInputUpdate` (exe+0x396860, only while a player exists). Toggling patches here cannot race the code they patch.
* `OnRenderTick`: render thread, once per presented frame, before the ImGui overlays.
* `OnTick` (2 Hz) and `IGuiMod.OnGui` are unchanged.

A throwing callback is isolated and never reaches the game.

## Lifetime and hot reload

The host unsubscribes ticks, calls `OnUnload`, then calls `ReleaseNative` for the mod (removes any hook and byte patch it still owns), then unloads the load context. In `OnUnload`, make the generated code inert first (clear its enabled flag), call `ReleaseNative()`, and stop any thread or timer. The host reports `old version fully unloaded` when nothing keeps the old version alive.

Do not keep a mod object in a static, in an async state machine, or in a long-lived native callback: that blocks unloading. The host's own reload and event-pump code were fixed for exactly this (see `UnloadExisting`, `EventPump.TickMods`).

## Engine

`Engine.Rva` holds verified code and data RVAs, `Engine.Off` the structure offsets. Helpers: `PlayerChr`, `WorldChrMan`, `Characters()`, `ActiveEnemies()`, `Handle/Hp/MaxHp/Team/Position(chr)`, `ActionWord(i)` / `ActionPressed(id)` (device-agnostic action mask; action id = 32*word + bit, lock-on = 0x36), and `GaugeRecord(slot)` for the native enemy HP bars. Findings behind the numbers: `example-mods/DS1Mod.FirstPerson/docs/`.

## Scratch testing

`tools/ds1eval.py` talks to the in-game Eval REPL (Roslyn, `DS1Mod.Core.Native` and Iced pre-imported), which is how the chain, tick and restore behaviour was verified: subscribe a tick, chain two hooks on one address, release one, release all, and compare the bytes at the site with the original.
