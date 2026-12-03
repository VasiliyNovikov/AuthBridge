#if WINDOWS
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
#endif
using AuthBridge.Common;
using AuthBridge.Host;
using static AuthBridge.Tests.TestSupport;

namespace AuthBridge.Tests;

[TestClass]
public sealed class TrayTests
{
    [TestMethod]
    public void MixedTunnelStatesUseThePartialConnectionColorAndListEachMachine()
    {
        var online = new TunnelStatus("dev", "connected", "", DateTimeOffset.UtcNow);
        var offline = online with { Name = "build", State = "disconnected" };
        var status = TrayNotification.Describe([online, offline]);
        Assert.AreEqual(("AuthBridge: 1/2 connected\ndev: connected\nbuild: disconnected", 0xD29922u), status);
    }

    [TestMethod]
    public void LongTooltipNeverSplitsASupplementaryCharacter()
    {
        const string prefix = "AuthBridge: 1/1 connected\n";
        var name = new string('a', 123 - prefix.Length) + "\U0001F4BB";
        var (tip, _) = TrayNotification.Describe([new TunnelStatus(name, "connected", "", DateTimeOffset.UtcNow)]);
        Assert.AreEqual(prefix + name[..^2] + "...", tip);
        Assert.IsTrue(tip.Length <= 127);
    }

#if WINDOWS
    // WinUI supports one Application per process. All UI cases share its STA dispatcher.
    private static readonly TaskCompletionSource<DispatcherQueue> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Thread? _ui;
    private static Window? _lifetime;

    [ClassInitialize]
    public static void StartWinUI(TestContext context)
    {
        _ui = new Thread(() =>
        {
            try
            {
                TrayApp.Run(() =>
                {
                    _lifetime = new Window();
                    Ready.SetResult(_lifetime.DispatcherQueue);
                });
            }
            catch (Exception e)
            {
                Ready.TrySetException(e);
            }
        }) { IsBackground = true };
        _ui.SetApartmentState(ApartmentState.STA);
        _ui.Start();
    }

    [ClassCleanup]
    public static async Task StopWinUI()
    {
        await OnUI(() =>
        {
            _lifetime!.Close();
            Application.Current.Exit();
            return Task.CompletedTask;
        });
        Assert.IsTrue(_ui!.Join(TimeSpan.FromSeconds(10)));
    }

    private static async Task OnUI(Func<Task> test)
    {
        var queue = await Ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.IsTrue(queue.TryEnqueue(async () =>
        {
            try { await test(); done.SetResult(); }
            catch (Exception e) { done.SetException(e); }
        }));
        await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    [TestMethod]
    public Task MenuChecksOnDemandAndInstallsOnlyTheDisplayedOffer() => OnUI(async () =>
    {
        using var directory = new TempDirectory("authbridge-menu-");
        var settings = NewSettings(Path.Combine(directory.FullName, "config.json"));
        string? latest = "1.0";
        var releases = new UpdateCheck(_ => latest is null ? Task.FromException<string>(new HttpRequestException("offline")) : Task.FromResult(latest), "1.0");
        await using var helper = NewHelper();
        var launches = new List<bool>();
        using var updates = new TrayUpdater(settings, releases, helper, automatic => { launches.Add(automatic); return Process.GetCurrentProcess(); });
        var messages = new List<string>();
        MenuFlyout Open() => TrayMenu.Create(updates, () => { }, () => { }, () => { }, () => { }, messages.Add);
        MenuFlyoutItem Item(string text) => Open().Items.OfType<MenuFlyoutItem>().Single(i => i.Text == text);
        static async Task Click(MenuFlyoutItem item)
        {
            ((IInvokeProvider)new MenuFlyoutItemAutomationPeer(item)).Invoke();
            await Task.Yield();
        }
        var now = DateTime.UtcNow;
        await releases.RefreshAsync(now);
        settings.SetUpdateAutomatically(true);
        var automatic = (ToggleMenuFlyoutItem)Item("Auto-update");
        var update = Item("Check for updates");
        Assert.IsTrue(update.IsEnabled);
        Assert.IsTrue(automatic.IsChecked);

        await Click(update);
        StringAssert.Contains(messages[^1], "up to date");
        latest = null;
        await Click(update);
        StringAssert.Contains(messages[^1], "Could not check");
        latest = "2.0";
        await Click(update);
        StringAssert.Contains(messages[^1], "2.0");
        var stale = Item("Update to 2.0");
        latest = "3.0";
        await releases.RefreshAsync(now.AddMinutes(6));
        await Click(stale);
        Assert.IsEmpty(launches); // Neither checking nor clicking a stale version installs anything.
        ((IToggleProvider)new ToggleMenuFlyoutItemAutomationPeer(automatic)).Toggle();
        await Task.Yield();
        Assert.IsFalse(settings.UpdateAutomatically);
        Assert.IsFalse(((ToggleMenuFlyoutItem)Item("Auto-update")).IsChecked);
        await Click(Item("Update to 3.0"));
        CollectionAssert.AreEqual(new[] { false }, launches);
        Assert.IsFalse(Item("Update to 3.0").IsEnabled);
    });

    [TestMethod]
    public Task StatusShowsFreshConnectionsInTheRequestedThemeAndRemovesStaleRows() => OnUI(async () =>
    {
        var since = DateTimeOffset.Now.AddMinutes(-5);
        var dev = new TunnelStatus("dev", "connected", "", since, "1.2.3", "/dev.sock");
        var build = new TunnelStatus("build", "disconnected", "network unavailable", since);
        var snapshot = new PingResult(Protocol.Version, 42, 2, [dev, build], "workstation");
        var status = new StatusDialog(12345, ElementTheme.Dark);
        try
        {
            status.Update(snapshot);
            status.Activate();
            await Task.Yield();
            var root = (Grid)status.Content;
            var identity = ((TextBlock)root.FindName("Identity")).Text;
            var summary = (TextBlock)root.FindName("Summary");
            var rows = ((ListView)root.FindName("Connections")).Items;
            StringAssert.Contains(identity, "workstation");
            StringAssert.Contains(identity, "127.0.0.1:12345");
            StringAssert.Contains(summary.Text, "1/2 connected");
            StringAssert.Contains(summary.Text, "Active relay sessions: 2");
            var first = (TunnelRow)rows[0];
            StringAssert.Contains(first.Metadata, since.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"));
            Assert.AreEqual("network unavailable", ((TunnelRow)rows[1]).Detail);
            status.Update(snapshot with { Tunnels = [dev with { Client = "1.2.4" }] });
            Assert.HasCount(1, rows);
            Assert.AreSame(first, rows[0]);
            StringAssert.Contains(first.Metadata, "1.2.4");
            status.Update(snapshot with { Tunnels = [], Sessions = 0 });
            Assert.IsEmpty(rows);
            StringAssert.Contains(summary.Text, "No machines configured");
            StringAssert.Contains(summary.Text, "Active relay sessions: 0");
            if (!new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
            {
                var dark = ((SolidColorBrush)root.Background).Color;
                root.RequestedTheme = ElementTheme.Light;
                Assert.IsGreaterThan(dark.R, ((SolidColorBrush)root.Background).Color.R);
            }
        }
        finally { status.Close(); }
    });

    [TestMethod]
    public Task AboutKeepsCloseAtThePaddedBottomRight() => OnUI(async () =>
    {
        var about = new AboutDialog(ElementTheme.Default);
        try
        {
            var root = (Grid)about.Content;
            var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            root.Loaded += (_, _) => loaded.TrySetResult();
            about.Activate();
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
            root.UpdateLayout();
            var button = (Button)root.FindName("CloseButton");
            var bounds = button.TransformToVisual(root).TransformBounds(new Windows.Foundation.Rect(0, 0, button.ActualWidth, button.ActualHeight));
            Assert.AreEqual(root.ActualWidth - root.Padding.Right, bounds.Right, 1d);
            Assert.AreEqual(root.ActualHeight - root.Padding.Bottom, bounds.Bottom, 1d);
        }
        finally { about.Close(); }
    });

    [TestMethod]
    [DataRow(ElementTheme.Dark, false)]
    [DataRow(ElementTheme.Light, true)]
    public Task ThemedFlyoutFinishesClosingBeforeItsHostExits(ElementTheme theme, bool alreadyDismissing) => OnUI(async () =>
    {
        var control = new TrayControlWindow((_, _) => false, theme, "AuthBridgeTest");
        var closedWithHost = false;
        var openedDuringShutdown = false;
        var point = new Windows.Graphics.PointInt32(50, 50);
        var replacement = Task.CompletedTask;
        await using (control)
        {
            var flyout = new MenuFlyout();
            var item = new MenuFlyoutItem { Text = "Theme preview" };
            flyout.Items.Add(item);
            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            flyout.Opened += (_, _) => opened.SetResult();
            flyout.Closed += (_, _) => closedWithHost = control.Handle != 0;
            await control.ShowMenuAsync(flyout, point);
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(theme, item.ActualTheme);
            Assert.IsTrue(flyout.AreOpenCloseAnimationsEnabled);
            Assert.IsFalse(TrayControlWindow.RequestExit(Environment.ProcessId)); // Only the helper uses the control caption.
            if (alreadyDismissing)
            {
                flyout.Hide();
                var next = new MenuFlyout { Items = { new MenuFlyoutItem { Text = "Replacement" } } };
                next.Opening += (_, _) => openedDuringShutdown = control.CloseRequested.IsCompleted;
                replacement = control.ShowMenuAsync(next, point);
            }
        }
        await replacement;
        Assert.IsTrue(closedWithHost);
        Assert.IsFalse(openedDuringShutdown);
        Assert.AreEqual(nint.Zero, control.Handle);
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task TrayAcknowledgesOnlyItsAutomaticUpdaterAndStopsThroughItsWindow(bool automatic) => OnUI(async () =>
    {
        using var directory = new TempDirectory("authbridge-tray-stop-");
        var settings = NewSettings(Path.Combine(directory.FullName, "config.json"));
        settings.SetUpdateAutomatically(automatic);
        var releases = await OfferUpdateAsync();
        await using var helper = StartHelper();
        using var updates = new TrayUpdater(settings, releases, helper, _ => Process.GetCurrentProcess());
        await using var tray = new TraySession(helper.Port, helper.GetStatus, updates);
        tray.Start();
        Assert.AreEqual(automatic, TrayControlWindow.RequestIdleExit(Environment.ProcessId));
        if (!automatic)
        {
            Assert.IsFalse(tray.Control.CloseRequested.IsCompleted);
            Assert.IsTrue(TrayControlWindow.RequestExit(Environment.ProcessId));
        }
        await tray.Control.CloseRequested.WaitAsync(TimeSpan.FromSeconds(5));
    });
#endif

    [TestMethod]
    public async Task ManualCheckJoinsThePendingPollWithoutLaunchingOrReportingTwice()
    {
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var checks = 0;
        using var stopping = new CancellationTokenSource();
        var releases = new UpdateCheck(_ => { checks++; return pending.Task; }, "1.0", stopping.Token);
        await using var helper = NewHelper();
        var settings = NewSettings();
        using var tray = new TrayUpdater(settings, releases, helper, _ => throw new AssertFailedException("Checking should not install."));
        var poll = releases.RefreshAsync(DateTime.UtcNow);
        var check = tray.CheckOrUpdateAsync(null);
        Assert.IsTrue(tray.IsBusy);
        Assert.IsNull(await tray.CheckOrUpdateAsync(null));

        pending.SetResult("2.0");
        Assert.IsTrue(await poll);
        StringAssert.Contains(await check, "2.0");
        Assert.IsFalse(tray.IsBusy);
        await stopping.CancelAsync();
        Assert.IsNull(await tray.CheckOrUpdateAsync(null));
        Assert.AreEqual(1, checks);
    }

    [TestMethod]
    public async Task FailedAutomaticLaunchWaitsForAFreshCheckButManualRetryIsAvailable()
    {
        using var directory = new TempDirectory("authbridge-auto-retry-");
        var settings = NewSettings(Path.Combine(directory.FullName, "config.json"));
        var offline = false;
        var releases = new UpdateCheck(_ => offline ? Task.FromException<string>(new HttpRequestException("offline")) : Task.FromResult("2.0"), "1.0");
        await using var helper = NewHelper();
        var attempts = new List<bool>();
        using var tray = new TrayUpdater(settings, releases, helper, automatic => { attempts.Add(automatic); throw new IOException("launch failed"); });
        tray.SetUpdateAutomatically(true);
        tray.Refresh();
        Assert.IsEmpty(attempts);
        var now = DateTime.UtcNow;
        await releases.RefreshAsync(now);
        tray.Refresh();
        tray.Refresh();
        offline = true;
        await releases.RefreshAsync(now.AddMinutes(5));
        tray.Refresh();
        CollectionAssert.AreEqual(new[] { true }, attempts);
        offline = false;
        await releases.RefreshAsync(now.AddMinutes(15));
        tray.Refresh();
        tray.SetUpdateAutomatically(false);
        await tray.CheckOrUpdateAsync("2.0");
        CollectionAssert.AreEqual(new[] { true, true, false }, attempts);
    }
}
