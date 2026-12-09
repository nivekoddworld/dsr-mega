# DSR 1.3.1 camera findings (Phase 1)

Found with the DS1Mod.CameraProbe mod (matrix scan + hardware write watches). Exe base 0x140000000, offsets below are `exe+RVA`.

## The camera matrix

A 4x4 float matrix, row-major, rows 0-2 are the rotation, row 3 is the world position:

| Row | Meaning | Example |
|---|---|---|
| r0 (floats 0-2, w=0) | right, flat (y ~ 0) | (-0.76, 0.00, -0.65) |
| r1 (floats 4-6, w=0) | up | (0.15, 0.97, -0.17) |
| r2 (floats 8-10, w=0) | forward (points at the player) | (0.64, -0.22, -0.74) |
| r3 (floats 12-15) | position, w = 1 | (502.73, 137.31, 186.76, 1) |

- Third-person camera sits ~4.5 units from the player, ~2 units above their feet.
- The game keeps many identical copies (16 found in one scene, in heap pools, e.g. 0x20A3ECD0..0x20A40210, 0x2505F230.., 0x104F8140, 0x2B422BF0). Copies differ slightly in time (a frame or two apart), so they are written in sequence each frame.
- A y-negated copy exists (water reflection camera), and a separate matrix with fixed direction (-0.72, -0.34, 0.60) is the shadow/light camera (ignore it).
- Probe heuristics that worked: orthonormal 3x3, 4th column (0,0,0,1), up vector y > 0.8, right vector y ~ 0, 2-15 units from the player, rotation changes when the camera is turned and is steady when it is not.

## Who writes it (main thread, once per frame, in this order)

1. `exe+0x235F39`: copies the matrix (the first copy in the frame, i.e. nearest to where it is produced). Part of a small copy-transform function. Call chain: `0x23528B` <- `0x508557` <- `0xC95062` <- `0x617A0A` <- `0x24FD82`.
2. `exe+0x24FDCC`: copies the matrix into the camera object at `[rdi+0x10]` (same function that contains `0x24FD82`; this is the per-frame camera update). Caller chain continues through `0xE1187A` / `0xE11D7A` / `0xE2C81E` (vtable dispatch `call [rax+0x10]`).
3. `exe+0xFE3CD0`: copies the matrix into a large manager object at `[rbx+0x53180...]` (rows at +0x53180, +0x53190, ...). Called via `0x2508A5` from the same update tick.
4. Render thread: `exe+0x11BD4ED` copies it again for rendering (another thread, so main-thread overrides applied before it are what the renderer sees).

## Implication for first person

- Override the matrix **after step 3** and before the render thread copies it (step 4), by hooking the code after the `0xFE3CD0` copy (or overriding the manager copy at `[rbx+0x53180]` right after it): set r3 to the head position and r0-r2 from the look direction.
- Also write it in step 2's camera object if we want the game's own logic (aiming, lock-on) to agree.
- Not yet found: function boundaries for 0x24FDCC/0xFE3CD0 (needed to place a clean hook), the player head bone position, the player rotation field, the input values.

## Mouse/keyboard input (DirectInput proxy)

`dinput8.dll` now patches DirectInput inside the process: `DS1Mod_SetMouseRate(dx, dy)`, `DS1Mod_PressKey(dik, polls)`, `DS1Mod_GetMouseCalls()`. Used by the probe to turn the camera and press Esc without any OS input.
