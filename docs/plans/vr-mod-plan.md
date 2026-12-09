# Plan: First-Person and VR for DSR

Goal: a first-person camera mod first, then a VR mod for Dark Souls Remastered (DSR 1.3.1), built on the DS1Mod framework (`dinput8.dll` injector + in-process .NET mods).

Each phase ends in something playable, and the later phases depend on the earlier ones. Stop at any phase if it's good enough.

## Phase 0: Research (no game changes)

- Read ds3fps (https://github.com/Dasaav-dsv/ds3fps): how it enters first person, hides the body, aims attacks at screen center, handles lock-on.
- Read the Elden Ring "First Person Souls" source for its camera hooks and stereo-related ideas.
- Read Zullie's DS3 Cheat Engine script (AimCam approach) and the DSR Nexus first-person mod page (mod 1110) for how it hides meshes and places the camera.
- Check whether an existing generic VR injector already works with DSR. If it does, decide whether to build our own or integrate.
- Output: `bundled-mods/DS1Mod.FirstPerson/docs/first-person-notes.md` with candidate hook points and what carries over to DSR.

## Phase 1: Camera probe

- Scaffold `bundled-mods/DS1Mod.CameraProbe` (modeled on MenuProbe, but small).
- Find in DSR 1.3.1: the camera object (position, orientation, FOV), the player's position and facing angle, and the AimCam / bow-camera state.
- Method: dump candidate structures while moving the camera and player; use hardware write watchpoints (they worked here) to find the code that writes the camera; confirm by writing values and watching the result.
- Output: a verified offset table in `docs/research/` and `GamePointers` additions (AOB-based, so the offsets survive rebuilds of the same exe).

## Phase 2: First-person mod (`DS1Mod.FirstPerson`)

- Hook the point after the game updates the camera; set position to the head bone, set orientation from look direction.
- Mouse/stick look drives yaw and pitch; the player's facing follows camera yaw so attacks and rolls go the right way.
- Hide the player model (or head and torso) and set the near clip plane so the head isn't visible.
- Handle lock-on (disable or use a simple version), rolls/backstabs/ladders (smoothing), spells and bow aiming.
- Settings via an ImGui panel (FOV, head offset, toggle key).
- Done when: you can play the first area start to finish without the camera breaking.

## Phase 3: VR, head-tracked

- Add an OpenXR session in the C++ injector, driven off the existing D3D11 Present hook (`d3d_hook.cpp`).
- Start with a virtual screen: the game's frame shown on a large quad in the headset, with head tracking applied to the first-person camera.
- Needs: OpenXR SDK, a runtime (SteamVR/Oculus), swapchain creation sharing the game's D3D11 device.
- Done when: you can look around in the headset and the frame rate holds.

## Phase 4: True stereo

- Render the scene per eye: offset the camera by half the IPD, apply the headset pose and projection, render twice per frame (or alternate eyes frame by frame as a fallback).
- Fix per-eye problems: shadow maps, post-processing, screen-space effects, particles, the HUD and menus (place in 3D).
- Expect the largest time cost and a GPU performance hit.
- Done when: stereo depth looks correct and stable in the first area.

## Phase 5: Motion controllers

- Map hand poses to the weapon and shield, and trigger attacks from swings.
- This changes core gameplay, so keep gamepad controls as a working fallback.
- Treat as optional.

## Tooling and process

- Use the loader pipeline in `docs/AgentModPipeline.md` for every test: restore a save state at the location under test, launch with `--auto-load-character` and the mod, revert on close.
- Make a save state per test location (bonfire, boss arena, ladder, lock-on scenario) before starting.
- Build on the AutoLoad hooking technique (14-byte absolute jump with a verified prologue) for any code hooks.
- Offsets are hard-coded for DSR 1.3.1; each mod should verify prologue bytes and refuse to run otherwise.

## Risks

- Camera and lock-on logic fight overrides (the ds3fps author removed lock-on for this reason).
- Animation-driven camera movement (rolls, backstabs, ladders) causes violent swings without smoothing.
- Stereo rendering may need a deep hook in the render loop, and the Arxan/Present hooks may interact badly.
- On ARM Windows the x64 emulation could break the hooks (untested; see `docs/build-setup.md`).
- Motion sickness and tuning will take iteration.

## Suggested order and checkpoints

1. Phase 0 (a day or less), then decide: build our own or integrate an existing VR injector.
2. Phase 1 and Phase 2: first person is the first shippable milestone.
3. Phase 3: head-tracked virtual screen is the first VR milestone.
4. Phase 4 and Phase 5 only after phase 3 feels good.
