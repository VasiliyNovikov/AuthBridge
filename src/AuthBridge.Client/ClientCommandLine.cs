using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using AuthBridge.Common;

namespace AuthBridge.Client;

/// <summary>What the client's commands run; the tests substitute their own.</summary>
internal sealed record ClientHandlers(
    Func<string[], bool, Task<int>> Open,
    Func<string, string[], Task<int>>? Gcm,
    Func<string[], Task<int>>? NuGetPlugin,
    Func<string, string, int, string?, Task<int>> Relay,
    Func<int, string, string, Task<int>> Cancel);

internal sealed class ClientCommandLine : RootCommand
{
    public ClientCommandLine(ClientHandlers handlers, params Command[] modes)
        : base("Supply one or more URLs to open in the Windows browser, or choose a command.")
    {
        var urls = new Argument<string[]>("url") { Arity = ArgumentArity.ZeroOrMore, Description = "HTTP or HTTPS URLs to open." };
        Validators.Add(result =>
        {
            if (result.Tokens.Count == 0)
                result.AddError("Specify at least one URL to open, or choose a command.");
            else if (result.Tokens.FirstOrDefault(token => token.Value.StartsWith('-')) is { } option)
                result.AddError($"Unrecognized option '{option.Value}'.");
        });
        var dryRun = new Option<bool>("--dry-run") { Arity = ArgumentArity.Zero, Description = "Set up the relay without opening a browser." };
        Add(urls);
        Add(dryRun);
        SetAction((result, _) => handlers.Open(result.GetRequiredValue(urls), result.GetValue(dryRun)));

        foreach (var mode in modes)
            Add(mode);
        if (handlers.Gcm is { } gcm && handlers.NuGetPlugin is { } nuget)
            AddWrappers(gcm, nuget);
        AddWorkers(handlers);
        Cli.AddAgentHelp(this, handlers.Gcm is null ? """
              Run authbridge-client.exe --status to check for a Windows helper.
              Run authbridge-client.exe --env to print the PowerShell settings for this session.
              Wait for the application's sign-in command to finish. Do not share sign-in URLs, codes, or tokens.
            """ : """
              Run authbridge --status first. It exits nonzero if no Windows helper answers.
              If BROWSER is unset, run this in the same shell as the application's login:
                eval "$(authbridge --env)"
              Run the application's browser login (e.g. az login). Wait for that command,
              not AuthBridge, to finish while the user signs in on Windows.
              Do not paste sign-in URLs, codes, or tokens into chat.
            """);

        foreach (var command in Subcommands)
            command.Validators.Add(result =>
            {
                if (result.Parent is CommandResult parent && parent.Children.Any(child => child != result))
                    result.AddError($"{command.Name} cannot be combined with browser arguments.");
            });
    }

    private void AddWrappers(Func<string, string[], Task<int>> gcm, Func<string[], Task<int>> plugin)
    {
        var program = new Argument<string>("program");
        var arguments = Cli.ForwardedArguments("arguments", ArgumentArity.ZeroOrMore);
        var git = new Command("--gcm") { Hidden = true, Arguments = { program, arguments } };
        git.SetAction((result, _) => gcm(result.GetRequiredValue(program), result.GetValue(arguments) ?? []));
        Add(git);
        var nuget = new Command("--nuget-plugin") { Hidden = true, Arguments = { arguments } };
        nuget.SetAction((result, _) => plugin(result.GetValue(arguments) ?? []));
        Add(nuget);
    }

    private void AddWorkers(ClientHandlers handlers)
    {
        var port = new Argument<int>("port")
        {
            CustomParser = result =>
            {
                if (int.TryParse(result.Tokens.Single().Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                    && value is >= 1 and <= 65535)
                    return value;
                result.AddError("The relay port must be an integer from 1 to 65535.");
                return 0;
            },
        };
        var socket = new Argument<string>("socket");
        var session = new Argument<string>("session");
        var owner = new Argument<string?>("owner") { Arity = ArgumentArity.ZeroOrOne };
        var relayCommand = new Command(BrowserClient.RelayCommand) { Hidden = true, Arguments = { socket, session, port, owner } };
        relayCommand.SetAction((result, _) => handlers.Relay(result.GetRequiredValue(socket), result.GetRequiredValue(session), result.GetRequiredValue(port), result.GetValue(owner)));
        Add(relayCommand);
        var url = new Argument<string>("url");
        var reason = new Argument<string>("reason");
        var cancelCommand = new Command(BrowserClient.CancelCommand) { Hidden = true, Arguments = { port, url, reason } };
        cancelCommand.SetAction((result, _) => handlers.Cancel(result.GetRequiredValue(port), result.GetRequiredValue(url), result.GetRequiredValue(reason)));
        Add(cancelCommand);
    }
}
