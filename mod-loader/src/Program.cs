using System;
using System.Runtime.InteropServices;
using Avalonia;
using DarkSoulsModLoader.Cli;
using DarkSoulsModLoader.Services.Saves;

namespace DarkSoulsModLoader;

class Program
{
    /// <summary>The parsed command line (also read by the GUI when a launch was requested without --headless).</summary>
    public static CliOptions Options { get; private set; } = new();

    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();

    [STAThread]
    static int Main(string[] args)
    {
        Options = CliOptions.Parse(args);

        bool cli = args.Length > 0 && (Options.Headless || Options.IsAction || Options.Error != null);
        if (cli)
            return new CliRunner(Options).RunAsync().GetAwaiter().GetResult();

        // GUI mode: this is a console-subsystem exe (so CLI output and exit codes work), so drop the
        // console window that Windows attaches when started from Explorer.
        if (OperatingSystem.IsWindows() && args.Length == 0) FreeConsole();

        // Exactly one GUI instance owns save state. Started before the window so an early CLI
        // command waits for the owner instead of racing it.
        SaveOwnerHost.TryStart();

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return GuiExitCode;
    }

    /// <summary>Exit code for GUI runs that auto-launched from the command line.</summary>
    public static int GuiExitCode { get; set; }

    static AppBuilder BuildAvaloniaApp()
        => AppBuilder
            .Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
