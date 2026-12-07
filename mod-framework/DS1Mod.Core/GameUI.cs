using DS1Mod.Core.Memory;

namespace DS1Mod.Core;

/// <summary>
/// Opens the game's NATIVE menu windows by writing MenuMan request slots —
/// the same table the engine's own per-frame pump reads and converts into
/// internal menu messages, and that the menu ESDs (f16-00.esd etc.) poll via
/// fn1004(windowId). No hooks, no code calls: one int write on a table the
/// game polls every frame.
/// </summary>
/// <summary>
/// Native menu window IDs — the fn1004(windowId) argument each menu ESD polls.
/// Mined from ingame_menuesd_dump.txt / common_menuesd_dump.txt (every
/// `i1004 N CALL1` bytecode site), named after the FrpgMenuDlg* class embedded
/// in the owning ESD. Briefing=56 matches the confirmed live value.
/// </summary>
public enum MenuWindow
{
    HudGauge        = 0,   // f20/f21 — HUD + floating PC gauge
    InventoryUse    = 2,   // i01 — item use inventory
    Equipment       = 3,   // i02 — equip screen
    PauseStartTab   = 8,   // r00 — FrpgMenuDlgStartTab (pause tab selector)
    Talk            = 9,   // f04 — NPC dialog
    Shop            = 11,  // s00-00
    LevelUp         = 12,  // s00-01 (confirmed live)
    EquipDataList   = 13,  // s02 — repair/upgrade list
    RevengeRequest  = 16,  // f13 — indictment
    GeneralDialog   = 17,  // r03 — yes/no dialogs (common)
    BloodMsgList    = 18,  // t04
    EnvOption       = 19,  // r01 — options (common)
    IngameStatus    = 21,  // i05 — FrpgMenuDlgIngameStatus (status screen)
    Qwc             = 22,  // i04 — world tendency
    SelectParam     = 23,  // c01
    SpellShopList   = 24,  // s04 — sorcery list
    AttuneMagic     = 25,  // c05 — FrpgMenuDlgMagicEquipOwner
    Repository      = 26,  // c07/c08 — bottomless box
    SubMenu         = 27,  // f07 — SELECT menu
    ProfileList     = 29,  // t01 — character sheet list
    BloodMsgDisplay = 31,  // t05
    SosDisplay      = 32,  // f05
    PlayerAssess    = 33,  // f08
    Fade            = 34,  // fade.esd (common)
    InfoBanner      = 35,  // f10 — multi-line info (common)
    Warp            = 36,  // f09 — FrpgMenuDlgWarp (bonfire warp list)
    Kick            = 40,  // f11
    MovieDisplay    = 41,  // r06
    SystemMenu      = 42,  // i06 (common)
    GameInfoShop    = 43,  // s03
    RemoveAttune    = 45,  // c06 — spell list
    MiracleList     = 46,  // s05
    Ranking         = 47,  // f12
    SaveIcon        = 48,  // r08 (common)
    BloodMsgAssess  = 51,  // f14
    Gestures        = 52,  // f15 — FrpgMenuDlgGestureExe
    TextEffect      = 53,  // f23 — "YOU DIED" plates
    Recall          = 54,  // f22 (common)
    Caption         = 55,  // f24 (common)
    Briefing        = 56,  // f16 — FrpgMenuDlgBriefing (confirmed live)
    DispOption      = 57,  // t07 (common)
    CommonTab       = 58,  // r10
    CommonBackPlate = 62,  // r11
    ItemGetPlate    = 63,  // f25
}

/// <summary>
/// Read-only snapshot of MM2 menu state (offsets from live differential
/// capture; treat as state mirrors until writes are proven).
/// </summary>
public readonly record struct MenuState(
    int PauseState,        // +0x050: 0=closed, 2=in-submenu, 8=tab-selector
    int PauseTab,          // +0x15C: 0=Inv, 1=Equip, 2=Stats, 3=Options
    int ActiveWindowId,    // +0x168: 11001=Inventory, -2=Equipment, -1=idle
    int InventoryState,    // +0x038: 2=open
    int EquipmentState,    // +0x03C: 11=open
    int StatsState,        // +0x084: 2=open
    int OptionsState)      // +0x0D8: 2=open
{
    public bool IsMenuOpen      => PauseState != 0;
    public bool IsInventoryOpen => InventoryState == 2;
    public bool IsEquipmentOpen => EquipmentState == 11;
    public bool IsStatsOpen     => StatsState == 2;
    public bool IsOptionsOpen   => OptionsState == 2;
}

public static class GameUI
{
    /// <summary>MM1 request-table offset (+0x5C), for diagnostics outside Core.</summary>
    public static int MenuRequestTableOffset => Offsets.Menu_RequestTableOff;

    public static string WindowName(int id) =>
        Enum.IsDefined(typeof(MenuWindow), id) ? ((MenuWindow)id).ToString() : $"Unknown{id}";

    // ── Confirmed native menu openers ─────────────────────────────────────────
    // MM2's low region is the engine's per-menu phase-trigger array: each
    // 4-byte slot belongs to one menu window. Writing 1 starts the open
    // sequence; the engine advances the slot itself (2/3 while open, 0 on
    // close). Confirmed live 2026-06-13 — same mechanism as OpenBriefing's
    // +0x0AC trigger. NOTE: MM1 is NOT an opener (it's a phase table the
    // already-open menu's ESD polls; writing it can crash).

    /// <summary>Write 1 to an MM2 phase slot, starting that menu's open sequence.</summary>
    public static bool OpenMenuPhase(int mm2Offset)
    {
        nint mm2 = MenuMan2Instance;
        if (mm2 == 0) return false;
        GameMemory.Write(mm2 + mm2Offset, 1);
        return true;
    }

    // All confirmed live (2026-06-13 full sweep of MM2+0x030..0x144):
    public static bool OpenInventory()          => OpenMenuPhase(0x038);
    public static bool OpenStats()              => OpenMenuPhase(0x084);
    public static bool OpenLevelUp()            => OpenMenuPhase(0x088);
    public static bool OpenAttuneMagic()        => OpenMenuPhase(0x094);
    public static bool OpenSummonPhantom()      => OpenMenuPhase(0x0B0);
    public static bool OpenBonfireWarp()        => OpenMenuPhase(0x0C0);
    public static bool OpenSystemSettings()     => OpenMenuPhase(0x0D8);
    public static bool OpenBookOfTheGuilty()    => OpenMenuPhase(0x0EC);
    public static bool OpenRateMessage()        => OpenMenuPhase(0x0FC);
    public static bool OpenGestures()           => OpenMenuPhase(0x100);
    public static bool OpenBrightnessSettings() => OpenMenuPhase(0x11C);
    /// <summary>Shop UI; shows "no items to purchase" without a shop lineup bound.</summary>
    public static bool OpenShop()               => OpenMenuPhase(0x05C);
    /// <summary>Repair-items menu.</summary>
    public static bool OpenRepair()             => OpenMenuPhase(0x060);
    /// <summary>Orange-soapstone style message composer.</summary>
    public static bool OpenWriteMessage()       => OpenMenuPhase(0x078);
    /// <summary>"VICTORY ACHIEVED" banner text effect.</summary>
    public static bool ShowVictoryAchieved()    => OpenMenuPhase(0x104);
    /// <summary>Generic yes/no dialog shell (msg must be staged separately).</summary>
    public static bool OpenYesNoDialog()        => OpenMenuPhase(0x118);
    /// <summary>Unidentified countdown dialog (window 17802, msg 7530).</summary>
    public static bool OpenCountdownDialog()    => OpenMenuPhase(0x0B4);
    /// <summary>Unidentified table view at +0x054.</summary>
    public static bool OpenTableView()          => OpenMenuPhase(0x054);

    /// <summary>
    /// Close/back trigger: writing 1 to +0x0D0 tears down the active menu
    /// (zeroes its phase slots, ActiveWindowId returns to idle). Confirmed by
    /// closing a stuck BonfireWarp menu during the sweep.
    /// </summary>
    public static bool CloseMenu() => OpenMenuPhase(0x0D0);

    /// <summary>Screen fade-to-black; slot stays 1 (likely parameterized). Untamed.</summary>
    public static bool TriggerScreenFade() => OpenMenuPhase(0x124);

    /// <summary>Snapshot the mapped MM2 menu-state fields. Default if unresolved.</summary>
    public static MenuState ReadMenuState()
    {
        nint mm2 = MenuMan2Instance;
        if (mm2 == 0) return default;
        return new MenuState(
            GameMemory.Read<int>(mm2 + 0x050),
            GameMemory.Read<int>(mm2 + 0x15C),
            GameMemory.Read<int>(mm2 + 0x168),
            GameMemory.Read<int>(mm2 + 0x038),
            GameMemory.Read<int>(mm2 + 0x03C),
            GameMemory.Read<int>(mm2 + 0x084),
            GameMemory.Read<int>(mm2 + 0x0D8));
    }

    /// <summary>
    /// Write a raw request slot (windowId = the fn1004 argument used by the
    /// menu ESDs). Returns false while MenuMan isn't resolved/loaded yet.
    /// </summary>
    public static bool RequestMenuWindow(int windowId, int value)
    {
        nint menuMan = GamePointers.MenuMan;
        if (menuMan == 0) return false;
        GameMemory.Write(menuMan + Offsets.Menu_RequestTableOff + 4 * windowId, value);
        return true;
    }

    /// <summary>
    /// Open the multi-line Briefing window (FrpgMenuDlgBriefing — the
    /// scrollable tutorial popup) showing the given Blood_writing FMG entry.
    /// Replicates the exact field writes captured from the engine when the
    /// player reads a world message: encoded id (0x20000 | msgId) at +0x84C,
    /// 2 at +0x850, then the show request 1 at +0x85C.
    /// </summary>
    public static bool OpenBriefing(int bloodWritingMsgId)
    {
        // Request block at +0x860..+0x870; the engine's per-frame promote
        // function (movups [mm2+0x84C],[mm2+0x860]; mov [mm2+0x85C],[mm2+0x870])
        // copies it into the active block and opens the window when the flag
        // at +0x870 is set. Writing the active block directly does nothing —
        // it's the output side, not the input.
        nint mm2 = MenuMan2Instance;
        if (mm2 == 0) return false;
        int encoded = 0x20000 | (bloodWritingMsgId & 0xFFFF);
        GameMemory.Write(mm2 + 0x860, encoded);
        GameMemory.Write(mm2 + 0x864, 2);
        GameMemory.Write(mm2 + 0x868, 0);
        GameMemory.Write(mm2 + 0x86C, 0);
        GameMemory.Write(mm2 + 0x870, (byte)1);
        // The open trigger: the Briefing phase slot steps 0→1→2 on open,
        // 3 on close (matches f16-00.esd's fn1004 phase conditions). Setting
        // it to 1 starts the open sequence; the engine advances the rest.
        GameMemory.Write(mm2 + 0x0AC, 1);
        return true;
    }

    /// <summary>Raw menu request manager instance pointer (diagnostics).</summary>
    public static nint MenuManInstance => GamePointers.MenuMan;

    private static nint _mm2Target;
    /// <summary>DSR-Gadget MenuMan instance (diagnostics).</summary>
    public static nint MenuMan2Instance
    {
        get
        {
            if (_mm2Target == 0)
            {
                nint hit = GameMemory.Scan(Offsets.MenuMan2AOB);
                if (hit == 0) return 0;
                _mm2Target = hit + Offsets.RipInstrLen + GameMemory.Read<int>(hit + Offsets.RipDispAt);
            }
            return GameMemory.Read<nint>(_mm2Target);
        }
    }
}
