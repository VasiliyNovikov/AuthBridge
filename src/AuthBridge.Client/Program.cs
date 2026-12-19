using System.CommandLine;
using AuthBridge.Common;

namespace AuthBridge.Client;

internal static class Program
{
    internal static Task<int> Main(string[] args) => OperatingSystem.IsLinux() || OperatingSystem.IsWindows()
        ? Cli.RunAsync(ClientCommands.CreateCommand, args)
        : Cli.RunAsync(UnsupportedPlatform, args);

    private static RootCommand UnsupportedPlatform()
    {
        var root = new RootCommand();
        root.SetAction(_ => Cli.Fail("The AuthBridge client runs on Linux and Windows."));
        return root;
    }
}
