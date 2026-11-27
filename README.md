# RbxMulti

A Windows launcher that runs several Roblox clients at the same time, each signed in to a different account, with a WPF GUI to start, stop and monitor them.

Version 1.3.

## What it does

- Holds Roblox's single-instance lock (`ROBLOX_singletonMutex`) so more than one client can start.
- Stores each account's `.ROBLOSECURITY` cookie encrypted with Windows DPAPI (current user only) in `%APPDATA%\RbxMulti\accounts.json`.
- Launches a client per account directly: authentication ticket, then a `roblox-player:` launch URI, then the player exe.
- Joins either a private server (from a share link) or a random public server that none of your other running accounts are in.
- Shows every account as a card with status, PID, uptime, server and RAM use.

### Resource and recovery options

| Option | What it does |
| --- | --- |
| Per-account RAM cap | Sets a hard working-set maximum on the client process, plus a "free up memory now" button. |
| Auto-trim | Empties each client's working set every N minutes. |
| Min free RAM | Refuses a launch when free RAM is below the threshold. |
| Capacity readout | Free RAM, average client size, and roughly how many more clients fit. |
| Low CPU priority | Runs clients at Below Normal priority and re-applies it, because the client resets itself to Normal after loading. On by default. |
| Tile windows | Places client windows in a non-overlapping grid. Roblox enforces a minimum window size (about 816x638 here), so the grid uses the real size. |
| Auto-relaunch | Relaunches a dropped client with backoff (10, 20, 40, 80, then 120 s). |
| Crash-loop limit | Gives up on an account after N failures within M minutes. |
| Launch gating | One launch at a time, at least 5 s apart, plus a configurable stagger. |
| Auto-inject with REAL | After each launch or relaunch, clicks Inject in the REAL executor so its AutoExec scripts run in the new client. See below. |
| Import file | Adds many accounts at once from a text file, one per line: `name cookie` or just the cookie (the Roblox username becomes the name). Each cookie is verified, then stored encrypted. |
| Log file | Everything in the log panel is also written to `rbxmulti.log`. |

## REAL executor integration

REAL only runs its `autoexec` scripts in a client after that client is injected, and it does not inject clients it did not launch on its own. With **Auto-inject with REAL** on, RbxMulti clicks REAL's Inject button through Windows UI Automation a set number of seconds after each launch (default 25), then confirms from REAL's `injected-pids.json` that the client was injected. A relaunched client therefore comes back with your farm script running and nobody at the keyboard.

Setup:
1. Put your script in `%LOCALAPPDATA%\Realutoexec`.
2. In REAL, Settings > Client: turn on **Auto Execute**, **Auto Inject** and **Inject All Instances**.
3. Keep the REAL window open (not closed to the tray).
4. Tick **Auto-inject with REAL** in RbxMulti.

Inject clicks are retried up to 3 times, because REAL's UI is not always ready on the first try. Tested on REAL 3.2.3 with two accounts: a killed client was relaunched, injected about 27 s after launch, and an autoexec script ran in it. This depends on REAL's UI (a button named "Inject"), so a REAL update that renames it will break it; the log says "Inject button was not found" when that happens.

## Requirements

- Windows 10 or 11, x64.
- Roblox installed (the stock player). The GUI auto-detects `RobloxPlayerBeta.exe`; you can browse to it if it picks the wrong one.
- Close every running Roblox client and any other multi-instance tool before starting. Only one process can hold the lock.

The release exe is self-contained, so no .NET install is needed.

## Quick start (GUI)

1. Run `RbxMultiGui.exe`.
2. Click **Add account**, enter a name and the account's `.ROBLOSECURITY` cookie. It is verified against Roblox and then stored encrypted.
3. Set the **Place ID** (the root place, not the universe ID, or Roblox returns error 524).
4. Per account, choose **Private** (needs a private-server link in settings) or **Public**.
5. Select accounts and click **Launch selected**, or **Launch all**.

## Command line

```
RbxMulti.exe add <name> [--visible | --file <path>]
RbxMulti.exe list
RbxMulti.exe remove <name>
RbxMulti.exe launch <placeId> [--job <id> | --link <code> | --share <urlOrCode>] [--only a,b] [--stagger <sec>] [--client <path>]
```

`launch` holds the lock until you press Enter.

## Build from source

Needs the .NET 8 SDK.

```
dotnet publish Gui\RbxMultiGui.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o dist-gui
dotnet publish RbxMulti.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o dist
```

## Known limitations

- **Private-server mode:** in testing, the second client in a private-server run closed itself about 87 s after starting. Public mode did not show this. The cause is not identified.
- **Tested on live clients (two accounts, public servers):** RAM cap, CPU priority, window tiling and auto-relaunch all work. Clients stay near the RAM cap; windows cannot be made smaller than Roblox's minimum size.
- **FPS cap:** removed in 1.1. Writing `DFIntTaskSchedulerTargetFps` to `ClientAppSettings.json` made no difference to client CPU on the stock build.
- **Unverified endpoints:** the share-link resolver and the public server list parsing were written from memory of Roblox's web APIs. If Roblox changes them, expect the log to show the raw response.
- Windows efficiency mode (EcoQoS) was tried and removed because the call is rejected on the test machine.

## Security

Cookies grant full access to an account. They are encrypted at rest for your Windows user only and are sent only to `roblox.com` endpoints. Do not share `accounts.json`, and never commit it.

## Disclaimer

Unofficial. Not affiliated with or endorsed by Roblox Corporation. Use only with accounts you own and in line with the game's and Roblox's terms.
