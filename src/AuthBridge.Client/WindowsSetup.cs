using System.Security.Principal;
using System.Text;
using AuthBridge.Common;

namespace AuthBridge.Client;

internal static class WindowsSetup
{
    internal static bool Elevated()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        using var user = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
    }

    // Never write through a user-controlled path from an administrator session.
    public static StateDirectory StateDir { get; } = new(Elevated()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AuthBridge")
        : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    internal static string Settings(string executable) => $$"""
        if (!$env:BROWSER) { $env:BROWSER = {{PowerShell.Quote(executable)}} }
        if (!$env:AZURE_CORE_ENABLE_BROKER_ON_WINDOWS) { $env:AZURE_CORE_ENABLE_BROKER_ON_WINDOWS = 'false' }
        """;

    public static int Env()
    {
        Console.WriteLine(Settings(Environment.ProcessPath!));
        return 0;
    }

    public static int Shell()
    {
        if (Elevated())
            return Cli.Fail("Refusing to edit a user profile as administrator. Use --env or configure the SSH session environment.");
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(documents))
            return Cli.Fail("No Documents directory for PowerShell profiles. Use --env in the current session.");
        ConfigureProfiles(documents, Environment.ProcessPath!, Console.Out);
        return 0;
    }

    internal static void ConfigureProfiles(string documents, string executable, TextWriter output)
    {
        var block = $"if ($env:SSH_CONNECTION -and !{PowerShell.IsAdministrator}) {{\n{Settings(executable)}\n}}";
        foreach (var edition in new[] { "WindowsPowerShell", "PowerShell" })
        {
            var directory = Directory.CreateDirectory(Path.Combine(documents, edition));
            var path = Path.Combine(directory.FullName, "profile.ps1");
            var content = ReadProfile(path);
            var updated = Setup.WithBlock(content, block);
            if (content != updated)
                File.WriteAllText(path, updated, Encoding.UTF8); // Windows PowerShell needs a BOM for non-ASCII paths.
            output.WriteLine($"{path}: {(content == updated ? "already configured" : "configured")}");
        }
        output.WriteLine("Reconnect SSH or run the PowerShell settings printed by --env.");
    }

    private static string ReadProfile(string path)
    {
        if (!File.Exists(path))
            return "";
        try
        {
            var content = File.ReadAllText(path, new UTF8Encoding(false, true));
            if (content.Contains("# SIG # Begin signature block", StringComparison.Ordinal))
                throw new InvalidDataException($"Cannot edit signed profile {path}. Use --env instead.");
            return content;
        }
        catch (DecoderFallbackException e)
        {
            throw new InvalidDataException($"Cannot read {path} as Unicode. Use --env instead.", e);
        }
    }
}
