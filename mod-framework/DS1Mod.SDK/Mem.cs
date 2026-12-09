using System.Runtime.InteropServices;
using DS1Mod.Core.Memory;

namespace DS1Mod.SDK;

/// <summary>
/// Memory helpers for mods. The Safe* readers go through <c>ReadProcessMemory</c> on the current process, so a stale or garbage
/// pointer (a freed character slot, a torn-down manager) returns the default value instead of crashing the game.
/// Use them on anything you did not just verify; use <see cref="GameMemory.Read{T}"/> only for addresses you know are mapped.
/// </summary>
public static class Mem
{
    /// <summary>Base address of DarkSoulsRemastered.exe.</summary>
    public static nint Base => GameMemory.ModuleBase;

    /// <summary>Read <paramref name="n"/> bytes, or null when any part is unreadable.</summary>
    public static byte[]? SafeBytes(nint address, int n)
    {
        if (address == 0 || n <= 0) return null;
        var b = new byte[n];
        return ReadProcessMemory(GetCurrentProcess(), address, b, n, out nint got) && got == n ? b : null;
    }

    public static nint SafePtr(nint address) { var b = SafeBytes(address, 8); return b == null ? 0 : (nint)BitConverter.ToInt64(b); }
    public static int SafeInt(nint address, int fallback = 0) { var b = SafeBytes(address, 4); return b == null ? fallback : BitConverter.ToInt32(b); }
    public static float SafeFloat(nint address, float fallback = 0f) { var b = SafeBytes(address, 4); return b == null ? fallback : BitConverter.ToSingle(b); }
    public static byte SafeByte(nint address, byte fallback = 0) { var b = SafeBytes(address, 1); return b == null ? fallback : b[0]; }

    /// <summary>Follow a pointer chain: <c>[[address + o0] + o1] ...</c>; returns 0 as soon as a link is null or unreadable.</summary>
    public static nint Chain(nint address, params int[] offsets)
    {
        nint p = address;
        foreach (int o in offsets) { p = SafePtr(p + o); if (p == 0) return 0; }
        return p;
    }

    /// <summary>Write an unmanaged value to memory the caller knows is mapped and writable.</summary>
    public static void Write<T>(nint address, T value) where T : unmanaged => GameMemory.Write(address, value);

    /// <summary>Read an unmanaged value from memory the caller knows is mapped.</summary>
    public static T Read<T>(nint address) where T : unmanaged => GameMemory.Read<T>(address);

    [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(nint h, nint a, byte[] buf, nint n, out nint read);
    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
}
