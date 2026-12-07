using System.Runtime.InteropServices;
using DS1Mod.Core.Memory;

namespace DS1Mod.Core;

/// <summary>Button layout for <see cref="GameDialog.Show"/>.</summary>
public enum DialogButtons
{
    /// <summary>Two buttons: YES / NO.</summary>
    YesNo,
    /// <summary>Two buttons: OK / CANCEL.</summary>
    OkCancel,
    /// <summary>Single button: OK (dismiss-only).</summary>
    Ok,
}

/// <summary>
/// Which button the player chose. Values map to the engine's dialog result
/// field (param+0x38); <see cref="None"/> means dismissed without a choice.
/// </summary>
public enum DialogResult
{
    None = -1,
    /// <summary>Left button (YES / OK).</summary>
    Yes = 1,
    /// <summary>Right button (NO / CANCEL).</summary>
    No = 0,
}

/// <summary>
/// Shows the game's NATIVE generic dialog (FrpgMenuDlgGeneral) with custom body
/// text, driven entirely from C#.
///
/// How it works (reverse-engineered from DarkSoulsRemastered.exe):
///   * The engine exposes <c>ShowGenDialog(int messageId, int type, int buttonType)</c>
///     as a script binding; the real implementation is at module RVA 0x71BD30.
///     It opens the dialog and reads its BODY text from the Event_text FMG
///     (MsgRepository category 30 == menu.msgbnd FMG id 30 == Event_text).
///   * To supply arbitrary body text we overwrite an existing Event_text entry
///     in process memory (id 140147 — a Gravelord network message never shown in
///     solo play). This is a pure in-memory write — NO menu.msgbnd disk patch,
///     which is important because inserting/patching the loaded msgbnd crashes
///     the game at load.
///
/// Body text is limited to <see cref="MaxBodyLength"/> characters (the length of
/// the hijacked vanilla string — we overwrite it in place so we cannot exceed
/// its buffer). For longer / multi-line content use the Briefing window.
/// </summary>
public static class GameDialog
{
    // ShowGenDialog(int messageId, int type, int buttonType) -> bool.
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte ShowGenDialogFn(int messageId, int type, int buttonType);
    private static ShowGenDialogFn? _showGenDialog;
    private const long ShowGenDialogRva = 0x71BD30;

    // IsShowMenu_GenDialog() -> byte (non-zero while the dialog is on screen).
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte IsShowingFn();
    private static IsShowingFn? _isShowing;
    private const long IsShowingRva = 0x4AC5F0;

    // Result field: [[ModuleBase + 0x1C88D98] + 0xA38] + 0x38 (param->buttonResult).
    private const long ManagerGlobalRva = 0x1C88D98;
    private const int  ParamOffset      = 0xA38;
    private const int  ResultOffset     = 0x38;

    // Hijacked Event_text body slot (Gravelord network message; never seen solo).
    private const int    BodyMsgId   = 140147;
    private const string BodyVanilla = "Gravelord Servant has challenged area boss. Returning to your world.";
    private static GameTextChannel? _bodyChannel;

    /// <summary>Maximum body length (chars) supported by <see cref="Show"/>.</summary>
    public static int MaxBodyLength => BodyVanilla.Length;

    /// <summary>
    /// Open a native dialog whose body shows <paramref name="body"/> (truncated
    /// to <see cref="MaxBodyLength"/>). Returns false if the game isn't ready
    /// (module not resolved, or the body FMG buffer not in memory yet).
    /// </summary>
    public static bool Show(string body, DialogButtons buttons = DialogButtons.YesNo)
    {
        if (GameMemory.ModuleBase == 0 || string.IsNullOrEmpty(body)) return false;

        _bodyChannel ??= GameMessages.CreateChannel(BodyVanilla, BodyVanilla.Length + 1);
        if (body.Length > MaxBodyLength) body = body[..MaxBodyLength];
        if (!_bodyChannel.Write(body)) return false;   // FMG not loaded yet — retry later

        var (type, btn) = Map(buttons);
        _showGenDialog ??= Marshal.GetDelegateForFunctionPointer<ShowGenDialogFn>(
            GameMemory.ModuleBase + (nint)ShowGenDialogRva);
        _showGenDialog(BodyMsgId, type, btn);
        return true;
    }

    /// <summary>
    /// Open a dialog and invoke <paramref name="onResult"/> once the player picks
    /// a button (or dismisses it). The callback fires from the framework poll
    /// loop (~500 ms granularity). Returns false if the dialog couldn't open.
    /// </summary>
    public static bool Show(string body, DialogButtons buttons, Action<DialogResult> onResult)
    {
        if (!Show(body, buttons)) return false;
        _pending   = onResult;
        _pollState = PollState.WaitOpen;
        return true;
    }

    /// <summary>True while the native generic dialog is on screen.</summary>
    public static bool IsShowing()
    {
        if (GameMemory.ModuleBase == 0) return false;
        _isShowing ??= Marshal.GetDelegateForFunctionPointer<IsShowingFn>(
            GameMemory.ModuleBase + (nint)IsShowingRva);
        return _isShowing() != 0;
    }

    /// <summary>The player's last choice (valid after the dialog closes).</summary>
    public static DialogResult ReadResult()
    {
        if (GameMemory.ModuleBase == 0) return DialogResult.None;
        nint mgr = GameMemory.Read<nint>(GameMemory.ModuleBase + (nint)ManagerGlobalRva);
        if (mgr == 0) return DialogResult.None;
        nint param = GameMemory.Read<nint>(mgr + ParamOffset);
        if (param == 0) return DialogResult.None;
        return (DialogResult)GameMemory.Read<int>(param + ResultOffset);
    }

    // ── result polling (driven by the framework EventPump) ────────────────────
    private enum PollState { Idle, WaitOpen, Open }
    private static PollState _pollState;
    private static Action<DialogResult>? _pending;

    /// <summary>
    /// Drives the result callback. Called once per framework poll cycle; detects
    /// the dialog opening then closing and reports the chosen button.
    /// </summary>
    public static void Poll()
    {
        if (_pending == null) return;
        bool showing = IsShowing();
        switch (_pollState)
        {
            case PollState.WaitOpen:
                if (showing) _pollState = PollState.Open;
                break;
            case PollState.Open:
                if (!showing)
                {
                    var cb = _pending;
                    _pending = null;
                    _pollState = PollState.Idle;
                    cb!(ReadResult());
                }
                break;
        }
    }

    private static (int type, int btn) Map(DialogButtons b) => b switch
    {
        DialogButtons.YesNo    => (0, 2),   // config 8, YES / NO
        DialogButtons.OkCancel => (1, 2),   // config 8, OK / CANCEL
        DialogButtons.Ok       => (1, 1),   // config 7, single OK (dismiss)
        _                      => (0, 2),
    };
}
