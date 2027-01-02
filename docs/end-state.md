# QueueCanary end state: implementation specification

Version 2, written 1 January 2027 against QueueCanary at `a6458ab` (branch `claude/github-over-http`) and OAHU `macos` at `65003a41`. It replaces version 1 after five reviews; the last section lists what changed. Every implementer works from this file alone. Where it says "exact", copy the text or signature as written. Pull requests are named by branch here (`demo-cast` means `claude/demo-cast`); section 5 gives their order.

Contents: 0 Ground rules · 1 Contracts · 2 Shared logic · 3 Host seam · 4 Screens per front end · 5 Pull request stack · 6 Open risks, objections not taken, what was checked.

**Decided after this version was written.** These four points override the text below where they differ.

1. **CI.** A stacked pull request (base `claude/**`) runs only the Linux replay job. The macOS job runs for pull requests into `main` and for manual runs, because the Mac runners are the owner's own machines. For a stacked pull request the Mac smoke test is run locally and its result is stated in the pull request.
2. **OAHU's all-hosts branch is named `hosts`**, not `all-hosts`. It exists and carries the Swift, Kotlin, Vala and Qt emitters in one tree. Where this file asks for one checkout per OAHU branch to run the emitters, one pinned checkout of `hosts` is preferred. The submodule `external/oahu` stays pinned where it is until pull request 37.
3. **This file is committed as `docs/end-state.md`**, without the scratch path that section 6.3 named.
4. **The free-up number is dropped** (owner's decision, 1 January 2027). No surface shows "One usually frees up in about Nm.". `GlanceFoot` has no `Line`, causes 8 and 9 have no hint, and pull request `causes` removed `Frees` from the code. "~Nm left" for a running change stays.

---

## 0. Ground rules

1. **Three layers, unchanged.** `QueueCanary.Core` holds pure rules (no OAHU, no I/O, no clock other than an `int now` argument). `QueueCanary.GitHub` talks to GitHub. `QueueCanary.App` holds `MonitorSession`, the contracts, one view model per contract, and the host seam. Front ends hold drawing and platform calls only.
2. **One process, one session, one shell.** A device runs one QueueCanary process per history folder (3.2 rule 9). A process has one `MonitorSession` and at most one shell (main surface). A Mac, KDE or Windows tray may also show a stand-alone glance. Every stream is owned by the session or by a view model that lives as long as `CanaryApp`. A stream property always returns the same object.
3. **Text is composed once, in Core, in English.** A front end never builds a sentence, a count, a duration, a status word or a fraction such as "3 of 5". It may add its own control labels from the table in 4.0, and nothing else.
4. **Times.** Contract times are `int` Unix seconds in live mode and replay seconds in the demo, as today. No `DateTimeOffset`, `TimeSpan` or `long` crosses the seam, except mount IDs, which OAHU defines as `long`. Elapsed text has minute granularity (`8m`, not `8:14`). A "now" that a contract carries (`TimeScale.Now`) is rounded down to 60 seconds in live mode and to 5 seconds in the demo. Nothing is re-sent every second.
5. **Contract shape limits** (chosen so four emitters, a fifth to come, and two in-process hosts all accept it):
   - No unions. No editables (`IOahuEditable<T>`): text fields keep local state and call a method, because settled text input is missing on macOS (OAHU milestone 23) and in the web host.
   - No nullable values. "Nothing" is an empty string, zero, an empty list or an enum member that says so.
   - No enum member named `None` (it collides with Swift's `Optional.none`), `Name`, `Entries` or `Ordinal` (Kotlin refuses them).
   - No row field named `Id` in any casing. Rows use `Key`.
   - No stream or method named `Class`, `Notify`, `Wait`, `Equals`, `Clone`, `Get`, `Set`, `Parent`, `Children`, `Event`, `Property`, `Self`, `Guard`, `Default`, `Open`, `Delete` or `New`. No method whose name is `Get` or `Set` plus a stream's name.
   - No contract, record or enum named after a type that a screen file of any toolkit has in scope: not `Section`, `Label`, `Link`, `State`, `Text`, `Color`, `List`, `Table`, `Menu`, `Button`, `Group`, `Action`, `Settings` (SwiftUI's scene, `GLib.Settings`), `Banner` (`Adw.Banner`), `Bar` (Terminal.Gui), `Timeline` (WinUI animation), `Frame` (`Gtk.Frame`), and not `Metric` or `TrendChart` (views in today's Mac package). In return, no native view, widget, composable or component takes a record's or contract's bare name (4.0).
   - A method takes no value or one value, and returns `void`. Work that takes time starts inside the method and reports through a state. No `async void`.
   - **Methods take a string, a number or a boolean wherever one will do.** In QML a record argument is a JavaScript map and an enum is a string; a missing key or a misspelt member is a fault that ends the app at the click. Only these methods take a record: `IShell.Go`, `IUsage.Correct`, `IPreferences.Watch`, `Check`, `Save`, `ChooseAlerts`, `ISetup.ChoosePlan`, `ChooseAlerts`. Only these take an enum: `Show` and `Play` (on `IShell` and `IGlance`) and `IPreferences.Sample`. Where a list offers choices, each choice carries a `Key` and the front end passes that key back untouched.
   - A list inside a state is replaced whole when anything in it changes, and GTK and QML then rebuild its rows. So a list that a user scrolls, focuses or selects in is a keyed list, never a field of a state.
   - A keyed list that is drawn in groups carries `Header`: the group's title on the first row of each group and `""` on the others. Qt's list model exposes only `key` and `item`, so a view cannot group on a field. Every front end draws a heading above a row whose `Header` is not empty and does no grouping of its own.
6. **Where types live.** An enum or record that a Core rule produces and a contract carries unchanged is declared once, in Core (`Bird`, `Mood`, `GlanceSection`, `ChangeStatus`, `JobStatus`, and the enums of `Looks.cs` in 1.2). Everything else a contract uses is declared in `src/QueueCanary.App/Contracts/`. Core outputs that hold arrays are mapped to contract records with `OahuList<T>` in the view model.
7. **The old contract stays until the Mac app has moved.** `IMonitor`, `MonitorViewModel` and their rows keep working through the stack. Each pull request that adds a view model moves the tests that read what it replaces; `retire-monitor` then only deletes.
8. **Not ready means hidden.** Until a feature's live logic lands, live mode hides that part: the contract says so with a `Shown` flag, an empty list or an empty string, as each member's rules state. No front end ever shows "Not available yet". The demo shows every part from `demo-freeze` on.
9. **Frameworks.** Every .NET project targets `net11.0` (or `net11.0-<platform>`), as `QueueCanary.App` and OAHU's hosts do.
10. **Nothing is merged by agents.** Each pull request builds, passes `dotnet run --configuration Release --project tests/QueueCanary.ReplayTests`, and passes `CONFIGURATION=Release ./scripts/mac.sh smoke` when it touches App, Core, GitHub, `build/`, `scripts/` or the Mac host.

---

## 1. Contracts

Eight `[OahuContract]` interfaces in namespace `QueueCanary.App`, one file each under `src/QueueCanary.App/Contracts/`. OAHU allows this: a contract is one screen, a view model is an ordinary class, several view models may return the same session-owned source, and a parent screen shows children through mounts (`OahuScreens.Mount<TContract>` exists on every host: Apple, Android, GTK, Qt, WinUI, Blazor, and is required of the terminal and web hosts, 5.0).

| Contract | Native name | Surface | View model |
|---|---|---|---|
| `IShell` | `Shell` | The main surface: window, phone root, browser tab, terminal screen | `ShellViewModel` |
| `IGlance` | `Glance` | The "mine first" list: popover, flyout, or first screen | `GlanceViewModel` |
| `IChanges` | `Changes` | Changes with one change's detail and the shared-clock timeline | `ChangesViewModel` |
| `IJobs` | `Jobs` | All jobs table | `JobsViewModel` |
| `IUsage` | `Usage` | Waits and usage, runner pools, advice | `UsageViewModel` |
| `IPreferences` | `Preferences` | Settings: repositories, limits, alerts, privacy, account | `PreferencesViewModel` |
| `ISetup` | `Setup` | First run and sign-in | `SetupViewModel` |
| `IDiagnostics` | `Diagnostics` | What the app cannot see, session facts, report to copy | `DiagnosticsViewModel` |

The user-facing word stays "Settings" (the place, the label, the menu item). Only the contract and its generated type are named `Preferences`, because a generated `Settings` type hides SwiftUI's `Settings` scene and clashes with `GLib.Settings`.

**Mounts are owned by `CanaryApp` and made on first visit.** `CanaryApp` creates the eight view models when it is built. It mounts a child (`HostOptions.Screens.Mount<TContract>`, 3.1) the first time that child's place becomes the route, keeps the mount until `CanaryApp.Dispose`, and publishes its ID in `IShell.Mounts`. The mounts do not belong to the shell screen's scope: closing or rebuilding the shell's native screen closes none of them. A field of `Mounts` is `0` until its place has been visited: **0 means "not mounted yet, draw nothing there"**, and once a field is set it never changes. This is deliberate: a generated model subscribes to every stream of its contract when it is created, so mounting all seven at launch would encode every stream before anything is on screen. A view model's values are composed only from the moment it is first mounted or observed. A stand-alone glance (tray popover) is a second `GlanceViewModel` opened as its own root screen; it returns the same session sources.

### 1.1 Keys

| Key | Form | Example |
|---|---|---|
| Change | `Change.Id`, as today | `AdamEssenmacher/oahu/pull/AdamEssenmacher/oahu:macos` |
| Job | `Job.Id`, as today | `AdamEssenmacher/oahu/1824/1/7781` |
| Workflow run | `{owner}/{repository}/{run id}` | `AdamEssenmacher/oahu/1824` |
| Repository | `{owner}/{repository}`, GitHub's casing, compared ignoring case | `AdamEssenmacher/oahu` |
| Pool | `{owner}\|{kind}`, kind from `RunnerWait.KindOf` | `AdamEssenmacher\|macOS` |
| Offer | `{cancel or rerun}/{run key}` | `cancel/AdamEssenmacher/oahu/1824` |
| Facet and choice (`IJobs`) | `status/{word}`, `repository/{repository key}`, `repository/*` (all), `repository/@others`, `runner/{all, mac, hosted, selfhosted}`, `column/{attention, status, job, change, repository, runner, time}`; words are lower case | `status/queued` |
| Lane | `job/{job key}` or `slot/{pool key}/{number from 1}` | `slot/AdamEssenmacher\|macOS/3` |
| Bar | `{lane key}#{index in the lane}` | |
| Notice | `{kind}/{thread}/{time of its first subject}`, lower case; `away/{time}`; `sample/{kind}` | `failed/adamessenmacher/peerless/30` |
| Link | A route as text (below) | `changes/AdamEssenmacher%2Foahu%2Fpull%2F…` |
| Prompt | The digest of the run as last read (2.3.7) | |

Repository keys change form: today a watched repository's key is its bare name and an unwatched one's is `owner/name`. The new contracts always use `owner/name`. `JobTable.Resolve` (2.3.9) accepts both forms for saved routes.

**Links.** `src/QueueCanary.App/Screens/Routes.cs` holds `public static string Format(Route route)` and `public static Route Parse(string link, Route home)`. The forms, exact: `glance`, `changes`, `changes/{key}`, `jobs`, `jobs/{repository key}`, `usage`, `settings`, `settings/{pane in lower case}`, `diagnostics`, `setup`, with keys escaped by `Uri.EscapeDataString`. `Parse` ignores a leading `#/` or `/` and returns `home` for anything it cannot read. A link is what a notification carries as its payload and what the web front end shows after `#/`, so a notification clicked after a restart still opens the right place.

### 1.2 Shared values

File `src/QueueCanary.Core/Looks.cs` (new) and additions to `Glance.cs`:

```csharp
// Glance.cs: NeedsYou is new. Order is not persisted anywhere.
public enum Mood { Quiet, Working, Waiting, NeedsYou, Failed, Offline }
/// Count is what a badge shows. Stale means the last good reading is old, so the bird is drawn hollow.
public sealed record Bird(Mood Mood, string Text, string Label, int Count = 0, bool Stale = false);
// NeedsYou is new and sorts first.
public enum GlanceSection { NeedsYou, Waiting, Failed, Running, Folded }

// Looks.cs
public enum Tone { Plain, Muted, Good, Active, Warning, Bad }
public enum Glyph { Blank, Bird, Clock, Cross, Play, Check, Minus, Hourglass, Hand, Slash, Warning,
    Box, Folder, Mac, Server, Terminal, Bell, BellOff, Chart, Gear, Grid, Person }
public enum CauseKind { Nothing, Starting, MacLimit, HostedLimit, PoolBusy, Concurrency, Person, You, Timer, Incident, Stuck, Unknown }
public enum NoticeKind { Failed, LongWait, NeedsYou, Finished, Branch, Away }
public enum WatchLevel { Watch, Quiet, Off }
public enum Plan { Free, Pro, Other }
public enum ActionKind { Cancel, Rerun }
public enum FlakyKind { Unknown, Flaky, First, Repeating }
public enum LaneKind { Job, Slot }
public enum BarKind { Queued, Held, Running, Passed, Failed, Cancelled, Projected, Unknown }
```

`ChangeStatus { Failed, Queued, Waiting, Running, Cancelled, Passed, Skipped }` and `JobStatus { Queued, Running, Waiting, Pending, Requested, Other, Completed }` exist in Core and are used as they are. The job table's own enums (`StatusFilter`, `RepositoryScope`, `RunnerFilter`, `JobColumn`, 2.3.9) stay inside Core and cross no contract.

File `src/QueueCanary.App/Contracts/Values.cs` (new). Every contract file starts with `namespace QueueCanary.App;` and the project has `global using AdamE.Oahu; global using QueueCanary.Core;`.

```csharp
public enum Phase { Demo, SignedOut, Setup, Connecting, Live }
public enum Place { Glance, Changes, Jobs, Usage, Settings, Diagnostics, Setup }
public enum SettingsPane { Repositories, Limits, Alerts, Privacy, Account }
public enum AdvisoryKind { Hidden, Offline, Incident, Away, Slow, Partial, Storage }
public enum PromptStep { Hidden, Permission, Checking, Ready, Sending, Accepted, Refused }
public enum DemoControl { Toggle, Next, Restart, Enter, Leave }
public enum BellState { Hidden, Off, On }
public enum JobLineKind { Job, Workflow }
public enum EmptyAction { Hidden, Reset, Retry }
public enum SignInKind { Nobody, Cli, Token, Demo }
public enum NoticePermission { Unknown, Granted, Denied, Unsupported }
public enum SetupStep { Account, Choose, Starting }

/// Where the main surface is. Change matters for Changes, Repository for Jobs, Pane for Settings; otherwise "" and Repositories.
public sealed record Route(Place Place, string Change, string Repository, SettingsPane Pane);
public sealed record AppStatus(Phase Phase, string Owner, string Freshness, string Issue, bool Refreshing, bool CanRefresh,
    bool CanGoBack, bool CanQuit);
public sealed record Advisory(AdvisoryKind Kind, string Text, string Detail, string Url);
/// Enter and Leave are button titles; "" hides the button.
public sealed record Demo(bool Active, bool Playing, int Second, int Length, string Caption, string Enter, string Leave);
public sealed record Fact(string Title, string Detail);
public sealed record Tick(int At, string Text);
public sealed record Choice(string Key, string Title);
public sealed record ActionOffer(string Key, ActionKind Kind, string Title, bool Pending);
public sealed record Meter(string Key, string Title, int Used, int Limit, bool Known, string Text, Tone Tone);
```

Tone and glyph are the only "look" a contract carries. Each front end maps them to its own colours and icons (4.0). A row's text already says everything its tone and glyph say.

**`Meter`** is one capacity read-out, used by the glance's footer and by pools. `Limit` 0 means unknown. `Known` false means the count itself is unknown. Draw slots when `Known && Limit is > 0 and <= 12`, otherwise draw only `Text`, which always holds the whole read-out ("4 of 5 Macs", "Full", "3 running", "Unknown").

**`ActionOffer`**: `Title` is "Cancel run" or "Re-run failed jobs". `Pending` is true from the moment GitHub accepts the request until a later reading shows the run changed; the title is then "Cancelling…" or "Re-run requested" and the control is disabled. The front end calls `Ask(offer.Key)`.

### 1.3 `IShell`

```csharp
[OahuContract]
public interface IShell
{
    IOahuState<Bird> Bird { get; }
    IOahuState<AppStatus> Status { get; }
    IOahuState<Route> Route { get; }
    IOahuState<Mounts> Mounts { get; }
    IOahuState<Advisory> Advisory { get; }
    IOahuState<Prompt> Prompt { get; }
    IOahuState<Demo> Demo { get; }
    IOahuEvents<Notice> Notices { get; }
    IOahuEvents<OahuUnit> Forward { get; }
    void Go(Route route);
    void Show(Place place);
    void OpenChange(string key);
    void Back();
    void Refresh();
    void Play(DemoControl control);
    void Confirm(string key);
    void Dismiss();
    void OpenNotice(string link);
    void Shown(bool visible);
    void Focused(bool focused);
    void Quit();
}

/// 0 means the place has not been visited yet: draw nothing for it. Once set, an ID never changes.
public sealed record Mounts(long Glance, long Changes, long Jobs, long Usage, long Preferences, long Diagnostics, long Setup);
public sealed record Prompt(string Key, PromptStep Step, ActionKind Kind, string Title, string Consequence,
    string Caution, string ConfirmTitle, string Outcome);
public sealed record Notice(string Key, NoticeKind Kind, string Title, string Body, string Thread, string Link, int Count);
```

| Member | Serves | Today | Demo replay |
|---|---|---|---|
| `Bird` | The bird (tray, title, header) | `MonitorSession.Bird`, outside the contract | Working 0–15 s, Waiting "Waiting 8m" 15–30, Failed "Peerless failed" 30–50, Offline 50–57, Failed again from 57 until the failure is seen, then NeedsYou "1 needs you" |
| `Status` | Which root to show; freshness line; refresh, back and quit controls | `Connection` and `Snapshot.Owner`; freshness text is built in Swift (`LiveControls.swift:4`) | `Phase.Demo`, owner `AdamEssenmacher`, freshness "Demo" or "Demo paused" |
| `Route` | Navigation | `Destination(Sequence, Repository)` with `""`, repository key, `@settings`, `@find`, `@history`, `@diagnostics`, `@other`, `@status/…`, `@change/…` | Starts at home: `Glance` where there is no tray, `Changes` where there is one |
| `Mounts` | Child screens | New | An ID becomes non-zero when its place is first visited |
| `Advisory` | Offline, incident, "while you were away", slow checking, unchecked repositories, history that cannot be saved | `PopoverSummary.Note` covers Offline and Partial | Incident 45–50, Offline 50–57, Away from 57 until the glance is seen |
| `Prompt` | Cancel and re-run: consequence, then ask | New | After `Ask`: `Ready` with a consequence; `Confirm` gives `Accepted` with "Demo: nothing was sent to GitHub." |
| `Demo` | Replay controls, caption, and the way into and out of the demo | `Snapshot.Tick/Second/Playing`, `SetLive` | `Active`, `Length` 60, caption per chapter (1.12), `Leave` "Connect to GitHub" |
| `Notices` | Alerts for hosts that post notifications from native code (GNOME, KDE) | New | Long wait at 15, failed at 30, away summary at 57 |
| `Forward` | "Bring the main surface to the front" | The `show` callback given to `MonitorViewModel` | Raised by `OpenChange`, `Show`, `Ask` on a glance, `OpenNotice`, and a second launch |
| `Go` | Navigate to any route (deep links, settings panes) | `OpenDashboard(string)`, `session.Navigate` | |
| `Show` | Navigate to a place | — | |
| `OpenChange` | Navigate to one change | `OpenChange` | |
| `Back` | Phone back, Esc, back buttons | New | |
| `Refresh` | Check now | `Refresh()` | No effect |
| `Play` | Replay controls; enter and leave the demo | `TogglePlayback`, `Advance`, `Restart`, `SetLive` | |
| `Confirm`, `Dismiss` | Answer the prompt | New | |
| `OpenNotice` | A notification was clicked; the argument is the notice's `Link` | New | Routes to the link |
| `Shown` | The main surface is visible: sets the pulse and the checking interval | Host computes `visible` for `Pulse` | |
| `Focused` | The user is looking at the main surface | `SetWatching` | Seeing the glance clears the red bird |
| `Quit` | Save and end the process | Host menus | Ends the smoke test |

Rules:

- **Route.** `Route` is where the shell is, not a request. `Go` to the current route changes nothing. `Show(place)` is `Go(new Route(place, "", "", SettingsPane.Repositories))`; `OpenChange(key)` is `Go(new Route(Place.Changes, key, "", SettingsPane.Repositories))`. `Go` to `Place.Setup` is refused unless `Status.Phase` is `SignedOut`, `Setup` or `Demo`. While the phase is `SignedOut` or `Setup`, the route is forced to `Setup`. **Home** is `Glance` where `Traits.Tray` is false and `Changes` (no change selected) where it is true.
- **Back.** `ShellViewModel` keeps a stack of at most 16 routes. `Back` pops it. With an empty stack (a restored route, a deep link, a notification) `Back` goes to the route's parent: a change's detail → `Changes` with no change; `Jobs` with a repository → `Jobs`; a settings pane other than `Repositories` → `Settings`; any other route but home → home; home → nothing. `AppStatus.CanGoBack` is true exactly when `Back` would change the route. Front ends enable their back control from it (WinUI `IsBackEnabled`, Android's back callback), and when it is false the platform's default applies (Android closes the activity).
- **Prompt.** `Confirm(key)` acts only if `key == Prompt.Current.Key` and the step is `Permission` or `Ready`. Anything else is ignored (2.3.7).
- **Demo.** `Play(Enter)` acts only in phase `Live` or `Connecting`: checking stops, the profile is kept, the phase becomes `Demo`. `Play(Leave)` acts only in phase `Demo`: with a saved profile and a sign-in it goes live, otherwise to `Setup`. `Demo.Enter` is "Switch to the demo" when `Play(Enter)` would act, else `""`. `Demo.Leave` is "Back to live" or "Connect to GitHub" when `Play(Leave)` would act, else `""`. A front end shows each button only while its title is not empty.
- **Notices.** `Notices` is an `EventSource<Notice>(hold: 16)`. OAHU gives held occurrences to the first observer, whoever it is, so nothing in C# observes this source. The session raises notices through a plain C# callback to `CanaryApp` (3.2 rule 5); `CanaryApp` publishes to this source only when the host has no notifier. `Notice.Link` is the payload a native notification must carry.
- **Forward** is for shells drawn in native code that own a window a tray can hide (GNOME, KDE) and for the browser tab (`window.focus()`). Hosts whose window is owned by C# use `ISurface.Present` (3.1) and do not observe it. It is not held.
- **Shown and Focused.** Both start false. `Shown(true)` means the main surface is visible on screen; it only sets the pulse and the checking interval. `Focused(true)` means the user can be assumed to be looking: the window is key, the app is active, the tab is visible and has focus. Failures count as seen only while a glance list is on screen in front of the user: a stand-alone glance between `IGlance.Shown(true)` and `Shown(false)`, or the mounted glance while `Shown`, `Focused` and `Route.Place == Place.Glance` all hold. `ShellViewModel` derives the second case; no front end calls `IGlance.Shown` on a mounted glance, and the mounted view model ignores it. An open window on another place, or an unfocused one, marks nothing seen, so the bird still turns red there.
- **Quit** acts only when `AppStatus.CanQuit` (desktops and the terminal): it writes pending history with a two-second limit and then calls `HostOptions.Exit` (3.1). Every native Quit control calls it; no front end ends the process itself.
- **The bird's order**, most urgent first: Offline, Failed (a failure not yet seen), NeedsYou, Waiting, Working, Quiet. `Count` is unseen failed changes plus changes that need the user. NeedsYou text is "{n} needs you" or "{n} need you"; its label is "QueueCanary. {n} change(s) need your approval".
- `Expanded` is gone: each surface has its own contract.

### 1.4 `IGlance`

```csharp
[OahuContract]
public interface IGlance
{
    IOahuState<Bird> Bird { get; }
    IOahuState<AppStatus> Status { get; }
    IOahuState<Advisory> Advisory { get; }
    IOahuState<Demo> Demo { get; }
    IOahuKeyedList<GlanceItem> Items { get; }
    IOahuState<GlanceFoot> Foot { get; }
    void Shown(bool visible);
    void See(string key);
    void OpenChange(string key);
    void Show(Place place);
    void Ask(string offer);
    void Ring(string key);
    void Silence(string key);
    void Refresh();
    void Play(DemoControl control);
}

public sealed record GlanceItem(string Key, GlanceSection Section, string Header, string Title, string Subtitle, string Time,
    string Problem, string Reason, string Hint, CauseKind Cause, string Url, ChangeStatus Status, bool Mine,
    Glyph Glyph, Tone Tone, BellState Bell, OahuList<ActionOffer> Offers) : IOahuKeyed;
public sealed record GlanceFoot(string Folded, string Empty, OahuList<Meter> Meters);
```

| Member | Serves | Today | Demo replay |
|---|---|---|---|
| `Bird`, `Status`, `Advisory`, `Demo` | Same objects as the shell's, so a popover needs no shell | — | As 1.3 |
| `Items` | Rows: Needs you, Waiting, Failed, Running, Folded | `Attention` (`PopoverRow`: `Section` and `Status` are strings; no cause, glyph, tone, bell or offers) | See 1.12 |
| `Foot.Folded`, `Foot.Empty` | Folded line; text when no rows | `Summary.Folded`, `Summary.Empty` | "1 passed today" from 57; never empty |
| `Foot.Meters` | Footer meters: Macs, hosted total, then pools with a limit | `Summary.Macs`, `Summary.Total`, `Snapshot.MacRunning/MacLimit` | "4 of 5 Macs" then "Full" from 15; "7 of 20 total" then 8 |
| `Shown` | A stand-alone glance is on screen: its failures count as seen | `MonitorSession.SetWatching`, called by the Mac host | Clears the red bird |
| `See` | Opened on GitHub, so seen | `SeeChange` | |
| `OpenChange` | Open the change in the main surface | `OpenChange` | Route becomes `Changes` with that key |
| `Show` | "Open window", Settings | `OpenDashboard("")` | |
| `Ask` | Start cancel or re-run; the argument is an offer's key | New | Prompt appears in the shell |
| `Ring`, `Silence` | "Tell me when it's done" on and off; the argument is the row's key | New | Pre-set on "Rewrite the setup guide" |
| `Refresh`, `Play` | The glance's own controls | `Refresh`, replay commands | |

Rules:

- `Header` is "Needs you", "Waiting", "Failed" or "Running" on the first row of each of those sections, and `""` on every other row and on folded rows. `Section` stays for styling and for the rule below.
- `Meters[0]` is Macs, `Meters[1]` is the hosted total.
- `Url` is empty in the demo. A front end opens `Url` itself with its platform's opener, inside the click, and then calls `See(key)`. It shows "Open on GitHub" only for a non-empty `Url` in sections `NeedsYou`, `Waiting` and `Failed`.
- `OpenChange`, `Show` and `Ask` set the session route or prompt, call `ISurface.Present()` (3.1) and raise `IShell.Forward`, so a tray host brings its window forward and closes its popover.
- `Bell` is `Hidden` where a bell makes no sense (folded rows, others' changes); `Ring` and `Silence` on such a row are ignored.
- `Glyph` and `Tone` by section: NeedsYou `Hand`/`Warning`, Waiting `Clock`/`Warning`, Failed `Cross`/`Bad`, Running `Play`/`Active`, Folded by status (`Passed` → `Check`, `Running` → `Play`, otherwise `Minus`) with `Muted`.

### 1.5 `IChanges`

```csharp
[OahuContract]
public interface IChanges
{
    IOahuKeyedList<ChangeItem> Items { get; }
    IOahuState<ChangeDetail> Detail { get; }
    IOahuKeyedList<JobLine> Jobs { get; }
    IOahuState<TimeScale> Scale { get; }
    IOahuKeyedList<Lane> Lanes { get; }
    void Select(string key);
    void Zoom(int minutes);
    void Fit(int columns);
    void Trace(string bar);
    void Ask(string offer);
    void Ring(string key);
    void Silence(string key);
    void See(string key);
}

public sealed record ChangeItem(string Key, string Header, string Title, string Subtitle, string Time,
    ChangeStatus Status, Glyph Glyph, Tone Tone, bool Mine) : IOahuKeyed;
public sealed record FailureCard(bool Shown, string Headline, string Job, string Step, FlakyKind Verdict, string Sentence, string Url);
public sealed record ChangeDetail(string Key, string Title, string Subtitle, string Pushed, ChangeStatus Status,
    string Sentence, string Hint, CauseKind Cause, string Url, FailureCard Failure,
    OahuList<ActionOffer> Offers, BellState Bell, string Empty);
/// Open means one edge moves with TimeScale.Now: the start of a Projected bar, the end of any other. That edge's own value is then ignored.
public sealed record TimeBar(string Key, int From, int To, bool Open, BarKind Kind, int Shade, string Mark, string Text,
    string Change, bool Traced);
public sealed record Lane(string Key, LaneKind Kind, string Title, string Short, OahuList<TimeBar> Bars) : IOahuKeyed;
public sealed record LegendItem(int Shade, string Mark, string Text, string Change);
public sealed record TimeScale(bool Shown, int From, int To, int Now, int Minutes, OahuList<Tick> Ticks,
    OahuList<LegendItem> Legend, string Note);
```

| Member | Serves | Today | Demo replay |
|---|---|---|---|
| `Items` | Sidebar or list: Now, Earlier today, Others | `Changes` (`ChangeRow`), shown only as a table column | Eight changes (1.12) |
| `Detail` | Selected change: sentence, failure card, actions | Clicking a title filters the job table (`@change/`) | OAHU #1093 selected by default in the demo |
| `Detail.Failure` | Failure card with flaky memory, no logs | New | Peerless from 30: "Mobile preview candidate failed at Run UI tests after 5m.", verdict `Flaky` |
| `Jobs` | The selected change's jobs | — | 12 rows for OAHU #1093 |
| `Scale` | The timeline's clock: window, now, ticks, legend, note | New | `Shown` true |
| `Lanes` | The selected change's job lanes, then runner slot lanes, on that clock | New | 12 job lanes and 5 Mac slot lanes for OAHU #1093 |
| `Select` | Select a change; `""` clears | `OpenChange` | |
| `Zoom` | 30, 60, 180 or 1440 minutes; 0 fits the change | New | |
| `Fit` | How many character columns the timeline has room for | New | |
| `Trace` | Mark what a queued bar waited behind; the argument is a bar's key, `""` clears | New | |
| `Ask`, `Ring`, `Silence`, `See` | As in the glance | | |

Rules:

- The selected change is `Route.Change`. `Select(key)` is `IShell.OpenChange(key)` without `Forward`. `Detail.Key == ""` means none is selected: `Detail.Empty` says what to show ("Select a change"), `Jobs` and `Lanes` are empty and `Scale.Shown` is false. A list highlights the row whose key equals `Detail.Key`; rows carry no selected flag. When the selected change leaves `Items`, the detail keeps its last values for one publish and then clears.
- `Items` order: Now, then Earlier today, then Others, with `Header` "Now", "Earlier today" or "Others" on each group's first row. Inside Now the glance's order; newest first in the other two. Now is every change of mine in glance sections NeedsYou, Waiting, Failed or Running. Earlier today is mine, finished today. Others is everyone else's, today.
- **The clock.** `TimeBar.From` and `To` are seconds on the same scale as `TimeScale.From`, `To` and `Now`. A front end computes x as `(t - From) / (To - From)` and clips to the window. A bar with `Open` true has one edge at `TimeScale.Now`: its end, or its start when `Kind` is `Projected`. So a running job's lane is not re-sent as time passes; only `Scale` changes, once a minute (every 5 seconds in the demo). A lane row is re-sent only when one of its bars starts, ends, changes kind or is traced.
- **Fit.** The front end calls `Fit(columns)` when the timeline is first laid out and whenever its width changes, with the chart's width divided by the width of one digit in the body font, rounded down (a terminal passes its columns). Until it is called, 80 is assumed; values are clamped to 20–400. Core then chooses how many ticks there are (2.3.6), so no front end drops or moves a tick. A lane's `Short` is its title cut to 12 characters for layouts under 60 columns.
- **Ownership without colour.** `Shade` 0 is the selected change, 1 to 5 index `Legend`, 6 is "others", -1 is no owner (queued, unknown). `Mark` is one character for the same owner (`"●"` for the selected change, `"a"` to `"e"` for legend entries, `"+"` for others, `""` for none) and appears on the bar and in the legend. A front end shows `Mark` in or beside each slot bar wherever the bar is wide enough, and always when it cannot show colour. `TimeBar.Text` is the bar's full description ("Mac validation (macos-3) · running 8m · OAHU #1093"); every front end shows it on hover, tap or keyboard focus.
- A lane with no bar at some time is free there. `BarKind.Unknown` is never free and is drawn hatched or dim. `Scale.Note` says what the chart cannot show ("Repositories that aren't watched are checked about every ten minutes, so their slots can be unknown.").
- In live mode `Scale.Shown` stays false until `live-pools-and-timeline`; front ends then draw no timeline section at all.

### 1.6 `IJobs`

```csharp
[OahuContract]
public interface IJobs
{
    IOahuState<JobView> View { get; }
    IOahuKeyedList<Facet> Statuses { get; }
    IOahuKeyedList<Facet> Repositories { get; }
    IOahuKeyedList<JobLine> Items { get; }
    IOahuState<JobDetail> Detail { get; }
    void Pick(string facet);
    void Search(string text);
    void Select(string key);
    void OpenChange(string key);
    void Reset();
}

public sealed record Facet(string Key, string Title, int Count, bool Chosen, Glyph Glyph, string Note) : IOahuKeyed;
/// Runner and Column are the chosen keys of Runners and Columns.
public sealed record JobView(string Title, string Counts, string Note, string Empty, EmptyAction EmptyAction, string Query,
    OahuList<Choice> Runners, string Runner, OahuList<Choice> Columns, string Column, bool Descending);
public sealed record JobLine(string Key, JobLineKind Kind, JobStatus Status, string StatusText, Glyph Glyph, Tone Tone,
    string Title, string Change, string ChangeKey, string Repository, string Runner, Glyph RunnerGlyph,
    string Time, string Age, string Url) : IOahuKeyed;
public sealed record JobDetail(string Key, string Title, string Line, string Meaning, string Url, string ChangeKey, string ChangeTitle);
```

| Member | Serves | Today | Demo replay |
|---|---|---|---|
| `View` | Heading, counts, notes, empty state, search text, runner choices, column choices and the current sort | All Swift `@State` in `Dashboard.swift` | Title "All jobs"; counts are today's at 0 plus "1 pending · 1 waiting" |
| `Statuses`, `Repositories` | Sidebar or filter facets with counts | Built in Swift | |
| `Items` | The table, already filtered and sorted | `Jobs` (`JobRow`, 22 raw fields, filtered and sorted in Swift) | Today's job rows at 0 plus `Publish sample` and `Publish docs`, and one workflow row (G); 100 or more with `--stress` |
| `Detail` | Selected job | Swift `details` view | |
| `Pick` | Apply a facet or a choice by its key | Sidebar selection, runner picker, `sortOrder` | |
| `Search` | Find jobs | `TextField` bound to `@State query` | |
| `Select` | Select a job; `""` clears | `@State selection` | Stays on the same job as rows move |
| `OpenChange` | Job's change link | — | |
| `Reset` | "Show all jobs", "Clear filters" | Buttons in Swift | |

Rules: `JobsViewModel` owns the filter. `Pick(key)` takes any key from `Statuses`, `Repositories`, `View.Runners` or `View.Columns` (1.1); an unknown key is ignored. Picking the column that is already `View.Column` flips `View.Descending`; picking another sorts by it ascending. A front end with table headings calls `Pick` from a heading click; one without (phones, narrow windows) offers `View.Columns` as a sort menu. `Facet.Chosen` marks the current status and repository. A route to `Place.Jobs` with a repository picks that repository. Filtering, sorting, facets, texts and the empty state come from `JobTable` (2.3.9). `JobLine.Age` is empty unless the row's repository is stale ("Last seen 3m ago"). A workflow with no jobs yet is a row with `Kind.Workflow` and is not in `Counts`.

### 1.7 `IUsage`

```csharp
[OahuContract]
public interface IUsage
{
    IOahuState<UsageView> View { get; }
    IOahuState<UsageReport> Report { get; }
    IOahuKeyedList<PoolItem> Pools { get; }
    IOahuState<Advice> Advice { get; }
    void ChooseOwner(string key);
    void ChoosePool(string key);
    void ChoosePeriod(string key);
    void Fit(int columns);
    void Correct(PoolLimit limit);
}

/// Owner, Pool and Period are the chosen keys of Owners, Pools and Periods.
public sealed record UsageView(string Owner, string Pool, string Period, OahuList<Choice> Owners, OahuList<Choice> Pools,
    OahuList<Choice> Periods, bool Loading, string Problem, string Note, string Kept);
public sealed record UsageMetric(string Title, string Figure, string Note, Tone Tone);
public sealed record TrendSample(int At, int Running, int Queued, string Text);
public sealed record TrendRun(OahuList<TrendSample> Points);
public sealed record Trend(int From, int To, int Top, int Limit, OahuList<Tick> Ticks, OahuList<TrendRun> Runs, string Caption);
public sealed record WaitLine(string Title, int Count, string Median, string Slow, string Longest);
public sealed record HourCell(int Day, int Hour, int Level, string Text);
public sealed record ShareLine(string Title, string Figure, int Permille);
public sealed record UsageReport(int AsOf, string Verdict, OahuList<UsageMetric> Metrics, Trend Chart,
    OahuList<WaitLine> Waits, string WaitNote, OahuList<string> Days, OahuList<HourCell> Hours, OahuList<ShareLine> Shares);
public sealed record PoolItem(string Key, string Header, string Title, string Detail, Meter Meter, string Queued, int Limit,
    bool Adjustable, string Usual, string Holders) : IOahuKeyed;
public sealed record PoolLimit(string Key, int Limit);
public sealed record Finding(string Key, string Title, string Evidence, string Fix, string FixTitle, string Scope);
public sealed record Advice(bool Shown, bool Ready, string Empty, OahuList<Finding> Findings);
```

| Member | Serves | Today | Demo replay |
|---|---|---|---|
| `View` | Owner, pool and period pickers with their choices; loading; storage error; "Saved on this device for 7 days" | `HistoryFilter(Owner, Mac, Hours)`; pickers and loading logic in Swift | Owner `AdamEssenmacher`, pool `macOS`, period `1` |
| `Report.Metrics` | Time at or above limit, full periods, peak | `HistoryReport` raw seconds, formatted in `UsageHistory.swift` | From `Replay.History()` |
| `Report.Chart` | Running and queued over time with gaps | `Report.Points` (live), `History` (demo, separate shape and chart) | One chart shape for both; 24 h of synthetic readings |
| `Report.Waits` | Typical waits by repository | `Report.Waits`, `Report.Projects` | From `Replay.Past` |
| `Report.Days`, `Report.Hours` | Busy-hours grid, 7 × 24, with its row labels | New | Synthetic week |
| `Report.Shares` | Mac time by repository | New | Four repositories |
| `Report.Verdict` | One sentence per pool | New | "Your Macs were full 18% of the watched time." |
| `Pools` | Runner pools by label | New | `macOS`, `Hosted`, `self-hosted, linux`, `arm64, macos, self-hosted, xcode-27.3` |
| `Advice` | At most three findings, each with a fix to copy | New | Three findings from `Replay.Week` |
| `ChooseOwner`, `ChoosePool`, `ChoosePeriod` | Change the filter; the argument is a choice's key | `SelectHistory` | |
| `Fit` | How many character columns the trend chart has room for | New | |
| `Correct` | Set or clear a pool's limit | New (hosted limits are in Settings) | |

Rules:

- `View.Pools` keys are pool kinds (`macOS`, `Hosted` or a label set); today's `Mac: true` is `macOS` and `false` is `Hosted`. `View.Periods` is `1` "Hour", `24` "Day", `168` "Week".
- `TrendRun` is one unbroken stretch of readings; a gap separates runs and is never joined. `Fit(columns)` works as in 1.5: Core thins each run to at most `min(240, columns)` points and picks the ticks (2.3.11), so no front end re-buckets. `TrendSample.Text` is the read-out for that point ("14:05 · 4 running · 2 queued"); front ends show it on hover, tap or focus, and the terminal shows the focused sample's text under the chart.
- `Report.Days` is seven labels, Monday first ("Mon" … "Sun"). `HourCell.Day` 0 is Monday. `HourCell.Level` is 0 to 4, or -1 when that hour was never observed; `HourCell.Text` says it in words ("Tue 14:00 · full 40% of the time").
- `PoolItem.Meter` is the pool's read-out ("3 of 5 running", "At least 2 running"). `Queued` is "2 queued" or `""`. `Limit` is the limit the user set, 0 for none, and seeds the edit field shown when `Adjustable`. `Header` is the owner on each owner's first pool.
- `Advice.Shown` is false in live mode until `live-advice`; front ends then draw no advice section. When shown, `Ready` is false until a week's finished runs are loaded; then `Findings` has up to three or `Empty` says "Nothing to change this week." The front end copies `Finding.Fix` with its platform clipboard. `Pools` is empty in live mode until `live-pools-and-timeline`; an empty list draws no pools section.

### 1.8 `IPreferences`

```csharp
[OahuContract]
public interface IPreferences
{
    IOahuState<Account> Account { get; }
    IOahuKeyedList<RepositoryItem> Repositories { get; }
    IOahuState<Budget> Budget { get; }
    IOahuState<CoverageView> Coverage { get; }
    IOahuState<LimitsForm> Limits { get; }
    IOahuState<AlertView> Alerts { get; }
    IOahuState<PrivacyView> Privacy { get; }
    void Watch(WatchChange change);
    void WatchBranch(string key);
    void Check(LimitsDraft draft);
    void Save(LimitsDraft draft);
    void ChooseAlerts(AlertChoices choices);
    void HideNames(bool on);
    void ReadStatus(bool on);
    void Allow(bool actions);
    void Scan();
    void Erase();
    void SignOut();
    void Sample(NoticeKind kind);
}

public sealed record Account(string Login, SignInKind Kind, string Reads, string Writes, bool CanSignOut, string Device);
public sealed record RepositoryItem(string Key, string Header, string Title, WatchLevel Level, bool Branch, bool Yours,
    string Detail, string Share, bool CanAct, bool Locked) : IOahuKeyed;
public sealed record WatchChange(string Key, WatchLevel Level);
public sealed record Budget(int Used, int Limit, string Text, string Interval, Tone Tone);
public sealed record OwnerLine(string Owner, string Text, string Issue);
public sealed record CoverageView(OahuList<OwnerLine> Owners, bool Scanning, bool CanScan, string Text);
public sealed record LimitsDraft(Plan Plan, string Macs, string Hosted, string OtherMacs, string OtherHosted, bool IncludePublic);
public sealed record LimitsForm(LimitsDraft Draft, string Owner, string OtherOwner, string Problem, bool CanSave, bool Changed);
public sealed record AlertChoices(bool Failed, bool LongWait, bool NeedsYou);
public sealed record AlertView(bool Shown, AlertChoices Choices, NoticePermission Permission, string Note);
public sealed record PrivacyView(bool HideNames, bool StatusFeed, bool ActionsAllowed, string Kept, string Location,
    OahuList<Fact> Holds, OahuList<Fact> Contacts);
```

| Member | Serves | Today | Demo replay |
|---|---|---|---|
| `Account` | Who is signed in, how, what it can read and change | Owner name only | `Demo`, "AdamEssenmacher", "Demo data. Nothing is read from GitHub." |
| `Repositories` | Watch, Quiet or Off per repository; default-branch switch | `Projects` (`ProjectRow`), `ToggleProject` (on or off) | OAHU Watch, Peerless Watch, GoogleApisForiOSComponents Quiet, Plugin.Firebase Watch, SampleTools Off |
| `Budget` | Requests used, check interval | `Coverage.Remaining/Reset`, formatted in Swift | "Demo: no requests are made." |
| `Coverage` | Which repositories were checked | `Coverage` (two `OwnerStats`), formatted in `OwnerSettings.swift` | One owner, "5 repositories checked" |
| `Limits` | Plan and runner limits with validation | `Configure(LimitSettings)`; validation in Swift (`OwnerSettings.swift:98`) | Free, 5 and 20 |
| `Alerts` | Which alert kinds; system permission; what this device cannot deliver | New | All three on; permission from the host |
| `Privacy` | Hide names, status feed, what is kept and contacted, actions switch | New | Kept "Nothing is saved in the demo." |
| `Watch` | Set a repository's level | `ToggleProject` | Changes the list in memory |
| `WatchBranch` | Flip a repository's default-branch switch; the argument is its key | New | |
| `Check`, `Save` | Validate a draft; save it | `Configure` | Saved in memory |
| `ChooseAlerts`, `HideNames`, `ReadStatus`, `Allow` | Save choices | New | |
| `Scan` | Check repositories now | `ScanOwners` | No effect |
| `Erase` | Clear saved history | `ClearHistory` | No effect |
| `SignOut` | Forget the token, go to setup | New | Goes to setup |
| `Sample` | Post a sample notice of one kind | New | Posts it |

Rules: `WatchLevel.Watch` is today's watched; `Quiet` is watched (checked often, in the glance, turns the bird) but never notifies; `Off` is today's unwatched (owned ones still count toward capacity). `Locked` is true on the last repository that is not `Off`; `Watch` with `Off` for it is ignored, as `ToggleProject` refuses today. `Header` is the owner on each owner's first row. Limit fields are text so that validation is shared: a field binds to local text, calls `Check` on every change and `Save` on commit, and re-seeds from `Limits.Draft` when `Limits.Changed` is false. `ChooseAlerts` with any kind on asks the system for permission when it is still `Unknown`. `AlertView.Shown` is false in live mode until `live-alerts`: the Alerts pane is then hidden, so no switch exists before real alerts do. `AlertView.Note` states this device's limit in one sentence from `Blindspots` ("Alerts arrive only while this tab is open."). A sample notice has key `sample/{kind}`, the title it would really have with "Sample: " in front, and link `settings/alerts`. `Privacy.Location` is the history file's path on desktops and a plain sentence elsewhere ("In this app's private storage", "In this browser"). The "Switch to the demo" control in the Account pane is `IShell.Demo.Enter` with `IShell.Play(Enter)`.

### 1.9 `ISetup`

```csharp
[OahuContract]
public interface ISetup
{
    IOahuState<SetupView> View { get; }
    IOahuKeyedList<RepositoryPick> Repositories { get; }
    void UseCli();
    void UseToken(string token);
    void Pick(string key);
    void ChoosePlan(LimitsDraft draft);
    void ChooseAlerts(AlertChoices choices);
    void Start();
    void TryDemo();
    void Retry();
}

public sealed record SetupView(SetupStep Step, bool CliOffered, bool CliReady, string CliCommand, string TokenHelp,
    string TokenUrl, bool TokenKept, string Login, bool Busy, string Problem, LimitsDraft Limits, string LimitsProblem,
    AlertChoices Alerts, NoticePermission Permission, string AlertNote, string Cost, bool CanStart);
public sealed record RepositoryPick(string Key, string Header, string Title, bool Picked, bool Yours, string Detail) : IOahuKeyed;
```

| Member | Serves | Today | Demo replay |
|---|---|---|---|
| `View` | One screen: account, repositories, plan, alerts | Live mode seeds four repositories silently (`ProfileStore.Seed`) | Opened in the demo: step `Choose`, login `AdamEssenmacher`, cost line filled |
| `Repositories` | Checklist, up to four owned ones pre-picked | — | Five, four picked |
| `UseCli` | Use the GitHub CLI login | Implicit | Hidden where `CliOffered` is false |
| `UseToken` | Paste a token | New (`GitHubHttp` exists) | Refused with "The demo needs no token." |
| `Pick` | Flip one repository's check; the argument is its key | New | In memory |
| `ChoosePlan`, `ChooseAlerts` | Choices | New | In memory |
| `Start` | Save the profile and go live | New | Returns home, still the demo |
| `TryDemo` | Leave setup for the demo | `SetLive(false)` | |
| `Retry` | Read the account again | `Refresh` | |

Rules: `CliOffered` is `PlatformTraits.Cli`. `CliReady` is true when `gh` is found and `GET user` succeeds through it. `CliCommand` is `gh auth login`. `TokenKept` false means the platform cannot keep the token after the app closes (3.4), and the screen says so. A token never appears in any state. `Cost` comes from `RequestBudget` (2.3.12). `Permission` is the system's notification permission and `AlertNote` is the same sentence as `AlertView.Note`, so the user learns this device's limit before relying on it. `Header` is the owner on each owner's first row. From live mode the way back here is `IPreferences.SignOut`; from the demo it is `IShell.Play(Leave)` ("Connect to GitHub").

### 1.10 `IDiagnostics`

```csharp
[OahuContract]
public interface IDiagnostics
{
    IOahuState<OahuList<Fact>> Health { get; }
    IOahuState<OahuList<Blindspot>> Blindspots { get; }
    IOahuState<OahuList<Fact>> Meanings { get; }
    IOahuState<DiagnosticReport> Report { get; }
    void Compose(bool names);
}

public sealed record Blindspot(string Key, string Title, string Detail, bool Now);
public sealed record DiagnosticReport(bool Names, string Body);
```

| Member | Serves | Today | Demo replay |
|---|---|---|---|
| `Health` | Session facts, including whether history can be saved | `Health` (`SessionHealth`), labelled in `SessionDiagnostics.swift` | Seven facts with zero counts |
| `Blindspots` | A plain account of what the app cannot see | New | Thirteen entries, three with `Now` true |
| `Meanings` | What Queued, Waiting, Pending, Requested mean | `statusMeaning` in Swift | Four |
| `Report` | Diagnostics to copy | New | A report with names replaced |
| `Compose` | Rebuild the report with or without names | New | |

These three lists are short, never scrolled independently and never hold focus, so they stay lists inside states.

### 1.11 What leaves `IMonitor`

| Old member | Replaced by |
|---|---|
| `Sample` | `IShell.Demo`, `IShell.Status.Owner`, `IGlance.Foot.Meters`, `IJobs.View.Counts` |
| `Expanded` | Separate contracts |
| `Destination` | `IShell.Route` |
| `History` | `IUsage.Report.Chart` |
| `Jobs` | `IJobs.Items` |
| `Changes` | `IChanges.Items` |
| `Projects` | `IPreferences.Repositories`, `IJobs.Repositories`, `ISetup.Repositories` |
| `Attention`, `Summary` | `IGlance.Items`, `IGlance.Foot`, `Advisory` |
| `Connection` | `AppStatus`; `Connection.Waiting` becomes `JobLine` rows of kind `Workflow` |
| `Health` | `IDiagnostics.Health` |
| `Coverage` | `IPreferences.Coverage`, `IPreferences.Budget` |
| `Report` | `IUsage.Report` |
| `SelectHistory`, `ClearHistory`, `Configure`, `ScanOwners`, `ToggleProject` | `IUsage.Choose…`, `IPreferences.Erase`, `Save`, `Scan`, `Watch` |
| `SetLive` | `ISetup.TryDemo`, `ISetup.Start`, `IPreferences.SignOut`, `IShell.Play(Enter)` and `Play(Leave)` |
| `Refresh`, `Advance`, `TogglePlayback`, `Restart` | `IShell.Refresh`, `IShell.Play` (also on `IGlance`) |
| `OpenDashboard`, `OpenChange`, `SeeChange` | `Show`, `OpenChange`, `See` |
| `Quit` | `IShell.Quit` |

What `retire-monitor` deletes: `IMonitor`, `MonitorViewModel`, the OAHU row records (`JobRow`, `ChangeRow`, `ProjectRow`, `PopoverRow`, `PopoverSummary`, `Destination`, `Snapshot`), the keyed-list and state sources that carried them, and `Navigate`. What the session keeps, as plain C# properties that are inputs to the view models and to the tests: its Core readings (`Job[]`, `Change[]`, `Repository[]`, `Workflow[]`) and the records `Connection`, `Coverage`, `SessionHealth` and `HistoryReport`. They are no longer contract values.

### 1.12 The demo replay

The replay stays 60 seconds with chapters at 0, 15, 30, 45, 50 and 57 (`Replay.Next` unchanged). Existing capacity figures do not move: hosted running 7 then 8 from 15, Macs 4 then 5, hosted queued 6 then 5 from 30. New actors use statuses and runners that count toward none of those. Every value the demo shows comes from the same rule modules and the same `Compose` as live data: nothing is scripted as finished text, which is why the rule modules land before `demo-cast`.

| | Change | Mine | Runs and jobs | Shows |
|---|---|---|---|---|
| A | OAHU #1093 "Host SwiftUI screens in AppKit" | Yes | Existing: 9 Mac matrix jobs (3 running, 6 queued; `mac-3` starts at 30), 3 Linux jobs running | Mac limit cause, holders, long wait at 15, timeline, cancel offer |
| B | Peerless · main "Prepare the mobile preview" | Yes | Existing: Mac job, attempt 2, fails at 30 | Failed, failure card, flaky memory, re-run offer |
| C | Google APIs · main "Refresh Maps and Places bindings" | Yes | Existing: 2 queued self-hosted Mac jobs | Pool by label, "can't tell" |
| D | Plugin.Firebase #412 "Update the iOS sample" | Yes | Existing `Build iOS` (queued, running at 45). New run 951 `Release`, job `Publish sample`, Linux, `JobStatus.Waiting` throughout | Unknown limits, waiting on a person |
| E | SampleTools · schedule "Nightly tools" | No | Existing, from 15 | Someone else holding a Mac; unknown slot before 15 |
| F | Peerless · docs "Rewrite the setup guide" | Yes | New run 323 `Docs`, job `Publish docs`, `Runner.SelfHosted`, labels `self-hosted, linux`: `Pending` 0–30, `Running` 30–53, `Completed` success at 53. Bell on | Concurrency cause, self-hosted pool, finished alert, folded "1 passed today" |
| G | OAHU · manual "Nightly docs" | Yes | New run 1830, event `workflow_dispatch`, status `queued`, no jobs, created at -700 | Stuck run; workflow row in All jobs |
| H | OAHU #1101 "Fix a typo in the loop guide" by `first-timer` | No | New run 1831 `CI`, event `pull_request`, conclusion `action_required`, no jobs, from 53. The viewer can push to OAHU | Needs you |

Scripted states:

| Seconds | What happens | Bird | Caption (`Demo.Caption`) |
|---|---|---|---|
| 0–15 | Waiting: G, C, D, F. Running: A, B | Working | "Your changes are running. Some are held for reasons other than runners." |
| 15–30 | E takes the fifth Mac. A's oldest job passes 494 s, the usual wait, and A moves to Waiting. Notice `LongWait` | Waiting, "Waiting 8m" | "All five Macs are busy, and one job has waited longer than usual." |
| 30–45 | B fails. `mac-3` starts. F starts. Notice `Failed` | Failed, "Peerless failed" | "A change failed. The card says whether a re-run is likely to help." |
| 45–50 | D's job starts. Incident reported | Failed | "GitHub reports a problem with Actions. Long waits may not be yours." |
| 50–57 | GitHub cannot be reached. Rows freeze at second 49 | Offline | "GitHub can't be reached. The last readings stay, marked as old." |
| 57–60 | Back. F passed and H arrived meanwhile. One `Away` notice | Failed, "Peerless failed", `Count` 2; NeedsYou "1 needs you" once the failure has been seen | "Back online. One summary covers what was missed." |

- While `Replay.StaleSeconds(second) > 0`, `Replay.At(second)` returns the rows of second 49.
- The incident is scripted as an input: `Replay.Incident(second)` is active for 45 to 49.
- In the demo the 30-second settle of 2.3.3 is zero, so B's failure alerts at 30.
- Notices in one loop, in order: `longwait/adamessenmacher/oahu/15` ("Waiting 8m for a Mac", body is A's reason and hint), `failed/adamessenmacher/peerless/30` ("Peerless failed", body "Prepare the mobile preview · Mobile preview candidate failed at Run UI tests."), `away/57` ("While you were away", body "Rewrite the setup guide passed.\nFix a typo in the loop guide needs your approval."). The demo's marks reset at second 0, as `demoSeen` does today.
- `Replay.Past` gains job outcomes so that B's verdict is `Flaky`: three earlier runs of `Preview / Mobile preview candidate` whose first attempt failed at `Run UI tests` and second passed.
- `Replay.Week` is a synthetic list of finished runs for the advisor: 23 overtaken `Mac validation` runs on OAHU pull requests, 11 commits of Peerless built by both `push` and `pull_request`, and 14 runs of Peerless's `Lint` job that each took under a minute on a Mac.
- `Play(Leave)` in the demo goes to Setup ("Connect to GitHub"); `ISetup.TryDemo` and `Start` return home, still in the demo.
- **Coverage test** (`DemoFixtures`, `demo-freeze`): with every place visited once, over one loop every state of every contract takes a non-default value at least once, every keyed list is non-empty at least once, every `string` field of every published record is non-empty at least once except those listed in the fixture's `Empty` table with a reason (`Url` fields, `Problem` fields, `Demo.Enter`), every `Mounts` field is non-zero, and every `NoticeKind` is raised: `LongWait`, `Failed` and `Away` by the replay, `NeedsYou`, `Finished` and `Branch` through `IPreferences.Sample`. Prints `PASS demo covers every contract`.
- **Golden dump** (`demo-freeze`): `tests/QueueCanary.ReplayTests/golden/demo.txt` holds every contract value at seconds 0, 15, 30, 45, 50 and 57, one `Contract.Member = value` line each, written by `DemoFixtures.Dump()`. The fixture compares and prints `PASS demo golden`. A later pull request that changes the file says so in its title and updates every front end's snapshots in the same pull request. The live-wiring pull requests must not change it.

---

## 2. Shared logic

### 2.1 Layout

```
src/QueueCanary.Core/        pure rules; no OAHU, no I/O, no DateTime.Now
  Looks.cs Words.cs Causes.cs Alerts.cs FailureMemory.cs TimelineRules.cs Pools.cs
  Advisor.cs ActionRules.cs JobTable.cs LimitsRules.cs Charts.cs RequestBudget.cs Blindspots.cs DiagnosticRules.cs
src/QueueCanary.GitHub/      reads and the two writes
  GitHubWrite.cs PendingApprovals.cs StatusFeed.cs CliLookup.cs (plus existing files)
src/QueueCanary.App/
  Contracts/   Values.cs Shell.cs Glance.cs Changes.cs Jobs.cs Usage.cs Preferences.cs Setup.cs Diagnostics.cs
  Screens/     ShellViewModel.cs GlanceViewModel.cs … one per contract; Routes.cs;
               Mapping.Shell.cs Mapping.Glance.cs … one partial file of `static partial class Mapping` per contract
  Hosting/     section 3
  (existing session files stay where they are)
tests/QueueCanary.ReplayTests/   one fixture file per module
```

A fixture is a static class marked `[ReplayFixture]` with `public static void Run()`. It throws `InvalidOperationException` with the check's description on failure (the existing `Check` helper) and prints one `PASS <name>` line at the end. `ci-for-stacks` adds the attribute and makes `Program.cs` run every marked class in ordinal name order after its existing checks, so no later pull request edits `Program.cs` to add a call. The PASS names in this section are exact; CI greps nothing more than the final `PASS QueueCanary replay`.

Rule modules take plain inputs and `int now`. They return records with arrays. They are deterministic: the same input gives the same output, and no rule reads a clock, a random source, a culture or a time zone. Where local time matters (busy hours, "today", tick labels), the caller passes the UTC offset in seconds.

### 2.2 Logic that moves out of the Swift screens

After `retire-monitor` the Mac's Swift package holds layout only. Each line names the Swift that is deleted and the shared code that replaces it.

| Swift today | Shared replacement |
|---|---|
| `ActivityScope`, `ActivityScope.resolve`, `includes`, `checkSelection` (`Dashboard.swift`) | `JobTable.Resolve`, `JobTable.Includes`; the four smoke lines `PASS distinct status routes`, `PASS watchlist selection`, `PASS background selection`, `PASS other jobs selection` become replay checks with the same cases and leave `scripts/mac.sh` |
| Job filtering by status, runner, change, search text; sort comparators; title and subtitle of the table; empty states (`Dashboard.swift`) | `JobTable.Build` → `JobView`, `JobLine[]` |
| `JobRow.elapsed`, `duration`, `runnerTitle`, `result`, `tint`, `symbol` (`MonitorScreen.swift`) | `Words.Elapsed`, `Words.Span`, `Words.Runner`, `Words.Status`, `Looks.Of(JobStatus…)` |
| `Capacity` view's arithmetic: slots or bar, "Full", "Unknown" (`MonitorScreen.swift`) | `Words.Meter` → `Meter` |
| `freshness`, `availability`, retry countdown text (`LiveControls.swift`) | `Words.Freshness` → `AppStatus.Freshness`, `AppStatus.Issue` |
| `statusMeaning`, fact labels, `age` (`SessionDiagnostics.swift`) | `DiagnosticRules.Meanings`, `DiagnosticRules.Health` |
| Draft parsing and validation, `countText`, coverage lines (`OwnerSettings.swift`) | `LimitsRules.Check`, `Words.Coverage` |
| Metric text, "Fit samples" window, selection hit test, wait table, "Still waiting" list (`UsageHistory.swift`) | `Charts.Trend`, `Charts.Metrics`, `Charts.Waits`. "Fit samples" is always on: the chart starts at the first reading in the period. The read-out is the nearest sample's `TrendSample.Text`. "Still waiting" is dropped; the glance and All jobs show it. |
| Demo `Activity` chart over `History` readings (`Dashboard.swift`) | `Charts.Trend` fed by `Replay.History()` |
| Popover section titles, symbols and tints (`Popover.swift`) | `GlanceItem.Header/Section/Glyph/Tone` |

### 2.3 Modules

Signatures are exact. Private helpers are the implementer's choice.

#### 2.3.1 `Words` (Core, `words`)

```csharp
public static class Words
{
    public static string Span(int seconds);                 // "<1m", "8m", "1h", "1h 5m", "1d", "2d 3h". Moves from Glance.Duration, which forwards here.
    public static string Elapsed(int since, int now);       // Span(max(0, now - since))
    public static string Count(int n, string noun);         // "1 job", "2 jobs"
    public static string Clock(int at, int offset);         // "14:05", 24-hour, offset in seconds from UTC
    public static string Day(int at, int now, int offset);  // "today", "yesterday", "Mon", "12 Dec"
    public static string Status(JobStatus status, string result);   // "Queued", "Running", "Waiting for approval", "Held by a concurrency group", "Requested", "Passed", "Failed", "Cancelled", "Skipped", "Timed out", otherwise result
    public static string Runner(Runner runner, string[] labels);    // "macOS", "Linux", "Windows", "Self-hosted · a, b"; an unknown runner is its labels ("a, b"), or "Unknown" without any
    public static string Freshness(bool demo, bool playing, bool refreshing, int updated, int retry, int now);
    public static (string Text, Tone Tone) Meter(int used, int limit, bool known, string plural);
    public static string Coverage(int read, int total);     // "5 repositories checked", "3 of 5 repositories checked", "No repositories checked yet"
}
public static class Looks
{
    public static (Glyph Glyph, Tone Tone) Of(JobStatus status, string result);
    public static (Glyph Glyph, Tone Tone) Of(ChangeStatus status);
    public static (Glyph Glyph, Tone Tone) Of(GlanceSection section, ChangeStatus status);
}
```

`Freshness` cases, exact: demo playing → "Demo"; demo paused → "Demo paused"; refreshing → "Checking…"; `updated == 0` → "Not checked yet"; `now - updated < 60` → "Updated just now"; otherwise "Updated {Span} ago"; when `retry > now`, append " · next try in {Span(retry - now)}".
`Meter` cases: not known → ("Unknown", Muted); `limit == 0` → ("{used} running", Plain); `used >= limit` → ("Full", Warning); otherwise ("{used} of {limit} {plural}", Plain).

Tests, `WordsFixtures`, `PASS words`: `Span` at 0, 59, 60, 3599, 3600, 3660, 86399, 86400, 90000 and a negative value (treated as 0); `Count` at 0, 1, 2; each `Status` word; each `Freshness` case; each `Meter` case; `Clock` at a negative offset across midnight. Existing glance fixtures must pass unchanged, which proves `Glance.Duration` still gives the same text.

#### 2.3.2 `Causes` (Core, `causes`)

Replaces `Glance.Builder.Explain`, `Held` and `Frees` with one typed result. **The glance's existing sentences do not change, with one exception: the free-up number ("One usually frees up in about Nm.") is removed everywhere** (owner's decision of 1 January 2027, see the note at the top). `Frees` is deleted, rows 8 and 9 have no hint, and the fixture that expected that hint now expects none; every other existing fixture proves the rest. `Causes` adds the kind, and sentences only for cases today's glance has none for.

```csharp
public sealed record Incident(bool Active, string Text, string Url, int Since);
/// One hold on a run that waits for an environment. Mine: the viewer may approve it. TimerUntil: 0, or when its wait timer ends.
public sealed record Approval(string Run, string Environment, bool Mine, int TimerUntil);
public sealed record Cause(CauseKind Kind, string Reason, string Hint, bool Counts, bool Advisable);
public sealed record CauseInput(Change Change, Job[] Jobs, Workflow[] Runs, GlanceSource[] Sources, RunnerPool[] Hosted,
    Pool[] Pools, PastWork Past, Incident Incident, Approval[] Approvals, bool CanPush);
public static class Causes
{
    public const int StuckAfter = 600;
    public static Cause Of(CauseInput input, int now);
}
```

Order of evaluation; the first that applies wins. "Oldest" is the change's oldest queued job.

| # | Kind | Applies when | Reason (exact form) | Hint |
|---|---|---|---|---|
| 1 | `Nothing` | Nothing of the change is waiting | "" | "" |
| 2 | `You` | A run has conclusion `action_required` and `CanPush`; or a job is `Waiting` and `Approvals` has an entry for its run with `Mine` and no running timer | "Needs your approval to run." or "Needs your review to deploy to {environment}." | "Approve it on GitHub." |
| 3 | `Timer` | A job is `Waiting` and every entry for its run has `TimerUntil > now` | "Held by a wait timer on {environment} until {Words.Clock}." | "" |
| 4 | `Person` | A run has conclusion `action_required`, or a job is `Waiting`, and neither 2 nor 3 applies | "Waiting for someone to approve it." | "" |
| 5 | `Concurrency` | A job or run is `Pending` | "Held by a concurrency group until an earlier run finishes." | "" |
| 6 | `Stuck` | A run is `queued` or `requested`, has no jobs, and is older than `StuckAfter` | "No jobs were created after {Span}." | "Cancel it and start it again on GitHub." |
| 7 | `Starting` | Today's "One looks free, so it should start soon." case | Today's text | "" |
| 8 | `MacLimit` | Today's case where the owner's Macs are all in use | Today's text ("… using all 5.", "All 5 are busy: …") | "" |
| 9 | `HostedLimit` | Today's case where the owner's hosted runners are all in use | Today's text | "" |
| 10 | `PoolBusy` | Oldest is self-hosted, its pool (2.3.5) has a limit **the user set**, and the pool is at it | "{need} All {n} {pool title} runners are busy: {holders}." (`need` as today) | "" |
| 11 | `Incident` | `Incident.Active`, oldest exists, and none of 2 to 10 | "GitHub reports a problem with Actions." | "Waits may be longer than usual." |
| 12 | `Unknown` | Otherwise | Today's text for each remaining case (unknown limits, incomplete readings, self-hosted with no set limit: "… QueueCanary can't tell how many there are."), else "Can't tell what it is waiting for." | "" |

A pool whose size is only the most ever seen is never called full: an elastic third-party pool has no such size, so that case is row 12 with today's sentence.

`Counts` (may this wait turn the bird orange and raise a long-wait alert?) is true only for rows 8, 9, 10 and 12, and only when the oldest waiting thing is a queued job in a repository that is fresh and watched, exactly today's rule in `Glance.Describe`. A run with no jobs, an unchecked repository and rows 2 to 7 never count. `Counts` is also false when `Incident.Active` and the oldest job was queued at or after `Incident.Since`. `Advisable` is true for 8, 9 and 10.

Tests, `CauseFixtures`, `PASS causes`: one case per row; precedence pairs (approval beats limit; timer beats person; pending beats limit; limit beats incident; incident beats unknown); a fork pull request with `action_required` with and without push permission (the viewer's own fork pull request upstream is `Person`); a wait timer before and after it ends; a stuck run exactly at and one second under `StuckAfter`, never counting; a self-hosted job with a set limit, with only a seen size, and with neither; an unwatched or stale repository never counts; the incident rule for a job queued before and after `Since`; every existing `GlanceFixtures` and `GlanceRandom` case unchanged.

As built (`causes`):

- `Reason` has one line for each thing the change waits for, joined by line breaks in the glance's order: a line for each kind of runner its queued jobs need, the oldest job's first, then approval, an earlier run, and runs GitHub has not started. `Kind`, `Hint`, `Counts` and `Advisable` follow the first row that applies. Rows 7 to 12 are judged on the oldest queued job. Jobs of one run are often queued in the same second: among the kinds of runner that have waited equally long, the first row of the table gives the kind, whichever job is listed first. The lines keep the order of the list.
- Rows 4 and 5 keep the glance's sentences, "Needs approval." and "Waiting for an earlier run.", not the wording in the table. The glance fixtures that must not change hold them, and `docs/design.md` states them.
- `CauseInput` has one member beyond the signature: `Offset`, the seconds to add to UTC, which `Words.Clock` needs for the end of a wait timer. `Runs` are the runs that decide the change (`Change.Deciding`). `Jobs` may hold other jobs, which are passed over. `Approval.Run` is the run's key of 1.1. `Past` is not read: it fed the free-up time.
- Row 2 asks for a review on "{environment}" of the held run, the first by name when there are several. Row 3 names the timer that ends first. A run that is held before it has jobs is found by its key too.
- Row 6 applies from exactly `StuckAfter` seconds, to a first attempt with a known creation time and no jobs at all, in a watched repository only. An unwatched repository's finished jobs are not kept, so a run there that has no jobs may have had some. A re-run keeps its first attempt's time, so it is never called stuck. A run that is not stuck yet, and a job that is only requested, keep "GitHub hasn't put this in line for a runner yet." (row 12). A run in a status QueueCanary has no sentence for says "Can't tell what it is waiting for."
- Row 10 takes "at its limit" from `Pool.Running` and names the holders from the readings that are current, with counts as rows 8 and 9 do: "All 2 linux, self-hosted runners are busy: 2 in OAHU #1093." A pool with a set limit that is under it is row 12 and says how many are busy, not "can't tell how many there are": "One looks free, so QueueCanary can't tell what's in the way." when `Pool.Complete`, else "At least 2 of 3 are busy. QueueCanary can't tell about the rest until every repository is checked." It is never row 7, because a free runner of the user's own may be offline. With nothing running on such runners in any reading, the sentence stays "QueueCanary can't tell whether one is online."
- Row 11's sentence stands in, once, for each runner line that could not say what is in the way. Lines that name a limit stay.
- A repository that couldn't be checked gives "This repository couldn't be checked, so this may have changed.", no hint, and never counts. Rows 2 to 5 keep their kind from the last reading; anything else is `Unknown`.
- In the glance: `GlanceRow` has `Cause`. `GlanceInput` has `Runners` (pools), `Incident`, `Approvals`, `CanPush` and `Offset`; nothing sets them yet. The glance passes its list of which change has which run to an internal overload of `Causes.Of`, so that list is made once for all rows. One behaviour changed: a change with an approval hold, a pending job or a stuck run no longer turns the bird orange when another of its jobs has queued for long, because rows 2 to 6 come first and never count.

`glance-needs-you` then gives `Glance.Build` its new outputs, with cases in `GlanceFixtures`: rows whose cause is `You` go to section `NeedsYou`; the bird follows the order of 1.3; `Bird.Count`; `Bird.Stale` when the newest good reading is older than three check intervals. With no `Approval` and no `action_required` run in the input, every existing fixture and the demo are unchanged.

#### 2.3.3 `Alerts` (Core, `alerts-rules`)

```csharp
public sealed record AlertRules(bool Failed, bool LongWait, bool NeedsYou, bool HideNames);
/// Head is the change's newest commit. Attempt is the highest attempt among its deciding runs. Workflow is set for Branch only.
public sealed record Subject(NoticeKind Kind, string Change, string Head, int Attempt, string Repository, string Workflow,
    WatchLevel Level, bool Bell, string Title, string Line, string Pool, int At);
public sealed record Sent(NoticeKind Kind, string Mark, int At);
public sealed record AlertInput(Subject[] Subjects, Sent[] Already, AlertRules Rules, int AwayFrom, int AwayTo, bool Baseline);
public sealed record Outgoing(string Key, NoticeKind Kind, string Title, string Body, string Thread, string Link, int Count, Sent[] Marks);
public static class Alerts
{
    public const int GroupWindow = 300, AwayAfter = 120, SummaryLines = 4, Settle = 30;
    public static string MarkOf(Subject subject);
    public static Outgoing[] Decide(AlertInput input, int now);
}
```

**A subject is a change, not a run.** One push that fails three workflows is one failed change and one alert. The session builds subjects from Core's outputs:

- `Failed`: a change of mine that is finished and failed, once a check sees it at least `Settle` seconds after it ended (the same rule that turns the bird red, so a follow-up workflow has time to start).
- `LongWait`: a change of mine whose `Cause.Counts` and whose wait passed `PastWork.Usual`.
- `NeedsYou`: a change whose cause is `You`.
- `Finished`: a change with its bell on that reached `Passed`, `Failed` or `Cancelled`, settled the same way.
- `Branch`: a workflow on a repository's default branch whose latest completed run failed, whoever triggered it, in a repository with the branch switch on.

`MarkOf`: `Failed` and `Finished` → `{change}@{head}#{attempt}` (a new push or a re-run that fails again is new); `LongWait` and `NeedsYou` → `{change}@{head}` (once per change and commit, however many workflows wait); `Branch` → `{repository}/{workflow}`.

Rules:

1. A subject whose (`Kind`, mark) is in `Already` is dropped.
2. Level `Off` and `Quiet` never notify. `Finished` ignores the rule switches (the bell is the opt-in); `Branch` needs `Rules.Failed`.
3. `Baseline` true (first reading after install, after "Erase", or for a repository first seen) produces marks but no notices: nothing old ever alerts.
4. A change that is both `Failed` and `Finished`, or both `Failed` and `Branch`, is sent once, as `Failed`; the other mark is recorded too.
5. **`Branch` follows state.** It is sent when a workflow turns red and not again while it stays red, however many merges fail. The session deletes the mark when it sees that workflow pass on the default branch, so the next red alerts again.
6. If `AwayTo - AwayFrom >= AwayAfter` and the subjects that arose in that gap number two or more, they are replaced by one `Away` notice: title "While you were away", body of up to `SummaryLines` lines (`Subject.Line`), then "and {n} more". One subject in the gap is sent as itself.
7. Otherwise subjects of the same kind and repository in one call are grouped: one notice, `Count` = the number of changes, body of up to `SummaryLines` lines.
8. Titles, exact: Failed "{repository short name} failed"; LongWait "Waiting {Span} for {pool title}"; NeedsYou "{Title} needs your approval"; Finished "{Title} passed" / "failed" / "was cancelled"; Branch "{default branch} is failing in {repository short name}". With `Count > 1`: "{Count} changes failed in {repository short name}", "{Count} changes are waiting", "{Count} changes need you".
9. With `Rules.HideNames`, no title or body contains a repository, branch, change, workflow or job name. Titles, exact: "A change failed", "A change has waited {Span} for a runner", "A change needs your approval", "A change finished", "A default branch is failing"; with `Count > 1`: "{Count} changes failed", "{Count} changes are waiting", "{Count} changes need you". Bodies are `""`; the `Away` body is "{n} changes need a look." `Thread` is `queuecanary`.
10. `Thread` is otherwise the repository key in lower case. `Key` is as 1.1. `Link` is `changes/{key}` for one change, `glance` for a group or `Away`, `jobs/{repository}` for `Branch`. `Marks` lists every mark the notice covers.

The session saves `Marks` before it hands a notice on, in a new table; the existing `alerts` table keeps holding what was seen, and its `Notified` column stays unused:

```sql
CREATE TABLE IF NOT EXISTS notice_marks(account TEXT NOT NULL, kind TEXT NOT NULL, mark TEXT NOT NULL, at INTEGER NOT NULL,
  PRIMARY KEY(account, kind, mark));
```

A restart therefore never repeats a notice. Rows older than `HistoryAnalysis.Retention` are deleted with the rest; "Erase" clears the table and sets the baseline. The 5-minute `GroupWindow` is applied by the session: a second notice of the same kind and thread inside the window reuses the first one's `Key`, so it replaces it, with the combined count and lines.

Tests, `AlertFixtures`, `PASS alerts`: each kind alone; one push failing three workflows is one notice with `Count` 1; never twice across two calls; never twice after reload from a store; no `Failed` before `Settle`; a re-run that fails again alerts again; a new push that fails alerts again; long wait and needs-you do not repeat per workflow or per attempt; approval holds and concurrency holds never produce `LongWait`; Quiet and Off silent; each rule switch; bell overrides switches; failed plus bell sends one; baseline silent; away with 0, 1, 2 and 7 subjects; grouping of three failed changes in one repository; a red default branch alerts once across four failing merges and again after a pass; default-branch failure with the switch on and off; incident gives no `LongWait` for a wait that began in it; every hidden title, with a planted name absent from title and body.

#### 2.3.4 `FailureMemory` (Core, `failure-memory`) and stored outcomes

```csharp
public sealed record JobOutcome(string Repository, string Workflow, string Job, string Branch, long Run, int Attempt, bool Failed, string Step, int At);
public sealed record FailureInput(Repository Project, Workflow Run, Job Job, string Step, int Seconds, JobOutcome[] Past);
public sealed record Verdict(FlakyKind Kind, string Headline, string Sentence);
public static class FailureMemory
{
    public const int Enough = 3, FlakyTimes = 2, Window = 7 * 86400;
    public static Verdict Judge(FailureInput input, int now);
}
```

`Past` is the outcomes of the same (repository, workflow name, job name) within `Window`, excluding the failing attempt itself. Matrix jobs are matched by full job name.

- `Headline`: "{Job} failed at {Step} after {Span}." With no step: "{Job} failed after {Span}."
- Checked in this order; the first that applies wins.
- `Repeating`: the previous `Enough` outcomes on the same branch all failed at the same step as this one. "It has failed at this step {n} times in a row on this branch. A re-run is unlikely to help."
- `Flaky`: at least `FlakyTimes` earlier runs had this job fail **at this same step** and a later attempt of the same run pass. "This job failed at this step and then passed on a re-run {n} of the last {m} times. A re-run may be enough."
- `First`: at least `Enough` past outcomes and none failed. "It passed the last {m} times. This is the first failure this week."
- `Unknown`: otherwise. "Not enough history to say whether a re-run would help."

Data: `ActionsFeed` already requests a run's jobs; the `steps` array is read and the first step with conclusion `failure` gives `Step` (new optional field `Job.Step`, default `""`). A new table keeps one row per finished job attempt, because `saved_runs` keeps only the latest attempt:

```sql
CREATE TABLE IF NOT EXISTS job_outcomes(repository TEXT NOT NULL, workflow TEXT NOT NULL, job TEXT NOT NULL, branch TEXT NOT NULL,
  run INTEGER NOT NULL, attempt INTEGER NOT NULL, failed INTEGER NOT NULL, step TEXT NOT NULL, at INTEGER NOT NULL,
  PRIMARY KEY(repository, run, attempt, job));
```

Rows older than `HistoryAnalysis.Retention` are deleted with the rest. "Erase" clears the table. No log text is fetched or stored. `failure-memory` adds the Core rule and the `JobOutcome` type only; `demo-cast` feeds it from `Replay.Past`; `live-failure-card` adds the table and the `steps` read.

Tests, `FailureFixtures`, `PASS failure memory`: each verdict; five straight failures at one step with one older fail-then-pass is `Repeating`; one fail-then-pass is not `Flaky`, two are; a fail-then-pass at another step is not evidence; two past outcomes is `Unknown`; a different matrix leg is not evidence; outcomes older than the window are ignored; no step.

#### 2.3.5 `Pools` (Core, `pools`)

```csharp
public sealed record PoolLimits(ReferenceLimits Hosted, (string Key, int Limit)[] Set);
public sealed record Pool(string Key, string Owner, string Kind, string Title, int Running, int Queued, int Limit, bool Set, int Seen,
    bool Adjustable, bool Complete, string[] Holders, string Text);
public static class Pools
{
    public static Pool[] Build(GlanceSource[] sources, PoolLimits limits, (string Key, int Seen)[] remembered, string[] owners, int now);
    public static string KindOf(Job job);   // forwards to RunnerWait.KindOf
}
```

A pool is an owner plus a kind. Kinds: `macOS` (GitHub-hosted Macs), `Hosted` (all GitHub-hosted), and, for a self-hosted job, its labels lower-cased, sorted and joined with ", ". `Limit` comes from `ReferenceLimits` for the two hosted kinds of the viewer's owners (not adjustable here; they are in Settings) and from `Set` otherwise (adjustable, `Set` true); 0 is unknown. `Seen` is the most that was ever seen running at once (kept in settings by the session); it is shown, never treated as a limit. `Text`, exact: with a limit, "{Running} of {Limit} running" or "Full"; without one, "At least {Running} running" while anything runs, else "Most seen: {Seen}". Pools with nothing running or queued and no limit are left out. Order: owner as in `owners`, then `macOS`, `Hosted`, then by title.

Tests, `PoolFixtures`, `PASS pools`: label order and case do not split a pool; hosted kinds take reference limits; a set limit; `Seen` only grows and never sets `Limit`; each `Text` form; an incomplete owner reading gives `Complete` false; two owners; empty pools dropped.

As built (`pools`): `Title` is the kind. A job on one of GitHub's Macs is in two pools, `macOS` and `Hosted`, because the hosted limit covers every GitHub-hosted job; a job with no labels on a runner that is not GitHub's is in none. `Running`, `Holders` and `Seen` count only jobs in readings that are current: fresh, and read no more than `HistoryAnalysis.MaxGap` seconds before `now` (`Pools.Current(source, now)`, a public member beyond the signatures above). A job that ran in an older reading may have ended, and readings taken minutes apart are not one moment; leaving them out can only make a count too low. `Queued` counts jobs in every fresh reading, as the glance lists them. `ReferenceLimits.Macs` and `Hosted` belong to the first entry of `owners`, `ContributorMacs` and `ContributorHosted` to the second; these four pools are never adjustable, and a limit in `Set` for one of them is ignored. Every other pool, a later owner's hosted pools included, is adjustable and takes its limit from `Set`; zero or less sets none. A pool with a limit is listed even when nothing uses it. `Complete` is true when every repository of the owner in `sources` is current; `Build` cannot know of a repository that is not in `sources`. When no repository of the owner is current, `Running` is 0 and a pool with a limit still reads "0 of 5 running": only `Complete` false says the number is not known, so the view model shows that meter as not known and `Causes` does not read the pool as free. `Holders` names the changes whose jobs are running in the pool as the glance names them ("OAHU #1093", "Peerless (main)"), the one with the most jobs first, then by name; a job no change lists goes by its repository. Owners outside `owners` come last, by name. A key in `Set` or `remembered` may spell its labels in any order and case (`me|self-hosted, linux` is the pool `me|linux, self-hosted`); `macOS` and `Hosted` name GitHub's runners only when written so, and owners are compared exactly.

#### 2.3.6 `TimelineRules` (Core, `timeline-rules`)

```csharp
public sealed record TimelineInput(string Change, GlanceSource[] Sources, Pool[] Pools, PastWork Past, int Minutes, int Columns, int Offset);
public sealed record RuleBar(int From, int To, bool Open, BarKind Kind, string Owner, string Text);
public sealed record RuleLane(string Key, LaneKind Kind, string Title, string Short, RuleBar[] Bars);
public sealed record RuleTimeline(Axis Axis, RuleLane[] Lanes, (string Change, string Title)[] Owners, string Note);
public static class TimelineRules
{
    public const int Slots = 12;
    public static RuleTimeline Build(TimelineInput input, int now);
    public static string[] Behind(RuleTimeline timeline, string bar);   // keys of slot bars that overlap the bar's queued interval
}
```

- Window: `Minutes > 0` → `[now - Minutes*60 + margin, now + margin]`; `Minutes == 0` → from the change's first job's creation to the later of `now` and its last projected end; `margin` is a tenth of the width, at least 60 s. `Axis` is `Charts.Time(from, to, Offset, most)` with `most = clamp(Columns / 10, 2, 12)`.
- Job lanes: one per job of the change, in the order GitHub lists them. A job gives a `Queued` (or `Held` for `Waiting`/`Pending`) bar from creation to start and then a `Running`, `Passed`, `Failed` or `Cancelled` bar. A bar that has not ended has `Open` true and `To` 0. A running job whose usual length is known from at least `PastWork.EnoughRuns` runs gets a `Projected` bar with `Open` true, `From` 0 and `To` its expected end; otherwise none.
- Slot lanes: for each pool the change's queued or running jobs use and whose limit is known and at most `Slots`, `Limit` lanes titled "{pool title} {i}". Jobs of every change that ran in the pool in the window are placed greedily: sort by start then job ID; each takes the lowest-numbered lane free at its start. Time when the pool's readings were incomplete, or before a job whose start was never observed, is filled with `Unknown` bars in the lanes left empty. A lane is never shown free during unknown time.
- `Owner` is the change key; `Owners` lists the distinct changes for the legend, the selected one first, then by first use. `Mapping` turns them into `Shade` and `Mark` (1.5) and bar keys (1.1). `Short` is the title's first 12 characters, or for a slot lane "{first 9 of the pool title} {i}".
- `Text`: "{job name} · {state words} {Span} · {change title}" for a job's bar; "Not observed" for `Unknown`.
- `Note` is set when any `Unknown` bar exists.

Tests, `TimelineFixtures`, `PASS timeline`: deterministic lanes for a shuffled input; six jobs on five slots queue the sixth behind the earliest finisher; unknown time never free; no projection with four past runs, one with five; open bars for running and queued jobs, and the same lanes one minute later when nothing started or ended; `Behind` returns the holders; a pool with limit 20 gets no slot lanes; window arithmetic for 0, 30 and 1440; tick counts at 20, 54, 80 and 400 columns.

#### 2.3.7 `ActionRules` (Core, `action-rules`)

```csharp
/// Sent: the kinds GitHub accepted for this run that no later reading has yet reflected.
public sealed record RunFacts(Repository Project, Workflow Run, Job[] Jobs, bool CanWrite, bool Allowed, bool Demo, ActionKind[] Sent);
public sealed record Offer(string Key, ActionKind Kind, string Title, string Run, bool Pending);
public sealed record Consequence(bool Possible, string Title, string Text, string Caution, string ConfirmTitle, string Digest);
public static class ActionRules
{
    public const int PendingFor = 120;
    public static Offer[] Offers(RunFacts facts);
    public static Consequence Describe(ActionKind kind, RunFacts facts, int now);
    public static bool StillTrue(Consequence shown, ActionKind kind, RunFacts fresh, int now);
    public static string Digest(RunFacts facts);
}
```

- Offers: `Cancel` when the run is `queued`, `in_progress`, `pending`, `waiting` or `requested` and `CanWrite`; `Rerun` when the run is completed with conclusion `failure`, `timed_out` or `cancelled`, at least one job failed or was cancelled, and `CanWrite`. Titles "Cancel run" and "Re-run failed jobs"; `Key` as 1.1. A kind in `Sent` is offered with `Pending` true and the title "Cancelling…" or "Re-run requested". Offers do not depend on `Allowed`; a first use asks for permission (step `Permission`: "QueueCanary has only read from GitHub so far. Allow it to cancel and re-run your workflows when you ask?").
- Cancel text: "Cancels {workflow} #{number} for {change place}: {r} running and {q} queued jobs stop. {Span} of finished work is discarded." Caution when it is not the viewer's change: "This is not your change." When a job deploys (job `Waiting` or name contains "deploy", case-insensitive): "A deployment may be left half done."
- Re-run text: "Re-runs {f} failed job(s) in {workflow} #{number}: {first three names}. The {p} that passed are kept. This is attempt {n+1}." Caution when the pool is at its limit: "{pool title} runners are full, so it will wait."
- `Digest` is `{run id}:{attempt}:{status}:{conclusion}:{sorted job id=status pairs}` hashed with SHA-256, first 16 hex characters. It is `Prompt.Key`.
- `StillTrue`: the digest of the fresh facts equals the shown digest.

Tests, `ActionFixtures`, `PASS action rules` (Core only): offers for each run state; no offers without write access; pending offers; each sentence with one and several jobs; cautions; digest changes when a job starts; `StillTrue` true and false.

**The gate** lives in `MonitorSession` and lands in `prompt-and-notices`, before any real write exists: `Ask(offer key)` → step `Checking` → re-read the run → `Ready` with the consequence. `Confirm(key)` → re-read again → if `StillTrue`, send through `IGitHubWrite` (2.4), else show the new consequence at `Ready` with outcome "This changed while you were reading. Check it again." Nothing is sent unless the stored permission is true, the key matches and the second read matches. After `Accepted` the session puts the kind in `RunFacts.Sent` until the run's digest changes or `PendingFor` seconds pass. In the demo, `Confirm` sets `Accepted` with "Demo: nothing was sent to GitHub." and the writer is never called. In live mode there is no writer, so `CanWrite` is false and no offer exists, until `live-actions`.

Tests, `GateFixtures`, `PASS action gate` (`prompt-and-notices`), with a fake `IGitHubWrite` that records calls: no write without permission, with a wrong key, after a state change, or in the demo; exactly one write on the happy path; the offer is pending afterwards and clears when the run changes; a 403 gives `Refused` with GitHub's message.

#### 2.3.8 `Advisor` (Core, `advice`)

```csharp
public sealed record AdviceInput((Repository Project, Workflow Run, Job[] Jobs)[] Finished, (string Repository, string Branch)[] Defaults,
    int From, int To);
public sealed record Found(string Key, string Title, string Evidence, string Fix, string FixTitle, string Scope, int Minutes);
public static class Advisor
{
    public const int MinimumDays = 3, Most = 3, WorthMinutes = 30;
    public static (bool Ready, Found[] Findings) Build(AdviceInput input);
}
```

Findings, each with the runner minutes it would have saved; the top `Most` by minutes that save at least `WorthMinutes` are returned:

| Key | Found when | Minutes | Title | Fix to copy |
|---|---|---|---|---|
| `overtaken/{repository}/{workflow}` | Runs of one workflow on one pull request or non-default branch finished after a newer run for the same ref had been created, 5 times or more. Runs on the default branch are never counted: every commit there deserves its result | Runner time those runs used after the newer one was created | "{n} runs of {workflow} were overtaken by a newer push" | `concurrency:\n  group: ${{ github.workflow }}-${{ github.ref }}\n  cancel-in-progress: ${{ github.ref != 'refs/heads/{default branch}' }}` |
| `double/{repository}/{workflow}` | The same head SHA was built by both `push` and `pull_request` runs of one workflow, 5 times or more | Runner time of the `push` runs | "{workflow} runs twice for every push to a pull request" | `on:\n  push:\n    branches: [{default branch}]\n  pull_request:` |
| `short/{repository}/{job}` | A job on a GitHub-hosted Mac took under 120 s in every one of 10 or more runs | Runner time of those jobs | "{job} takes {Span} on a Mac" | "Check whether this job needs macOS. Linux runners start sooner and cost a tenth as much." |

There is no finding about a matrix wider than the pool: limiting it saves no runner minutes, so it cannot be ranked with the others. `Evidence` is one sentence with the numbers ("23 of 61 runs this week; about 4h 10m of Mac time."). `Ready` is false when the input covers less than `MinimumDays`. Nothing is sent anywhere; nothing is changed in any repository.

Tests, `AdviceFixtures`, `PASS advice`: each finding at and below its threshold; overtaken runs on the default branch found nothing; ordering and the cap of three; below `WorthMinutes` gives none; fewer than three days is not ready; the default branch's name appears in both fixes.

#### 2.3.9 `JobTable` (Core, `job-table`)

```csharp
public enum StatusFilter { Live, All, Queued, Running, Waiting, Pending, Requested, Other, Completed }
public enum RepositoryScope { All, One, Others }
public enum RunnerFilter { All, Mac, Hosted, SelfHosted }
public enum JobColumn { Attention, Status, Job, Change, Repository, Runner, Time }
public sealed record TableJob(Job Job, Change? Change, bool Watched, bool Stale, int Observed);
public sealed record TableQuery(StatusFilter Status, RepositoryScope Scope, string Repository, RunnerFilter Runner, string Change,
    string Text, JobColumn Column, bool Descending);
public sealed record TableFacet(string Key, string Title, int Count, bool Chosen, string Note);
public sealed record TableResult(TableQuery Query, TableJob[] Rows, string Title, string Counts, string Note, string Empty,
    bool CanReset, TableFacet[] Statuses, TableFacet[] Repositories, (string Key, string Title)[] Runners, (string Key, string Title)[] Columns);
public static class JobTable
{
    public static TableQuery Start { get; }   // Live, All, "", All, "", "", Attention, false
    public static TableQuery Resolve(string saved, string[] repositories);
    public static TableQuery Pick(TableQuery query, string key);
    public static bool Includes(TableQuery query, TableJob job);
    public static TableResult Build(TableQuery query, TableJob[] jobs, Workflow[] waiting, int now);
}
```

- `StatusFilter.Live` is every status but `Completed`; `All` includes completed rows (the live feed keeps jobs that finished in the last reading; the demo has one).
- `Scope.Others` is every repository that is not watched. `Scope.One` matches `Repository` ignoring case.
- `Text` matches, ignoring case, any of: job name, workflow name, change title, branch, repository, runner labels. Words separated by spaces must all match.
- Sort `Attention` (default): status order Queued, Waiting, Pending, Requested, Running, Other, Completed; then longest time first; then key. Other columns sort by their text with the key as the tie-break, so order is total and stable.
- `Pick` applies one key of 1.1: `status/…` sets `Status`; `repository/*`, `repository/@others` or `repository/{key}` sets the scope; `runner/…` sets `Runner`; `column/…` sets `Column` ascending, or flips `Descending` when it is already the column. An unknown key returns the query unchanged.
- `Resolve` accepts the old route strings and both repository key forms: `""`, `@other`, `@status/{word}`, `@change/{key}`, a bare repository name, or `owner/name`. Unknown input gives `Start`.
- Facets: `Statuses` is "All jobs" (`status/live`), then one per status that has rows, then "Finished" (`status/completed`) when any. `Repositories` is "All repositories", each watched repository, then "Other repositories" when any are unwatched; `Note` carries a stale repository's "Last seen 3m ago". `Runners`, exact titles: "Any runner", "Macs", "GitHub-hosted", "Self-hosted". `Columns`, exact titles: "Needs attention", "Status", "Job", "Change", "Repository", "Runner", "Time".
- `Title`: "All jobs", "{repository title}", "Other repositories", "{status word} jobs", or the change's title. `Counts`: "{n} running · {n} queued · …", zero parts left out, "No jobs" when empty. `Empty`: "Nothing is running or waiting." with no filter; "No jobs match." with one (`CanReset` true).

Tests, `JobTableFixtures`, `PASS job table` plus the four moved lines (2.2): each filter alone and combined; search on each field and two words; every column both ways is a total order (sorting a shuffled copy gives the same keys); `Pick` for every key form, the column flip and an unknown key; `Resolve` for every old form; facet counts and the chosen flags; counts text; empty states; the demo at 0 and 30 (the selected job moves as the existing checks expect).

#### 2.3.10 `LimitsRules` (Core, `limits-and-charts`)

```csharp
public sealed record LimitsInput(Plan Plan, string Macs, string Hosted, string OtherMacs, string OtherHosted, bool IncludePublic);
public sealed record LimitsCheck(ReferenceLimits? Limits, string Problem, LimitsInput Normal);
public static class LimitsRules
{
    public const string Owner = "{owner}";                 // stands for the second owner's name in a problem
    public static LimitsCheck Check(LimitsInput input, bool other);
    public static LimitsInput Choose(LimitsInput input, Plan plan);
    public static LimitsInput From(ReferenceLimits limits, Plan plan);
    public static (int Macs, int Hosted) For(Plan plan);   // Free 5, 20; Pro 5, 40; Other 0, 0
}
```

A field is trimmed and must be a whole number from 1 to 100,000, digits only. Choosing `Free` or `Pro` overwrites the two personal fields with `For(plan)`; editing either switches the plan to `Other`. One draft does not say which of the two happened last, so the view model calls `Choose` when a draft's plan differs from the one before, and `Check` makes the plan follow the numbers: a plan they do not match becomes `Other`. Problems, first that applies: "Enter whole numbers from 1 to 100,000."; "Macs can't exceed the total."; for the second owner, shown only when `other`: the same two ending "for {owner}.", where the view model replaces `{owner}` with the name. Empty second-owner fields mean 0 (no limits known) and are valid. With `other` false the second owner's fields raise no problem, and a pair that is not valid counts as blank. The result must satisfy `ReferenceLimits.Valid`.

Tests, `LimitsFixtures`, `PASS limits form`: blank, zero, negative, decimal, 100001, spaces, non-ASCII digits refused; Macs above total; plan presets; editing flips the plan; round trip `From` → `Check`; second owner empty and partly filled.

#### 2.3.11 `Charts` (Core, `limits-and-charts`)

```csharp
public sealed record Axis(int From, int To, (int At, string Text)[] Ticks);
public sealed record TrendPoint(int At, int Running, int Queued, string Text);
public sealed record TrendShape(Axis Axis, int Top, int Limit, TrendPoint[][] Runs, string Caption);
public static class Charts
{
    public static Axis Time(int from, int to, int offset, int most);
    public static TrendShape Trend(Observation[] readings, int from, int to, int offset, int limit, int columns);
    public static (string Title, string Figure, string Note, Tone Tone)[] Metrics(CapacityHistory history, string plural);
    public static string[] Days { get; }   // "Mon" … "Sun"
    public static (int Day, int Hour, int Level, string Text)[] Busy(Observation[] readings, int from, int to, int offset);
    public static (string Title, string Figure, int Permille)[] Shares((string Repository, int Seconds)[] used);
    public static (string Title, int Count, string Median, string Slow, string Longest)[] Waits(RunnerWait[] waits);
}
```

`Time` picks the step from 5 m, 15 m, 1 h, 3 h, 6 h, 1 d so that at most `most` ticks fit, aligned to local time. When one tick a day is still too many it goes on to every second, third, … local midnight; ticks a day or more apart are labelled "Mon" … "Sun", shorter steps with `Words.Clock`. When the step that fits has no round time in the range, it keeps every second or third tick of the shorter step instead, so an axis is bare only when no 5-minute time is in range. `Trend` starts its axis at the first reading in the period, splits at gaps longer than `HistoryAnalysis.MaxGap`, thins the runs together to at most `min(240, clamp(columns, 20, 400))` points by keeping, per bucket, the point with the highest value, running or queued (then the most running, then the longest queue), so that what sets `Top` is always drawn, picks ticks with `most = clamp(columns / 10, 2, 12)`, and sets `Top` to the larger of the limit and the highest value, rounded up to a multiple of 5 and never under 5. `TrendPoint.Text` is "{Clock} · {n} running · {n} queued". `Busy` gives, for each local weekday (0 = Monday) and hour, the share of observed time at or above the limit as level 0 (none), 1 (under 10%), 2 (under 30%), 3 (under 60%), 4; -1 when unobserved; `Text` is "{Day} {hour}:00 · full {p}% of the time" or "{Day} {hour}:00 · not observed". `Shares` are sorted by seconds, at most six lines, the rest summed as "Others". `Waits` groups by repository (an owner and a name; the title is the name, and "owner/name" where two owners share it), most waits first: the median, the 90th percentile and the longest, each as `Words.Span`; a repository with fewer than three waits shows "–" for the 90th percentile.

Tests, `ChartFixtures`, `PASS charts`: tick steps for 1 h, 24 h, 168 h; tick and point counts at 20, 54, 80 and 400 columns; a gap splits runs; thinning keeps peaks; `Top`; busy levels, texts and unobserved hours; shares sum to 1000; a half-hour offset.

#### 2.3.12 `RequestBudget` (Core, `budget-and-blindspots`)

```csharp
public sealed record BudgetPlan(int PerHour, int Interval, string Text, bool Fits);
public static class RequestBudget
{
    public const int Hourly = 5000, PerCheck = 4, Background = 300;
    public static BudgetPlan For(int watched, int owners, int remaining, int reset, int now);
}
```

A watched repository costs about `PerCheck` requests per check. The interval is 30 s while that fits in 60% of the hourly allowance after `Background`, otherwise the smallest of 60, 120, 300 that fits. `Text`: "Watching {n} repositories uses about {x} of GitHub's 5,000 requests an hour. Checks run every {interval}." `Fits` false adds "That is too many to check every five minutes; watch fewer." The live pulse (today 30/120/300 s in `LivePulse`) takes its visible interval from here.

Tests, `BudgetFixtures`, `PASS request budget`: 1, 4, 10, 25, 60 repositories; low remaining allowance; text.

As built: `Background` is counted once per owner, so checks get 60% of `5000 - 300 × owners`, and `PerHour` includes those background reads. `remaining` below zero means the allowance is not known. When it is known, under 1,000 and `reset` is still ahead, the interval is 300 s and `Text` gains "Little of this hour's allowance is left, so checks are slower until it resets." One repository reads "Watching 1 repository".

#### 2.3.13 `Blindspots` and `DiagnosticRules` (Core, `budget-and-blindspots`)

```csharp
public sealed record BlindInput(bool Cli, bool Token, bool Background, bool Browser, bool Tray, bool Notices, bool SelfHosted,
    bool OtherOwners, bool Private, int Unwatched, bool StatusFeed, bool Demo);
public static class Blindspots
{
    public static (string Key, string Title, string Detail, bool Now)[] All(BlindInput input);
    public static string AlertNote(BlindInput input);
}
public sealed record DiagnosticInput(string Version, string Platform, string Runtime, SessionFacts Facts, string Store, int Watched,
    int Owners, string[] Names, string[] Recent, bool HideNames);
public static class DiagnosticRules
{
    public static (string Title, string Detail)[] Health(SessionFacts facts, string store, int now);
    public static (string Title, string Detail)[] Meanings { get; }
    public static string Report(DiagnosticInput input, int now);
}
```

`SessionFacts` is a Core copy of `SessionHealth`'s fields. Blindspots, always all thirteen, `Now` true when it applies to this device at this moment: `closed` (nothing is checked while the app is closed or, on a phone or in a browser, once the system suspends it); `polling` (changes between checks are inferred; short jobs can be missed); `limits` (GitHub does not publish your concurrency limits; they are what you entered); `orgs` (other owners' totals are unknown unless entered); `selfhosted` (self-hosted runners are counted from jobs seen, so the number is "at least"); `unwatched` (repositories that are not watched are checked about every ten minutes); `logs` (the app never reads logs; it knows the failing step's name only); `approvals` (it can tell that a run waits for approval, not always for whom); `concurrency` (it sees that a run is held, not which run holds it); `incident` (GitHub's status page can lag the problem); `private` (repositories the token cannot read are invisible); `notices` (notifications are off or not available here); `devices` (QueueCanary on another device or in another browser alerts on its own and draws on the same hourly request allowance; nothing is shared between them; `Now` is always false because it cannot be known). `AlertNote` is one sentence for this device: "" on a desktop with notifications on; "Alerts arrive only while QueueCanary is open on screen." on a phone; "Alerts arrive only while this tab is open." in a browser; "Alerts are a bell in this terminal, and only while it runs." in the terminal; "Notifications are off for QueueCanary in system settings." when denied.

`Health` is the six facts of today plus "History": "Saved on this device" or, when `store` is not empty, "Can't be saved: {store}. Alerts may repeat after a restart." `Report` is plain text: version, platform, runtime, the health facts, counts, the last 20 entries of `Recent`, with every string in `Names` replaced by `repo-1`, `owner-1`, … when `HideNames`. It never contains a token; the fixture proves it by planting one.

Tests, `BlindFixtures`, `PASS blindspots and diagnostics`: thirteen keys; `Now` for phone, browser, CLI and token inputs; each `AlertNote`; the store fact both ways; names hidden and shown; planted token absent; report under 8,000 characters.

As built:

- `BlindInput`: `Cli`, `Background`, `Browser` and `Tray` are the `PlatformTraits` of the same name. `Token` is "signed in with a token". `Private` is "a repository is known to be out of reach". `Notices` is false only when the system reports the notification permission as denied; not asked yet, granted and a platform without notifications all pass true.
- `All` returns the marked entries first, so a caller does not sort again. `polling`, `limits`, `logs`, `approvals`, `concurrency` and `devices` are never marked. `incident` is marked when the status page is not read. `notices` is marked only when denied. `Demo` turns off `closed`, `incident` and `private`.
- `Health` titles the second fact "GitHub requests", because a token sign-in makes none through the CLI.
- `Report` takes `Names` as "owner/name" or a bare owner and replaces them as whole words, ignoring case, in `Recent` and `Store` only. It removes GitHub's token forms, a prefixed one also when a line break wraps it, and any 40 hexadecimal characters in a row, so a commit hash goes too. It cannot hide a user name inside a file path in `Store`; the caller must not pass one.
- Every number is written with the invariant culture, and both fixtures run under three cultures.

### 2.4 New GitHub pieces

| File | What | Pull request |
|---|---|---|
| `CliLookup.cs` | `public static string? Find(Func<string, bool> exists, string? path, bool windows)`: searches `PATH` (with `.exe`/`.cmd` on Windows), then `/opt/homebrew/bin/gh`, `/usr/local/bin/gh`, `/usr/bin/gh`, `/home/linuxbrew/.linuxbrew/bin/gh`, `%ProgramFiles%\GitHub CLI\gh.exe`. `GitHubCli` uses it. | `gh-lookup` |
| `GitHubWrite.cs` (interface) | `public interface IGitHubWrite { Task<WriteResult> PostAsync(string path, CancellationToken cancellation); }`, `public sealed record WriteResult(bool Accepted, int Status, string Message)`. | `prompt-and-notices` |
| `PendingApprovals.cs` | `GET repos/{o}/{r}/actions/runs/{id}/pending_deployments` for runs with a `Waiting` job; returns one `Approval` per environment with `Mine` from `current_user_can_approve` and `TimerUntil` from `wait_timer` and `wait_timer_started_at`. Fork approvals need no read: run conclusion `action_required`, and `CanPush` from the repository's `permissions.push`, which `ActionsFeed` reads in the same pull request. | `live-needs-you` |
| `StatusFeed.cs` | `public static Incident Parse(JsonElement components, int now)` over `https://www.githubstatus.com/api/v2/components.json`: active when the component named "Actions" is not `operational`. Read with its own `HttpClient` from `HostOptions.Http`, no token, at most every 5 minutes, only when the status-feed switch is on. A failed read is "no incident". | `live-incident` |
| `ActionsFeed.cs` | Reads `steps` (2.3.4) and the repository's `default_branch`. | `live-failure-card`, `live-alerts` |
| `GitHubWrite.cs` (implementations) | `IGitHubWrite` implemented by `GitHubCli` (`gh api -X POST`) and `GitHubHttp`. Only two paths are ever built: `repos/{o}/{r}/actions/runs/{id}/cancel` and `…/rerun-failed-jobs`; a guard refuses any other. | `live-actions` |

Fixtures use recorded JSON shapes with invented names, as `ActionsFixtures` does. No test reaches GitHub.

As built (`gh-lookup`): `Find` asks about the fixed places of its own system only: the four Unix places when `windows` is false, `%ProgramFiles%\GitHub CLI\gh.exe` when it is true. Empty and relative `PATH` entries are passed over. `GitHubCli.Locate()` is the one answer to "is the CLI found" (3.2 rule 6); it counts only a file that may be run, and is asked again for every request. A `gh.cmd` shim gets every argument quoted; an argument that `cmd.exe` would change (`"`, `!`, a line break, a trailing backslash, or a `%` that is not a two-digit escape or would name a variable) is refused with "GitHub unavailable". A CLI that cannot be started is "Cannot launch gh". Nothing of this was run on Windows.

### 2.5 Session changes (App)

- `MonitorSession` gains the sources behind the new contracts and keeps publishing in `Publish`/`Frame`. One new internal method, `Compose(int now)`, turns the current readings into contract values through the Core modules and `Mapping`; both live and demo paths call it, so the demo exercises the same mapping as live data. It composes only for view models that have been mounted or observed (1).
- **Seeing.** `SetWatching(bool)` keeps its meaning: while true, the failures listed in the glance count as seen. Its only callers are a stand-alone `GlanceViewModel.Shown` and `ShellViewModel`, which passes `Shown && Focused && Route.Place == Place.Glance`; the session is watched when either is true. `IShell.Shown` alone never calls it. "Visible" for the pulse and the checking interval is `IShell.Shown` or any stand-alone glance shown.
- **Notices.** The session calls `Alerts.Decide` after each reading, saves the marks, then calls one C# callback, `Action<Outgoing>? Announce`, which `CanaryApp` sets (3.2 rule 5). The session never touches `IShell.Notices` itself.
- Settings keys (through `IKeyValueStore`, 3.3): existing profile keys unchanged; new `levels` (JSON map repository → level and branch switch), `alerts`, `privacy`, `actions`, `pools`, `bells`, `setup` (done flag), `route` (last place, as a link). A profile without `levels` is read as: watched → `Watch`, others → `Off` (`profile-levels`).

---

## 3. Host seam

Every front end starts the same way: claim the instance, start its toolkit, and inside the toolkit's start callback build a `HostOptions`, build one `CanaryApp`, call `Start` and show the shell. The seam is in `src/QueueCanary.App/Hosting/` (namespace `QueueCanary.App.Hosting`). No new project: every host already references `QueueCanary.App`.

### 3.1 What the host gives

File `Hosting/Seam.cs`, exact:

```csharp
namespace QueueCanary.App.Hosting;
using AdamE.Oahu.Hosting;

public interface IKeyValueStore { string? Read(string key); void Write(string key, string text); void Remove(string key); }

/// One secret: the GitHub token. Persists is false where it is gone when the app closes.
public interface ISecretStore { bool Persists { get; } string? Read(); void Write(string secret); void Clear(); }

public interface ILinks { void Open(string url); }

/// Native notifications posted from C#. Null on hosts that post from native code (3.5).
public interface INotifier
{
    NoticePermission Permission { get; }
    void Request(Action<NoticePermission> answered);   // answered may arrive on any thread
    void Post(Notice notice);                          // the same Key replaces the earlier notice; the payload is notice.Link
    void Withdraw(string key);
}

/// The bird outside any screen, and bringing the main surface forward. Both may do nothing.
public interface ISurface { void Show(Bird bird); void Present(); }

/// The type argument is always the contract interface: Mount<IGlance>(viewModel).
public interface IScreens { OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel) where TContract : class; }

public sealed record PlatformTraits(string Title, bool Tray, bool Cli, bool Background, bool Browser, bool Notices, bool Quits);

public sealed record HostOptions(PlatformTraits Traits, IScreens Screens, IKeyValueStore Settings, ISecretStore Secrets,
    ILinks Links, ISurface Surface, INotifier? Notifier, string HistoryFolder)
{
    public Instance? Instance { get; init; }                    // required where Traits.Quits (3.2 rule 9)
    public Action? Exit { get; init; }                          // ends the process; required where Traits.Quits
    public Func<HttpMessageHandler>? Http { get; init; }        // default: new SocketsHttpHandler(); must never answer from a cache
    public Func<string, IUsageStore>? Stores { get; init; }     // by history key; default: SQLite file in HistoryFolder
    public IGitHubApi? Api { get; init; }                       // tests only
    public TimeProvider? Time { get; init; }                    // tests only
    public bool Demo { get; init; }
    public bool Stress { get; init; }
    public string Version { get; init; } = "";
}
```

`IScreens` is one line in every host, using that host's own `OahuScreens`:

```csharp
public OahuMount Mount<[OahuContractLookup] TContract>(TContract viewModel) where TContract : class => OahuScreens.Mount<TContract>(viewModel);
```

OAHU finds the exporter by the type argument. The marker makes OAHU's analyzer report `OAHU100` at any call that lets C# infer a view-model class, which would otherwise build and then throw at start. `CanaryApp` always names the interface: `Screens.Mount<IGlance>(glance)`. (Checked: with the marker, `screens.Mount(new SomeClass())` is refused at build time.)

`PlatformTraits`: `Tray` true where a glance lives outside the main surface (macOS, KDE, WinUI); `Cli` true where the GitHub CLI can exist (macOS, GNOME, KDE, WinUI, terminal); `Background` true where the process keeps checking with no surface on screen (macOS, GNOME, KDE, WinUI); `Browser` true for the web; `Notices` true where notifications can be posted at all; `Quits` true where the app has a Quit control and may run beside another copy (macOS, GNOME, KDE, WinUI, terminal). `AppStatus.CanQuit` is `Quits`.

`HostOptions.Http` gives the handler for every request to GitHub and to the status feed. Shared code cannot configure a platform's handler, and a cached answer stamped as fresh would be a wrong reading, so each host that does not use the default passes one with caching off: Apple hosts an `NSUrlSessionHandler` over an ephemeral configuration with `RequestCachePolicy = ReloadIgnoringLocalCacheData` and no `URLCache`; Android the default `AndroidMessageHandler` (no cache is installed); the web host a `DelegatingHandler` that sets the fetch option `cache: "no-store"` on each request. `GitHubHttp`'s own conditional requests (`If-None-Match`) are unaffected.

### 3.2 What the host gets

File `Hosting/Instance.cs` and `Hosting/CanaryApp.cs`, public surface exact:

```csharp
/// One QueueCanary process per history folder.
public sealed class Instance : IDisposable
{
    public static Instance? Claim(string folder);             // null when another process holds the folder
    public static bool Signal(string folder, string link);    // ask the holder to come forward and open the link; false if nobody answered in a second
    public event Action<string>? Activated;                   // a link, or "" for "come forward"; raised on a pool thread
    public void Dispose();
}

public sealed class CanaryApp : IDisposable
{
    public CanaryApp(HostOptions options);          // UI thread only, inside the toolkit's start callback
    public MonitorSession Session { get; }
    public ShellViewModel Shell();                  // the one shell; a second call returns the same object
    public GlanceViewModel Glance();                // a new stand-alone glance for a tray surface
    public void Start();                            // opens the store, begins the pulse, restores the last route; live if a profile exists, else setup or the demo
    public void Suspend();                          // phone background, page frozen
    public void Resume();
    public void OpenNotice(string link);            // a notification was clicked or a second launch asked: route, ISurface.Present, IShell.Forward
    public Task FlushAsync();                       // pending history written
    public bool Flush(TimeSpan limit);              // blocking form for desktop exit; false if the limit passed. Never called in the browser
    public void Dispose();                          // never blocks
}
```

Rules:

1. **UI thread.** The constructor records the current thread and `SynchronizationContext.Current`. If the context is null and `Traits.Browser` is false it throws `InvalidOperationException("QueueCanary needs a UI thread context. Build CanaryApp inside the toolkit's start callback.")`. There is no fallback context and no host-supplied post: OAHU's GTK and Qt hosts install their context only inside `OahuScreens.Run(start)` and drop posts once it returns, so a `CanaryApp` built before `Run` would queue work on a rival context that nothing drains. In the browser, work runs on the only thread. Every stream, every view model method and every seam call is used on that thread. Debug builds assert it.
2. **Pulse.** One timer owned by `CanaryApp`, created with `Time.CreateTimer` (so a fake `TimeProvider` drives it in tests), firing every second while any surface is shown (`IShell.Shown`, a stand-alone `IGlance.Shown`) or the demo is playing, and every 10 seconds otherwise. Each tick posts `Session.Pulse(visible)` to the UI thread, and a tick is dropped while the previous one is still queued. Hosts have no timer of their own; the Mac's `NSTimer` is removed in `mac-on-seam`. Live checking keeps its own schedule inside the session (`RequestBudget` interval while shown, 120 s hidden, 300 s when the allowance is low), as today.
3. **Away is inferred from the clock.** When a pulse runs more than three pulse intervals, and at least 30 seconds, after the previous one by `Time.GetUtcNow`, the process was asleep, suspended, stopped or frozen: `CanaryApp` passes that gap to the alert rules as the away window (2.3.3) and refreshes if a check is due. This is the only mechanism for desktops and the terminal: no host registers for `login1`, power events or signals about sleep. `Suspend` and `Resume` exist for the two cases where the platform tells the app first: `Suspend` stops the timer, shows `new Bird(Mood.Quiet, "", "QueueCanary. Not checking right now", 0, Stale: true)` through `ISurface.Show` so that nothing outside the app keeps showing an old state, and starts `FlushAsync`; `Resume` restarts the timer, shows the current bird and applies the gap rule. Calls pair up; a second `Suspend` is ignored. Callers: iOS `didEnterBackground`/`willEnterForeground`; Android process lifecycle `ON_STOP`/`ON_START`; the web page's `freeze`/`resume` and `pagehide`/`pageshow`. **A hidden browser tab is not suspended**: it keeps the 120-second hidden schedule, because the favicon, the title and notifications matter exactly while the tab is hidden. The Mac may keep its existing sleep and wake calls.
4. **The bird.** `CanaryApp` calls `ISurface.Show` on the UI thread whenever `Session.Bird` changes, and once at `Start`.
5. **Notices.** `CanaryApp` sets `Session.Announce` (2.5) and is the only receiver. With a notifier it calls `Notifier.Post`; without one it publishes the notice to the `IShell.Notices` source, which the native shell observes. Each front end uses exactly one path (3.5), and nothing in C# ever observes `IShell.Notices` (1.3).
6. **GitHub and the token.** The API is chosen at `Start` and after sign-in or sign-out: the CLI (`GitHubCli` with `CliLookup`) when `Traits.Cli`, the CLI is found and no token is stored; otherwise `GitHubHttp` over one `HttpClient` built on `HostOptions.Http`. With neither, the phase is `SignedOut`. `CanaryApp` reads `Secrets.Read()` once, on the UI thread, at `Start`, after `UseToken` and after `SignOut`, keeps the value in a field and gives `GitHubHttp` a function that returns that field. `ISecretStore` is never called from another thread or per request: a Keychain, KeyStore or DPAPI read, or a `secret-tool` process, for every request would be slow and would break rule 1.
7. **The store.** `Start` opens the history store before the first reading, which is also the first use of the SQLite provider. If that fails, the app runs without history and says so three ways: the "History" fact of `IDiagnostics.Health` (2.3.13), `Advisory` of kind `Storage` ("History can't be saved on this device. Alerts may repeat after a restart."), and `UsageView.Problem`. It never fails silently and never crashes.
8. **Exit.** `IShell.Quit` calls `Flush(TimeSpan.FromSeconds(2))` and then `HostOptions.Exit`. Where the runtime supports it (not phones, not the browser) `CanaryApp` registers `PosixSignalRegistration` for `SIGTERM` and `SIGHUP` and takes the same path on the UI thread, so a terminal that closes or a session that logs out still saves. `Dispose` stops the timer, closes the mounts and releases the instance; it never blocks and never calls `Flush`, because WebAssembly refuses to block. Phones save through `Suspend`. The browser's store writes behind (3.3).
9. **One instance.** Saved history is loaded once and written back whole, and settings are one file, so two processes on one folder would repeat notices, overwrite each other's settings and spend the request allowance twice. Where `Traits.Quits`, the host's `Main` calls `Instance.Claim(folder)` before it starts its toolkit. `Claim` takes an exclusive lock on `{folder}/instance.lock` (opened with `FileShare.None`, held until exit) and listens on the Unix-domain socket `{folder}/instance.sock` (no socket when the path is longer than 100 bytes). If `Claim` returns null the host calls `Instance.Signal(folder, link)` with the link it was launched with or `""`, prints "QueueCanary is already running.", and exits 0. The holder's `CanaryApp` subscribes to `Activated`, posts to the UI thread and calls `OpenNotice(link)`, or `ISurface.Present` and `IShell.Forward` for `""`. So launching the app again is how a user gets back to a hidden GNOME window, and GNOME beside KDE (which share a folder, 3.3) run one watcher, not two. The constructor throws when `Traits.Quits` and `HostOptions.Instance` is null. Phones are single-instance by the system. The web page holds `navigator.locks.request("queuecanary", …)` for its lifetime; a second tab shows "QueueCanary is open in another tab." and starts when the lock frees.
10. **Tests.** `HostFixtures` (`PASS host seam`, `host-seam`) runs `CanaryApp` on the replay tests' `UiThread` with in-memory stores, a recording notifier, a recording surface and a fake `TimeProvider`: the bird reaches the surface at each demo chapter; notices reach the notifier once, and with no notifier reach `IShell.Notices` once; the pulse ticks at one second shown and ten hidden; a clock jump of two minutes produces one away summary with no `Suspend` call; `Suspend` shows the not-checking bird and `Resume` the current one; a null context throws; the wrong thread throws; `Secrets.Read` is called once per sign-in, never per request; a store that fails to open gives the three signs of rule 7; `Quit` flushes, then exits; `Flush` returns true with nothing pending; no token is ever written to `IKeyValueStore`. `InstanceFixtures` (`PASS one instance`, also `host-seam`): a second claim on the same folder is null; `Signal` reaches `Activated` with its link; disposing frees the folder.

Shared implementations in `Hosting/` (`host-helpers`), all plain .NET, each with cases in `HelperFixtures` (`PASS host helpers`): `MemorySettings`; `FileSettings(string path)` (one JSON object; written to a temporary file and moved into place; round trip, a corrupt file reads as empty and is kept aside as `.bad`); `MemorySecrets`; `EnvironmentSecrets(params string[] names)` (read-only, `Persists` false); `SecretTool` (Linux `secret-tool store|lookup|clear` with attributes `application queuecanary`; the token goes through standard input, never the command line; tested against a fake executable on `PATH`); `ProcessLinks` (accepts only a URL that `Uri` parses as absolute `https`; starts `open` or `xdg-open` with the URL as one argument, and on Windows `Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })`, never `cmd /c start`, which would run whatever follows an `&`; tested with a recording starter and a URL holding `&calc`); `Folders` (per-platform folders from the table below); `NoSurface`.

### 3.3 Storage

| Front end | Settings (`IKeyValueStore`) | History (`IUsageStore`) | SQLite provider, set by the host first thing in `Main` |
|---|---|---|---|
| macOS | `NSUserDefaults` (existing keys) | `~/Library/Application Support/QueueCanary/history.sqlite3` (existing) | `SQLitePCLRaw.provider.sqlite3` (system library), as today |
| iOS | `NSUserDefaults` | `Library/Application Support/QueueCanary/history.sqlite3`, excluded from backup | `SQLitePCLRaw.provider.sqlite3` (system library) |
| Android | `SharedPreferences` file `queuecanary` | `Context.FilesDir/history.sqlite3`; `android:allowBackup="false"` | `SQLitePCLRaw.bundle_e_sqlite3` |
| GNOME, KDE | `FileSettings` at `$XDG_CONFIG_HOME/queuecanary/settings.json` (default `~/.config`) | `$XDG_DATA_HOME/queuecanary/history.sqlite3` (default `~/.local/share`); the instance lock is in this folder | `SQLitePCLRaw.bundle_e_sqlite3` |
| WinUI | `FileSettings` at `%LOCALAPPDATA%\QueueCanary\settings.json` | `%LOCALAPPDATA%\QueueCanary\history.sqlite3` | `SQLitePCLRaw.bundle_e_sqlite3` |
| Terminal | `FileSettings` in the platform's folder above, file `terminal.json` | Same folder, `terminal/history.sqlite3` (the lock is in `terminal/`), so a desktop app on the same machine never shares a file with it | `SQLitePCLRaw.bundle_e_sqlite3` |
| Web | `localStorage`, keys prefixed `queuecanary.` | No SQLite. `SnapshotStore` in IndexedDB (below) | None |

The bundled SQLite is used everywhere but Apple, where the system library is always present; no host depends on finding a system library by name. `QueueCanary.App` keeps `Microsoft.Data.Sqlite.Core` and loses its `SQLitePCLRaw.provider.sqlite3` reference and the static `SetProvider` call in `UsageStore.cs` (`mac-on-seam`). Each host project references its provider package and calls `SQLitePCL.raw.SetProvider(...)` or `SQLitePCL.Batteries_V2.Init()` first thing in `Main`. The replay tests use `bundle_e_sqlite3`. GNOME and KDE deliberately share settings and history; rule 9 makes sure only one of them runs at a time. The terminal beside a desktop app is two watchers with separate alerts, which the `devices` blindspot says.

**`SnapshotStore`** (`Hosting/SnapshotStore.cs`, `snapshot-store`) is a managed, in-memory `IUsageStore`:

```csharp
public sealed class SnapshotStore : IUsageStore
{
    public SnapshotStore(byte[]? saved);   // what the host read for this history key; null only when it looked and found nothing
    public event Action? Changed;
    public byte[] Export();                // versioned JSON, gzip-compressed
    // IUsageStore members
}
```

It keeps the same rows as the SQLite store (capacity samples, waits, saved runs, seen marks, notice marks, job outcomes) and applies the same seven-day retention. There is no `Import`: a store cannot exist before its saved bytes were read, so an empty store can never overwrite a saved week. The web host therefore **awaits every record of IndexedDB database `queuecanary`, store `history` (keyed by history key, the same key `HostOptions.Stores` is called with) before it builds `CanaryApp`**, and passes `Stores = key => new SnapshotStore(records.GetValueOrDefault(key))`. It writes `Export()` back 5 seconds after the last `Changed`, and at once on `visibilitychange` to hidden and on `pagehide`. `SnapshotFixtures` (`PASS snapshot store`) runs the existing `HistoryFixtures` and `MemoryFixtures` cases against both stores and round-trips `Export` into a new store.

### 3.4 The token

| Front end | Preferred sign-in | Where a pasted token is kept | `Persists` |
|---|---|---|---|
| macOS | GitHub CLI; nothing is stored | Keychain, generic password, service `dev.queuecanary.github` | true |
| iOS | Pasted token | Keychain, `kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly`, not synchronised | true |
| Android | Pasted token | Encrypted with an AES-GCM key held in `AndroidKeyStore`; ciphertext in private preferences | true |
| GNOME, KDE | GitHub CLI | `SecretTool`; when `secret-tool` is missing, `MemorySecrets` | true / false |
| WinUI | GitHub CLI | `%LOCALAPPDATA%\QueueCanary\token.bin`, protected with DPAPI for the current user | true |
| Terminal | GitHub CLI, then `GH_TOKEN` or `GITHUB_TOKEN` | `MemorySecrets` | false |
| Web | Pasted token | `sessionStorage`; gone when the tab closes | false |

A fine-grained token needs read access to Actions and Metadata, plus Actions write only if cancel and re-run are wanted; a classic token needs `repo`. `SetupView.TokenHelp` says this, and `TokenUrl` is `https://github.com/settings/personal-access-tokens/new`. GitHub's device sign-in cannot be used from a browser (no cross-origin access) and needs a registered app elsewhere, so it is not used anywhere. The token is never logged, never put in a URL, never written through `IKeyValueStore` and never part of the diagnostic report. Where `Persists` is false the setup screen says: "The token is kept until you close QueueCanary." The Apple Keychain code is `src/QueueCanary.Apple/Keychain.cs`, added by `live-setup-and-sign-in` and compiled into both Apple hosts.

### 3.5 Links, notifications, the bird

| Front end | Links | Notifications | Bird (`ISurface.Show`) | `Present` |
|---|---|---|---|---|
| macOS | Swift `openURL` in the screen | C#: `UNUserNotificationCenter`; thread identifier = `Notice.Thread`; click → `CanaryApp.OpenNotice(link)` | `BirdItem` (existing), plus stale (hollow) and NeedsYou | Shows and activates the window, closes the popover |
| iOS | SwiftUI `openURL` | C#: `UNUserNotificationCenter`. The app can post only while it runs in the foreground, so the delegate's `willPresent` must return banner, list and sound, or nothing would ever appear | Nothing (no icon badge: it would go stale the moment iOS suspends the app) | Nothing |
| Android | `LocalUriHandler` | C#: `NotificationManager`, channels below, `POST_NOTIFICATIONS` asked when alerts are first chosen | Nothing | Nothing |
| GNOME | `Gtk.UriLauncher` | Native: `GLib.Application.send_notification` from `IShell.Notices`; default action `app.open-notice` with the link as its parameter | Nothing in C#; the window shows it | Native, on `IShell.Forward` |
| KDE | `Qt.openUrlExternally` | Native: `KNotification` from `IShell.Notices`, events below; the default action calls `openNotice(link)` | Nothing in C#; the tray item in C++ follows `IShell.Bird` | Native, on `IShell.Forward` |
| WinUI | `ILinks` → `Launcher.LaunchUriAsync` | C#: `AppNotificationManager`; the link is the activation argument; click → `OpenNotice(link)` | Tray icon and tooltip | Shows and activates the window |
| Terminal | `ProcessLinks`; over SSH or when it fails, the URL is shown to copy | C#: bell, and `ESC ] 9 ; text BEL` where the terminal supports it; nothing to click | Terminal title | Nothing |
| Web | `window.open(url, "_blank", "noopener")` in the click | C# `INotifier` through three imported JavaScript functions (`permission`, `request`, `post`); the link is the notification's `data`; click focuses the tab and calls `OpenNotice(link)` | Nothing in C#; React sets the favicon and title from `IShell.Bird` | React, on `IShell.Forward` |

Every notification carries `Notice.Link` as its payload and hands it back on click, so a click after a restart needs no memory of the notice. Channels and events by `NoticeKind`, exact:

| Kind | Android channel (importance) | KDE `notifyrc` event |
|---|---|---|
| `Failed` | `failed` (high) | `failed` |
| `Branch` | `failed` (high) | `branch` |
| `LongWait` | `waiting` (default) | `waiting` |
| `NeedsYou` | `needs_you` (high) | `needsYou` |
| `Finished` | `finished` (default) | `finished` |
| `Away` | `away` (default) | `away` |

A sample notice uses the channel or event of the kind it samples. On GNOME and KDE the session treats the permission as `Granted` (`Traits.Notices` true, no notifier). `IPreferences.Sample` is how a user checks that notifications really arrive.

---

## 4. Screens per front end

### 4.0 Common to all eight

**Every front end draws all eight contracts.** What differs is arrangement. Each is complete when its smoke test shows every contract received demo data and the checklist below holds.

| Surface | Must show |
|---|---|
| Shell | Bird (where the platform has no tray), freshness, refresh, advisory, the current place, the prompt as a modal, demo controls, caption and leave button when `Demo.Active` |
| Glance | Rows with a heading wherever `Header` is set, then the folded line; per row: title, subtitle, time, problem, reason, hint, bell, "Open on GitHub", offers (disabled while `Pending`); footer line and meters; empty text |
| Changes | Grouped list; detail with sentence, hint, failure card, jobs, offers, bell; timeline (only while `Scale.Shown`) with job lanes, slot lanes, ticks, a "now" line, legend with marks, note, zoom; a bar's text on hover, tap or focus |
| Jobs | Status and repository facets, runner choice, search, sorting (headings or a sort menu), detail, notes, empty state with its action |
| Usage | Pickers, verdict, metrics, trend chart with gaps and a read-out, waits table, busy-hours grid, shares, pools with limit correction (only when the list is not empty), advice with "Copy" (only while `Advice.Shown`) |
| Settings | Repositories with level and default-branch switch, limits form, alerts with "Send a sample" (only while `Alerts.Shown`), privacy with what is kept and contacted, allow actions, erase history (asks first, natively), account, sign out, "Switch to the demo" |
| Setup | Sign-in choices the platform has, repository checklist, plan, alerts with the device's note, cost line, Start, "Try the demo" |
| Diagnostics | Blindspots (those with `Now` first), health facts, status meanings, "Hide names" switch, "Copy report" |

**Names.** No native view, widget, composable, component or page takes the bare name of a contract or record. The generated types own those names (`Meter`, `Lane`, `Trend`, `Glance`, `Preferences` …). Native pieces are named for what they are: `MeterView`, `LaneRow`, `TrendCanvas`, and the eight screens `ShellScreen`, `GlanceScreen`, `ChangesScreen`, `JobsScreen`, `UsageScreen`, `PreferencesScreen`, `SetupScreen`, `DiagnosticsScreen` (OAHU's generated providers call them by exactly these names). The two in-process C# front ends import the contract namespace under an alias where their toolkit has a type of the same name.

**Tone** maps to the platform's semantic colours, never fixed RGB: Plain → primary text; Muted → secondary text; Good → green/success; Active → accent/blue; Warning → orange or yellow/warning; Bad → red/error. No information is carried by colour alone: every row has its glyph and words, and every timeline bar its mark and text.

**Glyph** maps to the platform's icon set. Names per platform (SF Symbols / Material Symbols / Adwaita symbolic / Breeze / Segoe Fluent / terminal character with ASCII fallback in brackets):

| Glyph | SF Symbols | Material | Adwaita | Breeze | Segoe Fluent | Terminal |
|---|---|---|---|---|---|---|
| Bird | `bird.fill` | bundled vector | bundled symbolic | bundled | bundled font glyph | `●` [`*`] |
| Clock | `clock` | `schedule` | `preferences-system-time-symbolic` | `clock` | `E823` | `◷` [`~`] |
| Cross | `xmark.circle.fill` | `cancel` | `dialog-error-symbolic` | `dialog-error` | `EA39` | `✗` [`x`] |
| Play | `play.circle.fill` | `play_circle` | `media-playback-start-symbolic` | `media-playback-start` | `E768` | `▶` [`>`] |
| Check | `checkmark.circle` | `check_circle` | `emblem-ok-symbolic` | `emblem-success` | `E73E` | `✓` [`+`] |
| Minus | `minus.circle` | `do_not_disturb_on` | `list-remove-symbolic` | `list-remove` | `E738` | `–` [`-`] |
| Hourglass | `hourglass` | `hourglass_empty` | `content-loading-symbolic` | `view-refresh` | `E916` | `⧗` [`.`] |
| Hand | `hand.raised.fill` | `front_hand` | `dialog-question-symbolic` | `dialog-question` | `E8A7` | `!` [`!`] |
| Slash | `slash.circle` | `block` | `action-unavailable-symbolic` | `dialog-cancel` | `E711` | `⊘` [`/`] |
| Warning | `exclamationmark.triangle` | `warning` | `dialog-warning-symbolic` | `dialog-warning` | `E7BA` | `▲` [`^`] |
| Box, Folder | `shippingbox`, `folder` | `inventory_2`, `folder` | `package-x-generic-symbolic`, `folder-symbolic` | `package`, `folder` | `E7B8`, `E8B7` | none |
| Mac, Server, Terminal | `desktopcomputer`, `server.rack`, `terminal` | `desktop_mac`, `dns`, `terminal` | `computer-symbolic`, `network-server-symbolic`, `utilities-terminal-symbolic` | `computer`, `network-server`, `utilities-terminal` | `E7F4`, `E839`, `E756` | `M`, `S`, `T` |
| Bell, BellOff | `bell.fill`, `bell.slash` | `notifications`, `notifications_off` | `alarm-symbolic`, `notifications-disabled-symbolic` | `notifications`, `notifications-disabled` | `EA8F`, `E7ED` | `♪`, none |
| Chart, Gear, Grid, Person | `chart.xyaxis.line`, `gearshape`, `square.grid.2x2`, `person` | `show_chart`, `settings`, `grid_view`, `person` | `utilities-system-monitor-symbolic`, `emblem-system-symbolic`, `view-grid-symbolic`, `avatar-default-symbolic` | `office-chart-line`, `configure`, `view-grid`, `user` | `E9D2`, `E713`, `F0E2`, `E77B` | none |

A missing icon name falls back to the platform's generic "dialog information" icon; an implementer may substitute a closer icon from the same set. `Blank` draws nothing.

**The bird** is one shape in six states: Quiet (outline, muted), Working (filled, accent), Waiting (filled, warning, with `Text`), NeedsYou (filled, warning, with a hand badge and `Count`), Failed (filled, bad, with `Text`), Offline (outline with a slash). `Stale` draws the current state hollow or at half strength. `Label` is the accessibility text and tooltip everywhere. The Mac's `BirdItem` artwork is the reference; other platforms ship six vector files exported from it under `assets/bird/` (`oahu-all-hosts-pin` adds them once for all hosts).

**Native labels** (exact, English). Everything not in this table comes from the contract; a front end that finds itself writing any other word is composing text that belongs in Core.

| Where | Labels |
|---|---|
| Places | "Glance", "Changes", "All jobs", "Waits and usage", "Settings", "Diagnostics" |
| App | "Open QueueCanary", "Quit QueueCanary", "Check now", "Back", "Open on GitHub", "Copy", "Copied" |
| Demo bar | "Play", "Pause", "Next", "Restart"; the leave and enter buttons take `Demo.Leave` and `Demo.Enter` |
| Prompt | `Prompt.ConfirmTitle`, "Not now", "Done" |
| Rows | "Tell me when it's done", "Open the failed job"; offers take `ActionOffer.Title` |
| Timeline | Zoom choices "30m", "1h", "3h", "24h", "Fit" (for 30, 60, 180, 1440, 0); "Now"; legend heading "Whose jobs" |
| Jobs | "Search jobs", "Sort by", "Runner"; empty actions "Clear filters" (`Reset`), "Try again" (`Retry`); detail "Open change". Column headings, runner choices and facet titles come from `JobView` and the facet lists |
| Usage | Pickers "Owner", "Runner pool", "Period"; headings "Trend", "Typical waits", "Busy hours", "Mac time by repository", "Runner pools", "Advice"; waits columns "Repository", "Waits", "Typical", "Slow", "Longest"; pools "Limit", "Set", "Clear"; advice `Finding.FixTitle` on the copy button. Weekday labels come from `Report.Days`; period titles from `View.Periods` |
| Settings panes | "Repositories", "Limits", "Alerts", "Privacy", "Account" |
| Settings controls | Levels "Watch", "Quiet", "Off"; "Alert when the default branch fails"; "Check repositories now"; plan "Free", "Pro", "Other"; fields "Macs", "Hosted runners", "Count public repositories", "Save"; alerts "Failed changes", "Long waits", "Needs your approval", "Send a sample"; privacy "Hide names in notifications", "Check GitHub's status page", "Allow cancel and re-run", "Erase history…", "Erase", "Cancel"; account "Sign out" |
| Setup | "Use the GitHub CLI", "Paste a token", "Token", "Continue", "Try again", "Start watching", "Try the demo" |
| Diagnostics | "What QueueCanary can't see", "This session", "What the statuses mean", "Hide names", "Copy report" |

**Behaviour every shell implements:**

1. Draw the mount for `Route.Place`. A mount ID of 0 draws nothing (an empty area; the ID arrives in the same delivery as the route or the next). Keep mounted screens alive; do not rebuild them on each switch.
2. While `Status.Phase` is `SignedOut` or `Setup`, draw only Setup.
3. Draw `Prompt` as a modal whenever `Step != Hidden`; its confirm button calls `Confirm(Prompt.Key)`, every other way out calls `Dismiss()`. `Checking` and `Sending` show progress and disable confirm. `Accepted` and `Refused` show `Outcome` and one "Done" button that calls `Dismiss()`.
4. Call `Shown(true)` when the surface becomes visible and `Shown(false)` when it stops; call `Focused(true)` while the user can be assumed to be looking at it (window is key, app is active, tab is visible and focused) and `Focused(false)` otherwise. A stand-alone glance calls only its own `Shown`. Never call `IGlance.Shown` on a mounted glance.
5. Platform back (gesture, key, button) calls `Back()` and is enabled by `Status.CanGoBack`. A sheet or pushed view that the user dismisses natively also calls `Back()`.
6. Every Quit control calls `Quit()`; hide it unless `Status.CanQuit`.
7. Text sizes follow the system setting; every control has an accessibility label; lists are reachable by keyboard where the platform has one.
8. Nothing is drawn from a value older than the current state: no cached copies of contract values outside the platform's own observation of the stream.
9. Hide, do not disable, what the contract says is not there: `Scale.Shown`, `Advice.Shown`, `Alerts.Shown`, an empty `Pools`, an empty `Demo.Enter` or `Demo.Leave`, `Bell` `Hidden`, an empty `Url`.

**Smoke tests.** Each host accepts `--smoke` (or its equivalent), starts `CanaryApp` with `Demo = true`, in-memory settings and secrets, a temporary history folder, a recording notifier, and a fake clock that plays the 60-second replay in under 10 seconds. The native screens print `Screen <Contract> <n>` the first time each contract delivers a state; the host prints the lines below, calls `Quit` where it can, and exits 0. Common lines, exact: `PASS awaits resume on the UI thread`, `PASS eight contracts delivered`, `PASS route round trip` (native calls `Show` for each place, sees `Route` follow and each mount ID become non-zero, then `Back` until `CanGoBack` is false), `PASS bird states` (the five moods the demo reaches, NeedsYou after the test focuses the glance, seen by the surface or the shell; Quiet and the stale drawing are covered by the host's asset check), `PASS prompt confirm and dismiss`, `PASS notices delivered` (three, each carrying its link), `PASS history store` (a real store in the temporary folder: write a batch, reopen, read it), `PASS flush`, then `PASS QueueCanary <host>`. No smoke test signs in, reads a real account or opens the user's history.

### 4.1 macOS (SwiftUI screens in AppKit; exists)

- **Project:** `src/QueueCanary.macOS` (`net11.0-macos`), Swift package `Screens`. The status item and windows stay in C# (`AppDelegate.cs`, `BirdItem.cs`, `AppMenu.cs`). `Main` calls `Instance.Claim` first.
- **Surfaces:** status-item popover = stand-alone `IGlance` (320 pt wide, as today). Main window = `IShell`: `NavigationSplitView` with sidebar entries Changes, All jobs, Waits and usage; Settings (`⌘,`), Diagnostics (Help menu) and Setup (first run) are drawn in the same window's detail area. `Place.Glance` in the window draws the glance mount full width (reached from a notification). The prompt is a sheet on the window.
- **Bird:** menu bar, as today, plus NeedsYou and hollow-when-stale.
- **Navigation:** `AppMenu` items call `Shell().Show(...)` then `Present()`; `session.Navigate` strings are deleted. `⌘[` calls `Back()`. `⌘R` calls `Refresh()`. Quit in the app menu calls `Shell().Quit()`. `Focused` follows the window being key.
- **Notifications and background:** `UNUserNotificationCenter`; permission asked when alerts are first chosen (setup or settings), never at launch. Runs as a menu-bar app with no window.
- **While the stack is open:** the generated providers need all eight `…Screen(model:)` views from the moment the contracts exist, so `contract-interfaces` adds eight placeholder views (each draws its contract's name). Each Mac pull request replaces placeholders with real screens. Until a place has a real screen, `ShellScreen` shows the old dashboard (the `IMonitor` screen the window hosts today) in its detail area for that place, so Changes, Waits and usage and Settings stay reachable and unchanged until their own pull requests; `retire-monitor` removes the old screens.
- **Impossible:** nothing in scope.
- **Smoke:** this Mac, `CONFIGURATION=Release ./scripts/mac.sh smoke`; CI job `macos` (runner `xcode-27`). Each Mac pull request edits the required-lines list in `scripts/mac.sh` as section 5 states. After `retire-monitor` the list is the common lines plus `Screen Glance <n>`, `Screen Shell <n>`, `PASS popover limit 8`, `PASS table selection`, `PASS change filter` and `Retained closed Swift models: 0`. `PASS repeated native clock ticks` is printed only by `./scripts/mac.sh live-smoke`, which needs a signed-in account and cannot run in CI; what it proved is covered by `PASS host seam` (pulse ticks on a fake clock), and `mac-on-seam` records one manual `live-smoke` run in its description.

### 4.2 iOS (SwiftUI)

- **Project:** `src/QueueCanary.iOS` (`net11.0-ios`, minimum iOS 18), Swift package `src/QueueCanary.iOS/Screens`. Drawing code with no OAHU types (`TimelineCanvas`, `TrendCanvas`, `HoursGrid`, `SlotMeterView`, bird shapes) lives in the local Swift package `src/QueueCanary.Apple/Drawing`, created by `mac-changes` and used by both Apple front ends. Keychain code is `src/QueueCanary.Apple/Keychain.cs` (`live-setup-and-sign-in`), compiled into both host projects.
- **Surfaces:** `TabView` with Glance, Changes, All jobs, Waits and usage. Settings is a sheet from a gear button on every tab; Diagnostics is a row inside Settings. Setup is a full-screen cover. On iPad (regular width) the same shell uses `NavigationSplitView` with the Mac's sidebar plus Glance.
- **Bird:** a header on the Glance tab (shape, `Text`, `Label`) and a badge on the Glance tab item. No app icon badge.
- **Navigation:** tab selection ↔ `Route.Place` (`Show` on tap; selection follows `Route`). In Changes, a non-empty `Route.Change` pushes the detail on a `NavigationStack`; the system back and a swipe-dismissed sheet call `Back()`, which always has somewhere to go (1.3). Jobs detail and timeline open as pushed views. The prompt is a sheet with detents. Sorting in All jobs is a menu of `View.Columns`. `Focused` follows `scenePhase == .active`.
- **Notifications and background:** local notifications through `UNUserNotificationCenter`, posted only while the app is in the foreground and shown there through `willPresent` (3.5). Nothing is checked once iOS suspends the app. `didEnterBackground` calls `Suspend`; returning calls `Resume`, which produces the away summary. No background refresh task, no push.
- **Impossible:** a tray or always-visible bird; an icon badge that stays true; GitHub CLI sign-in; alerts while the app is in the background, suspended or closed; a Lock Screen or Home Screen presence (widgets are out of scope).
- **Smoke:** this Mac, in a simulator created for the purpose (`QueueCanary-Smoke`, the newest installed iPhone type, created by the script if absent and never the user's own device): `./scripts/ios.sh smoke` builds, installs, launches with `--smoke` and reads PASS lines from the app's standard output through `simctl launch --console`. CI workflow `ios.yml` on the `xcode-27` runner.

### 4.3 Android (Jetpack Compose)

- **Project:** `src/QueueCanary.Android` (`net11.0-android`, minimum API 29, target 36) with the Compose module `src/QueueCanary.Android/screens` (Kotlin, Material 3), laid out as OAHU's Android sample at the pinned commit.
- **Surfaces:** `Scaffold` with a `NavigationBar` of Glance, Changes, All jobs, Waits and usage; on width ≥ 840 dp a `NavigationRail` and list-detail panes. Settings from a top-bar action; Diagnostics inside Settings; Setup as the start destination when the phase requires it. The prompt is a `ModalBottomSheet`. Sorting in All jobs is a menu of `View.Columns`.
- **Bird:** header on Glance and a badge on the Glance destination. The launcher dot comes from notifications; there is no numeric badge to set.
- **Navigation:** as iOS. `BackHandler(enabled = status.canGoBack)` (predictive back) calls `Back()`; when it is disabled the system default closes the activity. `Focused` follows the activity being resumed.
- **Notifications and background:** `NotificationManager` with the channels of 3.5, grouped by `Notice.Thread`; tapping starts the activity with the notice's link, which calls `OpenNotice`. `POST_NOTIFICATIONS` is requested when alerts are first chosen. Process lifecycle `ON_STOP` calls `Suspend`, `ON_START` calls `Resume`. No foreground service, no WorkManager job.
- **Impossible:** as iOS; also no icon badge count.
- **Smoke:** this Mac, in an emulator created for the purpose (`QueueCanary_Smoke`, API 36, created by the script if absent): `./scripts/android.sh smoke` installs, starts the activity with `--ez smoke true` and reads PASS lines with `adb logcat -s QueueCanary`. CI workflow `android.yml` on `ubuntu-latest` with KVM and the same script.

### 4.4 GNOME (Vala, GTK 4, libadwaita)

- **Project:** `src/QueueCanary.Gnome` (C# host, `net11.0`, `linux-x64` and `linux-arm64`) with `src/QueueCanary.Gnome/screens` (Vala, Meson, libadwaita ≥ 1.6). Application ID `dev.queuecanary.QueueCanary`, with a `.desktop` file so notifications carry the name and icon.
- **Start:** `Main` calls `Instance.Claim` before anything else; a second launch signals the first and exits (3.2 rule 9). OAHU's GTK host runs a GLib loop with no `Gtk.Application`, so `hold()` and `GtkApplication` uniqueness are not available and not used. Inside `OahuScreens.Run(start)` the host builds `CanaryApp` with `Exit = OahuScreens.Exit`. The Vala side creates and registers one plain `GLib.Application` with the application ID, only to send notifications and receive their actions.
- **Surfaces:** one `Adw.ApplicationWindow` = `IShell`: `Adw.NavigationSplitView` with a sidebar of Glance, Changes, All jobs, Waits and usage; Settings and Diagnostics in the primary menu (`Adw.PreferencesPage` content drawn in the window); Setup replaces the content in first run. Under 600 sp width the split view collapses to one pane (`Adw.Breakpoint`). The prompt is an `Adw.AlertDialog`. No separate glance window.
- **Bird:** the window's header bar (icon and `Text`), the window title ("Waiting 8m – QueueCanary"), and the symbolic icon of each notification. Stock GNOME Shell has no tray; none is attempted.
- **Navigation:** sidebar row ↔ `Route.Place`; `Adw.NavigationView` inside Changes pushes the detail; Alt+Left and the back button call `Back()`. Primary menu: Check now (`Ctrl+R`), Settings (`Ctrl+,`), Diagnostics, Quit (`Ctrl+Q`, calls `Quit()`). `Focused` follows `is-active`. Lists drawn in groups use `Header` with `Gtk.ListBox.set_header_func`.
- **Notifications and background:** `GLib.Application.send_notification(notice.key, …)` from `IShell.Notices`; the same ID replaces; the default action `app.open-notice` carries the link and calls `OpenNotice`. Closing the window hides it (`close-request` returns true), so the loop, checking and alerts continue. Launching the app again or clicking a notification raises `IShell.Forward`, and the window presents itself. Sleep needs no code (3.2 rule 3).
- **Impossible:** a tray bird on stock GNOME; a dock badge; knowing whether the user has muted the app's notifications.
- **Smoke:** Docker on this Mac (`qc-try-gnome:local`, built from `scripts/docker/gnome.Dockerfile`), under `xvfb-run` with a session bus: `./scripts/gnome.sh smoke`. The notification line is checked against a stub `org.freedesktop.Notifications` service started by the script. It also prints `PASS second launch comes forward` (a second process signals, exits 0, and `Forward` is seen) and `PASS quit saves` (`Quit` flushes and the process ends). Real GNOME Shell behaviour (hide on close, notification click) is checked by hand once, on the GNOME machine in UTM, and recorded in the pull request. CI workflow `gnome.yml` on `ubuntu-latest` with the same image.

### 4.5 KDE (QML, Kirigami)

- **Project:** `src/QueueCanary.Kde` (C# host, `net11.0`) with `src/QueueCanary.Kde/screens` (QML and a small C++ plugin, CMake, Qt ≥ 6.8, KDE Frameworks ≥ 6.8: Kirigami, KStatusNotifierItem, KNotifications). Ships `queuecanary.notifyrc` with the six events of 3.5 and a `.desktop` file.
- **Start:** `Main` calls `Instance.Claim` first, as GNOME. The plugin calls `QGuiApplication::setQuitOnLastWindowClosed(false)` before any window exists. At `Start` the shell window is created hidden: the tray item and notifications hang on its model, so it must exist before it is ever shown. `Exit = OahuScreens.Exit`.
- **Surfaces:** `Kirigami.ApplicationWindow` = `IShell` with a global drawer of Changes, All jobs, Waits and usage, Settings, Diagnostics (and Glance when no tray is registered); `Kirigami.PromptDialog` for the prompt. A second, small window = stand-alone `IGlance`, opened with `OahuScreens.Open<IGlance>` and shown by the tray. On Wayland a client cannot place a window next to the tray, so the glance window is an ordinary 360 × 520 utility window and no anchoring is attempted on any session.
- **Bird:** `KStatusNotifierItem` owned by the C++ plugin: icon per mood (`NeedsAttention` status for NeedsYou and Failed), tooltip `Bird.Label`, title with `Bird.Text`. Left click toggles the glance window; middle click or "Open QueueCanary" shows the main window; the menu has Check now, Settings, Quit (calls `quit()` on the shell model).
- **Navigation:** drawer ↔ `Route.Place`; `pageStack` push for a change's detail; `Back()` on the back shortcut and the page stack's back button. `Focused` follows `Window.active`.
- **Notifications and background:** `KNotification` with the event of 3.5 from `IShell.Notices`; the default action calls `openNotice(link)`. Closing either window hides it; the process lives until Quit. Sleep needs no code.
- **Contract notes:** records arrive in QML as JavaScript maps, enums as strings and 64-bit values as decimal strings. So: (a) mount IDs are passed to the mount item as received, never converted to a number, and compared with `"0"`; (b) **every argument that is a record or an enum is built in one file, `screens/Calls.js`**, one function per contract method that takes one (the thirteen of 0.5); no other QML file writes a record literal or an enum string; (c) a Qt Test, `tst_calls.qml`, calls every method of every contract once against the demo and prints `PASS every command callable`: a missing key or a misspelt enum member is a fault at run time, and this is the only place it can be caught before a user's click; (d) keyed lists are bound through the host's list model, whose only roles are `key` and `item`, which is why grouped lists carry `Header` and the delegates draw it themselves.
- **Impossible:** nothing in scope on Plasma. On a desktop with no StatusNotifierItem host the tray is absent; the plugin reports it and the drawer shows Glance.
- **Smoke:** Docker on this Mac (`qc-try-kde:local`, `scripts/docker/kde.Dockerfile`), `QT_QPA_PLATFORM=offscreen` with a session bus: `./scripts/kde.sh smoke`. The tray and notifications are exercised against stub D-Bus services (`org.kde.StatusNotifierWatcher`, `org.freedesktop.Notifications`) and print `PASS tray follows the bird`, `PASS every command callable`, `PASS second launch comes forward` and `PASS quit saves`. A real Plasma session is checked by hand once, on the KDE machine in UTM. CI workflow `kde.yml` on `ubuntu-latest`.

### 4.6 WinUI (C# and XAML, in-process)

- **Project:** `src/QueueCanary.WinUI` (`net11.0-windows10.0.26100.0`, Windows App SDK, unpackaged, self-contained; Windows 11 24H2 or later). Screens are XAML pages in the same project using the view models directly through OAHU's WinUI host (`OahuScreens.Resolve<T>(id)`, `OahuObservations.Attach`). `Main` calls `Instance.Claim` first. Pages import `QueueCanary.App` as `Canary` so that no contract type meets a XAML type of the same name.
- **Surfaces:** main window = `IShell`: `NavigationView` (left) with Changes, All jobs, Waits and usage, and Settings as its footer item; Diagnostics inside Settings; Setup replaces the frame in first run. `ContentDialog` for the prompt. A borderless flyout window anchored to the tray = stand-alone `IGlance`.
- **Bird:** notification-area icon through `Shell_NotifyIconW` (P/Invoke, no third-party package): six `.ico` files, each with a hollow variant, tooltip `Bird.Label`. Left click toggles the flyout; double click or "Open QueueCanary" shows the window; context menu has Check now, Settings, Quit (calls `Quit()`).
- **Navigation:** `NavigationView.SelectedItem` ↔ `Route.Place`; `IsBackEnabled` is bound to `Status.CanGoBack`; the back button, Alt+Left and the mouse back button call `Back()`. `Focused` follows window activation.
- **Notifications and background:** `AppNotificationManager` (registered at start; unpackaged apps need `Register()` and a stable AppUserModelID `QueueCanary`); `Notice.Thread` as the group, `Key` as the tag, `Link` as the argument; activation calls `OpenNotice`. Closing the window hides it; `Exit` is `Application.Current.Exit`. Sleep needs no code. No start-with-Windows switch in this version.
- **Impossible:** building or running on this Mac. Nothing in scope is impossible on Windows.
- **Smoke:** CI workflow `winui.yml` on `windows-2025`, and the Windows machine in UTM: `./scripts/winui.ps1 smoke` builds and runs `QueueCanary.WinUI.exe --smoke`, which prints the common lines plus `PASS tray follows the bird`, `PASS second launch comes forward` and `PASS quit saves`. The view models, seam and everything but XAML are covered on this Mac by the replay tests. Two screenshots taken by the CI job (main window, flyout) are uploaded as artifacts; the pull request says plainly which screens a person has looked at in UTM and which nobody has.

### 4.7 Terminal (Terminal.Gui, in-process)

- **Project:** `src/QueueCanary.Terminal` (`net11.0`, Terminal.Gui 2.x at the version OAHU's terminal host pins), a console program `queuecanary`. Runs on macOS, Linux and Windows. `Main` calls `Instance.Claim` on its own folder (3.3). Views import `QueueCanary.App` as `Canary`.
- **Surfaces:** one full-screen layout = `IShell`: line 1 is the bird, `Text`, owner and freshness; line 2 the advisory when present; a left column of places (24 columns; hidden under 90 columns, where places become a top tab line); the main pane; a bottom key line. Glance is the first screen. The prompt is a `Dialog`. Under 80 × 24 the app still works with one pane.
- **Drawing:** meters as `[■■■■□] 4 of 5 Macs` (the text is `Meter.Text`). The timeline and the trend chart call `Fit(columns of the pane)` on layout and on resize and draw exactly the ticks and points they are given. Timeline lanes are rows of one character per column by `BarKind`: Queued `░` [`.`], Held `≡` [`=`], Running `█` [`#`], Passed `▓` [`+`], Failed `╳` [`x`], Cancelled `─` [`-`], Projected `┄` [`~`], Unknown `▒` [`?`]; in slot lanes the first cell of each bar is its `Mark`, so ownership reads without colour; lane titles use `Lane.Short` under 60 columns; `│` marks now; the focused bar's `Text` is shown on the line under the chart. Trend chart with eighth-block characters and the focused sample's `Text` under it; busy-hours grid with ` ░▒▓█` and the focused cell's `Text`. With `--ascii` or when the output encoding is not UTF-8, the bracketed fallbacks here and in the glyph table are used. Tone maps to the 16-colour palette and honours `NO_COLOR`, under which nothing is lost because every bar has its character and mark.
- **Bird:** header line, and the terminal title (`ESC ] 0 ; ● Waiting 8m – QueueCanary BEL`), restored on exit.
- **Navigation:** `1`–`6` or `g c j u s d` go to a place; arrows and `Tab` move; `Enter` selects; `Esc` or `Backspace` calls `Back()`; `/` focuses search; `S` opens the sort menu; `r` refresh; `o` open on GitHub; `b` bell; `x` the first offer; `y` copy (OSC 52, with the text also shown in a dialog); space, `n`, `0` demo play, next, restart; `q` calls `Quit()`. Mouse works where the terminal reports it. `Focused`: the program turns on focus reporting (`CSI ? 1004 h`) and follows it; a terminal that never reports focus counts as focused for 60 seconds after each key press.
- **Flags:** `--demo`, `--ascii`, `--smoke`. There is no one-shot mode: a single reading cannot apply the settle and two-check rules, so its answer would disagree with the app's.
- **Notifications and background:** bell and OSC 9 while the program runs. It checks as long as it is open; under `tmux` it is as good as a tray. A suspended program (`Ctrl+Z`) or a sleeping machine is caught by the clock rule (3.2 rule 3); a closed terminal or SSH session by `SIGHUP` (rule 8).
- **Impossible:** clickable notifications; keeping a pasted token (session only; `gh` or `GH_TOKEN` are the persistent ways); a pointer hover read-out (focus shows it instead).
- **Smoke:** this Mac and Docker: `./scripts/terminal.sh smoke` runs the program with Terminal.Gui's headless driver at 120 × 40, 80 × 24 and 54 × 20, drives the keys above, and compares all eight screens at seconds 0, 15, 30 and 57 with text snapshots in `tests/terminal/snapshots/`, once more with `NO_COLOR` and `--ascii`. The snapshots show the demo, which the golden dump freezes (1.12), so live-wiring pull requests cannot change them. CI workflow `terminal.yml` on `ubuntu-latest`.

### 4.8 Web (.NET on WebAssembly, React, TypeScript)

- **Project:** `src/QueueCanary.Web` (`net11.0`, `browser-wasm`, no AOT, invariant globalisation off only if the time-zone check below fails) and `src/QueueCanary.Web/app` (Vite, React 19, TypeScript, no UI library, CSS with `prefers-color-scheme`). OAHU's web host supplies the TypeScript contract types and React hooks. A `long` arrives as `bigint` (never `number`: mount IDs pass 2^53), which is why the contracts carry `int` seconds and only the mount IDs are `long`; an ID is compared with `0n` and handed to `<OahuMount id>` as received.
- **Start:** the page takes `navigator.locks.request("queuecanary", …)`, then awaits the IndexedDB records (3.3), then builds `CanaryApp`. A second tab shows "QueueCanary is open in another tab." until the lock frees.
- **Surfaces:** one page = `IShell`: a top bar with the bird, `Text`, freshness, Check now; a nav row of Glance, Changes, All jobs, Waits and usage, Settings, Diagnostics; the main area; a `<dialog>` for the prompt. Under 700 px the nav becomes a bottom bar of the first four and a menu. Glance is the first screen. Timeline and charts are SVG and call `Fit` from a `ResizeObserver`.
- **Bird:** favicon (six SVG data URLs, hollow variants), `document.title` ("(1) Needs you · QueueCanary"), and the top bar. They stay true while the tab is hidden, because a hidden tab keeps checking.
- **Navigation:** the URL hash is `#/` plus the route's link (1.1), produced and parsed in C# (`Routes`), so the page holds no route grammar: when `Route` changes and the hash differs, React pushes a history entry; on `popstate`, React calls `openNotice(hash)` (its `Forward` only focuses the tab that already has focus). The browser owns history, so the page never calls `Back()` for the browser's back button; an in-page "Back" link does. `Focused` is `document.visibilityState === "visible" && document.hasFocus()`.
- **Notifications and background:** the Notifications API, asked for when alerts are first chosen (inside that click). Works only while the tab is open. A hidden tab is throttled by the browser but not suspended by the app: it checks on the 120-second hidden schedule and posts notifications, which is when they matter. `freeze` and `pagehide` call `Suspend`; `resume` and `pageshow` call `Resume`; any longer gap is caught by the clock rule and produces the away summary. `Traits.Background` is false and the `closed` blindspot says so.
- **Storage and sign-in:** 3.3 and 3.4. Pasted token only. The page is static files; there is no server, and the only hosts contacted are `api.github.com` and, if allowed, `www.githubstatus.com`. A Content-Security-Policy meta tag, exact: `default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; connect-src 'self' https://api.github.com https://www.githubstatus.com; img-src 'self' data:; style-src 'self'`. (`'self'` lets the page fetch its own runtime files; `'wasm-unsafe-eval'` lets the .NET runtime compile; no inline script is allowed.)
- **Impossible:** any checking with the tab closed; a tray; GitHub CLI sign-in; safe long-term token storage (any script on the page's origin can read it, which is why it is session-only and why the page loads no third-party script); history that survives the browser clearing site data (Safari does after seven days without a visit).
- **Smoke:** this Mac and CI: `./scripts/web.sh smoke` publishes, serves `dist/` on `127.0.0.1`, and runs Playwright (headless Chromium) against `/?smoke=1`, which starts the demo and writes the PASS lines to the console. It also checks `PASS hash route round trip`, `PASS local time` (a fixed instant formats to the expected local clock text for `America/Chicago` and `Asia/Kolkata`), `PASS snapshot survives reload` (against real IndexedDB: the test lets the store save, **reloads the page**, and sees the saved week and its notice marks loaded before the first reading; it also starts once with an artificial delay on the IndexedDB read to prove nothing is loaded or saved before it completes), `PASS second tab waits` and `PASS hidden tab keeps checking` (the page is hidden for a simulated three minutes, the favicon follows the bird and one notice is posted). CI workflow `web.yml` on `ubuntu-latest`.

---

## 5. Pull request stack

The stack starts on top of `claude/github-over-http`. Every branch is `claude/<name>`. **Every pull request has exactly one base**, the branch named in its row, so its diff never contains a sibling's work. Pull requests 0 to 37 are one line, the trunk, each based on the one before. After the trunk there are eight lines side by side, each based on 37: seven front ends of two pull requests each, and the live-wiring line of eight.

Each pull request: builds; passes the replay; passes the Mac smoke test when it touches App, Core, GitHub, `build/`, `scripts/` or the Mac host; adds its PASS lines; and carries a written self-review that is labelled as one. Nothing is merged by an agent. A pull request that would pass about 600 hand-written lines (generated code, snapshots, icons and lock files do not count) is split before review, with suffixes `-a` and `-b`.

**Files several pull requests would touch.** These rules are what lets work be written at the same time:

- `tests/QueueCanary.ReplayTests/Program.cs`: fixtures are found by the `[ReplayFixture]` attribute (PR 0), so adding a fixture adds a file and edits nothing shared. The existing inline checks are edited only by the pull requests that list `Program.cs`.
- CI: one workflow file per host (`.github/workflows/<host>.yml`), each triggered as `ci.yml` is after PR 0. No front-end pull request edits `ci.yml`.
- `Mapping`: one partial file per contract.
- `App/SavedChanges.cs`, `App/Attention.cs`, `App/Memory.cs`, `App/LiveMonitor.cs`, `App/OwnerMonitor.cs`, `GitHub/ActionsFeed.cs`: edited only on the trunk and on the live-wiring line, both of which are serial.
- A front-end pull request touches only its own project folder, its script, its workflow file and one appended line in `QueueCanary.slnx`.

### 5.0 What OAHU must provide (OAHU repository, not part of this stack)

| OAHU branch | State today | Needed by |
|---|---|---|
| `main` (iOS and Android hosts), `macos`, `gnome`, `kde`, `windows` | Exist | PR 2 runs each branch's analyzer and emitter from its own checkout |
| `all-hosts` | New: merge of the five, with one contract model and the Swift, Kotlin, Vala and Qt emitters. The terminal and web hosts are merged into it when they exist | PR 37; re-pinned by PR 48 and PR 50 |
| `terminal` | New: host `AdamE.Oahu.TerminalGui` for Terminal.Gui, in-process like WinUI: `OahuScreens.Initialize`, `Mount<[OahuContractLookup] TContract>`, `Resolve<T>(long)`, observation helpers that marshal to Terminal.Gui's main loop, a `SynchronizationContext` installed inside its run callback, a headless test driver | PR 48 |
| `web` | New: host `AdamE.Oahu.Web` for `browser-wasm`; a TypeScript emitter that writes `long` as `bigint` (never `number`), enums as string-literal unions and records as typed objects; npm packages `@oahu/runtime` and `@oahu/react` (`useOahuState`, `useOahuKeyedList`, `useOahuEvents`, `<OahuMount id>` taking a `bigint`); command calls from JavaScript | PR 50 |

Acceptance for `all-hosts`, checked by PR 37: the four emitters accept the eight contracts of section 1 unchanged from the one checkout, and the Mac build scripts' changed interfaces (`oahu-swift-build.sh` argument, `build-xcframeworks.sh macos`, `select-xcode.sh` arguments, the `src/hosts/apple` rename, `-warnings-as-errors`) are absorbed by `build/OahuMac.targets` and `scripts/mac.sh`. What a host does at run time (a parent draws a child mount; a held event reaches a late first observer) is proved by that host's own smoke test (`PASS eight contracts delivered`, `PASS notices delivered`), not by the pin. If an emitter refuses a contract name, the name is changed in QueueCanary (section 1 and this file are amended in the same pull request), not worked around per host.

### 5.1 Trunk, part one: CI, contract, rules (PR 0–15)

| # | Branch | Purpose | Files | Tests | Base |
|---|---|---|---|---|---|
| 0 | `claude/ci-for-stacks` | Make checks run on stacked pull requests and make fixtures self-registering. | `.github/workflows/ci.yml` (`pull_request: branches: [main, 'claude/**']`), `CONTRIBUTING.md` (a stacked pull request targets the branch below it; "against `main`" applies to the bottom one), `docs/design.md` (its build order is marked superseded by `docs/end-state.md`), `docs/end-state.md` (this file), `tests/…/ReplayFixture.cs`, `tests/…/Program.cs` | `PASS fixture discovery` (a marked sample fixture ran); CI runs on a pull request whose base is a `claude/` branch | `claude/github-over-http` |
| 1 | `claude/contract-values` | Add the shared enums and small records, and the new bird and glance members, with no behaviour change. | `Core/Looks.cs`, `Core/Glance.cs` (`Mood.NeedsYou`, `Bird.Count/Stale`, `GlanceSection.NeedsYou`), `App/Contracts/Values.cs`, `macOS/BirdItem.cs` (draw the two new states), `macOS/HostSmoke.cs` | Replay unchanged; Mac `PASS bird states` gains NeedsYou and stale | 0 |
| 2 | `claude/contract-interfaces` | Declare the eight contracts exactly as in section 1, and have every existing emitter judge them now. | `App/Contracts/Shell.cs` … `Diagnostics.cs`, `App/QueueCanary.App.csproj` (global usings), `macOS/Screens/Sources/Screens/Placeholders.swift` (eight placeholder screens, 4.1), `build/Contracts.Check.csproj` (compiles `Contracts/*.cs` against Core only), `build/oahu-pins.txt`, `scripts/emit-all.sh`, `.github/workflows/emitters.yml`, `tests/…/ContractShape.cs` | `PASS contract shape`: reflection over the eight interfaces fails on any rule of 0.5 (types, nullability, `Id`, banned names, method shapes, the two lists of record- and enum-taking methods, `Header` on every grouped keyed row, duplicate names ignoring case and underscores) and on a count other than 8 contracts, 42 streams, 60 methods. `./scripts/emit-all.sh` checks out OAHU `macos`, `main`, `gnome`, `kde` and `windows` side by side at the commits in `build/oahu-pins.txt`, builds the contracts against each one's analyzer, runs Swift (from `macos`), Kotlin (`main`), Vala (`gnome`) and Qt (`kde`), and prints `PASS emitters accept the contracts`. Mac smoke: the generated Swift for all eight compiles beside today's screens | 1 |
| 3 | `claude/words` | Move all wording and status looks into Core. | `Core/Words.cs`, `Core/Looks.cs`, `Core/Glance.cs` (forward `Duration`) | `PASS words`; glance fixtures unchanged | 2 |
| 4 | `claude/job-table` | Filter, search, sort and describe the job table in Core. | `Core/JobTable.cs` | `PASS job table` and the four moved selection lines | 3 |
| 5 | `claude/limits-and-charts` | Validate limit drafts and shape every chart in Core. | `Core/LimitsRules.cs`, `Core/Charts.cs` | `PASS limits form`, `PASS charts` | 4 |
| 6 | `claude/budget-and-blindspots` | Compute the request budget, the blindspot list and the diagnostic report. | `Core/RequestBudget.cs`, `Core/Blindspots.cs`, `Core/DiagnosticRules.cs` | `PASS request budget`, `PASS blindspots and diagnostics` | 5 |
| 7 | `claude/gh-lookup` | Find the GitHub CLI on `PATH` and on Windows. | `GitHub/CliLookup.cs`, `GitHub/GitHubCli.cs` | `PASS cli lookup` (fake file system; Unix and Windows forms) | 6 |
| 8 | `claude/pools` | Group runners into pools by label with set limits and seen sizes. | `Core/Pools.cs` | `PASS pools` | 7 |
| 9 | `claude/causes` | Replace the glance's wait explanation with typed causes. | `Core/Causes.cs`, `Core/Glance.cs`, `tests/…/GlanceFixtures.cs` (the one free-up case), `docs/design.md` and `docs/end-state.md` (drop the free-up sentence where either still shows it) | `PASS causes`; all glance fixtures unchanged except the free-up case, which expects no hint | 8 |
| 10 | `claude/glance-needs-you` | Give the glance its Needs you section, the bird's new order, count and stale flag. | `Core/Glance.cs`, `tests/…/GlanceFixtures.cs` | New cases in the glance fixtures' PASS line; the demo and every existing case unchanged | 9 |
| 11 | `claude/alerts-rules` | Decide which notices to send: per change, grouped, never twice. | `Core/Alerts.cs`, `App/SavedChanges.cs` and `App/UsageStore.cs` (`notice_marks`) | `PASS alerts` | 10 |
| 12 | `claude/failure-memory` | Judge a failure as repeating, flaky or first from stored outcomes. | `Core/FailureMemory.cs`, `Core/Activity.cs` (`Job.Step`), `App/SavedChanges.cs` and `App/UsageStore.cs` (`job_outcomes`) | `PASS failure memory`, with the store round trip and retention | 11 |
| 13 | `claude/timeline-rules` | Lay a change's jobs and the pool's slots on one clock. | `Core/TimelineRules.cs` | `PASS timeline` | 12 |
| 14 | `claude/advice` | Find up to three workflow changes worth making, each with text to copy. | `Core/Advisor.cs` | `PASS advice` | 13 |
| 15 | `claude/action-rules` | State what cancel and re-run would do and whether it is still true. | `Core/ActionRules.cs` | `PASS action rules` | 14 |

Written at the same time: 3 to 7 (five files, five authors); then 8 to 15, where 9, 13 and 14 read `Pool` from 8, and 10 and 11 read `Cause` from 9. They are still stacked in the order shown.

### 5.2 Trunk, part two: demo, view models, seam, Mac (PR 16–37)

View-model and Mac pull requests alternate, so each screen is drawn soon after its view model exists and the contract is tried on a real front end before it is frozen at PR 34. Every pull request from 22 to 35 lists `scripts/mac.sh` because it changes the list of lines the smoke test requires.

| # | Branch | Purpose | Files | Tests | Base |
|---|---|---|---|---|---|
| 16 | `claude/demo-cast` | Add the new demo actors, the frozen offline rows, the incident, past outcomes and the advisor's week. | `App/Replay.cs`, `tests/…/Program.cs` (the OAHU change is found by key, not `Single` by repository; counts), `macOS/HostSmoke.cs` (the stress count; bird expectations after second 57 once failures are seen) | Existing capacity checks unchanged at every second; `PASS demo cast`: each actor's status, section and cause per chapter from the real rules, the bird per chapter including NeedsYou after the glance is seen; Mac smoke | 15 |
| 17 | `claude/screen-shell` | Serve `IShell`: route, status, advisory, demo controls, lazy mounts. | `App/Screens/ShellViewModel.cs`, `Routes.cs`, `Mapping.Shell.cs`, `App/Monitor.cs`, `App/OwnerMonitor.cs` (sources, `Compose`) | `PASS shell`: route rules, home, back stack and the parent rule, `CanGoBack`, every link form and garbage, demo enter and leave, advisory per chapter, mounts 0 until visited, the seen rule (a shown window on Changes marks nothing; a focused glance does). Moves the checks that read `Destination`, `Connection` and the demo fields of `Sample` | 16 |
| 18 | `claude/screen-glance` | Serve `IGlance`, stand-alone and mounted. | `App/Screens/GlanceViewModel.cs`, `Mapping.Glance.cs`, `App/Attention.cs` | `PASS glance`: rows, headers, meters, foot, ring and silence, offers, `Shown` stand-alone and ignored when mounted, live mapping from a recorded feed. Moves the checks that read `Attention` and `Summary` | 17 |
| 19 | `claude/prompt-and-notices` | Add the confirmation gate and deliver the demo's notices. | `App/Actions.cs` (gate), `App/Screens/ShellViewModel.cs`, `GitHub/GitHubWrite.cs` (interface only), `App/Attention.cs`, `App/Memory.cs` (`Announce`, marks) | `PASS action gate` (2.3.7); `PASS demo notices`: three notices at 15, 30 and 57 with their keys and links, none twice in a loop or after a reload, samples of every kind | 18 |
| 20 | `claude/host-seam` | Add `CanaryApp`, the host interfaces, the shared pulse and the one-instance claim. | `App/Hosting/Seam.cs`, `CanaryApp.cs`, `Instance.cs`, `MemorySettings.cs`, `MemorySecrets.cs`, `NoSurface.cs` | `PASS host seam`, `PASS one instance` (3.2 rule 10) | 19 |
| 21 | `claude/host-helpers` | Add the file, secret, link and folder helpers the Linux, Windows and terminal hosts share. | `App/Hosting/FileSettings.cs`, `SecretTool.cs`, `EnvironmentSecrets.cs`, `ProcessLinks.cs`, `Folders.cs` | `PASS host helpers` (3.2) | 20 |
| 22 | `claude/mac-on-seam` | Run the Mac host on `CanaryApp` and move the SQLite provider choice out of the app library. | `macOS/AppDelegate.cs`, `macOS/MacHost.cs`, `App/UsageStore.cs`, `App/QueueCanary.App.csproj`, `macOS/QueueCanary.macOS.csproj`, `tests/…csproj`, `scripts/mac.sh` | Mac smoke: every existing line, plus `PASS awaits resume on the UI thread` and `PASS history store`. One manual `./scripts/mac.sh live-smoke` recorded in the description | 21 |
| 23 | `claude/mac-glance` | Draw the popover from `IGlance`. | `macOS/Screens/…/GlanceScreen.swift`, `GlanceParts.swift`, `macOS/AppDelegate.cs`, `HostSmoke.cs`, `scripts/mac.sh` | Mac smoke: the `Swift popover <n>` lines are replaced by `Screen Glance <n>`; `PASS popover limit 8` kept | 22 |
| 24 | `claude/screens-changes-jobs` | Serve `IChanges` and `IJobs`. | `App/Screens/ChangesViewModel.cs`, `JobsViewModel.cs`, `Mapping.Changes.cs`, `Mapping.Jobs.cs` | `PASS changes and jobs`: groups and headers, detail follows the route, failure card and timeline from the rules, lanes unchanged across a minute with nothing starting, `Fit`, facets, `Pick`, sort and search over demo and stress data. Moves the checks that read the `Jobs` and `Changes` rows | 23 |
| 25 | `claude/mac-window` | Draw the window from `IShell` and `IJobs`, with the prompt and demo controls; other places keep the old dashboard (4.1). | `macOS/Screens/…/ShellScreen.swift`, `JobsScreen.swift`, `macOS/AppMenu.cs`, `AppDelegate.cs`, `HostSmoke.cs`, `scripts/mac.sh` | Mac smoke: `Swift dashboard <n>` lines replaced by `Screen Shell <n>`; adds `PASS route round trip`, `PASS prompt confirm and dismiss`; `PASS table selection` kept; 50 open and close cycles still give `Retained closed Swift models: 0` | 24 |
| 26 | `claude/mac-changes` | Draw Changes, the failure card and the timeline; add the shared Apple drawing package. | `src/QueueCanary.Apple/Drawing/**`, `macOS/Screens/…/ChangesScreen.swift`, `Package.swift`, `HostSmoke.cs`, `scripts/mac.sh` | Mac smoke: adds `Screen Changes <n>` and `PASS timeline drawn` (the canvas reports its lanes, bars and now line); `PASS change filter` kept | 25 |
| 27 | `claude/screens-setup-diagnostics` | Serve `ISetup` (demo and the choosing step) and `IDiagnostics`. | `App/Screens/SetupViewModel.cs`, `DiagnosticsViewModel.cs`, `Mapping.Setup.cs`, `Mapping.Diagnostics.cs` | `PASS setup and diagnostics`. Moves the checks that read `Health` | 26 |
| 28 | `claude/profile-levels` | Store watch levels, alert and privacy choices, with migration from today's profile. | `App/MonitoringProfile.cs`, `App/ProfileStore.cs` | `PASS profile levels`: today's keys read as Watch and Off, round trip, Quiet, the branch switch, unknown keys kept; `ProfileFixtures` unchanged | 27 |
| 29 | `claude/live-setup-and-sign-in` | First run, token sign-in through `ISecretStore`, sign out, watch levels in live mode. | `App/Screens/SetupViewModel.cs`, `App/LiveMonitor.cs`, `App/OwnerMonitor.cs`, `App/Hosting/CanaryApp.cs`, `src/QueueCanary.Apple/Keychain.cs`, `macOS/MacHost.cs` | `PASS live setup`: CLI present and absent, bad token, token kept and not kept, four pre-picked, sign out clears the secret, the secret is read once, Quiet and Off behaviour; fake API only. Moves the checks that call `SetLive` | 28 |
| 30 | `claude/screens-usage-preferences` | Serve `IUsage` and `IPreferences`. | `App/Screens/UsageViewModel.cs`, `PreferencesViewModel.cs`, `Mapping.Usage.cs`, `Mapping.Preferences.cs` | `PASS usage and preferences`: choices, chart from demo and stored history, `Fit`, pools and `Correct`, advice from the demo week, levels and the locked last repository, limits draft flow, alert and privacy choices saved. Moves the checks that read `Projects`, `History`, `Report` and `Coverage` | 29 |
| 31 | `claude/mac-usage` | Draw Waits and usage. | `macOS/Screens/…/UsageScreen.swift`, `src/QueueCanary.Apple/Drawing/**`, `HostSmoke.cs`, `scripts/mac.sh` | Mac smoke: adds `Screen Usage <n>` and `PASS trend drawn` | 30 |
| 32 | `claude/mac-preferences` | Draw Settings, Setup and Diagnostics. | `macOS/Screens/…/PreferencesScreen.swift`, `SetupScreen.swift`, `DiagnosticsScreen.swift`, `macOS/AppMenu.cs`, `HostSmoke.cs`, `scripts/mac.sh` | Mac smoke: adds `Screen Preferences <n>`, `Screen Setup <n>`, `Screen Diagnostics <n>`, `PASS eight contracts delivered`, `PASS limits draft round trip` | 31 |
| 33 | `claude/mac-notices` | Post Mac notifications and open their links. | `macOS/Notifier.cs`, `macOS/AppDelegate.cs`, `HostSmoke.cs`, `scripts/mac.sh` | Mac smoke: adds `PASS notices delivered` and `PASS notice click routes` | 32 |
| 34 | `claude/demo-freeze` | Prove the demo covers every contract member and freeze its output. Section 1 is frozen from here. | `tests/…/DemoFixtures.cs`, `tests/…/golden/demo.txt` | `PASS demo covers every contract`, `PASS demo golden` (1.12) | 33 |
| 35 | `claude/retire-monitor` | Delete `IMonitor`, its rows, `MonitorViewModel`, `Navigate` and the old Swift screens. A deletion only: every test was moved by the pull request that replaced what it read. | `App/Monitor.cs`, `App/Attention.cs`, `App/HistoricalUsage.cs` (row sources), old Swift files (`Dashboard.swift`, `MonitorScreen.swift`, `Popover.swift`, `LiveControls.swift`, `OwnerSettings.swift`, `SessionDiagnostics.swift`, `UsageHistory.swift`, `Placeholders.swift`), `HostSmoke.cs`, `scripts/mac.sh` | Replay; Mac smoke with the final list of 4.1 (the four selection lines leave here, having run in the replay since PR 4); the description lists every old smoke line as kept, or moved and by which pull request | 34 |
| 36 | `claude/snapshot-store` | Add the managed history store the browser uses. | `App/Hosting/SnapshotStore.cs` | `PASS snapshot store` | 35 |
| 37 | `claude/oahu-all-hosts-pin` | Move the OAHU submodule to `all-hosts` and add the shared bird artwork. | `.gitmodules`, `external/oahu`, `build/OahuMac.targets`, `build/oahu-pins.txt` (one line now), `scripts/mac.sh`, `scripts/emit-all.sh`, `assets/bird/*.svg`, `CONTRIBUTING.md` | `PASS emitters accept the contracts` from the one checkout; Mac smoke on the new pin | 36 |

Written at the same time: the Swift of a Mac pull request and the C# of the view-model pull request that follows it (23 with 24, 26 with 27 and 28, 31 to 33 with nothing else waiting); 20 and 21; 36 at any time after 12.

### 5.3 Front ends (PR 38–51)

Seven lines, all based on 37, written and reviewed independently of each other and of 5.4. The first pull request of each is its host: project, build wiring, seam implementation, the real shell and glance screens, **placeholder screens for the other six** (the generated providers need all eight), the smoke test and the workflow file. The second replaces the six placeholders.

| # | Branch | Purpose | Files | Tests | Base |
|---|---|---|---|---|---|
| 38 | `claude/ios-host` | iOS app with the seam, shell and glance. | `src/QueueCanary.iOS/**`, `build/OahuiOS.targets`, `scripts/ios.sh`, `.github/workflows/ios.yml`, `QueueCanary.slnx` | `./scripts/ios.sh smoke`: the common lines of 4.0 | 37 |
| 39 | `claude/ios-screens` | The other six iOS screens. | `src/QueueCanary.iOS/Screens/**` | `PASS eight contracts delivered` with six more `Screen` lines; `PASS timeline drawn`, `PASS trend drawn` | 38 |
| 40 | `claude/android-host` | Android app with the seam, shell and glance. | `src/QueueCanary.Android/**`, `build/OahuAndroid.targets`, `scripts/android.sh`, `.github/workflows/android.yml`, `QueueCanary.slnx` | `./scripts/android.sh smoke`: the common lines; this is also the first time the generated Kotlin is compiled | 37 |
| 41 | `claude/android-screens` | The other six Android screens. | `src/QueueCanary.Android/screens/**` | As 39 | 40 |
| 42 | `claude/gnome-host` | GNOME app with the seam, shell, glance, notifications, hide-on-close and second-launch. | `src/QueueCanary.Gnome/**`, `build/OahuGtk.targets`, `scripts/gnome.sh`, `scripts/docker/gnome.Dockerfile`, `.github/workflows/gnome.yml`, `QueueCanary.slnx` | `./scripts/gnome.sh smoke`: the common lines, `PASS second launch comes forward`, `PASS quit saves` | 37 |
| 43 | `claude/gnome-screens` | The other six GNOME screens. | `src/QueueCanary.Gnome/screens/**` | As 39 | 42 |
| 44 | `claude/kde-host` | KDE app with the seam, shell, tray, glance window, notifications and `Calls.js`. | `src/QueueCanary.Kde/**`, `build/OahuQt.targets`, `scripts/kde.sh`, `scripts/docker/kde.Dockerfile`, `.github/workflows/kde.yml`, `QueueCanary.slnx` | `./scripts/kde.sh smoke`: the common lines, `PASS tray follows the bird`, `PASS every command callable` (all 60, from the first pull request), `PASS second launch comes forward`, `PASS quit saves` | 37 |
| 45 | `claude/kde-screens` | The other six KDE screens. | `src/QueueCanary.Kde/screens/**` | As 39 | 44 |
| 46 | `claude/winui-host` | Windows app with the seam, shell, tray, flyout and notifications. | `src/QueueCanary.WinUI/**`, `scripts/winui.ps1`, `.github/workflows/winui.yml`, `QueueCanary.slnx` | `./scripts/winui.ps1 smoke`: the common lines, `PASS tray follows the bird`, `PASS second launch comes forward`, `PASS quit saves`; two screenshots uploaded | 37 |
| 47 | `claude/winui-screens` | The other six WinUI pages. | `src/QueueCanary.WinUI/Pages/**` | As 39; six more screenshots uploaded | 46 |
| 48 | `claude/terminal-host` | Terminal program with the seam, shell and glance. Moves the OAHU pin to an `all-hosts` commit that holds the terminal host, and says so in its title. | `src/QueueCanary.Terminal/**`, `external/oahu`, `build/oahu-pins.txt`, `scripts/terminal.sh`, `tests/terminal/snapshots/**`, `.github/workflows/terminal.yml`, `QueueCanary.slnx` | `./scripts/terminal.sh smoke`: the common lines; snapshots of Shell and Glance at three sizes, and with `NO_COLOR` and `--ascii`; Mac smoke on the new pin | 37 |
| 49 | `claude/terminal-screens` | The other six terminal screens. | `src/QueueCanary.Terminal/Views/**`, `tests/terminal/snapshots/**` | Snapshots for all eight at 120 × 40, 80 × 24 and 54 × 20 | 48 |
| 50 | `claude/web-host` | Web app: WASM host, IndexedDB and session storage, React shell and glance. Moves the OAHU pin to an `all-hosts` commit that holds the web host and the TypeScript emitter, and says so in its title. | `src/QueueCanary.Web/**`, `external/oahu`, `build/oahu-pins.txt`, `scripts/emit-all.sh` (adds TypeScript), `scripts/web.sh`, `.github/workflows/web.yml`, `QueueCanary.slnx` | `./scripts/web.sh smoke`: the common lines, `PASS hash route round trip`, `PASS local time`, `PASS snapshot survives reload`, `PASS second tab waits`, `PASS hidden tab keeps checking`; Mac smoke on the new pin | 37 |
| 51 | `claude/web-screens` | The other six React screens. | `src/QueueCanary.Web/app/src/**` | As 39 | 50 |

PR 48 and PR 50 both move `external/oahu`. Each pin is a superset of PR 37's; whichever is merged second is rebased onto the other's pin first.

### 5.4 Live wiring of the later features (PR 52–59)

One line, based on 37, each pull request on the one before, because they share `Attention.cs`, `Memory.cs`, `LiveMonitor.cs` and `ActionsFeed.cs`. It runs beside the front ends and needs no front-end change: the screens already draw these values from the demo, and until a feature lands its part is hidden in live mode (0.8). Each pull request must leave `golden/demo.txt` unchanged, and each asserts the number of requests one check makes against a fake API, raising `RequestBudget.PerCheck` in the same pull request when it grows.

| # | Branch | Purpose | Files | Tests | Base |
|---|---|---|---|---|---|
| 52 | `claude/live-needs-you` | Read approval holds, wait timers and push permission, and drive NeedsYou, Timer, Person, Concurrency and Stuck from live data. | `GitHub/PendingApprovals.cs`, `GitHub/ActionsFeed.cs` (`permissions.push`), `App/Attention.cs` | `PASS live causes` from recorded feed shapes, including the viewer's own fork pull request upstream (Person, not You) | 37 |
| 53 | `claude/live-incident` | Read GitHub's status feed when allowed. | `GitHub/StatusFeed.cs`, `App/LiveMonitor.cs` | `PASS status feed`: operational, degraded, unreadable, switched off | 52 |
| 54 | `claude/live-failure-card` | Read failing steps, store outcomes, show the card. | `GitHub/ActionsFeed.cs` (`steps`), `App/Memory.cs` | `PASS live failure card` | 53 |
| 55 | `claude/live-alerts` | Send real notices: subjects from live data, marks saved, away summary, default-branch state. Turns `Alerts.Shown` on. | `App/Attention.cs`, `App/Memory.cs`, `GitHub/ActionsFeed.cs` (`default_branch`), `App/Screens/PreferencesViewModel.cs`, `SetupViewModel.cs` | `PASS live alerts`: restart never repeats, baseline silent, a clock gap gives one summary, nothing before the settle, a red default branch alerts once, hidden names | 54 |
| 56 | `claude/live-pools-and-timeline` | Build pools and the timeline from live readings. Turns `Scale.Shown` on and fills `Pools`. | `App/OwnerMonitor.cs`, `App/Screens/ChangesViewModel.cs`, `UsageViewModel.cs` | `PASS live timeline`: unknown time from incomplete readings; a seen size never makes a pool full | 55 |
| 57 | `claude/live-advice` | Run the advisor over the stored week, plus busy hours and Mac time by repository. Turns `Advice.Shown` on. | `App/HistoricalUsage.cs`, `App/Screens/UsageViewModel.cs` | `PASS live advice` | 56 |
| 58 | `claude/live-actions` | Send cancel and re-run after permission and a matching confirmation. | `GitHub/GitHubWrite.cs` (implementations), `GitHubCli.cs`, `GitHubHttp.cs`, `App/LiveMonitor.cs`, `App/Actions.cs` | `PASS write paths` (only the two paths can be built, through both writers with fake transports); `PASS action gate` unchanged. The first real cancel and re-run are done by the owner on a scratch repository and described here | 57 |
| 59 | `claude/docs-end-state` | Bring `docs/design.md`, `docs/plan.md`, `README.md` and `CONTRIBUTING.md` in line with what was built, including the per-platform "cannot" lists. | `docs/**`, `README.md`, `CONTRIBUTING.md` | Replay | 58 |

### 5.5 Order at a glance

```
github-over-http ─ 0 ─ 1 ─ 2 ─ 3 … 7 ─ 8 … 15 ─ 16 ─ 17 ─ 18 ─ 19 ─ 20 ─ 21 ─ 22 ─ 23 … 33 ─ 34 ─ 35 ─ 36 ─ 37
                  CI  contract  words…  rules    demo  shell glance gate  seam      Mac on seam,   freeze retire  pin
                                                                                    view models and
                                                                                    Mac screens in turn
37 ─┬─ 38 ─ 39   iOS
    ├─ 40 ─ 41   Android
    ├─ 42 ─ 43   GNOME
    ├─ 44 ─ 45   KDE
    ├─ 46 ─ 47   WinUI
    ├─ 48 ─ 49   terminal   (needs OAHU terminal host)
    ├─ 50 ─ 51   web        (needs OAHU web host and TypeScript emitter)
    └─ 52 ─ 53 ─ 54 ─ 55 ─ 56 ─ 57 ─ 58 ─ 59   live wiring, then docs
```

Good places for the owner to merge a batch, each leaving `main` working and the Mac app whole: after 7 (contract declared, nothing uses it), after 15 (all rules), after 22 (Mac on the seam, same screens), after 35 (Mac fully on the new contracts), after 37.

---

## 6. Open risks, what changed, what was checked, objections not taken

### 6.1 Open risks

Ordered by how much work they can waste. Each names the cheapest way to retire it, which should be done before the work that depends on it.

| # | Risk | Why it matters | Cheapest way to retire it |
|---|---|---|---|
| 1 | **Two OAHU hosts and one emitter do not exist (terminal; web with TypeScript), and `all-hosts` is an unmade merge of five diverged branches.** | PR 37 and the 14 front-end pull requests wait on the merge; PR 48 to 51 wait on the new hosts. | The contracts of this version already pass the real analyzer on three branches and the Swift, Kotlin, Vala and Qt emitters (6.3), and PR 2 keeps that true in CI from the start, so the pin no longer decides whether the contract is acceptable. Build the terminal and web hosts against a two-contract sample (parent plus one mount, one keyed list, one held event, one `long`) before any QueueCanary screen is written for them. |
| 2 | **Mounts that outlive the shell's screen.** `CanaryApp` owns seven long-lived mounts made on first visit; OAHU's samples let a parent's scope own its children, and the Mac smoke test counts retained models. | If a host tears a mount down with a hidden view, or counts an app-owned mount as a leak, the shell design fails everywhere. | PR 17's fixture mounts through OAHU's test loop; PR 25 is the real test: 50 open and close cycles of the Mac window with two visited places must print `Retained closed Swift models: 0`. Do it before PR 27 to 33 are written. The fallback (mount on every visit, close on leave) changes no contract, because 0 already means "draw nothing". |
| 3 | **The wait sentence's accuracy.** Causes are inferred from polling: the concurrency hold (`pending`), approval holds, wait timers and slot ownership are all reconstructions, and a wrong sentence is worse than none. | The product's main claim. | Two cheap checks before PR 52: (a) a throwaway, read-only script against the owner's own account that records how `pending`, `waiting`, `action_required`, `pending_deployments` and `permissions.push` really appear (run by the owner, output reviewed by hand, never in tests); (b) replay the seven stored days through `Causes` and count how often the predicted holder was the run that finished next. Publish the number in the pull request; ship `Unknown` wherever it is under four in five. |
| 4 | **A UI-thread context on every host.** `CanaryApp` now refuses to start without one. GTK and Qt install theirs only inside `OahuScreens.Run`; the terminal and web hosts do not exist yet. | Cross-thread stream use is a crash or silent corruption; a missing context is now a start-up failure instead. | The first smoke line of every host, `PASS awaits resume on the UI thread`, written in the host pull request before any screen: `await Task.Delay(1)` and an `HttpClient` call to a local stub must resume on the recorded thread. |
| 5 | **"Seen" depends on eight front ends reporting focus honestly.** A front end that reports `Focused(true)` while nobody looks hides failures; one that never reports it leaves the bird red for ever. The terminal's fallback (60 seconds after a key press) is a guess. | The bird is the product's first signal. | `PASS shell` covers the rule in C#. Each host's hand check (in UTM for GNOME, KDE and Windows) includes: a failure arriving with the window open on another place, unfocused, and focused on the glance. |
| 6 | **One instance by lock file and socket.** Advisory locks behave differently on network home folders; a socket path can be too long; a crash can leave a socket file behind. | A false "already running" locks the user out; a missed one repeats notices. | `PASS one instance` runs on macOS and Linux in CI and on Windows in the WinUI job. A stale socket file is replaced when the lock itself was free. If the lock cannot be taken for a reason other than being held, the app starts anyway and the "History" health fact says so. |
| 7 | **Front ends no one can build here.** WinUI cannot be built on this Mac; GNOME and KDE run headless in Docker, so tray, hide-on-close and notification clicks are verified against stubs. | Screens may build and still be wrong. | UTM on this Mac has GNOME, KDE and Windows machines: each host pull request records a hand check there and says exactly what a person saw. Keep each host pull request to the seam plus two screens; upload CI screenshots. |
| 8 | **GNOME notifications through a plain `GLib.Application` beside OAHU's GLib loop.** Unverified that registration and action delivery work without `Gtk.Application`. | GNOME's only alert path. | A 30-line Vala spike in the `qc-try-gnome` image before PR 42: register, send, receive the default action with its string parameter. If it fails, post through `org.freedesktop.Notifications` on D-Bus directly; the contract does not change. |
| 9 | **SQLite and trimming per platform.** Two providers, Android and iOS linking, trimming on mobile and WASM (reflection in `System.Text.Json` and `Microsoft.Data.Sqlite`). | A store that fails to open loses history. | It can no longer fail silently (3.2 rule 7), and each host's smoke test prints `PASS history store`. Use source-generated JSON contexts from PR 28 on, so trimming cannot remove a converter. |
| 10 | **Browser limits.** Token exposure to any script on the origin; hidden-tab timer throttling; IndexedDB eviction; time-zone data in the WASM runtime; GitHub's cross-origin rules for conditional requests (`If-None-Match`, exposed `ETag` and rate-limit headers); whether the `cache: "no-store"` fetch option reaches the runtime's handler. | Could make the web front end misleading rather than merely limited. | A one-page spike before PR 50: `fetch` to `api.github.com/rate_limit` with and without `If-None-Match` and list the readable headers; format a fixed instant in two zones; write and re-read 1 MB in IndexedDB; hide the tab for three minutes and log timer firings. No token is needed for the first two. |
| 11 | **HTTP caching on Apple.** That `NSUrlSessionHandler` would serve a `max-age=60` answer from cache was reported by a reviewer and not verified. | A minute-old reading stamped as fresh. | The handler is configured not to cache either way (3.1). PR 22 adds one check against a local stub that answers with `Cache-Control: max-age=60`: two reads must reach the stub twice. |
| 12 | **Request budget with more reads.** Steps, pending deployments and the week of finished runs add requests per watched repository; a second device doubles the spend (`devices` blindspot). | The 5,000-an-hour allowance is the product's hard ceiling; the setup screen promises a number. | `RequestBudget.PerCheck` is measured, not guessed: each pull request of 5.4 asserts the request count of one check. |
| 13 | **Actions that write.** A cancel sent on stale data, or to the wrong run, is the one way this app can do harm. | Trust. | The gate is tested before any real write exists (PR 19), the writer can build only two paths (PR 58), the permission is off by default, and the demo sends nothing. |
| 14 | **Stack length.** Sixty pull requests, 38 of them in one line: a fix low in the trunk means rebasing everything above it, and the owner merges in order. A change to section 1 after PR 34 ripples through every front end. | Rework and review load. | Merge in batches at the points named in 5.5. Section 1 is frozen at PR 34 by `PASS contract shape`, `PASS demo covers every contract` and `PASS demo golden`; after that a contract change is its own pull request that updates this file, the demo, the golden dump and every front end that has landed, and says so in its title. |
| 15 | **Notification delivery differs by platform.** GNOME and KDE report nothing back; iOS and Android deliver only in the foreground; the web only while the tab is open. | Users may believe they are covered when they are not. | `IPreferences.Sample` on every front end, `AlertView.Note` and `SetupView.AlertNote` stating the device's limit, and the `notices`, `closed` and `devices` blindspots. |
| 16 | **Terminal.Gui 2 and Windows App SDK versions.** Both move quickly; the unpackaged WinUI notification and tray path is known to be fragile. | Build breaks unrelated to this work. | Pin exact versions in the host projects, and keep the tray and notification code behind `ISurface` and `INotifier`. |

### 6.2 What changed from version 1

- **Contract.** `ISettings` → `IPreferences`; `Banner` → `Advisory`; `Bar` → `TimeBar`; `Metric` → `UsageMetric`; `TrendChart` → `Trend`; the `Timeline` state became `Scale` (`TimeScale`) plus the keyed lists `Lanes` and `Jobs`, with open bars so nothing is re-sent as time passes; job facets became keyed lists. Mounts are made on first visit and 0 means "draw nothing". Methods take keys instead of records where they can (`Ask(offer key)`, `Ring`/`Silence`, `Pick`, `ChooseOwner`/`ChoosePool`/`ChoosePeriod`, `WatchBranch`, `HideNames`, `ReadStatus`). New: `IShell.Show`, `OpenChange`, `Focused`, `Quit`; `Fit` on `IChanges` and `IUsage`; `AppStatus.CanGoBack` and `CanQuit`; `Demo.Enter` and `Leave` with `DemoControl.Enter` and `Leave`; `Header` on grouped rows; `Mark` on bars and legend; `TrendSample.Text`; `Lane.Short`; `ActionOffer.Key` and `Pending`; `PoolItem.Meter`; `Notice.Link`; `Shown` flags on timeline, advice and alerts; `SetupView.Permission` and `AlertNote`; `CauseKind.Timer`; `AdvisoryKind.Storage`. Gone: `NoticeKind.Sample`, `ActionRequest`, `BellRequest`, `JobFilter`, `JobSort`, `UsageFilter`, `PickChange`, `BranchChange`, `PrivacyChoice`, `ChangeGroup`.
- **Rules.** Alerts are per change and commit, wait for the 30-second settle, and the default-branch alert follows state. Needs-you needs push permission or the right to approve; a wait timer is its own cause. A pool is "full" only against a limit the user set. Only queued jobs in fresh, watched repositories count as a long wait. Repeating is judged before flaky, and flaky needs two cases at the same step. The matrix finding is gone and overtaken runs on the default branch are ignored. A shown window marks nothing seen; only a focused glance does. Failed outranks NeedsYou on the bird.
- **Seam.** No fallback context; away inferred from the clock; one instance per folder; token read once; a handler factory with caching off; bundled SQLite everywhere but Apple; a store failure is reported; `IShell.Quit` with signal handling; `Mount` marked `[OahuContractLookup]`; `CanaryApp` alone receives notices; `SnapshotStore` cannot exist before its saved bytes are read; links opened without a shell on Windows.
- **Front ends.** `net11.0` everywhere; no iOS icon badge; no terminal one-shot mode; a hidden browser tab keeps checking; KDE builds record and enum arguments in one tested file; complete label table; terminal characters for every bar kind; CSP with `'self'` and `'wasm-unsafe-eval'`.
- **Stack.** A CI pull request first; one linear trunk with one base per pull request; rules before the demo cast, so nothing is scripted; emitters run from PR 2; tests move with the view model that replaces what they read; the big pull requests split; the contract frozen after the Mac has drawn all of it; the pin after the old contract is retired.

### 6.3 What was and was not checked in writing this version

- **Checked.** The C# of sections 1.2 to 1.10 and of 3.1 is included in this file from source files that were built, warnings as errors, against OAHU's real core and analyzer from the `macos`, `gnome` and `kde` checkouts: no diagnostics. OAHU's Swift and Kotlin emitters (`macos` checkout), Vala emitter (`gnome`) and Qt emitter (`kde`) accepted the assembly (96 Swift files, 96 Kotlin files, 88 Vala files, 8 Qt headers). The generated Swift compiled with `swift build` beside eight placeholder screens that use the new members and a SwiftUI `Settings { }` scene, and no generated Swift type has the name of a view in today's Mac package. `IScreens.Mount<[OahuContractLookup] TContract>` compiled, and a call that lets C# infer a class was refused with `OAHU100`. Counts: 8 contracts, 42 streams, 60 methods. Against the repository, read only: the CI trigger, the target frameworks, `SetWatching` marking failures seen, today's wait sentences and long-wait rule in `Glance.cs`, the test lines the demo cast breaks, the design's alert rules, and in OAHU the marker attribute, the GTK exit path, the Qt list roles and the first-observer rule for held events.
- **Not checked.** The generated Kotlin, Vala and Qt of this version were not compiled (a reviewer compiled version 1's Vala and Qt; names have changed since). No TypeScript emitter exists. The Core signatures of section 2 are declarations only and were not compiled. The demo additions were not run against the existing replay checks, and the row counts of the demo at second 0 are not stated because they were not measured. No host, script, Docker image or CI workflow named here was built or run. Icon names in 4.0, platform API names in section 4, the Terminal.Gui and WinUI type clashes, the Apple HTTP cache behaviour and the `GLib.Application` notification path were written from memory or from a reviewer's report; each host pull request must confirm them. The repository was only read.

### 6.4 Objections not taken

Every objection of the five reviews led to a change. These were settled in a different way from the one the reviewer proposed:

- **Rename `Timeline` to `ChangeTimeline`** (oahu-model 2): the record no longer exists. It became `TimeScale` and a keyed list of lanes, which the same review asked for in its point 4.
- **`Facet` carries its `JobFilter`; `Show` keeps taking one** (toolkits 8): a facet carries a key and `Pick(string)` replaces `Show(JobFilter)` and `Sort(JobSort)`, because passing a record back is exactly what the QML objection (oahu-model 3) warns against.
- **Claim the instance with a unique `GApplication`, `KDBusService` and `AppInstance`** (toolkits 3): one shared mechanism in C#, a lock file and a socket in the history folder, does it for all five desktop and terminal hosts, is testable in the replay, and also covers GNOME beside KDE, which three per-toolkit mechanisms would not.
- **`Suspend` after the tab is hidden, with a cleared bird** (toolkits 1): the web never suspends for being hidden; `Suspend` shows a not-checking bird only where the platform really stops the app (phone background, page freeze).
- **Land the Mac's Alerts pane with live alerts** (product 8): the pane is drawn once, from the demo, with the other Settings panes, and `AlertView.Shown` hides it in live mode until live alerts exist. All eight front ends then draw it once instead of being revisited.
- **`Export` refuses before `Import`** (seam 1): there is no `Import` to forget. `SnapshotStore` cannot be constructed without the bytes the host read, which makes the wrong order impossible instead of an error.
- **Live wiring after the host pairs** (stack, corrected order): it is a line beside them, not after them. Each of its pull requests still has one base and touches no front-end file, and putting it last would hold real alerts behind fourteen front-end reviews.
- **`host-seam` in two parts** (stack 8 lists three concerns, its order two): three pull requests, 20 to 22.
