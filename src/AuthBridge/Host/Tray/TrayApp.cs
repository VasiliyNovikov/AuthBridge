using AuthBridge.Common;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace AuthBridge.Host;

public sealed partial class TrayApp : Application
{
    private readonly Action _launch;

    private TrayApp(Action launch)
    {
        _launch = launch;
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Log.Error(e.Exception, "tray action failed");
            e.Handled = Program.IsCommandError(e.Exception);
        };
    }

    internal static void Run(Action launch)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new TrayApp(launch);
        });
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args) => _launch();
}
