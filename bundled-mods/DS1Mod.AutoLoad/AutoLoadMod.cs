using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using DS1Mod.Core;
using DS1Mod.Core.Memory;
using DS1Mod.SDK;

namespace DS1Mod.AutoLoad;

/// <summary>
/// Boots straight into a chosen character with no menu input. Reads <c>mods/autoload.json</c> ({"row": 0}); without it the mod is inert.
///
/// How (all addresses are exe RVAs for DSR 1.3.1, found by reversing the title flow; see docs/research):
///  1. Hook the title controller's first state handler (0x801BC0, runs from the start) with a tiny stub that records its `this`.
///  2. Once it exists, do what the controller does when you confirm "Load Game": allocate 0x98 bytes (0xCC3E10 with the
///     allocator at 0x1B68F10), construct the profile step (0x27FF30), register it with the step manager (0x24B110 with the
///     manager at 0x1C6ECE8), and wire it into the controller (+0x50 node, step +0x78/+0x80).
///  3. Park the step in its "profile select wait" state (4), patch the row read (0x280303) to our slot and send the confirm trio.
///  4. When the step's node reports done (node+0x10 == 3), write the "accept" command (global 0x1A32240 = 4) that the controller waits for.
///     The controller then loads the world.
/// </summary>
public sealed class AutoLoadMod : ModBase, IGuiMod
{
    public override string Name    => "Auto Load";
    public override string Version => "2.0.0";
    public override string Author  => "me";

    private const int Rva_Controller = 0x801BC0, Rva_RowRead = 0x280303;
    private const int Rva_Alloc = 0xCC3E10, Rva_Ctor = 0x27FF30, Rva_Register = 0x24B110;
    private const int Rva_AllocatorPtr = 0x1B68F10, Rva_StepManagerPtr = 0x1C6ECE8, Rva_SaveMgrPtr = 0x1C74E08, Rva_Command = 0x1A32240;
    private static readonly byte[] ControllerPrologue = { 0x40, 0x53, 0x48, 0x83, 0xEC, 0x20, 0x48, 0x8B, 0x81, 0xA0, 0x00, 0x00, 0x00, 0x48, 0x8B, 0xD9 };
    private static readonly byte[] RowReadExpected = { 0xE8, 0x28, 0x39, 0x42, 0x00, 0x8B, 0xF8 };

    [DllImport("kernel32.dll")] private static extern bool VirtualProtect(nint addr, nuint size, uint newProt, out uint oldProt);
    [DllImport("kernel32.dll")] private static extern nint VirtualAlloc(nint addr, nuint size, uint type, uint prot);

    private enum Stage { Inactive, Hooking, WaitController, WaitStep, Done, Failed }

    private Stage _stage = Stage.Inactive;
    private int _row, _timeoutSec = 90;
    private StreamWriter? _log;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private static readonly DateTime ProcStart = Process.GetCurrentProcess().StartTime;
    private nint _cave;            // [cave+0x80] receives the controller
    private bool _fire = true, _pressed, _cmdCleared; private long _dlgAt, _nextKey; private int _keyTries; private readonly Dictionary<string, int> _seenVals = new(); private nint _node, _stepObj; private bool _seen, _readyLogged, _bootLogged; private long _nextStatus;
    private long _restoreAt, _stepDeadline;
    private byte[]? _restoreBytes;

    public override void OnLoad(IModContext ctx)
    {
        try { _log = new StreamWriter(Path.Combine(ctx.ModsDir, "autoload.log"), append: false) { AutoFlush = true }; } catch { }
        string cfg = Path.Combine(ctx.ModsDir, "autoload.json");
        if (!File.Exists(cfg)) { Log("no autoload.json - inactive"); return; }
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(cfg));
            _row = doc.RootElement.TryGetProperty("row", out var r) ? r.GetInt32() : 0;
            if (doc.RootElement.TryGetProperty("timeoutSeconds", out var t)) _timeoutSec = t.GetInt32();
            _fire = !doc.RootElement.TryGetProperty("fire", out var fi) || fi.GetBoolean();
            if (!doc.RootElement.TryGetProperty("skipLogos", out var sl) || sl.GetBoolean()) SkipLogos();
            _stage = Stage.Hooking;
            Log($"armed: load row {_row}, timeout {_timeoutSec}s");
        }
        catch (Exception ex) { Log("bad autoload.json: " + ex.Message); }
    }

    /// <summary>
    /// The logo screens are driven by the loop at exe+0x70F020: for each of 5 entries it sets "active" when the entry is current
    /// (`cmp edi,[rsi+0x214] ; jne ; cmp byte [rsi+0x21d],0 ; je skip ; mov bpl,1`). Turning that `je` (74 05) into `jmp` (EB 05) always
    /// takes the "inactive" branch, so no logo is ever shown. (Same patch the community "NoLogos" mod applies.)
    /// </summary>
    private void SkipLogos()
    {
        nint at = GameMemory.ModuleBase + 0x70F081;
        var expect = new byte[] { 0x3B, 0xBE, 0x14, 0x02, 0x00, 0x00, 0x75, 0x0E, 0x80, 0xBE, 0x1D, 0x02, 0x00, 0x00, 0x00, 0x74, 0x05, 0x40, 0xB5, 0x01 };
        var cur = new byte[expect.Length]; Marshal.Copy(at, cur, 0, cur.Length);
        if (!cur.AsSpan().SequenceEqual(expect)) { Log("logo code differs (game version?): " + Convert.ToHexString(cur)); return; }
        PatchCode(at + 15, new byte[] { 0xEB, 0x05 });
        Log("intro logos disabled");
    }

    public override void OnTick() { }
    public override void OnUnload() { RestoreRow(); _log?.Dispose(); }

    public void OnGui()
    {
        try
        {
            if (_restoreBytes != null && _clock.ElapsedMilliseconds >= _restoreAt) RestoreRow();
            if ((_stage is Stage.Done or Stage.WaitStep or Stage.WaitController) && _clock.Elapsed.TotalSeconds < 150) MonitorAfter();
            if (_stage is Stage.Inactive or Stage.Done or Stage.Failed) return;
            if (_clock.Elapsed.TotalSeconds > _timeoutSec) { Log("timed out - giving up"); _stage = Stage.Failed; return; }

            switch (_stage)
            {
                case Stage.Hooking:
                    _stage = InstallControllerHook() ? Stage.WaitController : Stage.Failed;
                    break;
                case Stage.WaitController:
                {
                    nint c0 = ReadPtr(_cave + 0x80);
                    if (c0 != 0 && !_seen) { _seen = true; Log($"title controller first seen: 0x{(ulong)c0:X}, state={GameMemory.Read<int>(c0 + 0x10)}"); }
                    nint holder = c0 == 0 ? 0 : ReadPtr(c0 + 0xA0);
                    bool ready = holder != 0 && GameMemory.Read<byte>(holder + 0x35) != 0;
                    if (ready && !_readyLogged) { _readyLogged = true; Log("controller ready flag set"); }
                    nint m2 = GameUI.MenuMan2Instance;
                    if (c0 != 0)
                    {
                        nint sm = ReadPtr(GameMemory.ModuleBase + Rva_SaveMgrPtr);
                        Track("ctrlState", GameMemory.Read<int>(c0 + 0x10));
                        if (m2 != 0) { Track("mm2+120(pressAny)", GameMemory.Read<int>(m2 + 0x120)); Track("mm2+080(buttons)", GameMemory.Read<int>(m2 + 0x080)); Track("mm2+0A4(phase29)", GameMemory.Read<int>(m2 + 0x0A4)); Track("mm2+0B8(busy)", GameMemory.Read<int>(m2 + 0x0B8)); }
                        if (sm != 0) { Track("save+B4C", GameMemory.Read<int>(sm + 0xB4C)); Track("save+AA0(slot)", GameMemory.Read<int>(sm + 0xAA0)); }
                        Track("command(1A32240)", GameMemory.Read<int>(GameMemory.ModuleBase + Rva_Command));
                    }
                    int cst = c0 == 0 ? -1 : GameMemory.Read<int>(c0 + 0x10);
                    // "press any button": the state-4 handler waits for menu slot 60 (MM2+0x120) to drop to 0, which the prompt does on a key press
                    if (_fire && cst == 4 && m2 != 0 && GameMemory.Read<int>(m2 + 0x120) == 1 && !_pressed)
                    { _pressed = true; GameMemory.Write(m2 + 0x120, 0); Log("press-any-button satisfied by writing MM2+0x120 = 0"); }
                    // state 0xB waits for the title command global to become 0 (the real key press does that: 2 -> 0)
                    if (_fire && cst == 0xB && !_cmdCleared && GameMemory.Read<int>(GameMemory.ModuleBase + Rva_Command) != 0)
                    { _cmdCleared = true; GameMemory.Write(GameMemory.ModuleBase + Rva_Command, 0); Log("title command set to 0 (key press equivalent)"); }
                    // Startup dialogs that may or may not appear: state 0x18 = "game was not closed properly" (only after an unclean exit),
                    // state 0x40 = "game will start in offline mode". Each opens by setting menu phase 17 (MM2+0x74) to 1 and is closed by the
                    // dialog's own input handling; we close it in-process (never with OS-level input, which would hit whatever window has focus).
                    if (_fire && (cst == 0x18 || cst == 0x40) && m2 != 0)
                    {
                        if (GameMemory.Read<int>(m2 + 0x74) == 1)
                        {
                            long now = _clock.ElapsedMilliseconds;
                            if (_dlgAt == 0) _dlgAt = now;
                            else if (now - _dlgAt > 600 && now >= _nextKey && _keyTries < 8)
                            {
                                _keyTries++; _nextKey = now + 1200; PressDialogOk(m2);
                                Log($"startup dialog in controller state {cst:X}: closed in-process (try {_keyTries})");
                            }
                        }
                        else { _dlgAt = 0; _keyTries = 0; }
                    }
                    // the title list controller reaches 0x41 only after both startup profile loads (save+B4C activity) have finished
                    if (_fire && cst == 0x41 && m2 != 0 && ReadPtr(GameMemory.ModuleBase + Rva_SaveMgrPtr) != 0
                        && ReadPtr(GameMemory.ModuleBase + Rva_StepManagerPtr) != 0 && ReadPtr(GameMemory.ModuleBase + Rva_AllocatorPtr) != 0)
                        CreateAndLoad();
                    break;
                }
                case Stage.WaitStep:
                    if (_clock.ElapsedMilliseconds >= _nextStatus)
                    {
                        _nextStatus = _clock.ElapsedMilliseconds + 1000;
                        nint ctrlNow = ReadPtr(_cave + 0x80), mgrNow = ReadPtr(GameMemory.ModuleBase + Rva_SaveMgrPtr);
                        Log($"status: stepState={GameMemory.Read<int>(_stepObj + 0x10)} node={GameMemory.Read<int>(_node + 0x10)} ctrlState={GameMemory.Read<int>(ctrlNow + 0x10):X} saveState(B4C)={GameMemory.Read<int>(mgrNow + 0xB4C)} phase29={GameMemory.Read<int>(GameUI.MenuMan2Instance + 0x0A4)}");
                    }
                    if (GameMemory.Read<int>(_node + 0x10) == 3)
                    {
                        GameMemory.Write(GameMemory.ModuleBase + Rva_Command, 4);
                        Log("step done: accept command sent - world load starts");
                        _stage = Stage.Done;
                    }
                    else if (_clock.ElapsedMilliseconds > _stepDeadline) { Log("step never finished"); _stage = Stage.Failed; }
                    break;
            }
        }
        catch (Exception ex) { Log("OnGui failed: " + ex); _stage = Stage.Failed; }
    }

    /// <summary>After firing: log every MM2 phase slot, the command global, controller state and save state whenever they change (finds what the offline-mode OK does).</summary>
    private void MonitorAfter()
    {
        nint m2 = GameUI.MenuMan2Instance; nint c0 = ReadPtr(_cave + 0x80); if (c0 == 0 || m2 == 0) return; nint sm = ReadPtr(GameMemory.ModuleBase + Rva_SaveMgrPtr);
        if (c0 != 0) Track("ctrlState", GameMemory.Read<int>(c0 + 0x10));
        if (sm != 0) Track("save+B4C", GameMemory.Read<int>(sm + 0xB4C));
        Track("command(1A32240)", GameMemory.Read<int>(GameMemory.ModuleBase + Rva_Command));
        if (m2 != 0) for (int o = 0x30; o <= 0x148; o += 4) { if (o is 0x30 or 0x44C) continue; Track($"mm2+{o:X3}", GameMemory.Read<int>(m2 + o)); }
        nint mm1 = MenuManager();
        if (mm1 != 0) for (int o = 0x20; o <= 0x60; o += 4) Track($"mm1+{o:X2}", GameMemory.Read<int>(mm1 + o));
        nint holder = ReadPtr(c0 + 0xA0);
        if (holder != 0) for (int o = 0x20; o <= 0x40; o += 4) Track($"holder+{o:X2}", GameMemory.Read<int>(holder + o));
    }

    private unsafe nint MenuManager() => ((delegate* unmanaged<nint>)(GameMemory.ModuleBase + 0x71BD10))();
    /// <summary>Close a startup dialog from inside the process (no OS input): store the "OK" result and drop its menu phase to 0 (closed).</summary>
    private void PressDialogOk(nint mm2) { nint mm1 = MenuManager(); if (mm1 != 0) GameMemory.Write(mm1 + 0x38, 1); GameMemory.Write(mm2 + 0x74, 0); }

    private void Track(string k, int v) { if (!_seenVals.TryGetValue(k, out int o) || o != v) { _seenVals[k] = v; Log($"   {k}: {(_seenVals.ContainsKey(k) && o != v ? o.ToString("X") : "-")} -> {v:X}"); } }
    private static nint ReadPtr(nint a) => a == 0 ? 0 : GameMemory.Read<nint>(a);

    private bool InstallControllerHook()
    {
        nint site = GameMemory.ModuleBase + Rva_Controller;
        var orig = new byte[16]; Marshal.Copy(site, orig, 0, 16);
        if (!orig.AsSpan().SequenceEqual(ControllerPrologue)) { Log("controller prologue differs (game version?): " + Convert.ToHexString(orig)); return false; }
        nint cave = VirtualAlloc(0, 0x1000, 0x3000, 0x40);
        if (cave == 0) { Log("VirtualAlloc failed"); return false; }
        var c = new List<byte>();
        c.AddRange(new byte[] { 0x48, 0xB8 }); c.AddRange(BitConverter.GetBytes((long)cave + 0x80)); // mov rax,&slot
        c.AddRange(new byte[] { 0x48, 0x89, 0x08 });                                                // mov [rax],rcx
        c.AddRange(orig);                                                                           // displaced prologue
        c.AddRange(new byte[] { 0xFF, 0x25, 0, 0, 0, 0 }); c.AddRange(BitConverter.GetBytes((long)site + 16)); // jmp site+16
        Marshal.Copy(c.ToArray(), 0, cave, c.Count);
        var jmp = new List<byte> { 0xFF, 0x25, 0, 0, 0, 0 }; jmp.AddRange(BitConverter.GetBytes((long)cave));
        PatchCode(site, jmp.ToArray());
        _cave = cave;
        Log("controller hook installed");
        return true;
    }

    private unsafe void CreateAndLoad()
    {
        nint b = GameMemory.ModuleBase;
        nint ctrl = ReadPtr(_cave + 0x80), mgr = ReadPtr(b + Rva_SaveMgrPtr), stepMgr = ReadPtr(b + Rva_StepManagerPtr);
        ulong allocator = (ulong)ReadPtr(b + Rva_AllocatorPtr);
        Log($"controller 0x{(ulong)ctrl:X} found - creating profile step for row {_row}");

        // the controller writes the profile byte and slot itself in handler 4; we only need the row patch (below)
        nint obj = ((delegate* unmanaged<ulong, ulong, ulong, nint>)(b + Rva_Alloc))(0x98, 8, allocator);
        if (obj == 0) { Log("allocation failed"); _stage = Stage.Failed; return; }
        ((delegate* unmanaged<nint, byte, nint>)(b + Rva_Ctor))(obj, 0);
        nint node = ((delegate* unmanaged<nint, int, nint, int, nint>)(b + Rva_Register))(stepMgr, 2, obj, 0);
        if (node == 0) { Log("register failed"); _stage = Stage.Failed; return; }
        GameMemory.Write(node + 0x14, GameMemory.Read<int>(node + 0x14) + 1);
        GameMemory.Write(ctrl + 0x50, node);
        if (ReadPtr(obj + 0x78) == 0) GameMemory.Write(obj + 0x78, ReadPtr(ctrl + 0xA0));
        if (ReadPtr(obj + 0x80) == 0) GameMemory.Write(obj + 0x80, ctrl + 0x28);

        nint site = b + Rva_RowRead;
        var cur = new byte[RowReadExpected.Length]; Marshal.Copy(site, cur, 0, cur.Length);
        if (!cur.AsSpan().SequenceEqual(RowReadExpected)) { Log("row-read bytes differ (game version?): " + Convert.ToHexString(cur)); _stage = Stage.Failed; return; }
        PatchCode(site, new byte[] { 0xBF, (byte)_row, (byte)(_row >> 8), (byte)(_row >> 16), (byte)(_row >> 24), 0x90, 0x90 });
        _restoreBytes = cur; _restoreAt = _clock.ElapsedMilliseconds + 20000;

        nint mm2 = GameUI.MenuMan2Instance;
        GameMemory.Write(obj + 0x10, 4);
        GameMemory.Write(ctrl + 0x10, 0x42);   // controller state "waiting for the profile step"
        GameMemory.Write(mm2 + 0x0A4, 6);
        GameMemory.Write(mm2 + 0x0B8, 1);
        GameMemory.Write(mm2 + 0x45C, 1);
        _node = node; _stepObj = obj; _stepDeadline = _clock.ElapsedMilliseconds + 20000;
        _stage = Stage.WaitStep;
        Log("step created and confirmed; waiting for it to finish");
    }

    private void RestoreRow()
    {
        if (_restoreBytes == null) return;
        try { PatchCode(GameMemory.ModuleBase + Rva_RowRead, _restoreBytes); Log("row read restored"); } catch { }
        _restoreBytes = null;
    }

    private static void PatchCode(nint addr, byte[] bytes)
    {
        VirtualProtect(addr, (nuint)bytes.Length, 0x40, out uint old);
        Marshal.Copy(bytes, 0, addr, bytes.Length);
        VirtualProtect(addr, (nuint)bytes.Length, old, out _);
    }

    private void Log(string s)
    {
        try { _log?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} (+{(DateTime.Now - ProcStart).TotalSeconds:F1}s since start) {s}"); } catch { }
    }
}
