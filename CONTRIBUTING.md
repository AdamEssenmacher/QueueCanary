# Contributing to QueueCanary

QueueCanary is a native Mac demo of [OAHU](https://github.com/AdamEssenmacher/oahu). Start with the offline replay. Live mode follows the active GitHub CLI account. Use [monitoring profile](docs/monitoring-profiles.md) fixtures for account changes and isolated storage for migration tests.

## Run the checks

Clone with submodules or run `git submodule update --init --recursive`. Use the .NET SDK specified in `global.json`. Run the offline tests from the checkout root on Linux or macOS with the system SQLite library available.

```sh
dotnet run --configuration Release --project tests/QueueCanary.ReplayTests
```

On an Apple silicon Mac, follow the [Mac setup](README.md#try-the-mac-app). With a graphical session open, run the native check.

```sh
CONFIGURATION=Release ./scripts/mac.sh smoke
```

The test briefly presents real windows. It checks selection during a 100-job replay, popover and dashboard lifetimes, and reopening. To explore the app interactively, quit any running copy and run `./scripts/mac.sh run`.

A new replay fixture is a static class in `tests/QueueCanary.ReplayTests` marked `[ReplayFixture]`, with `public static void Run()`. The replay finds marked classes and runs them in ordinal name order after its own checks, so a new fixture adds a file and edits no shared one. `Run` throws `InvalidOperationException` with the failed check's description and prints one `PASS` line at its end. `Run` is not `async`: the replay refuses `async void Run()` and `Task Run()`, because a failure after the first `await` would be lost. A fixture that awaits or owns a session writes `public static void Run() => UiThread.Run(Body);` with `static async Task Body()`. The replay's last line is `PASS QueueCanary replay`.

The contracts in `src/QueueCanary.App/Contracts` are read by OAHU's emitters for Swift, Kotlin, Vala and Qt. After changing one, run `./scripts/emit-all.sh`. It fetches the OAHU commit named in `build/oahu-pins.txt` into `artifacts/`, builds the contract files against that commit's analyzer, runs the four emitters and prints `PASS emitters accept the contracts`. It compiles no native code and needs only git and the .NET SDK. The **QueueCanary emitters** workflow runs it on Linux for every PR. The replay's `PASS contract shape` holds the contracts to the shape limits of the [end-state specification](docs/end-state.md), section 0 rule 5, and compares them with the C# shown in its section 1. Change a contract and that section together.

Both CI jobs run offline fixtures. Building downloads the SDK, packages and pinned OAHU source. Tests need no personal access token, account login or live workflow data. Never include credentials, local databases, private repository names or unredacted live screenshots in a contribution.

## Open a pull request

1. Branch from current `main`. For external contributors, push to a fork.
2. Keep the change focused. Add tests that reproduce the behavior and update relevant documentation. Changes to OAHU itself belong in its own repository. Explain any submodule update.
3. Open a PR against `main` with the behavior, risks and verification steps. Document any checks you could not run.
4. Review the current diff and post a written review on the PR. Describe findings with file and line references, or summarize what you checked if there are no findings. Identify self-reviews and automated reviews clearly. Revisit the affected code after changes.
5. Address findings, resolve review conversations and wait for CI before merging. A second maintainer’s approval is optional. A written review is part of the project process.

The Linux replay runs for every PR into `main` or into a `claude/` branch. To conserve Mac runner capacity, the native job runs only for PRs into `main`, after Linux passes, and skips documentation-only changes. A manual run of **QueueCanary CI** runs both jobs. Keep the branch up to date with its base so checks cover the proposed merge.

## Stacked pull requests

Work that is too large for one review is split into a stack. The [end-state specification](docs/end-state.md) lists the stack that is being built now.

- The bottom pull request targets `main`. Every other one targets the branch below it, so its diff holds only its own change. Steps 1 and 3 above say "`main`"; for a stacked pull request, read "the branch below".
- Branches in a stack are named `claude/<name>`. CI runs for a pull request whose base matches `claude/**`.
- A stacked pull request gets the Linux jobs only: the replay and the emitters check. If it touches the app, the shared code, `build/`, `scripts/` or the Mac host, run `CONFIGURATION=Release ./scripts/mac.sh smoke` on a Mac and state the result in the pull request.
- When the pull request below merges and this one is retargeted to `main`, CI does not start again by itself. Its last run still shows the macOS job as skipped, and GitHub counts a skipped job as passing. A skipped macOS job is not a result: do not merge into `main` until it has run. Push a commit or start a manual run of **QueueCanary CI** to get the Mac job.
