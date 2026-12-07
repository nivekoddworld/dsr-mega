using SoulsFormats;

namespace DS1Mod.Modding;

/// <summary>
/// Patch-time half of the dynamic native-message system (runtime half:
/// <c>DS1Mod.Core.Memory.GameMessages</c>).
///
/// Registers an FMG Event_text entry filled with a unique marker + reserved
/// padding, and an EMEVD event that displays it whenever a flag is pulsed.
/// At runtime the mod finds the marker in the loaded FMG memory, writes any
/// text into the reserved space, and sets the flag — the game's own dialog
/// renders fully dynamic content.
/// </summary>
public sealed class MessageChannelDef
{
    /// <summary>Event_text FMG id (allocate via IdSpaces.EventText).</summary>
    public required int MsgId { get; init; }

    /// <summary>Flag pulsed to show the message (allocate via EventFlags space).</summary>
    public required int ShowFlagId { get; init; }

    /// <summary>EMEVD event id (allocate via EmevdEvents space).</summary>
    public required int EventId { get; init; }

    /// <summary>
    /// Unique marker written at the start of the FMG entry. Must match the
    /// value passed to <c>GameMessages.Configure</c>. Make it unmistakable,
    /// e.g. "[[MYMOD-MSG-1]]".
    /// </summary>
    public required string Marker { get; init; }

    /// <summary>Total reserved characters (marker + padding). Caps runtime text length.</summary>
    public int ReservedChars { get; init; } = 600;

    /// <summary>
    /// EMEVD that hosts the display event. "common" works in every map;
    /// pass a map id to scope it to one map.
    /// </summary>
    public string EmevdMap { get; init; } = "common";

    /// <summary>
    /// True = modal generic dialog (2007:1) — multi-line, player-dismissed,
    /// re-showable. False = status text box (2007:3, short single-line text).
    /// (2007:4 DisplayMessage is unsuitable here: it renders single-line
    /// centered text that stacks/overlays on multi-line content and won't
    /// re-display the same message id.)
    /// </summary>
    public bool FullDialog { get; init; } = true;
}

/// <summary>
/// A readable world message with fully dynamic text — the NATIVE multi-line
/// path. Patch time: registers a Blood_writing FMG entry (marker + reserved
/// padding) and places an MSB Message event at a world position. The player
/// presses the action button on the glowing text and the game's own Briefing
/// window (FrpgMenuDlgBriefing — the scrollable tutorial popup) renders it.
/// Runtime: rewrite the buffer in place via <c>GameMessages.CreateChannel</c>
/// whenever the content changes; the window reads live FMG memory on open.
/// </summary>
public sealed class WorldMessageDef
{
    /// <summary>Blood_writing FMG id. Must fit in a short (MSB constraint); vanilla tops out at 9029.</summary>
    public required short MsgId { get; init; }

    /// <summary>Map that hosts the message.</summary>
    public required string Map { get; init; }

    public required System.Numerics.Vector3 Position { get; init; }

    /// <summary>Unique marker, must match the runtime channel. E.g. "[[MYMOD-TOME-1]]".</summary>
    public required string Marker { get; init; }

    /// <summary>Total reserved characters (marker + padding). Caps runtime text length.</summary>
    public int ReservedChars { get; init; } = 600;

    /// <summary>True = requires Seek Guidance to see (vanilla hint behavior).</summary>
    public bool Hidden { get; init; }
}

public static class MessageChannelExtensions
{
    /// <summary>Define the Blood_writing buffer entry and place the readable world message.</summary>
    public static void DefineWorldMessage(this GamePatch g, WorldMessageDef def)
    {
        if (def.Marker.Length >= def.ReservedChars)
            throw new ArgumentException("Marker must be shorter than ReservedChars.");

        string buffer = def.Marker + new string(' ', def.ReservedChars - def.Marker.Length);
        g.EditBnd3Glob("msg", "menu.msgbnd.dcx", bnd =>
            Texts.Set(bnd, Texts.BloodWriting, def.MsgId, buffer));

        g.EditMsb(def.Map, msb => msb.PlaceMessage(def.MsgId, def.Position, def.Hidden));
    }

    /// <summary>Define the FMG buffer entry and the flag-triggered display event.</summary>
    public static void DefineMessageChannel(this GamePatch g, MessageChannelDef def)
    {
        if (def.Marker.Length >= def.ReservedChars)
            throw new ArgumentException("Marker must be shorter than ReservedChars.");

        // The FMG entry: marker + spaces. The game loads this blob verbatim,
        // which is what makes the runtime in-place rewrite possible.
        string buffer = def.Marker + new string(' ', def.ReservedChars - def.Marker.Length);
        g.EditBnd3Glob("msg", "menu.msgbnd.dcx", bnd =>
            Texts.Set(bnd, Texts.EventText, def.MsgId, buffer));

        g.EditEmevd(def.EmevdMap, emevd =>
        {
            emevd.DefineEvent(def.EventId, EMEVD.Event.RestBehaviorType.Restart, ev =>
            {
                ev.WhenFlag(def.ShowFlagId, FlagState.On);
                if (def.FullDialog) ev.DisplayGenericDialog(def.MsgId);
                else                ev.DisplayStatusMessage(def.MsgId);
                ev.SetFlag(def.ShowFlagId, FlagState.Off)
                  .Restart();
            });
        });
    }
}
