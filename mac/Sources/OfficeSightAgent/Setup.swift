import AppKit
import ApplicationServices
import OfficeSightCore

/// The window shown when someone opens "OfficeSight Agent": install, update, change the office password, remove,
/// and the two macOS permissions. It always says plainly what the administrator can see.
final class SetupController: NSObject, NSApplicationDelegate, NSWindowDelegate {
    private var window: NSWindow!
    private let stack = NSStackView()
    private var password = NSSecureTextField()
    private var confirm = NSSecureTextField()
    private var newPassword = NSSecureTextField()
    private var status = NSTextField(labelWithString: "")
    private var screenTick = NSImageView()
    private var accessTick = NSImageView()
    private var permTimer: Timer?
    private var changing = false

    static var installed: Bool { FileManager.default.fileExists(atPath: Paths.daemonPlist) }

    func applicationDidFinishLaunching(_ notification: Notification) {
        let menu = NSMenu()
        let appItem = NSMenuItem()
        menu.addItem(appItem)
        let appMenu = NSMenu()
        appMenu.addItem(withTitle: "Quit OfficeSight Agent", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        appItem.submenu = appMenu
        let editItem = NSMenuItem()
        menu.addItem(editItem)
        let edit = NSMenu(title: "Edit")
        edit.addItem(withTitle: "Cut", action: #selector(NSText.cut(_:)), keyEquivalent: "x")
        edit.addItem(withTitle: "Copy", action: #selector(NSText.copy(_:)), keyEquivalent: "c")
        edit.addItem(withTitle: "Paste", action: #selector(NSText.paste(_:)), keyEquivalent: "v")
        edit.addItem(withTitle: "Select All", action: #selector(NSText.selectAll(_:)), keyEquivalent: "a")
        editItem.submenu = edit
        NSApp.mainMenu = menu

        window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 540, height: 560), styleMask: [.titled, .closable, .miniaturizable],
                          backing: .buffered, defer: false)
        window.title = "OfficeSight Agent"
        window.delegate = self
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 14
        stack.edgeInsets = NSEdgeInsets(top: 24, left: 28, bottom: 24, right: 28)
        stack.translatesAutoresizingMaskIntoConstraints = false
        let content = NSView()
        content.addSubview(stack)
        NSLayoutConstraint.activate([
            stack.leadingAnchor.constraint(equalTo: content.leadingAnchor),
            stack.trailingAnchor.constraint(equalTo: content.trailingAnchor),
            stack.topAnchor.constraint(equalTo: content.topAnchor),
            stack.bottomAnchor.constraint(lessThanOrEqualTo: content.bottomAnchor),
            content.widthAnchor.constraint(equalToConstant: 540),
        ])
        window.contentView = content
        SetupController.installed ? showInstalled() : showInstall()
        window.center()
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }

    // MARK: building blocks

    private func clear() {
        for v in stack.arrangedSubviews { stack.removeArrangedSubview(v); v.removeFromSuperview() }
        permTimer?.invalidate()
        permTimer = nil
    }

    private func header(_ title: String, _ subtitle: String) {
        let icon = NSImageView()
        icon.image = NSApp.applicationIconImage
        icon.translatesAutoresizingMaskIntoConstraints = false
        icon.widthAnchor.constraint(equalToConstant: 56).isActive = true
        icon.heightAnchor.constraint(equalToConstant: 56).isActive = true
        let t = NSTextField(labelWithString: title)
        t.font = .systemFont(ofSize: 22, weight: .semibold)
        let s = wrapping(subtitle, size: 13, color: .secondaryLabelColor)
        let texts = NSStackView(views: [t, s])
        texts.orientation = .vertical
        texts.alignment = .leading
        texts.spacing = 4
        let row = NSStackView(views: [icon, texts])
        row.alignment = .top
        row.spacing = 14
        stack.addArrangedSubview(row)
    }

    private func wrapping(_ text: String, size: CGFloat = 13, color: NSColor = .labelColor, weight: NSFont.Weight = .regular) -> NSTextField {
        let f = NSTextField(wrappingLabelWithString: text)
        f.font = .systemFont(ofSize: size, weight: weight)
        f.textColor = color
        f.preferredMaxLayoutWidth = 470
        return f
    }

    private func whatIsShared() {
        let box = NSBox()
        box.boxType = .custom
        box.cornerRadius = 10
        box.borderColor = .separatorColor
        box.fillColor = NSColor.controlBackgroundColor
        box.contentViewMargins = NSSize(width: 14, height: 12)
        let text = wrapping("""
        Your administrator will always see a small preview of this Mac's screen and can watch it full size (a black notice shows while they do), use the mouse \
        and keyboard to help (a red notice shows), send and collect files, see which apps and websites are used and when, \
        keep small screenshots for a few days, block some apps, websites or USB drives, lock the screen, and restart or shut down.
        The OfficeSight icon always stays in the menu bar. It never records what you type or your passwords.
        """, size: 12, color: .secondaryLabelColor)
        text.preferredMaxLayoutWidth = 450
        box.contentView = text
        box.translatesAutoresizingMaskIntoConstraints = false
        box.widthAnchor.constraint(equalToConstant: 484).isActive = true
        stack.addArrangedSubview(box)
    }

    private func field(_ label: String, _ f: NSSecureTextField, placeholder: String) {
        let l = NSTextField(labelWithString: label)
        l.font = .systemFont(ofSize: 13, weight: .medium)
        f.placeholderString = placeholder
        f.translatesAutoresizingMaskIntoConstraints = false
        f.widthAnchor.constraint(equalToConstant: 484).isActive = true
        let s = NSStackView(views: [l, f])
        s.orientation = .vertical
        s.alignment = .leading
        s.spacing = 6
        stack.addArrangedSubview(s)
    }

    private func buttons(_ list: [(String, Selector, Bool)]) {
        var views: [NSView] = []
        for (title, action, primary) in list {
            let b = NSButton(title: title, target: self, action: action)
            b.bezelStyle = .rounded
            b.controlSize = .large
            if primary { b.keyEquivalent = "\r"; b.bezelColor = HelperUI.ink }
            views.append(b)
        }
        let row = NSStackView(views: views)
        row.spacing = 10
        stack.addArrangedSubview(row)
    }

    private func setStatus(_ text: String, error: Bool = false) {
        status.stringValue = text
        status.textColor = error ? .systemRed : .secondaryLabelColor
    }

    private func addStatus() {
        status = wrapping("", size: 12, color: .secondaryLabelColor)
        stack.addArrangedSubview(status)
    }

    // MARK: screens

    private func showInstall() {
        clear()
        changing = false
        header("Set up OfficeSight on this Mac", "Your administrator uses OfficeSight to look after the office computers.")
        whatIsShared()
        password = NSSecureTextField()
        confirm = NSSecureTextField()
        field("Office password", password, placeholder: "The same password as in the admin app")
        field("Type it again", confirm, placeholder: "Office password")
        addStatus()
        buttons([("Install", #selector(install), true), ("Quit", #selector(quit), false)])
        window.initialFirstResponder = password
        window.makeFirstResponder(password)
        fit()
    }

    private func showInstalled() {
        clear()
        changing = false
        header("OfficeSight is set up on this Mac", running() ? "It is running and starts by itself after every restart."
                                                              : "It is installed but not running. Choose Repair to start it again.")
        whatIsShared()
        password = NSSecureTextField()
        field("Office password", password, placeholder: "Needed to change or remove OfficeSight")
        addStatus()
        buttons([("Repair or update", #selector(repair), !running()), ("Change password…", #selector(startChange), false),
                 ("Other Wi-Fi…", #selector(otherWifi), false), ("Remove…", #selector(remove), false)])
        permissionsBlock()
        window.initialFirstResponder = password
        fit()
    }

    private func showChange() {
        clear()
        changing = true
        header("Change the office password", "Use the same new password as in the admin app.")
        password = NSSecureTextField()
        newPassword = NSSecureTextField()
        confirm = NSSecureTextField()
        field("Current office password", password, placeholder: "Office password")
        field("New office password", newPassword, placeholder: "At least 8 characters")
        field("Type the new password again", confirm, placeholder: "New office password")
        addStatus()
        buttons([("Change password", #selector(changePassword), true), ("Back", #selector(back), false)])
        window.initialFirstResponder = password
        fit()
    }

    private func showDone(_ title: String) {
        clear()
        header(title, "This Mac shows up in your administrator's OfficeSight app when both use the same Wi-Fi. On a different Wi-Fi, choose Other Wi-Fi and type the admin computer's address.")
        permissionsBlock()
        addStatus()
        buttons([("Done", #selector(quit), true), ("Other Wi-Fi…", #selector(otherWifi), false)])
        fit()
    }

    private func permissionsBlock() {
        let t = NSTextField(labelWithString: "Two macOS permissions")
        t.font = .systemFont(ofSize: 15, weight: .semibold)
        stack.addArrangedSubview(t)
        stack.addArrangedSubview(wrapping("macOS asks you to allow these once. In each list, turn on OfficeSight Agent. You may need to type your Mac password.",
                                          size: 12, color: .secondaryLabelColor))
        screenTick = NSImageView()
        accessTick = NSImageView()
        stack.addArrangedSubview(permissionRow(screenTick, "Screen Recording", "So your administrator can see the screen.", #selector(openScreenRecording)))
        stack.addArrangedSubview(permissionRow(accessTick, "Accessibility", "So your administrator can use the mouse and keyboard to help.", #selector(openAccessibility)))
        updateTicks()
        let timer = Timer(timeInterval: 1, repeats: true) { [weak self] _ in self?.updateTicks() }
        RunLoop.main.add(timer, forMode: .common)
        permTimer = timer
    }

    private func permissionRow(_ tick: NSImageView, _ title: String, _ detail: String, _ action: Selector) -> NSView {
        tick.translatesAutoresizingMaskIntoConstraints = false
        tick.widthAnchor.constraint(equalToConstant: 20).isActive = true
        tick.heightAnchor.constraint(equalToConstant: 20).isActive = true
        let t = NSTextField(labelWithString: title)
        t.font = .systemFont(ofSize: 13, weight: .medium)
        let d = NSTextField(labelWithString: detail)
        d.font = .systemFont(ofSize: 12)
        d.textColor = .secondaryLabelColor
        let texts = NSStackView(views: [t, d])
        texts.orientation = .vertical
        texts.alignment = .leading
        texts.spacing = 2
        let b = NSButton(title: "Open Settings", target: self, action: action)
        b.bezelStyle = .rounded
        let spacer = NSView()
        spacer.setContentHuggingPriority(.defaultLow, for: .horizontal)
        let row = NSStackView(views: [tick, texts, spacer, b])
        row.alignment = .centerY
        row.spacing = 10
        row.translatesAutoresizingMaskIntoConstraints = false
        row.widthAnchor.constraint(equalToConstant: 484).isActive = true
        return row
    }

    private func updateTicks() {
        let ok = NSImage(systemSymbolName: "checkmark.circle.fill", accessibilityDescription: "Allowed")
        let no = NSImage(systemSymbolName: "circle", accessibilityDescription: "Not allowed yet")
        let screen = CGPreflightScreenCaptureAccess(), access = AXIsProcessTrusted()
        screenTick.image = screen ? ok : no
        screenTick.contentTintColor = screen ? .systemGreen : .tertiaryLabelColor
        accessTick.image = access ? ok : no
        accessTick.contentTintColor = access ? .systemGreen : .tertiaryLabelColor
    }

    private func fit() {
        stack.layoutSubtreeIfNeeded()
        let h = stack.fittingSize.height
        var f = window.frame
        let newH = h + (f.height - (window.contentView?.frame.height ?? f.height))
        f.origin.y += f.height - newH
        f.size.height = newH
        window.setFrame(f, display: true, animate: false)
    }

    // MARK: actions

    @objc private func openScreenRecording() {
        _ = CGRequestScreenCaptureAccess()
        open("x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture")
    }

    @objc private func openAccessibility() {
        let opts = [kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true] as CFDictionary
        _ = AXIsProcessTrustedWithOptions(opts)
        open("x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility")
    }

    private func open(_ s: String) { if let u = URL(string: s) { NSWorkspace.shared.open(u) } }

    /// For a Mac on a different Wi-Fi from the admin computer: it connects to the admin computer's address instead.
    @objc private func otherWifi() {
        let a = NSAlert()
        a.messageText = "Connect to an admin computer on another Wi-Fi"
        a.informativeText = "When this Mac and the admin computer use different Wi-Fi networks, this Mac connects to the admin computer by its address. " +
            "The admin app shows the address under Settings › Computers on other Wi-Fi."
        let f = NSTextField(frame: NSRect(x: 0, y: 0, width: 280, height: 24))
        f.placeholderString = "For example 192.168.29.50"
        a.accessoryView = f
        a.addButton(withTitle: "Save")
        a.addButton(withTitle: "Cancel")
        a.window.initialFirstResponder = f
        guard a.runModal() == .alertFirstButtonReturn else { return }
        guard let address = Callback.cleanHubs([f.stringValue]).first else {
            return setStatus("Type the admin computer's address like 192.168.29.50.", error: true)
        }
        setStatus("Saving… macOS asks for this Mac's administrator password.")
        withTemp { dir in
            let r = try runAsAdmin(Scripts.addHub(address), dir: dir)
            if r == 0 { setStatus("Saved. This Mac now connects to \(address) and shows up there within a minute.") }
            else { setStatus(message(for: r), error: true) }
        }
    }

    @objc private func quit() { NSApp.terminate(nil) }
    @objc private func back() { showInstalled() }
    @objc private func startChange() { showChange() }

    @objc private func install() {
        let pw = password.stringValue
        guard pw.count >= 8 else { return setStatus("The office password has at least 8 characters.", error: true) }
        guard pw == confirm.stringValue else { return setStatus("The two passwords are different. Type them again.", error: true) }
        runInstall(newPassword: pw, currentPassword: nil, doneTitle: "OfficeSight is set up")
    }

    @objc private func repair() {
        let pw = password.stringValue
        guard !pw.isEmpty else { return setStatus("Type the office password first.", error: true) }
        runInstall(newPassword: pw, currentPassword: pw, doneTitle: "OfficeSight is running again")
    }

    @objc private func changePassword() {
        let cur = password.stringValue, pw = newPassword.stringValue
        guard !cur.isEmpty else { return setStatus("Type the current office password.", error: true) }
        guard pw.count >= 8 else { return setStatus("The new password has at least 8 characters.", error: true) }
        guard pw == confirm.stringValue else { return setStatus("The two new passwords are different.", error: true) }
        runInstall(newPassword: pw, currentPassword: cur, doneTitle: "The office password was changed")
    }

    @objc private func remove() {
        let pw = password.stringValue
        guard !pw.isEmpty else { return setStatus("Type the office password to remove OfficeSight.", error: true) }
        let a = NSAlert()
        a.messageText = "Remove OfficeSight from this Mac?"
        a.informativeText = "Your administrator will no longer see or help with this Mac, and blocked apps, websites and USB drives are allowed again."
        a.addButton(withTitle: "Remove")
        a.addButton(withTitle: "Cancel")
        a.alertStyle = .warning
        guard a.runModal() == .alertFirstButtonReturn else { return }
        setStatus("Removing…")
        withTemp { dir in
            let verify = dir + "/verify.key"
            try Crypto.deriveKey(pw).write(to: URL(fileURLWithPath: verify))
            chmod(verify, 0o600)
            let script = Scripts.uninstall(verifyFile: verify, uid: getuid(), userName: NSUserName())
            let r = try runAsAdmin(script, dir: dir)
            if r == 0 {
                showRemoved()
            } else {
                setStatus(message(for: r), error: true)
            }
        }
    }

    private func showRemoved() {
        clear()
        header("OfficeSight was removed", "Your administrator can no longer see or help with this Mac.")
        buttons([("Done", #selector(quit), true)])
        fit()
    }

    private func runInstall(newPassword: String, currentPassword: String?, doneTitle: String) {
        setStatus("Working… macOS asks for this Mac's administrator password.")
        guard let source = Bundle.main.bundlePath as String?, source.hasSuffix(".app") else {
            return setStatus("Open OfficeSight Agent from its app, not from a folder.", error: true)
        }
        withTemp { dir in
            let keyFile = dir + "/office.key"
            try Crypto.deriveKey(newPassword).write(to: URL(fileURLWithPath: keyFile))
            chmod(keyFile, 0o600)
            var verify: String?
            if let cur = currentPassword {
                verify = dir + "/verify.key"
                try Crypto.deriveKey(cur).write(to: URL(fileURLWithPath: verify!))
                chmod(verify!, 0o600)
            }
            let daemon = dir + "/daemon.plist", agent = dir + "/agent.plist"
            try Paths.daemonPlistData().write(to: URL(fileURLWithPath: daemon))
            try Paths.helperPlistData().write(to: URL(fileURLWithPath: agent))
            let script = Scripts.install(source: source, keyFile: keyFile, verifyFile: verify, daemonPlist: daemon, helperPlist: agent,
                                         uid: getuid(), userName: NSUserName())
            let r = try runAsAdmin(script, dir: dir)
            if r == 0 { showDone(doneTitle) } else { setStatus(message(for: r), error: true) }
        }
    }

    private func message(for code: Int) -> String {
        switch code {
        case -128: return "Cancelled. Nothing was changed."
        case 5: return "That isn't the office password this Mac was set up with."
        case 10: return "The app couldn't be copied to the Applications folder."
        case 11: return "The office password couldn't be saved."
        case 12, 13: return "OfficeSight couldn't be started. Restart the Mac and try again."
        case 14: return "OfficeSight isn't set up on this Mac yet. Install it first."
        default: return "Something went wrong (code \(code)). Restart the Mac and try again."
        }
    }

    /// A private temporary folder that is always deleted afterwards.
    private func withTemp(_ body: (String) throws -> Void) {
        let dir = NSTemporaryDirectory() + "officesight-" + UUID().uuidString
        do {
            try FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
            defer { try? FileManager.default.removeItem(atPath: dir) }
            try body(dir)
        } catch {
            setStatus(errorText(error), error: true)
        }
    }

    /// Runs a shell script as root after macOS asks for an administrator password. Returns the exit code (-128 = cancelled).
    private func runAsAdmin(_ script: String, dir: String) throws -> Int {
        let path = dir + "/run.sh"
        try script.write(toFile: path, atomically: true, encoding: .utf8)
        chmod(path, 0o700)
        let quoted = path.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"")
        let source = "do shell script \"/bin/sh \" & quoted form of \"\(quoted)\" with prompt \"OfficeSight Agent needs your Mac password to set itself up.\" with administrator privileges"
        guard let apple = NSAppleScript(source: source) else { return -1 }
        var err: NSDictionary?
        apple.executeAndReturnError(&err)
        guard let e = err else { return 0 }
        return (e[NSAppleScript.errorNumber] as? Int) ?? -1
    }

    /// The service creates its socket when it starts and the setup window can see it without administrator rights.
    private func running() -> Bool {
        var st = stat()
        return lstat(Paths.socketPath, &st) == 0 && (st.st_mode & S_IFMT) == S_IFSOCK
    }
}
