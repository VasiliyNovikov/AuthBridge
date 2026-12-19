# Testing

Run `dotnet test` from the repository root. [CI](.github/workflows/build.yml) runs the [MSTest suite](tests/AuthBridge.Tests)
on Linux x64 and Arm64 and on Windows x64. The suite references both apps. On Linux, the Windows project builds
its non-UI helper code as a non-publishable library: the relay tests still run both sides of the protocol in
one process, without adding WinUI to the shipped client.

- **Unit tests** check CLI argument handling, including each platform's agent help without running command handlers.
  They also cover OS detection on installation, propagation of SSH failures, OAuth redirects and cancellation,
  helper selection, and update decisions.
- **Integration tests** send a callback through the helper and relay over real loopback sockets and check the
  application's response. They simulate tunnel drops to verify the callback is not replayed. A named-pipe test
  uses a duplex stream in place of SSH, pings during a long poll, sends a synthetic form POST and checks marker
  cleanup. Linux tests run shell setup and upload commands through `sh`. Windows tests run the PowerShell profile
  block and exercise Windows SSH upload verification in a temporary directory, not the current installation.
- **Windows tray tests** share one WinUI STA dispatcher. They check status rows, the empty state, themed
  backgrounds, and the position of About's Close button at the bottom right. They open the animated flyout in
  dark and light, check shutdown with an open menu or a replacement requested during dismissal, invoke menu
  update actions (including stale offers), and send real stop and idle-update messages to the test tray.
  They do not install or stop the user's helper.

CI runs two additional kinds of tests:

- **Mutation tests (Linux x64):** The job restores the tools and builds `AuthBridge.slnx` before Stryker analyzes
  project references. Stryker changes selected common and client source files and reruns tests tagged `Mutation`
  to check whether they catch those changes.
- **Package smoke tests (x64 and Arm64):** Both platforms check the version and that `--help` lists their own
  commands. Windows also checks the bundled native client version and PowerShell settings, installs and reinstalls
  the helper and verifies logon and PATH registration.
  It invokes **About** and **Status** through the installed `authbridgew.exe` tray menu and checks their XAML
  content, including that Status has no duplicate tray menu, before verifying graceful shutdown.

## Local checks

Always run the tests locally on Linux as well, even for Windows-only code changes. Before pushing or tagging,
run these checks against the same working tree:

- **Windows x64:** `dotnet test` and `dotnet coupling.cs` exercise WinUI and check the Roslyn metrics.
- **Linux x64** (CI uses Ubuntu 24.04): `dotnet crap.cs` runs the Release tests with Linux coverage and checks
  each method's CRAP score. `dotnet duplication.cs` checks for repeated code, including tests.

On Windows, use `wslc` from PowerShell. Once, create a dual-stack test network. The default bridge can advertise
`::1` for `localhost` without an IPv6 loopback interface, so a connection to a closed port reports the wrong error.

```powershell
wslc network create --ipv6 --subnet fd7a:9301:72b3:1::/64 authbridge-tests
```

Then run this from the repository root. The read-only mount and container-local build include uncommitted
changes without reusing or overwriting Windows build outputs:

```powershell
$sdk = (Get-Content -Raw global.json | ConvertFrom-Json).sdk.version
$copy = 'tar -C /src --exclude=.git --exclude=.vs --exclude=bin --exclude=obj --exclude=artifacts --exclude=StrykerOutput -cf - . | tar -xf -'
$source = 'https://api.nuget.org/v3/index.json' # Use your approved HTTPS mirror if direct NuGet access is blocked.
$checks = 'dotnet nuget update source nuget.org --source "$NUGET_SOURCE"; dotnet crap.cs; dotnet duplication.cs'
wslc run --rm --network authbridge-tests --env "NUGET_SOURCE=$source" --mount "type=bind,source=$($PWD.Path),target=/src,readonly" `
    "mcr.microsoft.com/dotnet/sdk:$sdk" bash -e -o pipefail -c "mkdir /tmp/authbridge; cd /tmp/authbridge; $copy; $checks"
```

A passing Windows suite is not a substitute for the Linux gate, even for Windows-only changes. The analyzer
reads the Windows source too: at zero Linux coverage, a method with complexity 5 scores 30, above the limit
of 25. See [AGENTS.md](AGENTS.md#crap-baseline) for the formula and report location.

## Manual checks

**Interactive Windows preview (source checkout only):** Run `dotnet run --project src\AuthBridge.Windows -c TrayPreview -- --theme Dark`.
Only this non-publishable configuration compiles the preview entry point and fake data. Status opens
with sample connections. Right-click **AuthBridge Demo** in the notification area (possibly under hidden icons)
to open the tray menu. Try **About**, **Auto-update**, or a simulated update.
Close the demo to remove its icon. Omit `--theme` to follow Windows, including live theme changes.

**Manual end-to-end check:** With a live SSH tunnel and a Linux callback listener, run `authbridge --dry-run URL`
on Linux, then request the redirect URI on Windows. The response should come from the Linux listener. CI does not
perform an interactive sign-in.

**Remote Windows:** Use two distinct PCs. From the local helper PC run
`authbridge install-remote winbox <SSH arguments>` and `authbridge remote winbox --status`.
Open a separate SSH login to the same account and elevation, check `BROWSER` and
`AZURE_CORE_ENABLE_BROKER_ON_WINDOWS`, and run `& $env:BROWSER --status`. Repeat the dry run above using
`& $env:BROWSER --dry-run URL` and a Windows callback listener on the remote PC. Check an independent status
request during the relay. With DevTunnelSvc use `host-ssh` with the per-mapping `--env` settings, without
`--load-profile`. Verify an already approved elevated mapping separately; it must use its protected client and
not the ordinary pipe. In an authorized interactive check, run `az login`, finish in the local browser, reconnect
and confirm an authenticated read works without another sign-in. Do not record URLs, codes or tokens.
