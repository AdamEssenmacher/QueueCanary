# QueueCanary

A native Mac menu bar app for watching GitHub Actions capacity and queues, built with [OAHU](https://github.com/AdamEssenmacher/oahu/tree/macos).

**Milestone 4 · Saved usage and queue waits.** Monitor OAHU, Peerless, GoogleApisForiOSComponents and Plugin.Firebase through the existing GitHub CLI login. Background discovery checks other accessible repositories owned by AdamEssenmacher. See the [implementation plan](docs/plan.md).

## Try the Mac app

Use an Apple silicon Mac with macOS 14 or later, .NET 11 SDK (see `global.json`), its macOS workload, and the corresponding Xcode selected. The first build needs NuGet access unless packages are cached. Run these commands from the repository root.

```sh
git submodule update --init --recursive
./scripts/mac.sh live
```

Live mode uses the active github.com account in `gh` and expects `AdamEssenmacher` for this developer profile. The app looks for GitHub CLI at `/opt/homebrew/bin/gh`, `/usr/local/bin/gh` or `/usr/bin/gh`. It runs read-only `gh api` requests. The CLI handles credentials. QueueCanary never requests a token.

The dashboard opens on launch. Click the menu bar bird to see the longest observed wait and repository counts. Select a project in the popover to focus its jobs in the dashboard. Closing the dashboard leaves the monitor in the menu bar. Choose **Quit** on either surface to exit.

### Usage history

Choose **Usage history** in the live sidebar. Start with **Hosted macOS**, then compare **All hosted** or choose the contributor account. Select the last hour, 24 hours or seven days. Turn off **Fit samples** to see the entire window, including time before monitoring began. Click or drag on the chart to inspect running and queued counts.

- **Time at or above limit** estimates how much monitored time had all slots occupied. Each complete reading holds until the next complete reading in the same session, at most 165 seconds later. The percentage uses seconds with a known positive reference. The saved reference at each observation applies even if you later change settings. Unmeasured time never becomes idle time.
- **Full periods** counts separate stretches at or above that reference in the window. A sustained stretch counts once. **Peak running** uses the highest complete sample. One sample alone can establish a peak but cannot establish a duration.
- **Gaps** appear on sleep, restart, account or watchlist changes, failed capacity checks and long gaps between samples. Capacity uses all successfully covered repositories for that owner, including background activity. Discovery and polling times differ. Contributor visibility remains partial.
- **Queue waits** summarize standard hosted jobs in watched repositories by start time. For each job, the estimated wait runs from the first continuous observation of queued status to GitHub’s reported start. A job can have been queued longer. Jobs that start between checks without ever being observed queued are absent. Cancelled, skipped, interrupted and ongoing waits are excluded. Median and nearest-rank 95th percentile are shown alongside the count and maximum. Still-waiting jobs appear separately.
- The database is local at `~/Library/Application Support/QueueCanary/history.sqlite3`. It keeps up to seven days of timestamped capacity readings, references, owner and profile identifiers, and watched job timing records with numeric IDs and repository display names. No workflow, branch or job titles, logs or credentials are saved. Records expire on the next write. **Usage history → … → Clear saved history** removes the current profile’s stored observations for both owners after confirmation. Monitoring continues.
- New installations start collecting when live mode runs. No historical data is reconstructed. Closing the dashboard leaves recording active. Quit the menu bar app or switch to the offline demo to stop recording.

### Capacity and reference limits

1. Open **Limits** (Command-comma) and edit **Hosted macOS** and **All hosted**. Both are positive whole numbers up to 100,000. Mac jobs use both pools, so the Mac reference cannot exceed the total. Choose **Save** to update the current estimate across the window, status item and popover. This changes only QueueCanary. The developer profile starts at 5 Macs and 20 total. Counts above either reference remain visible.
2. Use the owner picker to compare independent estimates. Choosing a repository selects its owner. The menu bar always shows AdamEssenmacher. TobiasBuchholz starts with Plugin.Firebase and unknown limits. Enter optional references or opt in to checking other public repositories for that owner. Their coverage is always partial.
3. Click the repository count or open **Limits → Repository coverage** for the source list, sample ages, errors, API budget and **Check now**. Only accessible owned repositories are counted. Private repositories accessible to the signed-in account can appear in the local UI. The list is discovered in memory. Only the references and the public discovery preference persist in macOS user defaults.
4. Expand **Other repositories** to see active jobs outside the watchlist. Counts estimate observed standard hosted jobs, excluding explicit self-hosted and unknown runners. The oldest sample age describes the selected owner's estimate. Different repositories are read at different times.

### Live mode

- Select a repository, job status or runner filter. Select a job and press Return or **Open on GitHub** to open the exact job. Runs without job records appear separately in the workflows menu. Watched repositories include jobs in active attempts, the newest completed run among the latest ten, and newly finished attempts for a final refresh. Other sources contribute active jobs only.
- **Watchlist** toggles the four preset repositories for this session. Removing an owned repository moves it into background discovery. The longest observed wait and watched queue count in the menu bar stay focused on watched projects.
- Queue age starts at the first continuous observation. Missing samples interrupt the clock. A failed refresh retains existing rows, marks them stale, excludes them from fresh estimates and labels incomplete coverage. An owner with no successful observations shows unknown usage. The live history and the synthetic replay use separate data sources.
- **Refresh** or Command-R checks now. Automatic checks wait 30 seconds after a refresh with a visible window or popover, and 120 seconds while hidden. Waiting, pending and requested run searches use a slower cadence. Requests are coalesced and failures back off. Closing the window keeps polling. Switch to demo or quit to stop.
- Background scans check queued and in-progress runs about every ten minutes, with up to two repositories in parallel. The client checks the remaining core API budget before discovery and between batches of eight repositories. It defers background work below 20% of the hourly budget or 100 requests, whichever is higher, and slows watched polling to five minutes until reset. The next watched refresh can restart discovery.
- Watchlist selection and detailed job rows stay in memory. For a fresh launch use `./scripts/mac.sh live`. If the demo is already running, choose **Connect with gh** to reuse its window.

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
| `dotnet run --project tests/QueueCanary.ReplayTests` | Check every second of the replay, owner isolation, stable keys, stale samples, controls, GitHub API fixtures and temporary SQLite storage. |
| `dotnet run --project tests/QueueCanary.ReplayTests -- --live` | Run the offline suite and read all four repositories through GitHub CLI. |
| `./scripts/mac.sh live-smoke` | Scan owned repositories, change the Mac reference to 8 in isolated preferences, check two live refreshes, exercise history filters with temporary storage and verify the timer in demo mode. |
| `./scripts/mac.sh build` | Build and verify the local signature without launching. |
| `./scripts/mac.sh smoke` | Run the app in test mode in a logged-in Mac session. Its windows appear briefly. |
| `./scripts/mac.sh host-smoke` | Build and run the upstream OAHU macOS smoke app independently. |

The app bundle is under `src/QueueCanary.macOS/bin/Debug/net11.0-macos/osx-arm64/QueueCanary.app`. This is a locally signed development build.

## How it works

- [History analysis](src/QueueCanary.Core/HistoryAnalysis.cs) computes time-weighted usage and wait statistics before reducing chart points. [Usage store](src/QueueCanary.App/UsageStore.cs) uses the system SQLite library.
- [Core](src/QueueCanary.Core/Activity.cs) groups distinct hosted jobs by workflow owner. [Replay](src/QueueCanary.App/Replay.cs) supplies synthetic events and history.
- [Discovery](src/QueueCanary.GitHub/OwnerDiscovery.cs) separates personal and public owner queries. [Owner monitor](src/QueueCanary.App/OwnerMonitor.cs) schedules scans and builds capacity summaries.
- [GitHub reader](src/QueueCanary.GitHub/ActionsFeed.cs) follows paginated runs and per-attempt jobs. [Live session](src/QueueCanary.App/LiveMonitor.cs) owns refresh and publishing on the UI thread.
- [Shared .NET model](src/QueueCanary.App/Monitor.cs) defines one OAHU contract for both data sources. The app owns the session. Each screen gets a short-lived view model.
- [AppKit host](src/QueueCanary.macOS/AppDelegate.cs) owns the status item, timer, popover and window. Each surface owns a separate OAHU container. The status item stays subscribed after both close.
- [SwiftUI screen](src/QueueCanary.macOS/Screens/Sources/Screens/MonitorScreen.swift) reads the generated observable model and sends actions back to C#. Generated Swift stays out of version control.
- [Host test](src/QueueCanary.macOS/HostSmoke.cs) checks the bridge, 50 popover cycles with a dashboard open, and the subscription count after each close. The script checks SwiftUI's reported samples too.

## Temporary source integration

The `external/oahu` submodule pins the macos branch at a specific commit. The host is not yet packable there. [OahuMac.targets](build/OahuMac.targets) invokes the upstream generator, uses OAHU's Swift archive script for macOS and embeds the three frameworks. The script caches runtime XCFrameworks under `artifacts/` and links them into the local Swift package. To force a rebuild after editing OAHU locally, remove the generated `artifacts/runtime.version` stamp and run preparation again.

When OAHU ships the Mac package and build targets, replace the source references and temporary targets with the supported packages. Keep the consumer smoke test.
