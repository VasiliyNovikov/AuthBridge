using System.CommandLine;
using AuthBridge.Common;
using Microsoft.UI.Xaml;

namespace AuthBridge.Host;

/// <summary>Exercises the real tray UI without a listener, SSH, user settings, or an updater process.</summary>
internal sealed class TrayDemo : ITrayUpdates
{
    public static Command CreateCommand()
    {
        var theme = new Option<ElementTheme>("--theme") { Description = "Preview Default (Windows), Dark, or Light." };
        var command = new Command("demo", "Show the Windows tray UI using sample connections and simulated updates.") { theme };
        command.SetAction((result, _) => RunAsync(result.GetValue(theme)));
        return command;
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
        using var tray = TrayIcon.Start(() => new TraySession(28561, () => sample, new TrayDemo(), demo: true, theme), done.SetResult);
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
