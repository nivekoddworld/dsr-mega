using System.Runtime.InteropServices;
using DS1Mod.Core.Memory;
using Iced.Intel;

namespace DS1Mod.Core.Native;

/// <summary>Where a hook's code runs relative to the instructions it displaces.</summary>
public enum HookPoint
{
    /// <summary>Before the displaced original instructions (arguments and registers are exactly as the game left them).</summary>
    Before,
    /// <summary>After the displaced original instructions, before execution continues at the next instruction.</summary>
    After,
}

/// <summary>A hook installed through <see cref="HookRegistry"/>. Dispose to remove it.</summary>
public sealed class HookHandle : IDisposable
{
    internal HookHandle(object owner, long rva, HookPoint point, Action<Assembler> emit)
    { Owner = owner; Rva = rva; Point = point; Emit = emit; }

    public object Owner { get; }
    public long Rva { get; }
    public HookPoint Point { get; }
    internal Action<Assembler> Emit { get; }
    public void Dispose() => HookRegistry.Remove(this);
}

/// <summary>
/// Chainable code hooks. Any number of mods can hook the same address: the target is patched once with a 6-byte
/// <c>jmp [rip+disp32]</c> through a pointer cell in a cave, and the cell points at a generated chain
/// (all Before bodies, the relocated original instructions, all After bodies, jump back). Adding or removing a hook assembles a
/// new chain and swaps the cell with one atomic 8-byte write, so a thread already running the old chain is never disturbed.
/// When the last hook on an address goes away the original bytes are restored.
/// Hook bodies must preserve every register and flag the original code relies on (see <see cref="CodeGen.EmitSafeCall"/>).
/// </summary>
public static unsafe class HookRegistry
{
    private const int JumpLen = 6;
    private static readonly object Gate = new();
    private static readonly Dictionary<long, Site> Sites = new();

    private sealed class Site
    {
        public long Rva; public nint Target; public int Len; public byte[] Orig = Array.Empty<byte>();
        public List<Instruction> Displaced = new(); public nint Cell; public bool Patched;
        public readonly List<HookHandle> Entries = new();
    }

    /// <summary>Install a hook at <c>exe + rva</c>. <paramref name="emit"/> is called each time the chain is rebuilt.</summary>
    public static HookHandle Install(object owner, long rva, Action<Assembler> emit, HookPoint point = HookPoint.Before)
    {
        lock (Gate)
        {
            if (!Sites.TryGetValue(rva, out var site)) { site = CreateSite(rva); Sites[rva] = site; }
            var handle = new HookHandle(owner, rva, point, emit);
            site.Entries.Add(handle);
            try { Rebuild(site); }
            catch { site.Entries.Remove(handle); if (site.Entries.Count == 0) Rebuild(site); throw; }
            return handle;
        }
    }

    /// <summary>Remove one hook (also what <see cref="HookHandle.Dispose"/> does).</summary>
    public static void Remove(HookHandle handle)
    {
        lock (Gate)
            if (Sites.TryGetValue(handle.Rva, out var site) && site.Entries.Remove(handle)) Rebuild(site);
    }

    /// <summary>Remove every hook owned by <paramref name="owner"/> (called when a mod unloads or hot-reloads).</summary>
    public static void ReleaseOwner(object owner)
    {
        lock (Gate)
            foreach (var site in Sites.Values.ToList())
                if (site.Entries.RemoveAll(e => ReferenceEquals(e.Owner, owner)) > 0) Rebuild(site);
    }

    /// <summary>Number of addresses currently hooked.</summary>
    public static int SiteCount { get { lock (Gate) return Sites.Count; } }

    private static Site CreateSite(long rva)
    {
        nint target = GameMemory.ModuleBase + (nint)rva;
        var code = new byte[32]; Marshal.Copy(target, code, 0, code.Length);
        var reader = new ByteArrayCodeReader(code);
        var decoder = Decoder.Create(64, reader); decoder.IP = (ulong)target;
        var site = new Site { Rva = rva, Target = target };
        int len = 0;
        while (len < JumpLen)
        {
            decoder.Decode(out Instruction ins);
            if (ins.IsInvalid) throw new InvalidOperationException($"hook at 0x{rva:X}: cannot decode instruction at +{len}");
            site.Displaced.Add(ins); len += ins.Length;
        }
        site.Len = len; site.Orig = code[..len];
        foreach (var other in Sites.Values)
            if (rva < other.Rva + other.Len && other.Rva < rva + len)
                throw new InvalidOperationException($"hook at 0x{rva:X} overlaps the displaced bytes of the hook at 0x{other.Rva:X}");
        site.Cell = CaveAllocator.Allocate(16);
        return site;
    }

    private static void Rebuild(Site s)
    {
        if (s.Entries.Count == 0)
        {
            if (s.Patched) WriteCode(s.Target, s.Orig);
            s.Patched = false; Sites.Remove(s.Rva);
            return;
        }
        void Chain(Assembler a)
        {
            foreach (var e in s.Entries) if (e.Point == HookPoint.Before) e.Emit(a);
            foreach (var ins in s.Displaced) a.AddInstruction(ins);
            foreach (var e in s.Entries) if (e.Point == HookPoint.After) e.Emit(a);
            a.jmp((ulong)(s.Target + s.Len));
        }
        nint chain = CodeGen.AssembleToCave(Chain, out _);
        Interlocked.Exchange(ref *(long*)s.Cell, (long)chain);
        if (!s.Patched)
        {
            long rel = (long)s.Cell - ((long)s.Target + JumpLen);
            if (rel < int.MinValue || rel > int.MaxValue) throw new InvalidOperationException("pointer cell is out of rel32 reach");
            var patch = new byte[s.Len]; Array.Fill(patch, (byte)0x90);
            patch[0] = 0xFF; patch[1] = 0x25; BitConverter.TryWriteBytes(patch.AsSpan(2), (int)rel);
            WriteCode(s.Target, patch);
            s.Patched = true;
        }
    }

    /// <summary>Write bytes into executable memory (protect, copy, restore, flush).</summary>
    internal static void WriteCode(nint address, byte[] bytes)
    {
        if (!VirtualProtect(address, (nuint)bytes.Length, 0x40, out uint old)) throw new InvalidOperationException("VirtualProtect failed");
        Marshal.Copy(bytes, 0, address, bytes.Length);
        VirtualProtect(address, (nuint)bytes.Length, old, out _);
        FlushInstructionCache(GetCurrentProcess(), address, (nuint)bytes.Length);
    }

    [DllImport("kernel32.dll")] private static extern bool VirtualProtect(nint addr, nuint size, uint prot, out uint old);
    [DllImport("kernel32.dll")] private static extern bool FlushInstructionCache(nint process, nint addr, nuint size);
    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
}
