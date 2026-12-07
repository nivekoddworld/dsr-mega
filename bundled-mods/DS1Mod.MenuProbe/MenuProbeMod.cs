using System.Runtime.InteropServices;
using DS1Mod.Core;
using DS1Mod.Core.Memory;
using DS1Mod.SDK;

namespace DS1Mod.MenuProbe;

/// <summary>
/// Research probe for "load a character straight from code".
///  - logs every change in MenuMan (MM1) / MM2 memory at ~20 Hz to menuprobe.log
///  - F9  = marker line
///  - F10 = request-load character row 0,  F11 = request-load row 1  (see <see cref="DoLoad"/>)
/// The load request runs in OnGui, i.e. on the render thread of the Present hook, which we expect to be
/// the game's main thread (the log prints both thread ids so we can check).
/// </summary>
public sealed class MenuProbeMod : ModBase, IGuiMod
{
    public override string Name    => "Menu Probe";
    public override string Version => "1.1.0";
    public override string Author  => "me";

    private const int Mm1Size = 0x400;
    private const int Mm2Size = 0x900;
    private const int NoisyAfter = 150; // stop logging an offset after this many changes

    // Found by disassembling the title-step state function at exe+0x280280 (see docs/research):
    // at 0x280303 it does `call GetPhase(89)` (the profile list's cursor row) then `mov edi, eax`; edi is the
    // character slot used for everything after. Patching those 7 bytes to `mov edi, <row>` makes the confirm
    // load OUR row no matter where the dialog's cursor is.
    private const int Rva_RowRead = 0x280303;
    private static readonly byte[] RowReadExpected = { 0xE8, 0x28, 0x39, 0x42, 0x00, 0x8B, 0xF8 }; // call rel32; mov edi,eax

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] private static extern bool VirtualProtect(nint addr, nuint size, uint newProt, out uint oldProt);


    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern nint GetProcAddress(nint mod, string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string name);
    private unsafe delegate int WatchFn(int slot, void* addr, int len, int rw);
    private bool _armed, _execArmed;
    private delegate ulong CapFn(int slot);
    private delegate ulong CapAtFn(int slot, int idx);
    [DllImport("kernel32.dll")] private static extern nint VirtualAlloc(nint addr, nuint size, uint type, uint prot);
    private bool _gSet; private nint _ctrl, _node; private readonly int[] _lastCtrl = new int[52], _lastNode = new int[16];
    private nint _cave2;   // [cave2+0x80] = title list controller (RCX at exe+0x804DE0)
    private void ArmControllerHook()
    {
        nint b = GameMemory.ModuleBase, site = b + 0x804DE0;
        byte[] expect = { 0x40, 0x55, 0x56, 0x57, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57, 0x48, 0x83, 0xEC, 0x60 };
        var orig = new byte[16]; Marshal.Copy(site, orig, 0, 16);
        if (!orig.AsSpan().SequenceEqual(expect)) { Log("ctrl hook: unexpected bytes " + Convert.ToHexString(orig)); return; }
        nint cave = VirtualAlloc(0, 0x1000, 0x3000, 0x40);
        if (cave == 0) { Log("ctrl hook: VirtualAlloc failed"); return; }
        var c = new List<byte>();
        c.AddRange(new byte[] { 0x48, 0xB8 }); c.AddRange(BitConverter.GetBytes((long)cave + 0x80));   // mov rax, &slot
        c.AddRange(new byte[] { 0x48, 0x89, 0x08 });                                                    // mov [rax], rcx
        c.AddRange(orig);
        c.AddRange(new byte[] { 0xFF, 0x25, 0, 0, 0, 0 }); c.AddRange(BitConverter.GetBytes((long)site + 16));
        Marshal.Copy(c.ToArray(), 0, cave, c.Count);
        var jmp = new List<byte> { 0xFF, 0x25, 0, 0, 0, 0 }; jmp.AddRange(BitConverter.GetBytes((long)cave));
        PatchCode(site, jmp.ToArray());
        _cave2 = cave;
        Log($"controller hook installed at exe+0x804DE0, cave 0x{(ulong)cave:X}");
    }
    private nint _cave;   // [cave+0x80] receives the title step object

    /// <summary>Code hook on the step runner exe+0x281020 (absolute jmp, stub in any allocation): stores RCX when [RCX+0x20] is the title handler table.</summary>
    private void ArmExec()
    {
        _execArmed = true;
        ArmControllerHook();
        nint b = GameMemory.ModuleBase;
        nint site = b + 0x281020;
        byte[] expect = { 0x48, 0x89, 0x5C, 0x24, 0x08, 0x48, 0x89, 0x74, 0x24, 0x10, 0x57, 0x48, 0x83, 0xEC, 0x30 }; // 15 bytes = whole instructions
        var orig = new byte[15]; Marshal.Copy(site, orig, 0, 15);
        if (!orig.AsSpan().SequenceEqual(expect)) { Log("hook: unexpected bytes at runner entry " + Convert.ToHexString(orig)); return; }
        nint cave = VirtualAlloc(0, 0x1000, 0x3000, 0x40);
        if (cave == 0) { Log("hook: VirtualAlloc failed"); return; }
        var c = new List<byte>();
        c.AddRange(new byte[] { 0x48, 0xB8 }); c.AddRange(BitConverter.GetBytes((long)cave + 0x90));    // mov rax, &diag
        c.AddRange(new byte[] { 0x48, 0x89, 0x08 });                                                    // mov [rax], rcx   (last caller)
        c.AddRange(new byte[] { 0x48, 0xFF, 0x40, 0x08 });                                              // inc qword [rax+8] (call count)
        c.AddRange(new byte[] { 0x48, 0xB8 }); c.AddRange(BitConverter.GetBytes((long)b + 0x1C70CA0));   // mov rax, titleTable
        c.AddRange(new byte[] { 0x48, 0x39, 0x41, 0x20 });                                              // cmp [rcx+0x20], rax
        c.AddRange(new byte[] { 0x75, 0x0D });                                                          // jne skip
        c.AddRange(new byte[] { 0x48, 0xB8 }); c.AddRange(BitConverter.GetBytes((long)cave + 0x80));    // mov rax, &slot
        c.AddRange(new byte[] { 0x48, 0x89, 0x08 });                                                    // mov [rax], rcx
        c.AddRange(orig);                                                                               // the 15 original bytes
        c.AddRange(new byte[] { 0xFF, 0x25, 0, 0, 0, 0 }); c.AddRange(BitConverter.GetBytes((long)site + 15)); // jmp [rip+0] -> site+15
        Marshal.Copy(c.ToArray(), 0, cave, c.Count);
        var jmp = new List<byte> { 0xFF, 0x25, 0, 0, 0, 0 }; jmp.AddRange(BitConverter.GetBytes((long)cave)); // 14 bytes
        PatchCode(site, jmp.ToArray());
        _cave = cave;
        Log($"hook installed at runner exe+0x281020, cave 0x{(ulong)cave:X}");
    }
    private int _pendingSlot, _lastStep = -99; private nint _stepAddr;
    [StructLayout(LayoutKind.Sequential)] private struct MBI { public nint Base, AllocBase; public uint AllocProt; public ushort pad1, pad2; public nuint Size; public uint State, Protect, Type; public uint pad3; }
    [DllImport("kernel32.dll")] private static extern nuint VirtualQuery(nint addr, out MBI mbi, nuint len);

    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(nint h, nint addr, byte[] buf, nuint n, out nuint read);
    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    private volatile int _scanState; // 0 idle, 1 running, 2 done
    private nint _scanResult;

    /// <summary>Heap-scan (background thread): obj+0x20 -> handler table whose entry 4 is exe+0x280280.</summary>
    private void ScanForTitleStep()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Log("SCAN START");
        try
        {
            long target = (long)(GameMemory.ModuleBase + 0x280280);
            var regions = new List<(long lo, long hi)>();
            nint h = GetCurrentProcess();
            long addr = 0x10000;
            while (addr < 0x7FF000000000 && VirtualQuery((nint)addr, out var m, (nuint)Marshal.SizeOf<MBI>()) != 0)
            {
                long size = (long)m.Size;
                if (m.State == 0x1000 && m.Type == 0x20000 && m.Protect == 0x04) regions.Add(((long)m.Base, (long)m.Base + size));
                addr = (long)m.Base + Math.Max(size, 0x1000);
            }
            bool InRegion(long p)
            {
                int lo = 0, hi = regions.Count - 1;
                while (lo <= hi) { int mid = (lo + hi) / 2; var r = regions[mid]; if (p < r.lo) hi = mid - 1; else if (p >= r.hi) lo = mid + 1; else return p + 0x28 <= r.hi; }
                return false;
            }
            var buf = new byte[1 << 20];
            var one = new byte[8];
            long tableAddr = (long)GameMemory.ModuleBase + 0x1C70CA0;
            { var sb = new System.Text.StringBuilder("   live table @exe+0x1C70CA0:"); for (int k = 0; k < 9; k++) sb.Append($" {(GameMemory.Read<long>((nint)tableAddr + k * 8) - (long)GameMemory.ModuleBase):X}"); Log(sb.ToString()); }
            int hits = 0; long fallback = 0;
            foreach (var (lo, hi) in regions)
                for (long off = lo; off < hi; off += buf.Length)
                {
                    int n = (int)Math.Min(buf.Length, hi - off);
                    if (!ReadProcessMemory(h, (nint)off, buf, (nuint)n, out _)) continue;
                    for (int i = 0; i + 0x28 <= n; i += 8)
                    {
                        long tbl = BitConverter.ToInt64(buf, i + 0x20);
                        if (tbl == tableAddr && fallback == 0 && BitConverter.ToInt32(buf, i + 0x10) is >= 0 and <= 8) fallback = off + i;
                        if (tbl == tableAddr && hits++ < 10) Log($"   candidate obj 0x{off + i:X} (table ptr match), state={BitConverter.ToInt32(buf, i + 0x10)}");
                        if ((tbl & 7) != 0 || tbl < 0x10000 || tbl > 0x7FF000000000) continue;
                        if (!ReadProcessMemory(h, (nint)(tbl + 0x20), one, 8, out _)) continue;
                        if (BitConverter.ToInt64(one, 0) != target) continue;
                        _scanResult = (nint)(off + i); Log($"SCAN FINISHED (found) in {sw.Elapsed.TotalSeconds:F1}s"); _scanState = 2; return;
                    }
                }
            _scanResult = (nint)fallback; if (fallback != 0) Log($"   using table-pointer candidate 0x{fallback:X}");
        }
        catch (Exception ex) { Log("scan failed: " + ex.Message); }
        Log($"SCAN FINISHED in {sw.Elapsed.TotalSeconds:F1}s");
        _scanState = 2;
    }

    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private long _dumpUntil, _nextDump; private nint _dumpMgr;
    private readonly int[] _lastDump = new int[24];
    private void Dump(nint mgr, string tag)
    {
        var sb = new System.Text.StringBuilder($"   [{tag}] +B3C..:");
        for (int i = 0; i < 24; i++) { int v = GameMemory.Read<int>(mgr + 0xB3C + i * 4); _lastDump[i] = v; sb.Append($" {v:X}"); }
        Log(sb.ToString());
    }
    private void DumpChanges()
    {
        if (_dumpMgr == 0 || _clock.ElapsedMilliseconds > _dumpUntil) return;
        if (_node != 0 && !_gSet && GameMemory.Read<int>(_node + 0x10) == 3)
        {   // step finished: send the "accept" command (global title command at exe+0x1A32240 == 4) that the controller's state 0x42 waits for
            _gSet = true;
            nint g = GameMemory.ModuleBase + 0x1A32240;
            Log($"   node done; title command global was {GameMemory.Read<int>(g)} -> writing 4");
            GameMemory.Write(g, 4);
        }
        if (_ctrl != 0)
            for (int i = 0; i < 52; i++) { int v = GameMemory.Read<int>(_ctrl + i * 4); if (v != _lastCtrl[i]) { Log($"   ctrl+0x{i * 4:X}: {_lastCtrl[i]:X} -> {v:X}"); _lastCtrl[i] = v; } }
        if (_node != 0)
            for (int i = 0; i < 16; i++) { int v = GameMemory.Read<int>(_node + i * 4); if (v != _lastNode[i]) { Log($"   node+0x{i * 4:X}: {_lastNode[i]:X} -> {v:X}"); _lastNode[i] = v; } }
        if (_stepAddr != 0) { int st = GameMemory.Read<int>(_stepAddr + 0x10); if (st != _lastStep) { Log($"   step state {_lastStep} -> {st}"); _lastStep = st; } }
        for (int i = 0; i < 24; i++)
        {
            int v = GameMemory.Read<int>(_dumpMgr + 0xB3C + i * 4);
            if (v != _lastDump[i]) { Log($"   mgr+0x{0xB3C + i * 4:X}: {_lastDump[i]:X} -> {v:X}"); _lastDump[i] = v; }
        }
    }

    private readonly DateTime _start = DateTime.UtcNow;
    private Thread? _thread;
    private volatile bool _stop;
    private volatile int _pendingRow = -1;
    private byte[]? _restoreBytes;
    private DateTime _restoreAt;
    private StreamWriter? _log;
    private readonly Dictionary<string, int> _changes = new();

    public override void OnLoad(IModContext ctx)
    {
        _log = new StreamWriter(Path.Combine(ctx.ModsDir, "menuprobe.log"), append: false) { AutoFlush = true };
        _stop = false;
        _thread = new Thread(Run) { IsBackground = true, Name = "MenuProbe" };
        _thread.Start();
        Log("probe started");
    }

    public override void OnTick() { }

    public override void OnUnload()
    {
        _stop = true;
        _thread?.Join(500);
        Log("probe stopped");
        _log?.Dispose();
    }

    /// <summary>Per-frame callback from the Present hook: perform queued work here, never on the poll thread.</summary>
    public void OnGui()
    {
        try
        {
            if (_restoreBytes != null && DateTime.UtcNow >= _restoreAt)
            {
                PatchCode(GameMemory.ModuleBase + Rva_RowRead, _restoreBytes);
                _restoreBytes = null;
                Log("   original bytes restored");
            }
            if (_scanState == 2)
            {
                _scanState = 0;
                nint step = _scanResult, b2 = GameMemory.ModuleBase;
                Log($"   title step object: 0x{(ulong)step:X} state={(step == 0 ? -1 : GameMemory.Read<int>(step + 0x10))}");
                if (step != 0)
                {
                    unsafe { ((delegate* unmanaged<long, long, long, void>)(b2 + 0x7552E0))(1, 0, 0); }
                    { var sb = new System.Text.StringBuilder("   step obj +0..0x80:"); for (int k = 0; k < 32; k++) sb.Append($" {GameMemory.Read<int>(step + k * 4):X}"); Log(sb.ToString()); }
                    GameMemory.Write(step + 0x10, 5);
                    _stepAddr = step;
                }
            }
            if (!_execArmed) ArmExec();
            DumpChanges();
            int row = _pendingRow;
            if (row < 0) return;
            _pendingRow = -1;
            if (row >= 100) DirectLoad(row - 100); else DoLoad(row);
        }
        catch (Exception ex) { Log("OnGui failed: " + ex); }
    }

    private static void PatchCode(nint addr, byte[] bytes)
    {
        VirtualProtect(addr, (nuint)bytes.Length, 0x40 /*PAGE_EXECUTE_READWRITE*/, out uint old);
        Marshal.Copy(bytes, 0, addr, bytes.Length);
        VirtualProtect(addr, (nuint)bytes.Length, old, out _);
    }

    /// <summary>
    /// Direct path, no menu: the save manager at [exe+0x1C74E08] has the slot at +0xAA0 and a load state at +0xB4C (0 = idle).
    /// exe+0x2C9F70(cl, dl, r8b) starts loading that slot (it checks slot 0..9 and state 0, then queues the load and sets +0xB4C = 1).
    /// The title step writes the profile byte [[[exe+0x1C8A530]+0x58]+0x49] first, so we do too.
    /// </summary>
    private unsafe void DirectLoad(int slot)
    {
        nint b = GameMemory.ModuleBase;
        nint mgr = GameMemory.Read<nint>(b + 0x1C74E08);
        Log($"==== CREATE TITLE STEP + LOAD slot {slot}; saveMgr=0x{(ulong)mgr:X} state(+B4C)={(mgr == 0 ? -1 : GameMemory.Read<int>(mgr + 0xB4C))} ====");
        if (mgr == 0) return;

        // 1) the same sequence the title list handler (exe+0x804DE0) runs when you confirm: allocate 0x98, construct, register with the step manager
        ulong allocator = GameMemory.Read<ulong>(b + 0x1B68F10);
        nint stepMgr = GameMemory.Read<nint>(b + 0x1C6ECE8);
        Log($"   allocator=0x{allocator:X} stepManager=0x{(ulong)stepMgr:X}");
        if (allocator == 0 || stepMgr == 0) { Log("   missing allocator/manager - abort"); return; }
        nint obj = ((delegate* unmanaged<ulong, ulong, ulong, nint>)(b + 0xCC3E10))(0x98, 8, allocator);
        Log($"   allocated step object 0x{(ulong)obj:X}");
        if (obj == 0) return;
        ((delegate* unmanaged<nint, byte, nint>)(b + 0x27FF30))(obj, 0);
        Log($"   constructed: state={GameMemory.Read<int>(obj + 0x10)} table=0x{GameMemory.Read<long>(obj + 0x20):X}");
        nint node = ((delegate* unmanaged<nint, int, nint, int, nint>)(b + 0x24B110))(stepMgr, 2, obj, 0);
        Log($"   registered, node=0x{(ulong)node:X}");
        if (node != 0) GameMemory.Write(node + 0x14, GameMemory.Read<int>(node + 0x14) + 1);
        _stepAddr = obj; _node = node; _gSet = false;
        nint ctrl = _cave2 == 0 ? 0 : GameMemory.Read<nint>(_cave2 + 0x80);
        _ctrl = ctrl;
        Log($"   title list controller = 0x{(ulong)ctrl:X}");
        if (ctrl != 0 && node != 0)
        {   // what the controller does after creating the step (exe+0x805218..0x805247)
            GameMemory.Write(ctrl + 0x50, node);
            nint inner = GameMemory.Read<nint>(node + 0x20);   // == obj
            if (GameMemory.Read<nint>(inner + 0x78) == 0) GameMemory.Write(inner + 0x78, GameMemory.Read<nint>(ctrl + 0xA0));
            if (GameMemory.Read<nint>(inner + 0x80) == 0) GameMemory.Write(inner + 0x80, ctrl + 0x28);
            Log($"   wired: ctrl+0x50=node, obj+0x78=0x{(ulong)GameMemory.Read<nint>(inner + 0x78):X}, obj+0x80=ctrl+0x28 (inner==obj: {inner == obj})");
        }

        // 2) park it in the "profile select wait" state and send the confirm the game itself writes (row patch picks our slot)
        nint site = b + Rva_RowRead;
        var cur = new byte[RowReadExpected.Length];
        Marshal.Copy(site, cur, 0, cur.Length);
        if (cur.AsSpan().SequenceEqual(RowReadExpected))
        {
            PatchCode(site, new byte[] { 0xBF, (byte)slot, (byte)(slot >> 8), (byte)(slot >> 16), (byte)(slot >> 24), 0x90, 0x90 });
            _restoreBytes = cur; _restoreAt = DateTime.UtcNow.AddSeconds(20);
        }
        else Log("   row-read bytes differ - not patched");
        nint mm2 = GameUI.MenuMan2Instance;
        GameMemory.Write(obj + 0x10, 4);
        GameMemory.Write(mm2 + 0x0A4, 6);
        GameMemory.Write(mm2 + 0x0B8, 1);
        GameMemory.Write(mm2 + 0x45C, 1);
        Log("   step state=4, confirm written; watching for 30 s");
        _dumpUntil = _clock.ElapsedMilliseconds + 30000; _dumpMgr = mgr; Dump(mgr, "start");
    }

    /// <summary>With Load Game open: force the step's row to <paramref name="row"/>, then fire the same confirm the game does.</summary>
    private void DoLoad(int row)
    {
        nint b = GameMemory.ModuleBase;
        nint mm2 = GameUI.MenuMan2Instance;
        Log($"==== LOAD ROW {row} on thread {GetCurrentThreadId()} (managed {Environment.CurrentManagedThreadId}) ====");
        if (mm2 == 0 || GameMemory.Read<int>(mm2 + 0x0A4) != 4)
        { Log($"   Load Game list not open (MM2+0x0A4={(mm2 == 0 ? -1 : GameMemory.Read<int>(mm2 + 0x0A4))}); open it first"); return; }

        nint site = b + Rva_RowRead;
        var cur = new byte[RowReadExpected.Length];
        Marshal.Copy(site, cur, 0, cur.Length);
        if (!cur.AsSpan().SequenceEqual(RowReadExpected)) { Log("   unexpected bytes at patch site: " + Convert.ToHexString(cur)); return; }

        // mov edi, imm32 (BF imm32) + 2 NOPs, same length as the original
        var patch = new byte[] { 0xBF, (byte)row, (byte)(row >> 8), (byte)(row >> 16), (byte)(row >> 24), 0x90, 0x90 };
        PatchCode(site, patch);
        _restoreBytes = cur;
        _restoreAt = DateTime.UtcNow.AddSeconds(3);
        Log($"   patched row read -> mov edi,{row}; highlight was {GameMemory.Read<int>(mm2 + 0x194)}");

        // the confirm trio the game itself writes (proven by the earlier F11 test)
        GameMemory.Write(mm2 + 0x0A4, 6);
        GameMemory.Write(mm2 + 0x0B8, 1);
        GameMemory.Write(mm2 + 0x45C, 1);
        Log("   confirm written");
    }

    private void Log(string s) { try { _log?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {s}"); if (!s.StartsWith("MM")) Console.WriteLine("[MenuProbe] " + s.Trim()); } catch { } }

    private static byte[]? Snap(nint addr, int size)
    {
        if (addr == 0 || !GameMemory.CanRead(addr, size)) return null;
        var buf = new byte[size];
        Marshal.Copy(addr, buf, 0, size);
        return buf;
    }

    private void Run()
    {
        nint mm1 = 0, mm2 = 0;
        byte[]? prev1 = null, prev2 = null;
        bool f9Down = false, f10Down = false, f11Down = false;
        while (!_stop)
        {
            try
            {
                bool f9 = (GetAsyncKeyState(0x78) & 0x8000) != 0;
                bool f10 = (GetAsyncKeyState(0x79) & 0x8000) != 0, f11 = (GetAsyncKeyState(0x7A) & 0x8000) != 0;
                if (f9 && !f9Down) Log("==== MARK (F9) ====");
                if (f10 && !f10Down) { Log("F10 pressed: queue load row 0"); _pendingRow = 0; }
                if (f11 && !f11Down) { Log("F11 pressed: queue DIRECT load row 0"); _pendingRow = 100; }
                f9Down = f9; f10Down = f10; f11Down = f11;

                nint n1 = GameUI.MenuManInstance, n2 = GameUI.MenuMan2Instance;
                if (n1 != mm1) { Log($"MM1 pointer 0x{(ulong)mm1:X} -> 0x{(ulong)n1:X}"); mm1 = n1; prev1 = null; }
                if (n2 != mm2) { Log($"MM2 pointer 0x{(ulong)mm2:X} -> 0x{(ulong)n2:X}"); mm2 = n2; prev2 = null; }

                prev1 = Diff("MM1", mm1, Mm1Size, prev1);
                prev2 = Diff("MM2", mm2, Mm2Size, prev2);
            }
            catch (Exception ex) { Log("error: " + ex.Message); }
            Thread.Sleep(50);
        }
    }

    private byte[]? Diff(string tag, nint addr, int size, byte[]? prev)
    {
        var cur = Snap(addr, size);
        if (cur == null) return null;
        if (prev == null) return cur; // first snapshot: baseline only
        for (int o = 0; o + 4 <= size; o += 4)
        {
            int a = BitConverter.ToInt32(prev, o), b = BitConverter.ToInt32(cur, o);
            if (a == b) continue;
            string key = $"{tag}+0x{o:X3}";
            int n = _changes.GetValueOrDefault(key) + 1;
            _changes[key] = n;
            if (n == NoisyAfter) Log($"{key} is noisy; muting");
            else if (n < NoisyAfter) Log($"{key}: {a} (0x{a:X}) -> {b} (0x{b:X})");
        }
        return cur;
    }
}
