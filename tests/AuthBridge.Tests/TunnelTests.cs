using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using AuthBridge.Common;
using AuthBridge.Host;
using static AuthBridge.Tests.TestSupport;

namespace AuthBridge.Tests;

[TestClass]
public sealed class TunnelTests
{
    [TestMethod]
    public void HostSettingsRoundTripTheExistingConfigFileFormat()
    {
        using var file = JsonDocument.Parse("""
            { "targets": [{ "name": "dev", "ssh": ["-p","2222","dev"], "remoteDir": "/home/dev" }], "browserCommand": ["browser", "{url}"] }
            """);
        var config = file.RootElement.Deserialize(HostConfigJson.Default.HostConfig);
        Assert.IsNotNull(config);
        Assert.IsFalse(config.UpdateAutomatically);
        Assert.IsFalse(config.Targets.Single(t => t.Name == "dev").Windows);
        Assert.IsTrue(JsonElement.DeepEquals(file.RootElement, JsonSerializer.SerializeToElement(config, HostConfigJson.Default.HostConfig)));
    }

    [TestMethod]
    public async Task WindowsTunnelRejectsTheWrongGreetingAndInvalidFrameSizes()
    {
        using var stream = new MemoryStream();
        using var channel = new StdioChannel(stream, stream);
        await channel.AnnounceAsync(Guid.NewGuid(), CancellationToken.None);
        stream.Position = 0;
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => channel.WaitForReadyAsync(Guid.NewGuid(), CancellationToken.None));
        stream.Position = 0;
        stream.Write([1, 0, 0, 0, 255, 255, 255, 127]);
        stream.Position = 0;
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => channel.ReadAsync(Json.Default.HttpRequest, CancellationToken.None));
    }

    [TestMethod]
    public void TrayPreferencePersistsWithoutLosingNewerTunnelOrBrowserSettings()
    {
        using var directory = new TempDirectory("authbridge-settings-");
        var path = Path.Combine(directory.FullName, "config.json");
        var settings = NewSettings(path);
        Assert.IsFalse(settings.Reload()!.UpdateAutomatically);
        var target = new Target("dev", ["host"], @"C:\Program Files\AuthBridge", Windows: true);
        HostConfig.Edit(path, config => config with { Targets = [target], BrowserCommand = ["browser", "{url}"] });
        settings.SetUpdateAutomatically(true);
        Assert.IsTrue(settings.UpdateAutomatically);
        Assert.AreEqual("dev", settings.Reload()!.Targets.Single().Name);

        var afterRestart = NewSettings(path);
        var saved = afterRestart.Reload()!;
        Assert.IsTrue(saved.UpdateAutomatically);
        Assert.IsTrue(saved.Targets.Single().Windows);
        CollectionAssert.AreEqual(new[] { "browser", "{url}" }, saved.BrowserCommand);
        afterRestart.SetUpdateAutomatically(false);
        Assert.IsFalse(HostConfig.Load(path).UpdateAutomatically);

        File.WriteAllText(path, "{unfinished");
        Assert.ThrowsExactly<InvalidDataException>(() => afterRestart.SetUpdateAutomatically(true));
        Assert.IsFalse(afterRestart.UpdateAutomatically);
        Assert.AreEqual("{unfinished", File.ReadAllText(path));
    }

    [TestMethod]
    public void ConfigReloadAcceptsABomAndKeepsTheLastGoodSettingsUntilAnEditIsValid()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{"browserCommand":["first","{url}"]}""", new UTF8Encoding(true));
            var warnings = new List<string>();
            var settings = new HostSettings(path, warnings.Add);
            Assert.AreEqual("first", settings.Reload()!.BrowserCommand![0]);
            var stamp = File.GetLastWriteTimeUtc(path).AddMinutes(1);
            File.WriteAllText(path, """{"targets":[""");
            File.SetLastWriteTimeUtc(path, stamp);
            Assert.IsNull(settings.Reload());
            Assert.IsNull(settings.Reload());
            Assert.AreEqual("first", settings.Current.BrowserCommand![0]);
            StringAssert.Contains(warnings.Single(), path);

            File.WriteAllText(path, """{"targets":[null]}""");
            Assert.ThrowsExactly<InvalidDataException>(() => HostConfig.Load(path));
            File.WriteAllText(path, """{"browserCommand":["fixed","{url}"]}""");
            File.SetLastWriteTimeUtc(path, stamp);
            Assert.AreEqual("fixed", settings.Reload()!.BrowserCommand![0]);
            Assert.IsNull(settings.Reload());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task StoppingATunnelClosesItsChildAndCompletesItsLifetime()
    {
        // Like the remote tunnel command, this benign local process exits when standard input closes.
        using var child = Process.Start(Processes.StartInfo(StdinReader, []))!;
        using var observer = Process.GetProcessById(child.Id);
        await using var helper = StartHelper();
        await using var tunnel = new Tunnel(new Target("test", ["host"], "/home/test machine/.authbridge"), helper, args =>
        {
            Assert.IsTrue(args.Any(arg => arg.EndsWith($":127.0.0.1:{helper.Port}", StringComparison.Ordinal)));
            return child;
        }, _ => throw new AssertFailedException("A silent SSH process is not a ready tunnel."));
        try
        {
            var lifetime = tunnel.RunAsync();
            await tunnel.DisposeAsync();
            await lifetime.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsTrue(observer.HasExited);
            Assert.AreEqual("stopped", tunnel.Status.State);
        }
        finally
        {
            if (!observer.HasExited)
                observer.Kill();
        }
    }

    [TestMethod]
    public void ShortFailuresBackOffButAStableConnectionResetsTheDelay()
    {
        var delay = TimeSpan.FromSeconds(2);
        foreach (var seconds in new[] { 4, 8, 16, 32, 60, 60 })
        {
            delay = Tunnel.NextRetryDelay(delay, TimeSpan.FromSeconds(1));
            Assert.AreEqual(TimeSpan.FromSeconds(seconds), delay);
        }
        Assert.AreEqual(TimeSpan.FromSeconds(2), Tunnel.NextRetryDelay(delay, TimeSpan.FromMinutes(2)));
    }

    [TestMethod]
    public async Task EachReadyConnectionRechecksItsClientAndDisconnectCancelsAnInFlightCheck()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var children = Channel.CreateUnbounded<Process>();
        var checks = Channel.CreateUnbounded<CancellationToken>();
        var count = 0;
        Process Start(string[] args)
        {
            CollectionAssert.Contains(args, "ExitOnForwardFailure=yes");
            StringAssert.Contains(args[^1], Tunnel.ReadyMarker);
            var echo = OperatingSystem.IsWindows()
                ? Processes.StartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", "while ($null -ne ($s=[Console]::ReadLine())) { [Console]::WriteLine($s) }"])
                : Processes.StartInfo("cat", []);
            var child = Process.Start(echo)!;
            children.Writer.TryWrite(child);
            return child;
        }
        async Task<string?> Check(CancellationToken cancel)
        {
            checks.Writer.TryWrite(cancel);
            if (++count == 2)
                await Task.Delay(Timeout.InfiniteTimeSpan, cancel);
            return "1.0";
        }
        await using var helper = StartHelper();
        await using var tunnel = new Tunnel(new Target("test", ["fake"], "/fake"), helper, Start, Check);
        var lifetime = tunnel.RunAsync();
        try
        {
            for (var i = 0; i < 2; i++)
            {
                var child = await children.Reader.ReadAsync(limit.Token);
                await child.StandardInput.WriteLineAsync("a login banner");
                Assert.AreEqual("connecting", tunnel.Status.State);
                Assert.IsFalse(checks.Reader.TryPeek(out _));
                await child.StandardInput.WriteLineAsync(Tunnel.ReadyMarker);
                var connection = await checks.Reader.ReadAsync(limit.Token);
                Assert.AreEqual("connected", tunnel.Status.State);
                Assert.IsNotNull(tunnel.Status.Socket);
                child.StandardInput.Close();
                var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var callback = connection.Register(() => disconnected.TrySetResult());
                await disconnected.Task.WaitAsync(limit.Token);
            }
        }
        finally
        {
            await tunnel.DisposeAsync();
            await lifetime.WaitAsync(TimeSpan.FromSeconds(8));
        }
        Assert.AreEqual("stopped", tunnel.Status.State);
    }

    [TestMethod]
    public async Task AnUploadSourceReadErrorFailsPromptlyEvenWhenTheChildWaitsForEof()
    {
        using var input = new FailingReadStream();
        var copy = Processes.RunAsync(StdinReader, [], input);
        var error = await Assert.ThrowsExactlyAsync<IOException>(() => copy.WaitAsync(TimeSpan.FromSeconds(5)));
        StringAssert.Contains(error.Message, "source read failed");
    }

    private sealed class FailingReadStream() : MemoryStream([1, 2, 3])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default) =>
            Position == Length ? ValueTask.FromException<int>(new IOException("source read failed")) : base.ReadAsync(buffer, cancel);
    }
}
