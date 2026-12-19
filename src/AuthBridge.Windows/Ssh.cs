using System.Diagnostics;
using AuthBridge.Common;

namespace AuthBridge.Host;

internal static class Ssh
{
    /// <summary>Enough for ssh to connect, which ConnectTimeout limits, and run a short command.</summary>
    public static readonly TimeSpan ShortCommandTimeout = TimeSpan.FromSeconds(45);

    public static string[] Arguments(IEnumerable<string> target, string command, params string[] options) =>
        CommandArguments(target, $"sh -c {PosixShell.Quote(command)}", options);

    public static string[] WindowsArguments(IEnumerable<string> target, string script) =>
        CommandArguments(target, WindowsRemote.Command(script), []);

    private static string[] CommandArguments(IEnumerable<string> target, string command, string[] options) =>
        ["-T", "-o", "BatchMode=yes", "-o", "ConnectTimeout=20", "-o", "ServerAliveInterval=15", "-o", "ServerAliveCountMax=3",
            .. options, .. target, command];

    public static Process Start(string[] arguments) =>
        Process.Start(Processes.StartInfo("ssh", arguments)) ?? throw new IOException("could not start ssh");

    /// <summary>Runs a command on the target, cancelling it after <paramref name="timeout"/> if one is given.</summary>
    public static async Task<ProcessResult> RunAsync(IEnumerable<string> target, string command, Stream? input = null,
        TimeSpan? timeout = null, CancellationToken cancel = default, bool windows = false)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(timeout ?? Timeout.InfiniteTimeSpan);
        var arguments = windows ? WindowsArguments(target, command) : Arguments(target, command);
        return await Processes.RunAsync("ssh", arguments, input, deadline.Token);
    }
}
