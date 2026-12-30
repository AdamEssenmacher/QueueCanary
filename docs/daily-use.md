# Daily-use checks for Milestone 5

The local Apple silicon build opens in live mode. See the [install instructions and shortcuts](../README.md). Keep only one instance running against the personal history database. The automated live smoke test uses its own database and in-memory settings.

## Recorded on December 29, 2026

| Check | Result |
|---|---|
| Release install | Local signature verified. Two launches opened a single process in the user Applications folder. |
| Native app | macOS reported regular activation. The accessibility tree contained the QueueCanary application menu and Dock item. Closing the dashboard left the monitor alive. Pressing the Dock item reopened the dashboard. Command-Tab from Finder activated QueueCanary. |
| Keyboard | Command-F focused the search field. Command-D showed diagnostics. Command-4 opened the chart. Command-1 returned to the job list. |
| Replay | 100 jobs, 50 popover cycles, one dashboard, light and dark appearances. The selected OAHU job stayed selected across a change in status and position. No AppKit reentrancy warnings. Closing both surfaces returned screen subscriptions to baseline. |
| Resident memory | The test process used 261, 290 and 326 MiB at cycles 5, 25 and 50. After closing and forcing a collection in the test it used 312 MiB. The [memory investigation](#memory-investigation) below follows up on this initial finding. |
| Live checks | The first scan covered 49 of 50 personal repositories and produced a history gap. A subsequent test covered 50 of 50. Two watched refreshes and discovery made 156 CLI requests with zero failures. No queued jobs were observed completing or disappearing between samples in that run. |
| Idle activity | With both surfaces closed for 3.5 seconds the process used 22.5 ms of CPU time and published no clock ticks. This short measurement excludes scheduled network activity. |
| History | Isolated live checks exercised filters and clearing. The installed app added a session to the existing personal database. Prior sessions remained present. |
| Recovery | Offline fixtures exercised suspend, failed wake, stale rows, manual retry, and a missed transition. |

## Memory investigation

The original resident-memory increase included both delayed release of native views and memory the process kept available for reuse. The Apple host deliberately leaves the view controller usable after its OAHU container closes. See [OahuContainer.Dispose](../external/oahu/src/hosts/apple/OahuContainer.cs) and the [Swift screen close path](../external/oahu/src/swift/OahuSwiftUI/Sources/OahuSwiftUI/OahuScreen.swift). QueueCanary owns the lifetime of its single-use AppKit presentations.

### Reproduction

From a logged-in Mac session run `CONFIGURATION=Release ./scripts/mac.sh smoke`. This uses a separate process and synthetic data. It opens the dashboard, exercises 50 popovers during 100-job updates, closes both surfaces, then reopens the dashboard. The smoke check now tracks the Swift models in a weak table and requires zero previous models when the dashboard reopens. It also checks OAHU screens, subscriptions and selection. No explicit garbage collection occurs during this test.

### Diagnostic runs

These observations came from separate instrumented Release processes on this Mac. Native allocation totals use `malloc_zone_statistics` across zones. Process resident memory includes additional pages and can remain high after objects have been freed. Class counts come from macOS `heap --noContent`. Figures are rounded, and timing, warm-up and system caches can change absolute values.

| Offline workload | Observation |
|---|---|
| 150 OAHU containers created and disposed without presentation | After collection, no managed containers or controller wrappers remained. Native heap samples at 10, 50 and 100 contained zero Swift monitor models and hosting controllers. |
| 150 updates of one open dashboard, without popovers | After collection, the managed heap measured 2.77 MiB at both 10 and 150 updates. Native allocations went from 32.4 to 31.4 MiB. |
| 50 popover-only cycles, before forced collection | Original 67.3 MiB allocated. Disposing only the popover left 60.6 MiB and only the controller left 65.7 MiB. Disposing both left 17.0 MiB. After collection the original fell to 16.8 MiB. |
| 30 popover-only cycles, native heap | The original retained 30 popovers, 30 hosting controllers and 30 Swift models. Explicit cleanup left zero of each before any forced collection. |
| 250 popover cycles while a 100-job dashboard refreshed | With explicit popover cleanup, resident memory at cycles 50, 100, 150, 200 and 250 was 248.4, 249.2, 249.3, 249.8 and 249.8 MiB. No collection was forced between these readings. |
| Final Release smoke test, profiling harness removed | Resident memory was 249, 253 and 272 MiB at cycles 5, 25 and 50. It was 257 MiB after closing. The weak table found zero surviving closed Swift models without forcing garbage collection. |
| 20 dashboard opens and closes | The original retained 20 windows, controllers and Swift models and used 141.2 MiB of native allocations. The fix left zero of each and 20.8 MiB before forced collection. |

The popover and its controller must both be disposed. For the dashboard the same cleanup alone left 20 Swift models. Keeping the original window factory, observing the AppKit close notification directly in place of the .NET window event, and releasing the window and controller on the next main-loop turn resolved this. The tests isolate the application lifecycle behavior. They do not identify a specific internal .NET runtime defect or exclude unrelated growth in long-running live sessions.

## Workday validation still open

- Record Command-D counters after the first scan and again before quitting. Compare skipped starts, disappearances and gaps with several known Actions runs. Note any jobs invisible to polling.
- Use Activity Monitor to compare memory and CPU after initial loading, an hour of normal use, repeated window cycles and a full day. Include at least one hidden interval longer than two minutes and one ten-minute background scan.
- Check a real sleep and wake. Existing rows should stay visible as stale until refreshed. Sleep should break the history line. Check reconnection when the network returns.
- With VoiceOver, navigate from the sidebar to capacity, job rows and usage history. Verify announced states and queue ages. Review both appearances with Reduce Motion enabled, including the status item popover.
- Keep distribution, notarization, login items and notifications separate from this local build.
