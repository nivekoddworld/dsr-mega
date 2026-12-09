using System.Numerics;
using DS1Mod.Core;

namespace DS1Mod.SDK;

/// <summary>
/// Verified engine layout for Dark Souls Remastered 1.3.1 (exe base 0x140000000, ASLR off): static RVAs, structure offsets and the
/// pointer chains built from them. Everything is read through <see cref="Mem"/>, so a stale pointer yields 0 rather than a crash.
/// Offsets are relative to <c>exe + RVA</c> unless stated. See the research notes in <c>bundled-mods/DS1Mod.FirstPerson/docs</c>.
/// </summary>
public static class Engine
{
    /// <summary>Code and data addresses (exe + RVA).</summary>
    public static class Rva
    {
        /// <summary>Per-frame player movement/input update (<c>moveCtrl</c>, <c>dt</c>, <c>playerPad</c>); the game-thread tick hooks its entry.</summary>
        public const long PlayerMoveInputUpdate = 0x396860;
        public const long PlayerFacingFreeWalk = 0x397E00; // body turns toward the stick (third person walk)
        public const long PlayerFacingLockOnAware = 0x3985E0; // body faces the camera / lock-on target
        /// <summary>7-byte <c>cmp byte [rdi+0x21d],0</c> that picks the facing routine (replace with <c>31 C0 90 90 90 90 90</c> to force LockOnAware).</summary>
        public const long FacingRoutineSelector = 0x396EB3;
        public const long CameraUpdateStore = 0x24FDDE; // camera matrix copied into the camera object
        public const long PoseLoopCopy = 0x82FDE4; // bone output array write (head bone capture/hide)
        /// <summary>Reader of the lock-on button (action 0x36). Callers 0x24FCFB, 0x27C6E4, 0x282717 are camera/player code.</summary>
        public const long LockOnButtonReader = 0x1A3B60;
        public static readonly long[] LockOnButtonCallers = { 0x24FCFB, 0x27C6E4, 0x282717 };
        public const long WorldChrManPtr = 0x1C77E50; // qword: WorldChrMan*
        public const long EnemyGaugeTablePtr = 0x1C88D98; // qword: table base; slot records at +0xDE8 + slot*0x24
        public const long InputRootPtr = 0x1C6AEA0; // qword: input manager (action mask chain)
    }

    /// <summary>Structure offsets.</summary>
    public static class Off
    {
        public const int ChrHandle = 0x08; // int: area (bits 14-19) | slot index (bits 0-13)
        public const int ChrData = 0x68; // ChrIns -> chr data (also chr+0x48+0x20)
        public const int ChrDataPosData = 0x28; // chr data -> posData
        public const int PosX = 0x10, PosY = 0x14, PosZ = 0x18; // posData (y is up)
        public const int PosFacing = 0x04; // posData: facing angle (radians)
        public const int ChrData_Team = 0x210; // chr data: team type (player 1, friendly NPC 3, active enemy 0, inactive -1)
        public const int ChrHp = 0x3E8, ChrMaxHp = 0x3EC; // ChrIns: int
        public const int ChrLockOn = 0x1A0; // ChrIns: byte, lock-on active
        public const int CameraMatrix = 0x10; // camera object: 4x4 rows (r0 right, r1 up, r2 look direction, r3 position)
        public const int ActionMaskRootChain0 = 0x10, ActionMaskRootChain1 = 8, ActionMaskRootChain2 = 0x50;
        public const int GaugeRecords = 0xDE8, GaugeRecordSize = 0x24, GaugeSlots = 8;
    }

    /// <summary>The player's ChrIns (resolved by AOB), or 0 when no world is loaded.</summary>
    public static nint PlayerChr => GamePointers.PlayerChr;

    /// <summary>WorldChrMan*, or 0.</summary>
    public static nint WorldChrMan => Mem.SafePtr(Mem.Base + (nint)Rva.WorldChrManPtr);

    /// <summary>Every valid character (players, enemies, NPCs) with a plausible handle, including inactive background ones.</summary>
    public static IEnumerable<nint> Characters()
    {
        nint wcm = WorldChrMan; if (wcm == 0) yield break;
        int areas = Mem.SafeInt(Mem.SafePtr(wcm + 0x10) + 0x18) + 2;
        if (areas < 1 || areas > 40) yield break;
        for (int a = 0; a < areas; a++)
        {
            nint arr = Mem.SafePtr(wcm + 0x440 + a * 8); if (arr == 0) continue;
            int n = Mem.SafeInt(arr); nint el = Mem.SafePtr(arr + 8);
            if (el == 0 || n <= 0 || n > 1024) continue;
            for (int i = 0; i < n; i++)
            {
                nint chr = Mem.SafePtr(el + i * 0x38); if (chr == 0) continue;
                int h = Mem.SafeInt(chr + Off.ChrHandle);
                if (((h >> 14) & 0x3F) == a && (h & 0x3FFF) == i) yield return chr;
            }
        }
    }

    /// <summary>Living characters that are active enemies (team 0).</summary>
    public static IEnumerable<nint> ActiveEnemies()
    {
        nint player = PlayerChr;
        foreach (nint c in Characters())
        {
            if (c == player || Team(c) != 0) continue;
            int hp = Hp(c), max = MaxHp(c);
            if (hp > 0 && max > 0 && hp <= max) yield return c;
        }
    }

    public static int Handle(nint chr) => Mem.SafeInt(chr + Off.ChrHandle, -1);
    public static int Hp(nint chr) => Mem.SafeInt(chr + Off.ChrHp);
    public static int MaxHp(nint chr) => Mem.SafeInt(chr + Off.ChrMaxHp);
    public static nint ChrData(nint chr) => Mem.SafePtr(chr + Off.ChrData);
    public static nint PosData(nint chr) => Mem.SafePtr(ChrData(chr) + Off.ChrDataPosData);
    public static int Team(nint chr) => Mem.SafeInt(ChrData(chr) + Off.ChrData_Team, -1);

    /// <summary>World position of a character (y up), or null when unreadable.</summary>
    public static Vector3? Position(nint chr)
    {
        var b = Mem.SafeBytes(PosData(chr) + Off.PosX, 12);
        return b == null ? null : new Vector3(BitConverter.ToSingle(b, 0), BitConverter.ToSingle(b, 4), BitConverter.ToSingle(b, 8));
    }

    // ── Input: the device-agnostic action mask (keyboard and gamepad after remapping) ──────────────────────

    /// <summary>Pointer to the 4-word action mask, or 0.</summary>
    public static nint ActionMask()
        => Mem.Chain(Mem.Base + (nint)Rva.InputRootPtr, 0, Off.ActionMaskRootChain0, Off.ActionMaskRootChain1, Off.ActionMaskRootChain2);

    /// <summary>Action id n lives in mask word n/32, bit n%32 (for example lock-on = 0x36 = word 1 bit 22; gamepad roll = word 0 bit 26).</summary>
    public static bool ActionPressed(int actionId)
    {
        nint m = ActionMask(); if (m == 0) return false;
        return ((uint)Mem.SafeInt(m + (actionId / 32) * 4) & (1u << (actionId % 32))) != 0;
    }

    /// <summary>Raw action mask word (0-3), or 0.</summary>
    public static uint ActionWord(int word) { nint m = ActionMask(); return m == 0 ? 0 : (uint)Mem.SafeInt(m + word * 4); }

    // ── Native enemy HP bar ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>Address of gauge slot <paramref name="slot"/>'s record (0-7), or 0. Record: [0] enemy handle (-1 = free), [6],[7] display timers.</summary>
    public static nint GaugeRecord(int slot)
    {
        if ((uint)slot >= Off.GaugeSlots) return 0;
        nint table = Mem.SafePtr(Mem.Base + (nint)Rva.EnemyGaugeTablePtr);
        return table == 0 ? 0 : table + Off.GaugeRecords + slot * Off.GaugeRecordSize;
    }
}
