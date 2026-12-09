namespace DS1Mod.Eval;

/// <summary>Helper functions compiled by Roslyn as the first submission of every session (script assemblies can only reference
/// non-collectible assemblies, so the helpers live in script source instead of a mod type). Uses AppDomain data slots set by EvalMod.</summary>
internal static class Prelude
{
    public const string Source = """"
var __out = (StringBuilder)AppDomain.CurrentDomain.GetData("ds1eval.out")!;
var __render = (Func<Func<object?>, object?>)AppDomain.CurrentDomain.GetData("ds1eval.render")!;
string ModsDir = (string)AppDomain.CurrentDomain.GetData("ds1eval.modsdir")!;

string Fmt(object? v) => v switch
{
    null => "null",
    string s => s,
    byte[] b => Convert.ToHexString(b),
    System.Collections.IEnumerable e => string.Join("\n", e.Cast<object?>().Take(500).Select(x => x?.ToString())),
    _ => v.ToString() ?? "",
};
void Print(object? o) => __out.AppendLine(Fmt(o));

nint Base => GameMemory.ModuleBase;
/// run on the render thread (where ImGui/D3D live) and wait for the result
T OnRender<T>(Func<T> f) => (T)__render(() => f())!;

// all access goes through ReadProcessMemory/WriteProcessMemory: a bad address returns false/zeros instead of killing the game
bool TryBytes(nint addr, int n, out byte[] b) { b = new byte[n]; return K32.ReadProcessMemory(K32.GetCurrentProcess(), addr, b, n, out nint got) && got == n; }
byte[] Bytes(nint addr, int n) { if (!TryBytes(addr, n, out var b)) throw new InvalidOperationException($"unreadable memory at 0x{(ulong)addr:X} (+{n})"); return b; }
T Read<T>(nint addr) where T : unmanaged { var b = Bytes(addr, System.Runtime.CompilerServices.Unsafe.SizeOf<T>()); return System.Runtime.CompilerServices.Unsafe.ReadUnaligned<T>(ref b[0]); }
void Write<T>(nint addr, T v) where T : unmanaged
{
    int n = System.Runtime.CompilerServices.Unsafe.SizeOf<T>(); var b = new byte[n]; System.Runtime.CompilerServices.Unsafe.WriteUnaligned(ref b[0], v);
    if (!K32.WriteProcessMemory(K32.GetCurrentProcess(), addr, b, n, out _)) throw new InvalidOperationException($"unwritable memory at 0x{(ulong)addr:X}");
}
string Hex(nint addr, int n) => Convert.ToHexString(Bytes(addr, n));
float[] Floats(nint addr, int n) { var b = Bytes(addr, n * 4); var f = new float[n]; Buffer.BlockCopy(b, 0, f, 0, n * 4); return f; }
string Rel(nint addr) { long r = (long)addr - (long)Base; return r >= 0 && r < 0x4000000 ? $"exe+0x{r:X}" : $"0x{(ulong)addr:X}"; }

nint PlayerChr => (nint)typeof(GameMemory).Assembly.GetType("DS1Mod.Core.GamePointers")!
    .GetProperty("PlayerChr", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
/// player position block: +0x04 angle (radians), +0x10 x, +0x14 y, +0x18 z
nint PosData()
{
    var asm = typeof(GameMemory).Assembly; var v = asm.GetType("DS1Mod.Core.DsrVersion")!;
    v.GetMethod("Ensure")!.Invoke(null, null);
    int boost = (int)v.GetProperty("ChrData1Boost1")!.GetValue(null)!;
    nint chr = PlayerChr; if (chr == 0) return 0;
    nint map = Read<nint>(chr + 0x48 + boost); return map == 0 ? 0 : Read<nint>(map + 0x28);
}

[StructLayout(LayoutKind.Sequential)] struct MBI { public nint Base, AllocBase; public uint AllocProt; public nint Size; public uint State, Protect, Type; }
static class K32
{
    [DllImport("kernel32.dll")] public static extern nint VirtualQuery(nint a, out MBI m, nint len);
    [DllImport("kernel32.dll")] public static extern bool ReadProcessMemory(nint h, nint a, byte[] buf, nint n, out nint read);
    [DllImport("kernel32.dll")] public static extern bool WriteProcessMemory(nint h, nint a, byte[] buf, nint n, out nint written);
    [DllImport("kernel32.dll")] public static extern nint GetCurrentProcess();
}

/// fn(baseAddress, buffer, length) for every committed readable region, 1 MiB chunks
void ForEachMemory(Action<nint, byte[], int> fn)
{
    nint a = 0x10000; var buf = new byte[1 << 20];
    while (K32.VirtualQuery(a, out var m, Marshal.SizeOf<MBI>()) != 0)
    {
        long end = (long)m.Base + (long)m.Size;
        if (m.State == 0x1000 && (m.Protect & 0x101) == 0 && (m.Protect & 0xFF) != 0)
            for (long p = (long)m.Base; p < end; p += buf.Length)
            {
                int len = (int)Math.Min(buf.Length, end - p);
                if (K32.ReadProcessMemory(K32.GetCurrentProcess(), (nint)p, buf, len, out nint got) && got > 0) fn((nint)p, buf, (int)got);
            }
        a = (nint)end; if ((long)a >= 0x7FFFFFFF0000) break;
    }
}

/// every address of a byte pattern; mask char '?' = wildcard, e.g. FindBytes(new byte[]{0x48,0x8B,0,0}, "..??")
List<nint> FindBytes(byte[] pat, string? mask = null)
{
    var res = new List<nint>();
    ForEachMemory((b0, buf, len) =>
    {
        for (int i = 0; i + pat.Length <= len; i++)
        {
            bool m = true;
            for (int j = 0; j < pat.Length && m; j++) if ((mask is null || mask[j] != '?') && buf[i + j] != pat[j]) m = false;
            if (m && res.Count < 100000) res.Add(b0 + i);
        }
    });
    return res;
}

/// 16-byte aligned 4x4 float blocks (row-major) for which pred(float[16]) is true
List<nint> FindMatrices(Func<float[], bool> pred)
{
    var res = new List<nint>(); var f = new float[16];
    ForEachMemory((b0, buf, len) =>
    {
        for (int i = 0; i + 64 <= len; i += 16)
        {
            Buffer.BlockCopy(buf, i, f, 0, 64);
            if (pred(f) && res.Count < 200000) res.Add(b0 + i);
        }
    });
    return res;
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int WatchFn(int slot, nint addr, int len);
/// hardware write watch (4 slots); hits are written to ds1mod.log with the writer's RIP, registers and callers
int Watch(int slot, nint addr, int len = 4)
{
    nint mod = System.Diagnostics.Process.GetCurrentProcess().Modules.Cast<System.Diagnostics.ProcessModule>().First(m => m.ModuleName.Equals("dinput8.dll", StringComparison.OrdinalIgnoreCase)).BaseAddress;
    return Marshal.GetDelegateForFunctionPointer<WatchFn>(NativeLibrary.GetExport(mod, "DS1Mod_WatchWrite"))(slot, addr, len);
}
void Unwatch(int slot) => Watch(slot, 0, 0);
"""";
}
