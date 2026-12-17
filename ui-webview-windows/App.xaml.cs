using System.Windows;
using XYVR.UI.Backend;

namespace XYVR.UI.WebviewUI;

public partial class App : Application
{
    public AppLifecycle Lifecycle { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        Lifecycle = new AppLifecycle(Current.Dispatcher.Invoke, async voidReturningFn => await Current.Dispatcher.InvokeAsync(voidReturningFn));
        Lifecycle.WhenApplicationStarts(e.Args);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (e.Cancel) return;
        
        // WPF answers WM_QUERYENDSESSION as soon as this returns, and only closes the windows later through a posted Shutdown(),
        // by which time Windows may already be killing the process. So we save and close here, before answering.
        // WPF shuts down the application even if the session end is cancelled afterwards, so the application doesn't stay half closed;
        // the window closing later will not close it a second time.
        (MainWindow as MainWindow)?.SaveAndCloseApplication();
    }
}
