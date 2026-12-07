using DS1Mod.Core.Memory;

namespace DS1Mod.Core;

/// <summary>
/// Shows the game's native empty-shop window (a large centred message box with a
/// single OK button) carrying custom body text.
///
/// Reverse-engineered: when the shop UI (MM2 phase +0x05C) opens with no wares
/// bound, it displays Dialogue FMG entry 30006 ("No items to purchase"). We
/// overwrite that string in process memory (no disk patch) before opening, so the
/// box shows whatever we want. Body length is capped at <see cref="MaxLength"/>
/// (the vanilla string's length) because we overwrite it in place.
/// </summary>
public static class GameShop
{
    private const string MsgVanilla = "No items to purchase";   // Dialogue:30006
    private static GameTextChannel? _msg;

    /// <summary>Maximum body length (chars) for <see cref="ShowMessage"/>.</summary>
    public static int MaxLength => MsgVanilla.Length;

    /// <summary>
    /// Open the shop message window showing <paramref name="body"/> (truncated to
    /// <see cref="MaxLength"/>). Returns false if the game isn't ready.
    /// </summary>
    public static bool ShowMessage(string body)
    {
        if (GameMemory.ModuleBase == 0 || string.IsNullOrEmpty(body)) return false;
        _msg ??= GameMessages.CreateChannel(MsgVanilla, MsgVanilla.Length + 1);
        if (body.Length > MaxLength) body = body[..MaxLength];
        if (!_msg.Write(body)) return false;
        return GameUI.OpenShop();
    }
}
