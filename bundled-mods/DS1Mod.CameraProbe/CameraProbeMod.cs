using System.Runtime.InteropServices;
using DS1Mod.Core;
using DS1Mod.Core.ImGui;
using DS1Mod.Core.Memory;
using DS1Mod.SDK;

namespace DS1Mod.CameraProbe;

/// <summary>
/// Phase 1 research tool for the first-person/VR work (docs/plans/vr-mod-plan.md).
/// Finds, by memory scanning with a narrowing workflow, where DSR keeps:
///   * the player position (3 floats that equal the Reader's X/Y/Z)
///   * camera-like rotation matrices (orthonormal 3x3 blocks inside 4x4 float rows)
/// Workflow (all scans run on a background thread, results go to mods/cameraprobe.log with
/// exe-relative offsets):
///   1. Scan, then repeat "keep changed" after moving/turning the camera and "keep unchanged"
///      while holding still, until a handful of candidates remain.
///   2. Use the Watch table to confirm a candidate (it highlights values as they change).
/// Read-only: this mod never writes game memory.
/// </summary>
public sealed class CameraProbeMod : ModBase, IGuiMod
{
    public override string Name    => "Camera Probe";
    public override string Version => "0.1.0";
    public override string Author  => "DS1MegaRando";

    private IModContext? _ctx;
    private StreamWriter? _log;
    private volatile float _px, _py, _pz;
    private bool _showWindow = true;

    private sealed class Cand { public nint Addr; public float[] Snap = Array.Empty<float>(); public bool Changed; }

    private readonly object _lock = new();
    private List<Cand> _pos = new();
    private List<Cand> _mat = new();
    private volatile string _status = "idle";
    private volatile bool _busy;

    // ── lifecycle ────────────────────────────────────────────────────────────

    public override void OnLoad(IModContext ctx)
    {
        _ctx = ctx;
        try { _log = new StreamWriter(Path.Combine(ctx.ModsDir, "cameraprobe.log"), append: false) { AutoFlush = true }; } catch { }
        Log("camera probe loaded; module base 0x" + ((ulong)GameMemory.ModuleBase).ToString("X"));
        Console.WriteLine("[CameraProbe] loaded - use the overlay window.");
    }

    /// <summary>Hot-reload safe: undo everything this mod left in the process so the old version can be collected.</summary>
    public override void OnUnload()
    {
        _spin.Clear();
        try { Mouse(0, 0); } catch { }
        try
        {
            nint mod = System.Diagnostics.Process.GetCurrentProcess().Modules.Cast<System.Diagnostics.ProcessModule>()
                .First(m => m.ModuleName.Equals("dinput8.dll", StringComparison.OrdinalIgnoreCase)).BaseAddress;
            var clear = Marshal.GetDelegateForFunctionPointer<ClearWatchFn>(NativeLibrary.GetExport(mod, "DS1Mod_ClearWatch"));
            for (int slot = 0; slot < 4; slot++) clear(slot);
        }
        catch { }
        _showWindow = false;
        try { _log?.Dispose(); } catch { }
        _log = null;
    }

    private delegate int ClearWatchFn(int slot);

    public override void OnTick()
    {
        var s = _ctx?.Reader.GetPlayerState();
        if (s is not null) { _px = s.X; _py = s.Y; _pz = s.Z; }
    }

    private void Log(string m) { try { _log?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {m}"); } catch { } Console.WriteLine("[CameraProbe] " + m); }

    private string Rel(nint a)
    {
        long b = (long)GameMemory.ModuleBase, off = (long)a - b;
        return off >= 0 && off < 0x4000000 ? $"exe+0x{off:X}" : $"0x{(ulong)a:X}";
    }

    // ── memory access (ReadProcessMemory on ourselves: safe against unmapped pages) ──

    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(nint h, nint addr, byte[] buf, nint size, out nint read);
    [DllImport("kernel32.dll")] private static extern nint VirtualQuery(nint addr, out MBI mbi, nint len);

    [StructLayout(LayoutKind.Sequential)]
    private struct MBI { public nint Base, AllocBase; public uint AllocProtect; public ushort pad1; public nint Size; public uint State, Protect, Type; public uint pad2; }

    private static bool Readable(in MBI m) =>
        m.State == 0x1000 /*COMMIT*/ && (m.Protect & 0x100) == 0 /*GUARD*/ && (m.Protect & 0x01) == 0 /*NOACCESS*/ &&
        (m.Protect & (0x02 | 0x04 | 0x08 | 0x20 | 0x40 | 0x80)) != 0;

    private static bool TryRead(nint addr, float[] dst)
    {
        var buf = new byte[dst.Length * 4];
        if (!ReadProcessMemory(GetCurrentProcess(), addr, buf, buf.Length, out var n) || n != buf.Length) return false;
        Buffer.BlockCopy(buf, 0, dst, 0, buf.Length);
        return true;
    }

    /// <summary>Walks committed readable regions in 1 MiB chunks, calling <paramref name="scan"/> per chunk.</summary>
    private void WalkMemory(Action<byte[], nint, int> scan)
    {
        nint h = GetCurrentProcess(), addr = 0x10000;
        var buf = new byte[1 << 20];
        while ((ulong)addr < 0x7FFF_FFFF_0000UL)
        {
            if (VirtualQuery(addr, out var mbi, Marshal.SizeOf<MBI>()) == 0) break;
            long regionEnd = (long)mbi.Base + (long)mbi.Size;
            if (Readable(mbi))
            {
                for (long p = (long)mbi.Base; p < regionEnd; p += buf.Length - 64)
                {
                    int want = (int)Math.Min(buf.Length, regionEnd - p);
                    if (!ReadProcessMemory(h, (nint)p, buf, want, out var got) || got < 64) break;
                    scan(buf, (nint)p, (int)got);
                    if (p + want >= regionEnd) break;
                }
            }
            addr = (nint)regionEnd;
        }
    }

    // ── scans ────────────────────────────────────────────────────────────────

    private void ScanPosition()
    {
        float x = _px, y = _py, z = _pz;
        if (x == 0 && y == 0 && z == 0) { _status = "no player position yet (load into the world first)"; return; }
        Run("position scan", () =>
        {
            var found = new List<Cand>();
            WalkMemory((buf, baseAddr, len) =>
            {
                for (int i = 0; i + 12 <= len; i += 4)
                {
                    float a = BitConverter.ToSingle(buf, i);
                    if (MathF.Abs(a - x) > 0.02f) continue;
                    if (MathF.Abs(BitConverter.ToSingle(buf, i + 4) - y) > 0.02f) continue;
                    if (MathF.Abs(BitConverter.ToSingle(buf, i + 8) - z) > 0.02f) continue;
                    found.Add(new Cand { Addr = baseAddr + i, Snap = new[] { a, BitConverter.ToSingle(buf, i + 4), BitConverter.ToSingle(buf, i + 8) } });
                }
            });
            lock (_lock) _pos = found;
            Log($"position scan for ({x:F2},{y:F2},{z:F2}): {found.Count} hit(s)");
        });
    }

    private static bool Orthonormal(float[] f)
    {
        // rows are 4 floats apart: r0=f[0..2], r1=f[4..6], r2=f[8..10]
        static float Dot(float[] f, int a, int b) => f[a] * f[b] + f[a + 1] * f[b + 1] + f[a + 2] * f[b + 2];
        const float e = 0.002f;
        if (MathF.Abs(Dot(f, 0, 0) - 1) > e || MathF.Abs(Dot(f, 4, 4) - 1) > e || MathF.Abs(Dot(f, 8, 8) - 1) > e) return false;
        if (MathF.Abs(Dot(f, 0, 4)) > e || MathF.Abs(Dot(f, 0, 8)) > e || MathF.Abs(Dot(f, 4, 8)) > e) return false;
        // reject the identity-like blocks and blocks that are all zeros elsewhere
        bool identity = MathF.Abs(f[0] - 1) < e && MathF.Abs(f[5] - 1) < e && MathF.Abs(f[10] - 1) < e;
        if (identity) return false;
        for (int i = 12; i < 15; i++) if (!float.IsFinite(f[i]) || MathF.Abs(f[i]) > 1e6f) return false;
        return true;
    }

    private void ScanMatrices()
    {
        Run("matrix scan", () =>
        {
            var found = new List<Cand>();
            var f = new float[16];
            WalkMemory((buf, baseAddr, len) =>
            {
                for (int i = 0; i + 64 <= len; i += 16)               // 16-byte aligned
                {
                    float a = BitConverter.ToSingle(buf, i);
                    if (a > 1.0001f || a < -1.0001f) continue;          // cheap early reject
                    Buffer.BlockCopy(buf, i, f, 0, 64);
                    if (!Orthonormal(f)) continue;
                    found.Add(new Cand { Addr = baseAddr + i, Snap = (float[])f.Clone() });
                    if (found.Count > 200000) return;
                }
            });
            lock (_lock) _mat = found;
            Log($"matrix scan: {found.Count} orthonormal 3x3 candidate(s)");
        });
    }

    private static readonly int[] RotIdx = { 0, 1, 2, 4, 5, 6, 8, 9, 10 };

    private void Filter(bool matrices, bool keepChanged)
    {
        Run(keepChanged ? "keep changed" : "keep unchanged", () =>
        {
            List<Cand> src; lock (_lock) src = matrices ? _mat : _pos;
            int len = matrices ? 16 : 3;
            var kept = new List<Cand>();
            var cur = new float[len];
            foreach (var c in src)
            {
                if (!TryRead(c.Addr, cur)) continue;
                bool changed;
                if (matrices)
                {
                    // Judge by the ROTATION only (the 3x3): a camera turns when you orbit (big change) and is
                    // steady when you stop (tiny change). Fixed-direction things (shadow/light matrices) never
                    // turn, and position-only changes are ignored.
                    float maxDiff = 0;
                    foreach (int i in RotIdx) maxDiff = MathF.Max(maxDiff, MathF.Abs(cur[i] - c.Snap[i]));
                    changed = keepChanged ? maxDiff > 0.05f : maxDiff > 0.003f;
                    if (keepChanged ? changed : !changed) { c.Snap = (float[])cur.Clone(); kept.Add(c); }
                    continue;
                }
                changed = false;
                for (int i = 0; i < len && !changed; i++) if (MathF.Abs(cur[i] - c.Snap[i]) > 1e-4f) changed = true;
                if (matrices && !Orthonormal(cur)) { if (keepChanged) { } else continue; }   // matrix stopped being a rotation => not interesting for 'unchanged'
                if (changed == keepChanged) { c.Snap = (float[])cur.Clone(); kept.Add(c); }
            }
            lock (_lock) { if (matrices) _mat = kept; else _pos = kept; }
            Log($"{(matrices ? "matrix" : "position")} filter ({(keepChanged ? "changed" : "unchanged")}): {src.Count} -> {kept.Count}");
        });
    }

    /// <summary>Keeps matrices whose translation row is 3..40 units from the player (camera-like), drops bone/zero ones.</summary>
    private void FilterNearPlayer()
    {
        Run("keep near player", () =>
        {
            float x = _px, y = _py, z = _pz;
            List<Cand> src; lock (_lock) src = _mat;
            var kept = new List<Cand>();
            var cur = new float[16];
            foreach (var c in src)
            {
                if (!TryRead(c.Addr, cur)) continue;
                float dx = cur[12] - x, dy = cur[13] - y, dz = cur[14] - z;
                float d = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                if (d < 3f || d > 40f) continue;
                c.Snap = (float[])cur.Clone(); kept.Add(c);
            }
            lock (_lock) _mat = kept;
            Log($"matrix filter (near player 3..40): {src.Count} -> {kept.Count}");
        });
    }

    // ── hardware write watch (injector export; hits are logged to ds1mod.log) ──

    private readonly HashSet<nint> _spin = new();
    private delegate void SetMouseRateFn(int dx, int dy);
    private delegate int GetMouseCallsFn();
    private delegate void PressKeyFn(int dik, int polls);
    private PressKeyFn? _pressKey;
    private bool _escFirst = true;
    private SetMouseRateFn? _setRate; private GetMouseCallsFn? _getCalls;

    private bool BindInput()
    {
        if (_setRate != null) return true;
        try
        {
            nint mod = System.Diagnostics.Process.GetCurrentProcess().Modules.Cast<System.Diagnostics.ProcessModule>()
                .First(m => m.ModuleName.Equals("dinput8.dll", StringComparison.OrdinalIgnoreCase)).BaseAddress;
            _setRate = Marshal.GetDelegateForFunctionPointer<SetMouseRateFn>(NativeLibrary.GetExport(mod, "DS1Mod_SetMouseRate"));
            _pressKey = Marshal.GetDelegateForFunctionPointer<PressKeyFn>(NativeLibrary.GetExport(mod, "DS1Mod_PressKey"));
            _getCalls = Marshal.GetDelegateForFunctionPointer<GetMouseCallsFn>(NativeLibrary.GetExport(mod, "DS1Mod_GetMouseCalls"));
            return true;
        }
        catch (Exception ex) { Log("input bind failed (old dinput8.dll?): " + ex.Message); return false; }
    }

    /// <summary>In-process mouse motion (counts per game poll). 0,0 stops. No OS input is involved.</summary>
    private void Mouse(int dx, int dy) { if (BindInput()) _setRate!(dx, dy); }

    /// <summary>Gives input back to the game (the ImGui cursor needs Esc/pause; one Esc closes it). In-process, no OS input.</summary>
    private void EscOnce()
    {
        if (!_escFirst || !BindInput()) return;
        _pressKey!(0x01 /*DIK_ESCAPE*/, 8);     // held ~8 polls so the game sees a clean press
        Thread.Sleep(900);                      // let the pause UI close
    }

    private int _nextSlot;
    private delegate int WatchWriteFn(int slot, nint addr, int len);

    private void WatchWrite(Cand c)
    {
        try
        {
            nint mod = System.Diagnostics.Process.GetCurrentProcess().Modules.Cast<System.Diagnostics.ProcessModule>()
                .First(m => m.ModuleName.Equals("dinput8.dll", StringComparison.OrdinalIgnoreCase)).BaseAddress;
            nint fn = NativeLibrary.GetExport(mod, "DS1Mod_WatchWrite");
            var d = Marshal.GetDelegateForFunctionPointer<WatchWriteFn>(fn);
            int slot = _nextSlot; _nextSlot = (_nextSlot + 1) & 3;
            int rc = d(slot, c.Addr, 16);   // watches the first 16 bytes (row 0), enough to catch a matrix update
            Log($"armed write watch slot {slot} on {Rel(c.Addr)} (rc={rc}); writers appear in ds1mod.log");
            _status = $"watch armed on {Rel(c.Addr)} (slot {slot})";
        }
        catch (Exception ex) { Log("watch failed: " + ex.Message); _status = "watch failed: " + ex.Message; }
    }

    private void FilterHeadBone()
    {
        float x = _px, y = _py, z = _pz;
        List<Cand> src; lock (_lock) src = _mat;
        var kept = new List<Cand>(); var f = new float[16];
        foreach (var c in src)
        {
            if (!TryRead(c.Addr, f)) continue;
            float dx = f[12] - x, dy = f[13] - y, dz = f[14] - z;
            if (dx * dx + dz * dz > 0.5f * 0.5f || dy < 1.2f || dy > 2.1f) continue;
            c.Snap = (float[])f.Clone(); kept.Add(c);
        }
        lock (_lock) _mat = kept;
        Log($"head-bone filter (t within 0.5 horizontally, 1.2..2.1 above feet): {src.Count} -> {kept.Count}");
    }

    private void FilterScaledRows()
    {
        List<Cand> src; lock (_lock) src = _mat;
        var kept = new List<Cand>(); var f = new float[16];
        static float L(float a, float b, float c) => MathF.Sqrt(a * a + b * b + c * c);
        foreach (var c in src)
        {
            if (!TryRead(c.Addr, f)) continue;
            if (MathF.Abs(L(f[0], f[1], f[2]) - 1) < 0.05f) continue;   // keep the NON-unit (scaled) matrices
            c.Snap = (float[])f.Clone(); kept.Add(c);
        }
        lock (_lock) _mat = kept;
        Log($"scaled-rows filter: {src.Count} -> {kept.Count}");
    }

    private void FilterUnitRows()
    {
        List<Cand> src; lock (_lock) src = _mat;
        var kept = new List<Cand>(); var f = new float[16];
        static float L(float a, float b, float c) => MathF.Sqrt(a * a + b * b + c * c);
        foreach (var c in src)
        {
            if (!TryRead(c.Addr, f)) continue;
            if (MathF.Abs(L(f[0], f[1], f[2]) - 1) > 0.02f || MathF.Abs(L(f[4], f[5], f[6]) - 1) > 0.02f || MathF.Abs(L(f[8], f[9], f[10]) - 1) > 0.02f) continue;
            c.Snap = (float[])f.Clone(); kept.Add(c);
        }
        lock (_lock) _mat = kept;
        Log($"unit-rows filter: {src.Count} -> {kept.Count}");
    }

    /// <summary>Arms the 4 hardware slots on candidates from the largest group of identical matrices (the likely camera copies).</summary>
    private void WatchTopGroup()
    {
        Cand[] list; lock (_lock) list = _mat.ToArray();
        var f = new float[16];
        var groups = new Dictionary<string, List<Cand>>();
        foreach (var c in list)
        {
            if (!TryRead(c.Addr, f)) continue;
            string key = $"{f[8]:F2},{f[9]:F2},{f[10]:F2},{f[12]:F1},{f[13]:F1},{f[14]:F1}";
            if (!groups.TryGetValue(key, out var g)) groups[key] = g = new();
            g.Add(c);
        }
        var best = groups.Values.OrderByDescending(g => g.Count).FirstOrDefault();
        if (best == null) { _status = "no candidates to watch"; return; }
        Log($"arming watches on the largest identical group ({best.Count} copies)");
        foreach (var c in best.Take(4)) WatchWrite(c);
    }

    // ── one-button guided run ────────────────────────────────────────────────

    private volatile string _prompt = "";
    private int _mouseSpeed = 12;
    private int MouseSpeed => _mouseSpeed;

    /// <summary>Does every step itself and tells the user what to do via _prompt (shown big in the window).</summary>
    private void AutoRun()
    {
        if (_busy) return;
        _busy = true;
        Task.Run(() =>
        {
            try
            {
                void Wait(string msg, int sec) { for (int i = sec; i > 0; i--) { _prompt = $"{msg}  ({i})"; Thread.Sleep(1000); } }
                EscOnce();
                Wait("STAND STILL, don't touch anything", 3);
                _prompt = "scanning (a few seconds)...";
                ScanMatricesInline();
                for (int round = 1; round <= 4; round++)
                {
                    Resnap();                                   // baseline taken NOW, right before the movement
                    Mouse(round % 2 == 0 ? -MouseSpeed : MouseSpeed, 0);        // probe turns the camera itself
                    Wait($"ROUND {round}/4: camera is turning by itself - don't touch anything", 3);
                    Mouse(0, 0);
                    FilterInline(true, true);                   // must differ from the baseline
                    Wait($"ROUND {round}/4: STOP, hands off", 2);   // let the camera settle
                    Resnap();                                   // new baseline while still
                    Wait($"ROUND {round}/4: STILL, hands off", 2);
                    FilterInline(true, false);                  // must equal the still baseline
                }
                _prompt = "saving results...";
                Dump();
                FilterCameraLike();
                WatchSpread();
                Mouse(MouseSpeed, 0);
                Wait("watching the camera being written - camera turning, don't touch", 5);
                Mouse(-MouseSpeed, 0);
                Wait("turning back", 4);
                Mouse(0, 0);
                Dump();
                _prompt = "DONE - send me ds1mod.log and cameraprobe.log";
            }
            catch (Exception ex) { _prompt = "failed: " + ex.Message; Log(_prompt); }
            finally { _busy = false; }
        });
    }

    /// <summary>Re-reads every candidate so later filters compare against "now".</summary>
    private void Resnap()
    {
        List<Cand> src; lock (_lock) src = _mat;
        var cur = new float[16];
        foreach (var c in src) if (TryRead(c.Addr, cur)) c.Snap = (float[])cur.Clone();
    }

    private void ScanMatricesInline() { _busy = false; ScanMatrices(); WaitIdle(); _busy = true; }
    private void FilterInline(bool m, bool c) { _busy = false; Filter(m, c); WaitIdle(); _busy = true; }
    private void FilterNearPlayerInline() { _busy = false; FilterNearPlayer(); WaitIdle(); _busy = true; }
    private void WaitIdle() { Thread.Sleep(50); while (_busy) Thread.Sleep(50); }

    /// <summary>Rotates every ticked matrix a little each frame (yaw about world Y) - a visual "is this the camera?" test.</summary>
    private void SpinTick()
    {
        if (_spin.Count == 0) return;
        const float a = 0.01f; float cs = MathF.Cos(a), sn = MathF.Sin(a);
        var f = new float[16];
        foreach (var addr in _spin.ToArray())
        {
            if (!TryRead(addr, f)) continue;
            for (int r = 0; r < 3; r++)           // rotate each row's x,z components
            {
                float x = f[r * 4], z = f[r * 4 + 2];
                GameMemory.Write(addr + (r * 4) * 4, x * cs + z * sn);
                GameMemory.Write(addr + (r * 4 + 2) * 4, -x * sn + z * cs);
            }
        }
    }

    /// <summary>Camera-like = proper world matrix: 4th column (0,0,0,1), upright (up vector mostly +Y, right vector flat), 2..15 units from the player.</summary>
    private void FilterCameraLike()
    {
        float x = _px, y = _py, z = _pz;
        List<Cand> src; lock (_lock) src = _mat;
        var kept = new List<Cand>(); var f = new float[16];
        foreach (var c in src)
        {
            if (!TryRead(c.Addr, f)) continue;
            if (MathF.Abs(f[3]) > 0.01f || MathF.Abs(f[7]) > 0.01f || MathF.Abs(f[11]) > 0.01f || MathF.Abs(f[15] - 1) > 0.01f) continue;
            if (f[5] < 0.8f || MathF.Abs(f[1]) > 0.2f) continue;
            float dx = f[12] - x, dy = f[13] - y, dz = f[14] - z, d = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            if (d < 2f || d > 15f) continue;
            c.Snap = (float[])f.Clone(); kept.Add(c);
        }
        lock (_lock) _mat = kept;
        Log($"camera-like filter: {src.Count} -> {kept.Count}");
    }

    /// <summary>Arms the 4 hardware slots on 4 different copies (spread across the address range).</summary>
    private void WatchSpread()
    {
        Cand[] l; lock (_lock) l = _mat.OrderBy(c => c.Addr).ToArray();
        if (l.Length == 0) { Log("nothing to watch"); return; }
        var idx = new SortedSet<int> { 0, l.Length / 3, 2 * l.Length / 3, l.Length - 1 };
        foreach (int i in idx) WatchWrite(l[i]);
    }

    private void Dump()
    {
        lock (_lock)
        {
            Log($"--- dump: {_pos.Count} position, {_mat.Count} matrix candidates; player=({_px:F2},{_py:F2},{_pz:F2}) ---");
            foreach (var c in _pos.Take(200)) Log($"POS {Rel(c.Addr)} = ({c.Snap[0]:F3}, {c.Snap[1]:F3}, {c.Snap[2]:F3})");
            var f = new float[16];
            foreach (var c in _mat.Take(400))
            {
                if (!TryRead(c.Addr, f)) continue;
                float dx = f[12] - _px, dy = f[13] - _py, dz = f[14] - _pz;
                Log($"MAT {Rel(c.Addr)} r0=({f[0]:F2},{f[1]:F2},{f[2]:F2}) r1=({f[4]:F2},{f[5]:F2},{f[6]:F2}) r2=({f[8]:F2},{f[9]:F2},{f[10]:F2}) t=({f[12]:F2},{f[13]:F2},{f[14]:F2}) w=({f[3]:F1},{f[7]:F1},{f[11]:F1},{f[15]:F1}) dist={MathF.Sqrt(dx*dx+dy*dy+dz*dz):F1}");
            }
        }
        _status = "dumped to cameraprobe.log";
    }

    private void Run(string what, Action work)
    {
        if (_busy) return;
        _busy = true; _status = what + " running...";
        Task.Run(() =>
        {
            try { work(); _status = what + " done"; }
            catch (Exception ex) { _status = what + " failed: " + ex.Message; Log(_status); }
            finally { _busy = false; }
        });
    }

    // ── overlay ──────────────────────────────────────────────────────────────

    public void OnGui()
    {
        SpinTick();
        if (!_showWindow) return;
        DS1ImGui.SetNextWindowPos(10, 10, ImGuiCond.FirstUseEver);
        DS1ImGui.SetNextWindowSize(520, 460, ImGuiCond.FirstUseEver);
        DS1ImGui.SetNextWindowBgAlpha(0.85f);
        if (!DS1ImGui.Begin("Camera Probe", ref _showWindow)) { DS1ImGui.End(); return; }

        DS1ImGui.Text($"Player: ({_px:F2}, {_py:F2}, {_pz:F2})");
        if (DS1ImGui.Button("START (does everything, follow the prompt)", 0, 40)) AutoRun();
        DS1ImGui.PushStyleColor(ImGuiCol.Text, 1f, 0.9f, 0.2f, 1f);
        DS1ImGui.Text(_prompt.Length > 0 ? ">>> " + _prompt : "Press START");
        DS1ImGui.PopStyleColor();
        DS1ImGui.Separator();
        DS1ImGui.SetNextItemWidth(120);
        DS1ImGui.InputInt("mouse counts/poll", ref _mouseSpeed);
        DS1ImGui.SameLine();
        DS1ImGui.Checkbox("Esc first", ref _escFirst);
        DS1ImGui.SameLine();
        if (DS1ImGui.Button("Test: turn camera 2s")) Task.Run(() => { EscOnce(); Mouse(_mouseSpeed, 0); Thread.Sleep(2000); Mouse(0, 0); });
        DS1ImGui.Text(BindInput() ? $"mouse polls seen by hook: {_getCalls!()}" : "input hook missing (old dinput8.dll)");
        DS1ImGui.Separator();
        DS1ImGui.TextDisabled("Manual tools below (not needed)");
        DS1ImGui.Text("Status: " + _status);
        DS1ImGui.Separator();

        DS1ImGui.Text("Player position (3 floats == Reader X/Y/Z)");
        if (DS1ImGui.Button("Scan position")) ScanPosition();
        DS1ImGui.SameLine(); if (DS1ImGui.Button("Pos: keep changed")) Filter(false, true);
        DS1ImGui.SameLine(); if (DS1ImGui.Button("Pos: keep unchanged")) Filter(false, false);
        int np; lock (_lock) np = _pos.Count;
        DS1ImGui.Text($"  {np} candidate(s)");

        DS1ImGui.Separator();
        DS1ImGui.Text("Camera / rotation matrices (orthonormal 3x3 in 4-float rows)");
        if (DS1ImGui.Button("HEAD BONE: scan + filter + dump")) Task.Run(() => { ScanMatrices(); while (_busy) Thread.Sleep(50); FilterHeadBone(); Dump(); });
        if (DS1ImGui.Button("HEAD BONE: scan + watch writers")) Task.Run(() => { ScanMatrices(); while (_busy) Thread.Sleep(50); FilterHeadBone(); FilterUnitRows(); Dump(); WatchSpread(); });
        if (DS1ImGui.Button("HEAD PALETTE: scan + watch writers")) Task.Run(() => { ScanMatrices(); while (_busy) Thread.Sleep(50); FilterHeadBone(); FilterScaledRows(); Dump(); WatchSpread(); });
        if (DS1ImGui.Button("Scan matrices")) ScanMatrices();
        DS1ImGui.SameLine(); if (DS1ImGui.Button("Mat: keep changed")) Filter(true, true);
        DS1ImGui.SameLine(); if (DS1ImGui.Button("Mat: keep unchanged")) Filter(true, false);
        if (DS1ImGui.Button("Mat: keep near player (3-40)")) FilterNearPlayer();
        DS1ImGui.SameLine(); if (DS1ImGui.Button("WATCH WRITES (top group, 4 slots)")) WatchTopGroup();
        int nm; lock (_lock) nm = _mat.Count;
        DS1ImGui.Text($"  {nm} candidate(s)");
        DS1ImGui.TextDisabled("Tip: scan, then orbit the camera and 'keep changed'; stand still and 'keep unchanged'. Repeat.");

        DS1ImGui.Separator();
        if (DS1ImGui.Button("Dump candidates to log")) Dump();

        if (nm > 0)
        {
            DS1ImGui.Separator();
            DS1ImGui.Text("Live matrix candidates. Tick SPIN on one: if your VIEW turns by itself, that's the camera.");
            Cand[] list; lock (_lock) list = _mat.Take(60).ToArray();
            var f = new float[16];
            if (DS1ImGui.BeginChild("cands", 0, 240, true))
            {
                foreach (var c in list)
                {
                    if (!TryRead(c.Addr, f)) continue;
                    bool spin = _spin.Contains(c.Addr);
                    if (DS1ImGui.Checkbox($"SPIN##{(ulong)c.Addr:X}", ref spin)) { if (spin) _spin.Add(c.Addr); else _spin.Remove(c.Addr); }
                    DS1ImGui.SameLine();
                    DS1ImGui.Text($"{Rel(c.Addr)} fwd({f[8]:F2},{f[9]:F2},{f[10]:F2}) t({f[12]:F1},{f[13]:F1},{f[14]:F1})");
                }
                DS1ImGui.EndChild();
            }
            if (DS1ImGui.Button("Stop all spinning")) _spin.Clear();
        }
        if (np > 0 && np <= 12)
        {
            DS1ImGui.Separator();
            DS1ImGui.Text("Live position candidates");
            Cand[] list; lock (_lock) list = _pos.ToArray();
            var f = new float[3];
            foreach (var c in list)
                if (TryRead(c.Addr, f)) DS1ImGui.Text($"{Rel(c.Addr)}  ({f[0]:F2},{f[1]:F2},{f[2]:F2})");
        }
        DS1ImGui.End();
    }
}
