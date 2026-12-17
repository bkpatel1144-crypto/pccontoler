import AppKit
import OfficeSightCore
import SwiftUI
import UniformTypeIdentifiers

struct SheetHost: View {
    @EnvironmentObject var model: AppModel
    let sheet: AdminSheet

    var body: some View {
        switch sheet {
        case .add: AddComputerSheet()
        case .message(let id): MessageSheet(target: id.flatMap { model.computer(id: $0) })
        case .website(let id): if let c = model.computer(id: id) { WebsiteSheet(computer: c) }
        case .group(let id): if let c = model.computer(id: id) { GroupSheet(computer: c) }
        case .details(let id): if let c = model.computer(id: id) { DetailsSheet(computer: c) }
        case .reports(let id): ReportsSheet(focus: id)
        case .history(let id): if let c = model.computer(id: id) { HistorySheet(computer: c) }
        case .rules: RulesSheet(policy: model.policy)
        case .alerts: AlertsSheet()
        case .activity: ActivitySheet()
        case .password: PasswordSheet()
        case .device(let ip): DeviceSheet(ip: ip)
        case .network(let n): NetworkNameSheet(net: n)
        case .otherWifi: OtherWifiSheet()
        }
    }
}

/// Title, content and a button row, the same in every sheet.
struct SheetFrame<Content: View, Buttons: View>: View {
    let title: String
    var subtitle = ""
    @ViewBuilder let content: () -> Content
    @ViewBuilder let buttons: () -> Buttons

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            VStack(alignment: .leading, spacing: 4) {
                Text(title).font(.title2.weight(.semibold))
                if !subtitle.isEmpty { Text(subtitle).foregroundStyle(.secondary) }
            }
            content()
            HStack {
                Spacer()
                buttons()
            }
        }
        .padding(22)
    }
}

struct AddComputerSheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    @State private var address = ""

    var body: some View {
        SheetFrame(title: "Add a computer by address",
                   subtitle: "Use this when a computer doesn't appear by itself, for example on another Wi-Fi network.") {
            TextField("For example 192.168.1.25", text: $address)
                .textFieldStyle(.roundedBorder)
                .onSubmit(add)
            Text("Find the address on that computer: Windows › Settings › Network › Wi-Fi › IPv4 address; Mac › System Settings › Wi-Fi › Details › IP address.")
                .font(.caption).foregroundStyle(.secondary)
        } buttons: {
            Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
            Button("Add", action: add).keyboardShortcut(.defaultAction).disabled(address.trimmingCharacters(in: .whitespaces).isEmpty)
        }
        .frame(width: 460)
    }

    private func add() {
        model.addByAddress(address)
        dismiss()
    }
}

struct MessageSheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    let target: Computer?
    @State private var text = ""

    var body: some View {
        SheetFrame(title: target.map { "Message to \($0.displayName)" } ?? "Message to everyone",
                   subtitle: "It pops up on the screen until they close it.") {
            TextEditor(text: $text)
                .font(.body)
                .frame(height: 120)
                .overlay(RoundedRectangle(cornerRadius: 6).strokeBorder(Color(nsColor: .separatorColor)))
            Text("\(text.count) / 2000").font(.caption).foregroundStyle(text.count > 2000 ? Color.red : Color.secondary)
        } buttons: {
            Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
            Button("Send", action: send).keyboardShortcut(.defaultAction)
                .disabled(text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty || text.count > 2000)
        }
        .frame(width: 480)
    }

    private func send() {
        let msg = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if let c = target {
            c.send(Msg("msg").set("text", msg)) { r in
                switch r {
                case .success: model.show(Banner(title: "Message sent", text: c.displayName, computerId: nil, urgent: false)); model.log("Message to \(c.displayName): \(msg)")
                case .failure(let e): model.show(Banner(title: "The message wasn't delivered", text: e.localizedDescription, computerId: nil, urgent: false))
                }
            }
        } else {
            model.everyone("message", { _ in Msg("msg").set("text", msg) }, done: "Message sent")
        }
        dismiss()
    }
}

struct WebsiteSheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    let computer: Computer
    @State private var url = "https://"
    @State private var error = ""

    var body: some View {
        SheetFrame(title: "Open a website on \(computer.displayName)", subtitle: "It opens in their web browser.") {
            TextField("https://", text: $url).textFieldStyle(.roundedBorder).onSubmit(open)
            if !error.isEmpty { Text(error).foregroundStyle(.red).font(.callout) }
        } buttons: {
            Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
            Button("Open", action: open).keyboardShortcut(.defaultAction)
        }
        .frame(width: 460)
    }

    private func open() {
        var t = url.trimmingCharacters(in: .whitespaces)
        if !t.lowercased().hasPrefix("http://") && !t.lowercased().hasPrefix("https://") { t = "https://" + t }
        guard let u = URL(string: t), let host = u.host, host.contains(".") || host == "localhost" else {
            error = "Type a web address like https://example.com"
            return
        }
        computer.send(Msg("open").set("url", t)) { r in
            switch r {
            case .success: model.show(Banner(title: "Website opened", text: "\(t) on \(computer.displayName)", computerId: nil, urgent: false)); model.log("Opened \(t) on \(computer.displayName)")
            case .failure(let e): model.show(Banner(title: "Couldn't open the website", text: e.localizedDescription, computerId: nil, urgent: false))
            }
        }
        dismiss()
    }
}

struct GroupSheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    let computer: Computer
    @State private var name = ""

    var body: some View {
        SheetFrame(title: "Put \(computer.displayName) in a group", subtitle: "Groups appear in the sidebar, like Reception or Lab.") {
            TextField("Group name", text: $name).textFieldStyle(.roundedBorder).onSubmit(save)
            if !model.groups.isEmpty {
                HStack {
                    ForEach(model.groups, id: \.self) { g in Button(g) { name = g } }
                }
            }
        } buttons: {
            if !computer.known.group.isEmpty { Button("Remove from Group") { model.setGroup(computer, ""); dismiss() } }
            Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
            Button("Save", action: save).keyboardShortcut(.defaultAction)
        }
        .frame(width: 460)
        .onAppear { name = computer.known.group }
    }

    private func save() {
        model.setGroup(computer, String(name.prefix(40)))
        dismiss()
    }
}

/// Label / value rows.
struct Facts: View {
    let rows: [(String, String)]

    var body: some View {
        Grid(alignment: .leading, horizontalSpacing: 16, verticalSpacing: 8) {
            ForEach(Array(rows.enumerated()), id: \.offset) { _, r in
                GridRow {
                    Text(r.0).foregroundStyle(.secondary).gridColumnAlignment(.trailing)
                    Text(r.1.isEmpty ? "—" : r.1).textSelection(.enabled)
                }
            }
        }
    }
}

struct DetailsSheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    @ObservedObject var computer: Computer
    @State private var rows: [(String, String)] = []
    @State private var loading = true
    @State private var note = ""

    var body: some View {
        SheetFrame(title: computer.displayName, subtitle: computer.statusText) {
            if loading { ProgressView().frame(maxWidth: .infinity) } else { Facts(rows: rows) }
            if !note.isEmpty { Text(note).font(.callout).foregroundStyle(.secondary) }
        } buttons: {
            Button("Copy") {
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(rows.map { "\($0.0): \($0.1)" }.joined(separator: "\n"), forType: .string)
            }
            if computer.state != .online { Button("Wake Up") { _ = computer.wake(); dismiss() }.disabled(!WakeOnLan.isValid(computer.known.mac)) }
            Button("Close") { dismiss() }.keyboardShortcut(.defaultAction)
        }
        .frame(width: 500)
        .onAppear(perform: load)
    }

    private func basic() -> [(String, String)] {
        [("Computer", computer.displayName), ("System", computer.isMac ? "Mac" : computer.isAndroid ? "Android" : "Windows"), ("Address", computer.address),
         ("Network", computer.known.net.isEmpty ? "" : model.networkName(computer.known.net) + " · " + NetInfo.range(computer.known.net) + (computer.isCallback ? " (connects to this Mac)" : "")),
         ("Network address", computer.known.mac), ("Group", computer.known.group),
         ("Last seen", computer.known.lastSeen.map { $0.formatted(date: .abbreviated, time: .shortened) } ?? "")]
    }

    private func load() {
        guard computer.state == .online else {
            rows = basic()
            loading = false
            note = "This computer is off. These details are from the last time it was on."
            return
        }
        computer.send(Msg("info"), timeout: 30) { r in
            loading = false
            switch r {
            case .success(let m):
                let hours = m.int("uptimeMin") / 60
                rows = [
                    ("Computer", m.get("machine") ?? computer.displayName),
                    ("Signed in", m.get("user") ?? ""),
                    ("System", [m.get("os") ?? "", m.get("osBuild").map { "(\($0))" } ?? ""].joined(separator: " ")),
                    ("Model", m.get("model") ?? ""),
                    ("Processor", "\(m.get("cpu") ?? "") · \(m.int("cores")) cores"),
                    ("Memory", "\(Int((Double(m.int("ramMB")) / 1024).rounded())) GB"),
                    ("Disk", "\(m.int("diskFreeGB")) GB free of \(m.int("diskGB")) GB"),
                    ("Addresses", (m.get("ips") ?? "").replacingOccurrences(of: ",", with: ", ")),
                    ("Network address", (m.get("macs") ?? "").replacingOccurrences(of: ",", with: ", ")),
                    ("Battery", m.int("battery", -1) < 0 ? "No battery" : "\(m.int("battery"))%"),
                    ("Switched on", hours >= 48 ? "\(hours / 24) days ago" : (hours >= 1 ? "\(hours) hours ago" : "\(m.int("uptimeMin")) minutes ago")),
                    ("OfficeSight", m.get("v") ?? ""),
                ]
            case .failure(let e):
                rows = basic()
                note = (e as? RemoteError)?.message.hasPrefix("Unknown command") == true
                    ? "This computer needs OfficeSight 1.3 to show its details." : e.localizedDescription
            }
        }
    }
}

// MARK: reports

struct ReportRow: Identifiable {
    var id: UUID { computer.id }
    let computer: Computer
    let report: DayReport?
    let error: String
}

struct ReportsSheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    let focus: UUID?
    @State private var day = Date()
    @State private var rows: [ReportRow] = []
    @State private var loading = false
    @State private var selected: UUID?

    var body: some View {
        SheetFrame(title: "Work reports", subtitle: "Working time is when someone used the keyboard or mouse in the last minute.") {
            HStack {
                DatePicker("Day", selection: $day, in: ...Date(), displayedComponents: .date)
                    .datePickerStyle(.field)
                    .fixedSize()
                if loading { ProgressView().controlSize(.small) }
                Spacer()
            }
            Table(rows, selection: $selected) {
                TableColumn("Computer") { r in Text(r.computer.displayName) }
                TableColumn("Arrived") { r in Text(r.report?.first ?? "—") }.width(60)
                TableColumn("Left") { r in Text(r.report?.last ?? "—") }.width(60)
                TableColumn("Working") { r in Text(r.report.map { DayReport.formatMinutes($0.activeMinutes) } ?? "—") }.width(70)
                TableColumn("Idle") { r in Text(r.report.map { DayReport.formatMinutes($0.idleMinutes) } ?? "—") }.width(60)
                TableColumn("Top app") { r in Text(r.report?.apps.first?.0 ?? (r.error.isEmpty ? "—" : r.error)).foregroundStyle(r.error.isEmpty ? Color.primary : Color.secondary) }
                TableColumn("Top page") { r in Text(r.report?.sites.first?.0 ?? "—") }
            }
            .frame(height: 220)
            if let id = selected, let r = rows.first(where: { $0.id == id }), let rep = r.report {
                ReportDetail(name: r.computer.displayName, report: rep)
            } else {
                Text("Select a computer to see its day hour by hour.").foregroundStyle(.secondary).font(.callout)
            }
        } buttons: {
            Button("Export for Excel…", action: export).disabled(rows.allSatisfy { $0.report == nil })
            Button("Close") { dismiss() }.keyboardShortcut(.defaultAction)
        }
        .frame(width: 860, height: 640)
        .onAppear { selected = focus; load() }
        .onChange(of: day) { _ in load() }
    }

    private var dayText: String {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "yyyy-MM-dd"
        return f.string(from: day)
    }

    private func load() {
        let list = model.computers.filter { $0.state == .online }
        rows = list.map { ReportRow(computer: $0, report: nil, error: "Loading…") }
        loading = !list.isEmpty
        var left = list.count
        let d = dayText
        for c in list {
            c.send(Msg("report").set("date", d), timeout: 30) { r in
                left -= 1
                if left == 0 { loading = false }
                guard let i = rows.firstIndex(where: { $0.computer === c }) else { return }
                switch r {
                case .success(let m): rows[i] = ReportRow(computer: c, report: DayReport.fromMsg(m), error: "")
                case .failure(let e): rows[i] = ReportRow(computer: c, report: nil, error: e.localizedDescription)
                }
            }
        }
    }

    private func export() {
        let p = NSSavePanel()
        p.nameFieldStringValue = "OfficeSight report \(dayText).csv"
        p.allowedContentTypes = [.commaSeparatedText]
        guard p.runModal() == .OK, let url = p.url else { return }
        func q(_ s: String) -> String { "\"" + s.replacingOccurrences(of: "\"", with: "\"\"") + "\"" }
        var lines = ["Computer,Date,Arrived,Left,Working minutes,Idle minutes,Top app,Top page"]
        for r in rows {
            guard let rep = r.report else { continue }
            lines.append([q(r.computer.displayName), dayText, rep.first, rep.last, "\(rep.activeMinutes)", "\(rep.idleMinutes)",
                          q(rep.apps.first?.0 ?? ""), q(rep.sites.first?.0 ?? "")].joined(separator: ","))
        }
        try? ("\u{FEFF}" + lines.joined(separator: "\r\n") + "\r\n").write(to: url, atomically: true, encoding: .utf8)
    }
}

struct ReportDetail: View {
    let name: String
    let report: DayReport

    var body: some View {
        HStack(alignment: .top, spacing: 24) {
            VStack(alignment: .leading, spacing: 6) {
                Text("\(name) · hour by hour").font(.headline)
                HStack(alignment: .bottom, spacing: 3) {
                    ForEach(0..<24, id: \.self) { h in
                        VStack(spacing: 2) {
                            RoundedRectangle(cornerRadius: 2)
                                .fill(report.hours[h] > 0 ? Color.ink : Color.secondary.opacity(0.15))
                                .frame(width: 12, height: max(2, CGFloat(report.hours[h]) * 1.4))
                            Text(h % 3 == 0 ? "\(h)" : " ").font(.system(size: 9)).foregroundStyle(.secondary)
                        }
                        .help("\(h):00 – \(report.hours[h]) minutes working")
                    }
                }
                .frame(height: 104, alignment: .bottom)
            }
            list("Apps", report.apps)
            list("Web pages", report.sites)
        }
    }

    private func list(_ title: String, _ items: [(String, Int)]) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title).font(.headline)
            if items.isEmpty { Text("—").foregroundStyle(.secondary) }
            ForEach(Array(items.prefix(6).enumerated()), id: \.offset) { _, it in
                HStack {
                    Text(it.0).lineLimit(1)
                    Spacer()
                    Text(DayReport.formatMinutes(it.1)).foregroundStyle(.secondary).monospacedDigit()
                }
                .font(.callout)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }
}

// MARK: screenshot history

struct HistorySheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    let computer: Computer
    @State private var day = Date()
    @State private var names: [String] = []
    @State private var images: [String: NSImage] = [:]
    @State private var big: String?
    @State private var message = ""

    var body: some View {
        SheetFrame(title: "Screenshot history · \(computer.displayName)", subtitle: "Small pictures saved every few minutes. Set how often in Rules.") {
            HStack {
                DatePicker("Day", selection: $day, in: ...Date(), displayedComponents: .date).datePickerStyle(.field).fixedSize()
                Spacer()
                Text(message).foregroundStyle(.secondary)
            }
            if let b = big, let img = images[b] {
                VStack {
                    Image(nsImage: img).resizable().aspectRatio(contentMode: .fit).frame(maxHeight: 420)
                    HStack {
                        Button { step(-1) } label: { Image(systemName: "chevron.left") }.keyboardShortcut(.leftArrow, modifiers: [])
                        Text(label(b)).monospacedDigit()
                        Button { step(1) } label: { Image(systemName: "chevron.right") }.keyboardShortcut(.rightArrow, modifiers: [])
                        Spacer()
                        Button("Back to All") { big = nil }
                    }
                }
            } else {
                ScrollView {
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 150), spacing: 10)], spacing: 10) {
                        ForEach(names, id: \.self) { n in
                            VStack(spacing: 4) {
                                ZStack {
                                    Rectangle().fill(Color.black.opacity(0.08))
                                    if let img = images[n] { Image(nsImage: img).resizable().aspectRatio(contentMode: .fit) } else { ProgressView().controlSize(.small) }
                                }
                                .aspectRatio(16.0 / 10.0, contentMode: .fit)
                                .clipShape(RoundedRectangle(cornerRadius: 6))
                                Text(label(n)).font(.caption).monospacedDigit()
                            }
                            .onTapGesture { big = n }
                            .onAppear { fetch(n) }
                        }
                    }
                }
                .frame(height: 440)
            }
        } buttons: {
            Button("Close") { dismiss() }.keyboardShortcut(.defaultAction)
        }
        .frame(width: 820)
        .onAppear(perform: load)
        .onChange(of: day) { _ in load() }
    }

    private var dayText: String {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "yyyy-MM-dd"
        return f.string(from: day)
    }

    private func label(_ n: String) -> String {
        n.count == 6 ? "\(n.prefix(2)):\(n.dropFirst(2).prefix(2))" : n
    }

    private func load() {
        names = []
        images = [:]
        big = nil
        message = "Loading…"
        computer.send(Msg("shots").set("date", dayText)) { r in
            switch r {
            case .success(let m):
                names = String(decoding: m.body, as: UTF8.self).components(separatedBy: "\n").filter { !$0.isEmpty }
                message = names.isEmpty ? "No screenshots on this day" : "\(names.count) screenshots"
            case .failure(let e):
                message = e.localizedDescription
            }
        }
    }

    private func fetch(_ n: String) {
        guard images[n] == nil else { return }
        let d = dayText
        computer.send(Msg("shot").set("date", d).set("name", n), timeout: 30) { r in
            if case .success(let m) = r, d == dayText, let img = NSImage(data: m.body) { images[n] = img }
        }
    }

    private func step(_ by: Int) {
        guard let b = big, let i = names.firstIndex(of: b) else { return }
        let j = i + by
        guard j >= 0, j < names.count else { return }
        fetch(names[j])
        big = names[j]
    }
}

// MARK: rules

struct RulesSheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    @State private var apps: String
    @State private var sites: String
    @State private var usb: Bool
    @State private var shotMinutes: Int
    @State private var keepDays: Int
    @State private var hoursOn: Bool
    @State private var from: String
    @State private var to: String
    @State private var days: Set<Int>
    @State private var error = ""

    static let quickSets: [(String, [String])] = [
        ("Social media", ["facebook.com", "instagram.com", "x.com", "twitter.com", "tiktok.com", "snapchat.com", "reddit.com"]),
        ("Video", ["youtube.com", "netflix.com", "primevideo.com", "hotstar.com", "twitch.tv"]),
        ("Shopping", ["amazon.in", "amazon.com", "flipkart.com", "myntra.com", "meesho.com"]),
        ("Games", ["poki.com", "miniclip.com", "crazygames.com"]),
    ]

    init(policy p: Policy) {
        _apps = State(initialValue: p.blockedApps.joined(separator: "\n"))
        _sites = State(initialValue: p.blockedSites.joined(separator: "\n"))
        _usb = State(initialValue: p.blockUsb)
        _shotMinutes = State(initialValue: p.shotMinutes)
        _keepDays = State(initialValue: p.keepDays)
        _hoursOn = State(initialValue: p.hoursOn)
        _from = State(initialValue: p.from)
        _to = State(initialValue: p.to)
        _days = State(initialValue: Set(p.days))
    }

    var body: some View {
        SheetFrame(title: "Rules for every computer", subtitle: "Computers keep these rules even when this app is closed. Computers that are off get them when they start.") {
            HStack(alignment: .top, spacing: 18) {
                VStack(alignment: .leading, spacing: 6) {
                    Text("Block apps").font(.headline)
                    Text("One per line. Windows: the program name, like chrome or whatsapp. Mac: the app name, like Safari or WhatsApp.")
                        .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    TextEditor(text: $apps).font(.body.monospaced()).frame(height: 130)
                        .overlay(RoundedRectangle(cornerRadius: 6).strokeBorder(Color(nsColor: .separatorColor)))
                }
                VStack(alignment: .leading, spacing: 6) {
                    Text("Block websites").font(.headline)
                    Text("One per line, like youtube.com. Works in every browser.").font(.caption).foregroundStyle(.secondary)
                    TextEditor(text: $sites).font(.body.monospaced()).frame(height: 130)
                        .overlay(RoundedRectangle(cornerRadius: 6).strokeBorder(Color(nsColor: .separatorColor)))
                    HStack(spacing: 6) {
                        Text("Add:").font(.caption).foregroundStyle(.secondary)
                        ForEach(RulesSheet.quickSets, id: \.0) { set in
                            Button(set.0) { addSites(set.1) }.controlSize(.small)
                        }
                    }
                }
            }
            Divider()
            Toggle("Block USB drives (phones still charge)", isOn: $usb)
            HStack(spacing: 24) {
                Stepper(shotMinutes == 0 ? "Screenshots: off" : "Screenshot every \(shotMinutes) min", value: $shotMinutes, in: 0...60, step: shotMinutes < 5 ? 1 : 5)
                Stepper("Keep screenshots \(keepDays) days", value: $keepDays, in: 1...90)
            }
            Divider()
            Toggle("Block apps and websites only in work hours", isOn: $hoursOn)
            HStack(spacing: 10) {
                TextField("09:00", text: $from).frame(width: 64).textFieldStyle(.roundedBorder)
                Text("to")
                TextField("18:00", text: $to).frame(width: 64).textFieldStyle(.roundedBorder)
                ForEach(1...7, id: \.self) { d in
                    Toggle(RulesSheet.dayName(d), isOn: Binding(get: { days.contains(d) }, set: { on in if on { days.insert(d) } else { days.remove(d) } }))
                        .toggleStyle(.button)
                        .controlSize(.small)
                }
            }
            .disabled(!hoursOn)
            if !error.isEmpty { Text(error).foregroundStyle(.red).font(.callout) }
        } buttons: {
            Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
            Button("Save and Send", action: save).keyboardShortcut(.defaultAction)
        }
        .frame(width: 760)
    }

    static func dayName(_ d: Int) -> String { ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"][max(0, min(6, d - 1))] }

    private func addSites(_ list: [String]) {
        var current = Policy.splitSites(sites)
        for s in list where !current.contains(s) { current.append(s) }
        sites = current.joined(separator: "\n")
    }

    private func save() {
        let okTime = { (s: String) in s.range(of: "^([01]?\\d|2[0-3]):[0-5]\\d$", options: .regularExpression) != nil }
        if hoursOn {
            guard okTime(from), okTime(to) else { error = "Type work hours like 09:00 and 18:00."; return }
            guard !days.isEmpty else { error = "Pick at least one day."; return }
            guard Policy.cleanTime(from, "09:00") != Policy.cleanTime(to, "18:00") else { error = "Start and end can't be the same time."; return }
        }
        var p = Policy()
        p.blockedApps = Policy.splitApps(apps)
        p.blockedSites = Policy.splitSites(sites)
        p.blockUsb = usb
        p.shotMinutes = shotMinutes
        p.keepDays = keepDays
        p.hoursOn = hoursOn
        p.from = Policy.cleanTime(from, "09:00")
        p.to = Policy.cleanTime(to, "18:00")
        p.days = days.sorted()
        model.saveRules(p)
        dismiss()
    }
}

// MARK: alerts, activity, password, device

struct AlertsSheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        SheetFrame(title: "Alerts", subtitle: "Blocked apps that were opened, USB drives that were blocked, and OfficeSight being stopped on a Mac.") {
            if model.alerts.isEmpty {
                Text("No alerts yet.").foregroundStyle(.secondary).frame(maxWidth: .infinity, minHeight: 200)
            } else {
                Table(model.alerts) {
                    TableColumn("Time") { a in Text(AlertsSheet.when(a.time)) }.width(min: 110, ideal: 120)
                    TableColumn("Computer") { a in Text(a.computer) }.width(min: 110, ideal: 150)
                    TableColumn("What happened") { a in Text(a.text).help(a.text) }
                }
                .frame(height: 320)
            }
        } buttons: {
            Button("Clear List") { model.alerts.removeAll() }.disabled(model.alerts.isEmpty)
            Button("Close") { dismiss() }.keyboardShortcut(.defaultAction)
        }
        .frame(width: 680)
        .onAppear { model.unseenAlerts = 0 }
    }

    static func when(_ d: Date) -> String {
        let t = d.formatted(date: .omitted, time: .shortened)
        return Calendar.current.isDateInToday(d) ? "Today, \(t)" : d.formatted(.dateTime.day().month(.abbreviated)) + ", \(t)"
    }
}

struct ActivitySheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    @State private var lines: [String] = []

    var body: some View {
        SheetFrame(title: "Activity log", subtitle: "Everything done from this admin app, newest first. Each computer also keeps its own log.") {
            List(Array(lines.enumerated()), id: \.offset) { _, l in Text(l).font(.callout.monospaced()).textSelection(.enabled) }
                .frame(height: 360)
        } buttons: {
            Button("Show in Finder") { NSWorkspace.shared.activateFileViewerSelecting([AdminFiles.activity]) }
            Button("Close") { dismiss() }.keyboardShortcut(.defaultAction)
        }
        .frame(width: 720)
        .onAppear { lines = model.activityLines() }
    }
}

struct PasswordSheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    @State private var current = ""
    @State private var new = ""
    @State private var again = ""
    @State private var error = ""

    var body: some View {
        SheetFrame(title: "Change the office password",
                   subtitle: "Then open OfficeSight on every employee computer and choose Change password, with the same new password.") {
            SecureField("Current office password", text: $current)
            SecureField("New office password (at least \(Const.minNewPasswordLength) characters)", text: $new)
            SecureField("Type the new password again", text: $again).onSubmit(save)
            if !error.isEmpty { Text(error).foregroundStyle(.red).font(.callout) }
        } buttons: {
            Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
            Button("Change Password", action: save).keyboardShortcut(.defaultAction)
        }
        .textFieldStyle(.roundedBorder)
        .frame(width: 460)
    }

    private func save() {
        guard new.count >= Const.minNewPasswordLength else { error = "Use at least \(Const.minNewPasswordLength) characters."; return }
        guard new == again else { error = "The two new passwords are different."; return }
        do {
            try model.changePassword(current: current, new: new)
            model.show(Banner(title: "Office password changed", text: "Change it on every employee computer too.", computerId: nil, urgent: false))
            dismiss()
        } catch {
            self.error = error.localizedDescription
        }
    }
}

struct DeviceSheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    let ip: String

    var body: some View {
        let d = model.devices.first { $0.ip == ip }
        SheetFrame(title: d.map { $0.name.isEmpty ? $0.kind : $0.name } ?? ip) {
            if let d = d {
                Facts(rows: [("Kind", d.kind), ("Address", d.ip), ("Network address", d.mac), ("Name", d.name),
                             ("Open ports", d.ports.map(String.init).joined(separator: ", "))])
            }
        } buttons: {
            if d?.hasAgent == true { Button("Add to My List") { model.addByAddress(ip); dismiss() } }
            Button("Close") { dismiss() }.keyboardShortcut(.defaultAction)
        }
        .frame(width: 440)
    }
}

struct NetworkNameSheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    let net: String
    @State private var name = ""

    var body: some View {
        SheetFrame(title: "Name this network",
                   subtitle: "For example Reception Wi-Fi or Lab Wi-Fi. Its computers use addresses \(NetInfo.range(net)). Leave it empty for the automatic name.") {
            TextField("Network name", text: $name).textFieldStyle(.roundedBorder).onSubmit(save)
        } buttons: {
            Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction)
            Button("Save", action: save).keyboardShortcut(.defaultAction)
        }
        .frame(width: 460)
        .onAppear { name = model.networkNames[net] ?? "" }
    }

    private func save() {
        model.renameNetwork(net, to: name)
        dismiss()
    }
}

/// How computers on another Wi-Fi (behind another router) reach this Mac.
struct OtherWifiSheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        let addresses = NetInfo.ownAddresses()
        let ready = model.callbacks?.isListening == true
        SheetFrame(title: "Computers on other Wi-Fi networks",
                   subtitle: "Computers on the same Wi-Fi as this Mac appear by themselves. A computer on a different Wi-Fi (another router) can't be reached from here, so it connects to this Mac instead.") {
            VStack(alignment: .leading, spacing: 10) {
                Text(addresses.isEmpty ? "This Mac isn't on a network right now." : "This Mac's address: " + addresses.joined(separator: "  or  "))
                    .font(.headline).textSelection(.enabled)
                Label(ready ? "Ready: new computers on other Wi-Fi can connect to this Mac for the next 30 minutes (open this again for more time). Computers already added can always connect." : "Not ready: " + (model.callbacks?.problemText.isEmpty == false ? model.callbacks!.problemText : "starting…"),
                      systemImage: ready ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
                    .foregroundStyle(ready ? Color.green : Color.orange)
                Text("1. Use this admin app on the main Wi-Fi: the one from the router the internet comes into. Computers on the other routers can reach that one.")
                Text("2. On each computer on another Wi-Fi, open OfficeSight setup › Other Wi-Fi… (on a Mac: OfficeSight Agent › Other Wi-Fi…) and type this Mac's address.")
                Text("3. If macOS asks whether OfficeSight Admin may accept incoming connections, choose Allow.")
                Text("Tip: in your router, reserve this Mac's address so it never changes. Easiest of all: set the extra routers to Access point mode. Then every Wi-Fi is one network and nothing needs typing.")
                    .foregroundStyle(.secondary)
            }
            .fixedSize(horizontal: false, vertical: true)
            .onAppear { model.callbacks?.acceptNewComputers(for: 30 * 60) }
        } buttons: {
            if !addresses.isEmpty {
                Button("Copy Address") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(addresses[0], forType: .string)
                }
            }
            Button("Close") { dismiss() }.keyboardShortcut(.defaultAction)
        }
        .frame(width: 520)
    }
}
