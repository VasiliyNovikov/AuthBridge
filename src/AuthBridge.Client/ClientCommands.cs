using System.Diagnostics;
using System.Runtime.Versioning;
using AuthBridge.Common;

namespace AuthBridge.Client;

internal static class ClientCommands
{
    /// <summary>How long the client waits for a Windows helper to answer.</summary>
    private static readonly TimeSpan HelperTimeout = TimeSpan.FromSeconds(5);

    public static ClientCommandLine CreateCommand()
    {
        var status = Cli.Command("--status", "Show the connections to Windows helpers.", StatusAsync);
        if (OperatingSystem.IsLinux())
            return LinuxCommands(status);
        return new(new ClientHandlers(OpenAllAsync, null, null, RelayAsync, CancelAsync), status,
            Cli.Command("--env", "Print PowerShell settings for this session.", WindowsSetup.Env),
            Cli.Command("--setup-shell", "Configure new SSH PowerShell sessions.", WindowsSetup.Shell),
            PipeBridge.Command());
    }

    [SupportedOSPlatform("linux")]
    private static ClientCommandLine LinuxCommands(System.CommandLine.Command status) => new(
        new ClientHandlers(OpenAllAsync, Wrappers.GcmAsync, Wrappers.NuGetPluginAsync, RelayAsync, CancelAsync), status,
        Cli.Command("--env", "Print the command that sets BROWSER in this shell.", Setup.Env),
        Cli.Command("--setup-shell", "Set BROWSER in new shells.", Setup.Shell),
        Cli.Command("--setup-gcm", "Set up Git Credential Manager.", Setup.GcmAsync),
        Cli.Command("--setup-nuget", "Set up the Azure Artifacts credential provider.", Setup.NuGet),
        Cli.Command("--setup-all", "Set up the shell and all installed integrations.", Setup.AllAsync));

    private static async Task<int> StatusAsync()
    {
        var connections = await Bridge.FindAllAsync(HelperTimeout);
        if (connections.Count == 0)
            return Cli.Fail("authbridge: not connected to the Windows helper");
        var role = "sign-ins open on";
        foreach (var connection in connections)
        {
            var idle = connection.Info.IdleSeconds is { } seconds ? $" (idle {TimeSpan.FromSeconds(seconds):c})" : "";
            Console.WriteLine($"authbridge: {role} {connection.Info.Machine ?? "the Windows helper"}{idle} via {connection.Client.Endpoint}");
            role = "also connected to";
            connection.Dispose();
        }
        return 0;
    }

    private static async Task<int> OpenAllAsync(string[] urls, bool dryRun)
    {
        Log.Init(Bridge.StateDir, Log.ClientFile);
        var browser = new BrowserClient(StartWorker, Console.Error);
        var result = 0;
        foreach (var url in urls)
            result = Math.Max(result, await OpenAsync(browser, url, dryRun));
        return result;
    }

    private static async Task<int> OpenAsync(BrowserClient browser, string url, bool dryRun)
    {
        if (!OpenRequest.CanOpen(url))
            return Cli.Fail($"authbridge: only http and https URLs can be opened in the Windows browser: {url}");
        var caller = OperatingSystem.IsLinux() ? $" requested by {Posix.ParentChain()}" : "";
        Log.Info($"open {OAuth.Redact(url)} {OAuth.Describe(url)}{caller}");
        var request = new OpenRequest(url, OAuth.LoopbackPort(url), dryRun, Environment.MachineName);
        using var bridge = await Bridge.FindAsync(HelperTimeout);
        return await browser.OpenAsync(request, bridge);
    }

    /// <summary>Runs a command in the background: the caller waits for its browser command before it serves the redirect.</summary>
    private static void StartWorker(string[] args)
    {
        var start = Processes.StartInfo(Environment.ProcessPath!, args);
        if (OperatingSystem.IsWindows())
            start.InheritedHandles = [];
        using var process = Process.Start(start) ?? throw new IOException("could not start the relay worker");
        process.StandardInput.Close();
    }

    private static async Task<int> RelayAsync(string socket, string session, int port, string? owner)
    {
        DetachWorker();
        using var bridge = Bridge.Connect(socket);
        owner ??= await ReadOwnerAsync(bridge); // Workers launched by an older client have no owner argument.
        await Relay.RunAsync(bridge, session, port, CancellationToken.None, async () => owner is null ? null :
            (await Bridge.FindAsync(HelperTimeout, info => BrowserClient.OwnerKey(info) == owner))?.Client);
        return 0;
    }

    private static async Task<string?> ReadOwnerAsync(ControlClient bridge)
    {
        try
        {
            return await bridge.PingAsync(HelperTimeout) is { } info ? BrowserClient.OwnerKey(info) : null;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            Log.Warn($"cannot identify the helper for this relay: {e.Message}");
            return null;
        }
    }

    private static async Task<int> CancelAsync(int port, string url, string reason)
    {
        DetachWorker();
        if (OAuth.CancelRequest(url, port, reason) is { } request)
            await Relay.ForwardAsync(port, request, CancellationToken.None);
        return 0;
    }

    /// <summary>A worker leaves the caller's session, so that signals for its terminal do not stop it.</summary>
    private static void DetachWorker()
    {
        if (OperatingSystem.IsLinux())
            Posix.Detach();
        Log.Init(Bridge.StateDir, Log.ClientFile);
    }
}
