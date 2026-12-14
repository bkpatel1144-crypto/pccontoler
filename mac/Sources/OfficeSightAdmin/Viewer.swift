import AppKit
import OfficeSightCore
import SwiftUI
import UniformTypeIdentifiers

/// Live picture of one computer, refreshed as fast as it answers. Owns the "view"/"control" mode on that computer.
final class ViewerSession: ObservableObject {
    enum Quality: String, CaseIterable, Identifiable {
        case fast = "Fast", balanced = "Balanced", sharp = "Sharp"
        var id: String { rawValue }
        var width: Int { self == .fast ? 1280 : (self == .balanced ? 1600 : 2560) }
        var jpeg: Int { self == .fast ? 45 : (self == .balanced ? 60 : 80) }
    }

    let computer: Computer
    @Published var image: NSImage?
    @Published var message = "Connecting…"
    @Published var control = false { didSet { if oldValue != control { sendMode() } } }
    @Published var quality: Quality = .balanced
    @Published var fps: Double = 0
    private(set) var lastJpeg = Data()

    private let lock = NSLock()
    private var running = false

    init(computer: Computer, control: Bool) {
        self.computer = computer
        self.control = control
    }

    func start() {
        lock.lock()
        if running { lock.unlock(); return }
        running = true
        lock.unlock()
        sendMode()
        AppModel.shared.log("\(control ? "Took control of" : "Started viewing") \(computer.displayName)")
        let t = Thread { [weak self] in self?.loop() }
        t.name = "OfficeSight viewer"
        t.start()
    }

    func stop() {
        lock.lock()
        let was = running
        running = false
        lock.unlock()
        guard was else { return }
        computer.currentClient?.post(Msg("mode").set("m", "none"))
        AppModel.shared.log("Stopped viewing \(computer.displayName)")
    }

    private var isRunning: Bool { lock.lock(); defer { lock.unlock() }; return running }

    private func sendMode() {
        let m = control ? "control" : "view"
        computer.send(Msg("mode").set("m", m)) { _ in }
    }

    func post(_ m: Msg) {
        guard control else { return }
        computer.currentClient?.post(m)
    }

    private func loop() {
        var frames = 0
        var since = Date()
        while isRunning {
            guard let c = computer.currentClient else {
                DispatchQueue.main.async { self.message = "\(self.computer.displayName) is not connected. Waiting…" }
                Thread.sleep(forTimeInterval: 1)
                continue
            }
            let q = DispatchQueue.main.sync { self.quality }
            do {
                let r = try c.request(Msg("frame").set("w", q.width).set("q", q.jpeg), timeout: 15)
                if r.body.isEmpty {
                    let text: String
                    if !r.bool("signedIn") {
                        text = computer.isMac ? "\(computer.displayName) is at the login window. The screen shows again when someone signs in."
                                              : "Nobody is signed in on \(computer.displayName)."
                    } else if r.get("note") == "screen-sharing-off" {
                        text = "Screen viewing isn't allowed on \(computer.displayName) yet. Android asks the employee after every restart: they got a notification on the phone. Ask them to tap it, then Start now."
                    } else if r.get("note") == "screen-recording-off" {
                        text = "\(computer.displayName) hasn't allowed Screen Recording yet. On that Mac: System Settings › Privacy & Security › Screen Recording › turn on OfficeSight Agent."
                    } else {
                        text = "The screen of \(computer.displayName) couldn't be captured."
                    }
                    DispatchQueue.main.async { self.image = nil; self.message = text }
                    Thread.sleep(forTimeInterval: 1.5)
                    continue
                }
                let img = NSImage(data: r.body)
                let data = r.body
                frames += 1
                let elapsed = Date().timeIntervalSince(since)
                var rate: Double?
                if elapsed >= 2 { rate = Double(frames) / elapsed; frames = 0; since = Date() }
                DispatchQueue.main.async {
                    self.image = img
                    self.lastJpeg = data
                    self.message = ""
                    if let r = rate { self.fps = r }
                }
            } catch {
                DispatchQueue.main.async { self.message = error.localizedDescription }
                Thread.sleep(forTimeInterval: 1)
            }
        }
    }
}

struct ViewerView: View {
    @EnvironmentObject var model: AppModel
    let ref: ViewerRef

    var body: some View {
        if let c = model.computer(id: ref.id) {
            ViewerContent(session: ViewerSession(computer: c, control: ref.control))
        } else {
            Text("This computer was removed from the list.").padding(40)
        }
    }
}

struct ViewerContent: View {
    @StateObject var session: ViewerSession
    @ObservedObject private var computerObserver: Computer

    init(session: ViewerSession) {
        _session = StateObject(wrappedValue: session)
        _computerObserver = ObservedObject(wrappedValue: session.computer)
    }

    var body: some View {
        ZStack {
            Color.black
            RemoteScreen(image: session.image, control: session.control, mac: session.computer.isMac) { m in session.post(m) }
            if session.image == nil {
                VStack(spacing: 10) {
                    ProgressView().controlSize(.large).opacity(session.message.hasPrefix("Connecting") ? 1 : 0)
                    Text(session.message).foregroundStyle(.white.opacity(0.85)).multilineTextAlignment(.center).frame(maxWidth: 460)
                }
            }
            if session.control {
                VStack {
                    Text("You are controlling \(session.computer.displayName). They see a red notice.")
                        .font(.caption.weight(.semibold))
                        .padding(.horizontal, 12).padding(.vertical, 5)
                        .background(Capsule().fill(Color.red.opacity(0.85)))
                        .foregroundStyle(.white)
                        .padding(.top, 8)
                    Spacer()
                }
                .allowsHitTesting(false)
            }
        }
        .navigationTitle(session.computer.displayName)
        .navigationSubtitle(session.fps > 0 ? String(format: "%.0f frames a second", session.fps) : computerObserver.statusText)
        .toolbar {
            ToolbarItemGroup {
                Picker("Mode", selection: $session.control) {
                    Label("View", systemImage: "eye").tag(false)
                    Label("Control", systemImage: "cursorarrow.click.2").tag(true)
                }
                .pickerStyle(.segmented)
                .help("Control lets you use the mouse and keyboard")
                Menu {
                    SpecialKeys(session: session)
                } label: { Label("Special Keys", systemImage: "command") }
                    .disabled(!session.control)
                    .help("Send keys that your own Mac would catch")
                Picker("Quality", selection: $session.quality) {
                    ForEach(ViewerSession.Quality.allCases) { q in Text(q.rawValue).tag(q) }
                }
                .help("Fast is best on slow Wi-Fi")
                Button { saveScreenshot() } label: { Label("Save Screenshot", systemImage: "camera") }
                    .disabled(session.image == nil)
            }
        }
        .onAppear { session.start() }
        .onDisappear { session.stop() }
        .frame(minWidth: 640, minHeight: 420)
    }

    private func saveScreenshot() {
        let data = session.lastJpeg
        guard !data.isEmpty else { return }
        let p = NSSavePanel()
        let f = DateFormatter()
        f.dateFormat = "yyyy-MM-dd HH.mm.ss"
        p.nameFieldStringValue = "\(session.computer.displayName) \(f.string(from: Date())).jpg"
        p.allowedContentTypes = [.jpeg]
        if p.runModal() == .OK, let url = p.url { try? data.write(to: url) }
    }
}

struct SpecialKeys: View {
    let session: ViewerSession

    var body: some View {
        if session.computer.isAndroid {
            Button("Back") { combo(0x1B) }
            Button("Home") { combo(0x24) }
            Button("Recent Apps") { combo(0x5D) }
        } else if session.computer.isMac {
            Button("Command-Tab (switch apps)") { combo(0x5B, 0x09) }
            Button("Command-Space (Spotlight)") { combo(0x5B, 0x20) }
            Button("Command-Option-Esc (Force Quit)") { combo(0x5B, 0x12, 0x1B) }
            Button("Command-Q (quit app)") { combo(0x5B, 0x51) }
            Button("Command-W (close window)") { combo(0x5B, 0x57) }
        } else {
            Button("Windows key") { combo(0x5B) }
            Button("Alt-Tab (switch apps)") { combo(0x12, 0x09) }
            Button("Ctrl-Shift-Esc (Task Manager)") { combo(0x11, 0x10, 0x1B) }
            Button("Alt-F4 (close app)") { combo(0x12, 0x73) }
            Button("Windows-D (show desktop)") { combo(0x5B, 0x44) }
            Button("Windows-L (lock)") { combo(0x5B, 0x4C) }
        }
    }

    private func combo(_ keys: Int...) {
        for k in keys { session.post(RemoteKeys.key(k, down: true)) }
        for k in keys.reversed() { session.post(RemoteKeys.key(k, down: false)) }
    }
}

enum RemoteKeys {
    static let extended: Set<Int> = [0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x5C, 0x6F]

    static func key(_ vk: Int, down: Bool) -> Msg {
        Msg("key").set("vk", vk).set("down", down).set("ext", extended.contains(vk))
    }

    /// Mac key code → Windows virtual-key code.
    static let vk: [UInt16: Int] = {
        var m: [UInt16: Int] = [:]
        let letters: [UInt16: Character] = [
            0x00: "A", 0x01: "S", 0x02: "D", 0x03: "F", 0x04: "H", 0x05: "G", 0x06: "Z", 0x07: "X", 0x08: "C", 0x09: "V",
            0x0B: "B", 0x0C: "Q", 0x0D: "W", 0x0E: "E", 0x0F: "R", 0x10: "Y", 0x11: "T", 0x1F: "O", 0x20: "U", 0x22: "I",
            0x23: "P", 0x25: "L", 0x26: "J", 0x28: "K", 0x2D: "N", 0x2E: "M",
        ]
        for (code, ch) in letters { m[code] = Int(ch.asciiValue!) }
        let digits: [UInt16] = [0x1D, 0x12, 0x13, 0x14, 0x15, 0x17, 0x16, 0x1A, 0x1C, 0x19]
        for (i, code) in digits.enumerated() { m[code] = 0x30 + i }
        let keypad: [UInt16] = [0x52, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5B, 0x5C]
        for (i, code) in keypad.enumerated() { m[code] = 0x60 + i }
        let fkeys: [UInt16] = [0x7A, 0x78, 0x63, 0x76, 0x60, 0x61, 0x62, 0x64, 0x65, 0x6D, 0x67, 0x6F]
        for (i, code) in fkeys.enumerated() { m[code] = 0x70 + i }
        let other: [UInt16: Int] = [
            0x24: 0x0D, 0x4C: 0x0D, 0x30: 0x09, 0x31: 0x20, 0x33: 0x08, 0x75: 0x2E, 0x35: 0x1B, 0x39: 0x14, 0x72: 0x2D,
            0x7B: 0x25, 0x7C: 0x27, 0x7D: 0x28, 0x7E: 0x26, 0x73: 0x24, 0x77: 0x23, 0x74: 0x21, 0x79: 0x22,
            0x29: 0xBA, 0x18: 0xBB, 0x2B: 0xBC, 0x1B: 0xBD, 0x2F: 0xBE, 0x2C: 0xBF, 0x32: 0xC0,
            0x21: 0xDB, 0x2A: 0xDC, 0x1E: 0xDD, 0x27: 0xDE, 0x0A: 0xE2,
            0x43: 0x6A, 0x45: 0x6B, 0x4E: 0x6D, 0x41: 0x6E, 0x4B: 0x6F,
        ]
        for (k, v) in other { m[k] = v }
        return m
    }()
}

/// The picture plus mouse and keyboard capture while controlling.
struct RemoteScreen: NSViewRepresentable {
    let image: NSImage?
    let control: Bool
    let mac: Bool
    let send: (Msg) -> Void

    func makeNSView(context: Context) -> RemoteScreenView {
        let v = RemoteScreenView()
        v.send = send
        return v
    }

    func updateNSView(_ v: RemoteScreenView, context: Context) {
        v.send = send
        v.targetIsMac = mac
        if v.control != control {
            v.control = control
            if control { v.window?.makeFirstResponder(v) } else { v.releaseModifiers() }
        }
        if v.image !== image {
            v.image = image
            v.needsDisplay = true
        }
    }
}

final class RemoteScreenView: NSView {
    var image: NSImage?
    var control = false
    var targetIsMac = false
    var send: ((Msg) -> Void)?
    private var tracking: NSTrackingArea?
    private var lastMove = Date.distantPast
    private var downMods: Set<Int> = []

    override var acceptsFirstResponder: Bool { true }
    override var isFlipped: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func draw(_ dirtyRect: NSRect) {
        NSColor.black.setFill()
        bounds.fill()
        guard let img = image else { return }
        img.draw(in: imageRect, from: .zero, operation: .copy, fraction: 1, respectFlipped: true, hints: [.interpolation: NSImageInterpolation.high.rawValue])
    }

    private var imageRect: NSRect {
        guard let img = image, img.size.width > 0, img.size.height > 0 else { return bounds }
        let s = min(bounds.width / img.size.width, bounds.height / img.size.height)
        let w = img.size.width * s, h = img.size.height * s
        return NSRect(x: (bounds.width - w) / 2, y: (bounds.height - h) / 2, width: w, height: h)
    }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let t = tracking { removeTrackingArea(t) }
        let t = NSTrackingArea(rect: bounds, options: [.mouseMoved, .activeInKeyWindow, .inVisibleRect], owner: self, userInfo: nil)
        addTrackingArea(t)
        tracking = t
    }

    private func point(_ e: NSEvent) -> (Double, Double)? {
        let p = convert(e.locationInWindow, from: nil)
        let r = imageRect
        guard r.width > 0, r.height > 0, image != nil else { return nil }
        let x = (p.x - r.minX) / r.width, y = (p.y - r.minY) / r.height
        guard x >= 0, x <= 1, y >= 0, y <= 1 else { return nil }
        return (Double(x), Double(y))
    }

    private func mouse(_ e: NSEvent, _ action: String, _ button: String) {
        guard control, let p = point(e) else { return }
        let x = p.0, y = p.1
        if action == "move" {
            if Date().timeIntervalSince(lastMove) < 1.0 / 60 { return }
            lastMove = Date()
        }
        send?(Msg("mouse").set("x", x).set("y", y).set("a", action).set("b", button))
    }

    override func mouseMoved(with e: NSEvent) { mouse(e, "move", "left") }
    override func mouseDragged(with e: NSEvent) { mouse(e, "move", "left") }
    override func rightMouseDragged(with e: NSEvent) { mouse(e, "move", "right") }
    override func otherMouseDragged(with e: NSEvent) { mouse(e, "move", "middle") }
    override func mouseDown(with e: NSEvent) {
        window?.makeFirstResponder(self)
        mouse(e, "move", "left")
        mouse(e, "down", "left")
    }
    override func mouseUp(with e: NSEvent) { mouse(e, "up", "left") }
    override func rightMouseDown(with e: NSEvent) { mouse(e, "move", "right"); mouse(e, "down", "right") }
    override func rightMouseUp(with e: NSEvent) { mouse(e, "up", "right") }
    override func otherMouseDown(with e: NSEvent) { mouse(e, "move", "middle"); mouse(e, "down", "middle") }
    override func otherMouseUp(with e: NSEvent) { mouse(e, "up", "middle") }

    override func scrollWheel(with e: NSEvent) {
        guard control else { return }
        let dy = e.hasPreciseScrollingDeltas ? e.scrollingDeltaY / 4 : e.scrollingDeltaY * 3
        let d = Int((dy * 40).rounded())
        if d != 0 { send?(Msg("wheel").set("d", max(-1200, min(1200, d)))) }
    }

    override func keyDown(with e: NSEvent) {
        guard control else { return super.keyDown(with: e) }
        if let v = RemoteKeys.vk[e.keyCode] { send?(RemoteKeys.key(v, down: true)) }
    }

    override func keyUp(with e: NSEvent) {
        guard control else { return super.keyUp(with: e) }
        if let v = RemoteKeys.vk[e.keyCode] { send?(RemoteKeys.key(v, down: false)) }
    }

    /// Keeps Command-Q, Command-W and other shortcuts for the remote computer while controlling.
    override func performKeyEquivalent(with e: NSEvent) -> Bool {
        guard control, window?.firstResponder === self else { return super.performKeyEquivalent(with: e) }
        if e.type == .keyDown {
            keyDown(with: e)
            if let v = RemoteKeys.vk[e.keyCode] { send?(RemoteKeys.key(v, down: false)) }
            return true
        }
        return super.performKeyEquivalent(with: e)
    }

    override func flagsChanged(with e: NSEvent) {
        guard control else { return }
        let f = e.modifierFlags
        let want: [(Bool, Int)] = [
            (f.contains(.shift), 0x10),
            (f.contains(.control), 0x11),
            (f.contains(.option), 0x12),
            (f.contains(.command), targetIsMac ? 0x5B : 0x11),
        ]
        var now: Set<Int> = []
        for (on, vk) in want where on { now.insert(vk) }
        for vk in downMods.subtracting(now) { send?(RemoteKeys.key(vk, down: false)) }
        for vk in now.subtracting(downMods) { send?(RemoteKeys.key(vk, down: true)) }
        downMods = now
    }

    func releaseModifiers() {
        for vk in downMods { send?(RemoteKeys.key(vk, down: false)) }
        downMods.removeAll()
    }

    override func resignFirstResponder() -> Bool {
        releaseModifiers()
        return super.resignFirstResponder()
    }
}
