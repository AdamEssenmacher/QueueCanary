import SwiftUI

// OAHU generates a provider for each of the eight contracts, and each provider needs a view named
// <Contract>Screen with init(model:). These draw the contract's name until a Mac pull request replaces
// each with the real screen. Nothing opens them yet: the app still shows the IMonitor screens.

private struct Placeholder: View {
    let name: String

    var body: some View {
        Text(name).foregroundStyle(.secondary).frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}

struct ShellScreen: View { let model: Shell; var body: some View { Placeholder(name: "Shell") } }
struct GlanceScreen: View { let model: Glance; var body: some View { Placeholder(name: "Glance") } }
struct ChangesScreen: View { let model: Changes; var body: some View { Placeholder(name: "Changes") } }
struct JobsScreen: View { let model: Jobs; var body: some View { Placeholder(name: "Jobs") } }
struct UsageScreen: View { let model: Usage; var body: some View { Placeholder(name: "Usage") } }
struct PreferencesScreen: View { let model: Preferences; var body: some View { Placeholder(name: "Preferences") } }
struct SetupScreen: View { let model: Setup; var body: some View { Placeholder(name: "Setup") } }
struct DiagnosticsScreen: View { let model: Diagnostics; var body: some View { Placeholder(name: "Diagnostics") } }
