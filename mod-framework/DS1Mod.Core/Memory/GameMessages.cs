using System.Runtime.InteropServices;
using System.Text;

namespace DS1Mod.Core.Memory;

/// <summary>
/// Shows arbitrary, fully dynamic text in the game's NATIVE message dialog.
///
/// How it works (no ImGui, no fake UI):
///   1. Patch time: the mod registers an FMG Event_text entry whose content is
///      a unique marker string followed by a large block of reserved padding,
///      and an EMEVD event that does WhenFlag(showFlag) → DisplayMessage(msgId)
///      → clear flag → restart. (See GamePatch.DefineMessageChannel.)
///   2. Runtime: the game loads that FMG blob into heap memory verbatim.
///      <see cref="Show"/> scans once for the UTF-16 marker bytes, caches every
///      occurrence (raw bnd cache + parsed repository copies), then writes the
///      desired text into the reserved buffer in place and pulses the flag.
///      The game's own dialog system renders it.
///
/// Reads are RPM-based (no TOCTOU faults); writes go through VirtualProtect
/// when the page isn't writable. Text longer than the reserved size is
/// truncated. Addresses are session-local and re-found per launch.
/// </summary>
public static class GameMessages
{
    private static GameTextChannel? _default;
    private static int _showFlagId;

    /// <summary>
    /// Wire the default dialog channel. Must match the values the mod's
    /// patcher passed to <c>DefineMessageChannel</c>. Call from OnLoad.
    /// </summary>
    public static void Configure(string marker, int reservedChars, int showFlagId)
    {
        _default    = new GameTextChannel(marker, reservedChars);
        _showFlagId = showFlagId;
    }

    /// <summary>
    /// Create an additional independent text channel (e.g. for a readable
    /// world message defined via <c>DefineWorldMessage</c>). Write to it with
    /// <see cref="GameTextChannel.Write"/> whenever the content changes.
    /// </summary>
    public static GameTextChannel CreateChannel(string marker, int reservedChars)
        => new(marker, reservedChars);

    /// <summary>
    /// Display <paramref name="text"/> in the native game dialog. Returns
    /// false when not configured or the FMG buffer isn't in memory yet
    /// (e.g. called before the title screen finishes loading the msgbnds).
    /// </summary>
    public static bool Show(string text, Action<string>? log = null)
    {
        if (_default == null || !_default.Write(text, log)) return false;

        // Pulse the flag; the EMEVD event displays the message and clears it.
        EventFlags.Set(_showFlagId, true);
        return true;
    }
}

/// <summary>
/// One rewritable FMG text buffer (identified by its unique marker). See
/// <see cref="GameMessages"/> for the mechanism description.
/// </summary>
public sealed class GameTextChannel
{
    private readonly string _marker;
    private readonly int _reservedChars;
    private List<nint>? _buffers;                 // null = not scanned yet

    internal GameTextChannel(string marker, int reservedChars)
    {
        _marker        = marker;
        _reservedChars = reservedChars;
    }

    /// <summary>
    /// Write <paramref name="text"/> into every in-memory copy of the buffer.
    /// Returns false when the FMG isn't loaded yet (retry later).
    /// </summary>
    public bool Write(string text, Action<string>? log = null)
    {
        if (string.IsNullOrEmpty(text)) return false;

        // First use: find every in-memory copy of the marker.
        if (_buffers == null)
        {
            _buffers = FindMarkerBuffers(_marker);
            log?.Invoke($"[GameMessages] '{_marker}' scan: {_buffers.Count} buffer(s) found.");
            if (_buffers.Count == 0) { _buffers = null; return false; }   // retry next call
        }

        // Truncate to the reserved space (minus the null terminator).
        if (text.Length > _reservedChars - 1)
            text = text[..(_reservedChars - 1)];
        byte[] payload = Encoding.Unicode.GetBytes(text + "\0");

        int written = 0;
        foreach (nint buf in _buffers)
        {
            if (WriteProtected(buf, payload)) written++;
        }
        if (written == 0) { _buffers = null; return false; }   // all copies gone — rescan next time
        return true;
    }

    // ── marker scan (RPM, committed private readable memory) ───────────────

    private static unsafe List<nint> FindMarkerBuffers(string marker)
    {
        var hits = new List<nint>();
        byte[] needle = Encoding.Unicode.GetBytes(marker);
        byte[] buffer = new byte[1 << 20];
        nint self = GetCurrentProcess();
        nint addr = 0x10000;

        while (hits.Count < 8 && VirtualQuery(addr, out MEMORY_BASIC_INFORMATION mbi, MbiSize) != 0)
        {
            nint regionEnd = mbi.BaseAddress + mbi.RegionSize;
            if (mbi.RegionSize <= 0) break;

            bool readable = mbi.State == MEM_COMMIT
                && mbi.Type == MEM_PRIVATE
                && (mbi.Protect & (PAGE_GUARD | PAGE_NOACCESS)) == 0;

            if (readable)
            {
                for (nint chunk = mbi.BaseAddress; chunk < regionEnd && hits.Count < 8; chunk += buffer.Length - needle.Length)
                {
                    nint len = nint.Min(buffer.Length, regionEnd - chunk);
                    bool ok;
                    fixed (byte* b = buffer)
                        ok = ReadProcessMemory(self, chunk, b, len, out _);
                    if (!ok) continue;

                    fixed (byte* b = buffer)
                    {
                        nint bufLo = (nint)b, bufHi = (nint)(b + buffer.Length);
                        int end = (int)len - needle.Length;
                        for (int i = 0; i <= end; i++)
                        {
                            if (b[i] != needle[0]) continue;
                            bool match = true;
                            for (int j = 1; j < needle.Length; j++)
                                if (b[i + j] != needle[j]) { match = false; break; }
                            if (!match) continue;
                            nint hit = chunk + i;
                            if (hit >= bufLo && hit < bufHi) continue;   // our own scan buffer
                            hits.Add(hit);
                            i += needle.Length - 1;
                        }
                    }
                }
            }
            addr = regionEnd;
        }

        // Zero the copy buffer so later scans can't find marker bytes in it.
        Array.Clear(buffer);
        return hits;
    }

    // ── protected write ─────────────────────────────────────────────────────

    private static unsafe bool WriteProtected(nint addr, byte[] payload)
    {
        if (VirtualQuery(addr, out MEMORY_BASIC_INFORMATION mbi, MbiSize) == 0
            || mbi.State != MEM_COMMIT) return false;

        bool writable = (mbi.Protect & (PAGE_READWRITE | PAGE_WRITECOPY | PAGE_EXECUTE_READWRITE)) != 0;
        uint oldProtect = 0;
        if (!writable && !VirtualProtect(addr, payload.Length, PAGE_READWRITE, out oldProtect))
            return false;

        bool ok;
        fixed (byte* p = payload)
            ok = WriteProcessMemory(GetCurrentProcess(), addr, p, payload.Length, out _);

        if (!writable) VirtualProtect(addr, payload.Length, oldProtect, out _);
        return ok;
    }

    // ── interop ─────────────────────────────────────────────────────────────

    private const uint MEM_COMMIT             = 0x1000;
    private const uint MEM_PRIVATE            = 0x20000;
    private const uint PAGE_NOACCESS          = 0x001;
    private const uint PAGE_GUARD             = 0x100;
    private const uint PAGE_READWRITE         = 0x04;
    private const uint PAGE_WRITECOPY         = 0x08;
    private const uint PAGE_EXECUTE_READWRITE = 0x40;

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_BASIC_INFORMATION
    {
        public nint BaseAddress;
        public nint AllocationBase;
        public uint AllocationProtect;
        public nint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    private static readonly nint MbiSize = Marshal.SizeOf<MEMORY_BASIC_INFORMATION>();

    [DllImport("kernel32.dll")]
    private static extern nint VirtualQuery(nint lpAddress, out MEMORY_BASIC_INFORMATION lpBuffer, nint dwLength);

    [DllImport("kernel32.dll")]
    private static extern bool VirtualProtect(nint lpAddress, nint dwSize, uint flNewProtect, out uint lpflOldProtect);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe bool ReadProcessMemory(nint hProcess, nint baseAddress, byte* buffer, nint size, out nint bytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe bool WriteProcessMemory(nint hProcess, nint baseAddress, byte* buffer, nint size, out nint bytesWritten);
}
