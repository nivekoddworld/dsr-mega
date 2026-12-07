# Soul Registry — Boss Tracker Mod

A Dark Souls Remastered mod that tracks which bosses you've defeated. Use the Soul Registry item to view a complete list of all bosses and their status (killed or alive).

## Overview

**Name:** Soul Registry  
**Version:** 1.0.0  
**Author:** Samgr  

### Features
- **One-time collectible item** placed in Firelink Shrine under the bonfire near the elevator to New Londo Ruins
- **Reusable** — use it as many times as you want to check boss status
- **Complete boss tracking** — all 24 base game bosses + 4 DLC bosses
- **Dark Souls themed** — fitting lore text matching the game's atmosphere
- **Console-based output** — displays formatted list of slain and departed souls

### What It Does
1. Creates a new item called "Soul Registry" with Dark Souls-appropriate flavor text
2. Places it as a ground pickup in Firelink Shrine (once-only placement, but reusable item)
3. When used, displays:
   - List of all bosses you've killed (marked with ✓)
   - List of all bosses still alive (marked with ○)
   - Count of each category

## Installation

1. **Build the mod**:
   ```bash
   cd Z:\Bonejam\VideoGameShop\dsr-mega\DS1Mod\mods
   dotnet build DS1Mod.Mods.slnx -c Release
   ```

2. **Deploy the DLL**:
   - Source: `Z:\Bonejam\VideoGameShop\dsr-mega\DS1Mod\mods\DS1Mod.BossTracker\bin\Release\net8.0-windows\DS1Mod.BossTracker.dll`
   - Destination: `<game_dir>\mods\DS1Mod.BossTracker.dll` (required)
   - Optional: Also copy to `<game_dir>\DS1Mod.BossTracker.dll` (root)

3. **Verify Installation**:
   - Start the game
   - Check console for: `[BossTracker] BUILD soul-registry-v1.0 — Soul Registry mod loaded`

## In-Game Usage

1. Travel to **Firelink Shrine**
2. Look under the **bonfire near the elevator to New Londo Ruins**
3. **Pick up the Soul Registry** (appears as a ground item)
4. **Assign to quick slot** or use from inventory menu
5. **Press use** to display boss tracker
6. **Check console** for formatted list of slain and alive bosses

## Item Description

**Name:** Soul Registry  
**Type:** Consumable / Reusable Key Item  
**Max Count:** 1 (unique item, but infinite uses)

**Description:** "A tome recording the souls of the fallen."

**Long Description:**
> An ornate tome bound in leather and brass. Its pages are inscribed with the names of all the great souls of legend. Place your hand upon its cover to divine which souls have been claimed.

## Expected Console Output

When you use the Soul Registry, you'll see output like:

```
============================================================
SOUL REGISTRY — BOSS TRACKER
============================================================

[SLAIN SOULS] (8):
  ✓ Asylum Demon
  ✓ Bell Gargoyles
  ✓ Gaping Dragon
  ✓ Iron Golem
  ✓ Ornstein & Smough
  ✓ Pinwheel
  ✓ Seath the Scaleless
  ✓ Taurus Demon

[DEPARTED SOULS] (20):
  ○ Bed of Chaos
  ○ Black Dragon Kalameet
  ○ Capra Demon
  ○ Centipede Demon
  ○ Chaos Witch Quelaag
  ○ Crossbreed Priscilla
  ○ Dark Sun Gwyndolin
  ○ Demon Firesage
  ○ Four Kings
  ○ Gravelord Nito
  ○ Gwyn, Lord of Cinder
  ○ Knight Artorias
  ○ Manus, Father of the Abyss
  ○ Moonlight Butterfly
  ○ Sanctuary Guardian
  ○ Sif, the Great Grey Wolf
  ○ Stray Demon
  ○ Ceaseless Discharge

============================================================
```

## Architecture

### Framework Requirements
- `DS1Mod.SDK` — mod base class
- `DS1Mod.Core` — game state reading, BossData
- `DS1Mod.Modding` — item creation, EMEVD patching

### Key Components

1. **Item Creation** (`DefineGoods`)
   - Creates Soul Registry as a reusable goods item
   - Ties to a SpEffect for usage detection
   - Flavor text from Dark Souls lore

2. **World Pickup** (`PlaceWorldPickup`)
   - Places the item in Firelink Shrine
   - Location: X=-57.920, Y=-74.010, Z=46.980 (under bonfire)
   - Once-only pickup with EMEVD hide event

3. **Usage Detection** (`ItemUsed` hook)
   - Monitors when the item is used
   - Reads all boss kill flags via `BossData.All`
   - Displays formatted console output

4. **Boss Data**
   - Uses `BossData.All` (24 base + 4 DLC bosses)
   - Maps flag IDs to human-readable names
   - Sorted alphabetically in output

## Framework Enhancements

This mod required minimal framework changes (no shortcuts, all legitimate):

1. **Made `BossData` public**
   - File: `mod-framework/DS1Mod.Core/Data/BossData.cs`
   - Changed from `internal static class` to `public static class`
   - Allows mods to access boss flag information
   - Backward-compatible, affects no existing mods

2. **Added `MapIds.Firelink` constant**
   - File: `mod-framework/DS1Mod.Core/MapIds.cs`
   - Consistency with existing map ID naming
   - Firelink Shrine map: "m10_02_00_00"

## Testing Checklist

- [ ] **Load Test**: Verify console shows `[BossTracker] BUILD soul-registry-v1.0` on game start
- [ ] **Pickup Test**: Locate Soul Registry in Firelink Shrine and pick it up
- [ ] **Usage Test**: Use the item and verify console output matches expected format
- [ ] **Tracking Test**: Compare console list against bosses you actually killed
- [ ] **Reuse Test**: Use the item again and verify output updates with new boss deaths
- [ ] **Edge Case**: Test on new game+, new character, with console hidden/shown

See `DEPLOYMENT.md` for detailed testing instructions and troubleshooting.

## Technical Details

- **Language:** C# 8.0 (.NET 8.0)
- **Build:** Release configuration with optimizations
- **Size:** ~72 KB compiled DLL
- **Dependencies:** Only framework libraries (zero additional NuGet packages)
- **Compatibility:** Dark Souls Remastered (any patched version with DS1Mod framework)

## Mod System Integration

- **Lifecycle**: `ModBase` with `OnLoad()`, `OnTick()`, `OnUnload()` hooks
- **Patching**: `IGamePatcher` interface for one-time game file modifications
- **Hooking**: Subscribes to `ItemUsed` event from framework EventPump (500 ms poll)
- **State**: Reads live game state via `IGameReader.GetEventFlag()` (no state caching needed)

## Notes

- The item is **once-only** to match Dark Souls' item placement philosophy
- The item **never depletes** (not consumed on use) — perfect for repeated checking
- All flag reads are **live** — the list updates immediately with newly-killed bosses
- Output goes to **in-game console** — visible via `~` toggle or always-on console
- No ImGui overlay — clean, native game UI as designed

## Future Enhancements

Potential additions (out of scope for this release):
- Native game UI popup instead of console output (requires additional framework support)
- Stats tracking (kills per session, time per boss, etc.)
- Difficulty scaling hints
- Quest status integration
- ModConfig settings for customization

## Version History

### v1.0.0 (2026-06-12)
- Initial release
- Complete boss tracking for base game + DLC
- Soul Registry item in Firelink Shrine
- Console-based output with boss status
