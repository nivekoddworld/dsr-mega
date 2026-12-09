# First-person / VR research notes (Phase 0)

Sources read: the ds3fps repo (https://github.com/Dasaav-dsv/ds3fps; README, `src/camera/*`, `src/AOB.cpp`, `src/asm.cpp`, `Defs.h`), the vorpX supported-games page. Not read: Nexus pages (HTTP 403 to automated fetch: DSR mod 1110, mod 266, DS3 mod 20), the Elden Ring mod source (only a news article was indexed, not studied).

## ds3fps: how it works (Dark Souls 3, `dinput8.dll`, C++)

- Same injection style as ours: a proxy `dinput8.dll`, plus AOB scans at startup to resolve version-independent pointers (WorldChrMan, FrpgHavokMan, SprjEventFlagMan, UserInputManager, etc.) and code locations.
- **Camera control:** it does not override the normal follow camera. It sets a camera-mode value (`CamModePtr = 3`) and writes the game's **debug camera matrix** (`DebugCamPtr`), and also the base camera matrix (`BaseCamPtr`). Per frame (`AttachToHead()`): head bone position + orientation quaternion come from the Havok skeleton (`FrpgHavokMan` -> bone table; head is bone index 14 in DS3), and the camera is placed at the head plus small offsets (armor/weapon dependent "viewmodel" offsets so the camera doesn't clip into helmets).
- **Look input:** mouse and right-stick values are read straight from the game's UserInputManager and turned into yaw/pitch of the camera; the player's facing (`PlayerRotPtr`) is then set from the camera yaw, so attacks and rolls go where you look. Vertical and horizontal look limits (`max_look_v`, `max_look_h*`) vary by animation, driven by TAE event data (`TAE.cpp`).
- **Head tracking:** in selected animations the camera follows the head bone rotation (`Q_Transform` = head quaternion delta); optional for rolls and heavy hits.
- **Strafe/aim:** movement is "strafe relative to screen centre" by writing the lock-on strafe flag (`LbStrafePtr`); attacks, spells and thrown items aim at screen centre via patched code.
- **Lock-on:** removed in first person (it fights the camera). The lock-on button held ~0.3 s toggles first/third person.
- **Hiding the body:** a code patch (`HeadSizeCodeAOB`) changes how the head size is read, plus param edits (`UpperArmParamData`) for the arms. The player is not fully hidden; arms/weapon are what you see.
- **Code patching:** assembled with asmjit into a code cave near the exe (`VirtualAlloc2` / `VirtualAllocNear`), jump-patched in (same idea as our 14-byte absolute jump, but with rel32 caves).
- **State persistence:** first-person on/off stored in an event flag (1099) so it survives loads.
- Settings in the game's own menu (English only) and `FPS.ini`.

## What carries over to DSR

- Architecture matches the DS1Mod framework: in-process access, AOB resolution, code caves, ImGui for settings.
- The **debug camera** idea is promising for DSR: DS1 has a debug/free camera (a DSR Nexus mod restores the debug menu with a Debug Camera). If DSR has the same camera-mode switch + debug camera matrix, the same approach (select the debug cam, write its matrix) avoids fighting the follow camera. To verify in the camera probe.
- Head bone position/orientation from the Havok skeleton: need the DSR 1.3.1 path (and the head bone index; DS1 skeleton differs from DS3).
- Player facing and input: need the DSR equivalents of the player rotation field and the input values (mouse/stick) in the input manager.
- Aim-at-screen-centre and lock-on strafe patching are separate sub-problems; DS1 has no ranged-aim-at-camera for melee, so melee likely needs less than DS3.

## What does not carry over

- All offsets and AOB patterns are DS3-specific (different engine version). They show *which kinds* of values to find, not the values.
- DS3's TAE-driven per-animation look limits would need a DS1 equivalent, or a simpler fixed limit to start.

## VR

- vorpX (a commercial stereo-3D VR driver) lists **Dark Souls Remastered** on its supported-games page (https://www.vorpx.com/supported-games/). So a generic VR driver route exists today for DSR. Cost, quality and whether it handles first person well were not checked.
- No open-source DSR VR mod was found in this pass (search was limited).

## Decisions / next steps

1. Phase 1 (camera probe) should look for: the camera mode value and the debug camera matrix, the base camera matrix, the player rotation field, the head bone position and quaternion (Havok skeleton), and mouse/stick input values.
2. Before building our own stereo (Phase 4), try vorpX on DSR to see what it already gives us, and use it to decide whether our own VR work is worth it.
3. Read the Nexus pages in a browser (they block automated fetches) for the DSR first-person mod 1110 and the DSR debug-menu mod 266.
