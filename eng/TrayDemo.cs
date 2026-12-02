using System.CommandLine;
using AuthBridge.Common;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace AuthBridge.Host;

/// <summary>Exercises the real tray UI without a listener, SSH, user settings, or an updater process.</summary>
internal sealed class TrayDemo : ITrayUpdates
{
    internal const string Name = "AuthBridge Demo";

    public static Task<int> Main(string[] args)
    {
        var theme = new Option<ElementTheme>("--theme") { Description = "Preview Default (Windows), Dark, or Light." };
        var command = new RootCommand("Preview the Windows tray with sample connections and simulated updates.") { theme };
        command.SetAction((result, _) => RunAsync(result.GetValue(theme)));
        return Program.RunAsync(() => Cli.InvokeAsync(command, args));
    }

    private static async Task<int> RunAsync(ElementTheme theme)
    {
        var now = DateTimeOffset.Now;
        var sample = new PingResult(Protocol.Version, 4242, 2, [
            new("lab-linux", TunnelStatus.Connected, "", now.AddHours(-2), "1.4.2"),
            new("staging-arm64", TunnelStatus.Connected, "", now.AddMinutes(-14), "1.4.2"),
            new("build-agent", TunnelStatus.Disconnected, "Network unavailable; waiting to reconnect.", now.AddMinutes(-3)),
        ], "demo-workstation");
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var tray = TrayIcon.Start(() =>
        {
            var session = new TraySession(28561, () => sample, new TrayDemo(), theme, Name);
            if (!DispatcherQueue.GetForCurrentThread().TryEnqueue(() => session.ShowStatus().Preview(session.Control)))
                throw new InvalidOperationException("Could not open the tray preview.");
            return session;
        }, done.SetResult);
        await done.Task;
        return 0;
    }

    public bool UpdateAutomatically { get; private set; }
    public string? AvailableVersion { get; private set; }
    public bool IsBusy => false;
    public void SetUpdateAutomatically(bool enabled) => UpdateAutomatically = enabled;

    public Task<string?> CheckOrUpdateAsync(string? displayedVersion)
    {
        AvailableVersion = displayedVersion is null ? "1.5.0" : null;
        return Task.FromResult<string?>(AvailableVersion is null ? "Demo: update simulated. No files were changed." : "Demo: version 1.5.0 is available.");
    }

    public void Refresh() { }
    public bool TryRequestIdleRestart(int updaterPid, Func<bool> postClose) => false;
}

public sealed partial class StatusDialog
{
    internal void Preview(TrayControlWindow control)
    {
        Title = TrayDemo.Name;
        AppWindow.IsShownInSwitchers = true;
        Footer.Text = "Demo data only. Right-click the AuthBridge Demo icon in the notification area to open this menu.";
        Closed += (_, _) => control.PostClose();
        if (MenuButton.IsLoaded)
            ShowMenu();
        else
            MenuButton.Loaded += (_, _) => DispatcherQueue.TryEnqueue(ShowMenu);
    }
}
