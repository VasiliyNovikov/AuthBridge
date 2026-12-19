using System.Security.Cryptography;
using System.Text;
using AuthBridge.Common;

namespace AuthBridge.Host;

/// <summary>Windows SSH commands. The server may interpret the outer command with cmd.exe or PowerShell.</summary>
internal static class WindowsRemote
{
    public const string Executable = "authbridge-client.exe";

    // Resolve paths in the SSH logon, never in the local helper. An elevated connection must not
    // execute the client from the ordinary user's writable installation.
    private const string Location = $$"""
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        trap { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
        $admin = {{PowerShell.IsAdministrator}}
        $base = if ($admin) { [Environment]::GetFolderPath('ProgramFiles') }
                else { Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs' }
        $dir = Join-Path $base 'AuthBridge'
        function ClientVersion($path) {
            [Diagnostics.FileVersionInfo]::GetVersionInfo($path).ProductVersion -replace '\+.*$',''
        }
        """;

    public static string Command(string script)
    {
        var source = $"{Location}\n$client = Join-Path $dir '{Executable}'\n{script}";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(source));
        var command = $"powershell.exe -NoLogo -NoProfile -NonInteractive -OutputFormat Text -EncodedCommand {encoded}";
        if (command.Length > 8100)
            throw new IOException("Windows remote command exceeds the cmd.exe command line limit.");
        return command;
    }

    public static string Run(params string[] arguments) =>
        $"& $client {string.Join(' ', arguments.Select(PowerShell.Quote))}\nexit $LASTEXITCODE";

    public const string Setup = """
        if ($env:SSH_CONNECTION -and !$admin) {
            & $client --setup-shell
        } else {
            Write-Output 'For DevTunnelSvc host-ssh, configure these mapping options:'
            Write-Output "--env `"BROWSER=$client`" --env AZURE_CORE_ENABLE_BROKER_ON_WINDOWS=false"
            Write-Output 'Or set these variables in the SSH PowerShell session:'
            & $client --env
        }
        exit $LASTEXITCODE
        """;

    public const string Probe = """
        if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'Expected a Windows host' }
        [Environment]::GetEnvironmentVariable('PROCESSOR_ARCHITECTURE', 'Machine')
        [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($dir))
        if ([IO.File]::Exists($client)) { ClientVersion $client }
        """;

    internal static RemoteClient.Machine Parse(string[] lines)
    {
        var arch = lines[0] switch
        {
            "AMD64" => "x64",
            "ARM64" => "arm64",
            _ => throw new IOException($"unsupported Windows architecture '{lines[0]}'; expected AMD64 or ARM64"),
        };
        try
        {
            var directory = Encoding.UTF8.GetString(Convert.FromBase64String(lines[1]));
            if (directory is not [_, ':', '\\', ..])
                throw new IOException("Expected an absolute remote Windows installation path.");
            return new(arch, directory, lines.Length > 2 ? AppVersion.WithoutMetadata(lines[2]) : null);
        }
        catch (FormatException e)
        {
            throw new IOException("Invalid remote Windows installation path.", e);
        }
    }

    public static async Task<string> UploadCommandAsync(Stream binary, string version, CancellationToken cancel)
    {
        var hash = Convert.ToBase64String(await SHA256.HashDataAsync(binary, cancel));
        binary.Position = 0;
        return $$"""
            $null = [IO.Directory]::CreateDirectory($dir)
            $tmp = "$client.$([Guid]::NewGuid()).exe"
            try {
                $file = [IO.File]::Open($tmp, 'CreateNew', 'ReadWrite', 'None')
                try {
                    [Console]::OpenStandardInput().CopyTo($file)
                    if ($file.Length -ne {{binary.Length}}) { throw 'Incomplete client upload' }
                    $file.Position = 0
                    $sha = [Security.Cryptography.SHA256]::Create()
                    if ([Convert]::ToBase64String($sha.ComputeHash($file)) -cne '{{hash}}') { throw 'Incorrect client hash' }
                } finally { $file.Dispose() }
                $candidate = ClientVersion $tmp
                if ($candidate -ne {{PowerShell.Quote(version)}}) { throw 'Unexpected uploaded client version' }
                {{Install}}
            } finally { [IO.File]::Delete($tmp) }
            """;
    }

    // A tunnel can still have the old executable mapped. Rename it under the install lock and
    // retry cleanup on a later install if Windows cannot delete it yet.
    private const string Install = """
        $until = [DateTime]::UtcNow.AddSeconds(30)
        do {
            try { $lock = [IO.File]::Open("$client.lock", 'OpenOrCreate', 'Write', 'None') }
            catch [IO.IOException] {
                if ([DateTime]::UtcNow -ge $until) { throw }
                Start-Sleep -Milliseconds 100
            }
        } until ($lock)
        try {
            $old = "$tmp.authbridge-old"
            if ([IO.File]::Exists($client)) {
                $current = ClientVersion $client
                if ([version]($current.Split('-')[0]) -ge [version]($candidate.Split('-')[0])) { $current; return }
                [IO.File]::Move($client, $old)
            }
            try { [IO.File]::Move($tmp, $client) }
            catch {
                if ([IO.File]::Exists($old)) { [IO.File]::Move($old, $client) }
                throw
            }
            foreach ($path in [IO.Directory]::EnumerateFiles($dir, 'authbridge-client.exe.*.authbridge-old')) {
                try { [IO.File]::Delete($path) } catch [IO.IOException] { } catch [UnauthorizedAccessException] { }
            }
            $candidate
        } finally { $lock.Dispose() }
        """;
}
