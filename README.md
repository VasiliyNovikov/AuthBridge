# AuthBridge

Sign in on remote Linux or Windows machines with your local Windows browser.

> [!NOTE]
> This project is 100% vibe-coded: an AI coding agent wrote all of its code and documentation, directed by a human.
> Review it before you rely on it.

Command-line tools that sign in through a browser — `az login`, Git Credential Manager, the Azure Artifacts
credential provider, or another tool that uses an OAuth loopback redirect to `http://localhost:PORT` — may
have no usable browser in an SSH session. AuthBridge opens their URLs in your local Windows browser,
where you are already signed in, and relays the redirect back to the remote application.

## How it works

### Opening the Windows browser

The Windows helper starts a separate SSH connection to each configured machine. When a remote CLI launches
`BROWSER`, the client sends its request back through that connection. Linux uses a private Unix socket;
Windows uses a named pipe for the same user and elevation level.

```mermaid
flowchart LR
    accTitle: Path of a browser request to the local Windows PC
    subgraph remote["Remote Linux or Windows machine"]
        app["CLI tool"] -->|sign-in URL| client["authbridge client"]
        client --> socket["Unix socket or named pipe"]
    end
    subgraph windows["Windows PC"]
        helper["AuthBridge helper"] -->|opens sign-in URL| browser["Web browser"]
    end
    socket -->|SSH| helper
```

### Returning the sign-in callback

The browser's `localhost` is **your PC**, but the CLI is waiting on **the remote machine**. For a loopback redirect, the helper
listens on the requested port on your PC *before* opening the browser. The client starts a background relay
and exits, so the CLI can serve the callback on the same port on its own machine.

```mermaid
sequenceDiagram
    accTitle: One OAuth loopback callback across the two machines
    participant App as Remote CLI
    participant Relay as Remote relay
    participant Helper as Windows helper
    participant Browser as Windows browser
    participant IdP as Identity provider

    Relay->>Helper: Poll for a callback over the SSH tunnel
    Browser->>IdP: Visit sign-in URL
    IdP-->>Browser: After sign-in, return to localhost:PORT
    Browser->>Helper: HTTP callback to Windows localhost:PORT
    Helper-->>Relay: Return the pending callback request
    Relay->>App: Forward it to remote localhost:PORT
    App-->>Relay: HTTP response
    Relay->>Helper: Send the response over the tunnel
    Helper-->>Browser: Return the CLI's response
```

If no helper is reachable or Windows cannot bind the port, the client uses the redirect URI and state, when
available, to send the waiting CLI an OAuth error instead of leaving it to time out.

## Install

Requirements: a local Windows PC with the OpenSSH client, and key-based SSH access to the remote x64 or Arm64 machine.
`authbridge install-remote` detects Linux or Windows and saves the platform for future connections.
For Linux, `ssh -o BatchMode=yes <host> true` must succeed and installation uses `flock` (util-linux) and GNU coreutils.
For Windows, install the local helper in step 1 below, then follow [Remote Windows](#remote-windows).
If you updated from a version that packaged only Linux clients, rerun the installer once to copy the new Windows client files.

### With an AI agent

Copy this prompt into a coding agent running on your Windows machine (for example GitHub Copilot CLI), and fill in
how you reach your Linux machines:

```text
Set up AuthBridge (https://github.com/VasiliyNovikov/AuthBridge) so that browser sign-ins on my Linux machines open
in my Windows browser. I reach each Linux machine with these ssh arguments, one machine per line:
<OPTIONS AND DESTINATION, e.g. -p 2222 user@devbox>
If they are still a placeholder, ask me for them. Run .\authbridge commands in %LOCALAPPDATA%\Programs\AuthBridge.
Do step 2 once, and the other steps for each machine.

1. If `ssh -G <the ssh arguments>` prints a remotecommand line, add `-o RemoteCommand=none` to the ssh arguments.
   Then check that `ssh -o BatchMode=yes <the ssh arguments> true` succeeds; if it does not, stop and explain how
   to set up key-based SSH access.
2. Install AuthBridge, or update it, by running this in PowerShell 7 (pwsh) if it is installed, or else in Windows
   PowerShell:
   irm https://raw.githubusercontent.com/VasiliyNovikov/AuthBridge/main/install.ps1 | iex
3. Run `.\authbridge install-remote <name> <the ssh arguments>`, where <name> is this machine's name in
   %USERPROFILE%\.authbridge\config.json if it is already there, or else a new short name.
4. Run `.\authbridge remote <name> --setup-all`. It sets up the shell, and Git Credential Manager and the Azure
   Artifacts credential provider if they are installed (NuGet then needs ~/.local/bin on PATH, which Ubuntu's default
   ~/.profile provides).
5. Confirm that `.\authbridge status` shows the tunnel as connected and that `.\authbridge remote <name> --status`
   succeeds; if not, check %USERPROFILE%\.authbridge\host.log. Then tell me to open a new SSH session, or to run
   `eval "$(~/.local/bin/authbridge --env)"` in sessions that are already open.
```

### With PowerShell

1. Download the latest release and run its `authbridge install`, which installs it in
   `%LOCALAPPDATA%\Programs\AuthBridge`, adds it to your `PATH`, and starts the helper now and at logon. Use PowerShell 7
   (`pwsh`) if you have it: on managed devices, Microsoft Defender can block Windows PowerShell 5.1 from starting
   programs that it has just downloaded.

   ```powershell
   irm https://raw.githubusercontent.com/VasiliyNovikov/AuthBridge/main/install.ps1 | iex
   ```

2. In a new terminal, connect a Linux machine (`devbox` is a name of your choice; the remaining arguments go to `ssh`):

   ```powershell
   authbridge install-remote devbox -p 2222 user@devbox.example.com
   ```

   `install-remote` copies the client to `~/.local/bin/authbridge` and exports `BROWSER` in `~/.profile` and
   `~/.bashrc`. Repeat it for more machines.

3. Open a new SSH session on the Linux machine, or run `eval "$(~/.local/bin/authbridge --env)"` in one that is
   already open. Browser sign-ins now open in your Windows browser.

To install without the script, extract `authbridge-win-x64.zip` (`authbridge-win-arm64.zip` on ARM64 Windows) from the
[latest release](https://github.com/VasiliyNovikov/AuthBridge/releases/latest) to any folder, and run
`.\authbridge install` there.

Optional integrations, run on the Linux machine, or from Windows as `authbridge remote devbox --setup-gcm` and so on.
`--setup-all` sets up the shell and each integration whose tool is installed.

| Command | Effect |
| --- | --- |
| `authbridge --setup-gcm` | Git Credential Manager signs in with the browser instead of a device code. |
| `authbridge --setup-nuget` | The Azure Artifacts credential provider (`dotnet restore --interactive`) does the same. `~/.local/bin` must be on `PATH`. |

### Remote Windows

Use a Windows SSH server that accepts remote commands without a terminal and preserves binary standard streams.
The remote PC needs Windows PowerShell 5.1, not WinUI, WSL or a separate .NET installation. On the **local PC**:

```powershell
authbridge install-remote winbox user@winbox.example.com
authbridge remote winbox --status
```

The installer copies `authbridge-client.exe` to
`%LOCALAPPDATA%\Programs\AuthBridge` on the remote machine. An already elevated SSH session uses
`%ProgramFiles%\AuthBridge` instead; AuthBridge never requests elevation. Use the same remote account and
elevation for the helper connection and your terminal. The client is distinct from the local helper `authbridge.exe`.

For ordinary, non-elevated OpenSSH sessions, setup adds an SSH-only block to the current user's Windows PowerShell
and PowerShell 7 profiles. It sets `BROWSER` to the client and `AZURE_CORE_ENABLE_BROKER_ON_WINDOWS` to `false`
only when unset or empty. This selects Azure CLI's external browser flow instead of Web Account Manager (WAM).
Open a **new** SSH PowerShell session and run `az login`. The remote CLI handles the sign-in and keeps its own
credentials. Apps that require a broker or an embedded browser do not use `BROWSER`.

For an existing session, `-NoProfile`, PowerShell remoting or elevated shells, run `authbridge remote winbox --env`
on the local PC and run the printed settings in the **remote** PowerShell session. Setting variables in the
helper's SSH process alone does not affect a separate shell. Desktop sessions and Azure CLI's saved config are unchanged.

**DevTunnelSvc:** use `host-ssh` (not the interactive-only `host-app`). Give `install-remote` your local
connection arguments, for example `authbridge install-remote winbox -p 2222 app@127.0.0.1`.
With [per-mapping environment settings](https://github.com/VasiliyNovikov/DevTunnelSvc#host-an-ssh-server-for-remote-commands),
use the two `--env` options printed by setup when publishing the SSH mapping. Use the absolute **remote** client
path, not a literal `%LOCALAPPDATA%`. Existing mappings need to be republished to change the variables. Leave
`--load-profile` off: profile output can corrupt the SSH stream. Elevated mappings require separate local
approval and a protected client path. Do not put credentials in mapping options.

## Usage

Run `authbridge --help` for helper or Linux client commands. From the local PC,
`authbridge remote NAME --help` shows the installed client's help. On remote Windows, use
`authbridge-client.exe` for URLs, `--dry-run`, `--status`, `--env` and `--setup-shell`; the GCM and NuGet wrappers are Linux-only.

| Windows | |
| --- | --- |
| `authbridge install` | Install in `%LOCALAPPDATA%\Programs\AuthBridge`, start the helper now and at logon, and add `authbridge` to your `PATH`. |
| `authbridge install-remote NAME [SSH OPTIONS...] DESTINATION` | Detect Linux or Windows, install the matching client and keep a tunnel to it. |
| `authbridge remote NAME ARGS...` | Run the client on that machine, for example `authbridge remote devbox --status`. |
| `authbridge update` | Install the latest release; each remote machine gets the matching client when its tunnel connects. |
| `authbridge start`, `stop`, `status` | Control the background helper; `serve` runs it in the foreground. |

| Linux | |
| --- | --- |
| `authbridge URL...` | Open URLs in the Windows browser (used through `BROWSER`). |
| `authbridge --status` | Show the connected Windows helpers, and which one gets sign-ins. |
| `authbridge --env` | Print the command that sets `BROWSER`; `eval "$(authbridge --env)"` sets it in a shell that was already open. |
| `authbridge --setup-shell`, `--setup-gcm`, `--setup-nuget`, `--setup-all` | Configure the shell and integrations. |

On Windows, the dot on the helper's notification area icon is green when all machines are connected, yellow when some
are, and gray when none are. Right-click and choose **Status** for a live list of machines, tunnel states, last state
changes, client versions, and connection errors. The dialog also shows the helper's version, machine,
PID, listening address, and active relay count. Hover over the icon for a quick summary.
The menu also lets you open the log, exit, or choose **About**. The WinUI 3 menu and windows follow the Windows
app theme, including changes between light and dark while they are open. Windows contrast themes take precedence.
The helper checks for updates at startup and every five minutes using only GitHub's release redirect headers.
If checks fail, it keeps the last known result and waits longer between attempts, up to an hour. The tray menu
shows **Check for updates** when no newer release is known. Choose it to check immediately and get a tray notification;
checking does not install anything. When a newer version is available, its number appears in the menu, for example **Update to 1.2.3**.
Choose it to install the update and restart the helper without opening a terminal.

Check **Auto-update** in the tray menu to install new releases silently when no sign-in relay is active.
It is off by default; the choice is saved as `updateAutomatically` in the Windows `config.json`. If a relay starts
during the download, the helper defers installation until a later check. Uncheck the option to return to manual
updates. Progress and errors from the latest tray update are in `%USERPROFILE%\.authbridge\update.log`.
Run `authbridge update` from a terminal to see progress there.
Windows 11 may first put it among the hidden icons; drag it to the taskbar to keep it in view.

Logs are in `%USERPROFILE%\.authbridge\host.log` and `~/.authbridge/client.log` (elevated Windows client:
`%ProgramFiles%\AuthBridge\.authbridge\client.log`). Tunnels are kept in
`%USERPROFILE%\.authbridge\config.json`, which also accepts a browser command such as
`"browserCommand": ["C:\\Program Files\\Mozilla Firefox\\firefox.exe", "{url}"]`. If an edit is invalid, the running
helper keeps its last valid settings and reports the error in `host.log`; correct the file to apply the change.

## Notes

- To upgrade, run `authbridge update`. On each tunnel connection the helper checks the installed client.
  An upload is verified before it replaces the previous executable; concurrent installs from updated helpers keep
  the newer version. Offline machines catch up when they connect. `authbridge status` shows each machine's client version.
  Versions before 0.1.7 have no `update`; run the install command again instead.
- Dropped SSH connections, for example while a VPN or tunnel service is down, reconnect by themselves: the helper
  retries at least once a minute for as long as needed. Sign-ins in progress continue over the new connection; sign-ins
  started while disconnected fail at once.
- Windows reserves some port ranges, for example for Hyper-V. If an application picks a reserved port, or one
  already serving another sign-in, its new sign-in fails without interrupting the existing session.
- For SSH hosts with a `RemoteCommand` in `~/.ssh/config`, add `-o RemoteCommand=none` to `install-remote`.
- Several Windows machines, for example at home and at the office, can connect to the same remote machine. Sign-ins
  open on the one whose keyboard or mouse was used most recently; `authbridge --status` on Linux shows which one that
  is. Keep them on the same version with `authbridge update`.
- The control API listens on `127.0.0.1` only, and requires a custom header that web pages cannot send.

## Development

[ARCHITECTURE.md](https://github.com/VasiliyNovikov/AuthBridge/blob/main/ARCHITECTURE.md) describes process
boundaries, the control protocol, and the relay lifecycle.
[TESTING.md](https://github.com/VasiliyNovikov/AuthBridge/blob/main/TESTING.md) summarizes the test suites and manual checks.
[AGENTS.md](https://github.com/VasiliyNovikov/AuthBridge/blob/main/AGENTS.md) covers build and test commands and the code layout.
