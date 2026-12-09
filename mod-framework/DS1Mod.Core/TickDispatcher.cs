using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DS1Mod.Core.Native;

namespace DS1Mod.Core;

/// <summary>
/// Optional interfaces for mods that want per-frame callbacks beyond the 2 Hz <see cref="IGameMod.OnTick"/>.
/// <see cref="DS1Mod.SDK.ModBase"/> implements both and the host subscribes a mod only for the loops it actually overrides.
/// </summary>
public interface ITickMod
{
    /// <summary>True when the mod wants <see cref="OnGameTick"/>.</summary>
    bool WantsGameTick { get; }
    /// <summary>True when the mod wants <see cref="OnRenderTick"/>.</summary>
    bool WantsRenderTick { get; }
    /// <summary>Runs on the game's main simulation thread once per player update (inside PlayerMoveInputUpdate, before it).</summary>
    void OnGameTick();
    /// <summary>Runs on the render thread once per presented frame, before the ImGui overlays.</summary>
    void OnRenderTick();
}

/// <summary>
/// Drives the two per-frame loops. The game-thread loop is a hook at the entry of <c>PlayerMoveInputUpdate</c> (exe+0x396860) that
/// calls into managed code; it is installed when the first mod subscribes and removed when the last one leaves. The render loop is
/// raised by the ImGui renderer from the Present hook. Subscriptions are per owner so a hot-reload or unload cleans up completely.
/// A throwing subscriber is isolated and never takes down the game or the other subscribers.
/// </summary>
public static unsafe class TickDispatcher
{
    /// <summary>exe+RVA of PlayerMoveInputUpdate (DSR 1.3.1). Runs on the main thread only while a player character exists.</summary>
    public const long GameTickRva = 0x396860;

    private static readonly object Gate = new();
    private static readonly Dictionary<object, (Action? Game, Action? Render)> Subs = new();
    private static volatile Action[] _game = Array.Empty<Action>();
    private static volatile Action[] _render = Array.Empty<Action>();
    private static HookHandle? _hook;
    private static readonly object HookOwner = new();

    /// <summary>Count of game-thread ticks delivered (diagnostics).</summary>
    public static long GameTicks;
    /// <summary>Count of render ticks delivered (diagnostics).</summary>
    public static long RenderTicks;

    /// <summary>Subscribe a mod to the loops it asked for. Replaces any earlier subscription of the same owner.</summary>
    public static void Register(object owner, ITickMod mod)
    {
        Subscribe(owner, mod.WantsGameTick ? mod.OnGameTick : null, mod.WantsRenderTick ? mod.OnRenderTick : null);
    }

    /// <summary>Subscribe callbacks for <paramref name="owner"/> (either may be null).</summary>
    public static void Subscribe(object owner, Action? onGameTick, Action? onRenderTick)
    {
        lock (Gate)
        {
            if (onGameTick == null && onRenderTick == null) Subs.Remove(owner);
            else Subs[owner] = (onGameTick, onRenderTick);
            Publish();
        }
    }

    /// <summary>Remove every subscription of <paramref name="owner"/>.</summary>
    public static void Unsubscribe(object owner)
    {
        lock (Gate) { if (Subs.Remove(owner)) Publish(); }
    }

    private static void Publish()
    {
        _game = Subs.Values.Where(s => s.Game != null).Select(s => s.Game!).ToArray();
        _render = Subs.Values.Where(s => s.Render != null).Select(s => s.Render!).ToArray();
        if (_game.Length > 0 && _hook == null)
            _hook = HookRegistry.Install(HookOwner, GameTickRva, a => CodeGen.EmitSafeCall(a, (nint)(delegate* unmanaged[Cdecl]<void>)&GameTickThunk));
        else if (_game.Length == 0 && _hook != null) { _hook.Dispose(); _hook = null; }
    }

    /// <summary>Raised by the ImGui renderer every presented frame (render thread).</summary>
    public static void RaiseRender()
    {
        RenderTicks++;
        foreach (var cb in _render) { try { cb(); } catch (Exception ex) { Console.Error.WriteLine($"[TickDispatcher] render tick threw: {ex.Message}"); } }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void GameTickThunk()
    {
        GameTicks++;
        foreach (var cb in _game) { try { cb(); } catch { /* isolate subscribers; never unwind into the game */ } }
    }
}
