using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using AuthBridge.Common;

namespace AuthBridge.Host;

/// <summary>Keeps one authenticated SSH connection to a remote socket or pipe.</summary>
internal sealed class Tunnel(Target target, Helper helper, Func<string[], Process> startSsh, Func<CancellationToken, Task<string?>> checkClient) : IAsyncDisposable
{
    internal const string ReadyMarker = "authbridge: reverse forward ready";
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _gate = new();
    private volatile TunnelStatus _status = new(target.Name, TunnelStatus.Starting, "", DateTimeOffset.Now);
    private Task? _lifetime, _shutdown;

    public TunnelStatus Status => _status;

    public Tunnel(Target target, Helper helper) : this(target, helper, Ssh.Start, cancel => RemoteClient.CheckAsync(target, cancel)) { }

    public Task RunAsync() => _lifetime ??= RunLoopAsync();

    public ValueTask DisposeAsync() => new(_shutdown ??= StopAsync());

    private async Task StopAsync()
    {
        await _stopping.CancelAsync();
        try
        {
            if (_lifetime is not null)
                await _lifetime;
        }
        finally
        {
            _stopping.Dispose();
        }
    }

    private static void StopSsh(Process ssh)
    {
        try
        {
            // The remote command removes its socket once its input closes.
            ssh.StandardInput.Close();
        }
        catch (IOException)
        {
            // The input pipe already closed. Still wait for the process itself.
        }
        try
        {
            if (!ssh.WaitForExit(5000))
                ssh.Kill();
        }
        catch (Exception e) when ((e is InvalidOperationException or Win32Exception) && ssh.HasExited)
        {
            // ssh exited while we were stopping it.
        }
    }

    private async Task RunLoopAsync()
    {
        var delay = TimeSpan.FromSeconds(2);
        while (!_stopping.IsCancellationRequested)
        {
            var uptime = Stopwatch.StartNew();
            string errors;
            SetStatus(TunnelStatus.Connecting);
            try
            {
                errors = await ConnectOnceAsync();
            }
            catch (Exception e) when (Cli.IsCommandError(e) || e is TimeoutException)
            {
                errors = e.Message;
            }
            if (_stopping.IsCancellationRequested)
                break;

            SetStatus(TunnelStatus.Disconnected, errors.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "ssh exited");
            if (!target.Windows && errors.Contains("forwarding failed", StringComparison.OrdinalIgnoreCase))
                await PrepareRemoteDirectoryAsync();
            delay = NextRetryDelay(delay, uptime.Elapsed);
            try
            {
                await Task.Delay(delay, _stopping.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
        SetStatus(TunnelStatus.Stopped);
    }

    internal static TimeSpan NextRetryDelay(TimeSpan previous, TimeSpan uptime) =>
        uptime > TimeSpan.FromMinutes(1) ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(Math.Min(previous.TotalSeconds * 2, 60));

    private string[] Arguments(Guid id, out string socket)
    {
        if (target.Windows)
        {
            socket = StdioChannel.PipeName(id);
            return Ssh.WindowsArguments(target.Ssh, WindowsRemote.Run(StdioChannel.Command, id.ToString("D")));
        }
        socket = $"{target.RemoteDir}/bridge-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6))}.sock";
        var path = PosixShell.Quote(socket);
        return Ssh.Arguments(target.Ssh, $"test -S {path} || exit 1; echo '{ReadyMarker}'; cat >/dev/null; rm -f {path}",
            "-o", "ExitOnForwardFailure=yes", "-R", $"{socket}:127.0.0.1:{helper.Port}");
    }

    private async Task<string> ConnectOnceAsync()
    {
        var id = Guid.NewGuid();
        using var ssh = startSsh(Arguments(id, out var socket));
        // Register on this specific process, including when shutdown raced with Process.Start.
        using var stop = _stopping.Token.Register(() => StopSsh(ssh));
        var stderr = ssh.StandardError.ReadToEndAsync();
        using var connected = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        var check = Task.CompletedTask;
        void Ready()
        {
            connected.Token.ThrowIfCancellationRequested();
            SetStatus(TunnelStatus.Connected, socket: socket);
            check = UpdateClientAsync(connected.Token);
        }
        try
        {
            if (target.Windows)
                await StdioTunnel.ConnectAsync(ssh, id, helper, Ready, connected.Token);
            else
                await WaitForSocketAsync(ssh, Ready);
            await ssh.WaitForExitAsync();
        }
        catch (EndOfStreamException)
        {
            // SSH closed before sending a complete frame. Prefer the SSH diagnostic below.
        }
        finally
        {
            if (!ssh.HasExited && !_stopping.IsCancellationRequested)
                StopSsh(ssh);
            await connected.CancelAsync();
            await check;
        }
        return await stderr;
    }

    private static async Task WaitForSocketAsync(Process ssh, Action ready)
    {
        while (await ssh.StandardOutput.ReadLineAsync() is { } line)
        {
            if (line != ReadyMarker)
                continue;
            ready();
            await ssh.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            return;
        }
    }

    private async Task PrepareRemoteDirectoryAsync()
    {
        var directory = PosixShell.Quote(target.RemoteDir);
        try
        {
            var result = await Ssh.RunAsync(target.Ssh, $"mkdir -p {directory} && chmod 700 {directory}",
                timeout: Ssh.ShortCommandTimeout, cancel: _stopping.Token);
            result.OutputOrThrow("cannot prepare the remote socket directory");
        }
        catch (Exception e) when (e is Win32Exception or IOException or OperationCanceledException)
        {
            Log.Warn($"tunnel {target.Name}: {e.Message}");
        }
    }

    private void SetStatus(string state, string detail = "", string? socket = null)
    {
        lock (_gate)
        {
            if (state == Status.State && detail == Status.Detail)
                return;
            _status = Status with { State = state, Detail = detail, Since = DateTimeOffset.Now, Socket = socket, Client = state == TunnelStatus.Connecting ? "" : Status.Client };
        }
        Log.Info($"tunnel {target.Name}: {state}{(detail.Length > 0 ? $" ({detail})" : "")}");
    }

    /// <summary>Replaces an older client on the remote machine with the one that matches this helper; it never
    /// downgrades, so that helpers of different versions do not undo each other's updates.</summary>
    private async Task UpdateClientAsync(CancellationToken cancel)
    {
        try
        {
            var client = await checkClient(cancel);
            lock (_gate)
                _status = Status with { Client = client ?? "not installed" };
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // This connection ended; a new one will probe its client again.
        }
        catch (Exception e) when (Cli.IsCommandError(e))
        {
            Log.Warn($"tunnel {target.Name}: cannot check the client: {e.Message}");
            lock (_gate)
                _status = Status with { Client = "unknown" };
        }
    }
}

/// <summary>Runs one tunnel per configured target; a tunnel restarts when its settings change.</summary>
internal sealed class TunnelSet : IAsyncDisposable
{
    private readonly Dictionary<string, Tunnel> _tunnels = [];

    public TunnelStatus[] Statuses()
    {
        lock (_tunnels)
            return [.. _tunnels.Values.Select(tunnel => tunnel.Status)];
    }

    public async Task UpdateAsync(IEnumerable<Target> targets, Helper helper)
    {
        var wanted = targets.DistinctBy(Key).ToDictionary(Key);
        await RemoveExceptAsync(wanted.Keys);
        lock (_tunnels)
        {
            foreach (var (key, target) in wanted.Where(entry => !_tunnels.ContainsKey(entry.Key)))
            {
                var tunnel = new Tunnel(target, helper);
                _tunnels.Add(key, tunnel);
                _ = tunnel.RunAsync();
            }
        }
    }

    private async Task RemoveExceptAsync(IEnumerable<string> keep)
    {
        var removed = new List<Tunnel>();
        lock (_tunnels)
        {
            foreach (var key in _tunnels.Keys.Except(keep).ToList())
            {
                _tunnels.Remove(key, out var tunnel);
                removed.Add(tunnel!);
            }
        }
        await Task.WhenAll(removed.Select(tunnel => tunnel.DisposeAsync().AsTask()));
    }

    public ValueTask DisposeAsync() => new(RemoveExceptAsync([]));

    private static string Key(Target target) => string.Join('\n', [target.Name, target.RemoteDir, target.Windows.ToString(), .. target.Ssh]);
}
