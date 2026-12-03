using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.ComponentModel;

namespace AuthBridge.Common;

public static class Cli
{
    public static Task<int> RunAsync(Func<RootCommand> createCommand, string[] args) =>
        RunAsync(() => InvokeAsync(createCommand(), args));

    /// <summary>Reports expected command failures, such as an unreachable machine, without a stack trace.</summary>
    public static async Task<int> RunAsync(Func<Task<int>> command)
    {
        try
        {
            return await command();
        }
        catch (Exception e) when (IsCommandError(e))
        {
            return Fail($"authbridge: {e.Message}");
        }
    }

    public static bool IsCommandError(Exception error) =>
        error is Win32Exception or IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException or InvalidDataException;

    public static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    public static Command Command(string name, string description, Func<Task<int>> run)
    {
        var command = new Command(name, description);
        command.SetAction((_, _) => run());
        return command;
    }

    public static Command Command(string name, string description, Func<int> run)
    {
        var command = new Command(name, description);
        command.SetAction(_ => run());
        return command;
    }

    public static Argument<string[]> ForwardedArguments(string name, ArgumentArity arity) =>
        new(name) { Arity = arity, CaptureRemainingTokens = true };

    public static void AddAgentHelp(RootCommand root, string instructions) =>
        root.Options.OfType<HelpOption>().Single().Action = new AgentHelpAction(instructions);

    private sealed class AgentHelpAction(string instructions) : SynchronousCommandLineAction
    {
        private readonly HelpAction standardHelp = new();
        public override bool ClearsParseErrors => standardHelp.ClearsParseErrors;

        public override int Invoke(ParseResult result)
        {
            var exitCode = standardHelp.Invoke(result);
            if (result.CommandResult.Command is RootCommand && result.Errors.Count == 0)
            {
                var output = result.InvocationConfiguration.Output;
                output.WriteLine("For AI agents:");
                output.WriteLine(instructions);
            }
            return exitCode;
        }
    }

    public static Task<int> InvokeAsync(RootCommand root, string[] args)
    {
        // A forwarding command has single positional operands followed by an opaque argv. Protect even
        // a leading --help or literal --, which the parser would otherwise consume before capture starts.
        if (args is [var name, ..] && root.Subcommands.FirstOrDefault(c => c.Name == name) is
            { Arguments: [.., { CaptureRemainingTokens: true }] } command && args.Length > command.Arguments.Count)
            args = [name, "--", .. args.AsSpan(1)];

        var result = root.Parse(args, new ParserConfiguration { ResponseFileTokenReplacer = null, EnablePosixBundling = false });
        if (args.Length > 1 && result.GetResult(root.Options.OfType<VersionOption>().Single()) is not null)
            return Task.FromResult(Fail("--version must be used on its own."));
        return result.InvokeAsync(new InvocationConfiguration
        {
            EnableDefaultExceptionHandler = false,
            ProcessTerminationTimeout = null, // The foreground helper handles Ctrl+C itself.
            Output = result.Errors.Count == 0 ? Console.Out : Console.Error,
        });
    }
}
