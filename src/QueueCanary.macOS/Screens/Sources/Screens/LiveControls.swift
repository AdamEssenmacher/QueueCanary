import SwiftUI

extension Monitor {
    var freshness: String {
        if !connection.live { return sample.playing ? "Updated now" : "Demo paused" }
        if connection.refreshing { return "Refreshing…" }
        if connection.nextRetry > sample.second { return "Retry in \(connection.nextRetry - sample.second)s" }
        if connection.updated == 0 { return "Connecting…" }
        return "Checked \(max(0, sample.second - connection.updated))s ago"
    }

    var watchlist: [ProjectRow] { projects.filter(\.watched) }
}

extension ProjectRow {
    var shortName: String { name == "GoogleApisForiOSComponents" ? "Google APIs" : name }

    func availability(_ sample: Snapshot) -> String {
        if stale { return "Stale · \(observed > 0 ? max(0, sample.second - observed) : sample.staleSeconds)s ago" }
        return error.isEmpty ? "Partial coverage" : error
    }
}

struct SessionControls: View {
    let model: Monitor

    var body: some View {
        if model.connection.live {
            HStack(spacing: 12) {
                if model.expanded {
                    LimitsButton(model: model)
                    Menu {
                        ForEach(model.projects.filter(\.preset)) { project in
                            Toggle(project.name, isOn: Binding(get: { project.watched },
                                set: { _ in model.toggleProject(project.key) }))
                                .disabled(project.watched && model.watchlist.count == 1)
                        }
                    } label: { Label("Watchlist", systemImage: "eye") }.fixedSize()
                        .disabled(model.watchlist.isEmpty)
                }
                Button(model.connection.issue.isEmpty ? "Refresh" : "Retry", systemImage: "arrow.clockwise", action: model.refresh)
                    .keyboardShortcut("r")
                    .disabled(model.connection.refreshing || model.health.rateLimitedUntil > model.sample.second)
                if !model.expanded {
                    Button("Demo") { model.setLive(false) }.buttonStyle(.borderless)
                }
            }
        } else {
            ReplayControls(model: model)
        }
    }
}

struct LiveProjects: View {
    let model: Monitor
    @Binding var scope: String?

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text("Watched repositories").font(.headline)
                Spacer()
                if !model.connection.waiting.isEmpty {
                    Menu("\(model.connection.waiting.count) workflows without jobs") {
                        ForEach(model.connection.waiting, id: \.url) { run in
                            if let url = URL(string: run.url) {
                                Link("\(run.project) · \(run.name) · \(run.status)", destination: url)
                            }
                        }
                    }.fixedSize()
                }
                Text("Running / queued  ·  \(model.freshness)").font(.callout).foregroundStyle(.secondary)
            }
            HStack(spacing: 12) {
                ForEach(model.watchlist) { project in
                    Button {
                        scope = scope == project.key ? "" : project.key
                    } label: {
                        VStack(alignment: .leading, spacing: 6) {
                            Text(project.shortName).font(.headline).lineLimit(1)
                            if project.error.isEmpty {
                                HStack(spacing: 10) {
                                    Label("\(project.running)", systemImage: "play.circle.fill").foregroundStyle(.blue)
                                    Label("\(project.queued)", systemImage: "clock").foregroundStyle(.orange)
                                }.monospacedDigit()
                            } else {
                                Text(project.availability(model.sample)).foregroundStyle(.secondary).lineLimit(1)
                            }
                        }
                        .frame(maxWidth: .infinity, alignment: .leading).padding(11)
                        .background(scope == project.key ? Color.accentColor.opacity(0.15) : Color.secondary.opacity(0.075),
                                    in: RoundedRectangle(cornerRadius: 9))
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel(project.name)
                    .accessibilityValue(project.error.isEmpty ? "\(project.running) running, \(project.queued) queued" : project.availability(model.sample))
                    .accessibilityAddTraits(scope == project.key ? .isSelected : [])
                    .help(project.error.isEmpty ? "\(project.owner)/\(project.key)" : project.availability(model.sample))
                }
            }
            if !model.connection.issue.isEmpty {
                Label(model.connection.issue, systemImage: "exclamationmark.triangle").foregroundStyle(.orange)
                    .lineLimit(1).help(model.connection.issue)
            }
        }
    }
}
