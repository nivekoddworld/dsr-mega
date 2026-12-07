# Soul Registry Mod — Deployment & Testing

## Build Status
✅ **Build successful** — No compilation errors, ready for deployment.

Built DLL location:
```
Z:\Bonejam\VideoGameShop\dsr-mega\DS1Mod\mods\DS1Mod.BossTracker\bin\Release\net8.0-windows\DS1Mod.BossTracker.dll
```

## Deployment Instructions

### 1. Deploy to Game Directory
Copy the compiled DLL to your Dark Souls Remastered game installation:

**Step 1:** Locate your game directory (e.g., `Z:\SteamLibrary\steamapps\common\DARK SOULS REMASTERED`)

**Step 2:** Copy the DLL to BOTH locations:
- `<game_dir>\mods\DS1Mod.BossTracker.dll` — **Primary location** (required)
- `<game_dir>\DS1Mod.BossTracker.dll` — **Root location** (optional but recommended per framework rules)

The DLL is located at:
```
Z:\Bonejam\VideoGameShop\dsr-mega\DS1Mod\mods\DS1Mod.BossTracker\bin\Release\net8.0-windows\DS1Mod.BossTracker.dll
```

### 2. Verify Installation
After copying, the mod will be loaded the next time you start the game. Watch for:
- Console message: `[BossTracker] BUILD soul-registry-v1.0 — Soul Registry mod loaded...`
- The Soul Registry item should be available in Firelink Shrine

## Game Testing Checklist

### Pre-Test Setup
- [ ] Dark Souls Remastered is fully patched (version 1.03 or later)
- [ ] Game directory has `mods/` folder
- [ ] `DS1Mod.BossTracker.dll` is placed in `mods/` folder
- [ ] All framework DLLs are up to date (if rebuilding, redeploy framework DLLs too)

### Load Test
1. **Start the game** and wait for title screen to finish loading
2. **Check the console** for startup messages:
   - Look for: `[BossTracker] BUILD soul-registry-v1.0 — Soul Registry mod loaded. Item ID: X, Trigger Flag: Y`
   - If you see this, the mod loaded successfully ✓

### Item Pickup Test
1. **Load into a save file** (any character works, doesn't need to be far in)
2. **Travel to Firelink Shrine**
3. **Look for the Soul Registry item**:
   - Location: On the ground in Firelink Shrine, **under the bonfire near the elevator to New Londo Ruins**
   - Description: "A tome recording the souls of the fallen"
   - If you see it, pickup placement works ✓

4. **Pick up the item**:
   - Walk over it to collect (once-only pickup, then item disappears)
   - Check inventory — should see "Soul Registry" with description
   - If present, item creation works ✓

### Item Usage Test
1. **In your inventory**, assign Soul Registry to a quick slot (D-pad) or select it from the menu
2. **Use the item**:
   - Press the use button (typically R1/RB in quick slots)
   - Watch the in-game console/screen
3. **Check the console output** — you should see a formatted table like:
   ```
   ============================================================
   SOUL REGISTRY — BOSS TRACKER
   ============================================================
   
   [SLAIN SOULS] (X):
     ✓ Boss Name 1
     ✓ Boss Name 2
     (... all killed bosses ...)
   
   [DEPARTED SOULS] (Y):
     ○ Boss Name 3
     ○ Boss Name 4
     (... all alive bosses ...)
   
   ============================================================
   ```

4. **Verify the list is correct**:
   - Compare against bosses you've actually killed in your playthrough
   - Count should make sense (e.g., "Asylum Demon" should show as killed if you beat him)
   - If correct, boss tracking works ✓

### Reusability Test
1. **Use the item again** from your inventory
2. **Verify the console output updates** with any newly-killed bosses
3. If the list reflects new deaths, reusability works ✓

### Edge Cases
- [ ] **New Game+**: Start NG+ and confirm the item still works and tracks bosses correctly
- [ ] **Different character**: Create new character, confirm mod loads and tracking works
- [ ] **Console visibility**: If console is hidden, output still appears (check with `~` or equivalent to toggle console)

## Troubleshooting

### Mod Not Loading
- **Check game directory**: Verify `mods/DS1Mod.BossTracker.dll` exists
- **Check framework**: Ensure all framework DLLs are up to date in both `<game>/` and `<game>/mods/`
- **Check console**: Look for errors like "[BossTracker] OnLoad failed" or exception messages
- **Rebuild**: Run `dotnet build DS1Mod.Mods.slnx` again and redeploy

### Item Not Appearing
- **Check spawn location**: Go to exact coordinates in Firelink Shrine: X=-57.920, Y=-74.010, Z=46.980
- **Check if picked up before**: Once-only item — if you've already picked it up, it won't respawn until you reload
- **Reload the area**: Try quitting to menu and reloading the save
- **Check EMEVD events**: Verify Firelink Shrine's EMEVD patching completed correctly during game boot

### Item Won't Use
- **Check inventory**: Item must be in inventory to use (not lost/despawned)
- **Check quick slot**: If using D-pad, make sure you've assigned it properly
- **Try menu**: Use it from the menu instead of quick slots
- **Check flags**: If a flag is stuck, the item might think it's already been used

### Boss List Wrong
- **Verify bosses killed**: Go back and confirm you actually killed each boss shown
- **Check save file**: Make sure you're on the correct character
- **Reload game**: Restart DSR to ensure flags are fresh-read from save
- **Check flag corruption**: Rare case — boss flags might be corrupted in save file

## Known Limitations

- **Console-based output**: The mod currently displays boss data via in-game console. A future enhancement could add a native game UI popup (requires additional framework support for dynamic message display).
- **No ImGui overlay**: As designed, no floating window; only console output
- **Once-only item**: You can use it infinite times, but you only get it once per playthrough (by design — it's a unique item like Estus Flask)

## Build System

The mod is integrated into `bundled-mods/DS1Mod.Mods.slnx`. To rebuild:

```sh
cd Z:\Bonejam\VideoGameShop\dsr-mega\DS1Mod\mods
dotnet build DS1Mod.Mods.slnx -c Release
```

This creates:
- `DS1Mod.BossTracker.dll` in `bin/Release/net8.0-windows/`
- Also rebuilds any framework dependencies

## Framework Changes

This mod required a small framework enhancement:
- Made `BossData` public (was `internal`) in `DS1Mod.Core/Data/BossData.cs`
- Added `MapIds.Firelink` constant for Firelink Shrine map ID

These are backward-compatible changes that don't affect other mods.
