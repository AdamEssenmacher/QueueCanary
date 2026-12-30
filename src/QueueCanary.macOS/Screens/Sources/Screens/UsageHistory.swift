import SwiftUI
import Charts

private func duration(_ value: Int32) -> String {
    if value < 60 { return "\(value)s" }
    if value < 3600 { return "\(value / 60)m \(value % 60)s" }
    return "\(value / 3600)h \(value % 3600 / 60)m"
}

private struct Metric: View {
    let title: String
    let value: String
    let note: String
    var color: Color = .primary

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title).font(.headline)
            Text(value).font(.title.bold()).foregroundStyle(color).monospacedDigit()
            Text(note).font(.callout).foregroundStyle(.secondary).lineLimit(1).minimumScaleFactor(0.8)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement(children: .combine)
    }
}

struct UsageHistory: View {
    let model: Monitor
    @Binding var contributor: Bool
    @State private var mac = true
    @State private var hours: Int32 = 1
    @State private var confirmClear = false
    @State private var fitSamples = true

    private var owner: OwnerStats { contributor ? model.coverage.contributor : model.coverage.personal }
    private var choice: HistoryFilter { HistoryFilter(owner: owner.owner, mac: mac, hours: hours) }
    private var report: HistoryReport { model.report }
    private var hasProfile: Bool { !model.coverage.personal.owner.isEmpty }

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Text("Usage history").font(.title.bold())
                Spacer()
                Button(model.connection.issue.isEmpty ? "Refresh" : "Retry", systemImage: "arrow.clockwise", action: model.refresh)
                    .disabled(model.connection.refreshing || model.health.rateLimitedUntil > model.sample.second)
                    .keyboardShortcut("r")
                LimitsButton(model: model)
                Menu {
                    Button("Clear saved history…", role: .destructive) { confirmClear = true }
                } label: { Image(systemName: "ellipsis.circle") }.fixedSize()
                .help("History options").disabled(!hasProfile)
            }.padding(.bottom, 12)
            HStack(spacing: 12) {
                if !model.coverage.contributor.owner.isEmpty {
                    Picker("Owner", selection: $contributor) {
                        Text(model.coverage.personal.owner).tag(false)
                        Text(model.coverage.contributor.owner).tag(true)
                    }.fixedSize()
                } else {
                    Text(model.coverage.personal.owner).lineLimit(1)
                }
                Picker("Runner", selection: $mac) {
                    Text("Hosted macOS").tag(true)
                    Text("All hosted").tag(false)
                }.pickerStyle(.segmented).frame(width: 220)
                Spacer()
                Picker("Period", selection: $hours) {
                    Text("1 hour").tag(Int32(1))
                    Text("24 hours").tag(Int32(24))
                    Text("7 days").tag(Int32(168))
                }.pickerStyle(.segmented).frame(width: 212)
            }.labelsHidden().padding(.bottom, 16).disabled(!hasProfile)
            Divider()
            ScrollView {
                if !hasProfile {
                    ContentUnavailableView("History unavailable", systemImage: "person.crop.circle.badge.exclamationmark",
                        description: Text(model.connection.issue.isEmpty ? "Connecting to GitHub…" : model.connection.issue))
                } else if report.filter != choice || report.asOf == 0 && report.error.isEmpty {
                    ProgressView("Loading history…").padding(50)
                } else if !report.error.isEmpty {
                    ContentUnavailableView(report.error, systemImage: "externaldrive.badge.exclamationmark")
                } else {
                    VStack(alignment: .leading, spacing: 15) {
                        if contributor {
                            Label("Partial coverage · Only visible repositories are included.", systemImage: "circle.lefthalf.filled")
                                .foregroundStyle(.secondary)
                        }
                        if !owner.issue.isEmpty || (!model.coverage.scanning && owner.checked < owner.total) {
                            Label("Current coverage is incomplete. Partial checks leave a gap.", systemImage: "exclamationmark.triangle")
                                .foregroundStyle(.orange)
                        }
                        capacity
                        TrendChart(report: report, fit: $fitSamples)
                        Divider()
                        WaitBreakdown(model: model, report: report)
                    }.padding(.vertical, 16)
                }
            }
            Divider()
            HStack {
                Label("Saved locally for 7 days", systemImage: "internaldrive")
                Spacer()
                Text(model.freshness)
            }.font(.callout).foregroundStyle(.secondary).padding(.vertical, 11)
        }
        .padding(.horizontal, 22).padding(.top, 17)
        .onChange(of: choice, initial: true) { _, value in model.selectHistory(value) }
        .alert("Clear saved history?", isPresented: $confirmClear) {
            Button("Cancel", role: .cancel) {}
            Button("Clear history", role: .destructive, action: model.clearHistory)
        } message: {
            Text("Delete all seven days of usage and wait observations for all owners in this profile. Live monitoring will continue.")
        }
    }

    private var capacity: some View {
        let percent = report.rated == 0 ? "—" :
            String(format: "%.1f%%", Double(report.full) * 100 / Double(report.rated))
        let current = mac ? owner.macs : owner.hosted
        let limit = mac ? owner.macLimit : owner.hostedLimit
        return HStack(spacing: 16) {
            Metric(title: "Time at or above limit", value: percent,
                   note: report.rated > 0 ? "\(duration(report.full)) of \(duration(report.rated))" :
                        limit == 0 ? "No reference set" : "Awaiting paired checks",
                   color: .orange)
            Divider()
            Metric(title: "Full periods", value: report.rated > 0 ? "\(report.episodes)" : "—",
                   note: report.episodes > 0 ? "Longest · \(duration(report.longest))" :
                        report.rated > 0 ? "No sustained hits" : "Not enough data")
            Divider()
            Metric(title: "Peak running", value: report.samples > 0 ? "\(report.peak)" : "—",
                   note: owner.checked == 0 ? "Checking now…" : limit > 0 ? "Now · \(current) / \(limit)" : "Now · \(current)")
        }
        .padding(15)
        .background(Color(nsColor: .controlBackgroundColor), in: RoundedRectangle(cornerRadius: 12))
        .help("Uses the reference saved at each check. Only time between consecutive valid samples is measured. Gaps end a full period.")
    }
}

private struct TrendChart: View {
    let report: HistoryReport
    @Binding var fit: Bool
    @State private var selected: Date?
    private var start: Int32 {
        let window = report.asOf - report.filter.hours * 3600
        guard fit, let first = report.points.first else { return window }
        return max(window, min(first.at, report.asOf - 60))
    }
    private func date(_ seconds: Int32) -> Date { Date(timeIntervalSince1970: Double(seconds)) }
    private var hit: TrendPoint? {
        guard let selected else { return nil }
        let t = Int32(selected.timeIntervalSince1970)
        guard let point = report.points.last(where: { $0.at <= t }) else { return nil }
        if point.at == t { return point }
        guard let next = report.points.first(where: { $0.at > t }), next.segment == point.segment else { return nil }
        return point
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 9) {
            HStack(spacing: 15) {
                Text("Concurrency").font(.headline)
                Label("Running", systemImage: "circle.fill").foregroundStyle(.blue)
                Label("Queued", systemImage: "circle.fill").foregroundStyle(.orange)
                Label("Limit", systemImage: "minus").foregroundStyle(.secondary)
                Spacer()
                Toggle("Fit samples", isOn: $fit).toggleStyle(.checkbox)
                    .help("Turn off to show the entire selected period")
            }.font(.callout)
            if report.points.isEmpty {
                VStack(spacing: 8) {
                    Image(systemName: "chart.xyaxis.line").font(.title)
                    Text("Waiting for a complete capacity check").font(.headline)
                    Text("Samples appear after repository discovery. Partial checks leave gaps.")
                        .foregroundStyle(.secondary)
                }.frame(maxWidth: .infinity).frame(height: 146)
            } else {
                chart.frame(height: 146)
                    .accessibilityLabel("Running and queued jobs over time")
                    .accessibilityValue("\(report.samples) complete checks, \(duration(report.monitored)) monitored. Gaps have no observations.")
            }
            HStack {
                if let point = hit {
                    Text("\(date(point.at), style: .time) · \(point.running) running · \(point.queued) queued · \(point.limit > 0 ? String(point.limit) : "No") limit")
                } else {
                    Text("\(report.samples) \(report.samples == 1 ? "check" : "checks") · \(duration(report.monitored)) observed in \(report.filter.hours)h")
                }
                Spacer()
                Text("Gaps are unobserved")
            }.font(.callout).foregroundStyle(.secondary).monospacedDigit()
        }
    }

    private var chart: some View {
        Chart {
            ForEach(report.points, id: \.at) { point in
                let when = date(point.at)
                LineMark(x: .value("Time", when), y: .value("Running", Int(point.running)),
                         series: .value("Series", "Running \(point.segment)"))
                    .foregroundStyle(.blue).interpolationMethod(.stepEnd)
                LineMark(x: .value("Time", when), y: .value("Queued", Int(point.queued)),
                         series: .value("Series", "Queued \(point.segment)"))
                    .foregroundStyle(.orange).interpolationMethod(.stepEnd)
                if point.limit > 0 {
                    LineMark(x: .value("Time", when), y: .value("Limit", Int(point.limit)),
                             series: .value("Series", "Limit \(point.segment)"))
                        .foregroundStyle(.secondary).lineStyle(StrokeStyle(lineWidth: 1.5, dash: [5, 4]))
                        .interpolationMethod(.stepEnd)
                }
                if report.points.count < 100 {
                    PointMark(x: .value("Time", when), y: .value("Running", Int(point.running)))
                        .foregroundStyle(.blue).symbolSize(18)
                    PointMark(x: .value("Time", when), y: .value("Queued", Int(point.queued)))
                        .foregroundStyle(.orange).symbolSize(18)
                }
            }
            if let selected { RuleMark(x: .value("Selected", selected)).foregroundStyle(.secondary.opacity(0.5)) }
        }
        .chartXScale(domain: date(start)...date(report.asOf))
        .chartYScale(domain: .automatic(includesZero: true))
        .chartYAxis { AxisMarks(position: .leading, values: .automatic(desiredCount: 4)) }
        .chartXSelection(value: $selected)
    }
}

private struct WaitBreakdown: View {
    let model: Monitor
    let report: HistoryReport
    private var queued: [JobRow] {
        let keys = Set(model.watchlist.filter { $0.owner == report.filter.owner }.map(\.key))
        return model.jobs.filter { keys.contains($0.repository) && $0.hosted && $0.frozen == 0 &&
            $0.status == "Queued" && (!report.filter.mac || $0.mac) }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text("Queue waits").font(.title3.bold())
                Text("Watched repositories").foregroundStyle(.secondary)
                Spacer()
                if let first = queued.map(\.since).min() {
                    Label("\(queued.count) waiting · oldest ≥ \(duration(max(0, model.sample.second - first)))", systemImage: "clock")
                        .foregroundStyle(.orange).monospacedDigit()
                } else { Text("No current waits observed").foregroundStyle(.secondary) }
            }
            if report.waits.count == 0 {
                Text("Wait statistics appear once a job moves from queued to running during monitoring.")
                    .foregroundStyle(.secondary).padding(.vertical, 10)
            } else {
                Grid(horizontalSpacing: 24, verticalSpacing: 9) {
                    GridRow {
                        Text("Repository").frame(maxWidth: .infinity, alignment: .leading)
                        Text("Starts")
                        Text("Median")
                        Text("95th percentile")
                        Text("Longest")
                    }.foregroundStyle(.secondary)
                    Divider()
                    waitRow(report.waits).bold()
                    ForEach(report.projects, id: \.project) { row in waitRow(row) }
                }.monospacedDigit()
            }
            Text("Wait times start when QueueCanary first sees a job queued, so actual waits may be longer. Interrupted and ongoing waits are excluded.")
                .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            if !queued.isEmpty {
                Divider().padding(.vertical, 3)
                Text("Still waiting").font(.headline)
                ForEach(queued.sorted { $0.since < $1.since }) { job in
                    HStack(spacing: 10) {
                        Image(systemName: "clock").foregroundStyle(.orange)
                        Text(job.project).fontWeight(.medium).lineLimit(1)
                        Text(job.name).foregroundStyle(.secondary).lineLimit(1).help(job.name)
                        Spacer()
                        Text("≥ \(duration(max(0, model.sample.second - job.since)))").monospacedDigit()
                        if let url = URL(string: job.url), !job.url.isEmpty {
                            Link(destination: url) { Image(systemName: "arrow.up.right.square") }
                                .help("Open job on GitHub")
                        }
                    }
                }
            }
        }
    }

    private func waitRow(_ row: WaitRow) -> some View {
        GridRow {
            Text(row.project).frame(maxWidth: .infinity, alignment: .leading)
            Text("\(row.count)")
            Text(duration(row.median))
            Text(duration(row.p95))
            Text(duration(row.longest))
        }
    }
}
