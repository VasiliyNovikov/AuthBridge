using AuthBridge.Common;
using Microsoft.UI.Xaml;

namespace AuthBridge.Host;

internal sealed class TrayIcon(Thread thread, TrayControlWindow window) : IDisposable
{
    public static TrayIcon Start(Func<TraySession> create, Action exit)
    {
        var ready = new TaskCompletionSource<TrayControlWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                TrayApp.Run(() => Launch(create, ready));
            }
            catch (Exception e)
            {
                Log.Error(e, "tray icon failed");
                ready.TrySetException(e);
            }
            finally
            {
                exit();
            }
        }) { IsBackground = true, Name = "AuthBridge WinUI" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return new TrayIcon(thread, ready.Task.GetAwaiter().GetResult());
    }

    private static void Launch(Func<TraySession> create, TaskCompletionSource<TrayControlWindow> ready)
    {
        TraySession? session = null;
        void Stop()
        {
            session?.Dispose();
            Application.Current.Exit();
        }
        try
        {
            session = create();
            session.Control.CloseRequested += Stop;
            session.Start();
            ready.SetResult(session.Control);
        }
        catch (Exception e)
        {
            Log.Error(e, "could not initialize the tray");
            ready.TrySetException(e);
            Stop();
        }
    }

    public void Dispose()
    {
        window.PostClose();
        if (!thread.Join(TimeSpan.FromSeconds(5)))
            Log.Warn("tray thread did not stop within five seconds");
    }
}
