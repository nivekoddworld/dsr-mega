using DS1Mod.Core.Memory;

namespace DS1Mod.Core.Native;

/// <summary>
/// Owner-tracked in-place byte patches (NOPs, replaced instructions). The original bytes are captured the first time an address is
/// patched and restored when the last owner lets go, so mods can patch and unpatch safely, including on hot-reload. When two owners
/// patch the same address the most recent one wins until it is released, then the earlier one is reapplied.
/// </summary>
public static class BytePatches
{
    private sealed class Entry { public object Owner = null!; public byte[] Bytes = null!; }
    private sealed class Cell { public byte[] Original = null!; public readonly List<Entry> Stack = new(); }

    private static readonly object Gate = new();
    private static readonly Dictionary<long, Cell> Cells = new();

    /// <summary>
    /// Patch <c>exe + rva</c>. When <paramref name="expected"/> is given the current bytes must equal it (or be what another owner
    /// already wrote) or the patch is refused and false is returned, so a wrong build is never corrupted.
    /// </summary>
    public static bool Apply(object owner, long rva, byte[] bytes, byte[]? expected = null)
    {
        lock (Gate)
        {
            nint addr = GameMemory.ModuleBase + (nint)rva;
            var current = Read(addr, bytes.Length);
            if (!Cells.TryGetValue(rva, out var cell))
            {
                if (expected != null && !current.AsSpan().SequenceEqual(expected)) return false;
                cell = new Cell { Original = current }; Cells[rva] = cell;
            }
            cell.Stack.RemoveAll(e => ReferenceEquals(e.Owner, owner));
            cell.Stack.Add(new Entry { Owner = owner, Bytes = bytes });
            HookRegistry.WriteCode(addr, bytes);
            return true;
        }
    }

    /// <summary>Undo this owner's patch at <paramref name="rva"/>.</summary>
    public static void Remove(object owner, long rva)
    {
        lock (Gate)
            if (Cells.TryGetValue(rva, out var cell)) { cell.Stack.RemoveAll(e => ReferenceEquals(e.Owner, owner)); Settle(rva, cell); }
    }

    /// <summary>Undo every patch owned by <paramref name="owner"/>.</summary>
    public static void ReleaseOwner(object owner)
    {
        lock (Gate)
            foreach (var kv in Cells.ToList()) { kv.Value.Stack.RemoveAll(e => ReferenceEquals(e.Owner, owner)); Settle(kv.Key, kv.Value); }
    }

    private static void Settle(long rva, Cell cell)
    {
        nint addr = GameMemory.ModuleBase + (nint)rva;
        if (cell.Stack.Count == 0) { HookRegistry.WriteCode(addr, cell.Original); Cells.Remove(rva); }
        else HookRegistry.WriteCode(addr, cell.Stack[^1].Bytes);
    }

    private static byte[] Read(nint addr, int n) { var b = new byte[n]; System.Runtime.InteropServices.Marshal.Copy(addr, b, 0, n); return b; }
}
