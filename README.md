# QueueCanary

A native Mac menu bar app for watching GitHub Actions capacity and queues, built with [OAHU](https://github.com/AdamEssenmacher/oahu/tree/macos).

**Milestone 0 · Offline host demo.** The current app cycles through six simulated samples. It makes no GitHub requests and requires no sign-in. See the [product and implementation plan](docs/plan.md) for the proposed live monitor.

## Try the Mac app

Use an Apple silicon Mac with macOS 14 or later, .NET 11 SDK (see `global.json`), its macOS workload, and the corresponding Xcode selected. The first build needs NuGet access unless packages are cached. Run these commands from the repository root.

```sh
git submodule update --init --recursive
./scripts/mac.sh run
```

Find the bird and the Mac usage count in the menu bar. Click it to see the popover. Choose **Dashboard** for a resizable window. **Next sample** advances the same C# session from either screen. Samples also change every eight seconds while the app is running. Closing the window leaves monitoring active. Choose **Quit** in either surface to exit.

For Rider, run `./scripts/mac.sh prepare` once and open `QueueCanary.slnx`. Repeat preparation after changing the OAHU pin, Xcode or the checkout path. The script also supports the following commands.

| Command | Purpose |
|---|---|
| `./scripts/mac.sh build` | Build and verify the local signature without launching. |
| `./scripts/mac.sh smoke` | Run the app in test mode in a logged-in Mac session. Its windows appear briefly. |
| `./scripts/mac.sh host-smoke` | Build and run the upstream OAHU macOS smoke app independently. |

The app bundle is under `src/QueueCanary.macOS/bin/Debug/net11.0-macos/osx-arm64/QueueCanary.app`. This is a locally signed development build.

## How it works

- [Shared .NET model](src/QueueCanary.App/Monitor.cs) defines one OAHU contract and the simulated capacity source. The app owns the session. Each screen gets a short-lived view model.
- [AppKit host](src/QueueCanary.macOS/AppDelegate.cs) owns the status item, timer, popover and window. Each surface owns a separate OAHU container. The status item stays subscribed after both close.
- [SwiftUI screen](src/QueueCanary.macOS/Screens/Sources/Screens/MonitorScreen.swift) reads the generated observable model and sends actions back to C#. Generated Swift stays out of version control.
- [Host test](src/QueueCanary.macOS/HostSmoke.cs) checks the bridge, 50 popover cycles with a dashboard open, and the subscription count after each close. The script checks SwiftUI's reported samples too.

## Temporary source integration

The `external/oahu` submodule pins the macos branch at a specific commit. The host is not yet packable there. [OahuMac.targets](build/OahuMac.targets) invokes the upstream generator, uses OAHU's Swift archive script for macOS and embeds the three frameworks. The script caches runtime XCFrameworks under `artifacts/` and links them into the local Swift package. To force a rebuild after editing OAHU locally, remove the generated `artifacts/runtime.version` stamp and run preparation again.

When OAHU ships the Mac package and build targets, replace the source references and temporary targets with the supported packages. Keep the consumer smoke test.
