# Testing

Run `dotnet test` from the repository root. [CI](.github/workflows/build.yml) runs the [MSTest suite](tests/AuthBridge.Tests)
on Linux x64 and Arm64 and on Windows x64:

- **Unit tests** check CLI argument handling, including each platform's agent help without running command handlers.
  They also cover OAuth redirects and cancellation, helper selection, and update decisions.
- **Integration tests** send a callback through the helper and relay over real loopback sockets and check the
  application's response. They simulate tunnel drops to verify the callback is not replayed. Linux tests also run
  shell setup and upload commands through `sh`.
- **Windows tray tests** share one WinUI STA dispatcher. They check the status rows, empty state and themed
  backgrounds, open the animated flyout in dark and light, and check shutdown both with an open menu and
  with a replacement requested during dismissal. They also invoke menu update actions (including stale
  offers) and send real stop and idle-update messages to the test tray. They do not install or stop the user's helper.

CI runs two additional kinds of tests:

- **Mutation tests (Linux x64):** Stryker changes selected source files and reruns tests tagged `Mutation` to
  check whether they catch those changes.
- **Package smoke tests (x64 and Arm64):** Linux runs the published client with `--version`. Windows checks the
  executable version and command list, installs and reinstalls the helper, and verifies logon and PATH registration.
  It invokes **About** and **Status** through the installed `authbridgew.exe` tray menu and checks their XAML
  content, including that Status has no duplicate tray menu, before verifying graceful shutdown.

On Linux x64, CI also uses native test coverage for the CRAP complexity gate. The separate Roslyn report runs
on Windows so it measures the WinUI host as well as the client sources. A duplicated code check covers all
C#, tests included, so repeated test setup fails CI as well.
See [AGENTS.md](AGENTS.md#build-and-test) for commands and thresholds.

**Interactive Windows preview (source checkout only):** Run `dotnet run --project src\AuthBridge -c TrayPreview -- --theme Dark`.
Only this non-publishable configuration compiles the preview entry point and fake data. Status opens
with sample connections. Right-click **AuthBridge Demo** in the notification area (possibly under hidden icons)
to open the tray menu. Try **About**, **Auto-update**, or a simulated update.
Close the demo to remove its icon. Omit `--theme` to follow Windows, including live theme changes.

**Manual end-to-end check:** With a live SSH tunnel and a Linux callback listener, run `authbridge --dry-run URL`
on Linux, then request the redirect URI on Windows. The response should come from the Linux listener. CI does not
perform an interactive sign-in.
