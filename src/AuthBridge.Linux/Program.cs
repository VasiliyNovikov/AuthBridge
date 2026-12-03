using System.CommandLine;
using AuthBridge.Common;

namespace AuthBridge.Client;

internal static class Program
{
    internal static Task<int> Main(string[] args) => OperatingSystem.IsLinux()
        ? Cli.RunAsync(ClientCommands.CreateCommand, args)
        : Cli.RunAsync(UnsupportedPlatform, args);

    private static RootCommand UnsupportedPlatform()
    {
        var root = new RootCommand();
        root.SetAction(_ => Cli.Fail("authbridge runs on Windows (helper) and Linux (client)."));
        return root;
    }
}
