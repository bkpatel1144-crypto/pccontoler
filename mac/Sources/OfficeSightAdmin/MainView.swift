import AppKit
import OfficeSightCore
import SwiftUI

struct MainView: View {
    @EnvironmentObject var model: AppModel
    @EnvironmentObject var ui: UIState

    var body: some View {
        NavigationSplitView {
            SidebarView()
                .navigationSplitViewColumnWidth(min: 220, ideal: 250, max: 340)
        } detail: {
            DetailView()
        }
        .toolbar {
            ToolbarItemGroup(placement: .primaryAction) {
                Button { ui.sheet = .add } label: { Label("Add Computer", systemImage: "plus") }
                    .help("Add a computer by its address")
                Menu {
                    Button("Message everyone…") { ui.sheet = .message(nil) }
                    Button("Lock all screens") { model.everyone("lock all", { _ in Msg("lock").set("on", true) }, done: "Screens locked") }
                    Button("Unlock all screens") { model.everyone("unlock all", { _ in Msg("lock").set("on", false) }, done: "Screens unlocked") }
                    Button("Wake up computers that are off") { model.wakeAll() }
                } label: { Label("Everyone", systemImage: "person.3") }
                    .help("Do something on every computer")
                Button { ui.sheet = .reports(nil) } label: { Label("Reports", systemImage: "chart.bar.xaxis") }
                    .help("Work reports for every computer")
                Button { ui.sheet = .rules } label: { Label("Rules", systemImage: "shield") }
                    .help("Block apps, websites and USB drives")
                Button {
                    model.unseenAlerts = 0
                    ui.sheet = .alerts
                } label: {
                    Label("Alerts", systemImage: model.unseenAlerts > 0 ? "bell.badge.fill" : "bell")
                }
                .help(model.unseenAlerts > 0 ? "\(model.unseenAlerts) new alerts" : "Alerts")
            }
        }
        .navigationTitle("Office computers")
        .navigationSubtitle(model.computers.isEmpty ? "Looking for computers…" : "\(model.onlineCount) of \(model.computers.count) computers on")
    }
}

// MARK: sidebar

struct SidebarView: View {
    @EnvironmentObject var model: AppModel
    @State private var windowsOpen = true
    @State private var macsOpen = true
    @State private var phonesOpen = true
    @State private var otherOpen = false

    var body: some View {
        List(selection: $model.selection) {
            Section {
                row("All computers", "desktopcomputer", count: "\(model.onlineCount)/\(model.computers.count)").tag(SidebarItem.all)
                let windows = model.computers.filter { !$0.isMac && !$0.isAndroid }
                if !windows.isEmpty {
                    DisclosureGroup(isExpanded: $windowsOpen) {
                        ForEach(windows) { c in ComputerRow(computer: c).tag(SidebarItem.computer(c.id)) }
                    } label: {
                        row("Windows PCs", "pc", count: "\(windows.filter { $0.state == .online }.count)/\(windows.count)").tag(SidebarItem.windows)
                    }
                }
                let macs = model.computers.filter { $0.isMac }
                if !macs.isEmpty {
                    DisclosureGroup(isExpanded: $macsOpen) {
                        ForEach(macs) { c in ComputerRow(computer: c).tag(SidebarItem.computer(c.id)) }
                    } label: {
                        row("Macs", "laptopcomputer", count: "\(macs.filter { $0.state == .online }.count)/\(macs.count)").tag(SidebarItem.macs)
                    }
                }
                let phones = model.computers.filter { $0.isAndroid }
                if !phones.isEmpty {
                    DisclosureGroup(isExpanded: $phonesOpen) {
                        ForEach(phones) { c in ComputerRow(computer: c).tag(SidebarItem.computer(c.id)) }
                    } label: {
                        row("Android phones", "iphone", count: "\(phones.filter { $0.state == .online }.count)/\(phones.count)").tag(SidebarItem.phones)
                    }
                }
            }
            let groups = model.groups
            if !groups.isEmpty {
                Section("Groups") {
                    ForEach(groups, id: \.self) { g in
                        let members = model.computers.filter { $0.known.group == g }
                        DisclosureGroup {
                            ForEach(members) { c in ComputerRow(computer: c).tag(SidebarItem.computer(c.id)) }
                        } label: {
                            row(g, "tag", count: "\(members.count)").tag(SidebarItem.group(g))
                        }
                    }
                    let loose = model.computers.filter { $0.known.group.isEmpty }.count
                    if loose > 0 { row("Not in a group", "tag.slash", count: "\(loose)").tag(SidebarItem.ungrouped) }
                }
            }
            if model.showNetworks {
                Section("Networks") {
                    ForEach(model.networks, id: \.self) { n in
                        let members = model.computers.filter { $0.known.net == n }
                        DisclosureGroup {
                            ForEach(members) { c in ComputerRow(computer: c).tag(SidebarItem.computer(c.id)) }
                        } label: {
                            row(model.networkName(n), "wifi",
                                count: "\(members.filter { $0.state == .online }.count)/\(members.count)")
                                .tag(SidebarItem.network(n))
                                .contextMenu {
                                    Button("Rename Network…") { UIState.shared.sheet = .network(n) }
                                    Button("Computers on Other Wi-Fi…") { UIState.shared.sheet = .otherWifi }
                                }
                        }
                    }
                }
            }
            Section("Without OfficeSight") {
                let others = model.otherDevices
                DisclosureGroup(isExpanded: $otherOpen) {
                    ForEach(others) { d in
                        Label {
                            VStack(alignment: .leading, spacing: 1) {
                                Text(d.name.isEmpty ? d.kind : d.name).lineLimit(1)
                                Text(d.ip).font(.caption).foregroundStyle(.secondary)
                            }
                        } icon: { Image(systemName: DeviceIcons.symbol(d)) }
                        .tag(SidebarItem.device(d.ip))
                    }
                } label: {
                    row(model.lastScan == nil ? "Other devices" : "Other devices", "wifi", count: model.lastScan == nil ? "" : "\(others.count)").tag(SidebarItem.other)
                }
            }
        }
        .listStyle(.sidebar)
        .safeAreaInset(edge: .bottom) {
            VStack(alignment: .leading, spacing: 6) {
                if model.scanning {
                    ProgressView(value: model.scanProgress).progressViewStyle(.linear)
                    Text("Scanning the network…").font(.caption).foregroundStyle(.secondary)
                } else {
                    Button { model.scan() } label: { Label("Scan network", systemImage: "dot.radiowaves.left.and.right") }
                        .buttonStyle(.borderless)
                    if let d = model.lastScan {
                        Text("Last scan " + Computer.relative(d)).font(.caption).foregroundStyle(.secondary)
                    }
                }
            }
            .padding(12)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(.bar)
        }
    }

    private func row(_ title: String, _ icon: String, count: String) -> some View {
        HStack {
            Label(title, systemImage: icon)
            Spacer()
            if !count.isEmpty { Text(count).font(.caption.monospacedDigit()).foregroundStyle(.secondary) }
        }
    }
}

struct ComputerRow: View {
    @ObservedObject var computer: Computer

    var body: some View {
        HStack(spacing: 8) {
            Circle().fill(Color(nsColor: computer.dotColor)).frame(width: 8, height: 8)
            Text(computer.displayName).lineLimit(1)
        }
        .help(computer.statusText)
    }
}

enum DeviceIcons {
    static func symbol(_ d: NetDevice) -> String {
        let k = d.kind.lowercased()
        if k.contains("iphone") || k.contains("phone") || k.contains("tablet") || k.contains("android") { return "iphone" }
        if k.contains("printer") || k.contains("camera") || k.contains("router") { return "printer" }
        if k.contains("mac") { return "laptopcomputer" }
        if k.contains("windows") || k.contains("pc") || k.contains("computer") { return "pc" }
        return "questionmark.circle"
    }
}

// MARK: detail

struct DetailView: View {
    @EnvironmentObject var model: AppModel
    @EnvironmentObject var ui: UIState

    var body: some View {
        VStack(spacing: 0) {
            if let b = model.banner { BannerView(banner: b).padding([.horizontal, .top], 16) }
            switch model.selection ?? .all {
            case .other, .device:
                DevicesView()
            default:
                ComputerGrid()
            }
        }
        .animation(.easeOut(duration: 0.2), value: model.banner)
    }
}

struct BannerView: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.openWindow) private var openWindow
    let banner: Banner

    var body: some View {
        HStack(alignment: .top, spacing: 12) {
            Image(systemName: banner.urgent ? "exclamationmark.bubble.fill" : "bell.fill")
                .foregroundStyle(banner.urgent ? Color.red : Color.primary)
                .font(.title3)
            VStack(alignment: .leading, spacing: 2) {
                Text(banner.title).font(.headline)
                Text(banner.text).foregroundStyle(.secondary).textSelection(.enabled)
            }
            Spacer()
            if let id = banner.computerId, model.computer(id: id)?.state == .online {
                Button("View Screen") { openWindow(value: ViewerRef(id: id, control: false)) }
            }
            Button { model.banner = nil } label: { Image(systemName: "xmark") }
                .buttonStyle(.borderless)
                .help("Close")
        }
        .padding(14)
        .background(RoundedRectangle(cornerRadius: 12).fill(banner.urgent ? Color.red.opacity(0.1) : Color.ink.opacity(0.08)))
        .overlay(RoundedRectangle(cornerRadius: 12).strokeBorder(banner.urgent ? Color.red.opacity(0.35) : Color.ink.opacity(0.25)))
        .transition(.move(edge: .top).combined(with: .opacity))
    }
}

struct ComputerGrid: View {
    @EnvironmentObject var model: AppModel
    @EnvironmentObject var ui: UIState

    var body: some View {
        let list = model.shown
        if list.isEmpty {
            VStack(spacing: 12) {
                Image(systemName: "desktopcomputer.trianglebadge.exclamationmark").font(.system(size: 44)).foregroundStyle(.secondary)
                Text(model.computers.isEmpty ? "No computers yet" : "No computers here").font(.title2.weight(.semibold))
                Text(model.computers.isEmpty
                     ? "Install OfficeSight on the office computers with the same office password. They appear here by themselves."
                     : "Put computers in this group from their … menu.")
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
                    .frame(maxWidth: 420)
                if model.computers.isEmpty {
                    HStack {
                        Button("Add by Address…") { ui.sheet = .add }
                        Button("Get the Employee App") { NSWorkspace.shared.open(URL(string: Const.website + "/download")!) }
                    }
                }
            }
            .padding(40)
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        } else {
            ScrollView {
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 280, maximum: 420), spacing: 16)], spacing: 16) {
                    ForEach(list) { c in ComputerCard(computer: c) }
                }
                .padding(16)
            }
        }
    }
}

struct ComputerCard: View {
    @EnvironmentObject var model: AppModel
    @EnvironmentObject var ui: UIState
    @Environment(\.openWindow) private var openWindow
    @ObservedObject var computer: Computer

    private var online: Bool { computer.state == .online }
    private var selected: Bool { model.selection == .computer(computer.id) }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            screen
                .onTapGesture(count: 2) { if online { openWindow(value: ViewerRef(id: computer.id, control: false)) } }
            HStack(spacing: 8) {
                Image(systemName: computer.isMac ? "laptopcomputer" : computer.isAndroid ? "iphone" : "pc").foregroundStyle(.secondary)
                Text(computer.displayName).font(.headline).lineLimit(1)
                Spacer()
                StatusChip(computer: computer)
            }
            Text(computer.subtitle).font(.callout).foregroundStyle(.secondary).lineLimit(1).truncationMode(.tail)
            HStack(spacing: 8) {
                Button { openWindow(value: ViewerRef(id: computer.id, control: false)) } label: { Label("View", systemImage: "eye") }
                    .disabled(!online || !computer.signedIn)
                Button { openWindow(value: ViewerRef(id: computer.id, control: true)) } label: { Label("Control", systemImage: "cursorarrow.click.2") }
                    .disabled(!online || !computer.signedIn)
                Spacer()
                Menu { ComputerMenu(computer: computer) } label: { Image(systemName: "ellipsis.circle") }
                    .menuStyle(.borderlessButton)
                    .menuIndicator(.hidden)
                    .fixedSize()
                    .help("More")
            }
            .controlSize(.small)
        }
        .padding(12)
        .background(RoundedRectangle(cornerRadius: 12).fill(Color(nsColor: .controlBackgroundColor)))
        .overlay(RoundedRectangle(cornerRadius: 12).strokeBorder(selected ? Color.ink : Color(nsColor: .separatorColor), lineWidth: selected ? 2 : 1))
        .contextMenu { ComputerMenu(computer: computer) }
        .onAppear { computer.cardVisible = true; computer.poke() }
        .onDisappear { computer.cardVisible = false }
    }

    private var screen: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 8).fill(Color.black.opacity(0.85))
            if let img = computer.thumbnail, online {
                Image(nsImage: img).resizable().aspectRatio(contentMode: .fit)
            } else {
                VStack(spacing: 6) {
                    Image(systemName: placeholderIcon).font(.system(size: 28)).foregroundStyle(.white.opacity(0.6))
                    Text(placeholderText).font(.caption).foregroundStyle(.white.opacity(0.7)).multilineTextAlignment(.center)
                }
                .padding(8)
            }
        }
        .aspectRatio(16.0 / 10.0, contentMode: .fit)
        .clipShape(RoundedRectangle(cornerRadius: 8))
    }

    private var placeholderIcon: String {
        switch computer.state {
        case .online: return computer.signedIn ? (computer.screenRecordingOff ? "rectangle.slash" : "hourglass") : "person.crop.circle.badge.questionmark"
        case .wrongPassword: return "key"
        case .connecting: return "antenna.radiowaves.left.and.right"
        case .offline: return "power"
        }
    }

    private var placeholderText: String {
        switch computer.state {
        case .online:
            if !computer.signedIn { return computer.isMac ? "At the Mac login window" : "Nobody is signed in" }
            return computer.screenRecordingOff ? "Screen Recording isn't allowed on this Mac yet" : "Loading the screen…"
        case .wrongPassword: return "Different office password"
        case .connecting: return "Connecting…"
        case .offline: return "Off or not on the network"
        }
    }
}

struct StatusChip: View {
    @ObservedObject var computer: Computer

    var body: some View {
        HStack(spacing: 5) {
            Circle().fill(Color(nsColor: computer.dotColor)).frame(width: 7, height: 7)
            Text(computer.statusText).font(.caption.weight(.medium))
        }
        .padding(.horizontal, 8)
        .padding(.vertical, 3)
        .background(Capsule().fill(Color(nsColor: computer.dotColor).opacity(0.14)))
    }
}

/// The … menu and right-click menu of a computer.
struct ComputerMenu: View {
    // Menus are drawn outside the view tree, so they use the shared objects directly.
    private let model = AppModel.shared
    private let ui = UIState.shared
    @Environment(\.openWindow) private var openWindow
    @ObservedObject var computer: Computer

    var body: some View {
        let on = computer.state == .online
        let id = computer.id
        Button("Details") { ui.sheet = .details(id) }
        Divider()
        Button("View Screen") { openWindow(value: ViewerRef(id: id, control: false)) }.disabled(!on)
        Button("Take Control") { openWindow(value: ViewerRef(id: id, control: true)) }.disabled(!on)
        Button("Browse Files") { openWindow(value: FilesRef(id: id)) }.disabled(!on)
        Button("Send a Message…") { ui.sheet = .message(id) }.disabled(!on)
        Button("Open a Website…") { ui.sheet = .website(id) }.disabled(!on)
        Divider()
        Button("Today's Report") { ui.sheet = .reports(id) }.disabled(!on)
        Button("Screenshot History") { ui.sheet = .history(id) }.disabled(!on)
        Divider()
        Button("Lock Screen") { simple(Msg("lock").set("on", true), "Screen locked") }.disabled(!on)
        Button("Unlock Screen") { simple(Msg("lock").set("on", false), "Screen unlocked") }.disabled(!on)
        // Phones can't be restarted, shut down or woken from here (Android doesn't allow it without a factory-reset setup).
        if !computer.isAndroid {
        Menu("Power") {
            Button("Restart in 1 Minute…") { power("restart", "Restart \(computer.displayName)?", "The person using it gets a 1-minute warning to save their work.") }
            Button("Shut Down in 1 Minute…") { power("shutdown", "Shut down \(computer.displayName)?", "The person using it gets a 1-minute warning to save their work.") }
            Button("Cancel Restart or Shut Down") { simple(Msg("power").set("a", "cancel"), "Cancelled") }
            Button("Sign Out…") { power("logoff", "Sign out the person on \(computer.displayName)?", "Work that isn't saved may be lost.") }
        }
        .disabled(!on)
        Button("Wake Up") {
            let ok = computer.wake()
            model.show(Banner(title: ok ? "Wake-up sent to \(computer.displayName)" : "Can't wake up \(computer.displayName)",
                              text: ok ? "It takes a minute to start." : "OfficeSight doesn't know its network address yet. It must be online once with version 1.3.",
                              computerId: nil, urgent: false))
        }
        .disabled(on)
        }
        Divider()
        Button("Put in a Group…") { ui.sheet = .group(id) }
        Button("Remove from List…") {
            ui.confirm = Confirmation(title: "Remove \(computer.displayName) from the list?",
                                      message: "OfficeSight stays installed on it. It comes back if it's found on the network again.",
                                      button: "Remove", destructive: true) { model.remove(computer) }
        }
    }

    private func simple(_ m: Msg, _ done: String) {
        let name = computer.displayName
        computer.send(m) { r in
            switch r {
            case .success: model.show(Banner(title: done, text: name, computerId: nil, urgent: false)); model.log("\(done): \(name)")
            case .failure(let e): model.show(Banner(title: "\(name) didn't do that", text: e.localizedDescription, computerId: nil, urgent: false))
            }
        }
    }

    private func power(_ action: String, _ title: String, _ message: String) {
        let button: String
        switch action {
        case "restart": button = "Restart"
        case "shutdown": button = "Shut Down"
        default: button = "Sign Out"
        }
        ui.confirm = Confirmation(title: title, message: message, button: button, destructive: true) {
            simple(Msg("power").set("a", action), button == "Sign Out" ? "Signing out" : "\(button) in 1 minute")
        }
    }
}

// MARK: devices without OfficeSight

struct DevicesView: View {
    @EnvironmentObject var model: AppModel
    @EnvironmentObject var ui: UIState

    var body: some View {
        let list = model.otherDevices
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("Devices without OfficeSight").font(.title2.weight(.semibold))
                    Text(model.lastScan == nil ? "Scan the network to see phones, printers and computers that don't have OfficeSight yet."
                                               : "\(list.count) devices found " + Computer.relative(model.lastScan ?? Date()) + ".")
                        .foregroundStyle(.secondary)
                }
                Spacer()
                Button { model.scan() } label: { Label(model.scanning ? "Scanning…" : "Scan Again", systemImage: "arrow.clockwise") }
                    .disabled(model.scanning)
            }
            Table(list, selection: Binding<String?>(
                get: { if case .device(let ip) = model.selection { return ip } else { return nil } },
                set: { ip in model.selection = ip.map { SidebarItem.device($0) } ?? .other })) {
                TableColumn("Device") { d in Label(d.kind, systemImage: DeviceIcons.symbol(d)) }
                TableColumn("Name") { d in Text(d.name.isEmpty ? "—" : d.name) }
                TableColumn("Address") { d in Text(d.ip).monospacedDigit() }
                TableColumn("Network address") { d in Text(d.mac.isEmpty ? "—" : d.mac).font(.caption.monospaced()) }
            }
            if case .device(let ip) = model.selection, let d = list.first(where: { $0.ip == ip }) {
                HStack {
                    Text(d.hasAgent ? "OfficeSight is running here, with a different office password." : "Send the person who uses it the download page.")
                        .foregroundStyle(.secondary)
                    Spacer()
                    if d.hasAgent {
                        Button("Add to My List") { model.addByAddress(d.ip) }
                    } else {
                        Button("Copy Download Link") { copy(Const.website + "/download") }
                    }
                    Button("Copy Address") { copy(d.ip) }
                }
            }
        }
        .padding(16)
    }

    private func copy(_ s: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(s, forType: .string)
        model.show(Banner(title: "Copied", text: s, computerId: nil, urgent: false))
    }
}
