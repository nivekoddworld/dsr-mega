namespace DS1Mod.Core;

/// <summary>
/// DSR memory layout. Pointer bases are found at runtime by AOB scan (see
/// <see cref="GamePointers"/>) rather than hardcoded RVAs, so they survive the
/// image layout/version drift that broke the old static offsets.
///
/// Patterns and chain offsets are from JKAnderson/DSR-Gadget (DSROffsets.cs).
/// Each AOB matches a `mov reg, [rip+disp32]`: 3-byte opcode, 4-byte
/// displacement at +3, instruction length 7 → the referenced static address is
/// `hit + 7 + int32@(hit+3)`, and that address holds the manager pointer.
/// </summary>
internal static class Offsets
{
    // ── AOB patterns ('?' = wildcard byte) ────────────────────────────────
    public const string WorldChrBaseAOB =
        "48 8B 05 ? ? ? ? 48 8B 48 68 48 85 C9 0F 84 ? ? ? ? 48 39 5E 10 0F 84 ? ? ? ? 48";
    public const string ChrClassBaseAOB =
        "48 8B 05 ? ? ? ? 48 85 C0 ? ? F3 0F 58 80 AC 00 00 00";
    public const string EventFlagsAOB =
        "48 8B 0D ? ? ? ? 99 33 C2 45 33 C0 2B C2 8D 50 F6";

    // Menu request manager. NOT DSR-Gadget's MenuMan (different global) —
    // this anchors on the per-frame pump instruction that reads the Briefing
    // request slot itself: `mov rax,[rip+disp]; mov ecx,[rax+0x13C]; call`.
    // The pump converts these slots into engine menu messages every frame —
    // the same path the game uses for Status/BonfireWarp/the Briefing window.
    public const string MenuManAOB =
        "48 8B 05 ? ? ? ? 8B 88 3C 01 00 00 E8";

    // DSR-Gadget's MenuMan (different struct; setter writes +0x828/+0x834 —
    // candidate request-parameter channel). Diagnostics only for now.
    public const string MenuMan2AOB =
        "48 8B 05 ? ? ? ? 89 88 28 08 00 00 85 C9 ? ? C7 80 34 08 00 00 FF FF FF FF C3";

    public const int RipDispAt   = 3;   // displacement starts here
    public const int RipInstrLen = 7;   // length of the mov instruction

    // ── MenuMan request slots ─────────────────────────────────────────────
    // int32 slots at MenuMan + 0x5C + 4*windowId; the menu ESDs poll them via
    // fn1004(windowId). Verified against the community CE table: Status=10
    // (+0x84), LevelUp=12 (+0x8C), BonfireWarp=25 (+0xC0), Gestures=41
    // (+0x100), and the f16-00.esd Briefing window polls id 56 (+0x13C).
    public const int Menu_RequestTableOff = 0x5C;
    public const int MenuWindow_Briefing  = 56;

    // ── WorldChrMan → player character (ChrData1) ─────────────────────────
    // WorldChrMan = *(worldChrTarget); player = *(WorldChrMan + 0x68)
    public const int WCM_PlayerChrOff   = 0x68;
    public const int Chr_HpOff          = 0x3D8;   // int32
    public const int Chr_MaxHpOff       = 0x3DC;   // int32
    public const int Chr_StaminaOff     = 0x3E8;   // float
    public const int Chr_MaxStaminaOff  = 0x3EC;   // float
    public const int Chr_MapDataOff     = 0x48;    // ChrData1 → ChrMapData

    // Player current animation id (offset found via in-game scan). Fog-gate
    // traversal plays animations 7410-7414 ("Walking through fog gate").
    public const int Chr_AnimIdOff      = 0x16C;
    public const int FogAnimLo          = 7410;
    public const int FogAnimHi          = 7414;

    // ── ChrMapData → ChrPosData → world position ──────────────────────────
    public const int ChrMap_PosDataOff  = 0x28;
    public const int Pos_XOff           = 0x10;    // float
    public const int Pos_YOff           = 0x14;    // float
    public const int Pos_ZOff           = 0x18;    // float

    // ── GameDataMan → PlayerGameData (ChrData2) ───────────────────────────
    // GameDataMan = *(chrClassTarget); PlayerGameData = *(GameDataMan + 0x10)
    public const int GDM_PlayerDataOff  = 0x10;
    public const int PGD_SoulLevelOff   = 0x90;    // int32
    public const int PGD_SoulsOff       = 0x94;    // int32
}
