# Soul Registry — In-Game Test Checklist

## Deployment Verification
- [ ] **DLLs Deployed**: Verify these files exist in your game directory:
  - `Z:\SteamLibrary\steamapps\common\DARK SOULS REMASTERED\mods\DS1Mod.BossTracker.dll`
  - `Z:\SteamLibrary\steamapps\common\DARK SOULS REMASTERED\mods\DS1Mod.Core.dll`
  - `Z:\SteamLibrary\steamapps\common\DARK SOULS REMASTERED\mods\DS1Mod.SDK.dll`
  - `Z:\SteamLibrary\steamapps\common\DARK SOULS REMASTERED\DS1Mod.Core.dll` (root)
  - `Z:\SteamLibrary\steamapps\common\DARK SOULS REMASTERED\DS1Mod.SDK.dll` (root)

---

## Test 1: Load Test (Mod Initializes)

**Objective:** Verify the mod loads at game startup

**Steps:**
1. Start Dark Souls Remastered
2. Wait for game to reach main menu
3. Open the in-game console (press `~` or check your console window)

**Expected Result:**
You should see a message like:
```
[BossTracker] BUILD soul-registry-v1.0 — Soul Registry mod loaded. Item ID: X, Trigger Flag: Y
```

**Pass / Fail:** ___________

**Notes:** If you don't see this message, the mod didn't load. Check that all DLLs are in the game directory and the filenames are correct.

---

## Test 2: Item Pickup Test

**Objective:** Verify Soul Registry item is placed in the world

**Steps:**
1. Load into any save file (earlier in the game is fine)
2. Travel to **Firelink Shrine**
3. Look for an item on the ground **under the bonfire near the elevator to New Londo Ruins**
   - Exact coordinates: X = -57.920, Y = -74.010, Z = 46.980
   - Look on the ground just below the bonfire

**Expected Result:**
You should see an item called **"Soul Registry"** on the ground.
- Description: "A tome recording the souls of the fallen"
- Item type: Goods (consumable)

**Pass / Fail:** ___________

**What to do next:** Pick up the item

---

## Test 3: Inventory Verification

**Objective:** Verify item is in your inventory

**Steps:**
1. After picking up the Soul Registry, open your inventory
2. Look in the Goods/Consumables section
3. Verify you see "Soul Registry"

**Expected Result:**
- Item name: "Soul Registry"
- Description: "A tome recording the souls of the fallen"
- Long description: "An ornate tome bound in leather and brass. Its pages are inscribed with the names of all the great souls of legend. Place your hand upon its cover to divine which souls have been claimed."
- Stack size: 1 (unique item)

**Pass / Fail:** ___________

---

## Test 4: Native Game UI Popup Test (CRITICAL)

**Objective:** Verify the mod shows native Dark Souls game UI popups

**Steps:**
1. **From inventory**: Select Soul Registry and press Use (Square/X button on controller, or the use key)
   - OR **From D-Pad**: Assign Soul Registry to a quick slot and press it

2. **Expected behavior:**
   - A popup dialog appears IN THE GAME (native Dark Souls message dialog)
   - NOT a console message, but an actual in-game popup like boss defeat messages
   - The popup shows a formatted boss status list

3. **Read the popup message** - it should contain:
   ```
   = SOUL REGISTRY =
   
   Slain Souls: [number]
     [boss names up to 8]
     ... and X more (if more than 8)
   
   Remaining: [number]
     [boss names up to 8]
     ... and X more (if more than 8)
   ```

4. **Close the popup** by pressing a button (OK button should appear on the dialog)

**Expected Result:**
- A native Dark Souls game UI popup appears (same style as item acquisition messages or boss defeat screens)
- The popup shows the boss tracking information
- The list accurately reflects which bosses you've actually killed
- The popup closes cleanly when you press OK

**Pass / Fail:** ___________

**CRITICAL:** This test validates that the native game UI message system is working. If you see a popup that looks like a dark souls in-game message, this is correct.

---

## Test 5: Reusability Test

**Objective:** Verify you can use the item multiple times

**Steps:**
1. Kill another boss in the game (or use a save where you've defeated more bosses)
2. Use the Soul Registry again
3. Check the popup message

**Expected Result:**
- The popup appears again (same native dialog style)
- The "Slain Souls" count has increased
- The newly-defeated boss now appears in the "Slain Souls" list
- Popup closes cleanly

**Pass / Fail:** ___________

---

## Test 6: Accuracy Test

**Objective:** Verify boss tracking is accurate

**Steps:**
1. Use Soul Registry and note which bosses it shows as "Slain"
2. Compare against the actual bosses you've defeated in this save file:
   - Go through areas and mentally check: "Did I beat Asylum Demon? Yes" → should be in slain list
   - "Did I beat Four Kings? No" → should be in remaining list

**Expected Result:**
- All bosses you've defeated are in the "Slain Souls" section
- All bosses you haven't defeated are in the "Remaining" section
- No incorrect listings

**Pass / Fail:** ___________

**Notes:** If the list is wrong, boss flag detection has an issue.

---

## Test 7: Edge Cases

**Objective:** Verify mod works in various scenarios

- [ ] **New Game**: Create new character, pick up Soul Registry, use it (should show 0 slain)
- [ ] **NG+**: Load New Game+ save, use Soul Registry (should correctly track bosses)
- [ ] **After Death**: Die to a boss, use Soul Registry (should still work correctly)
- [ ] **Different Controllers**: Test with keyboard/mouse and controller (if applicable)
- [ ] **Popup Spam**: Use item multiple times in quick succession (should handle gracefully, no crashes)

**Expected Result:** Mod works in all scenarios without crashes or errors

**Pass / Fail:** ___________

---

## Troubleshooting

### Mod Won't Load
- [ ] Check DLL files exist in game directory with correct names
- [ ] Try deleting `*-original.dll` files if they exist
- [ ] Verify you copied ALL framework DLLs (Core.dll, SDK.dll)
- [ ] Check console for error messages

### Item Doesn't Appear
- [ ] Verify you're in Firelink Shrine
- [ ] Check the exact location: under bonfire, near New Londo elevator
- [ ] Try reloading the area (quit to menu and reload)
- [ ] Check if you already picked it up (it's once-only)

### Popup Doesn't Appear
- [ ] Make sure you're actually USING the item (not just hovering over it)
- [ ] The popup uses game's native message dialog - check if dialog system is working
- [ ] Try using the item multiple times (first use might require framework initialization)
- [ ] Check console for `[GameMessages]` error messages

### Wrong Boss List
- [ ] Verify the bosses shown actually match bosses you've killed
- [ ] Check if boss flags are corrupted (rare; try on a different save)
- [ ] Confirm you're on the right character

### Crash or Freezing
- [ ] Immediately report - this is a critical error
- [ ] Remove the mod (delete DLLs) and restart game
- [ ] Check if it's specific to a certain boss or game state

---

## Success Criteria

✅ **All tests pass** if:
1. Mod loads at startup (`[BossTracker] BUILD` message visible)
2. Soul Registry item exists in Firelink Shrine
3. Item can be picked up and used
4. **A native Dark Souls game UI POPUP appears** (not console output)
5. Popup shows accurate boss tracking information
6. Item is reusable and popup shows updated info
7. No crashes or errors occur

---

## Notes for Framework Developers

This mod uses a new framework component `GameMessages` (in `DS1Mod.Core.Memory.GameMessages`):

- **What it does:** Shows arbitrary text in the native Dark Souls game UI popup
- **How it works:** Uses RTTI vftable scanning to locate `EzMenuDialog` game object, then writes text and control flags to trigger display
- **Thread-safe:** Yes, uses locks for multi-threaded access
- **Limitations:** 
  - Limited text length (~512 chars) due to game UI buffer constraints
  - Message displays until player presses OK or timeout (~10 seconds)
  - Dialog object is heap-allocated per session, rescanned if not found

For other mods to use this, they only need:
```csharp
using DS1Mod.Core.Memory;
GameMessages.Show("Your message here");
```

---

## Build & Deployment

If you rebuild the mod:

```bash
cd Z:\Bonejam\VideoGameShop\dsr-mega\DS1Mod\mods
dotnet build DS1Mod.Mods.slnx -c Release

# Deploy ALL DLLs (framework changed)
cp DS1Mod.BossTracker\bin\Release\net8.0-windows\DS1Mod.BossTracker.dll "<game>\mods\"
cp ..\framework\DS1Mod.Core\bin\Release\net8.0\DS1Mod.Core.dll "<game>\mods\"
cp ..\framework\DS1Mod.Core\bin\Release\net8.0\DS1Mod.Core.dll "<game>\"
cp ..\framework\DS1Mod.SDK\bin\Release\net8.0\DS1Mod.SDK.dll "<game>\mods\"
cp ..\framework\DS1Mod.SDK\bin\Release\net8.0\DS1Mod.SDK.dll "<game>\"
```

Where `<game>` = your Dark Souls Remastered installation directory
