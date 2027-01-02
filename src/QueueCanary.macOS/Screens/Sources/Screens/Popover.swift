import SwiftUI

extension PopoverRow {
    var symbol: String {
        switch section {
        case "Waiting": "clock"
        case "Failed": "xmark.circle"
        case "Running": "play.circle"
        default: status == "Passed" ? "checkmark.circle" : status == "Running" ? "play.circle" : "minus.circle"
        }
    }
    var tint: Color {
        switch section {
        case "Waiting": .orange
        case "Failed": .red
        case "Running": .blue
        default: .secondary
        }
    }
}

/// What needs attention, and why. The shared session supplies every text.
struct CanaryPopover: View {
    let model: Monitor
    @State private var unfolded = false

    private func rows(_ section: String) -> [PopoverRow] { model.attention.filter { $0.section == section } }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            if !model.connection.live {
                HStack {
                    CanaryTitle(live: false)
                    Spacer()
                    ReplayControls(model: model)
                }.padding(.horizontal, 16).padding(.vertical, 10)
                Divider()
            }
            if !model.summary.note.isEmpty {
                Label(model.summary.note, systemImage: "exclamationmark.triangle")
                    .font(.callout).foregroundStyle(.secondary).lineLimit(2).help(model.summary.note)
                    .padding(.horizontal, 16).padding(.top, 11)
            }
            // Scroll only when a busy day outgrows the popover.
            ViewThatFits(in: .vertical) {
                list
                ScrollView { list }
            }.frame(maxHeight: 520)
            Divider()
            footer
        }
        .frame(width: 392, alignment: .topLeading)
        // Without this the popover keeps its default height and cuts rows off.
        .fixedSize(horizontal: false, vertical: true)
    }

    private var list: some View {
        VStack(alignment: .leading, spacing: 0) {
            ForEach(["Waiting", "Failed", "Running"], id: \.self) { section in
                let items = rows(section)
                if !items.isEmpty {
                    Text(section).font(.callout.weight(.medium)).foregroundStyle(.secondary)
                        .accessibilityAddTraits(.isHeader)
                        .padding(.horizontal, 16).padding(.top, 12).padding(.bottom, 2)
                    ForEach(items) { AttentionRow(model: model, row: $0) }
                }
            }
            if !model.summary.empty.isEmpty {
                Label(model.summary.empty, systemImage: "bird").foregroundStyle(.secondary)
                    .padding(.horizontal, 16).padding(.vertical, 16)
            }
            if !model.summary.folded.isEmpty {
                Divider().padding(.top, 8)
                Button { unfolded.toggle() } label: {
                    HStack(spacing: 10) {
                        Image(systemName: "chevron.right").rotationEffect(.degrees(unfolded ? 90 : 0)).frame(width: 16)
                        Text(model.summary.folded)
                        Spacer()
                    }.foregroundStyle(.secondary).padding(.horizontal, 16).padding(.vertical, 10).contentShape(Rectangle())
                }
                .buttonStyle(.plain).accessibilityValue(unfolded ? "Expanded" : "Collapsed")
                if unfolded { ForEach(rows("Folded")) { AttentionRow(model: model, row: $0) } }
            }
        }.padding(.bottom, 6).frame(maxWidth: .infinity, alignment: .leading)
    }

    private var footer: some View {
        let sample = model.sample
        let known = model.summary.macs != "Unknown"
        return HStack(spacing: 7) {
            Text("Macs")
            if known, sample.macLimit > 0, sample.macLimit <= 12 {
                HStack(spacing: 3) {
                    ForEach(0..<Int(sample.macLimit), id: \.self) { slot in
                        RoundedRectangle(cornerRadius: 2).fill(slot < sample.macRunning ? Color.blue : .secondary.opacity(0.25))
                            .frame(width: sample.macLimit > 6 ? 5 : 10, height: 9)
                    }
                }.accessibilityHidden(true)
            }
            Text(model.summary.macs).fontWeight(.semibold).fixedSize()
            Text(model.summary.total).foregroundStyle(.secondary)
            Spacer(minLength: 0)
            Button("Open window") { model.openDashboard("") }.buttonStyle(.link).fixedSize()
            Menu {
                if model.connection.live {
                    Button("Refresh", action: model.refresh).keyboardShortcut("r").disabled(model.connection.refreshing)
                    Button("Switch to demo") { model.setLive(false) }
                } else {
                    Button("Connect with gh") { model.setLive(true) }
                }
                Divider()
                Button("Quit QueueCanary", action: model.quit).keyboardShortcut("q")
            } label: { Image(systemName: "ellipsis.circle") }
                .menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize()
                .accessibilityLabel("More").help(model.freshness)
        }
        .monospacedDigit().lineLimit(1).padding(.horizontal, 16).padding(.vertical, 11)
    }
}

private struct AttentionRow: View {
    let model: Monitor
    let row: PopoverRow
    @Environment(\.openURL) private var openURL
    @Environment(\.colorScheme) private var colorScheme
    @State private var hovering = false

    // System orange is too pale to read as text on white.
    private var warning: Color { colorScheme == .dark ? .orange : Color(red: 0.68, green: 0.34, blue: 0) }

    var body: some View {
        HStack(alignment: .top, spacing: 10) {
            Image(systemName: row.symbol).foregroundStyle(row.tint).font(.system(size: 15)).frame(width: 16)
                .accessibilityLabel(row.section == "Folded" ? row.status : row.section)
            VStack(alignment: .leading, spacing: 1) {
                HStack(alignment: .firstTextBaseline, spacing: 8) {
                    Button { model.openChange(row.key) } label: {
                        Text(row.title).fontWeight(.semibold).lineLimit(1).underline(hovering).contentShape(Rectangle())
                    }
                    .buttonStyle(.plain).onHover { hovering = $0 }.help("Show “\(row.title)” in the window")
                    Spacer(minLength: 0)
                    Text(row.time).foregroundStyle(.secondary).monospacedDigit().fixedSize()
                }
                Text(row.subtitle).font(.callout).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle).help(row.subtitle)
                if !row.problem.isEmpty {
                    Label(row.problem, systemImage: "xmark.circle").foregroundStyle(.red).lineLimit(1).help(row.problem)
                }
                if !row.reason.isEmpty {
                    Text(row.reason).foregroundStyle(row.section == "Waiting" ? warning : .primary).fixedSize(horizontal: false, vertical: true).padding(.top, 6)
                }
                if !row.hint.isEmpty { Text(row.hint).foregroundStyle(.secondary) }
                if row.section == "Waiting" || row.section == "Failed", let url = URL(string: row.url), !row.url.isEmpty {
                    Button("Open on GitHub") {
                        model.seeChange(row.key)
                        openURL(url)
                    }.padding(.top, 7)
                }
            }
        }.padding(.horizontal, 16).padding(.vertical, 7)
    }
}
