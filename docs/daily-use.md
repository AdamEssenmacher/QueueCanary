# Daily-use checks for Milestone 5

The local Apple silicon build opens in live mode. See the [install instructions and shortcuts](../README.md). Keep only one instance running against the personal history database. The automated live smoke test uses its own database and in-memory settings.

## Recorded on December 29, 2026

| Check | Result |
|---|---|
| Release install | Local signature verified. Two launches opened a single process in the user Applications folder. |
| Native app | macOS reported regular activation. The accessibility tree contained the QueueCanary application menu and Dock item. Closing the dashboard left the monitor alive. Pressing the Dock item reopened the dashboard. Command-Tab from Finder activated QueueCanary. |
| Keyboard | Command-F focused the search field. Command-D showed diagnostics. Command-4 opened the chart. Command-1 returned to the job list. |
| Replay | 100 jobs, 50 popover cycles, one dashboard, light and dark appearances. The selected OAHU job stayed selected across a change in status and position. No AppKit reentrancy warnings. Closing both surfaces returned screen subscriptions to baseline. |
| Resident memory | The test process used 261, 290 and 326 MiB at cycles 5, 25 and 50. After closing and forcing a collection in the test it used 312 MiB. The short test does not establish whether memory stabilizes. |
| Live checks | The first scan covered 49 of 50 personal repositories and produced a history gap. A subsequent test covered 50 of 50. Two watched refreshes and discovery made 156 CLI requests with zero failures. No queued jobs were observed completing or disappearing between samples in that run. |
| Idle activity | With both surfaces closed for 3.5 seconds the process used 22.5 ms of CPU time and published no clock ticks. This short measurement excludes scheduled network activity. |
| History | Isolated live checks exercised filters and clearing. The installed app added a session to the existing personal database. Prior sessions remained present. |
| Recovery | Offline fixtures exercised suspend, failed wake, stale rows, manual retry, and a missed transition. |

## Workday validation still open

- Record Command-D counters after the first scan and again before quitting. Compare skipped starts, disappearances and gaps with several known Actions runs. Note any jobs invisible to polling.
- Use Activity Monitor to compare memory and CPU after initial loading, an hour of normal use, repeated window cycles and a full day. Include at least one hidden interval longer than two minutes and one ten-minute background scan.
- Check a real sleep and wake. Existing rows should stay visible as stale until refreshed. Sleep should break the history line. Check reconnection when the network returns.
- With VoiceOver, navigate from the sidebar to capacity, job rows and usage history. Verify announced states and queue ages. Review both appearances with Reduce Motion enabled, including the status item popover.
- Keep distribution, notarization, login items and notifications separate from this local build.
