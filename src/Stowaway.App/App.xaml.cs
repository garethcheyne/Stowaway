using System.Windows;

namespace Stowaway.App;

public partial class App : Application
{
    public static IpcClient Ipc { get; } = new IpcClient();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Fire up the connection in the background; reconnects forever on failure.
        _ = Ipc.StartAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Ipc.Stop();
        base.OnExit(e);
    }
}
