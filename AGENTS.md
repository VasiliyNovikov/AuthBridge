# AGENTS.md

Guidance for AI agents and contributors working on this repository. User documentation is in `README.md`.

Keep the [architecture specification](ARCHITECTURE.md) and [testing specification](TESTING.md) in sync with the
code. If a change affects the design, behavior, or tests they describe, update the relevant spec in the same change.

## Build and test

Requires the .NET 11 SDK (pinned in `global.json`).

```shell
dotnet test              # builds and runs the tests (MSTest on Microsoft.Testing.Platform)
dotnet crap.cs           # runs the Release tests with coverage and checks every method's CRAP score
dotnet coupling.cs       # reports and gates all six Roslyn code metrics
dotnet duplication.cs    # reports and gates repeated code in all C#, including tests and these scripts
dotnet release.cs 1.2.3  # self-contained single-file binaries (trimmed clients) and release zips in ./artifacts
```

Always run the tests locally on Linux as well, even for Windows-only code changes. On Windows hosts, use
`wslc` (the WSL Container CLI) to run `dotnet crap.cs` with the SDK pinned in `global.json`. This runs the
Linux Release suite and CI's coverage gate; a Windows test run is not a substitute. See the
[local checks](TESTING.md#local-checks) for the command and the other checks to run before pushing or tagging.

Warnings are errors, including trimming warnings. CI (`.github/workflows/build.yml`) runs unit tests on x64 and Arm64
Linux and x64 Windows, and builds all packages on Windows with `release.cs` (the WinUI XAML compiler needs Windows). Each package runs on its native architecture:
both apps print their version and platform-specific help, and the Windows runners check the executable's version resource, install the helper,
repeat installation in place, verify its logon command and user PATH entry, and stop it. For a `vX.Y.Z` tag, CI
publishes those same packages as a GitHub release.

`code-metrics-baseline.props` is the single source for the Roslyn, CRAP, duplication and mutation gate thresholds.

The root scripts are file-based apps that share `eng/Repository.cs` through `#:include`. It finds the repository root,
reads that baseline, clears outputs that an earlier run left in `artifacts/`, and starts child builds with the `dotnet`
that runs the script, so that they use the SDK from `global.json`.

### CRAP baseline

The Ubuntu 24.04 x64 test job runs `dotnet crap.cs` instead of running the tests twice. The script restores the
repo-local Crap4DotNet tool and analyzes all three projects under `src` (not tests, build scripts, `bin`, or `obj`) using Cobertura
coverage from Coverlet's MTP extension. Crap4DotNet prefers branch coverage and falls back to line coverage when
branch data is unavailable. Compiler changes such as runtime async can therefore change the measured scores without
changing source complexity. The `crap-analysis` CI artifact and local `artifacts/crap/` directory contain `report.json`
with the method scores and matching warnings, and `coverage.cobertura.xml`.

A method's score is `complexity^2 * (1 - coverage)^3 + complexity`, where coverage is a fraction. CI fails if any
method scores **above** `crapMethodThreshold`, and the log lists those methods.
[Crap4DotNet](https://github.com/7Factor/crap4dotnet#what-is-crap) defaults to a per-method cutoff of 30; keep our
stricter 25. CI measures on Linux x64; other platforms' coverage can differ.

### Roslyn code metrics

The production build and the CI report use the same Roslyn limits:

| Scope | Metric | Passing limit | `dotnet build` rule |
| --- | --- | ---: | --- |
| Type | Class coupling (distinct referenced types, including library types) | at most 54 | CA1506 |
| Type | Depth of inheritance | at most 4 | CA1501 |
| Method | Maintainability index | at least 48 | CA1505 |
| Method | Cyclomatic complexity | at most 10 | CA1502 |
| Method | Source lines (including blank lines) | at most 46 | CI only |
| Method | Executable lines (Roslyn's estimate from operations) | at most 28 | CI only |

[Microsoft's complexity guide](https://learn.microsoft.com/visualstudio/code-quality/code-metrics-cyclomatic-complexity)
cites 10 as a starting point, not the SDK's looser warning default. The other limits track this project:
the [coupling guide](https://learn.microsoft.com/visualstudio/code-quality/code-metrics-class-coupling) cites 9 in
one study but explicitly rejects a universal cap; [inheritance guidance](https://learn.microsoft.com/visualstudio/code-quality/code-metrics-depth-of-inheritance)
suggests roughly 5–6, already looser than 4. On Microsoft's [0–100 maintainability scale](https://learn.microsoft.com/visualstudio/code-quality/code-metrics-values)
green starts at 20. The same guide defines both line counts but sets no numerical cutoff: use them alongside
complexity, not as a reason to remove whitespace or comments.

`src/.globalconfig` enables the four SDK analyzers for all production projects. `src/Directory.Build.targets` writes their
limits to `CodeMetricsConfig.txt` under `obj` and passes it to the compiler as an additional file. Do not edit that
generated file. A diagnostic over a ceiling or below the floor fails the build because warnings are errors. The
project-wide config also enables CA1509 so malformed analyzer thresholds fail the build rather than disabling the
checks. The test project and build scripts do not opt in. An ordinary build does not run the reporting script.

The Windows x64 job runs `dotnet coupling.cs` to check all six [Roslyn metrics](https://learn.microsoft.com/visualstudio/code-quality/code-metrics-values)
across the common, client, and Windows helper Release compilations and produce one report. The build
and report share thresholds, but the SDK does not diagnose generated source and CA1501 excludes `System` namespaces
from the inheritance chain. The report retains
the full depth and counts generated members of partial types (notably the `Json` serialization context).
Its method limits apply to methods, constructors and accessors with their own declaration in project source,
excluding source-generator output and primary constructors, for which Roslyn reports the whole type's source span.

Equality passes. Any worse extreme fails CI and blocks tagged releases; adding more types or methods is not itself a
failure. The log names a worst symbol for each metric. The `class-coupling` artifact and local `artifacts/coupling/`
contain `report.json` (per-type dependencies and per-method measurements) and `observed.json` (the six extremes,
keyed by baseline property name), including when a limit is crossed. To tighten a limit, copy its improved value
from `observed.json` into `code-metrics-baseline.props` in a reviewed change. CI never rewrites the baseline.

### Duplicated code

The Ubuntu x64 job also runs `dotnet duplication.cs`. It lexes all C# in the repository with Roslyn, including the
tests and these scripts but not `bin`, `obj`, `artifacts` or `StrykerOutput`. `WINDOWS` is defined so the WinUI
tests are included along with both applications. Using directives are ignored.

A clone is a sequence of at least `minCloneTokens` (25) tokens, about two lines of code, that appears more than once.
Whitespace, comments and line breaks cannot hide a copy, but different names or literals make code distinct. Matches
that overlap within one file count once. Any clone fails CI, which blocks tagged releases. A repeated constant or a
single short call is below the threshold and still needs review.

The `duplication` artifact and local `artifacts/duplication/report.json` list each clone's token count and the file and
lines of every copy. Replace a reported copy with a shared helper or a local function rather than raising the threshold.

### Mutation testing

From the repository root, run `dotnet tool restore`, `dotnet build AuthBridge.slnx`, then `dotnet stryker`.
Stryker analyzes project references before its own build. Build first so it can resolve packages and project
outputs on a clean checkout. `stryker-config.json` selects the solution and lists the common and client source
files to mutate. The Microsoft.Testing.Platform runner selects tests marked
`[TestCategory("Mutation")]`. Open `StrykerOutput/<run>/reports/mutation-report.html` to see which changes the
tests missed; the JSON report is in the same directory. To reproduce the POSIX quoting result, run on Linux:
the test passes the quoted path through a real `sh` and is skipped on other platforms.

The relay target exercises forwarding, listener lifetime, session polling, reconnects and client ownership.
Mutations Stryker cannot compile are reported separately and do not count as detected.

`concurrency` runs 8 test hosts, twice the CI runner's 4 vCPUs, because most mutant runs wait on sockets, the relay's
2-second retry or a hung test's timeout. The hosts run side by side, and each is reused for many mutants:

- A test that needs connections refused holds its port with `ReserveClosedPort`. `FreePort` picks a port for the helper
  to listen on below the operating systems' ephemeral ranges, because Linux often hands a port it has just released
  to the next caller, even in another process.
- Static initializers in mutated files carry `// Stryker disable once all`. A reused host never runs them again, and
  a new host would keep a mutated value for later mutants, killing them falsely.

The `mutation` job in `build.yml` runs on Ubuntu 24.04 x64 for pull requests, pushes to `main`, and `v*` tags.
It uploads both reports as `mutation-reports`. A missing report, a target with no killed mutants, or an **overall
mutation score** below the `detectedMutants / validMutants` baseline fails the build and blocks tagged releases.
There are no per-file score floors. From the repo root, `dotnet check-mutation-score.cs <mutation-report.json>` applies
both report checks. Use a report from Linux: elsewhere `PosixShell.cs` has no killed mutants.

The gate compares the exact fraction of detected mutants (killed or timed out) among valid mutants (detected,
survived, or not covered); the displayed percentages are rounded only for readability. We enforce 80/100,
[Stryker.NET's default "good" reporting threshold](https://stryker-mutator.io/docs/stryker-net/configuration/#threshold-high-number),
not its default build-breaking threshold (zero). The baseline counts express a ratio, not a required mutant count.
To raise the floor, update both counts in a reviewed change using repeatable Linux x64 results. CI never rewrites them.

## Layout

The Windows helper and the headless Linux/Windows client share a .NET library. Each app has its own entry point
and references only `AuthBridge.Common`. Their managed assemblies have distinct names so the in-process relay
tests can load both. The client is installed as `authbridge` on Linux and `authbridge-client.exe` on Windows.

- `src/AuthBridge.Windows/`: `HostCommands` handles the Windows CLI; `HelperHost` runs the control API (`Helper`),
  loopback relay sessions (`RelaySession`), reverse SSH tunnels (`Tunnel`), and notification area icon (`TrayIcon`).
  `AboutDialog` owns its dialog resources, `RemoteClient` manages the client on a remote machine, `GitHubReleases`
  fetches releases, and `InstalledPackage` replaces the local files.
- `src/AuthBridge.Client/`: client commands (`ClientCommands`), browser requests and background worker handoff
  (`BrowserClient`), discovery (`Bridge`), forwarding (`Relay`), Windows named pipes (`PipeBridge`) and
  PowerShell setup (`WindowsSetup`), plus Linux shell, Git Credential Manager and NuGet setup and wrappers.
- `src/AuthBridge.Common/`: minimal HTTP/1.1 server and messages, control API protocol and client, OAuth URL helpers,
  release version information (`AppVersion`), shared CLI behavior, logging and state directory handling.
- `tests/AuthBridge.Tests/`: a few focused tests, including an in-process relay round trip (`RelayTests`). Reuse the
  setup in `TestSupport.cs`: temporary directories, loopback servers, helpers, settings, update offers and console
  redirection.
- `eng/Repository.cs`: what the root file-based apps (`crap.cs`, `coupling.cs`, `duplication.cs`, `release.cs` and
  `check-mutation-score.cs`) share.
- `install.ps1`: the installer behind `irm ... | iex`. It only downloads the latest release and runs its
  `authbridge install`, and it must also run in Windows PowerShell 5.1.

## Conventions

- Write code that both human contributors and AI agents can understand and maintain. Use descriptive names, keep
  related behavior together, and make control flow easy to follow.
- Apply SOLID principles pragmatically: give each component a clear responsibility and make its dependencies explicit.
  Add an interface or layer only when it makes a concrete change easier to implement or test.
- Use System.CommandLine for the CLI and WinUI 3 for the Windows tray UI; otherwise use only the base class library.
  Register wire types in the source-generated `Json` context in `src/AuthBridge.Common/Protocol.cs`; on-disk Windows
  settings use `HostConfigJson` in `src/AuthBridge.Windows/HostConfig.cs`.
- Package versions, including those of the file-based apps, live only in `Directory.Packages.props` (central package
  management): `PackageReference` items and `#:package` directives name a package without a version. `global.json`
  pins the SDK and MSTest.Sdk, and `dotnet-tools.json` the CRAP and Stryker tools.
- Bump `Protocol.Version` for incompatible control API changes; both machines must run the same version. When a tunnel
  first connects, the helper replaces an older client with the one in its package, and never downgrades one, so that
  helpers of different versions do not undo each other's updates.
- Keep tests few and focused; extend the existing test classes.
- Text files use LF line endings (`.gitattributes`).

## Gotchas

- Windows children inherit every inheritable handle. `HostCommands.LaunchHelper` clears the inherit flag on the standard
  handles before it starts the helper; otherwise `authbridge start` never finishes when its output is redirected.
- `release.cs` derives `authbridgew.exe` from `authbridge.exe` by setting the PE subsystem to GUI, so the helper
  started at logon has no console window. Keep `ProjectPriFileName` set to `resources.pri`: a PRI named for
  the console executable cannot be found when the windowless helper opens its XAML windows.
- Only the Windows helper references WinUI and publishes untrimmed. The tray handles Explorer's `TaskbarCreated`.
  The separate hidden control window keeps the `AuthBridgeTray` caption and stop/idle-update messages so a new
  command can find and stop an older helper. Look up the caption and verify the PID, not the window class.
- Automatic updates are opt-in. After staging a release, the automatic updater must get the tray's idle-close
  acknowledgement before replacing files. The helper checks the preference and active relays again at that point;
  a cached ping with zero sessions is not enough.
- Windows 11 keeps an icon's first tooltip as its name, so `StatusIcon` adds the icon with the tooltip `AuthBridge`
  before it sets the status.
- `AuthBridge.ico` is the executable's icon and a bundled content file used by WinUI and the badged tray icon.
  `AppContext.BaseDirectory` locates extracted UI resources; `InstalledPackage.Running` locates the release files.
- Windows cannot overwrite or delete a running or memory-mapped executable, even shortly after its process exits, but
  it can rename one. `InstalledPackage` therefore writes each new file beside the old one, renames the old one to
  `*.authbridge-old`, and moves the new one into place; the helper deletes the old files when it starts.
- Microsoft Defender attack surface reduction rules on managed devices can block Windows PowerShell 5.1 from starting
  an executable that it has just downloaded or extracted ("Access is denied"); PowerShell 7 was not blocked in
  testing. The docs therefore recommend PowerShell 7 for `install.ps1`.
- Applications such as MSAL wait for their browser command to exit before they serve the redirect, so the client relays
  in a detached background process (`__relay`) that does not hold the caller's standard streams.
- Each tunnel connection gets a new remote socket or pipe, so a relay whose tunnel dropped finds its helper again, by machine
  name and process id passed by the browser client, through the reconnect callback of `Relay.RunAsync`. Until the
  reply arrives the helper retains the outstanding request; reconnecting workers retry the reply, not the OAuth callback.
- Only mark a tunnel connected after the remote command confirms its socket or pipe. Client checks belong to that
  connection and must be cancelled and awaited when it ends. An upload must verify both length and executable version
  before comparing versions and renaming under the remote install lock.
- Windows targets exchange control messages over non-PTY SSH stdio. Keep stdout binary-clean and use
  `PipeOptions.CurrentUserOnly` on both ends. Never mix elevated and ordinary clients or their installation paths.
- With several Windows machines connected to one remote machine, `Bridge` pings every tunnel endpoint at once and prefers
  the helper whose PC had keyboard or mouse input most recently (`GetLastInputInfo`), so that sign-ins open where the
  user is. The tunnel of a PC that has gone to sleep can accept connections without answering, so once one helper has
  answered, the others get only a second more.
- When the helper cannot relay a redirect (not connected, or HTTP 409 because Windows reserves the port), the client
  sends the waiting application an OAuth error (`OAuth.CancelRequest`) so that it fails at once.
- `--gcm` and `--nuget-plugin` replace the process via `execvpe`. Git Credential Manager and MSAL.NET offer browser
  sign-in only in desktop sessions, so the wrappers set a placeholder `WAYLAND_DISPLAY` or `DISPLAY` while the helper is
  connected.
- On Linux, the state directory comes from the passwd entry rather than `$HOME`, which tools sometimes override.
- For manual end-to-end tests, `authbridge --dry-run URL` on Linux sets up a relay without opening a browser; requests
  to the URL's `redirect_uri` port on Windows then reach that port on Linux.
