import SwiftUI

extension OwnerStats {
    func countText(_ scanning: Bool) -> String {
        if !issue.isEmpty { return "Partial · \(checked) checked" }
        if scanning { return "Scanning · \(checked)/\(total)" }
        return checked == total ? "\(checked) repos checked" : "Partial · \(checked)/\(total)"
    }
}

private func age(_ time: Int32, _ now: Int32) -> String {
    let delta = max(0, now - time)
    if time == 0 { return "No sample" }
    if delta < 60 { return "\(delta)s ago" }
    if delta < 3600 { return "\(delta / 60)m ago" }
    return "\(delta / 3600)h ago"
}

struct OwnerHeader: View {
    let model: Monitor
    @Binding var contributor: Bool
    @State private var showing = false

    var body: some View {
        let coverage = model.coverage
        let stats = contributor ? coverage.contributor : coverage.personal
        HStack(spacing: 12) {
            if !coverage.contributor.owner.isEmpty {
                Picker("Capacity owner", selection: $contributor) {
                    Text(coverage.personal.owner).tag(false)
                    Text(coverage.contributor.owner).tag(true)
                }.labelsHidden().fixedSize().help("Choose whose hosted usage to estimate")
            } else {
                Text(coverage.personal.owner).fontWeight(.medium)
            }
            Button {
                showing = true
            } label: {
                Label(stats.countText(coverage.scanning), systemImage: coverage.scanning ? "arrow.triangle.2.circlepath" : "list.bullet")
            }.buttonStyle(.borderless).disabled(coverage.personal.owner.isEmpty)
            if contributor {
                Text(stats.macLimit > 0 || stats.hostedLimit > 0 ? "Partial · Custom" : "Partial coverage")
            } else {
                Text(stats.macLimit == 5 && stats.hostedLimit == 20 ? "Free references" : "Custom references")
            }
            Spacer()
            Text(stats.oldest > 0 ? "Oldest · \(age(stats.oldest, model.sample.second))" : model.freshness)
                .help("Oldest successful sample in this estimate")
        }
        .lineLimit(1).font(.callout).foregroundStyle(.secondary)
        .sheet(isPresented: $showing) {
            OwnerSettings(model: model, tab: 1)
        }
    }
}

struct LimitsButton: View {
    let model: Monitor
    @State private var showing = false

    var body: some View {
        Button("Limits", systemImage: "slider.horizontal.3") { showing = true }
            .keyboardShortcut(",")
            .disabled(model.coverage.personal.owner.isEmpty)
            .sheet(isPresented: $showing) { OwnerSettings(model: model, tab: 0) }
            .onChange(of: model.connection.updated) { old, now in
                if old == 0 && now > 0 && ProcessInfo.processInfo.arguments.contains("--live-smoke") {
                    showing = true
                }
            }
    }
}

struct OwnerSettings: View {
    let model: Monitor
    @Environment(\.dismiss) private var dismiss
    @State private var tab: Int
    @State private var macs: String
    @State private var hosted: String
    @State private var secondaryMac: String
    @State private var secondaryHosted: String
    @State private var includePublic: Bool

    init(model: Monitor, tab: Int) {
        self.model = model
        let c = model.coverage
        _tab = State(initialValue: tab)
        _macs = State(initialValue: String(c.personal.macLimit))
        _hosted = State(initialValue: String(c.personal.hostedLimit))
        _secondaryMac = State(initialValue: c.contributor.macLimit > 0 ? String(c.contributor.macLimit) : "")
        _secondaryHosted = State(initialValue: c.contributor.hostedLimit > 0 ? String(c.contributor.hostedLimit) : "")
        _includePublic = State(initialValue: c.includePublic)
    }

    private func save() {
        guard let draft else { return }
        model.configure(draft)
        dismiss()
    }

    private var draft: LimitSettings? {
        guard let m = Int32(macs), let h = Int32(hosted), m > 0, m <= h, h <= 100000,
              let cm = Int32(secondaryMac.isEmpty ? "0" : secondaryMac),
              let ch = Int32(secondaryHosted.isEmpty ? "0" : secondaryHosted),
              (secondaryMac.isEmpty || cm > 0), (secondaryHosted.isEmpty || ch > 0),
              cm <= 100000, ch <= 100000, ch == 0 || cm <= ch else { return nil }
        return LimitSettings(macs: m, hosted: h, contributorMacs: cm, contributorHosted: ch, includePublic: includePublic)
    }

    var body: some View {
        VStack(spacing: 16) {
            Picker("Settings", selection: $tab) {
                Text("Concurrency limits").tag(0)
                Text("Repository coverage").tag(1)
            }.pickerStyle(.segmented).labelsHidden().frame(width: 370)
            if tab == 0 { limits } else { inventory }
            Spacer(minLength: 0)
            Divider()
            HStack {
                if tab == 0 {
                    Button("Restore defaults") {
                        macs = "5"
                        hosted = "20"
                        secondaryMac = ""
                        secondaryHosted = ""
                        includePublic = false
                    }
                }
                Spacer()
                Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
                Button("Save", action: save).disabled(draft == nil).keyboardShortcut(.defaultAction)
            }
        }.padding(22).frame(width: 550, height: 485)
        .onAppear {
            guard ProcessInfo.processInfo.arguments.contains("--live-smoke") else { return }
            macs = "8"
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.7) {
                save()
            }
        }
    }

    private func inputs(_ mac: Binding<String>, _ total: Binding<String>) -> some View {
        HStack {
            Label("Hosted macOS", systemImage: "desktopcomputer")
            TextField("Unknown", text: mac).frame(width: 78)
            Spacer()
            Text("All hosted")
            TextField("Unknown", text: total).frame(width: 78)
        }.textFieldStyle(.roundedBorder).monospacedDigit()
    }

    private var limits: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(model.coverage.personal.owner).font(.title3.bold())
            inputs($macs, $hosted)
            Text("macOS jobs count toward both limits. These values are local references and never change GitHub settings.")
                .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            if !model.coverage.contributor.owner.isEmpty {
                Divider()
                HStack {
                    Text(model.coverage.contributor.owner).font(.title3.bold())
                    Spacer()
                    Text("Partial coverage").foregroundStyle(.secondary)
                }
                inputs($secondaryMac, $secondaryHosted)
                Text("Leave either field blank when the owner’s limit is unknown.").foregroundStyle(.secondary)
                Toggle("Include this owner’s other public repositories", isOn: $includePublic)
                Text("Private activity may be missing even when all public repositories have been checked.")
                    .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            if draft == nil {
                Text("Enter whole numbers from 1 to 100,000. macOS cannot exceed the total.")
                    .foregroundStyle(.red).font(.callout)
            }
        }
    }

    private var inventory: some View {
        let c = model.coverage
        return VStack(spacing: 10) {
            HStack {
                Text(c.scanning ? "Checking repositories…" : "Background checks every 10 minutes")
                Spacer()
                Button("Check now", action: model.scanOwners)
                    .disabled(c.scanning || model.connection.updated == 0 || c.blockedUntil > model.sample.second)
            }
            List {
                ForEach([c.personal, c.contributor].filter { !$0.owner.isEmpty }, id: \.owner) { stats in
                    Section {
                        if !stats.issue.isEmpty { Text(stats.issue).foregroundStyle(.orange) }
                        ForEach(model.projects.filter { $0.owner == stats.owner && ($0.watched || !$0.preset) }) { p in
                            HStack {
                                Image(systemName: p.watched ? "eye" : "shippingbox").frame(width: 18)
                                Text(p.name).lineLimit(1)
                                Spacer()
                                if !p.error.isEmpty { Text(p.error).foregroundStyle(.orange) }
                                Text(age(p.observed, model.sample.second)).foregroundStyle(.secondary)
                            }
                        }
                    } header: {
                        Text("\(stats.owner) · \(stats.countText(c.scanning))")
                    }
                }
            }.listStyle(.inset).frame(height: 263)
            if c.remaining >= 0 {
                Text("Last API check · \(c.remaining) requests remaining · resets \(Date(timeIntervalSince1970: Double(c.reset)), style: .time)")
                    .font(.callout).foregroundStyle(.secondary)
            }
        }
    }
}
