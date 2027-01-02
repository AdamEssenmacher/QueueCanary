# QueueCanary design

**Proposal · 30 December 2026 · Steps 1 to 3 of the build order are implemented · The build order is superseded by the [end-state specification](end-state.md)**

QueueCanary should answer one question from the menu bar: **what's happening with my changes, and what's in the way?**

This document describes the next version of the app. The screens are drawn on the [design canvas](https://claude.ai/artifact/Q6GbJ8nXyC6TzyRXYZN3op), which is private to its owner until shared. It replaces the screen design in the [implementation plan](plan.md). That plan's rules for counting jobs, estimating capacity and handling missing data still apply.

## Who it's for

Solo maintainers with several repositories, one personal GitHub account and a tight limit on Mac runners. They open the app to find out:

- Why hasn't my job started?
- Is my change done?
- What is using my Macs?
- Can I push more now?

Small teams and people who manage runners for a company are not the audience for this version.

## What changes from today

| Today | Next version |
|---|---|
| Each row is a job. One push can fill a dozen rows. | Each row is a change: a pull request or a push. Its jobs fold inside. |
| Runner capacity leads the window. | Capacity explains a wait. The meter moves to the popover's footer. |
| Finished jobs sit alongside live ones. | Live and failed changes come first. Passed changes are folded away. **All jobs** shows live jobs only by default. |
| Coverage, sample age and limits are always on screen. | They live in Settings and appear only when missing data makes an answer uncertain. |
| The app is read-only. | It can cancel and re-run after the user allows it. |
| It follows the signed-in account but picks its starting repositories. | Setup lets anyone choose their repositories. |

## What counts as a change

A change is all the workflow runs that belong to the same pull request or push.

| Run | Belongs to |
|---|---|
| `pull_request` or `pull_request_target` | Its source repository and branch. The pull request number is only a label. |
| A push to a branch with a known pull request | That pull request's change |
| Any other push | Its branch and commit |
| Scheduled, manual or anything else | Its own change |

- **Name:** the pull request or run title, with the repository and pull request number or branch underneath.
- **Why the number is only a label:** in live samples from December 2026, GitHub reported it for open pull requests and left it out for closed ones. Grouping by number would split a change when it closed. The app remembers a number it has already seen.
- **New pushes:** the row for a pull request follows its newest commit. Only that commit's runs decide the result, and a workflow that ran twice on it counts once, by its latest run that wasn't skipped. Older runs that are still going stay inside the change because they still hold runners.
- **Mine:** the signed-in account started the first run of any commit in it, including through a coding agent that uses it. A pull request stays mine after someone else pushes to it, and becomes mine once I push to it. Re-running or labelling someone else's change doesn't make it mine. The app only knows commits whose runs it has loaded, so a pull request can stop being mine when my last commit in it is over a day old. Scheduled runs are never mine, because GitHub credits them to whoever last edited the schedule. Everything else is folded into one line unless it holds a runner that the user's work needs.
- **Finished:** no run in the change is queued, running or about to start for two checks in a row. This avoids announcing a result while a follow-up workflow is about to start. A run held for approval doesn't delay the result. If nothing failed and only approvals remain, the change shows "Needs approval" instead of passed.
- **Fixed:** every workflow that failed has since passed for the same pull request, or on the same branch when there is no pull request. A later push counts even though it is its own change.
- **Known limit:** two pull requests that reuse one branch name can appear as one change while runs from both are loaded.

Grouping is for display only. Capacity still counts individual jobs, under the owner of each run.

## The bird

The menu bar icon stays quiet unless the user might want to act.

| Situation | Bird | Notification | Clears when |
|---|---|---|---|
| My change failed | Red, "Peerless failed" | Once, when the change finishes | I open the popover, re-run it or push to the same branch again myself |
| My job is queued for a runner longer than usual | Orange, "Waiting 8m" | Once per change | The job starts or is cancelled |
| My work is running or in a normal line | Blue dot | None | It finishes |
| My change passed | No color | Only after choosing "Tell me when it's done" | Not applicable |
| Someone else's change failed | No color | None | Not applicable |
| GitHub can't be reached | Dimmed | None | It reconnects |

**Details**

- "Longer than usual" means longer than 9 in 10 recent waits for that kind of runner, and at least 5 minutes. Until there are 20 recorded waits, the threshold is 10 minutes.
- Only queued jobs count toward that wait. Jobs held for approval or behind another run aren't short of a runner, so they never turn the bird orange or send a long-wait alert. A change with such a hold doesn't either while another of its jobs is queued: the row shows both reasons.
- Failures within 5 minutes of each other become one notification, such as "3 changes failed". Clicking it opens the popover with those changes first.
- Red beats orange. The popover shows both.
- Opening the popover counts as seeing every failure it lists, including one that arrives while it is open. The failed change stays in the list.
- Pushing again clears the bird, but the failed change stays in the list until it's fixed or a day passes. If the new push fails too, that is a new failure with its own alert.
- The app saves which failures and long waits the user has seen or been told about, so a restart doesn't repeat them.
- After sleep or a lost connection, the app catches up and sends at most one summary notification.
- Failure and long-wait notifications are on by default. macOS asks for permission the first time there is something to send.
- Color is never the only signal. Each state also has its own icon shape and a VoiceOver label.

**When a change is finished**

- Only the workflows that ran for its newest commit decide. An older commit's run doesn't delay the result.
- A run held only for approval counts as finished, because it could stay that way for days. The change stays under Waiting unless another workflow failed. If a job in the held run has failed, the row shows it, but the bird waits for that run to end.
- The bird turns red once a check sees the change finished at least 30 seconds after it ended. That leaves time for a follow-up workflow to start, and works the same after a restart. The popover shows the failure right away.

**What counts as failed**

| GitHub's result | Shown as |
|---|---|
| `failure`, `timed_out`, `startup_failure` | Failed |
| `action_required` | Waiting, "Needs approval" |
| `cancelled`, `stale` | Cancelled, in the folded line |
| `success`, `neutral` | Passed, in the folded line |
| `skipped` | Nothing |

**When a failure leaves the popover**

- Every workflow that failed has passed in a later run on the same branch, which fixes it.
- Or each has failed again in a later change of the user's, which shows it instead. Someone else's failure or push never hides the user's.
- Or a day has passed.

In the last two cases the change moves to Waiting while one of its workflows is still held for approval. A workflow that needs approval before it starts keeps it there for up to a day.

**Repositories that aren't watched** are checked too rarely for alerts. Their changes appear in the popover but never turn the bird red or orange.

The times and counts above are starting points. Review them after a week of real use.

## The popover

One row per change, sorted by what needs attention. This example uses invented changes.

```text
WAITING
  Fix snapshot listener leak                    8m
  Peerless #212 · 8 jobs done
    1 job needs a Mac. OAHU #1093 is using all 5.
    [Open on GitHub]  [Cancel OAHU run…]

FAILED
  Publish Places 9.4                       12m ago
  Google APIs · main · places-publish failed

RUNNING
  Package the Mac host                   ~14m left
  OAHU #1093 · 4 jobs done

3 passed today · 4 from others
--------------------------------------------------
Macs  # # # # #  Full                7 of 20 total
```

- A waiting row says what is in the way and offers the action next to it. Until step 7, the only action is **Open on GitHub**.
- A change is under Waiting when none of its jobs is running, or when a job has been queued for longer than usual. Otherwise it is under Running.
- Rows count the jobs that are done and never give a total. GitHub creates some jobs only after others finish, so a total would grow. The count is left out when some jobs weren't loaded.
- The folded line holds the user's changes that passed or were cancelled today, and other people's changes. Someone else's change gets its own row only while it holds a runner the user is waiting for.
- A job held for approval says "Needs approval". A job held behind another run says "Waiting for an earlier run". Both appear under Waiting without a runner explanation or time estimate. A run in a watched repository that has been queued for ten minutes without getting any jobs says "No jobs were created after 11m" and suggests cancelling it and starting it again.
- The app doesn't guess when a runner will free up. A week of real readings showed that guess was within two minutes less than half the time.
- A failed job appears on its row immediately, even while the rest of the change is running.
- Time estimates come from at least five past runs of the same workflow for the same event. Re-runs, runs that are already late and workflows with too little history show none.
- "Probably" means some of the jobs holding the runners were last seen over 165 seconds ago. "Can't tell" means coverage is incomplete, the owner's limits are unknown or a runner looks free.
- Self-hosted runners have no known limit, so the app says which changes are using them, or that it can't tell.
- Clicking a change's title opens it in the window.

## The window

The window has two main areas. **Changes** is the home view and answers what the popover can't: why did this take so long? **All jobs** monitors everything that is live.

### Changes

```text
All jobs           14  |
Now                    | Fix snapshot listener leak
  Fix snapshot…        | Peerless #212 · pushed 2:12 pm
  Publish Places 9.4   | Waiting 8m for a Mac, longer than your usual 3m.
  Package the Mac host | OAHU #1093 took the last one at 2:30.
Earlier today          |
  Tidy keyed lists     |                2:00     2:15     2:30   Now
  Bump emulator image  | This change
Look back              |   iOS library                      ......|
  Waits and usage      |   macOS restore       ......====         |
                       |   Android tests        =============     |
                       | Your 5 Macs
                       |   Mac 1        ooooooooooooo#############|
                       |   Mac 2        ooooooooooo===############|
                       |   …
                       | . waiting  = this change  # #1093  o #1091
```

- The change's jobs and the Mac slots share one clock. Looking straight down from a wait shows what held the runners.
- Mac rows are slots, not specific machines. The app works them out from job start and finish times.
- A slot is shown as free only when the app knows it was. Repositories that aren't watched are checked about every ten minutes, and their finished jobs aren't loaded. When one of their jobs disappears between checks, its slot shows as unknown from the last time it was seen until the next check.
- **Waits and usage** replaces Usage history. It shows typical waits, busy hours and which repositories use the most Mac time.
- The demo stays available from the menu.

### All jobs

A live table of every queued, waiting, pending, requested and running job the app can see, across all repositories and whoever started it. It suits a second display or a busy day.

```text
All jobs    8 running · 5 queued · 1 pending  Macs 5 of 5 · 7 of 20 total
[Status: live v]  [Repository: all v]  [Runner: all v]        [Find jobs]

Status    Job                  Change          Runner           Time
Queued    iOS library          Peerless #212   xcode-27           8m
Queued    iOS library          Peerless #213   xcode-27           4m
Pending   Publish docs         OAHU            ubuntu-latest      1m
Running   Package Mac host     OAHU #1093      xcode-27          17m
Running   validate             Google APIs     Self-hosted Mac    3m
…
```

- Jobs that haven't started come first, longest wait at the top. Click a column heading to sort by it instead.
- Each job names its change. Selecting a job shows its details, with links to that change and to GitHub.
- Queued, waiting, pending and requested stay separate because they have different causes. Hovering over a status explains it.
- The hosted total leaves out self-hosted jobs, so it can be lower than the number running.
- Finished jobs are hidden by default. A status filter brings recent ones back.
- Workflows that GitHub hasn't created jobs for yet appear as their own rows and are not counted as jobs.
- Rows from repositories checked less often show their age. Waiting, pending and requested jobs in unwatched repositories may be missing because the app doesn't check for those today. The table says so.
- Search covers jobs, changes, workflows, branches, repositories and runner labels.
- A selected job stays selected as rows move.

## First run

Setup is one screen with the answers filled in where possible.

1. **Account.** Use the existing GitHub CLI login. If there isn't one, show `gh auth login` to copy, continue once it succeeds, and offer the demo.
2. **Repositories.** List those with recent Actions activity. Preselect up to four that the user owns, most recently active first. Offer ones they contribute to, unselected, because the owner's other work may not be visible. Show the estimated API use as repositories are added.
3. **Plan.** Ask for the GitHub plan instead of runner limits. Offer Free, Pro and Other, where Other accepts custom numbers.

| Plan | Mac jobs at once | All hosted jobs at once |
|---|---|---|
| Free | 5 | 20 |
| Pro | 5 | 40 |

These come from [GitHub's limits](https://docs.github.com/en/actions/reference/limits), checked on 30 December 2026. GitHub can raise them for an account, so they remain editable.

Each watched repository costs about 450 requests an hour while a window is open, before loading jobs. GitHub usually allows 5,000. As more repositories are watched, the app checks less often to stay within that budget, and setup shows the resulting interval.

After Start, the popover fills in as results arrive and says that other repositories are still being checked. Unwatched repositories the user owns still count toward capacity.

A built-in "Sign in with GitHub" should replace the GitHub CLI requirement before the app is promoted widely.

## Cancel and re-run

- The first use asks whether QueueCanary may make changes on GitHub. It can be turned off in Settings.
- Cancelling always asks for confirmation. It names the run and how many jobs will stop.
- Cancel applies to one workflow run, not to every run in a change. Re-run applies to a run's failed jobs.
- The row shows the request as pending until GitHub reports the new state. A failed request says so and changes nothing.
- The buttons appear only for repositories where the account can write.

GitHub requires the `repo` scope for [both actions](https://docs.github.com/en/rest/actions/workflow-runs) when using a classic token or OAuth app.

## Privacy

Showing yesterday's change means saving more than usage counts. The local database holds change titles, branch names, commit IDs, job names and results. It has a place to record which alerts the user has seen, which the bird uses now and step 4 will use for notifications. It leaves out logs and credentials.

- Keep the seven-day limit and the clear-history command.
- Overwrite cleared and expired records in the database file.
- Keep the README's description of saved data current in any pull request that changes it.
- Notifications show titles, which may come from private repositories. Offer a setting that hides them.

## Build order

**Superseded.** Steps 1 to 3 below were built as written. The rest of the work now follows the pull request stack in the [end-state specification](end-state.md), section 5. The table and the note under it are kept as a record of what steps 1 to 3 delivered.

Each step is its own pull request with offline replay coverage.

| Step | Deliverable | Ready when |
|---|---|---|
| 1. Changes | Read titles, commits, triggering accounts, events and pull requests from workflow runs. Group runs into changes. | Several workflows from one push form one change. A new push updates its pull request's row. Capacity totals do not move. |
| 2. Memory | Save changes, jobs and seen or sent alerts for seven days. Load every recently finished run, not just the newest. | A restart keeps today's failures and which ones were seen. Runs that finish during sleep appear after waking. |
| 3. Popover and bird | Replace the popover and menu bar item. | The replay shows each bird state. A wait names what is holding the runners, or says it can't tell. |
| 4. Notifications | Add the alert rules. | A simulated clock covers thresholds, grouping, clearing, approval holds and waking from sleep. Nothing is announced twice, including after a restart. |
| 5. Window | Replace the dashboard with Changes and its shared timeline. Rework the current table into All jobs. | A selected change or job stays selected through updates. Gaps in the data show as gaps. All jobs matches the capacity totals for the same owner and sample. |
| 6. Setup | Let the user choose repositories, limits and alerts. Live monitoring already follows the signed-in account. | A fresh account reaches a useful popover without editing code. |
| 7. Cancel and re-run | Add the first write requests. | Tests prove nothing is sent without permission and confirmation. |

**Where the code stands.** Step 1 groups runs into changes and shows them in a Change column in the current job table. Step 2 saves finished runs, their jobs, queue waits and alert records for seven days, and restores them after a restart. It lists runs that finished while the app wasn't watching, and loads jobs for the failures among them. Each watched repository has a starting time, so older failures aren't news. Waits use GitHub's own times and are saved by runner type. Changes are rebuilt from saved runs, so one set of grouping rules applies. Step 3 puts the bird and popover rules in shared C#, so every platform can show the same rows and states. Failures the user has seen in the popover are saved as seen. Clicking a change's title lists its jobs in the current table until step 5 builds the window. The GitHub client only supports reads, so step 7 needs a separate write path.

## Open questions

- **Should the bird turn red at the first failed job?** This design waits for the whole change to finish, which could delay the news by half an hour on a long run.
- **Should Failed come above Waiting in the popover?** Waiting is first because explaining it is what makes this app different, but the bird treats failure as more urgent.
- **How much does the extra history cost in API requests?** Measure it in step 2 against the existing request budget.
