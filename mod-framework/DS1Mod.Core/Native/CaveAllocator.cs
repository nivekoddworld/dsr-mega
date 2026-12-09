using System.Runtime.InteropServices;
using DS1Mod.Core.Memory;

namespace DS1Mod.Core.Native;

/// <summary>
/// Process-wide pool of RWX memory placed within +-2 GB of DarkSoulsRemastered.exe, so generated code can reach the exe with
/// rel32 jumps and rip-relative operands. Memory comes in 64 KB slabs (the allocation granularity) that are sub-allocated with a
/// thread-safe bump pointer in 16-byte aligned blocks, so every mod shares the same address space without colliding.
/// Blocks are never returned: freeing code that another thread may still be executing is unsafe, and the volumes involved are tiny.
/// </summary>
public static class CaveAllocator
{
    public const int SlabSize = 0x10000;
    private const long Reach = 0x7FFF0000L; // keep a safety margin under 2 GB

    private static readonly object Gate = new();
    private static readonly List<Slab> Slabs = new();

    private sealed class Slab { public nint Base; public int Used; }

    /// <summary>Total bytes handed out so far (diagnostics).</summary>
    public static int BytesAllocated { get { lock (Gate) return Slabs.Sum(s => s.Used); } }
    public static int SlabCount { get { lock (Gate) return Slabs.Count; } }

    /// <summary>Allocate <paramref name="size"/> bytes (16-byte aligned) of RWX memory reachable from anywhere in the exe image.</summary>
    public static nint Allocate(int size)
    {
        if (size <= 0 || size > SlabSize) throw new ArgumentOutOfRangeException(nameof(size));
        size = (size + 15) & ~15;
        lock (Gate)
        {
            foreach (var s in Slabs)
                if (s.Used + size <= SlabSize) { nint p = s.Base + s.Used; s.Used += size; return p; }
            var slab = NewSlab();
            slab.Used = size;
            Slabs.Add(slab);
            return slab.Base;
        }
    }

    /// <summary>True when <paramref name="address"/> lies inside a slab handed out by this allocator.</summary>
    public static bool Owns(nint address)
    {
        lock (Gate) return Slabs.Any(s => address >= s.Base && address < s.Base + SlabSize);
    }

    private static Slab NewSlab()
    {
        nint modBase = GameMemory.ModuleBase, modSize = GameMemory.ModuleSize;
        if (modBase == 0 || modSize == 0) throw new InvalidOperationException("GameMemory is not initialised");
        long lo = (long)modBase + (long)modSize - Reach; // the slab must be within reach of every byte of the image
        long hi = (long)modBase + Reach;
        // Walk the free regions below the image first (closest first), then above it.
        foreach (long start in new[] { (long)modBase - SlabSize, (long)modBase + (long)modSize })
        {
            bool down = start < (long)modBase;
            long addr = start & ~(long)(SlabSize - 1);
            for (int tries = 0; tries < 200000 && addr >= Math.Max(lo, 0x10000) && addr + SlabSize <= hi; tries++)
            {
                if (VirtualQuery((nint)addr, out var mbi, (nint)Marshal.SizeOf<MEMORY_BASIC_INFORMATION>()) == 0) break;
                long regionBase = (long)mbi.BaseAddress, regionEnd = regionBase + (long)mbi.RegionSize;
                if (mbi.State == MEM_FREE)
                {
                    // largest 64 KB aligned candidate inside this free region, on the side nearest to the image
                    long cand = down ? ((regionEnd - SlabSize) & ~(long)(SlabSize - 1)) : ((regionBase + SlabSize - 1) & ~(long)(SlabSize - 1));
                    if (cand >= regionBase && cand + SlabSize <= regionEnd && cand >= lo && cand + SlabSize <= hi)
                    {
                        nint p = VirtualAlloc((nint)cand, SlabSize, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);
                        if (p != 0) return new Slab { Base = p };
                    }
                }
                addr = down ? ((regionBase - 1) & ~(long)(SlabSize - 1)) : ((regionEnd + SlabSize - 1) & ~(long)(SlabSize - 1));
            }
        }
        throw new OutOfMemoryException("no free 64 KB region within 2 GB of the game image");
    }

    private const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_FREE = 0x10000, PAGE_EXECUTE_READWRITE = 0x40;

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_BASIC_INFORMATION
    {
        public nint BaseAddress, AllocationBase; public uint AllocationProtect, __pad1;
        public nint RegionSize; public uint State, Protect, Type, __pad2;
    }

    [DllImport("kernel32.dll")] private static extern nint VirtualAlloc(nint addr, nuint size, uint type, uint protect);
    [DllImport("kernel32.dll")] private static extern nint VirtualQuery(nint addr, out MEMORY_BASIC_INFORMATION mbi, nint len);
}
