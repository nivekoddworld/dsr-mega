using System.Runtime.InteropServices;
using DS1Mod.Core;
using DS1Mod.Core.ImGui;
using DS1Mod.Core.Native;
using DS1Mod.SDK;
using Iced.Intel;
using static Iced.Intel.AssemblerRegisters;

namespace DS1Mod.FirstPerson;

/// <summary>
/// First-person camera and movement for DSR 1.3.1, built on the shared toolkit (HookRegistry, BytePatches, TickDispatcher, Engine).
/// Notes: docs/README.md, docs/camera-findings.md, docs/strafe-esd-findings.md. The settings window is hidden until F9 is pressed.
///  1. Camera hook, exe+0x24FDDE (After): once the camera matrix is copied into the camera object, the position is replaced with the
///     head bone's character-space position (+ posData position, scaled head motion, eye offset, forward offset).
///  2. Pose-loop hook, exe+0x82FDE4 (Before): for the player's pose object only, captures bone 41 (head) translation and zeroes its scale.
///  3. Auto-rotate patches: NOPs the four camera yaw/pitch auto-turn stores.
///  4. Strafe patch, exe+0x396EB3: forces PlayerFacing_LockOnAware so the body faces the camera. Undone for a moment after a roll press.
///  5. Lock-on is disabled by patching the three camera/player callers of the lock-on button reader (only while not locked on).
///  6. A native enemy HP bar is shown for the enemy in the crosshair.
/// </summary>
public sealed class FirstPersonMod : ModBase, IGuiMod
{
    public override string Name    => "First Person";
    public override string Version => "0.26.0";
    public override string Author  => "DS1MegaRando";

    #region Code sites and data block layout

    private const long CamRva = 0x24FDDE, PoseRva = 0x82FDE4, StrafeRva = 0x396EB3;
    private static readonly byte[] CamPrologue = { 0x0F, 0x28, 0x48, 0x30, 0x66, 0x0F, 0x7F, 0x4F, 0x40, 0x48, 0x8B, 0x4E, 0x58, 0x8B, 0x99, 0x28, 0x03, 0x00, 0x00 };
    private static readonly byte[] PosePrologue = { 0x49, 0xFF, 0xC1, 0x49, 0x83, 0xC2, 0x30, 0x4C, 0x3B, 0xCB, 0x0F, 0x8C, 0x8C, 0xFE, 0xFF, 0xFF };

    // camera yaw/pitch auto-turn stores (sites from the community "Camera Fix" table)
    private static readonly (long Rva, byte[] Orig)[] AutoRotate =
    {
        (0x237F98, new byte[]{0xF3,0x0F,0x11,0x86,0x40,0x01,0x00,0x00}),
        (0x2383C9, new byte[]{0xF3,0x0F,0x11,0x86,0x40,0x01,0x00,0x00}),
        (0x237FB4, new byte[]{0xF3,0x0F,0x11,0x86,0x44,0x01,0x00,0x00}),
        (0x2383E5, new byte[]{0xF3,0x0F,0x11,0x86,0x44,0x01,0x00,0x00}),
    };
    private static readonly byte[] Nop8 = { 0x90, 0x90, 0x90, 0x90, 0x90, 0x90, 0x90, 0x90 };

    // `cmp byte [rdi+0x21d],0` picks the facing routine; `xor eax,eax` forces the lock-on-aware one. 0x396EED is left alone.
    private static readonly byte[] CmpOrig = { 0x80, 0xBF, 0x1D, 0x02, 0x00, 0x00, 0x00 };
    private static readonly byte[] XorNop = { 0x31, 0xC0, 0x90, 0x90, 0x90, 0x90, 0x90 };

    // lock-on button reader callers replaced by `xor eax,eax`; the two menu callers stay
    private static readonly long[] LockCalls = Engine.Rva.LockOnButtonCallers;
    private static readonly byte[] LockPatched = { 0x31, 0xC0, 0x90, 0x90, 0x90 };
    private static byte[] LockOrig(long rva) { int rel = (int)(Engine.Rva.LockOnButtonReader - (rva + 5)); return new byte[] { 0xE8, (byte)rel, (byte)(rel >> 8), (byte)(rel >> 16), (byte)(rel >> 24) }; }

    /// <summary>Offsets inside the data block shared between this class and the generated code.</summary>
    private static class Slot
    {
        public const int Enabled = 0x00; // byte: camera hook active
        public const int Forward = 0x50; // float: forward offset
        public const int CameraObj = 0x60; // qword: camera object (captured by the camera hook)
        public const int HideHead = 0x68; // byte
        public const int PoseObj = 0x78; // qword: the player's pose object
        public const int HeadLocal = 0xA0; // 3 floats: head bone position, character space
        public const int PosData = 0xB0; // qword
        public const int EyeOffset = 0xB8; // float
        public const int MinLook = 0xC0; // float: minimum horizontal look length
        public const int RefHeight = 0xC4; // float: standing head height (local)
        public const int HeadScaleH = 0xC8; // float: sideways/forward head motion followed
        public const int HeadScaleV = 0xCC; // float: vertical head motion followed
        public const int PitchBoost = 0xD8; // float: extra forward offset when looking down
        public const int Size = 0x100;
    }

    #endregion

    #region State

    private nint _data;
    private int _hooks;
    private volatile bool _ok;
    private bool _show, _f9Down;
    private bool _enabled = true, _hideHead = true, _strafe = true, _strafeApplied;
    private bool _noLock = true, _lockApplied, _enemyBar = true;
    private float _headHoriz = 0.35f, _headVert = 0.35f, _headHeight = 0.15f, _forward = 0.15f, _pitchBoost = 0.35f;
    private float _barRange = 18f, _barCone = 9f;
    private int _rollWindowMs = 250;
    private long _rollUntil;

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk); // read-only key state query (no input is sent)
    private static bool KeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    #endregion

    #region Lifecycle

    public override void OnLoad(IModContext ctx)
    {
        try
        {
            _data = AllocCave(Slot.Size);
            InstallCameraHook();
            InstallPoseHook();
            foreach (var (rva, orig) in AutoRotate)
                if (!PatchBytes(rva, Nop8, orig)) Error($"auto-rotate site 0x{rva:X} has unexpected bytes, skipped");
            ApplyStrafe(_strafe);
            ApplyLockOn(_noLock);
        }
        catch (Exception ex) { Error("install failed: " + ex); }
    }

    public override void OnUnload()
    {
        try { if (_data != 0) { Mem.Write(_data + Slot.Enabled, (byte)0); Mem.Write(_data + Slot.HideHead, (byte)0); } } catch { } // stubs become no-ops first
        ReleaseNative(); // hooks and byte patches restored
        if (_hooks > 0) Thread.Sleep(100); // let threads inside a stub leave
        _show = false;
    }

    private static void Error(string message) => Console.Error.WriteLine("[FirstPerson] " + message);

    #endregion

    #region Hooks

    private static bool SiteMatches(long rva, byte[] expected)
    {
        var cur = Mem.SafeBytes(Mem.Base + (nint)rva, expected.Length);
        if (cur != null && cur.AsSpan().SequenceEqual(expected)) return true;
        Error($"site exe+0x{rva:X} differs (game version?): {(cur == null ? "unreadable" : Convert.ToHexString(cur))}");
        return false;
    }

    private void InstallCameraHook()
    {
        if (!SiteMatches(CamRva, CamPrologue)) return;
        ulong data = (ulong)_data;
        InstallHook(CamRva, a => CodeGen.Preserving(a, done =>
        {
            a.mov(r10, data);
            a.mov(__qword_ptr[r10 + Slot.CameraObj], rdi); // remember the camera object (rdi) for the HP bar scan
            a.cmp(__byte_ptr[r10 + Slot.Enabled], 0); a.je(done);
            a.mov(rax, __qword_ptr[r10 + Slot.PosData]);
            a.test(rax, rax); a.jz(done);
            CodeGen.XmmSaved(a, 7, skip =>
            {
                EmitHorizontalLook(a, skip);
                EmitRotatedHeadOffset(a);
                EmitWorldPosition(a);
                EmitForwardOffset(a);
                a.movss(__dword_ptr[rdi + 0x40], xmm0); // write the new eye position into the camera matrix
                a.movss(__dword_ptr[rdi + 0x44], xmm2);
                a.movss(__dword_ptr[rdi + 0x48], xmm1);
            });
        }, rax, r10), HookPoint.After);
        _hooks++;
    }

    // rdi = camera object, r10 = data block, rax = posData. Leaves xmm0 = look x, xmm1 = look z, xmm2 = horizontal look length.
    private static void EmitHorizontalLook(Assembler a, Label skip)
    {
        a.movss(xmm0, __dword_ptr[rdi + 0x30]);
        a.movss(xmm1, __dword_ptr[rdi + 0x38]);
        a.movaps(xmm2, xmm0); a.mulss(xmm2, xmm0);
        a.movaps(xmm5, xmm1); a.mulss(xmm5, xmm1);
        a.addss(xmm2, xmm5); a.sqrtss(xmm2, xmm2);
        a.comiss(xmm2, __dword_ptr[r10 + Slot.MinLook]);
        a.jb(skip); // looking straight up/down: yaw undefined, keep the game's position
    }

    // Rotates the scaled head-bone offset (local x, z) by the camera yaw. Leaves xmm5 = world x offset, xmm6 = world z offset.
    private static void EmitRotatedHeadOffset(Assembler a)
    {
        a.movss(xmm3, __dword_ptr[r10 + Slot.HeadLocal]);     a.mulss(xmm3, __dword_ptr[r10 + Slot.HeadScaleH]);
        a.movss(xmm4, __dword_ptr[r10 + Slot.HeadLocal + 8]); a.mulss(xmm4, __dword_ptr[r10 + Slot.HeadScaleH]);
        a.movaps(xmm5, xmm3); a.mulss(xmm5, xmm1);
        a.movaps(xmm6, xmm4); a.mulss(xmm6, xmm0);
        a.addss(xmm5, xmm6); a.divss(xmm5, xmm2);
        a.movaps(xmm6, xmm4); a.mulss(xmm6, xmm1);
        a.mulss(xmm3, xmm0);
        a.subss(xmm6, xmm3); a.divss(xmm6, xmm2);
    }

    // Adds the player position and eye height. Leaves xmm0 = x, xmm1 = z, xmm2 = y.
    private static void EmitWorldPosition(Assembler a)
    {
        a.movss(xmm0, __dword_ptr[rax + 0x10]); a.addss(xmm0, xmm5);
        a.movss(xmm1, __dword_ptr[rax + 0x18]); a.addss(xmm1, xmm6);
        a.movss(xmm2, __dword_ptr[rax + 0x14]);
        a.movss(xmm5, __dword_ptr[r10 + Slot.HeadLocal + 4]); // vertical head motion, scaled around the standing height
        a.subss(xmm5, __dword_ptr[r10 + Slot.RefHeight]);
        a.mulss(xmm5, __dword_ptr[r10 + Slot.HeadScaleV]);
        a.addss(xmm5, __dword_ptr[r10 + Slot.RefHeight]);
        a.addss(xmm2, xmm5);
        a.addss(xmm2, __dword_ptr[r10 + Slot.EyeOffset]);
    }

    // Pushes x/z forward along the HORIZONTAL look direction (pitch does not push the camera into the chest),
    // boosted by PitchBoost * max(0, -lookY) so it sits further out the more you look down.
    private static void EmitForwardOffset(Assembler a)
    {
        a.movss(xmm3, __dword_ptr[r10 + Slot.Forward]);
        a.xorps(xmm5, xmm5); a.subss(xmm5, __dword_ptr[rdi + 0x34]);
        a.xorps(xmm6, xmm6); a.maxss(xmm5, xmm6);
        a.mulss(xmm5, __dword_ptr[r10 + Slot.PitchBoost]);
        a.addss(xmm3, xmm5);
        a.movss(xmm6, __dword_ptr[rdi + 0x30]); a.mulss(xmm6, __dword_ptr[rdi + 0x30]);
        a.movss(xmm4, __dword_ptr[rdi + 0x38]); a.mulss(xmm4, __dword_ptr[rdi + 0x38]);
        a.addss(xmm6, xmm4); a.sqrtss(xmm6, xmm6);
        a.divss(xmm3, xmm6);
        a.movss(xmm4, __dword_ptr[rdi + 0x30]); a.mulss(xmm4, xmm3); a.addss(xmm0, xmm4);
        a.movss(xmm4, __dword_ptr[rdi + 0x38]); a.mulss(xmm4, xmm3); a.addss(xmm1, xmm4);
    }

    // Hide head: tail of the local->model pose loop. r9 = bone index, rbx = bone count (61 = c0000 skeleton, Head = bone 41),
    // output array = [rcx+0x18] + r10, 48-byte hkQsTransform entries (scale at +0x20). Runs BEFORE the displaced inc r9 / add r10 / cmp / jl.
    private void InstallPoseHook()
    {
        if (!SiteMatches(PoseRva, PosePrologue)) return;
        ulong data = (ulong)_data;
        InstallHook(PoseRva, a => CodeGen.Preserving(a, skip =>
        {
            a.cmp(r9, 0x29); a.jne(skip);
            a.cmp(rbx, 0x3D); a.jne(skip);
            a.mov(rax, data);
            a.cmp(rcx, __qword_ptr[rax + Slot.PoseObj]); a.jne(skip); // only the player's pose object
            a.mov(rdx, __qword_ptr[rcx + 0x18]);
            for (int i = 0; i < 3; i++) // capture the head bone translation
            {
                a.mov(r11d, __dword_ptr[r10 + rdx + i * 4]);
                a.mov(__dword_ptr[rax + Slot.HeadLocal + i * 4], r11d);
            }
            a.cmp(__byte_ptr[rax + Slot.HideHead], 0); a.je(skip);
            for (int i = 0; i < 3; i++) a.mov(__dword_ptr[r10 + rdx + 0x20 + i * 4], 0); // zero its scale
        }, rax, rdx, r11));
        _hooks++;
    }

    #endregion

    #region Byte patches

    private void ApplyStrafe(bool on)
    {
        if (on) { if (!PatchBytes(StrafeRva, XorNop, CmpOrig)) { Error("strafe site has unexpected bytes, skipped"); _strafe = false; return; } }
        else UnpatchBytes(StrafeRva);
        _strafeApplied = on;
    }

    private void ApplyLockOn(bool on)
    {
        foreach (long rva in LockCalls)
        {
            if (on) { if (!PatchBytes(rva, LockPatched, LockOrig(rva))) Error($"lock-on site 0x{rva:X} has unexpected bytes, skipped"); }
            else UnpatchBytes(rva);
        }
        _lockApplied = on;
    }

    #endregion

    #region Game thread (top of PlayerMoveInputUpdate: patch toggles never race the code they patch)

    public override void OnGameTick()
    {
        if (_data == 0) return;
        long now = Environment.TickCount64;
        nint chr = Engine.PlayerChr;

        // roll pressed: keyboard Space, or the gamepad roll action bit. A roll needs the free-walk routine for a moment.
        bool padRoll = (Engine.ActionWord(0) & 0x04000000u) != 0;
        if (KeyDown(0x20) || padRoll) _rollUntil = now + _rollWindowMs;
        bool wantStrafe = _strafe && now > _rollUntil;
        if (wantStrafe != _strafeApplied) ApplyStrafe(wantStrafe);

        // block the lock-on press only while not locked on, so a lock that is already active can still be released
        bool locked = chr != 0 && Mem.SafeByte(chr + Engine.Off.ChrLockOn) != 0;
        bool wantNoLock = _noLock && !locked;
        if (wantNoLock != _lockApplied) ApplyLockOn(wantNoLock);

        UpdateEnemyBar(chr, now);
    }

    #endregion

    #region Enemy HP bar

    // The game has 8 gauge slots (Engine.GaugeRecord): claim a free one, write the enemy handle and keep the display timers at 0
    // while the enemy is in the crosshair cone. The engine closes the bar itself otherwise.
    private int _barSlot = -1, _barHandle, _barTarget = -1; private long _nextBarScan, _lastBarSeen;

    private void UpdateEnemyBar(nint chr, long now)
    {
        if (Engine.GaugeRecord(0) == 0) return;
        if (!_enemyBar || !_ok || chr == 0) _barTarget = -1;
        else if (now >= _nextBarScan) { _nextBarScan = now + 66; _barTarget = FindLookedAtEnemy(); }
        if (_barTarget != -1)
        {
            if (_barSlot < 0 || Mem.SafeInt(Engine.GaugeRecord(_barSlot), -2) != _barHandle)
            {
                _barSlot = -1;
                for (int s = Engine.Off.GaugeSlots - 1; s >= 0; s--) if (Mem.SafeInt(Engine.GaugeRecord(s)) == -1) { _barSlot = s; break; }
            }
            if (_barSlot < 0) return;
            nint r = Engine.GaugeRecord(_barSlot); _barHandle = _barTarget;
            Mem.Write(r, _barHandle);
            Mem.Write(r + 0x18, 0f); Mem.Write(r + 0x1C, 0f);
            _lastBarSeen = now;
        }
        else if (_barSlot >= 0 && now - _lastBarSeen > 3000) _barSlot = -1;
    }

    private int FindLookedAtEnemy()
    {
        nint cam = Mem.Read<nint>(_data + Slot.CameraObj); if (cam == 0) return -1;
        var cb = Mem.SafeBytes(cam + 0x30, 0x20); if (cb == null) return -1; // r2 (look dir) at +0x30, r3 (eye) at +0x40
        float dx = BitConverter.ToSingle(cb, 0), dy = BitConverter.ToSingle(cb, 4), dz = BitConverter.ToSingle(cb, 8);
        float ex = BitConverter.ToSingle(cb, 0x10), ey = BitConverter.ToSingle(cb, 0x14), ez = BitConverter.ToSingle(cb, 0x18);
        float dl = MathF.Sqrt(dx * dx + dy * dy + dz * dz); if (dl < 0.5f) return -1; dx /= dl; dy /= dl; dz /= dl;
        float cosMin = MathF.Cos(_barCone * MathF.PI / 180f), best = float.MaxValue; int bestH = -1;
        foreach (nint c in Engine.ActiveEnemies())
        {
            var p = Engine.Position(c); if (p == null) continue;
            float vx = p.Value.X - ex, vy = p.Value.Y + 1.0f - ey, vz = p.Value.Z - ez;
            float dist = MathF.Sqrt(vx * vx + vy * vy + vz * vz); if (dist < 0.5f || dist > _barRange) continue;
            if ((vx * dx + vy * dy + vz * dz) / dist < cosMin) continue;
            if (dist < best) { best = dist; bestH = Engine.Handle(c); }
        }
        return bestH;
    }

    #endregion

    #region Render thread (camera data block, F9)

    // the player's pose object (what the pose loop hands us in rcx): *(*(*(chr+0x30)+0x5B8)+0x20), skeleton has 61 bones
    private static nint PlayerPose(nint chr) => chr == 0 ? 0 : Mem.Chain(chr, 0x30, 0x5B8, 0x20);

    public override void OnRenderTick()
    {
        bool f9 = KeyDown(0x78);
        if (f9 && !_f9Down) _show = !_show;
        _f9Down = f9;

        if (_data == 0 || _hooks == 0) return;
        nint chr = Engine.PlayerChr;
        nint pose = PlayerPose(chr);
        Mem.Write(_data + Slot.PoseObj, pose);
        Mem.Write(_data + Slot.HideHead, (byte)(_hideHead && pose != 0 ? 1 : 0)); // head hiding only needs the player to exist

        nint pd = chr == 0 ? 0 : Engine.PosData(chr);
        Mem.Write(_data + Slot.PosData, pd);
        Mem.Write(_data + Slot.EyeOffset, _headHeight);
        Mem.Write(_data + Slot.MinLook, 1e-4f);
        Mem.Write(_data + Slot.RefHeight, 1.49f);
        Mem.Write(_data + Slot.HeadScaleH, _headHoriz);
        Mem.Write(_data + Slot.HeadScaleV, _headVert);
        Mem.Write(_data + Slot.Forward, _forward);
        Mem.Write(_data + Slot.PitchBoost, _pitchBoost);
        bool ok = _enabled && pd != 0 && (Mem.SafeFloat(pd + 0x14) != 0 || Mem.SafeFloat(pd + 0x10) != 0);
        _ok = ok;
        Mem.Write(_data + Slot.Enabled, (byte)(ok ? 1 : 0));
    }

    #endregion

    #region Window

    public void OnGui()
    {
        if (!_show) return;
        DS1ImGui.SetNextWindowPos(10, 10, ImGuiCond.FirstUseEver);
        DS1ImGui.SetNextWindowSize(360, 240, ImGuiCond.FirstUseEver);
        DS1ImGui.SetNextWindowBgAlpha(0.8f);
        if (!DS1ImGui.Begin("First Person", ref _show)) { DS1ImGui.End(); return; }
        DS1ImGui.Checkbox("First person ON", ref _enabled);
        DS1ImGui.Checkbox("Hide head", ref _hideHead);
        DS1ImGui.Checkbox("Strafe movement", ref _strafe);
        DS1ImGui.Checkbox("Disable lock-on", ref _noLock);
        DS1ImGui.Checkbox("Enemy HP bar on look", ref _enemyBar);
        DS1ImGui.SliderFloat("HP bar range", ref _barRange, 5f, 40f, "%.0f");
        DS1ImGui.SliderFloat("HP bar cone (deg)", ref _barCone, 2f, 25f, "%.0f");
        DS1ImGui.SliderFloat("head motion: up/down", ref _headVert, 0f, 1f, "%.2f");
        DS1ImGui.SliderFloat("head motion: sideways", ref _headHoriz, 0f, 1f, "%.2f");
        DS1ImGui.SliderFloat("eye height offset", ref _headHeight, -0.5f, 0.8f, "%.2f");
        DS1ImGui.SliderInt("roll window ms (free-walk after a roll press)", ref _rollWindowMs, 100, 900);
        DS1ImGui.SliderFloat("forward offset", ref _forward, -0.5f, 1.0f, "%.2f");
        DS1ImGui.SliderFloat("look-down forward boost", ref _pitchBoost, 0f, 1.0f, "%.2f");
        DS1ImGui.Text("F9 shows / hides this window");
        DS1ImGui.End();
    }

    #endregion
}
