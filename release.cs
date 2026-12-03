#!/usr/bin/env dotnet
#:include eng/Repository.cs
// Publishes self-contained, single-file binaries and release packages to ./artifacts.
// Usage: dotnet release.cs [version]
using System.IO.Compression;

if (!OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("Building the Windows packages needs the WinUI XAML compiler on Windows.");

var version = args is [var value] ? value : "0.0.0-dev";
var root = Repository.Root;
var artifacts = Path.Combine(root, "artifacts");
var staging = Path.Combine(artifacts, "staging");
if (Directory.Exists(artifacts))
    Directory.Delete(artifacts, recursive: true);

// Linux clients, which the Windows packages also carry for 'authbridge install-remote'.
List<string> clients = [];
foreach (var rid in new[] { "linux-x64", "linux-arm64" })
{
    clients.Add(Path.Combine(artifacts, $"authbridge-{rid}"));
    File.Copy(Path.Combine(Publish("AuthBridge.Linux", rid), "AuthBridge.Linux"), clients[^1]);
}

foreach (var rid in new[] { "win-x64", "win-arm64" })
{
    var output = Publish("AuthBridge.Windows", rid);
    // authbridgew.exe is the same program marked as a GUI app (PE subsystem 2), so the helper runs without a console window.
    var exe = File.ReadAllBytes(Path.Combine(output, "authbridge.exe"));
    exe[BitConverter.ToInt32(exe, 0x3C) + 0x5C] = 2;
    File.WriteAllBytes(Path.Combine(output, "authbridgew.exe"), exe);
    foreach (var file in clients.Concat([Path.Combine(root, "README.md"), Path.Combine(root, "LICENSE")]))
        File.Copy(file, Path.Combine(output, Path.GetFileName(file)));
    ZipFile.CreateFromDirectory(output, Path.Combine(artifacts, $"authbridge-{rid}.zip"));
}
Directory.Delete(staging, recursive: true);

string Publish(string project, string rid)
{
    var output = Path.Combine(staging, rid);
    if (Repository.Dotnet("publish", Path.Combine("src", project), "-c", "Release", "-r", rid, "-o", output, $"-p:Version={version}") != 0)
        throw new InvalidOperationException($"Publishing {rid} failed.");
    return output;
}
