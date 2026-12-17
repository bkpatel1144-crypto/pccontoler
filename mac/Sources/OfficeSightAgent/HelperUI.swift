import AppKit
import OfficeSightCore

/// Everything the employee sees: the menu-bar icon (always there), the black "viewing" and red "controlling"
/// notices, the lock screen, messages from the administrator and short notifications.
final class HelperUI: NSObject {
    var onMessageToAdmin: ((String, Bool) -> Void)?
    var onScreensChanged: (() -> Void)?

    private var statusItem: NSStatusItem?
    private var stateItem: NSMenuItem?
    private var notices: [NSWindow] = []
    private var lockWindows: [NSWindow] = []
    private var lockTimer: Timer?
    private var openWindows: [NSWindow] = []
    private var toastWindow: NSWindow?
    private var toastTimer: Timer?
    private(set) var mode = "none"
    private(set) var locked = false

    // Black and white like the rest of OfficeSight. Control stays red: someone else is using this mouse and keyboard.
    static let ink = NSColor(srgbRed: 0.094, green: 0.094, blue: 0.106, alpha: 1)
    static let red = NSColor(srgbRed: 0.85, green: 0.19, blue: 0.15, alpha: 1)

    func install() {
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        item.behavior = []   // can't be dragged off the menu bar
        if let b = item.button {
            b.image = NSImage(systemSymbolName: "eye.circle", accessibilityDescription: "OfficeSight")
            b.image?.isTemplate = true
            b.toolTip = "OfficeSight is on"
        }
        let menu = NSMenu()
        let state = NSMenuItem(title: "OfficeSight is on", action: nil, keyEquivalent: "")
        state.isEnabled = false
        menu.addItem(state)
        menu.addItem(.separator())
        menu.addItem(makeItem("Message the administrator…", #selector(messageAdmin)))
        menu.addItem(makeItem("Ask for help…", #selector(askHelp)))
        menu.addItem(.separator())
        menu.addItem(makeItem("What the administrator can see", #selector(whatIsShared)))
        item.menu = menu
        statusItem = item
        stateItem = state
        NotificationCenter.default.addObserver(self, selector: #selector(screensChanged),
                                               name: NSApplication.didChangeScreenParametersNotification, object: nil)
    }

    private func makeItem(_ title: String, _ action: Selector) -> NSMenuItem {
        let i = NSMenuItem(title: title, action: action, keyEquivalent: "")
        i.target = self
        return i
    }

    @objc private func screensChanged() {
        if mode != "none" { showNotices() }
        if locked { showLock() }
        onScreensChanged?()
    }

    // MARK: notices

    func setMode(_ m: String) {
        let newMode = (m == "view" || m == "control") ? m : "none"
        if newMode == mode && (newMode == "none" || !notices.isEmpty) { return }
        mode = newMode
        switch mode {
        case "view":
            stateItem?.title = "Your administrator is viewing this screen"
            statusItem?.button?.image = NSImage(systemSymbolName: "eye.circle.fill", accessibilityDescription: "OfficeSight: screen is being viewed")
        case "control":
            stateItem?.title = "Your administrator is controlling this Mac"
            statusItem?.button?.image = NSImage(systemSymbolName: "cursorarrow.click.2", accessibilityDescription: "OfficeSight: being controlled")
        default:
            stateItem?.title = "OfficeSight is on"
            statusItem?.button?.image = NSImage(systemSymbolName: "eye.circle", accessibilityDescription: "OfficeSight")
        }
        statusItem?.button?.image?.isTemplate = true
        showNotices()
    }

    private func showNotices() {
        for w in notices { w.orderOut(nil) }
        notices.removeAll()
        guard mode != "none" else { return }
        let text = mode == "control" ? "Your administrator is controlling this Mac" : "Your administrator is viewing this screen"
        let color = mode == "control" ? HelperUI.red : HelperUI.ink
        for screen in NSScreen.screens {
            let width: CGFloat = 440, height: CGFloat = 34
            let vf = screen.visibleFrame
            let frame = NSRect(x: vf.midX - width / 2, y: vf.maxY - height - 8, width: width, height: height)
            let w = NSPanel(contentRect: frame, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
            w.level = .screenSaver
            w.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
            w.isOpaque = false
            w.backgroundColor = .clear
            w.hasShadow = true
            w.ignoresMouseEvents = true
            w.isReleasedWhenClosed = false
            let pill = NSView(frame: NSRect(x: 0, y: 0, width: width, height: height))
            pill.wantsLayer = true
            pill.layer?.backgroundColor = color.cgColor
            pill.layer?.cornerRadius = height / 2
            let label = NSTextField(labelWithString: text)
            label.font = .systemFont(ofSize: 13, weight: .semibold)
            label.textColor = .white
            label.alignment = .center
            label.frame = NSRect(x: 12, y: (height - 18) / 2, width: width - 24, height: 18)
            pill.addSubview(label)
            w.contentView = pill
            w.orderFrontRegardless()
            notices.append(w)
        }
    }

    // MARK: lock screen

    private final class LockWindow: NSWindow {
        override var canBecomeKey: Bool { true }
        override var canBecomeMain: Bool { true }
    }

    func setLocked(_ on: Bool) {
        if on == locked && (!on || !lockWindows.isEmpty) { return }
        locked = on
        if on { showLock() } else { hideLock() }
    }

    private func showLock() {
        for w in lockWindows { w.orderOut(nil) }
        lockWindows.removeAll()
        for screen in NSScreen.screens {
            let w = LockWindow(contentRect: screen.frame, styleMask: .borderless, backing: .buffered, defer: false)
            w.level = NSWindow.Level(rawValue: NSWindow.Level.screenSaver.rawValue + 1)
            w.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary]
            w.backgroundColor = NSColor(srgbRed: 0.035, green: 0.035, blue: 0.043, alpha: 1)
            w.isOpaque = true
            w.isReleasedWhenClosed = false
            w.contentView = lockView(size: screen.frame.size)
            w.setFrame(screen.frame, display: true)
            w.orderFrontRegardless()
            lockWindows.append(w)
        }
        NSApp.activate(ignoringOtherApps: true)
        lockWindows.first?.makeKeyAndOrderFront(nil)
        NSApp.presentationOptions = [.hideDock, .hideMenuBar, .disableProcessSwitching, .disableForceQuit,
                                     .disableSessionTermination, .disableHideApplication]
        lockTimer?.invalidate()
        let t = Timer(timeInterval: 2, repeats: true) { [weak self] _ in
            guard let self = self, self.locked else { return }
            NSApp.activate(ignoringOtherApps: true)
            for w in self.lockWindows { w.orderFrontRegardless() }
            self.lockWindows.first?.makeKey()
        }
        RunLoop.main.add(t, forMode: .common)
        lockTimer = t
    }

    private func hideLock() {
        lockTimer?.invalidate()
        lockTimer = nil
        for w in lockWindows { w.orderOut(nil) }
        lockWindows.removeAll()
        NSApp.presentationOptions = []
    }

    private func lockView(size: NSSize) -> NSView {
        let v = NSView(frame: NSRect(origin: .zero, size: size))
        let icon = NSImageView(frame: NSRect(x: size.width / 2 - 32, y: size.height / 2 + 24, width: 64, height: 64))
        icon.image = NSImage(systemSymbolName: "lock.fill", accessibilityDescription: nil)
        icon.contentTintColor = .white
        icon.symbolConfiguration = NSImage.SymbolConfiguration(pointSize: 48, weight: .regular)
        v.addSubview(icon)
        let title = NSTextField(labelWithString: "This Mac is locked by your administrator")
        title.font = .systemFont(ofSize: 26, weight: .semibold)
        title.textColor = .white
        title.alignment = .center
        title.frame = NSRect(x: 40, y: size.height / 2 - 20, width: size.width - 80, height: 34)
        v.addSubview(title)
        let sub = NSTextField(labelWithString: "Your work is safe. The screen unlocks when your administrator allows it.")
        sub.font = .systemFont(ofSize: 15)
        sub.textColor = NSColor(white: 1, alpha: 0.7)
        sub.alignment = .center
        sub.frame = NSRect(x: 40, y: size.height / 2 - 52, width: size.width - 80, height: 22)
        v.addSubview(sub)
        return v
    }

    // MARK: messages

    func showMessage(_ text: String) {
        let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 460, height: 220), styleMask: [.titled, .closable],
                         backing: .buffered, defer: false)
        w.title = "Message from your administrator"
        w.level = .floating
        w.isReleasedWhenClosed = false
        w.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        let content = NSView(frame: NSRect(x: 0, y: 0, width: 460, height: 220))
        let body = NSTextField(wrappingLabelWithString: text)
        body.font = .systemFont(ofSize: 14)
        body.isSelectable = true
        let scroll = NSScrollView(frame: NSRect(x: 20, y: 60, width: 420, height: 140))
        scroll.hasVerticalScroller = true
        scroll.drawsBackground = false
        scroll.borderType = .noBorder
        body.frame = NSRect(x: 0, y: 0, width: 400, height: max(140, body.sizeThatFits(NSSize(width: 400, height: 10000)).height))
        scroll.documentView = body
        content.addSubview(scroll)
        let ok = NSButton(title: "OK", target: self, action: #selector(closeWindow(_:)))
        ok.keyEquivalent = "\r"
        ok.bezelStyle = .rounded
        ok.frame = NSRect(x: 460 - 20 - 90, y: 16, width: 90, height: 30)
        content.addSubview(ok)
        w.contentView = content
        w.center()
        openWindows.append(w)
        NSApp.activate(ignoringOtherApps: true)
        w.makeKeyAndOrderFront(nil)
        NSSound.beep()
    }

    @objc private func closeWindow(_ sender: NSButton) {
        guard let w = sender.window else { return }
        w.orderOut(nil)
        openWindows.removeAll { $0 === w }
    }

    @objc private func messageAdmin() { askAdmin(help: false) }
    @objc private func askHelp() { askAdmin(help: true) }

    private func askAdmin(help: Bool) {
        let a = NSAlert()
        a.messageText = help ? "Ask your administrator for help" : "Message your administrator"
        a.informativeText = help ? "Say what you need. Your administrator gets an alert and can look at your screen to help."
                                 : "Your administrator sees this message in OfficeSight."
        a.addButton(withTitle: help ? "Ask for Help" : "Send")
        a.addButton(withTitle: "Cancel")
        let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 320, height: 64))
        field.placeholderString = help ? "For example: the printer doesn't work" : "Type your message"
        field.usesSingleLineMode = false
        field.cell?.wraps = true
        field.cell?.isScrollable = false
        a.accessoryView = field
        a.window.initialFirstResponder = field
        NSApp.activate(ignoringOtherApps: true)
        guard a.runModal() == .alertFirstButtonReturn else { return }
        let text = field.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        if text.isEmpty && !help { return }
        onMessageToAdmin?(text.isEmpty ? "I need help" : String(text.prefix(2000)), help)
        toast(help ? "Your administrator has been asked for help." : "Message sent to your administrator.")
    }

    @objc private func whatIsShared() {
        let a = NSAlert()
        a.messageText = "What your administrator can see"
        a.informativeText = """
        This Mac belongs to your organisation and is looked after with OfficeSight.

        Your administrator can:
        • see a small preview of your screen at any time, and watch it full size (a black notice shows while they do)
        • use the mouse and keyboard to help (a red notice shows)
        • send you files and messages, and collect files you put in "Send to Admin" on your Desktop
        • see which apps and websites are used and when the Mac is in use
        • keep small screenshots for a few days
        • block some apps, websites or USB drives, lock the screen, restart or shut down

        OfficeSight never records what you type or your passwords, and never uses the camera or microphone.
        """
        a.addButton(withTitle: "OK")
        NSApp.activate(ignoringOtherApps: true)
        a.runModal()
    }

    // MARK: short notifications

    func toast(_ text: String) {
        guard !text.isEmpty else { return }
        toastTimer?.invalidate()
        toastWindow?.orderOut(nil)
        guard let screen = NSScreen.main ?? NSScreen.screens.first else { return }
        let width: CGFloat = 360
        let label = NSTextField(wrappingLabelWithString: text)
        label.font = .systemFont(ofSize: 13)
        let textH = label.sizeThatFits(NSSize(width: width - 56, height: 400)).height
        let height = max(56, textH + 28)
        let vf = screen.visibleFrame
        let w = NSPanel(contentRect: NSRect(x: vf.maxX - width - 16, y: vf.maxY - height - 16, width: width, height: height),
                        styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        w.level = .statusBar
        w.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        w.isOpaque = false
        w.backgroundColor = .clear
        w.hasShadow = true
        w.isReleasedWhenClosed = false
        let bg = NSVisualEffectView(frame: NSRect(x: 0, y: 0, width: width, height: height))
        bg.material = .popover
        bg.state = .active
        bg.wantsLayer = true
        bg.layer?.cornerRadius = 14
        bg.layer?.masksToBounds = true
        let icon = NSImageView(frame: NSRect(x: 14, y: height / 2 - 11, width: 22, height: 22))
        icon.image = NSImage(systemSymbolName: "eye.circle.fill", accessibilityDescription: nil)
        icon.contentTintColor = HelperUI.ink
        bg.addSubview(icon)
        label.frame = NSRect(x: 44, y: (height - textH) / 2, width: width - 56, height: textH)
        bg.addSubview(label)
        w.contentView = bg
        w.orderFrontRegardless()
        toastWindow = w
        let t = Timer(timeInterval: 7, repeats: false) { [weak self] _ in self?.toastWindow?.orderOut(nil) }
        RunLoop.main.add(t, forMode: .common)
        toastTimer = t
    }
}
