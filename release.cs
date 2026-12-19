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

// Keep the WinUI helper and the headless clients separate even when publishing for the same RID.
List<string> clients = [];
foreach (var architecture in new[] { "x64", "arm64" })
{
    var linux = Path.Combine(artifacts, $"authbridge-linux-{architecture}");
    File.Copy(Path.Combine(Publish("AuthBridge.Client", $"linux-{architecture}"), "AuthBridge.Client"), linux);
    var windows = Path.Combine(staging, $"authbridge-client-win-{architecture}.exe");
    File.Copy(Path.Combine(Publish("AuthBridge.Client", $"win-{architecture}"), "AuthBridge.Client.exe"), windows);
    clients.AddRange([linux, windows]);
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
    var output = Path.Combine(staging, project, rid);
    if (Repository.Dotnet("publish", Path.Combine("src", project), "-c", "Release", "-r", rid, "-o", output, $"-p:Version={version}") != 0)
        throw new InvalidOperationException($"Publishing {rid} failed.");
    return output;
}
