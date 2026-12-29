import SwiftUI

struct MonitorScreen: View {
    let model: Monitor
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    private let smoke = ProcessInfo.processInfo.arguments.contains("--smoke")
    private var sample: Snapshot { model.sample }

    var body: some View {
        VStack(alignment: .leading, spacing: model.expanded ? 22 : 14) {
            HStack {
                Image(systemName: "bird.fill")
                    .foregroundStyle(.orange)
                Text(model.expanded ? "Runner capacity" : "QueueCanary")
                Spacer()
                Text("DEMO")
                    .font(.caption.bold()).tracking(0.8)
                    .padding(.horizontal, 7).padding(.vertical, 3)
                    .background(.quaternary, in: Capsule())
            }
            .font(model.expanded ? .title.bold() : .headline)

            if model.expanded {
                Text("Simulated GitHub Actions jobs. macOS jobs also count toward the hosted total.")
                    .foregroundStyle(.secondary)
            }

            capacity("macOS", busy: sample.macRunning, limit: sample.macLimit, color: .orange)
            capacity("All hosted", busy: sample.macRunning + sample.otherRunning,
                     limit: sample.hostedLimit, color: .accentColor)

            HStack {
                Label("\(sample.waiting) queued", systemImage: "clock")
                    .monospacedDigit()
                Spacer()
                Text("Sample \(sample.tick + 1)").foregroundStyle(.secondary)
            }

            if model.expanded { Spacer(minLength: 0) }
            Divider()
            HStack {
                Button("Next sample", action: model.advance)
                Spacer()
                if !model.expanded {
                    Button("Dashboard", action: model.openDashboard)
                        .buttonStyle(.borderedProminent)
                }
                Button("Quit", action: model.quit).keyboardShortcut("q")
            }
        }
        .padding(model.expanded ? 26 : 18)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .animation(reduceMotion || smoke ? nil : .easeInOut(duration: 0.25), value: sample)
        .onChange(of: sample.tick, initial: true) { _, tick in
            guard smoke else { return }
            print("Swift \(model.expanded ? "dashboard" : "popover") \(tick)")
            fflush(stdout)
            if tick == 0 {
                if model.expanded { model.advance() }
                else { model.openDashboard() }
            }
        }
    }

    private func capacity(_ title: String, busy: Int32, limit: Int32, color: Color) -> some View {
        VStack(spacing: 8) {
            HStack {
                Text(title)
                Spacer()
                Text("\(busy) / \(limit)").monospacedDigit()
            }
            .font(.body.weight(.medium))
            HStack(spacing: 3) {
                ForEach(0..<Int(limit), id: \.self) { slot in
                    RoundedRectangle(cornerRadius: 3)
                        .fill(slot < busy ? color : Color.secondary.opacity(0.18))
                }
            }
            .frame(height: model.expanded ? 14 : 9)
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(title)
        .accessibilityValue("\(busy) of \(limit) running")
    }
}
