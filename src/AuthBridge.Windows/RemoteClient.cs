using AuthBridge.Common;

namespace AuthBridge.Host;

/// <summary>Probes and installs the headless client over the target's own SSH connection.</summary>
internal static class RemoteClient
{
    /// <summary>The client's path in the remote home directory.</summary>
    public const string HomePath = ".local/bin/authbridge";

    /// <summary>The client in a remote shell command.</summary>
    public const string Executable = "~/" + HomePath;

    public static async Task<Target> InstallAsync(string name, string[] ssh)
    {
        var (machine, windows) = await DetectAsync(isWindows => ProbeAsync(ssh, isWindows, CancellationToken.None));
        var version = await machine.EnsureVersionAsync(AppVersion.Release, arch => UploadAsync(ssh, arch, windows), installIfMissing: true);
        var path = windows ? $@"{machine.Home}\{WindowsRemote.Executable}" : $"{machine.Home}/{HomePath}";
        Console.WriteLine($"authbridge {version} at {path}");
        var setup = await Ssh.RunAsync(ssh, windows ? WindowsRemote.Setup : $"{Executable} --setup-shell",
            timeout: Ssh.ShortCommandTimeout, windows: windows);
        Console.Write(setup.OutputOrThrow("remote shell setup failed"));
        return new Target(name, ssh, windows ? machine.Home : $"{machine.Home}/{StateDirectory.Name}", windows);
    }

    public static Task<ProcessResult> RunAsync(Target target, string[] arguments)
    {
        var command = target.Windows ? WindowsRemote.Run(arguments) : string.Join(' ', [Executable, .. arguments.Select(PosixShell.Quote)]);
        return Ssh.RunAsync(target.Ssh, command, windows: target.Windows);
    }

    /// <summary>Linux home or Windows installation directory, architecture and client version (null if missing).</summary>
    public sealed record Machine(string Architecture, string Home, string? Version)
    {
        /// <summary>A machine without a client needs an explicit install. Never replace a newer client's files.</summary>
        public async Task<string?> EnsureVersionAsync(string bundledVersion, Func<string, Task<string>> upload, bool installIfMissing = false)
        {
            if (Version is null ? !installIfMissing : !AppVersion.IsNewer(bundledVersion, Version))
                return Version;
            return await upload(Architecture);
        }

        internal static Machine Parse(string output, bool windows = false)
        {
            var lines = output.TrimEnd('\r', '\n').Split('\n', StringSplitOptions.TrimEntries);
            if (lines.Length < 2 || lines[0].Length == 0 || (!windows && !lines[1].StartsWith('/')))
                throw new IOException("cannot query the remote machine: expected its architecture and absolute home directory");
            if (windows)
                return WindowsRemote.Parse(lines);
            var architecture = lines[0] switch
            {
                "x86_64" => "x64", "aarch64" or "arm64" => "arm64",
                var name => throw new IOException($"unsupported Linux architecture '{name}'; expected x86_64 or aarch64"),
            };
            return new(architecture, lines[1], lines.Length > 2 ? AppVersion.WithoutMetadata(lines[2]) : null);
        }
    }

    // A Windows host can also have sh and uname. Check the kernel before running a Linux client.
    // Avoid cmd.exe metacharacters here: the first SSH command runs before we know the remote shell.
    internal const string LinuxProbe = "if [ \"$(uname -s)\" != Linux ]; then exit 1; fi; " +
        "uname -m; printf \"%s\\n\" \"$HOME\"; " +
        $"if [ -x {Executable} ]; then if ! {Executable} --version; then echo 0; fi; fi";

    private static Task<ProcessResult> ProbeAsync(IEnumerable<string> ssh, bool windows, CancellationToken cancel) =>
        Ssh.RunAsync(ssh, windows ? WindowsRemote.Probe : LinuxProbe, timeout: Ssh.ShortCommandTimeout, cancel: cancel, windows: windows);

    internal static async Task<(Machine Machine, bool Windows)> DetectAsync(Func<bool, Task<ProcessResult>> probe)
    {
        var linux = await probe(false);
        // OpenSSH reserves 255 for connection, authentication and other SSH failures.
        if (linux.ExitCode is 0 or 255)
            return (Machine.Parse(linux.OutputOrThrow("cannot query the remote machine")), false);

        var windows = await probe(true);
        var reason = string.IsNullOrWhiteSpace(linux.Error) ? $"exit code {linux.ExitCode}" : linux.Error.Trim();
        var failure = $"cannot detect remote OS: Linux probe failed ({reason}); Windows probe failed";
        return (Machine.Parse(windows.OutputOrThrow(failure), windows: true), true);
    }

    public static async Task<string?> CheckAsync(Target target, CancellationToken cancel)
    {
        var probe = await ProbeAsync(target.Ssh, target.Windows, cancel);
        var machine = Machine.Parse(probe.OutputOrThrow("cannot query the remote machine"), target.Windows);
        var version = await machine.EnsureVersionAsync(AppVersion.Release, arch => UploadAsync(target.Ssh, arch, target.Windows, cancel));
        if (version != machine.Version)
            Log.Info($"tunnel {target.Name}: client version changed from {machine.Version} to {version}");
        return version;
    }

    public static async Task<string?> WaitForTunnelAsync(string name, Func<Task<PingResult?>> ping, Func<string, Task<ProcessResult>> run, TimeSpan interval, bool windows = false)
    {
        for (var attempt = 0; attempt < 15; attempt++)
        {
            await Task.Delay(interval);
            if (StatusCommand(await ping(), name, windows) is { } command && await run(command) is { ExitCode: 0 } ready)
                return ready.Output;
        }
        return null;
    }

    private static string? StatusCommand(PingResult? local, string name, bool windows)
    {
        var tunnel = local?.Tunnels.FirstOrDefault(t => t.Name == name && t.State == TunnelStatus.Connected);
        if (tunnel is null)
            return null;
        if (windows)
            return tunnel.Socket is { Length: > 0 } pipe
                ? $"$env:AUTHBRIDGE_SOCKET = {PowerShell.Quote(pipe)}\n{WindowsRemote.Run("--status")}" : null;
        const string status = $"{Executable} --status";
        // Older helpers don't publish the socket. At least require their local tunnel to be connected.
        return tunnel.Socket is { Length: > 0 } socket ? $"AUTHBRIDGE_SOCKET={PosixShell.Quote(socket)} {status}" : status;
    }

    /// <summary>After an update, wait for connected clients to report their version; offline clients catch up later.</summary>
    public static async Task<PingResult?> WaitForChecksAsync(Func<Task<PingResult?>> ping, TimeSpan interval)
    {
        PingResult? info = null;
        for (var attempt = 0; attempt < 45; attempt++)
        {
            await Task.Delay(interval);
            info = await ping();
            if (info is null || info.Tunnels.All(tunnel => tunnel.State == TunnelStatus.Disconnected || (tunnel.State == TunnelStatus.Connected && !string.IsNullOrEmpty(tunnel.Client))))
                break;
        }
        return info;
    }

    /// <summary>Installs the client that matches this helper.</summary>
    public static async Task<string> UploadAsync(IEnumerable<string> ssh, string architecture, bool windows, CancellationToken cancel = default)
    {
        var client = Path.Combine(InstalledPackage.Running.Location, InstalledPackage.ClientName(architecture, windows));
        if (!File.Exists(client))
            throw new IOException($"Missing {client}. Run 'authbridge install' from the complete release package.");
        await using var binary = File.OpenRead(client);
        var command = windows ? await WindowsRemote.UploadCommandAsync(binary, AppVersion.Release, cancel) : UploadCommand(binary.Length, AppVersion.Release);
        var upload = await Ssh.RunAsync(ssh, command, binary, TimeSpan.FromMinutes(10), cancel, windows);
        return ConfirmVersion(upload.OutputOrThrow("upload failed").Trim());
    }

    private static string ConfirmVersion(string installed)
    {
        if (installed.Length == 0 || AppVersion.IsNewer(AppVersion.Release, installed))
            throw new IOException($"remote install did not confirm client version {AppVersion.Release}");
        return installed;
    }

    // EOF alone does not mean the upload completed. Verify the staged file, then serialize the
    // version comparison and rename so an older Windows machine cannot win a concurrent install.
    internal static string UploadCommand(long length, string version) => $$"""
        set -eu
        bin="$HOME/.local/bin"
        state="$HOME/.authbridge"
        mkdir -p "$state" "$bin"
        chmod 700 "$state"
        t=$(mktemp "$bin/.authbridge.XXXXXX")
        trap 'rm -f "$t"' EXIT
        cat > "$t"
        [ "$(wc -c < "$t")" -eq {{length}} ] || { echo 'incomplete client upload' >&2; exit 1; }
        chmod 755 "$t"
        candidate=$("$t" --version)
        candidate=${candidate%%+*}
        [ "$candidate" = {{PosixShell.Quote(version)}} ] || { echo 'unexpected uploaded client version' >&2; exit 1; }
        exec 9>"$state/client-install.lock"
        flock -w 30 9 || { echo 'cannot lock the remote installation' >&2; exit 1; }
        dest="$bin/authbridge"
        if [ -x "$dest" ]; then
            current=$("$dest" --version 2>/dev/null || echo 0)
            current=${current%%+*}
            if printf '%s\n' "${candidate%%-*}" "${current%%-*}" | LC_ALL=C sort -V -C; then
                printf '%s\n' "$current"
                exit 0
            else
                rc=$?
                [ "$rc" -eq 1 ] || exit "$rc"
            fi
        fi
        mv -fT "$t" "$dest"
        printf '%s\n' "$candidate"
        """.ReplaceLineEndings("\n");
}
