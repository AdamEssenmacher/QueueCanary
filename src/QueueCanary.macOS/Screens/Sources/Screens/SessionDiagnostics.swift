import SwiftUI

func statusMeaning(_ status: String) -> String {
    switch status {
    case "Queued": "In GitHub’s queue. The status alone doesn’t tell us whether a runner limit was reached."
    case "Waiting": "Waiting for a deployment protection rule, such as approval or a timer."
    case "Pending": "Another run or job is using the same concurrency group."
    case "Requested": "GitHub has created the job and hasn’t queued it yet."
    case "Running": "A runner is executing this job."
    case "Completed": "The job has finished. Select it to see the result."
    default: "Unrecognized GitHub status. Excluded from running and queued totals."
    }
}

struct SessionDiagnostics: View {
    let model: Monitor
    @Environment(\.dismiss) private var dismiss

    private func time(_ timestamp: Int32) -> String {
        guard timestamp > 0 else { return "None yet" }
        return Date(timeIntervalSince1970: Double(timestamp)).formatted(date: .abbreviated, time: .standard)
    }

    var body: some View {
        let h = model.health
        VStack(alignment: .leading, spacing: 12) {
            Text("Session diagnostics").font(.title2.bold())
            Text("Since \(time(h.started)) · \(model.connection.live ? model.freshness : "Offline demo")")
                .foregroundStyle(.secondary)
            GroupBox {
                VStack(spacing: 7) {
                    LabeledContent("Last complete watchlist check", value: time(h.lastSuccess))
                    LabeledContent("GitHub CLI requests", value: "\(h.requests) · \(h.failures) failed")
                    LabeledContent("Watchlist refreshes", value: "\(h.refreshes)")
                    LabeledContent("Incomplete checks or gaps", value: "\(h.gaps)")
                    LabeledContent("Queued → finished between checks", value: "\(h.skippedStarts)")
                    LabeledContent("Queued → no longer visible", value: "\(h.disappeared)")
                }.padding(6).monospacedDigit()
            }
            Text("Request counts include owner discovery. Transition counts compare watched jobs in consecutive successful samples. Jobs that come and go entirely between checks are invisible.")
                .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            Divider()
            ForEach(["Queued", "Waiting", "Pending", "Requested"], id: \.self) { status in
                HStack(alignment: .top) {
                    Text(status).bold().frame(width: 82, alignment: .leading)
                    Text(statusMeaning(status)).fixedSize(horizontal: false, vertical: true)
                }.accessibilityElement(children: .combine)
            }
            HStack {
                Spacer()
                Button("Done") { dismiss() }.keyboardShortcut(.defaultAction)
            }
        }.padding(22).frame(width: 490)
    }
}
