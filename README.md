# QueueCanary

A native Mac menu bar app for watching GitHub Actions capacity and queues, built with [OAHU](https://github.com/AdamEssenmacher/oahu/tree/macos).

**Milestone 1 · Interactive offline demo.** Watch OAHU, Peerless, GoogleApisForiOSComponents and Plugin.Firebase in a shared 60-second replay. All activity and history are simulated in memory. No sign-in, GitHub traffic or changes to workflows. See the [plan](docs/plan.md) for the live monitor.

## Try the Mac app

Use an Apple silicon Mac with macOS 14 or later, .NET 11 SDK (see `global.json`), its macOS workload, and the corresponding Xcode selected. The first build needs NuGet access unless packages are cached. Run these commands from the repository root.

```sh
git submodule update --init --recursive
./scripts/mac.sh run
```

The dashboard opens on launch. Click the menu bar bird to see the longest observed wait and repository counts. Select a project in the popover to focus its jobs in the dashboard. Closing the dashboard leaves the demo in the menu bar. Choose **Quit** on either surface to exit.

### Try the replay

1. Pause and restart. Choose **All jobs** and select **Moves (4, selected)**. The inspector shows the workflow, run, attempt, branch, labels and elapsed time. Click a column heading to sort.
2. Step forward once. At 15 seconds, expand **Other repositories** to see why Adam's Mac estimate reached 5/5.
3. Step again. At 30 seconds, Peerless finishes and the selected OAHU job starts. Its identity survives the reorder. A status filter can hide the row when its status changes.
4. At 45 seconds Plugin.Firebase starts independently. Step to 50 seconds for a stale observation, then 57 for recovery. The next step restarts the loop. Stepping and restarting preserve pause.
5. Choose **Self-hosted** to isolate the two Google jobs. The capacity gauges and chart always describe Adam's hosted jobs. The table includes both owners. Use the chart's own controls to switch between all hosted and hosted macOS jobs over one hour or one day. The chart combines a fixed simulated history with the current sample.

### Build and test

For Rider, run `./scripts/mac.sh prepare` once and open `QueueCanary.slnx`. Repeat preparation after changing the OAHU pin, Xcode or the checkout path. The script also supports the following commands.

| Command | Purpose |
|---|---|
| `dotnet run --project tests/QueueCanary.ReplayTests` | Check every second of the replay, owner isolation, stable keys, stale samples and controls. |
| `./scripts/mac.sh build` | Build and verify the local signature without launching. |
| `./scripts/mac.sh smoke` | Run the app in test mode in a logged-in Mac session. Its windows appear briefly. |
| `./scripts/mac.sh host-smoke` | Build and run the upstream OAHU macOS smoke app independently. |

The app bundle is under `src/QueueCanary.macOS/bin/Debug/net11.0-macos/osx-arm64/QueueCanary.app`. This is a locally signed development build.

## How it works

- [Core](src/QueueCanary.Core/Activity.cs) groups distinct hosted jobs by workflow owner. [Replay](src/QueueCanary.App/Replay.cs) supplies synthetic events and history.
- [Shared .NET model](src/QueueCanary.App/Monitor.cs) defines one OAHU contract and the simulated capacity source. The app owns the session. Each screen gets a short-lived view model.
- [AppKit host](src/QueueCanary.macOS/AppDelegate.cs) owns the status item, timer, popover and window. Each surface owns a separate OAHU container. The status item stays subscribed after both close.
- [SwiftUI screen](src/QueueCanary.macOS/Screens/Sources/Screens/MonitorScreen.swift) reads the generated observable model and sends actions back to C#. Generated Swift stays out of version control.
- [Host test](src/QueueCanary.macOS/HostSmoke.cs) checks the bridge, 50 popover cycles with a dashboard open, and the subscription count after each close. The script checks SwiftUI's reported samples too.

## Temporary source integration

The `external/oahu` submodule pins the macos branch at a specific commit. The host is not yet packable there. [OahuMac.targets](build/OahuMac.targets) invokes the upstream generator, uses OAHU's Swift archive script for macOS and embeds the three frameworks. The script caches runtime XCFrameworks under `artifacts/` and links them into the local Swift package. To force a rebuild after editing OAHU locally, remove the generated `artifacts/runtime.version` stamp and run preparation again.

When OAHU ships the Mac package and build targets, replace the source references and temporary targets with the supported packages. Keep the consumer smoke test.
