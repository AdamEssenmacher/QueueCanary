import SwiftUI

// Check Swift lifetimes separately from the .NET subscription count. Only the
// offline smoke test touches this weak table, on the main actor.
@MainActor
private enum SmokeModels {
    static let presented = NSHashTable<Monitor>.weakObjects()
}

struct MonitorScreen: View {
    let model: Monitor
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    private let smoke = ProcessInfo.processInfo.arguments.contains("--smoke")

    var body: some View {
        Group {
            if model.expanded { Dashboard(model: model).id(model.sample.owner) }
            else { CanaryPopover(model: model) }
        }
        .background(Color(nsColor: .windowBackgroundColor))
        .transaction { if reduceMotion { $0.disablesAnimations = true } }
        .onChange(of: model.connection.updated, initial: true) { _, updated in
            guard ProcessInfo.processInfo.arguments.contains("--live-smoke"), updated > 0 else { return }
            let expanded = model.expanded
            if !expanded && model.sample.macLimit == 8 { print("PASS popover limit 8") }
            print("Swift live \(expanded ? "dashboard" : "popover") \(model.jobs.count) jobs")
            fflush(stdout)
        }
        .onChange(of: model.sample.tick, initial: true) { _, tick in
            guard smoke else { return }
            if model.expanded && tick == 52 {
                let retained = SmokeModels.presented.allObjects.filter { $0 !== model }.count
                print("Retained closed Swift models: \(retained)")
            }
            SmokeModels.presented.add(model)
            print("Swift \(model.expanded ? "dashboard" : "popover") \(tick)")
            fflush(stdout)
            if tick == 0 {
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.12) {
                    if model.expanded { model.advance() }
                    else { model.openDashboard("oahu") }
                }
            }
        }
    }
}

extension JobRow {
    var elapsedOrder: Int32 { -since }

    func elapsed(_ sample: Snapshot, stale: Bool) -> Int32 {
        let now = end >= 0 ? end : frozen > 0 ? frozen : sample.second - (stale ? sample.staleSeconds : 0)
        return max(0, now - since)
    }

    func duration(_ sample: Snapshot, stale: Bool = false) -> String {
        let seconds = elapsed(sample, stale: stale)
        return String(format: "%d:%02d", seconds / 60, seconds % 60)
    }

    var runnerTitle: String {
        if selfHosted { return mac ? "Self-hosted Mac" : "Self-hosted" }
        return labels.isEmpty ? "Unassigned" : labels
    }
    var result: String {
        if status == "Completed" && !conclusion.isEmpty { return conclusion.capitalized }
        if status == "Other" && !rawStatus.isEmpty { return rawStatus.capitalized }
        return status
    }
    var tint: Color {
        if conclusion == "failure" || conclusion == "timed_out" { return .red }
        if !["Running", "Queued", "Completed"].contains(status) || (!conclusion.isEmpty && conclusion != "success") { return .secondary }
        return status == "Queued" ? .orange : status == "Running" ? .blue : .green
    }
    var symbol: String {
        if conclusion == "failure" || conclusion == "timed_out" { return "xmark.circle.fill" }
        if !["Running", "Queued", "Completed"].contains(status) { return "hourglass" }
        if !conclusion.isEmpty && conclusion != "success" { return "minus.circle" }
        return status == "Queued" ? "clock" : status == "Running" ? "play.circle.fill" : "checkmark.circle.fill"
    }
}

struct CanaryTitle: View {
    let live: Bool
    var body: some View {
        HStack(spacing: 8) {
            Image(systemName: "bird.fill").font(.title2).foregroundStyle(.orange)
            Text("QueueCanary").font(.title3.bold())
            Text(live ? "LIVE" : "DEMO").font(.caption2.bold()).tracking(0.6)
                .padding(.horizontal, 6).padding(.vertical, 3)
                .background((live ? Color.green : Color.orange).opacity(0.17), in: Capsule())
        }
    }
}

struct ReplayControls: View {
    let model: Monitor

    var body: some View {
        HStack(spacing: 12) {
            Button("Restart demo", systemImage: "arrow.counterclockwise", action: model.restart)
                .help("Restart the 60-second demo")
            Button(model.sample.playing ? "Pause" : "Play",
                   systemImage: model.sample.playing ? "pause.fill" : "play.fill",
                   action: model.togglePlayback)
                .frame(width: 16).help(model.sample.playing ? "Pause demo" : "Play demo")
            Button("Next event", systemImage: "forward.end.fill", action: model.advance)
                .help("Jump to the next event")
            Text(String(format: "0:%02d / 1:00", model.sample.second))
                .monospacedDigit().font(.callout).foregroundStyle(.secondary)
        }
        .labelStyle(.iconOnly).buttonStyle(.borderless)
    }
}

struct Capacity: View {
    let title: String
    let used: Int32
    let limit: Int32
    let tint: Color
    var compact = false
    var available = true

    var body: some View {
        VStack(spacing: compact ? 5 : 10) {
            HStack(alignment: .firstTextBaseline) {
                Text(title).font(.headline)
                Spacer()
                Text(available ? limit == 0 ? "\(used) / ?" : "\(used) / \(limit)" : "—").monospacedDigit()
                    .foregroundStyle(available && limit > 0 && used > limit ? Color.red : .primary)
                    .font(compact ? .body.bold() : .title2.bold())
            }
            Group {
                if limit == 0 {
                    Text("Unknown limit").font(.caption).foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, alignment: .leading)
                } else if limit > 25 {
                    ProgressView(value: available ? Double(min(used, limit)) : 0, total: Double(limit))
                        .progressViewStyle(.linear).tint(tint)
                } else {
                    HStack(spacing: 3) {
                        ForEach(0..<Int(limit), id: \.self) { slot in
                            RoundedRectangle(cornerRadius: 3)
                                .fill(available && slot < used ? tint : Color.secondary.opacity(0.17))
                        }
                    }
                }
            }
            .frame(height: compact ? 7 : 10)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(title)
        .accessibilityValue(available ? limit == 0 ? "\(used) running, unknown limit" : "\(used) of \(limit) running" : "Unknown")
    }
}

struct ProjectIcon: View {
    let project: ProjectRow
    var body: some View {
        Image(systemName: project.watched ? "shippingbox" : "folder")
            .frame(width: 18)
    }
}

struct CanaryPopover: View {
    let model: Monitor
    private var sample: Snapshot { model.sample }
    private var oldest: JobRow? {
        let watched = Set(model.watchlist.map(\.key))
        return model.jobs.filter { $0.status == "Queued" && $0.frozen == 0 && watched.contains($0.repository) }
            .min { $0.since < $1.since }
    }
    private var others: [ProjectRow] {
        model.projects.filter { !$0.preset && $0.owner == sample.owner && $0.error.isEmpty }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 11) {
            HStack {
                CanaryTitle(live: model.connection.live)
                Spacer()
                Text(!model.connection.issue.isEmpty ? "Incomplete" : model.connection.live && model.connection.updated == 0 ? model.freshness : "\(sample.waiting) queued").help("Queued jobs in watched repositories")
                    .foregroundStyle(.secondary)
            }
            if !model.connection.issue.isEmpty {
                Label(model.connection.issue, systemImage: "exclamationmark.triangle").foregroundStyle(.orange).lineLimit(2)
            } else if let job = oldest {
                Button { model.openDashboard(job.repository) } label: {
                    HStack {
                        Image(systemName: "clock").font(.title).foregroundStyle(.orange)
                        VStack(alignment: .leading, spacing: 3) {
                            Text("Queued for at least \(job.duration(sample))").font(.title3.bold()).monospacedDigit()
                            Text("\(job.project) · \(job.name) · \(job.runnerTitle)").font(.callout).lineLimit(1).truncationMode(.middle)
                        }
                        Spacer()
                        Image(systemName: "chevron.right").foregroundStyle(.secondary)
                    }
                    .padding(12).background(.orange.opacity(0.11), in: RoundedRectangle(cornerRadius: 10))
                }.buttonStyle(.plain)
            } else if model.connection.live {
                Label(model.connection.updated == 0 ? "Checking GitHub Actions…" :
                      model.connection.waiting.isEmpty ? "No queued jobs observed" :
                      "\(model.connection.waiting.count) workflows without jobs", systemImage: "clock")
                    .font(.headline).padding(.vertical, 12)
            }
            HStack {
                Text(sample.owner).font(.headline)
                Spacer()
                Text(model.connection.live ? model.coverage.personal.countText(model.coverage.scanning) : "Estimated · \(model.freshness)").foregroundStyle(.secondary)
            }
            Capacity(title: "Hosted macOS", used: sample.macRunning, limit: sample.macLimit, tint: .orange, compact: true, available: model.connection.personalAvailable)
            Capacity(title: "All hosted", used: sample.hostedRunning, limit: sample.hostedLimit, tint: .blue, compact: true, available: model.connection.personalAvailable)
            Divider()
            VStack(spacing: 6) {
                HStack {
                    Text("Repositories")
                    Spacer()
                    Text("Running").frame(width: 54)
                    Text("Queued").frame(width: 50)
                }.font(.caption).foregroundStyle(.secondary)
                ForEach(model.projects.filter { $0.owner == sample.owner && ($0.watched || (!model.connection.live && $0.running > 0)) }) { project in
                    projectButton(project)
                }
                if others.contains(where: { $0.running + $0.queued > 0 }) {
                    Button { model.openDashboard("@other") } label: {
                        HStack {
                            Image(systemName: "folder").frame(width: 18)
                            Text("Other repositories")
                            Spacer()
                            Text("\(others.reduce(0) { $0 + $1.running })").frame(width: 54)
                            Text("\(others.reduce(0) { $0 + $1.queued })").frame(width: 50)
                        }.frame(height: 22).contentShape(Rectangle())
                    }.buttonStyle(.plain)
                }
                ForEach(model.projects.filter { $0.owner != sample.owner && $0.watched }) { project in
                    Divider().padding(.vertical, 2)
                    HStack {
                        Text(project.owner).font(.headline)
                        Spacer()
                        Text(project.availability(sample))
                            .foregroundStyle(project.stale ? Color.orange : .secondary)
                    }
                    projectButton(project)
                }
            }
            Spacer(minLength: 0)
            Divider()
            HStack {
                SessionControls(model: model)
                Spacer()
                Button("Quit", action: model.quit).keyboardShortcut("q")
                Button("Dashboard") { model.openDashboard("") }.buttonStyle(.borderedProminent)
            }
        }
        .padding(18).frame(width: 404, height: 518, alignment: .topLeading)
    }

    private func projectButton(_ project: ProjectRow) -> some View {
        Button { model.openDashboard(project.key) } label: {
            HStack {
                ProjectIcon(project: project).foregroundStyle(.secondary)
                Text(project.watched ? project.name : "Other repositories").lineLimit(1)
                Spacer()
                Text(project.error.isEmpty ? "\(project.running)" : "—").frame(width: 54)
                Text(project.error.isEmpty ? "\(project.queued)" : "—").frame(width: 50)
                    .foregroundStyle(project.queued > 0 ? Color.orange : .secondary).bold()
            }.monospacedDigit().frame(height: 22).contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help("Show \(project.owner)/\(project.key) in Dashboard")
    }
}
