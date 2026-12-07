# MM2 (MenuMan) Structure Map — DSR Native UI Control

Sources: live phase-trigger sweep (2026-06-13) + static xref harvest of the MM2
global (RVA `0x1c88d98`, 191 code refs in `DarkSoulsRemastered.exe`).

## The mechanism

MM2's low region (`+0x030..+0x148`) is the per-menu **phase-trigger array**:
one int32 slot per menu window. Writing `1` opens the menu from gameplay; the
engine advances the slot itself (`2`/`3` = open, `0` = closed). API:
`GameUI.OpenMenuPhase(offset)` and the named `Open*()` wrappers in
`DS1Mod.Core/GameUI.cs`.

MM1 (the `fn1004` table at `+0x5C`) is **not** an opener — it is a phase value
the already-open menu's ESD polls. Writing it does nothing or crashes.

## Phase array (live-confirmed)

| Offset | Menu | Notes |
|---|---|---|
| +0x038 | Inventory | ActiveWindowId 11001 |
| +0x054 | unidentified "table view" | |
| +0x05C | Shop | empty without shop lineup bound |
| +0x060 | Repair | |
| +0x064 | generic dialog (`?Dialog? ID: 0`) | msg staged elsewhere |
| +0x070 | one-frame flicker | |
| +0x074 | generic dialog (`?Dialog? ID: 0`) | |
| +0x078 | Write message composer | |
| +0x084 | Stats | |
| +0x088 | Level Up | |
| +0x094 | Attune Magic | |
| +0x0AC | Briefing (multi-line) | params at +0x860 block |
| +0x0B0 | Summon Phantom view | |
| +0x0B4 | countdown dialog | window 17802, msg 7530, 20 s timer |
| +0x0C0 | Bonfire Warp | un-closable without warp unlocked |
| **+0x0D0** | **CloseMenu / back trigger** | tears down active menu |
| +0x0D8 | System Settings | |
| +0x0EC | Book of the Guilty | also `mov [+0xEC],1` in exe code |
| +0x0FC | Rate message | |
| +0x100 | Gestures | |
| +0x104 | "VICTORY ACHIEVED" banner | engine pulses 1→0, +0x1AC follows |
| +0x110 | faded bar popup | phase ran 1→2 |
| +0x118 | yes/no dialog shell | |
| +0x11C | Brightness settings | |
| +0x124 | screen fade to black | sticky at 1 — parameterized |

Dead/unconsumed as triggers: +0x030 (non-zero at idle), +0x03C, +0x050, +0x0A8.

## State mirrors (read-only)

| Offset | Meaning |
|---|---|
| +0x15C | pause tab index (0=Inv,1=Equip,2=Stats,3=Options) |
| +0x168/+0x16C | ActiveWindowId pair (11001=Inventory, 17802=countdown dlg, -1=idle); engine resets via one `mov qword [+0x168], -1` |
| +0x1C8 | set to -1 on some transition |
| +0x1F8 | 84 while inventory open |

## Dialog request/staging block (+0x800..+0x8CC) — static harvest

Engine accessors read/write these as a parameter struct before dialog phases:

- `+0x800/+0x804/+0x808` ints (`+0x808 ← -1` reset)
- `+0x80C/+0x810` bytes, `+0x814/+0x818` ints
- `+0x81C/+0x820` ints, `+0x824` byte, `+0x828` int (AOB anchor setter), `+0x82C` int, `+0x830` byte, `+0x834 ← -1` reset
- `+0x83C` compared against -1; `+0x840/+0x844/+0x848` ints
- `+0x84C` 16-byte block (briefing active params), `+0x85C` int
- `+0x860..+0x870` briefing request block (confirmed input: encoded msgId, show flag)
- `+0x874 ← 141082`, `+0x878 ← 30030` — **default dialog msg IDs**, set by accessor at RVA `0x71c3b0`
- `+0x87C/+0x888` ints, `+0x880` qword
- `+0x8AE/+0x8AF/+0x8B0` bytes, `+0x8B4/+0x8B6` words, `+0x8B8` int — second param block
- `+0x8C8` word, `+0x8CA` word, `+0x8CC` int — third param block (engine accessor returns `&mm2+0x8C8`)

## Other regions (static harvest)

- `+0x200..+0x398`: counters/state ints (`+0x208/+0x20C` are `add` accumulators — likely cursor/scroll deltas)
- `+0xA20..+0xA50`: pointer + byte-flag block
- `+0xBA0..+0xBCC`: int pair + byte flag
- `+0xDD8..+0xDE4`: int triple
- `+0xF64..+0xF7C`: indices + floats (`movsxd` — array indexing)
- `+0x10C8..+0x1138`: request-like block; `+0x10DC` gets constants 0x4D (77) and 0x12 (18); `+0x10F0..+0x1130` qword pointers
- `+0x1100/+0x1104`: int + byte toggling every frame (seen in live watch — frame pump)

## Dialog parameters — NOT in MM2 (rounds 4–5, negative result)

- Staging +0x874/+0x878 (or any of +0x800..+0x888) before firing the dialog
  phases (+0x064/+0x074) does not affect the dialog: it always renders
  `?Dialog? ID: 0`. Phase slots open an *empty shell*.
- Static trace of the `?Dialog? ID: %d` placeholder (string RVA 0x1374808,
  xref 0x53d42c): it's the FMG-lookup fallback inside GetMessage. The msg id
  arrives as a function argument (esi) from the dialog instance; lookup goes
  through the MsgRepository global ([rip]→+0x278 = Dialog FMG slot, +0x238 =
  InGameMenu slot). Dialog params live on the FrpgMenuDlgGeneral instance,
  populated by its caller (Talk ESD `OpenGenericDialog`, etc.), not in MM2.
- +0x118 (yes/no shell) did not re-fire in round 4 — needs preconditions.

## Practical path for custom native dialogs

Don't fight the MM2 shell. Use the supported parameter paths the framework
already has:
- **Talk ESD**: `OpenGenericDialog(type, msgId, btnType, numBtns, unk)` +
  `GetDialogButtonResult()` — full yes/no with answer detection.
- **EMEVD**: `DisplayGenericDialog` pulsed by flag (the GameMessages /
  MessageChannel pattern) with a reserved FMG id whose text is rewritten
  live → fully dynamic native dialog from C# at any time.
MM2 phase triggers remain the right tool for parameterless menus
(inventory, stats, level up, gestures, warp, …).

## Remaining research targets

1. Identify +0x054 table view and +0x110 bar popup (check +0x168 window id
   while open).
2. +0x124 fade: find what writes it besides us (xref RVAs available from the
   harvest script) to learn its parameter protocol.
3. Find the FrpgMenuDlgGeneral instance pointer (watcher pointer-dumps when a
   real dialog opens) if direct param injection is ever needed.
