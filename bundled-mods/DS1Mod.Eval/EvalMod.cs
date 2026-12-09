using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using DS1Mod.Core;
using DS1Mod.Core.ImGui;
using DS1Mod.Core.Memory;
using DS1Mod.SDK;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;

namespace DS1Mod.Eval;

/// <summary>
/// In-game C# REPL for agents. Listens on 127.0.0.1:47600; a client sends C# source (UTF-8) and half-closes the
/// socket, the mod compiles it with Roslyn, runs it inside the game process and replies with Print() output plus the
/// value of the last expression (or the exception / compile errors). Variables persist between calls ("#reset" clears).
/// Prefix a request with "//render" to run it on the render thread (next frame) instead of a worker thread.
/// Client: tools/ds1eval.py. LOCALHOST ONLY, dev tool: anything that can reach the port can run code in the game.
/// </summary>
public sealed class EvalMod : ModBase, IGuiMod
{
    public override string Name    => "Eval";
    public override string Version => "0.1.0";
    public override string Author  => "DS1MegaRando";

    public const int Port = 47600;
    private TcpListener? _listener;
    private volatile bool _stop;
    private readonly object _runLock = new();
    private ScriptState<object>? _state;
    private ScriptOptions? _opts;
    private readonly StringBuilder _out = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _renderQueue = new();
    private IModContext? _ctx;

    public override void OnLoad(IModContext ctx)
    {
        _ctx = ctx;
        AppDomain.CurrentDomain.SetData("ds1eval.out", _out);
        AppDomain.CurrentDomain.SetData("ds1eval.render", new Func<Func<object?>, object?>(f => RunOnRender(f)));
        AppDomain.CurrentDomain.SetData("ds1eval.modsdir", ctx.ModsDir);
        _listener = new TcpListener(IPAddress.Loopback, Port);
        _listener.Start();
        new Thread(Serve) { IsBackground = true, Name = "DS1Eval" }.Start();
        Console.WriteLine($"[Eval] listening on 127.0.0.1:{Port}");
    }

    public override void OnUnload()
    {
        _stop = true;
        try { _listener?.Stop(); } catch { }
        _state = null; _opts = null;
    }

    public override void OnTick() { }

    public void OnGui()
    {
        int n = 0;
        while (n++ < 16 && _renderQueue.TryDequeue(out var a)) { try { a(); } catch (Exception ex) { Console.WriteLine("[Eval] render action: " + ex.Message); } }
    }

    private T RunOnRender<T>(Func<T> f)
    {
        T result = default!; Exception? err = null; using var done = new ManualResetEventSlim();
        _renderQueue.Enqueue(() => { try { result = f(); } catch (Exception e) { err = e; } finally { done.Set(); } });
        if (!done.Wait(10000)) throw new TimeoutException("render thread did not run the action within 10s");
        if (err is not null) throw new Exception(err.Message, err);
        return result;
    }

    private void Serve()
    {
        while (!_stop)
        {
            try
            {
                using var c = _listener!.AcceptTcpClient();
                c.ReceiveTimeout = 5000;
                using var s = c.GetStream();
                var ms = new MemoryStream(); var buf = new byte[8192]; int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                string reply = Handle(Encoding.UTF8.GetString(ms.ToArray()));
                var bytes = Encoding.UTF8.GetBytes(reply);
                s.Write(bytes, 0, bytes.Length);
            }
            catch (Exception) when (_stop) { }
            catch (Exception ex) { Console.WriteLine("[Eval] " + ex.Message); }
        }
    }

    private ScriptOptions Options()
    {
        if (_opts is not null) return _opts;
        var refs = new List<MetadataReference>();
        string? tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        foreach (string p in (tpa ?? "").Split(Path.PathSeparator))
        {
            string f = Path.GetFileName(p);
            if (f.StartsWith("System.") || f.StartsWith("Microsoft.CSharp") || f == "netstandard.dll" || f == "mscorlib.dll")
                refs.Add(MetadataReference.CreateFromFile(p));
        }
        foreach (var a in new[] { typeof(GameMemory).Assembly, typeof(ModBase).Assembly, typeof(Iced.Intel.Assembler).Assembly })
            if (!string.IsNullOrEmpty(a.Location)) refs.Add(MetadataReference.CreateFromFile(a.Location));
        _opts = ScriptOptions.Default.WithReferences(refs).WithAllowUnsafe(true)
            .WithImports("System", "System.IO", "System.Linq", "System.Collections.Generic", "System.Text", "System.Runtime.InteropServices", "DS1Mod.Core", "DS1Mod.Core.Memory", "DS1Mod.Core.Native");
        return _opts;
    }

    private string Handle(string code)
    {
        lock (_runLock)
        {
            _out.Clear();
            try
            {
                if (code.Trim() == "#reset") { _state = null; return "state reset"; }
                bool render = code.TrimStart().StartsWith("//render");
                object? value = null;
                Func<object?> run = () =>
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                    if (_state is null)
                    {
                        var loader = new Microsoft.CodeAnalysis.Scripting.Hosting.InteractiveAssemblyLoader();
                        loader.RegisterDependency(typeof(GameMemory).Assembly);   // share the game's already-initialised Core, not a fresh copy
                        loader.RegisterDependency(typeof(ModBase).Assembly);
                        _state = CSharpScript.Create(Prelude.Source, Options(), null, loader).RunAsync(null, cts.Token).GetAwaiter().GetResult();
                    }
                    var t = _state.ContinueWithAsync(code, Options(), cts.Token);
                    _state = t.GetAwaiter().GetResult();
                    return _state.ReturnValue;
                };
                value = render ? RunOnRender(run) : run();
                var sb = new StringBuilder(_out.ToString());
                if (value is not null) sb.AppendLine(Fmt(value));
                return sb.ToString().TrimEnd() + "\n";
            }
            catch (CompilationErrorException ce) { return _out + "COMPILE ERROR:\n" + string.Join("\n", ce.Diagnostics) + "\n"; }
            catch (Exception ex) { return _out + "EXCEPTION: " + (ex.InnerException ?? ex) + "\n"; }
        }
    }

    internal static string Fmt(object v) => v switch
    {
        string s => s,
        byte[] b => Convert.ToHexString(b),
        System.Collections.IEnumerable e => string.Join("\n", e.Cast<object?>().Take(500).Select(x => x?.ToString())),
        _ => v.ToString() ?? "",
    };
}

