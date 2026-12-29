# QueueCanary

A native Mac menu bar app for watching GitHub Actions capacity and queues, built with [OAHU](https://github.com/AdamEssenmacher/oahu/tree/macos).

**Milestone 2 · Live GitHub Actions.** Follow OAHU, Peerless, GoogleApisForiOSComponents and Plugin.Firebase using your existing GitHub CLI login. The [plan](docs/plan.md) describes later work on owner discovery and saved history.

## Try the Mac app

Use an Apple silicon Mac with macOS 14 or later, .NET 11 SDK (see `global.json`), its macOS workload, and the corresponding Xcode selected. The first build needs NuGet access unless packages are cached. Run these commands from the repository root.

```sh
git submodule update --init --recursive
./scripts/mac.sh live
```

Live mode uses the active github.com account in `gh` and expects `AdamEssenmacher` for this developer profile. The app looks for GitHub CLI at `/opt/homebrew/bin/gh`, `/usr/local/bin/gh` or `/usr/bin/gh`. It runs read-only `gh api` requests. The CLI handles credentials. QueueCanary never requests a token or writes workflow data to disk.

The dashboard opens on launch. Click the menu bar bird to see the longest observed wait and repository counts. Select a project in the popover to focus its jobs in the dashboard. Closing the dashboard leaves the monitor in the menu bar. Choose **Quit** on either surface to exit.

### Live mode

- Select a repository, job status or runner filter. Select a job and press Return or **Open on GitHub** to open the exact job. Runs without job records appear separately in the workflows menu. The table includes jobs in active attempts, the newest completed run among the latest ten, and newly finished attempts for a final refresh.
- **Watchlist** toggles the four preset repositories for this session. Gauges estimate standard hosted jobs in the enabled AdamEssenmacher repositories. Self-hosted and unrecognized runners stay outside these totals. The Free profile provides reference limits. Plugin.Firebase has separate, partial owner coverage.
- Queue age starts at the first continuous observation. Missing samples interrupt the clock. A failed refresh retains existing rows, marks them stale and suppresses incomplete capacity estimates. The live view shows current repository counts. The time-series chart belongs to the demo.
- **Refresh** or Command-R checks now. Automatic checks wait 30 seconds after a refresh with a visible window or popover, and 120 seconds while hidden. Waiting, pending and requested run searches use a slower cadence. Requests are coalesced and failures back off. Closing the window keeps polling. Switch to demo or quit to stop.
- The watchlist and job data are in memory. For a fresh launch use `./scripts/mac.sh live`. If the demo is already running, choose **Connect with gh** to reuse its window.

### Try the replay

Use `./scripts/mac.sh run` for a fresh offline launch or choose **Switch to demo** in the live dashboard. The replay needs no GitHub access.

1. Pause and restart. Choose **All jobs** and select **Moves (4, selected)**. The inspector shows the workflow, run, attempt, branch, labels and elapsed time. Click a column heading to sort.
2. Step forward once. At 15 seconds, expand **Other repositories** to see why Adam's Mac estimate reached 5/5.
3. Step again. At 30 seconds, Peerless finishes and the selected OAHU job starts. Its identity survives the reorder. A status filter can hide the row when its status changes.
4. At 45 seconds Plugin.Firebase starts independently. Step to 50 seconds for a stale observation, then 57 for recovery. The next step restarts the loop. Stepping and restarting preserve pause.
5. Choose **Self-hosted** to isolate the two Google jobs. The capacity gauges and chart always describe Adam's hosted jobs. The table includes both owners. Use the chart's own controls to switch between all hosted and hosted macOS jobs over one hour or one day. The chart combines a fixed simulated history with the current sample.

### Build and test

For Rider, run `./scripts/mac.sh prepare` once and open `QueueCanary.slnx`. Repeat preparation after changing the OAHU pin, Xcode or the checkout path. The script also supports the following commands.

| Command | Purpose |
|---|---|
| `dotnet run --project tests/QueueCanary.ReplayTests` | Check every second of the replay, owner isolation, stable keys, stale samples, controls and offline GitHub API fixtures. |
| `dotnet run --project tests/QueueCanary.ReplayTests -- --live` | Run the offline suite and read all four repositories through GitHub CLI. |
| `./scripts/mac.sh live-smoke` | Check the native dashboard and popover with two live reads, then return to demo mode. |
| `./scripts/mac.sh build` | Build and verify the local signature without launching. |
| `./scripts/mac.sh smoke` | Run the app in test mode in a logged-in Mac session. Its windows appear briefly. |
| `./scripts/mac.sh host-smoke` | Build and run the upstream OAHU macOS smoke app independently. |

The app bundle is under `src/QueueCanary.macOS/bin/Debug/net11.0-macos/osx-arm64/QueueCanary.app`. This is a locally signed development build.

## How it works

- [Core](src/QueueCanary.Core/Activity.cs) groups distinct hosted jobs by workflow owner. [Replay](src/QueueCanary.App/Replay.cs) supplies synthetic events and history.
- [GitHub reader](src/QueueCanary.GitHub/ActionsFeed.cs) follows paginated runs and per-attempt jobs. [Live session](src/QueueCanary.App/LiveMonitor.cs) owns refresh and publishing on the UI thread.
- [Shared .NET model](src/QueueCanary.App/Monitor.cs) defines one OAHU contract for both data sources. The app owns the session. Each screen gets a short-lived view model.
- [AppKit host](src/QueueCanary.macOS/AppDelegate.cs) owns the status item, timer, popover and window. Each surface owns a separate OAHU container. The status item stays subscribed after both close.
- [SwiftUI screen](src/QueueCanary.macOS/Screens/Sources/Screens/MonitorScreen.swift) reads the generated observable model and sends actions back to C#. Generated Swift stays out of version control.
- [Host test](src/QueueCanary.macOS/HostSmoke.cs) checks the bridge, 50 popover cycles with a dashboard open, and the subscription count after each close. The script checks SwiftUI's reported samples too.

## Temporary source integration

The `external/oahu` submodule pins the macos branch at a specific commit. The host is not yet packable there. [OahuMac.targets](build/OahuMac.targets) invokes the upstream generator, uses OAHU's Swift archive script for macOS and embeds the three frameworks. The script caches runtime XCFrameworks under `artifacts/` and links them into the local Swift package. To force a rebuild after editing OAHU locally, remove the generated `artifacts/runtime.version` stamp and run preparation again.

When OAHU ships the Mac package and build targets, replace the source references and temporary targets with the supported packages. Keep the consumer smoke test.
