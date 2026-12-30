# QueueCanary for macOS

**Working plan · 29 December 2026 · First release for daily use**

The [design proposal](design.md) replaces the screen design below for the next version.

QueueCanary answers three questions from the Mac menu bar. Which builds are waiting? Which runners do they need? How much of the relevant owner's capacity can I see?

The first release succeeds when Adam can check the four projects below, tell an observed capacity limit from a possible delay, and open the right GitHub job without searching across tabs. It should also let someone try the same experience offline from a fresh checkout.

## 1. The first minute

Click the canary to open a compact popover. Lead with the longest observed wait among watched jobs, followed by a short explanation of the requested runner. Show the signed-in owner's current estimated hosted and macOS usage, sample age and coverage together. List other owners separately.

**Example from a simulated session**

| Owner or project | What the user sees |
|---|---|
| AdamEssenmacher | About 7 of 20 hosted jobs running, including 4 of 5 macOS jobs. All observed usage is in watched repositories. |
| OAHU | 3 Mac jobs and 3 Linux jobs running. 6 waiting for `xcode-27`. Oldest observed wait 8 min. |
| Peerless | 1 Mac job running. |
| GoogleApisForiOSComponents | 2 waiting for self-hosted Apple silicon with `xcode-27.3`. |
| TobiasBuchholz · Plugin.Firebase | 1 Mac job queued. No running Mac jobs visible in this repository. Other repositories may be using the owner's capacity. |

The seven hosted jobs all belong to Adam. The two self-hosted jobs and the Plugin.Firebase job stay outside that total.

Select a project to open the dashboard filtered to its jobs. Select a job to see its workflow, attempt, branch or PR when available, runner labels and times. Return opens the job on GitHub. Keep selection anchored to job identity when rows reorder. Provide Refresh, Settings, Demo and Quit from the menu bar.

**Two surfaces are enough for v0.1.** The popover tells the user whether to investigate. A resizable dashboard provides a sidebar by owner and repository, a sortable native job table and a recent activity chart. Let the user narrow the table to macOS or self-hosted jobs without changing the owner totals. Offer a compact settings sheet for watchlist, connection and limit overrides.

## 2. Watchlist and coverage

Use these as the developer's first watchlist and as the basis for synthetic demo data. A public distribution starts with a demo or an empty watchlist. Users choose their own repositories.

| Repository | Why it belongs in the first test |
|---|---|
| [AdamEssenmacher/AdamE.Firestore.Peerless](https://github.com/AdamEssenmacher/AdamE.Firestore.Peerless) | A single Mac job competes with OAHU for the same capacity. |
| [AdamEssenmacher/oahu](https://github.com/AdamEssenmacher/oahu) | Matrix jobs, mixed operating systems and rapidly changing queues. |
| [AdamEssenmacher/GoogleApisForiOSComponents](https://github.com/AdamEssenmacher/GoogleApisForiOSComponents) | A self-hosted Mac can have an Xcode label. Keep it out of the hosted total. |
| [TobiasBuchholz/Plugin.Firebase](https://github.com/TobiasBuchholz/Plugin.Firebase) | A public contributor project whose owner's other workloads may be invisible. |

**Watchlist** determines which jobs get prominent rows and frequent updates. **Coverage** determines what the capacity estimate includes. Give each owner a list of contributing repositories, their last successful refresh, and any missing or stale data.

- For the signed-in owner, discover accessible owned repositories including private ones when authorised. Refresh unwatched repositories less often. Summarise their active jobs in an expandable “Other repositories” row. Mark totals as estimates even when discovery succeeded.
- For TobiasBuchholz, start with Plugin.Firebase alone. Offer optional inclusion of other accessible public repositories for context. Always label partial coverage. Never assume unused capacity, a subscription tier or a queue position. A user-supplied limit is a labelled reference value.
- When a request fails, retain the last known rows with their age. Show “unknown” on first failure. A stale snapshot must never become a fresh zero. Distinguish restricted access, offline, rate limited and incomplete pagination.
- Group by the owner of the workflow run. A push on a fork and an upstream PR can produce two legitimate runs. A reusable workflow is accounted for in the caller's run. Do not group by actor or commit SHA.

## 3. Mac implementation

Create a separate QueueCanary consumer repository. Track OAHU at a reproducible revision and keep any temporary build wiring in one location. Avoid forking the framework or depending on its private test types.

**Verified baseline.** The [macos branch at 65003a411](https://github.com/AdamEssenmacher/oahu/tree/65003a411a0c4d7c67581e3beb93307aca716a81) contains a [macOS host](https://github.com/AdamEssenmacher/oahu/blob/65003a411a0c4d7c67581e3beb93307aca716a81/src/macos/AdamE.Oahu.macOS/AdamE.Oahu.macOS.csproj) targeting .NET 11 and macOS 14+. Its project sets `IsPackable` to false. The [host smoke app](https://github.com/AdamEssenmacher/oahu/blob/65003a411a0c4d7c67581e3beb93307aca716a81/tests/macos/README.md) exercises SwiftUI in an AppKit window and documents how to build the runtime frameworks. It does not establish that popover reuse works. Recheck [Swift build integration PR #1093](https://github.com/AdamEssenmacher/oahu/pull/1093) and the [roadmap](https://github.com/AdamEssenmacher/oahu/blob/macos/docs/roadmap.md#macos) before choosing the first pin.

| Component | Responsibility |
|---|---|
| QueueCanary.Core · C# | Repository identity, normalized job records, runner classification, capacity arithmetic, observation quality and history calculations. Pure functions tested with a controlled clock. |
| QueueCanary.GitHub · C# | Paginated HTTP reads, validation, conditional requests, rate limits and retry timing. Translate API responses once. |
| QueueCanary.App · C# | One monitoring session, local SQLite history, replay source, OAHU screen contracts and view models. Keep persistence behind a small interface. |
| QueueCanary.macOS · .NET AppKit | Own the application delegate, status item, popover, windows, keyboard commands, credential access, sleep/wake and opening GitHub URLs. |
| Screens · Swift package | SwiftUI views using generated models, native table selection and disclosure, Swift Charts, accessibility, light and dark appearances. |

Use [NSStatusItem](https://developer.apple.com/documentation/appkit/nsstatusitem) in the .NET AppKit host. Initialize OAHU once. Create separate OAHU containers for the popover and dashboard. Try the container's view controller as the [popover content controller](https://developer.apple.com/documentation/appkit/nspopover/contentviewcontroller). Dispose each container once on teardown and recreate it on reopen. If popover sizing or lifecycle fails, ship the first test with the status item opening the known window path and retain a focused reproduction for OAHU.

Keep the monitoring session alive independently of either surface. Apply updates on OAHU's owning loop, with separate screen subscriptions. Use [OAHU keyed lists](https://github.com/AdamEssenmacher/oahu/blob/macos/docs/contracts.md#keyed-lists) for jobs and repositories, state for summaries and bounded chart samples, editable properties for filters and methods for commands. Swift renders elapsed time from timestamps without a full C# list update every second.

## 4. What the numbers mean

| Signal | Rule |
|---|---|
| Active hosted usage | Count distinct in-progress standard hosted jobs. A matrix of eight running jobs contributes eight slots. macOS is a subset of that total. Keep explicit self-hosted, larger and unknown runners separate. |
| Classification | Use reliable runner metadata where available, then explicit self-hosted labels, then known standard image labels including `xcode-27`. Retain original labels. Show ambiguous cases as unknown. Treat label-based totals as estimates. |
| Limits | Seed the developer profile with the current Free defaults of 20 total and 5 macOS. Keep limits configurable independently of observed usage. Record provenance. Never clamp observed counts to the configured limit. |
| Queued jobs | Count distinct jobs reported queued, including jobs inside in-progress runs. Show a queued run with no jobs as a waiting workflow and exclude it from the job count. Keep pending, requested, approval waits and other waiting states distinct where available. |
| Queue age | Start the observed clock when a job is first seen queued. Display “observed for at least 8 min” while continuously sampled. Do not count a workflow's age or dependency wait as runner wait. Mark gaps and incomplete observations. |
| Cause | “5 of 5 Mac slots observed in use” is evidence. “4 of 5 observed, 6 waiting for xcode-27” leaves the cause open. Do not infer an outage, exact scheduler order, or offline self-hosted Mac from queue length. |
| Recent activity | Show estimated active and queued job counts for 1 hour and 24 hours, with macOS and owner filters. Save timestamped observations for seven days initially. Leave gaps during sleep, failed refreshes and before monitoring began. Show observed peak and sample coverage. Keep billing separate. |

Show an observed wait for a queued job only while samples are continuous. If a job starts between refreshes, label the interval as approximate. Exclude interrupted intervals from wait statistics.

Use stable repository and job IDs. Keep run ID and attempt for grouping, preserve distinct rerun jobs, and reconcile finished or disappearing runs with a final job fetch. No duplicate rows from overlapping pages or changing status. Ignore responses from a superseded refresh or previous account.

## 5. Data access and refresh cost

First local build uses an existing signed-in GitHub CLI session as an opt-in credential source for direct GitHub.com reads. Keep credentials in memory, out of logs and history. A CLI credential may have broader rights than the app needs. Use read operations only. Plan a separate least-privilege sign-in flow before general distribution. No webhook, admin permission, backend or workflow modification is required.

1. Discover repository IDs and permissions. Refresh the selected watchlist first. Schedule background coverage separately.
2. Query [workflow runs](https://docs.github.com/en/rest/actions/workflow-runs) by queued and in-progress status. Read waiting, pending and requested states at a slower cadence. Paginate and flag truncated searches. Avoid inferring idle status from a page of recent completed runs.
3. Fetch [jobs](https://docs.github.com/en/rest/actions/workflow-jobs) for active runs, including matrix pages. Refresh known active runs until reconciled. Fetch final states once. Cache validators per URL, page and account. An unchanged run listing does not prove its jobs are unchanged.
4. Start with 30-second visible refreshes for watched projects, 2 minutes when hidden and 10 minutes for other owned repositories. Budget for pagination, job reads and other clients. Slow down on inactivity, low quota or secondary limits. Coalesce requests, honour retry/reset headers and avoid overlapping cycles.
5. Display the age of each total. After wake, refresh watched projects first and stagger the rest. Stop work and isolate stored data on account change. Provide a clear-history action. Keep branch and job names out of diagnostic logs by default.

**Budget example.** Four watched repositories × two run queries × 120 visible refreshes per hour gives 960 requests. Another 43 repositories × two queries × six refreshes adds 516. That is 1,476 requests per hour before job pages, secondary statuses, retries and discovery. Use [GitHub's rate-limit headers](https://docs.github.com/en/rest/using-the-rest-api/rate-limits-for-the-rest-api) and [conditional requests](https://docs.github.com/en/rest/using-the-rest-api/best-practices-for-using-the-rest-api#use-conditional-requests). Reserve room for the user's other tools. Defer background scans first. Do not invoke the previous full-account Python scan on a timer.

## 6. Implementation order and acceptance tests

The six changes below correspond to milestones 0–5. The [daily-use build](daily-use.md) runs as a regular Mac application with a dashboard, Dock icon and menu bar status item.

| Change | Deliverable | Ready when |
|---|---|---|
| 1 · Prove the host | Pin OAHU, run its smoke check, then build a separate arm64 macOS app with one generated Swift model, status item and live counter. | A C# change redraws the visible view. A native action calls back into C#. Reopen the popover 50 times and verify subscriptions return to baseline. Close the dashboard and reopen it without starting another session. |
| 2 · Demonstrate the hard case | Add a fake clock and offline replay of the four projects. Drive the popover and job table from the real view models. | No credentials or network needed. A selected row survives reordering. A self-hosted job never occupies a hosted slot. A Plugin.Firebase job cannot change Adam's counts. |
| 3 · Follow live projects | Connect the CLI-backed GitHub client. Add watchlist editing, stable links, pagination, run attempts and classification. | Compare job IDs and labels with GitHub for all four projects. A completed job leaves the active list, a rerun appears once and a queued workflow without job records is distinguishable. |
| 4 · Add owner context | Implement discovery, background coverage, reference limits, rate-aware scheduling and freshness indicators. | An unwatched personal repository changes the total. A failed page marks the estimate incomplete. Changing the macOS reference limit from 5 to 8 needs no code or layout changes. |
| 5 · Show recent use | Add SQLite samples and native chart views. | Restart restores history. A simulated sleep leaves a gap. The chart, table and popover agree for the same owner and sample. Switching accounts never mixes histories. |
| 6 · Daily-use build | Finish keyboard navigation, VoiceOver, reduced motion, appearance, reconnect, empty states and a documented local build. | Use the app for a working day. Record request counts, idle activity, memory after window cycles and missed transitions. Verify a 100-job replay with a selected row and concurrent refresh. Publish no public binary until distribution is tested. |

### The 60-second demo

- **0–15 s** · Start with three OAHU Mac jobs, three Linux jobs, one Peerless Mac job and six queued OAHU jobs. Show the two self-hosted jobs and the separate Plugin.Firebase queue.
- **15–30 s** · An unwatched personal repository starts a Mac job. The Mac gauge reaches 5 of 5 while total usage reaches 8 of 20. Expand “Other repositories” to explain the extra job.
- **30–45 s** · Peerless finishes and one queued OAHU job starts. Hosted usage stays at 8, Mac usage stays at 5 and the OAHU queue drops to five. Keep the selected job visible through the change.
- **45–60 s** · Plugin.Firebase starts independently. Then simulate an unavailable repository. Show the last sample with an age and partial coverage. Restore the feed and replay.

The replay uses a separate in-memory store, a visible Demo label and no live links or account writes. Both live and simulated sources drive the same C# aggregation and SwiftUI screens.

## 7. After the first release

First validate longer history and opt-in notifications for long waits and job starts. Next, test packaging, signing, notarization, launch at login and Intel support as appropriate for distribution. Treat a WidgetKit extension as a separate consumer of a small snapshot. Keep the monitoring process in the app. Reuse the core, replay and contracts for iOS and Android once the Mac workflow is useful.

Defer workflow cancellation, reruns, paid-usage reporting, multiple sign-ins, other CI providers and a hosted service. Keep CI for the project small. Run core and API-fixture tests on Linux and a focused native smoke check on macOS when host or screen inputs change.

**Reference limits** · [GitHub Actions limits](https://docs.github.com/en/actions/reference/limits) · [Hosted runner labels](https://docs.github.com/en/actions/reference/runners/github-hosted-runners) · [Reusable workflow runner assignment](https://docs.github.com/en/actions/reference/workflows-and-actions/reusing-workflow-configurations#how-reusable-workflows-use-runners)
