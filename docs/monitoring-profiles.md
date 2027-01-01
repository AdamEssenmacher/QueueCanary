# Live monitoring profiles

The offline demo stays deterministic. It can start without GitHub CLI and never reads or writes a live profile. Switching to Live resolves the active github.com account through `gh api user`. QueueCanary must never switch accounts on the user's behalf.

## Identity and storage

- Use GitHub's numeric user ID to select preferences and the SQLite account partition. Use the login for display and owner queries. A login alone can change hands.
- Preserve the original installation's SQLite account key for its original numeric ID. Read the previous watchlist and limit preferences only for that account. Keep those keys intact for rollback.
- Keep the four original live repositories available to that profile. Other accounts start from their own repository inventory. Until the repository picker lands, use up to four owned repositories in name order as a starting selection. Keep the selection stable across launches.
- Keep macOS and total hosted references, contributor references and public discovery preferences with the profile. Default public discovery to off.

## Switching safely

Refresh after changing the active account in GitHub CLI. Invalidate the previous owner scan, history report and selection before showing a new account. Reject results if identity changes during a read. Previously queued disk operations finish against the account that scheduled them. A missing login or empty inventory must never substitute the demo's repositories.

## Monitoring invariants

1. **Account isolation.** A verified numeric ID selects a profile, its history and its polling deadlines. Check identity again before publishing a batch. A confirmed switch discards the batch and its pending pause. A temporary identity failure leaves the previous view stale. A failed login lookup alone cannot charge the previous account.
2. **Retry deadlines.** Scheduled polling, wake and watchlist edits respect both the connection retry and the watched account deadline. Background scans have their own deadline and require a verified watched snapshot. Preserve a limit reported by the underlying read if its identity recheck times out.
3. **Manual recovery.** ⌘R can check identity immediately. A healthy account can resume polling. A paused account can only check identity until its watched deadline. A manual owner scan cannot bypass a discovery pause.
4. **Observation preservation.** Reconcile edits by owner and case-insensitive repository ID. Keep unrelated observations and owner errors. A newly watched repository leaves background coverage before publication. A removed owned repository stays in the denominator pending inventory. Only public discovery may add a contributor repository to background coverage.
5. **Coverage honesty.** Count each fresh job once for its owner. Keep stale rows visible and exclude them from capacity. An unknown or changed inventory stays partial until a verified list replaces it. Report gaps when any source is stale, missing or affected by a scan error. Contributor coverage always describes the configured visible subset.
6. **History integrity.** Complete capacity samples require a nonempty verified inventory with all sources checked and no outstanding issue. Incomplete coverage records a break. Discarded or unverified batches produce no measurements. A temporary login failure hides background readings without discarding them. Once the same account is verified, readings up to 15 minutes old count again without another scan. A watched refresh alone cannot revalidate background jobs after sleep, a discovery error or expiry.
7. **Lifecycle consistency.** Sleep cancels every reader. Sleep and watchlist changes start new history segments. Wake keeps pending deadlines and stale rows. A canceled reader must never publish late results, write history or apply a pending pause.
8. **Saved changes.** Saved runs belong to one verified account and are display only. They never enter capacity, queue waits or coverage. Nothing is saved until the profile's earlier records have loaded, because a fresh read can know less than the saved copy. A failed write is retried with the next one. Clearing also discards loads and retries already in progress. A clear the disk refuses runs again before anything else touches that profile. Saved results that did not pass are rechecked with GitHub while they are listed, so reruns and deletions reach them: about every ten minutes in the first hour after they finish, then hourly.
9. **Catching up.** Listing missed runs follows a watched refresh and never delays one. It waits for both the watched and background deadlines, and a pass already running stops when either is set. It shares the background scan's budget check and needs a fresh watched reading. It verifies identity before keeping anything, and reacts to an account switch or sign-out as the background scan does. It adds no capacity reading. GitHub searches by creation time, so failures among older runs need a search of their own. A failed list is retried after ten minutes and is not reported as an outage. Being listed counts as a recheck, so watched refreshes don't reread a run the list just confirmed.
10. **Old failures.** Each watched repository has a starting time, saved with its account. It is set at the first successful refresh, even if saved records load later, and restarts when the repository is watched again, which is saved at once. Clearing deletes the saved times, and monitoring continues from the time of clearing. Failures that finished before it are never news.
11. **Queue waits.** A wait runs from GitHub's creation time to its start time and is recorded once per job, however the job ends. A runner must have taken it, because GitHub gives a start time even to jobs that never got one. The job must have been seen in the queue, or created since the previous check began, because approvals and other holds are missing from GitHub's times. Time the app saw a job held is left out. Waits measured before saved records load are kept until then. Waits are kept apart by runner type: hosted macOS, other hosted, and each set of labels for the rest.

## Offline transition matrix

[MonitoringTransitions.cs](../tests/QueueCanary.ReplayTests/MonitoringTransitions.cs) runs each cell with a fresh session, two in-memory history partitions and a controlled clock. The table shows which reads the event should initiate. Each case starts after a successful five-repository inventory and the indicated fault. A login limit is a one-shot failure. The unavailable login fails again on manual retry. The switch always goes to a healthy second account and back.

| Event | Healthy | Login limited | Watched limited | Discovery limited | Identity unavailable |
| --- | --- | --- | --- | --- | --- |
| Automatic refresh | Watched | None | None | Watched | None |
| ⌘R | Watched | Watched | Identity only | Watched | Identity only |
| Add a watch | Both | None | None | Watched | None |
| Remove a watch | Both | None | None | Watched | None |
| Switch account | New profile | New profile | New profile | New profile | New profile |
| Sleep and wake | Both | None | None | Watched | None |
| Check now | Discovery | None | Discovery | None | None |

“Both” means a watched refresh followed by discovery. “None” still permits local edits. The watched-limit fixture retains other verified watched sources, so a separate owner scan is eligible. The matrix checks read counts, owner isolation, running Macs, stale rows, deadlines, history breaks and recovery. For pending retries it advances to one second before the deadline and then to the deadline itself.

## Regression checks

Exercise a fresh login, the original profile, a switch in flight, a return to the original account, and the offline demo with fixture responses and isolated history. Check both the dashboard and status item with the native smoke test. Repository selection, onboarding and support for multiple contributor owners are separate follow-ups.
