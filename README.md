# QueueCanary

A native Mac dashboard and menu bar app for watching GitHub Actions capacity and queues, built with [OAHU](https://github.com/AdamEssenmacher/oahu/tree/macos).

**Try it offline** on an Apple silicon Mac with the [build prerequisites](#try-the-mac-app). The demo includes four repositories, a live-updating job table and a menu bar popover. It uses synthetic activity and needs no GitHub login.

```sh
git clone --recurse-submodules https://github.com/AdamEssenmacher/QueueCanary.git
cd QueueCanary
./scripts/mac.sh run
```

**Milestone 6 · Account profiles.** Live mode follows the active GitHub CLI account. The [profile design](docs/monitoring-profiles.md) covers upgrades and account switching. See the [roadmap](https://github.com/AdamEssenmacher/QueueCanary/milestones) and [original implementation plan](docs/plan.md).

## Try the Mac app

The installed build opens in live mode. Choose **Switch to demo** to use the synthetic data at any time.

Use an Apple silicon Mac with macOS 14 or later, .NET 11 SDK (see `global.json`), its macOS workload, and the corresponding Xcode selected. The first build needs NuGet access unless packages are cached. Run these commands from the repository root.

```sh
git submodule update --init --recursive
./scripts/mac.sh install
open "$HOME/Applications/QueueCanary.app"
```

Live mode uses the active github.com account in `gh`. The app looks for `gh` in the folders on `PATH`, then at `/opt/homebrew/bin/gh`, `/usr/local/bin/gh`, `/usr/bin/gh` and `/home/linuxbrew/.linuxbrew/bin/gh`. An app opened from Finder gets a short `PATH`, so on a Mac it is usually found at one of the fixed places. On Windows the shared code looks for `gh.exe` or `gh.cmd` on `PATH`, then for `%ProgramFiles%\GitHub CLI\gh.exe`; no Windows front end exists yet. It runs read-only `gh api` requests. The CLI handles credentials. QueueCanary never requests a token.

Phones and browsers have no GitHub CLI. For those, the shared code can also read GitHub itself over HTTPS with a token the app holds (`GitHubHttp`). It sends the token only to `api.github.com`, makes only GET requests, and reuses unchanged answers, which GitHub does not count against the hourly limit. No front end uses it yet.

The local installer builds Release, checks the signature and installs into `~/Applications`. Quit QueueCanary with ⌘Q before updating. The installer keeps the previous bundle in `artifacts/previous.*`. No login item or notification permission is needed. Launching the installed app opens the live dashboard and uses your saved limits, watchlist and window frame.

QueueCanary stays in the Dock and Command-Tab switcher. Choose the bird on the right side of the menu bar to see your changes and what is in their way. Click a change to list its jobs in the window. Closing the window keeps the monitor running. Click its Dock icon to reopen the dashboard.

| Bird | Meaning |
|---|---|
| No badge | Nothing needs you |
| Blue dot | Your changes are running or in a normal queue |
| Orange with a clock, "Waiting 8m" | One of your jobs has been queued for longer than usual |
| Red with a cross, "Peerless failed" | Your change failed and you haven't opened the popover since |
| Dimmed with a crossed-out signal | GitHub can't be reached |

"Longer than usual" means longer than nine in ten waits over the past week for that kind of runner, and at least five minutes. With fewer than 20 waits recorded, it means ten minutes. Only watched repositories turn the bird orange or red. See the [full rules](docs/design.md#the-bird).

| Shortcut | Action |
|---|---|
| ⌘0 | Show or restore the dashboard |
| ⌘1, ⌘2, ⌘3, ⌘4 | All jobs, queued, running, usage history |
| ⌘F | Search the current list by job, change, workflow, repository, branch, runner label or result |
| Esc | Clear search or dismiss the selected job |
| Return | Open the selected live job on GitHub |
| ⌘R | Refresh or retry a failed check |
| ⌘, | Edit live concurrency references and coverage |
| ⌘D | Show session diagnostics and GitHub status definitions |
| ⌘W, ⌘Q | Close the window, quit the monitor |

**Queued** means GitHub put the job in its queue. That alone cannot identify a runner shortage. **Waiting** means a deployment protection rule is holding it. **Pending** indicates a concurrency group constraint. **Requested** precedes queuing. Only queued jobs count toward queue age and queue totals. See [GitHub’s definitions](https://docs.github.com/en/pull-requests/reference/status-checks).

**View → Session Diagnostics** shows attempted CLI requests, failures, watchlist checks, gaps, and queued jobs that completed or disappeared before a running observation. These counters reset on quit. They cannot detect jobs that appeared and finished between samples. Review the [daily-use checks](docs/daily-use.md) before relying on the monitor for an entire workday.

### Usage history

Choose **Usage history** in the live sidebar. Start with **Hosted macOS**, then compare **All hosted** or choose the contributor account. Select the last hour, 24 hours or seven days. Turn off **Fit samples** to see the entire window, including time before monitoring began. Click or drag on the chart to inspect running and queued counts.

- **Time at or above limit** estimates how much monitored time had all slots occupied. Each complete reading holds until the next complete reading in the same session, at most 165 seconds later. The percentage uses seconds with a known positive reference. The saved reference at each observation applies even if you later change settings. Unmeasured time never becomes idle time.
- **Full periods** counts separate stretches at or above that reference in the window. A sustained stretch counts once. **Peak running** uses the highest complete sample. One sample alone can establish a peak but cannot establish a duration.
- **Gaps** appear on sleep, restart, account or watchlist changes, failed capacity checks and long gaps between samples. Capacity uses all successfully covered repositories for that owner, including background activity. Discovery and polling times differ. Contributor visibility remains partial.
- **Queue waits** summarize standard hosted jobs in watched repositories by start time. Each wait runs from when GitHub created the job to when a runner started it, so slow checks, sleep and restarts don't shorten it. If the app sees a job held for approval or by another run, its wait starts at the first check after release. A job first seen already running counts only if it was created since the last check, because GitHub doesn't say how long it was held. A job first seen in the queue may include an earlier hold. Jobs that never got a runner, such as those skipped or cancelled in the queue, are excluded, as are ongoing waits and jobs a rerun carried over. A job cancelled after it started still counts. Waits recorded by earlier versions may be too short, and expire within seven days. Waits for self-hosted and other runners are saved by their labels but not shown yet. Median and nearest-rank 95th percentile are shown alongside the count and maximum. Still-waiting jobs appear separately.
- The database is local at `~/Library/Application Support/QueueCanary/history.sqlite3`. It keeps up to seven days of timestamped capacity readings, references, owner and profile identifiers, and watched job timing records with numeric IDs and repository display names. Records expire across all profiles on the next observation write or when live mode opens.
- For finished runs in watched repositories, the same database also saves the pull request or commit title, number, branch, commit ID, source repository, the account that started the run, workflow name, result and times. For their jobs it saves the name, runner labels, result and times. **This includes private repositories you watch.** It also records which failed runs you have seen in the popover, so the bird doesn't repeat them after a restart. For each watched repository it saves the owner, name and the time monitoring began, which stay until you remove the repository or clear history. Logs and credentials are never saved.
- At launch, after sleep, when you add a repository and about once an hour, the app lists the past seven days of finished runs in watched repositories. This finds runs that finished while it wasn't watching. It loads jobs for missed failures only, five runs at a time. It also looks for recent failures in runs created up to 35 days before that, such as one approved late. GitHub lists at most 1,000 runs per search, so a very busy repository may not reach back seven days. Capacity history is never reconstructed.
- **Usage history → … → Clear saved history** removes the current profile’s usage, waits, changes, jobs and alerts after confirmation. Only the time of clearing remains, so older runs aren’t saved again. Monitoring continues and saves new records, including the names of the repositories you still watch. Saved changes can expire up to an hour early. The database file is rewritten without cleared changes and expired ones. Backups and disk snapshots may still hold earlier copies.
- An earlier version of QueueCanary can open the same database, but it won’t expire or clear saved changes. Clear them before going back to one.
- New installations start collecting when live mode runs. No historical data is reconstructed. Closing the dashboard leaves recording active. Quit the menu bar app or switch to the offline demo to stop recording.

### Capacity and reference limits

1. Open **Limits** (Command-comma) and edit **Hosted macOS** and **All hosted**. Both are positive whole numbers up to 100,000. Mac jobs use both pools, so the Mac reference cannot exceed the total. Choose **Save** to update the current estimate across the window and popover. This changes only QueueCanary. New profiles start at 5 Macs and 20 total. Counts above either reference remain visible.
2. For profiles with a contributor repository, use the owner picker to compare independent estimates. Choosing a repository selects its owner. The popover's Mac meter shows the signed-in owner. In the original profile, TobiasBuchholz starts with Plugin.Firebase and unknown limits. Enter optional references or opt in to checking other public repositories for that owner. Their coverage is always partial.
3. Click the repository count or open **Limits → Repository coverage** for the source list, sample ages, errors, API budget and **Check now**. Only accessible owned repositories are counted. Private repositories accessible to the signed-in account can appear in the local UI. The background inventory stays in memory. macOS user defaults store the starting repository names, watchlist, references and discovery preference per account. The window frame is shared.
4. Expand **Other repositories** to see active jobs outside the watchlist. Counts estimate observed standard hosted jobs, excluding explicit self-hosted and unknown runners. The oldest sample age describes the selected owner's estimate. Different repositories are read at different times.

### Live mode

The original account keeps OAHU, Peerless, GoogleApisForiOSComponents and Plugin.Firebase, its saved selection, limits and history. Other accounts start with up to four owned repositories in alphabetical order, including accessible private repositories. This initial list persists. The [repository picker](https://github.com/AdamEssenmacher/QueueCanary/issues/5) will support adding other repositories. If you own none, the app offers retry and demo mode.

To change accounts, run `gh auth switch --hostname github.com` in Terminal, then press ⌘R. Each profile uses its own preferences and history partition keyed to the GitHub account ID. QueueCanary checks the account again before publishing refreshed data. If the identity changes mid-refresh, retry to connect to the new account.

- Select a repository, job status or runner filter. Select a job and press Return or **Open on GitHub** to open the exact job. Runs without job records appear separately in the workflows menu. Watched repositories include jobs in active attempts, the newest completed run among the latest ten, and newly finished attempts for a final refresh. Other sources contribute active jobs only.
- **Change** names the pull request or push behind each job. Search matches its title, number or branch. Runs from one pull request share a change across commits. Scheduled and manual runs stand alone. Changes don't affect capacity totals. **Completed** also lists finished jobs the app loaded in the last 24 hours, including before a restart. Their titles are [saved on this Mac](#usage-history) for up to seven days.
- **Watchlist** toggles the profile’s starting repositories and remembers the selection. Removing an owned repository moves it into background discovery. Other observations stay visible, and coverage remains partial until the next inventory check. The bird's wait and failure alerts cover watched projects only.
- Queue age starts when GitHub created the job, or at the first check after a hold is released. A failed repository read retains existing rows, marks them stale, excludes them from fresh estimates and labels incomplete coverage. Temporary network failures and rate limits leave the last verified data visible as stale. Signing out, switching accounts or receiving an invalid identity clears the previous view. An owner with no successful observations shows unknown usage. The live history and the synthetic replay use separate data sources.
- **Refresh** or Command-R checks now. Automatic checks wait 30 seconds after a refresh with a visible window or popover, and 120 seconds while hidden. Waiting, pending and requested run searches use a slower cadence. Requests are coalesced and failures back off. Closing the window keeps polling. Switch to demo or quit to stop.
- Background scans check queued and in-progress runs about every ten minutes, with up to two repositories in parallel. The client checks the remaining core API budget before discovery and between batches of eight repositories. It defers background work below 20% of the hourly budget or 100 requests, whichever is higher, and slows watched polling to five minutes until reset. The next watched refresh can restart discovery.
- Active job rows stay in memory. Wake leaves a gap in history and triggers a fresh check unless a retry is pending. If GitHub rate-limits the login check, automatic refresh waits at least five minutes before retrying. Press ⌘R to recheck the login and resume polling if the verified account has budget. Editing the watchlist also respects pending retries. Switching back preserves the original account’s cooldown. Reopening the app reuses the current instance. Choose **Connect with gh** in the demo to resume live monitoring.

### Try the replay

Quit the installed app first and use `./scripts/mac.sh run` for a fresh offline launch or choose **Switch to demo** in the live dashboard. The replay needs no GitHub access.

1. Pause and restart. Choose **All jobs** and select **Moves (4, selected)**. The inspector shows the workflow, run, attempt, branch, labels and elapsed time. Click a column heading to sort.
2. Step forward once. At 15 seconds, expand **Other repositories** to see why Adam's Mac estimate reached 5/5. The bird turns orange. Open it to see which changes hold the Macs.
3. Step again. At 30 seconds, Peerless fails, the bird turns red and the selected OAHU job starts. Its identity survives the reorder. A status filter can hide the row when its status changes.
4. At 45 seconds Plugin.Firebase starts independently. Step to 50 seconds to lose the connection, which dims the bird, then 57 for recovery. The next step restarts the loop. Stepping and restarting preserve pause.
5. Choose **Self-hosted** to isolate the two Google jobs. The capacity gauges and chart always describe Adam's hosted jobs. The table includes both owners. Use the chart's own controls to switch between all hosted and hosted macOS jobs over one hour or one day. The chart combines a fixed simulated history with the current sample.

### Build and test

For Rider, run `./scripts/mac.sh prepare` once and open `QueueCanary.slnx`. Repeat preparation after changing the OAHU pin, Xcode or the checkout path. The script also supports the following commands.

| Command | Purpose |
|---|---|
| `dotnet run --project tests/QueueCanary.ReplayTests` | Check every second of the replay, owner isolation, stable keys, stale samples, controls, GitHub API fixtures, GitHub over HTTPS with a token, temporary SQLite storage and 250,000 random mixes of runs against the popover's rules. |
| `dotnet run --project tests/QueueCanary.ReplayTests -- --live` | Run the offline suite and read the active account’s initial repositories through GitHub CLI. This manual check ignores saved settings. |
| `./scripts/mac.sh live-smoke` | Scan owned repositories, change the Mac reference to 8 in isolated preferences, check two live refreshes, exercise history filters with temporary storage and verify the timer in demo mode. |
| `./scripts/mac.sh build` | Build and verify the local signature without launching. |
| `./scripts/mac.sh smoke` | Replay 100 jobs across 50 popover cycles in light and dark appearances. Verify selection, app menus and dashboard reopening. |
| `./scripts/mac.sh host-smoke` | Build and run the upstream OAHU macOS smoke app independently. |

The default debug build is under `src/QueueCanary.macOS/bin/Debug/net11.0-macos/osx-arm64/QueueCanary.app`. This is a locally signed development build.

## How it works

- [History analysis](src/QueueCanary.Core/HistoryAnalysis.cs) computes time-weighted usage and wait statistics before reducing chart points. [Usage store](src/QueueCanary.App/UsageStore.cs) uses the system SQLite library.
- [Core](src/QueueCanary.Core/Activity.cs) groups distinct hosted jobs by workflow owner. [Replay](src/QueueCanary.App/Replay.cs) supplies synthetic events and history.
- [Changes](src/QueueCanary.Core/Changes.cs) groups workflow runs into pull requests and pushes for display. See the [design proposal](docs/design.md).
- [Glance](src/QueueCanary.Core/Glance.cs) works out the bird, the popover's rows and what each wait is blamed on. [Past work](src/QueueCanary.Core/PastWork.cs) supplies usual waits and run times.
- [Discovery](src/QueueCanary.GitHub/OwnerDiscovery.cs) separates personal and public owner queries. [Owner monitor](src/QueueCanary.App/OwnerMonitor.cs) schedules scans and builds capacity summaries.
- [GitHub reader](src/QueueCanary.GitHub/ActionsFeed.cs) follows paginated runs and per-attempt jobs. [Live session](src/QueueCanary.App/LiveMonitor.cs) owns refresh and publishing on the UI thread.
- [Shared .NET model](src/QueueCanary.App/Monitor.cs) defines one OAHU contract for both data sources. The app owns the session. Each screen gets a short-lived view model.
- [AppKit host](src/QueueCanary.macOS/AppDelegate.cs) owns the status item, timer, popover and window. Each surface owns a separate OAHU container. The status item stays subscribed after both close.
- [SwiftUI screen](src/QueueCanary.macOS/Screens/Sources/Screens/MonitorScreen.swift) reads the generated observable model and sends actions back to C#. Generated Swift stays out of version control.
- [Host test](src/QueueCanary.macOS/HostSmoke.cs) checks the bridge, 50 popover cycles with a dashboard open, and the subscription count after each close. The script checks SwiftUI's reported samples too.

## Temporary source integration

The `external/oahu` submodule pins the macos branch at a specific commit. The host is not yet packable there. [OahuMac.targets](build/OahuMac.targets) invokes the upstream generator, uses OAHU's Swift archive script for macOS and embeds the three frameworks. The script caches runtime XCFrameworks under `artifacts/` and links them into the local Swift package. To force a rebuild after editing OAHU locally, remove the generated `artifacts/runtime.version` stamp and run preparation again.

When OAHU ships the Mac package and build targets, replace the source references and temporary targets with the supported packages. Keep the consumer smoke test.

## Contributing

See the [contribution guide](CONTRIBUTING.md) for the offline tests, native checks and written PR reviews. QueueCanary is available under the [MIT License](LICENSE).
