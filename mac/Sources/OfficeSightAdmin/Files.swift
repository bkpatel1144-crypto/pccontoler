import AppKit
import OfficeSightCore
import SwiftUI
import UniformTypeIdentifiers

struct RemoteItem: Identifiable, Hashable {
    var id: String { name }
    let name: String
    let isDir: Bool
    let size: Int64
    let modified: Date?
}

struct Transfer: Identifiable {
    let id = UUID()
    let name: String
    let upload: Bool
    var done: Int64 = 0
    var total: Int64 = 0
    var error = ""
    var finished = false
}

final class FilesSession: ObservableObject {
    let computer: Computer
    @Published var path = ""
    @Published var items: [RemoteItem] = []
    @Published var loading = false
    @Published var error = ""
    @Published var desktop = ""
    @Published var transfers: [Transfer] = []

    init(computer: Computer) { self.computer = computer }

    var title: String { path.isEmpty ? (computer.isMac ? "This Mac" : computer.isAndroid ? "This phone" : "This PC") : path }

    func start() {
        computer.send(Msg("paths")) { r in
            if case .success(let m) = r {
                self.desktop = m.get("desktop") ?? ""
                self.open(self.desktop)
            } else {
                self.open("")
            }
        }
    }

    func open(_ p: String) {
        loading = true
        error = ""
        DispatchQueue.global(qos: .userInitiated).async {
            let result: Result<[RemoteEntry], Error>
            if let c = self.computer.currentClient {
                do { result = .success(try c.list(p, asUser: true)) } catch { result = .failure(error) }
            } else {
                result = .failure(RemoteError("\(self.computer.displayName) is not connected."))
            }
            DispatchQueue.main.async {
                self.loading = false
                switch result {
                case .success(let list):
                    self.path = p
                    self.items = list.map { RemoteItem(name: $0.name, isDir: $0.isDir, size: $0.size, modified: $0.modified) }
                case .failure(let e):
                    self.error = e.localizedDescription
                }
            }
        }
    }

    func full(_ item: RemoteItem) -> String { path.isEmpty ? item.name : RemotePath.join(path, item.name) }

    func up() {
        guard !path.isEmpty else { return }
        let parent = RemotePath.parent(path)
        open(parent == path ? "" : parent)
    }

    func download(_ selected: [RemoteItem]) {
        let files = selected.filter { !$0.isDir }
        guard !files.isEmpty else { return }
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = true
        panel.prompt = "Save Here"
        panel.message = "Choose where to save \(files.count == 1 ? files[0].name : "\(files.count) files")"
        panel.directoryURL = FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask).first
        guard panel.runModal() == .OK, let folder = panel.url else { return }
        for f in files {
            guard let child = Computer.safeChild(folder, f.name) else { continue }   // never trust the name as a path
            let target = Computer.uniqueURL(child)
            let remote = full(f)
            run(name: f.name, upload: false) { c, progress in
                try c.download(remote, to: target, asUser: true, progress: progress)
                AppModel.shared.log("Copied \(remote) from \(self.computer.displayName)")
            } finished: {
                NSWorkspace.shared.activateFileViewerSelecting([target])
            }
        }
    }

    func upload(_ urls: [URL]) {
        guard !path.isEmpty else {
            error = "Open a folder first, then send files into it."
            return
        }
        let folder = path
        for u in urls {
            var isDir: ObjCBool = false
            guard FileManager.default.fileExists(atPath: u.path, isDirectory: &isDir), !isDir.boolValue else {
                error = "Folders can't be sent. Send the files inside them."
                continue
            }
            let remote = RemotePath.join(folder, u.lastPathComponent)
            run(name: u.lastPathComponent, upload: true) { c, progress in
                let saved = try c.upload(u, to: remote, asUser: true, progress: progress)
                AppModel.shared.log("Sent \(u.lastPathComponent) to \(self.computer.displayName): \(saved)")
            } finished: {
                if self.path == folder { self.open(folder) }
            }
        }
    }

    func chooseUpload() {
        let panel = NSOpenPanel()
        panel.allowsMultipleSelection = true
        panel.canChooseDirectories = false
        panel.prompt = "Send"
        panel.message = "Send files to \(path)"
        if panel.runModal() == .OK { upload(panel.urls) }
    }

    private func run(name: String, upload: Bool, _ work: @escaping (AgentClient, @escaping (Int64, Int64) -> Void) throws -> Void,
                     finished: @escaping () -> Void) {
        let t = Transfer(name: name, upload: upload)
        transfers.insert(t, at: 0)
        let id = t.id
        DispatchQueue.global(qos: .userInitiated).async {
            var last = Date.distantPast
            let progress: (Int64, Int64) -> Void = { done, total in
                guard Date().timeIntervalSince(last) > 0.2 || done == total else { return }
                last = Date()
                DispatchQueue.main.async { self.update(id) { $0.done = done; $0.total = total } }
            }
            var failure = ""
            if let c = self.computer.currentClient {
                do { try work(c, progress) } catch { failure = error.localizedDescription }
            } else {
                failure = "Not connected"
            }
            DispatchQueue.main.async {
                self.update(id) { $0.finished = true; $0.error = failure }
                if failure.isEmpty { finished() }
            }
        }
    }

    private func update(_ id: UUID, _ change: (inout Transfer) -> Void) {
        guard let i = transfers.firstIndex(where: { $0.id == id }) else { return }
        change(&transfers[i])
    }
}

struct FilesView: View {
    @EnvironmentObject var model: AppModel
    let ref: FilesRef

    var body: some View {
        if let c = model.computer(id: ref.id) {
            FilesContent(session: FilesSession(computer: c))
        } else {
            Text("This computer was removed from the list.").padding(40)
        }
    }
}

struct FilesContent: View {
    @StateObject var session: FilesSession
    @State private var selection = Set<String>()
    @State private var pathText = ""
    @State private var dropping = false

    init(session: FilesSession) { _session = StateObject(wrappedValue: session) }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 8) {
                Button { session.up() } label: { Image(systemName: "chevron.up") }
                    .help("Up one folder").disabled(session.path.isEmpty)
                Button { session.open(session.desktop) } label: { Image(systemName: "menubar.dock.rectangle") }
                    .help("Desktop").disabled(session.desktop.isEmpty)
                Button { session.open("") } label: { Image(systemName: "externaldrive") }
                    .help(session.computer.isMac ? "Disks" : "Drives")
                TextField("Folder", text: $pathText)
                    .textFieldStyle(.roundedBorder)
                    .onSubmit { session.open(pathText.trimmingCharacters(in: .whitespaces)) }
                Button { session.open(session.path) } label: { Image(systemName: "arrow.clockwise") }.help("Refresh")
            }
            .padding(10)
            Divider()
            ZStack {
                Table(session.items, selection: $selection) {
                    TableColumn("Name") { item in
                        Label(item.name, systemImage: item.isDir ? (item.name.hasPrefix("/") || item.name.hasSuffix(":\\") ? "externaldrive" : "folder") : "doc")
                    }
                    TableColumn("Size") { item in Text(item.isDir ? "—" : ByteCountFormatter.string(fromByteCount: item.size, countStyle: .file)) }
                        .width(min: 70, ideal: 90, max: 120)
                    TableColumn("Modified") { item in Text(item.modified.map { $0.formatted(date: .abbreviated, time: .shortened) } ?? "—") }
                        .width(min: 120, ideal: 160, max: 200)
                }
                .contextMenu(forSelectionType: String.self) { names in
                    Button("Download") { session.download(session.items.filter { names.contains($0.name) }) }
                } primaryAction: { names in
                    if names.count == 1, let item = session.items.first(where: { names.contains($0.name) }) {
                        if item.isDir { session.open(session.full(item)) } else { session.download([item]) }
                    }
                }
                if session.loading { ProgressView() }
                if dropping {
                    RoundedRectangle(cornerRadius: 10).strokeBorder(Color.ink, style: StrokeStyle(lineWidth: 3, dash: [8]))
                        .padding(8)
                        .allowsHitTesting(false)
                }
            }
            .onDrop(of: [.fileURL], isTargeted: $dropping) { providers in
                let urls = Box([URL]())
                let group = DispatchGroup()
                let lock = NSLock()
                for p in providers {
                    group.enter()
                    _ = p.loadObject(ofClass: URL.self) { url, _ in
                        if let u = url { lock.lock(); urls.value.append(u); lock.unlock() }
                        group.leave()
                    }
                }
                group.notify(queue: .main) { session.upload(urls.value) }
                return true
            }
            if !session.error.isEmpty {
                Text(session.error).foregroundStyle(.red).font(.callout).padding(8).frame(maxWidth: .infinity, alignment: .leading)
            }
            if !session.transfers.isEmpty {
                Divider()
                ScrollView {
                    VStack(alignment: .leading, spacing: 6) {
                        ForEach(session.transfers) { t in
                            HStack {
                                Image(systemName: t.upload ? "arrow.up.circle" : "arrow.down.circle")
                                Text(t.name).lineLimit(1)
                                Spacer()
                                if !t.error.isEmpty {
                                    Text(t.error).foregroundStyle(.red).font(.caption).lineLimit(1)
                                } else if t.finished {
                                    Image(systemName: "checkmark.circle.fill").foregroundStyle(.green)
                                } else {
                                    ProgressView(value: t.total > 0 ? Double(t.done) / Double(t.total) : 0).frame(width: 120)
                                }
                            }
                            .font(.callout)
                        }
                    }
                    .padding(10)
                }
                .frame(maxHeight: 110)
            }
            Divider()
            HStack {
                Text(session.path.isEmpty ? "Choose a disk" : "\(session.items.count) items · drop files here to send them")
                    .font(.caption).foregroundStyle(.secondary)
                Spacer()
                Button("Download") { session.download(session.items.filter { selection.contains($0.name) }) }
                    .disabled(session.items.filter { selection.contains($0.name) && !$0.isDir }.isEmpty)
                Button("Send Files…") { session.chooseUpload() }
                    .disabled(session.path.isEmpty)
                    .buttonStyle(.borderedProminent)
            }
            .padding(10)
        }
        .navigationTitle("Files on \(session.computer.displayName)")
        .navigationSubtitle(session.title)
        .onChange(of: session.path) { p in pathText = p; selection.removeAll() }
        .onAppear { session.start() }
        .frame(minWidth: 560, minHeight: 360)
    }
}
