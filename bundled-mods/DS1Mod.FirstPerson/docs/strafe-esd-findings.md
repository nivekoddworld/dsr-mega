# c0000.esd strafe / lock-on locomotion — findings (offline, DSR 1.3.1)

Source: `chr/c0000.esd.dcx` dumped to ~6500 lines (2 state groups: 0 = 225 states, 1 = 277 states).
Dumper: scratchpad `esddump` (SoulsFormats ESD). Nothing was run against the game.

## What the dump shows
- State entry arg of `bank1 id3` is `82 <int32>` = animation id (e.g. 0:1=6960, 0:2=3200, 0:3=5200, 0:4=4200,
  0:5=3150, 0:6=5150, 0:7=4150, 0:8=7060.., 0:37=610, 0:38=640; group 1: 7500.., 3000/3001/3002, 5500.., 4000..).
  The 3200/5200/4200 and 3150/5150/4150 triples are the likely walk/run/dash locomotion pairs
  (normal vs. the "150" variants; NOT confirmed against c0000.anibnd — would need to map ids to a000_* names).
- Group 0 state 0:0 is the idle root. Its outgoing conditions go only to 1, 8, 16, 29, 37, 38, 72, 113, 216.
- **Locomotion states 0:2–0:7 (and 125 of 225 states in group 0, 100+ of 277 in group 1) have NO incoming
  ESD transition.** Their ids are never a COND target. They are entered by the engine (C++ sets the state id
  directly, ESD "state change request"), each only exiting via COND -> 8 (fn 0x128=296) or -> 0.
- Condition evaluators use function ids like 0x128 (296), 0x131 (305), 0xE9 (233), 0x13B, 0x70, 0x6D, 0x3E8,
  0x1CE/0x1CD, 0x105... Counts: 102 (440 uses), 112, 109, 116, 111, 115, 104, 225 ... I found **no function I can
  positively identify as a lock-on / target flag**. Which of these is lock-on is unknown without disassembling the
  ESD function table in the exe.

## Conclusions
1. Choice of lock-on vs free locomotion is made (at least for 0:2..0:7 style states) by the engine picking the
   state id, not by an ESD condition. Overriding one ESD condition to "always true" therefore will not force
   strafe locomotion; there is no single gate to patch.
2. Even if a lock-on test function exists in the entry conditions of 0:0 (fn 305/233 -> state 1 looks like a
   stick-input/movement test), the strafe animations (a000 strafe set) are driven by the engine's lock-on
   flag/target handle — no-target risk is likely a null target deref or the engine dropping lock-on next frame.
3. Not safe to prototype. No IGamePatcher was written; nothing installed.

## Recommended next step
Follow the DS3 mod's approach: set the engine-side strafe/lock-on flag (the "LbStrafe" equivalent in DSR's
ChrIns/PlayerIns, or the byte the ESD function for the lock-on test reads), found by disassembling the function
dispatch the ESD VM uses for ids 0x128/0x131 and looking for which reads a ChrIns lock-on field.
Alternative: find the code that writes the player's state id (id for 0:2..0:7) and see what it tests.
