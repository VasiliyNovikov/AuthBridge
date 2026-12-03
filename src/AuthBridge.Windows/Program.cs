using AuthBridge.Common;

namespace AuthBridge.Host;

internal static class Program
{
    internal static Task<int> Main(string[] args) => Cli.RunAsync(HostCommands.CreateCommand, args);
}
