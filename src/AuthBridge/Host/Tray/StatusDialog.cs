using System.Collections.ObjectModel;
using System.ComponentModel;
using AuthBridge.Common;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace AuthBridge.Host;

public sealed partial class StatusDialog : Window
{
    private readonly ObservableCollection<TunnelRow> _rows = [];
    private readonly int _port;
    private readonly Func<MenuFlyout> _menu;

    internal StatusDialog(int port, ElementTheme theme, bool demo, Func<MenuFlyout> menu)
    {
        InitializeComponent();
        (_port, _menu) = (port, menu);
        Connections.ItemsSource = _rows;
        TrayDialog.Configure(this, Root, theme, 790, 490, showInSwitchers: demo);
        if (demo)
        {
            Title = "AuthBridge Demo";
            Footer.Text = "Demo data only. Right-click the AuthBridge Demo icon in the notification area to open this menu.";
            MenuButton.Loaded += (_, _) => DispatcherQueue.TryEnqueue(ShowMenu);
        }
        else
            Footer.Text = "Status refreshes every two seconds.";
    }

    internal void Update(PingResult status)
    {
        Identity.Text = $"AuthBridge {AppVersion.Release} on {status.Machine}  |  PID {status.Pid}  |  127.0.0.1:{_port}";
        var tunnels = status.Tunnels;
        var connections = tunnels.Length == 0 ? "No machines configured" : TrayNotification.Connections(tunnels);
        Summary.Text = $"{connections}  |  Active relay sessions: {status.Sessions}";
        UpdateBadge(TrayNotification.Color(tunnels));
        for (var i = 0; i < tunnels.Length; i++)
            UpdateRow(i, tunnels[i]);
        while (_rows.Count > tunnels.Length)
            _rows.RemoveAt(_rows.Count - 1);
    }

    private void UpdateRow(int index, TunnelStatus tunnel)
    {
        if (index == _rows.Count)
            _rows.Add(new TunnelRow(tunnel));
        else if (_rows[index].Name == tunnel.Name)
            _rows[index].Update(tunnel);
        else
            _rows[index] = new TunnelRow(tunnel);
    }

    private void UpdateBadge(uint color)
    {
        var dot = Windows.UI.Color.FromArgb(255, (byte)(color >> 16), (byte)(color >> 8), (byte)color);
        if (Badge.Fill is not SolidColorBrush brush || brush.Color != dot)
            Badge.Fill = new SolidColorBrush(dot);
    }

    private void OpenMenu(object sender, RoutedEventArgs args) => ShowMenu();
    private void ShowMenu() => _menu().ShowAt(MenuButton, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
    private void CloseWindow(object sender, RoutedEventArgs args) => Close();
}

public sealed partial class TunnelRow : INotifyPropertyChanged
{
    private TunnelStatus _tunnel;
    internal TunnelRow(TunnelStatus tunnel) => _tunnel = tunnel;
    public string Name => _tunnel.Name;
    public string State => _tunnel.State;
    public string Detail => _tunnel.Detail;
    public Visibility DetailVisibility => Detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public string Metadata => $"Since {_tunnel.Since.LocalDateTime:yyyy-MM-dd HH:mm:ss} (local)  |  Client: {(string.IsNullOrEmpty(_tunnel.Client) ? "not reported" : _tunnel.Client)}";
    public event PropertyChangedEventHandler? PropertyChanged;
    public override string ToString() => $"{Name}: {State}";

    internal void Update(TunnelStatus tunnel)
    {
        if (_tunnel == tunnel)
            return;
        _tunnel = tunnel;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}
