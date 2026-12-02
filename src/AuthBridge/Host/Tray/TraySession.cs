using System.Diagnostics;
using AuthBridge.Common;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AuthBridge.Host;

internal sealed class TraySession : IDisposable
{
    private readonly int _port;
    private readonly Func<PingResult> _getStatus;
    private readonly ITrayUpdates _updates;
    private readonly bool _demo;
    private readonly ElementTheme _theme;
    private readonly StatusIcon _icon;
    private readonly DispatcherQueueTimer _timer;
    private StatusDialog? _status;
    private AboutDialog? _about;
    private bool _closed;

    public TrayControlWindow Control { get; }

    public TraySession(int port, Func<PingResult> getStatus, ITrayUpdates updates, bool demo = false, ElementTheme theme = ElementTheme.Default)
    {
        (_port, _getStatus, _updates, _demo, _theme) = (port, getStatus, updates, demo, theme);
        Control = new TrayControlWindow(updates, demo, theme);
        _icon = new StatusIcon(Control.Handle, demo ? "AuthBridge Demo" : "AuthBridge");
        Control.ExplorerRestarted += _icon.Restore;
        Control.MenuRequested += point => Control.ShowMenu(CreateMenu(), point);
        _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(2);
        _timer.Tick += (_, _) => Refresh();
    }

    public void Start()
    {
        Refresh();
        _timer.Start();
        if (_demo)
            ShowStatus();
    }

    private void Refresh()
    {
        _updates.Refresh();
        var snapshot = _getStatus();
        _icon.Show(snapshot.Tunnels);
        _status?.Update(snapshot);
    }

    private void ShowStatus()
    {
        if (_status is null)
        {
            _status = new StatusDialog(_port, _theme, _demo, CreateMenu);
            _status.Closed += (_, _) =>
            {
                _status = null;
                if (_demo && !_closed)
                    Control.PostClose();
            };
        }
        _status.Update(_getStatus());
        _status.Activate();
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

    private MenuFlyout CreateMenu() => TrayMenu.Create(_updates, ShowStatus, OpenLog, ShowAbout, () => Control.PostClose(), message =>
    {
        if (!_closed)
            _icon.Notify(message);
    });

    private void OpenLog()
    {
        if (_demo)
            _icon.Notify("Demo: lab-linux connected; build-agent is waiting for its network. No log was written.");
        else if (Log.FilePath is { } log)
            Process.Start(new ProcessStartInfo(log) { UseShellExecute = true })?.Dispose();
    }

    public void Dispose()
    {
        _closed = true;
        _timer.Stop();
        _status?.Close();
        _about?.Close();
        _icon.Dispose();
        Control.Dispose();
    }
}
