using System.Runtime.InteropServices;
using DS1Mod.Core.Memory;

namespace DS1Mod.Core;

/// <summary>
/// Opens the game's NATIVE Briefing window (FrpgMenuDlgBriefing) — the large,
/// scrollable multi-line text panel used for tutorials / world notices.
///
/// Reverse-engineered from DarkSoulsRemastered.exe: the script binding
/// "RequestOpenBriefingMsg" forwards to the real opener at RVA 0x71CF80, which
/// stages (msgId, flag, -1) into the MenuMan request block (+0x10C8) and fires
/// the window. Signature: RequestOpenBriefingMsg(int msgId, byte flag).
///
/// NOTE: WIP — still mapping which FMG the body reads from. <see cref="OpenRaw"/>
/// is exposed for that probe.
/// </summary>
public static class GameBriefing
{
    // Real opener: Open(int msgId /*rcx*/, int flag /*rdx*/, int arg3 /*r8*/).
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void OpenBriefingFn(int msgId, int flag, int arg3);
    private static OpenBriefingFn? _open;
    private const long OpenBriefingRva = 0x71CF80;

    /// <summary>
    /// Raw briefing open — stages <paramref name="msgId"/> and fires the window.
    /// <paramref name="flag"/> matches the binding's 2nd arg (purpose TBD).
    /// </summary>
    public static bool OpenRaw(int msgId, int flag = 0)
    {
        if (GameMemory.ModuleBase == 0) return false;
        _open ??= Marshal.GetDelegateForFunctionPointer<OpenBriefingFn>(
            GameMemory.ModuleBase + (nint)OpenBriefingRva);
        _open(msgId, flag, -1);   // arg3 = -1, as the binding passes
        return true;
    }
}
