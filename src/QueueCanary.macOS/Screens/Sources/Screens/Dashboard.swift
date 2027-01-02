import SwiftUI
import Charts

// GitHub repository names may be status labels, but cannot contain "@".
private struct ActivityScope: Equatable {
    static let prefix = "@status/"
    static func status(_ name: String) -> String { prefix + name }

    private var watched: [String: String] = [:]
    private var background: [String: String] = [:]
    private(set) var otherKeys: Set<String> = []

    init(_ projects: some Sequence<ProjectRow>, owner: String) {
        for project in projects {
            if project.watched {
                // Discovery uses owner/repository. Watched jobs use the profile's key and casing.
                watched["\(project.owner)/\(project.key)".lowercased()] = project.key
            } else if !project.preset {
                background[project.key.lowercased()] = project.key
                if project.owner == owner { otherKeys.insert(project.key) }
            }
        }
    }

    // A saved destination and a live sidebar selection must agree on which routes still exist.
    func resolve(_ scope: String) -> String {
        if scope == "@other" { return otherKeys.isEmpty ? "" : scope }
        if scope.isEmpty || scope.hasPrefix("@") { return scope }
        if scope.contains("/") {
            let key = scope.lowercased()
            return watched[key] ?? background[key] ?? ""
        }
        return watched.values.contains(scope) ? scope : ""
    }

    func includes(_ scope: String?, repository: String, status name: String) -> Bool {
        scope == nil || scope == "" || scope == repository || scope == Self.status(name)
            || (scope == "@other" && otherKeys.contains(repository))
    }
}

struct Dashboard: View {
    let model: Monitor
    private let routes: ActivityScope
    @State private var scope: String? = ""
    @State private var contributor = false
    @State private var othersExpanded = false
    @State private var runner = "All runners"
    @State private var query = ""
    @FocusState private var searching: Bool
    @State private var diagnostics = false
    @State private var settings = false
    @State private var selection: JobRow.ID?
    // One change's jobs, after opening it from the popover. Nothing in the sidebar is selected meanwhile,
    // so that picking anything there, "All jobs" included, shows that instead. The session says which change,
    // so that it can follow one whose key changes and drop one that is gone.
    private var change: String? { model.openedChange.isEmpty ? nil : model.openedChange }
    private static let changePrefix = "@change/"
    @State private var sortOrder: [KeyPathComparator<TableSlot>] = []

    init(model: Monitor) {
        self.model = model
        let routes = ActivityScope(model.projects, owner: model.sample.owner)
        self.routes = routes
        let target = model.destination.repository
        let route = model.connection.live ? routes.resolve(target) : target
        // The last place may be a change that the user has left since, or that is gone.
        let opened = !model.openedChange.isEmpty
        let repository = opened || route.hasPrefix(Self.changePrefix) || ["@find", "@diagnostics", "@settings"].contains(route) ? "" : route
        let startHistory = model.connection.live && ProcessInfo.processInfo.arguments.contains("--history")
        _scope = State(initialValue: opened ? nil : startHistory && repository.isEmpty ? "@history" : repository)
        _contributor = State(initialValue: model.connection.live && model.projects.contains {
            $0.key == repository && $0.owner != model.sample.owner
        })
        _othersExpanded = State(initialValue: repository == "@other" || model.projects.contains { $0.key == repository && !$0.watched })
    }

    private var stats: OwnerStats { contributor ? model.coverage.contributor : model.coverage.personal }
    private var live: Bool { model.connection.live }
    private var available: Bool { !live || stats.checked > 0 }
    private var sample: Snapshot { model.sample }
    private var selectedProject: ProjectRow? { model.projects.first { $0.key == scope } }
    private var title: String {
        if let change { return model.changes.first { $0.key == change }?.title ?? "Change" }
        if scope == "@other" { return "Other repositories" }
        guard let scope, !scope.isEmpty else { return "All jobs" }
        if scope.hasPrefix(ActivityScope.prefix) { return String(scope.dropFirst(ActivityScope.prefix.count)) }
        return selectedProject?.name ?? scope
    }
    // Give AppKit stable row positions. The selection and inspector always
    // track a job ID, even when its position changes during a refresh.
    private struct TableSlot: Identifiable {
        let id: Int
        let job: JobRow
    }

    private var rows: [JobRow] {
        let filtered = model.jobs.filter { job in
            if let change, job.changeKey != change { return false }
            let included = routes.includes(scope, repository: job.repository, status: job.status)
            if !query.isEmpty && ![job.name, job.workflow, job.project, job.branch, job.labels, job.result, job.changeName, job.changeTitle]
                .contains(where: { $0.localizedCaseInsensitiveContains(query) }) { return false }
            switch runner {
            case "macOS": return included && job.mac
            case "Self-hosted": return included && job.selfHosted
            case "Hosted": return included && job.hosted
            default: return included
            }
        }
        guard let first = sortOrder.first else { return filtered }
        if first.keyPath == \TableSlot.job.elapsedOrder {
            return filtered.sorted { lhs, rhs in
                let left = lhs.elapsed(sample, stale: isStale(lhs))
                let right = rhs.elapsed(sample, stale: isStale(rhs))
                return first.order == .forward ? left < right : left > right
            }
        }
        return filtered.enumerated().map { TableSlot(id: $0.offset, job: $0.element) }
            .sorted(using: sortOrder).map(\.job)
    }

    var body: some View {
        HStack(spacing: 0) {
            sidebar.frame(width: 243)
            Divider()
            if live && scope == "@history" {
                UsageHistory(model: model, contributor: $contributor)
            } else {
                currentJobs
            }
        }
        .sheet(isPresented: $diagnostics) { SessionDiagnostics(model: model) }
        .sheet(isPresented: $settings) { OwnerSettings(model: model, tab: 0) }
        .onExitCommand {
            if searching || !query.isEmpty { query = ""; searching = false }
            else { selection = nil }
        }
        .onChange(of: scope) { _, selected in
            if selected != nil { model.closeChange() }
            guard selected != "@history" else { return }
            if let project = model.projects.first(where: { $0.key == selected }) {
                contributor = live && project.owner != sample.owner
            } else { contributor = false }
        }
        .onChange(of: live) { _, _ in contributor = false }
        .onChange(of: routes) { _, current in
            // The sidebar owns the selection between popover navigation events.
            guard live, let selected = scope else { return }
            let next = current.resolve(selected)
            guard next != selected else { return }
            scope = next
            guard next == "" else { return }
            query = ""
            selection = nil
            runner = "All runners"
        }
        .onChange(of: model.destination) { _, target in
            switch target.repository {
            case "@find":
                if scope == "@history" { scope = "" }
                DispatchQueue.main.async { searching = true }
                return
            case "@settings": settings = !sample.owner.isEmpty; return
            case "@diagnostics": diagnostics = true; return
            default: break
            }
            query = ""
            if target.repository.hasPrefix(Self.changePrefix) {
                (scope, runner, selection) = (nil, "All runners", nil)
                if ProcessInfo.processInfo.arguments.contains("--smoke"), model.sample.tick == 52 {
                    // Pick "All jobs" as a click in the sidebar would.
                    DispatchQueue.main.asyncAfter(deadline: .now() + 0.10) {
                        let filtered = change != nil
                        scope = ""
                        DispatchQueue.main.asyncAfter(deadline: .now() + 0.10) {
                            if filtered && change == nil { print("PASS change filter") }
                            fflush(stdout)
                        }
                    }
                }
                return
            }
            let next = live ? routes.resolve(target.repository) : target.repository
            scope = next
            if next == "@other" || model.projects.contains(where: { $0.key == next && !$0.watched }) { othersExpanded = true }
            runner = "All runners"
            selection = nil
            if ProcessInfo.processInfo.arguments.contains("--smoke"), model.sample.tick == 1 {
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.10) { selection = rows.first?.id }
            }
        }
        .onChange(of: model.openedChange) { old, key in
            // The smoke test's push gains a pull request, which gives its change another key.
            guard ProcessInfo.processInfo.arguments.contains("--smoke"), old.contains("/push/"), key.contains("/pull/") else { return }
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.10) {
                if scope == nil, !rows.isEmpty, rows.allSatisfy({ $0.changeKey == key }) { print("PASS change followed") }
                fflush(stdout)
            }
        }
        .onAppear {
            guard ProcessInfo.processInfo.arguments.contains("--smoke") else { return }
            print("Swift dashboard \(model.sample.tick) opened on \(change != nil ? "a change" : scope == "" ? "All jobs" : scope ?? "nothing")")
            fflush(stdout)
        }
        .onChange(of: model.sample.tick) { _, tick in
            guard ProcessInfo.processInfo.arguments.contains("--smoke") else { return }
            if tick == 1, scope == "oahu", rows.count == 12 {
                ActivityScope.checkSelection()
                print("PASS project route")
                fflush(stdout)
            }
            if tick == 2, rows.count == 100, let job = rows.first(where: { $0.id == selection }),
               job.key == "mac-3", job.status == "Running", rows.first?.id != selection {
                print("PASS table selection")
            }
        }
        .onChange(of: rows.map(\.id)) { _, ids in
            if let selection, !ids.contains(selection) { self.selection = nil }
        }
    }

    private var currentJobs: some View {
        VStack(spacing: 0) {
            HStack {
                Text("Runner capacity").font(.title.bold())
                Spacer()
                SessionControls(model: model)
            }.padding(.horizontal, 22).padding(.top, 17)
            Group {
                if live { OwnerHeader(model: model, contributor: $contributor) }
                else {
                    HStack {
                        Text("\(sample.owner) · Estimated usage across owned repositories")
                        Spacer()
                        Text(model.freshness)
                    }.font(.callout).foregroundStyle(.secondary)
                }
            }.padding(.horizontal, 22).padding(.top, 6)
            HStack(spacing: 22) {
                Capacity(title: "Hosted macOS", used: live ? stats.macs : sample.macRunning, limit: live ? stats.macLimit : sample.macLimit, tint: .orange, available: available)
                Divider()
                Capacity(title: "All hosted", used: live ? stats.hosted : sample.hostedRunning, limit: live ? stats.hostedLimit : sample.hostedLimit, tint: .blue, available: available)
                Divider()
                VStack(alignment: .leading, spacing: 6) {
                    Text(available ? "\(live ? stats.queued : sample.hostedQueued) queued" : "— queued").font(.title2.bold()).monospacedDigit()
                    Text(available ? "\(live ? stats.macQueued : sample.macQueued) on macOS" : "GitHub-hosted").font(.callout).foregroundStyle(.secondary)
                }
            }.frame(height: 54).padding(15)
                .background(Color(nsColor: .controlBackgroundColor), in: RoundedRectangle(cornerRadius: 12))
                .padding(.horizontal, 21).padding(.vertical, 14)
            Group {
                if model.connection.live { LiveProjects(model: model, scope: $scope) }
                else { Activity(model: model) }
            }.padding(.horizontal, 22).padding(.bottom, 14)
            Divider()
            HStack {
                Text(title).font(.title3.bold()).lineLimit(1)
                Text("\(rows.count)").foregroundStyle(.secondary).monospacedDigit()
                if change != nil {
                    Button("Show all jobs", systemImage: "xmark.circle.fill") { scope = "" }
                        .buttonStyle(.plain).labelStyle(.iconOnly).foregroundStyle(.secondary).help("Show all jobs")
                }
                Spacer()
                HStack(spacing: 4) {
                    Image(systemName: "magnifyingglass").foregroundStyle(.secondary).accessibilityHidden(true)
                    TextField("Find jobs", text: $query).textFieldStyle(.plain).focused($searching)
                    if !query.isEmpty {
                        Button("Clear search", systemImage: "xmark.circle.fill") { query = "" }
                            .buttonStyle(.plain).labelStyle(.iconOnly)
                    }
                }.padding(5).frame(width: 155)
                    .background(Color(nsColor: .textBackgroundColor), in: RoundedRectangle(cornerRadius: 6))
                    .help("Search jobs, changes, repositories, workflows, branches, runners and results (⌘F)")
                Picker("Runner", selection: $runner) {
                    ForEach(["All runners", "macOS", "Hosted", "Self-hosted"], id: \.self) { Text($0) }
                }.labelsHidden().pickerStyle(.segmented).fixedSize()
            }.padding(.horizontal, 20).padding(.vertical, 10)
            if let project = selectedProject, project.owner != sample.owner {
                Text("\(project.owner) · Partial coverage. Other jobs may be using this owner’s capacity.")
                    .foregroundStyle(.secondary).frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, 20).padding(.bottom, 8)
            }
            ScrollViewReader { proxy in
                jobTable.id(scope).onChange(of: rows.map(\.id), initial: true) { _, ids in
                    DispatchQueue.main.async {
                        if let selection, let index = ids.firstIndex(of: selection) { proxy.scrollTo(index) }
                    }
                }
            }
            Divider()
            details
        }
    }

    private var statuses: [String] {
        let additional = ["Waiting", "Pending", "Requested", "Other"].filter { status in
            scope == ActivityScope.status(status) || model.jobs.contains { $0.status == status }
        }
        return ["Queued", "Running"] + additional + ["Completed"]
    }

    private var sidebar: some View {
        VStack(alignment: .leading, spacing: 0) {
            CanaryTitle(live: model.connection.live).padding(.horizontal, 18).padding(.vertical, 20)
            List(selection: $scope) {
                Section("Activity") {
                    if live {
                        Label("Usage history", systemImage: "chart.xyaxis.line").tag("@history")
                    }
                    Label("All jobs", systemImage: "square.grid.2x2").badge(model.jobs.count).tag("")
                    ForEach(statuses, id: \.self) { status in
                        Label(status, systemImage: status == "Queued" ? "clock" : status == "Running" ? "play.circle" : status == "Completed" ? "checkmark.circle" : "hourglass")
                            .badge(model.jobs.filter { $0.status == status }.count).tag(ActivityScope.status(status))
                            .help(statusMeaning(status))
                    }
                }
                Section(sample.owner) {
                    ForEach(model.projects.filter { $0.owner == sample.owner && $0.watched }) { project in
                        projectItem(project)
                    }
                    if !live || !routes.otherKeys.isEmpty {
                        DisclosureGroup(isExpanded: $othersExpanded) {
                            if live { Label("All other jobs", systemImage: "tray").tag("@other") }
                            ForEach(model.projects.filter { !$0.watched && $0.owner == sample.owner && ($0.running + $0.queued > 0 || $0.stale) }) { project in
                                projectItem(project)
                            }
                            if !live && !model.projects.contains(where: { !$0.watched && $0.owner == sample.owner && ($0.running + $0.queued > 0 || $0.stale) }) {
                                Text("No active jobs").foregroundStyle(.secondary).font(.callout)
                            }
                        } label: {
                            Label("Other repositories", systemImage: "folder")
                                .badge(model.projects.filter { !$0.watched && $0.owner == sample.owner }.reduce(0) { $0 + Int($1.running + $1.queued) })
                        }
                    }
                }
                ForEach(model.projects.filter { $0.owner != sample.owner && $0.watched }) { project in
                    Section(project.owner) {
                        projectItem(project)
                        Label(project.availability(sample),
                              systemImage: project.stale ? "exclamationmark.triangle" : "circle.lefthalf.filled")
                            .font(.callout).foregroundStyle(project.stale ? Color.orange : .secondary)
                            .help("This owner’s private workloads may be missing.")
                    }
                }
                if live && model.coverage.includePublic {
                    Section("Other public activity") {
                        ForEach(model.projects.filter { !$0.preset && $0.owner != sample.owner && $0.running + $0.queued > 0 }) { project in
                            projectItem(project)
                        }
                    }
                }
            }
            .listStyle(.sidebar).scrollContentBackground(.hidden)
            Spacer(minLength: 0)
            Divider()
            HStack {
                Button(model.connection.live ? "Switch to demo" : "Connect with gh",
                       systemImage: model.connection.live ? "play.rectangle" : "network") {
                    model.setLive(!model.connection.live)
                }.buttonStyle(.borderless)
                Spacer()
                Button("Session diagnostics", systemImage: "info.circle") { diagnostics = true }
                    .labelStyle(.iconOnly).buttonStyle(.borderless).help("Session diagnostics (⌘D)")
            }.padding(16)
        }.background(Color.secondary.opacity(0.045))
    }

    private func projectItem(_ project: ProjectRow) -> some View {
        Label { Text(project.name).lineLimit(1).minimumScaleFactor(0.82).truncationMode(.middle) }
              icon: { ProjectIcon(project: project) }
            .tag(project.key).help("\(project.owner) · \(project.name) · \(project.running) running, \(project.queued) queued")
    }

    private func isStale(_ job: JobRow) -> Bool {
        model.projects.contains { $0.key == job.repository && $0.stale }
    }

    private var jobTable: some View {
        let jobs = rows
        let slots = jobs.enumerated().map { TableSlot(id: $0.offset, job: $0.element) }
        let highlight = Binding<Int?>(
            get: { jobs.firstIndex { $0.id == selection } },
            set: { index in selection = index.flatMap { jobs.indices.contains($0) ? jobs[$0].id : nil } })
        return Table(slots, selection: highlight, sortOrder: $sortOrder) {
            TableColumn("Status", value: \.job.result) { slot in
                let job = slot.job
                HStack(spacing: 6) {
                    Image(systemName: job.symbol).foregroundStyle(job.tint).accessibilityHidden(true)
                    Text(job.result).lineLimit(1).help(statusMeaning(job.status))
                }
            }.width(min: 88, ideal: 92, max: 108)
            TableColumn("Job", value: \.job.name) { slot in
                let job = slot.job
                Text(job.name).fontWeight(.medium).lineLimit(1).help(job.name)
            }.width(min: 110, ideal: 180)
            TableColumn("Change", value: \.job.changeTitle) { slot in
                let job = slot.job
                (Text(job.changeName) + Text("  \(job.changeTitle)").foregroundStyle(.secondary))
                    .lineLimit(1).help("\(job.changeName) · \(job.changeTitle)")
            }.width(min: 110, ideal: 180)
            TableColumn("Repository", value: \.job.project) { slot in
                let job = slot.job
                HStack(spacing: 4) {
                    Text(job.project).lineLimit(1).truncationMode(.middle)
                    if isStale(job) {
                        Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.orange)
                            .help("Last sample \(job.frozen > 0 ? sample.second - job.frozen : sample.staleSeconds)s ago")
                    }
                }.help(job.project)
            }.width(min: 90, ideal: 135)
            TableColumn("Runner", value: \.job.runnerTitle) { slot in
                let job = slot.job
                HStack(spacing: 5) {
                    Image(systemName: job.selfHosted ? "macmini" : job.mac ? "desktopcomputer" : "terminal")
                        .foregroundStyle(.secondary)
                    Text(job.runnerTitle).lineLimit(1)
                }.help(job.labels)
            }.width(min: 100, ideal: 125)
            TableColumn("Elapsed", value: \.job.elapsedOrder) { slot in
                let job = slot.job
                Text(job.duration(sample, stale: isStale(job))).monospacedDigit().frame(maxWidth: .infinity, alignment: .trailing)
            }.width(66)
        }
        .tableStyle(.inset(alternatesRowBackgrounds: true))
        .overlay {
            if rows.isEmpty {
                if change != nil && query.isEmpty && runner == "All runners" {
                    VStack {
                        Label("No jobs loaded for this change", systemImage: "tray").font(.headline)
                        Button("Show all jobs") { scope = "" }
                    }
                } else if !query.isEmpty || runner != "All runners" {
                    VStack {
                        Label("No matching jobs", systemImage: "magnifyingglass").font(.headline)
                        Button("Clear filters") { query = ""; runner = "All runners" }
                    }
                } else if model.connection.refreshing {
                    ProgressView("Checking GitHub Actions…")
                } else if !model.connection.issue.isEmpty {
                    VStack {
                        Label("GitHub data unavailable", systemImage: "exclamationmark.triangle")
                        Text(model.connection.issue).font(.callout).foregroundStyle(.secondary)
                        Button("Retry", action: model.refresh).disabled(model.connection.refreshing)
                    }
                } else {
                    VStack {
                        Label("No jobs in this view", systemImage: "tray").font(.headline)
                        if scope != "" { Button("Show all jobs") { scope = "" } }
                        else { Text("New activity will appear here automatically.").foregroundStyle(.secondary) }
                    }
                }
            }
        }
    }

    @ViewBuilder private var details: some View {
        if let job = rows.first(where: { $0.id == selection }) {
            VStack(alignment: .leading, spacing: 5) {
                HStack {
                    Text(job.name).bold().lineLimit(1).help(job.name)
                    Text("·  \(job.workflow) #\(String(job.run))  ·  Attempt \(job.attempt)  ·  \(job.branch)").lineLimit(1).help("\(job.workflow) · \(job.branch)")
                    Spacer()
                    if !job.url.isEmpty, let url = URL(string: job.url) {
                        Button("Open on GitHub", systemImage: "arrow.up.right.square") {
                            NSWorkspace.shared.open(url)
                        }.keyboardShortcut(.return, modifiers: []).fixedSize()
                    }
                    Button("Close details", systemImage: "xmark.circle.fill") { selection = nil }
                        .buttonStyle(.plain).labelStyle(.iconOnly)
                }
                Text("\(job.project)  ·  \(job.labels)  ·  \(job.status == "Queued" ? "Waiting" : job.result) \(job.duration(sample, stale: isStale(job)))")
                    .font(.callout).foregroundStyle(.secondary).monospacedDigit().lineLimit(1)
                Text(statusMeaning(job.status)).font(.callout).foregroundStyle(.secondary)
            }.padding(.horizontal, 18).padding(.vertical, 12)
        } else {
            HStack {
                Text(model.connection.live ? "Active runs and recent completions · Select a job for details" : "Select a job for workflow and runner details")
                Spacer()
                Text(!model.connection.issue.isEmpty ? "Incomplete data" : model.connection.live && model.connection.updated == 0 ? model.freshness : "\(sample.waiting) queued across watched repositories")
            }.foregroundStyle(.secondary).font(.callout).padding(.horizontal, 18).padding(.vertical, 10)
        }
    }
}

private struct Activity: View {
    let model: Monitor
    @State private var hour = true
    @State private var mac = false
    private var points: [Reading] {
        let s = model.sample
        return model.history.filter { hour ? $0.minutesAgo <= 60 : $0.minutesAgo % 15 == 0 }
            + [Reading(minutesAgo: 0, hosted: s.hostedRunning, macs: s.macRunning, queued: s.hostedQueued, macQueued: s.macQueued)]
    }

    var body: some View {
        VStack(spacing: 12) {
            HStack(spacing: 14) {
                Text("Hosted activity").font(.headline)
                Label("Running", systemImage: "circle.fill").foregroundStyle(.blue)
                Label("Queued", systemImage: "circle.fill").foregroundStyle(.orange)
                Spacer()
                Picker("Hosted jobs", selection: $mac) {
                    Text("All hosted").tag(false)
                    Text("macOS").tag(true)
                }.frame(width: 110)
                Picker("History", selection: $hour) {
                    Text("1h").tag(true)
                    Text("24h").tag(false)
                }.pickerStyle(.segmented).frame(width: 90)
            }.font(.callout).labelsHidden()
            Chart {
                ForEach(points, id: \.minutesAgo) { point in
                    let x = -Int(point.minutesAgo)
                    let running = Int(mac ? point.macs : point.hosted)
                    let queued = Int(mac ? point.macQueued : point.queued)
                    AreaMark(x: .value("Minutes", x), y: .value("Running", running))
                        .foregroundStyle(.linearGradient(colors: [.blue.opacity(0.23), .blue.opacity(0.015)],
                                                         startPoint: .top, endPoint: .bottom))
                    LineMark(x: .value("Minutes", x), y: .value("Running", running), series: .value("Status", "Running"))
                        .foregroundStyle(.blue)
                    LineMark(x: .value("Minutes", x), y: .value("Queued", queued), series: .value("Status", "Queued"))
                        .foregroundStyle(.orange)
                }
            }
            .chartXAxis {
                AxisMarks(values: hour ? [-60,-45,-30,-15,0] : [-1440,-1080,-720,-360,0]) { value in
                    if let minute = value.as(Int.self) {
                        AxisValueLabel(centered: false, anchor: minute == 0 ? .topTrailing : minute == (hour ? -60 : -1440) ? .topLeading : .top) {
                            Text(minute == 0 ? "Now" : hour ? "\(-minute)m ago" : "\(-minute / 60)h ago")
                        }
                    }
                }
            }
            .chartYAxis { AxisMarks(position: .leading, values: .automatic(desiredCount: 4)) }
            .frame(height: 105)
        }
    }
}

private extension ActivityScope {
    static func checkSelection() {
        let owner = "fixture-owner"
        func project(_ key: String, _ watched: Bool, for login: String = "fixture-owner") -> ProjectRow {
            ProjectRow(key: key, owner: login, name: key, watched: watched, running: 1, queued: 0,
                       stale: false, observed: 1, error: "", preset: watched)
        }
        let a = project("a", true), b = project("b", true)
        let watched = ActivityScope([a, b], owner: owner)
        let running = status("Running")
        if watched.includes("Running", repository: "Running", status: "Queued"),
           !watched.includes("Running", repository: "Example", status: "Running"),
           watched.includes(running, repository: "Example", status: "Running"),
           !watched.includes(running, repository: "Running", status: "Queued") {
            print("PASS distinct status routes")
        }
        let promoted = watched.resolve("fixture-owner/b")
        if promoted == "b",
           watched.includes(promoted, repository: "b", status: "Running"),
           !watched.includes(promoted, repository: "a", status: "Running"),
           watched.resolve("fixture-owner/B") == "b",
           watched.resolve("other/b") == "",
           ActivityScope([b], owner: owner).resolve("b") == "b",
           ActivityScope([a], owner: owner).resolve("b") == "",
           watched.resolve(running) == running {
            print("PASS watchlist selection")
        }

        var disabled = b
        disabled.watched = false
        let before = ActivityScope([a, disabled, project("fixture-owner/b", false)], owner: owner)
        let renamed = ActivityScope([a, disabled, project("fixture-owner/B", false)], owner: owner)
        let mixed = ActivityScope([a, b, project("other/b", false, for: "other")], owner: owner)
        let updated = ActivityScope([a, b, project("Other/B", false, for: "Other")], owner: owner)
        let personal = renamed.resolve(before.resolve("fixture-owner/b"))
        let contributor = updated.resolve(mixed.resolve("other/b"))
        let missing = watched.resolve(contributor)
        if personal == "fixture-owner/B",
           renamed.includes(personal, repository: "fixture-owner/B", status: "Running"),
           mixed != updated, contributor == "Other/B",
           updated.includes(contributor, repository: "Other/B", status: "Running"),
           !updated.includes(contributor, repository: "b", status: "Running"),
           missing == "", watched.includes(missing, repository: "a", status: "Running") {
            print("PASS background selection")
        }

        let selected = before.resolve("@other")
        let next = watched.resolve(selected)
        let remaining = ActivityScope([a, b, project("fixture-owner/c", false)], owner: owner)
        let external = ActivityScope([a, b, project("other/c", false, for: "other")], owner: owner)
        if selected == "@other", next == "", watched.resolve("@other") == "",
           watched.includes(next, repository: "b", status: "Running"),
           ActivityScope([a, disabled], owner: owner).resolve(selected) == "",
           external.resolve(selected) == "",
           remaining.resolve(selected) == "@other",
           remaining.includes(selected, repository: "fixture-owner/c", status: "Running"),
           !remaining.includes(selected, repository: "b", status: "Running") {
            print("PASS other jobs selection")
        }
    }
}
