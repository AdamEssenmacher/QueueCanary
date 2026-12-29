import SwiftUI

struct MonitorScreen: View {
    let model: Monitor
    private let smoke = ProcessInfo.processInfo.arguments.contains("--smoke")

    var body: some View {
        Group {
            if model.expanded { Dashboard(model: model) }
            else { CanaryPopover(model: model) }
        }
        .background(Color(nsColor: .windowBackgroundColor))
        .onChange(of: model.sample.tick, initial: true) { _, tick in
            guard smoke else { return }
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
        let now = end >= 0 ? end : sample.second - (stale ? sample.staleSeconds : 0)
        return max(0, now - since)
    }

    func duration(_ sample: Snapshot, stale: Bool = false) -> String {
        let seconds = elapsed(sample, stale: stale)
        return String(format: "%d:%02d", seconds / 60, seconds % 60)
    }

    var runnerTitle: String { selfHosted ? "Self-hosted Mac" : labels }
    var tint: Color { status == "Queued" ? .orange : status == "Running" ? .blue : .green }
    var symbol: String { status == "Queued" ? "clock" : status == "Running" ? "play.circle.fill" : "checkmark.circle.fill" }
}

struct CanaryTitle: View {
    var body: some View {
        HStack(spacing: 8) {
            Image(systemName: "bird.fill").font(.title2).foregroundStyle(.orange)
            Text("QueueCanary").font(.title3.bold())
            Text("DEMO").font(.caption2.bold()).tracking(0.6)
                .padding(.horizontal, 6).padding(.vertical, 3)
                .background(.orange.opacity(0.17), in: Capsule())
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

    var body: some View {
        VStack(spacing: compact ? 5 : 10) {
            HStack(alignment: .firstTextBaseline) {
                Text(title).font(.headline)
                Spacer()
                Text("\(used) / \(limit)").monospacedDigit()
                    .font(compact ? .body.bold() : .title2.bold())
            }
            HStack(spacing: 3) {
                ForEach(0..<Int(limit), id: \.self) { slot in
                    RoundedRectangle(cornerRadius: 3)
                        .fill(slot < used ? tint : Color.secondary.opacity(0.17))
                }
            }
            .frame(height: compact ? 7 : 10)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(title)
        .accessibilityValue("\(used) of \(limit) running")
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
    private var oldest: JobRow? { model.jobs.filter { $0.status == "Queued" }.min { $0.since < $1.since } }

    var body: some View {
        VStack(alignment: .leading, spacing: 11) {
            HStack {
                CanaryTitle()
                Spacer()
                Text("\(sample.waiting) queued").foregroundStyle(.secondary)
            }
            if let job = oldest {
                Button { model.openDashboard(job.repository) } label: {
                    HStack {
                        Image(systemName: "clock").font(.title).foregroundStyle(.orange)
                        VStack(alignment: .leading, spacing: 3) {
                            Text("Waiting at least \(job.duration(sample))").font(.title3.bold()).monospacedDigit()
                            Text("\(job.project) · \(job.name) · \(job.runnerTitle)").font(.callout)
                        }
                        Spacer()
                        Image(systemName: "chevron.right").foregroundStyle(.secondary)
                    }
                    .padding(12).background(.orange.opacity(0.11), in: RoundedRectangle(cornerRadius: 10))
                }.buttonStyle(.plain)
            }
            HStack {
                Text(sample.owner).font(.headline)
                Spacer()
                Text("Estimated · \(sample.playing ? "now" : "paused")").foregroundStyle(.secondary)
            }
            Capacity(title: "Hosted macOS", used: sample.macRunning, limit: sample.macLimit, tint: .orange, compact: true)
            Capacity(title: "All hosted", used: sample.hostedRunning, limit: sample.hostedLimit, tint: .blue, compact: true)
            Divider()
            VStack(spacing: 6) {
                HStack {
                    Text("Repositories")
                    Spacer()
                    Text("Running").frame(width: 54)
                    Text("Queued").frame(width: 50)
                }.font(.caption).foregroundStyle(.secondary)
                ForEach(model.projects.filter { $0.owner == sample.owner && ($0.watched || $0.running > 0) }) { project in
                    projectButton(project)
                }
                ForEach(model.projects.filter { $0.owner != sample.owner }) { project in
                    Divider().padding(.vertical, 2)
                    HStack {
                        Text(project.owner).font(.headline)
                        Spacer()
                        Text(project.stale ? "Partial · stale \(sample.staleSeconds)s" : "Partial coverage")
                            .foregroundStyle(project.stale ? Color.orange : .secondary)
                    }
                    projectButton(project)
                }
            }
            Spacer(minLength: 0)
            Divider()
            HStack {
                ReplayControls(model: model)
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
                Text("\(project.running)").frame(width: 54)
                Text("\(project.queued)").frame(width: 50)
                    .foregroundStyle(project.queued > 0 ? Color.orange : .secondary).bold()
            }.monospacedDigit().frame(height: 22).contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help("Show \(project.owner)/\(project.key) in Dashboard")
    }
}
