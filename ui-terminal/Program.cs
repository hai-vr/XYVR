using System.Runtime.InteropServices;
using System.Text;
using XYVR.Core;
using XYVR.Scaffold;
using XYVR.UI.Backend;

namespace XYVR.UI.Terminal;

internal static class Program
{
    private const string Usage = """
                                 XYVR in the terminal.

                                 Usage: xyvr-cli [--savepath <folder>] [--no-mouse] [--censor | --censor-people]

                                   --savepath <folder>  Use another data folder than the default one.
                                   --no-mouse           Don't react to clicks, so the terminal can select text.
                                   --censor             Start with people and worlds hidden, to share the screen.
                                   --censor-people      Start with people hidden, but world names readable.
                                   --help               Show this text.

                                 Type /help once inside to see the commands.
                                 """;

    private static int Main(string[] args)
    {
        if (args.Any(a => a is "--help" or "-h"))
        {
            Console.WriteLine(Usage);
            return 0;
        }

        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("xyvr-cli is interactive: it needs to run in a terminal.");
            return 1;
        }

        Console.OutputEncoding = Encoding.UTF8;

        // The backend writes its log to the console, which would draw over the interface.
        // It also goes to Latest.log next to the executable, which is where to look when something fails.
        var originalError = Console.Error;
        Console.SetOut(TextWriter.Null);
        Console.SetError(TextWriter.Null);

        var appLifecycle = new AppLifecycle(action => action(), asyncFn => asyncFn());
        try
        {
            appLifecycle.WhenApplicationStarts(args);
        }
        catch (Exception e)
        {
            originalError.WriteLine(e is InvalidOperationException ? e.Message : e.ToString());
            if (e is InvalidOperationException) originalError.WriteLine("If the XYVR window is open, close it first, or point to another folder with --savepath.");
            return 1;
        }

        using var screen = new Screen();
        if (args.Contains("--no-mouse")) screen.Mouse = false;
        var tui = new Tui(appLifecycle, screen);
        if (args.Contains("--censor")) tui.Censor = CensorMode.Everything;
        else if (args.Contains("--censor-people")) tui.Censor = CensorMode.People;

        // Leave the terminal usable even when crashing.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            screen.Dispose();
            originalError.WriteLine(e.ExceptionObject);
        };
        using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, Quit);
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Quit);
        using var sighup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, Quit);
        // After being suspended with Ctrl+Z, the screen has to be set up again.
        using var sigcont = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGCONT, _ => tui.Resume());

        Exception? failure = null;
        try
        {
            Console.TreatControlCAsInput = true;
            screen.Enter();
            tui.Run();
        }
        catch (Exception e)
        {
            XYVRLogging.ErrorWriteLine(typeof(Program), e);
            failure = e;
        }

        screen.Dispose();
        if (failure != null) originalError.WriteLine(failure);

        originalError.WriteLine("Saving and closing XYVR…");
        try
        {
            // The backend can only close completely if it started completely.
            if (tui.BackendReady) appLifecycle.WhenApplicationCloses().Wait();
            else Scaffolding.CloseDatabase();
        }
        catch (Exception e)
        {
            originalError.WriteLine(e);
            return 1;
        }

        return failure == null ? 0 : 1;

        void Quit(PosixSignalContext context)
        {
            context.Cancel = true;
            tui.RequestQuit();
        }
    }
}
