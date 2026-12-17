import AppKit
import OfficeSightCore
import SwiftUI

struct ViewerRef: Hashable, Codable {
    let id: UUID
    var control: Bool
}

struct FilesRef: Hashable, Codable {
    let id: UUID
}

/// Sheets shown over the main window.
enum AdminSheet: Identifiable {
    case add
    case message(UUID?)          // nil = everyone
    case website(UUID)
    case group(UUID)
    case details(UUID)
    case reports(UUID?)
    case history(UUID)
    case rules
    case alerts
    case activity
    case password
    case device(String)
    case network(String)
    case otherWifi

    var id: String {
        switch self {
        case .add: return "add"
        case .message(let i): return "message-\(i?.uuidString ?? "all")"
        case .website(let i): return "website-\(i)"
        case .group(let i): return "group-\(i)"
        case .details(let i): return "details-\(i)"
        case .reports(let i): return "reports-\(i?.uuidString ?? "all")"
        case .history(let i): return "history-\(i)"
        case .rules: return "rules"
        case .alerts: return "alerts"
        case .activity: return "activity"
        case .password: return "password"
        case .device(let ip): return "device-\(ip)"
        case .network(let n): return "network-\(n)"
        case .otherWifi: return "other-wifi"
        }
    }
}

final class UIState: ObservableObject {
    static let shared = UIState()
    @Published var sheet: AdminSheet?
    @Published var confirm: Confirmation?
}

struct Confirmation: Identifiable {
    let id = UUID()
    let title: String
    let message: String
    let button: String
    let destructive: Bool
    let action: () -> Void
}

final class AdminDelegate: NSObject, NSApplicationDelegate {
    private var timer: Timer?

    func applicationDidFinishLaunching(_ notification: Notification) {
        AppModel.shared.start()
        // Pictures are only fetched while a window of the app can be seen.
        let t = Timer(timeInterval: 1.5, repeats: true) { _ in
            let visible = NSApp.windows.contains { $0.isVisible && !$0.isMiniaturized && $0.occlusionState.contains(.visible) }
            if AppModel.shared.appActive != visible {
                AppModel.shared.appActive = visible
                if visible { for c in AppModel.shared.computers { c.poke() } }
            }
        }
        RunLoop.main.add(t, forMode: .common)
        timer = t
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { false }
}

@main
struct OfficeSightAdminApp: App {
    @NSApplicationDelegateAdaptor(AdminDelegate.self) var delegate
    @StateObject private var model = AppModel.shared
    @StateObject private var ui = UIState.shared

    init() {
        let a = CommandLine.arguments
        if a.contains("--version") { print("OfficeSight Admin \(Const.version) (macOS)"); exit(0) }
        if let i = a.firstIndex(of: "--selftest") { SelfTest.run(Array(a[(i + 1)...])) }
    }

    var body: some Scene {
        WindowGroup("OfficeSight Admin", id: "main") {
            RootView()
                .environmentObject(model)
                .environmentObject(ui)
                .tint(Color.ink)
                .frame(minWidth: 760, minHeight: 520)
        }
        .defaultSize(width: 1180, height: 760)
        .commands {
            CommandGroup(replacing: .newItem) {
                Button("Add Computer by Address…") { ui.sheet = .add }
                    .keyboardShortcut("n")
                    .disabled(!model.hasKey)
            }
            CommandMenu("Computers") {
                Button("Message Everyone…") { ui.sheet = .message(nil) }
                    .keyboardShortcut("m", modifiers: [.command, .shift])
                Button("Lock All Screens") { model.everyone("lock all", { _ in Msg("lock").set("on", true) }, done: "Screens locked") }
                Button("Unlock All Screens") { model.everyone("unlock all", { _ in Msg("lock").set("on", false) }, done: "Screens unlocked") }
                Button("Wake Up Computers That Are Off") { model.wakeAll() }
                Divider()
                Button("Rules…") { ui.sheet = .rules }
                    .keyboardShortcut("r", modifiers: [.command, .shift])
                Button("Reports…") { ui.sheet = .reports(nil) }
                    .keyboardShortcut("e", modifiers: [.command, .shift])
                Button("Alerts…") { ui.sheet = .alerts }
                Button("Activity Log…") { ui.sheet = .activity }
                Divider()
                Button("Scan Network") { model.scan() }
                Button("Computers on Other Wi-Fi…") { ui.sheet = .otherWifi }
                    .disabled(model.scanning)
            }
            CommandGroup(replacing: .help) {
                Button("OfficeSight Setup Guide") { NSWorkspace.shared.open(URL(string: Const.website + "/setup")!) }
                Button("Download Page for Employees") { NSWorkspace.shared.open(URL(string: Const.website + "/download")!) }
            }
        }

        WindowGroup("Screen", for: ViewerRef.self) { $ref in
            if let ref = ref {
                ViewerView(ref: ref).environmentObject(model).tint(Color.ink)
            }
        }
        .defaultSize(width: 1100, height: 720)

        WindowGroup("Files", for: FilesRef.self) { $ref in
            if let ref = ref {
                FilesView(ref: ref).environmentObject(model).tint(Color.ink)
            }
        }
        .defaultSize(width: 820, height: 560)

        Settings {
            SettingsView().environmentObject(model).environmentObject(ui).tint(Color.ink)
        }
    }
}

struct RootView: View {
    @EnvironmentObject var model: AppModel
    @EnvironmentObject var ui: UIState

    var body: some View {
        Group {
            if model.hasKey { MainView() } else { FirstRunView() }
        }
        .sheet(item: $ui.sheet) { sheet in
            SheetHost(sheet: sheet)
                .environmentObject(model)
                .environmentObject(ui)
                .tint(Color.ink)
        }
        .alert(item: $ui.confirm) { c in
            Alert(title: Text(c.title), message: Text(c.message),
                  primaryButton: c.destructive ? .destructive(Text(c.button), action: c.action) : .default(Text(c.button), action: c.action),
                  secondaryButton: .cancel())
        }
    }
}

struct FirstRunView: View {
    @EnvironmentObject var model: AppModel
    @State private var password = ""
    @State private var again = ""
    @State private var error = ""
    @State private var shortWarnedFor = ""
    @State private var working = false

    var body: some View {
        VStack(spacing: 18) {
            Image(nsImage: NSApp.applicationIconImage).resizable().frame(width: 84, height: 84)
            Text("Welcome to OfficeSight").font(.largeTitle.weight(.semibold))
            Text("Create the office password. You'll type the same password on every employee computer. Anyone who knows it can see the computers, so keep it secret.")
                .multilineTextAlignment(.center)
                .foregroundStyle(.secondary)
                .frame(maxWidth: 440)
            VStack(alignment: .leading, spacing: 10) {
                SecureField("Office password (at least \(Const.minNewPasswordLength) characters)", text: $password)
                SecureField("Type it again", text: $again)
                    .onSubmit(create)
                if !error.isEmpty { Text(error).foregroundStyle(.red).font(.callout) }
            }
            .textFieldStyle(.roundedBorder)
            .frame(width: 360)
            Button(action: create) {
                Text(working ? "Creating…" : "Create Office Password").frame(minWidth: 220)
            }
            .controlSize(.large)
            .buttonStyle(.borderedProminent)
            .keyboardShortcut(.defaultAction)
            .disabled(working)
            Text("Before you install OfficeSight on employee computers, tell your employees in writing that their work computers are monitored.")
                .font(.footnote)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .frame(maxWidth: 420)
        }
        .padding(40)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private func create() {
        guard password.count >= 8 else { error = "Use at least \(Const.minNewPasswordLength) characters."; return }
        guard password == again else { error = "The two passwords are different."; return }
        // Anyone who can reach a computer can try guesses offline, so a new password must be long. An office that
        // already uses a shorter one (from an older version) may keep it after a warning: press Create again.
        if password.count < Const.minNewPasswordLength && shortWarnedFor != password {
            shortWarnedFor = password
            error = "Passwords under \(Const.minNewPasswordLength) characters can be guessed. Choose a longer one, or press Create again only if your computers already use this password."
            return
        }
        working = true
        error = ""
        let pw = password
        DispatchQueue.global().async {
            DispatchQueue.main.async {
                do { try model.createPassword(pw) } catch { self.error = error.localizedDescription }
                working = false
            }
        }
    }
}

struct SettingsView: View {
    @EnvironmentObject var model: AppModel
    @EnvironmentObject var ui: UIState

    var body: some View {
        Form {
            Toggle("Open OfficeSight Admin when I log in", isOn: Binding(get: { model.startAtLogin }, set: { model.setStartAtLogin($0) }))
            LabeledContent("Received files") {
                Button("Show in Finder") {
                    try? FileManager.default.createDirectory(at: AdminFiles.received, withIntermediateDirectories: true)
                    NSWorkspace.shared.activateFileViewerSelecting([AdminFiles.received])
                }
            }
            LabeledContent("Office password") {
                Button("Change…") { ui.sheet = .password }
                    .disabled(!model.hasKey)
            }
            LabeledContent("Version") { Text(Const.version) }
        }
        .formStyle(.grouped)
        .frame(width: 460)
        .padding(.vertical, 8)
    }
}

extension Color {
    /// OfficeSight's one accent: near-black, or a mid grey in dark mode so white button text stays readable.
    static let ink = Color(nsColor: NSColor(name: nil) { appearance in
        appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            ? NSColor(srgbRed: 0.32, green: 0.32, blue: 0.36, alpha: 1)
            : NSColor(srgbRed: 0.094, green: 0.094, blue: 0.106, alpha: 1)
    })
}
