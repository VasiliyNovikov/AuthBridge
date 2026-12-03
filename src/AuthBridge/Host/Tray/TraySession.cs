using System.Diagnostics;
using AuthBridge.Common;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AuthBridge.Host;

internal sealed class TraySession : IAsyncDisposable
{
    private readonly int _port;
    private readonly Func<PingResult> _getStatus;
    private readonly ITrayUpdates _updates;
    private readonly ElementTheme _theme;
    private readonly StatusIcon _icon;
    private readonly DispatcherQueueTimer _timer;
    private StatusDialog? _status;
    private AboutDialog? _about;
    private bool _closed;

    public TrayControlWindow Control { get; }

    public TraySession(int port, Func<PingResult> getStatus, ITrayUpdates updates,
        ElementTheme theme = ElementTheme.Default, string name = TrayControlWindow.HelperName)
    {
        (_port, _getStatus, _updates, _theme) = (port, getStatus, updates, theme);
        Control = new TrayControlWindow(updates.TryRequestIdleRestart, theme, name);
        _icon = new StatusIcon(Control.Handle, name);
        Control.ExplorerRestarted += _icon.Restore;
        Control.MenuRequested += async point => await Control.ShowMenuAsync(CreateMenu(), point);
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(2);
        _timer.Tick += (_, _) => Refresh();
    }

    public void Start()
    {
        Refresh();
        _timer.Start();
    }

    private void Refresh()
    {
        _updates.Refresh();
        var snapshot = _getStatus();
        _icon.Show(snapshot.Tunnels);
        _status?.Update(snapshot);
    }

    internal StatusDialog ShowStatus()
    {
        if (_status is null)
        {
            _status = new StatusDialog(_port, _theme);
            _status.Closed += (_, _) => _status = null;
        }
        _status.Update(_getStatus());
        _status.Activate();
        return _status;
    }

    private void ShowAbout()
    {
        if (_about is null)
        {
            _about = new AboutDialog(_theme);
            _about.Closed += (_, _) => _about = null;
        }
        _about.Activate();
    }

    private MenuFlyout CreateMenu() => TrayMenu.Create(_updates, () => ShowStatus(), OpenLog, ShowAbout, () => Control.PostClose(), message =>
    {
        if (!_closed)
            _icon.Notify(message);
    });

    private void OpenLog()
    {
        if (Log.FilePath is { } log)
            Process.Start(new ProcessStartInfo(log) { UseShellExecute = true })?.Dispose();
        else
            _icon.Notify("No log is available for this session.");
    }

    public ValueTask DisposeAsync()
    {
        _closed = true;
        _timer.Stop();
        _status?.Close();
        _about?.Close();
        _icon.Dispose();
        return Control.DisposeAsync();
    }
}
