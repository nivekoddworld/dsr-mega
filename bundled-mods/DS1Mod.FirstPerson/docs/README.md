# DS1Mod.FirstPerson: design and findings (DSR 1.3.1)

First-person camera and movement for Dark Souls Remastered 1.3.1 (exe base `0x140000000`, ASLR off). All offsets are `exe+RVA`
unless noted. Everything runs inside the game via the DS1Mod framework. Nothing here sends OS-level input.

## What the mod does

| Feature | How |
|---|---|
| Camera at the head | Hook at `0x24FDDE` rewrites the camera position after the game copies its matrix (camera stub `first-person-cam-stub.asm`). The look direction stays the game's own. |
| Head follows the animation | Pose-loop hook at `0x82FDE4` captures bone 41 (Head) translation of the player's pose object (`first-person-pose-stub.asm`). The camera adds it, scaled (sliders), to the player position. |
| Head hidden | The same pose hook zeroes the bone-41 scale, for the player's pose object only (rcx == data+0x78). |
| No camera swing while strafing | NOP the four auto-rotate stores: `0x237F98`, `0x2383C9` (pitch `+0x140`), `0x237FB4`, `0x2383E5` (yaw `+0x144`). Sites from the community "Camera Fix" cheat table. |
| Body faces forward, real strafe/backpedal animations | Patch `0x396EB3` (7 bytes `cmp [rdi+0x21d],0` -> `xor eax,eax`) so `PlayerMoveInputUpdate` always calls `PlayerFacing_LockOnAware`. |
| Rolls go where you press | The patch above is undone for 250 ms after a roll press so the original free-walk routine turns the body to the stick. The press is Space, or the gamepad roll bit in the game's action mask (word 0, bit 26). |
| Looking down | The forward offset is applied along the horizontal look direction only, plus a boost that grows with look-down pitch (`data+0xD8`). |

All hooks and patches are owned by the toolkit and restored on unload (hot reload safe). The settings window is hidden until F9 is pressed
(F9 toggles it).

## Key structures

- **Camera object** (`[rdi]` in the camera hook): matrix at `+0x10..0x4F`. Rows r0 right, r1 up, r2 look direction, r3 position. In third person r2 points at the player.
- **posData** = `[[PlayerChr+0x48+boost]+0x28]`: `+0x04` facing angle (radians), `+0x10/0x14/0x18` position xyz.
- **Player pose**: `*(*(*(chr+0x30)+0x5B8)+0x20)`. Skeleton c0000 has 61 bones; bone 41 = Head. Output entries are 0x30 bytes: translation at +0, scale at +0x20. The head value is character-space (about `(0, 1.49, 0)` standing), not world-space.
- **Camera controller** (heap): yaw `+0x144`, pitch `+0x140`; the auto-rotate stores above write them.
- **Action mask** (device-agnostic, keyboard and gamepad after mapping): `[[[ [0x141c6aea0]+0x10 ]+8 ]+0x50]` -> words `+0,+4,+8,+C`. Gamepad roll press sets word0 bit 26 for one frame. Helpers `FUN_1401a3f30/3fe0/4090` read bits 29/30/31 of word 4 (actions 0x3D/0x3E/0x3F).

## Movement: what was learned (Ghidra)

`PlayerMoveInputUpdate` (RVA `0x396860`) runs every frame and chooses a facing routine:

```
if ([playerPad+0x21d] != 0 && [moveCtrl+0x350] == 0)  PlayerFacing_FreeWalk   (0x397E00)   // body turns toward the stick (third person)
else                                                   PlayerFacing_LockOnAware (0x3985E0)  // reads chr+0x1A0 lock-on byte; unlocked: faces the camera
```

- The test is at `0x396EB3` (first call) and again at `0x396EED`. Only `0x396EB3` is patched. `0x396EED` guards the block that computes the local move/roll direction; patching it breaks rolls.
- Forcing `LockOnAware` gives omnidirectional strafe and backpedal animations without a lock-on target, and the body keeps facing the camera. The mod's old "player follows camera" write became unnecessary and was removed.
- In `LockOnAware` rolls do not start for S/A/D (only forward), so the free-walk routine is needed for the roll press. The roll direction is decided in the first frames; 250 ms is enough.
- Writing `chr+0x1A0`, `chr+0x1B0..0x1C0` or `chr+0xFD4` from outside had no effect while the free-walk branch was selected.

## Lock-on disabled

The lock-on button is action id `0x36` = action mask word 4, bit 22 (`0x00400000`), a one-frame press. Action ids map as `id = 32*word + bit`
(for example `0x3D` = word 4 bit 29, `0x4D` = word 8 bit 13). The reader is `FUN_1401a3b60` (RVA `0x1A3B60`), a thin helper that calls the pad vtable `+0x88` with `0x36`.
It has five callers; the three in camera and player code (call sites `0x24FCFB`, `0x27C6E4`, `0x282717`) are patched from `E8 rel32` to `31 C0 90 90 90` (`xor eax,eax`), so they never see a press. The two menu callers (`0x73071F`, `0x7321F0`) are left alone.
The patch is applied only while `chr+0x1A0` (lock-on byte) is 0: if a lock is already active (for example from before the patch) it is switched off so the button can release it.
Found by recording the action mask with F9 while pressing lock-on, then walking the pad-helper functions in Ghidra (they sit 0x60 apart in id order). Do not patch the 0x4D reader (`FUN_1401a4b00`) or write `chr+0x1A0`: neither stops lock-on.
Note: scanning the on-disk exe is useless here (Arxan-protected); use the dumped binary in Ghidra.

## Native enemy HP bar (look at an enemy)

With lock-on off nothing shows the floating enemy bar, so the mod drives the game's own gauge for the enemy in the crosshair.

- Menu class `FrpgMenuDlgFEEnemyGauge`, vftable RVA `0x13AEC80`; a pool of 8 live instances. Per-slot update: `FUN_140673060(dlg, dt)` (RVA `0x673060`).
- Slot records: `[exe+0x1C88D98] + 0xDE8 + slot*0x24` (8 slots; accessor `FUN_14071caf0`). Layout (ints unless noted): `[0]` enemy handle = `chr+8` (-1 = free), `[1],[2]` screen x,y (floats, written by the engine), `[3]` depth (float, engine), `[4]` byte flag, `[5]` damage number (<=0 hides), `[6],[7]` display timers (float; the bar closes when they exceed a timeout), `[8]` byte on-screen flag (engine). Closing resets the record to `[0]=-1, [5]=-1`.
- `FUN_1406707f0` projects the enemy for every record with `[0] != -1` (so writing the handle is enough); `FUN_140673630` positions the dialog from `[1],[2]`. HP is read from the enemy: `chr+0x3E8` current, `chr+0x3EC` max.
- Handle format: bits 14-19 area index, bits 0-13 slot index. Lookup: `FUN_1403714b0(WorldChrMan, handle)`; WorldChrMan = `[exe+0x1C77E50]`, area arrays at `+0x440 + area*8` (`[0]` int count, `[8]` element array, 0x38-byte elements starting with the chr pointer; area count = `[[wcm+0x10]+0x18]+2`). Enemy position: `[[chr+0x48+0x20]+0x28]+0x10..0x18`.
- Mod: every ~66 ms pick the nearest living enemy inside a cone around the camera look ray (r2 at camera object `+0x30`, eye = r3 at `+0x40`), claim the highest free slot, write the handle, and hold `[6],[7]` at 0. When you look away the timers run out and the engine closes and frees the slot itself. All reads use `ReadProcessMemory` on self so stale pointers cannot crash the game.
- Found by scanning the heap for the vftable (one-off), snapshotting the pool with a bar up vs idle, and a write watch on the slot-free flag (`dlg+0x21C`).
- Hostility filter: team type is `[chr+0x68]+0x210` (int): player = 1, friendly NPC = 3, active enemies = 0, inactive/background characters = -1. Only team 0 is targeted. Found by diffing the character behind the bar for an NPC vs an enemy, then checking the value across all live characters. Hostile NPCs/invaders may use other values and would not get a bar (unverified).

## Things that failed (do not repeat)

- Zeroing the camera follow function (`0x3A0DC0`), forcing `posData+0x04`, and a mouse-driven own camera: the game recenters the camera from the player's heading, so the loop never settles.
- Hardware write watches on per-frame cells (yaw copies): game performance collapses.
- Full-memory snapshots in the REPL: about 600 MB each, performance collapses.
- Detecting rolls from measured speed: render-frame aliasing makes walking spikes look like rolls, and the mode never ends. Detect the roll press instead.
- A fixed 900 ms free-walk window: pressing S right after a roll makes the free-walk routine turn the body first (stall). 250 ms avoids it.

## Hook rules

- Patch = `FF 25 00 00 00 00 <abs64>` plus NOP padding; displaced instructions run in the stub; check instruction boundaries and jump targets.
- Save and restore xmm0-6 in stubs hooked mid-function.
- Allocating a stub near the exe failed here; use 14-byte absolute jumps or in-place edits instead.
- Assemble stubs with `ml64` from the readable `.asm`, extract with capstone, and check the disassembly before using it. Run `ml64` from PowerShell (Git Bash mangles `/c`).

## Open items

- A precise "roll finished" signal was not found; the 250 ms window is a timer. `chr+0x3F8` (140..169) and `chr+0x2E0` are counters, not state flags; `chr+0x2A6`/`0x520` never change.
- Weapons/arms are the game's third-person animations and mostly out of view; moving the head back to show them would show the back again. Not planned.
- VR: see `docs/plans/vr-mod-plan.md` in the repo root.

## Files here

- `camera-findings.md`: how the camera matrix is produced and copied, and the original discovery notes.
- `first-person-notes.md`: research on the DS3 first-person mod (ds3fps) and what carries over.
- `strafe-esd-findings.md`: the c0000.esd analysis (inconclusive: locomotion states are engine-selected, not ESD-gated).
- `first-person-cam-stub.asm`, `first-person-pose-stub.asm`: readable source of the two hook stubs. The assembled bytes are embedded in `FirstPersonMod.cs`.
