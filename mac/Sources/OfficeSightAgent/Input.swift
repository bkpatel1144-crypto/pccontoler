import AppKit
import ApplicationServices
import CoreGraphics

/// Mouse and keyboard from the admin. The admin sends Windows virtual-key codes (PROTOCOL.md); they are mapped to
/// Mac key codes here. Needs the Accessibility permission; without it macOS silently drops the events.
enum Input {
    private static let lock = NSLock()
    private static var flags: CGEventFlags = []
    private static var held: [Int: Bool] = [:]
    private static var leftDown = false, rightDown = false, otherDown = false
    private static var lastClick = Date.distantPast
    private static var lastClickPoint = CGPoint.zero
    private static var clickCount = 1
    private static let source = CGEventSource(stateID: .hidSystemState)

    static var trusted: Bool { AXIsProcessTrusted() }

    static func mouse(x: Double, y: Double, action: String, button: String) {
        lock.lock()
        defer { lock.unlock() }
        let b = Capture.desktopBounds()
        let p = CGPoint(x: b.minX + min(max(x, 0), 1) * (b.width - 1), y: b.minY + min(max(y, 0), 1) * (b.height - 1))
        let btn: CGMouseButton = button == "right" ? .right : (button == "middle" ? .center : .left)
        var type: CGEventType
        switch action {
        case "down":
            if btn == .left {
                let near = abs(p.x - lastClickPoint.x) < 5 && abs(p.y - lastClickPoint.y) < 5
                clickCount = near && Date().timeIntervalSince(lastClick) < NSEvent.doubleClickInterval ? min(clickCount + 1, 3) : 1
                lastClick = Date()
                lastClickPoint = p
                leftDown = true
                type = .leftMouseDown
            } else if btn == .right { rightDown = true; type = .rightMouseDown } else { otherDown = true; type = .otherMouseDown }
        case "up":
            if btn == .left { leftDown = false; type = .leftMouseUp } else if btn == .right { rightDown = false; type = .rightMouseUp } else { otherDown = false; type = .otherMouseUp }
        default:
            type = leftDown ? .leftMouseDragged : (rightDown ? .rightMouseDragged : (otherDown ? .otherMouseDragged : .mouseMoved))
        }
        guard let e = CGEvent(mouseEventSource: source, mouseType: type, mouseCursorPosition: p, mouseButton: btn) else { return }
        if type == .leftMouseDown || type == .leftMouseUp { e.setIntegerValueField(.mouseEventClickState, value: Int64(clickCount)) }
        e.flags = flags
        e.post(tap: .cghidEventTap)
    }

    /// Windows wheel units: 120 = one notch, positive = away from the user (scroll up).
    static func wheel(_ delta: Int) {
        let lines = Int32(max(-30, min(30, (delta * 3) / 120 == 0 ? (delta > 0 ? 1 : -1) : (delta * 3) / 120)))
        guard delta != 0, let e = CGEvent(scrollWheelEvent2Source: source, units: .line, wheelCount: 1, wheel1: lines, wheel2: 0, wheel3: 0) else { return }
        e.flags = flags
        e.post(tap: .cghidEventTap)
    }

    static func key(vk: Int, down: Bool) {
        lock.lock()
        defer { lock.unlock() }
        if modifierFlag(vk) != nil {
            held[vk] = down ? true : nil
            flags = []
            for k in held.keys { if let f = modifierFlag(k) { flags.insert(f) } }
            if let code = KeyMap.mac[vk], let e = CGEvent(keyboardEventSource: source, virtualKey: code, keyDown: down) {
                e.type = .flagsChanged
                e.flags = flags
                e.post(tap: .cghidEventTap)
            }
            return
        }
        guard let code = KeyMap.mac[vk], let e = CGEvent(keyboardEventSource: source, virtualKey: code, keyDown: down) else { return }
        var f = flags
        if KeyMap.arrowsAndFunction.contains(vk) { f.insert(.maskSecondaryFn) }
        e.flags = f
        e.post(tap: .cghidEventTap)
    }

    /// Lets go of everything, so a key held when the admin disconnected doesn't stay down.
    static func releaseAll() {
        lock.lock()
        let keys = Array(held.keys)
        lock.unlock()
        for k in keys { key(vk: k, down: false) }
        lock.lock()
        let l = leftDown, r = rightDown
        lock.unlock()
        if l { mouseUpAtCurrent(.left) }
        if r { mouseUpAtCurrent(.right) }
    }

    private static func mouseUpAtCurrent(_ b: CGMouseButton) {
        let p = CGEvent(source: nil)?.location ?? .zero
        lock.lock()
        if b == .left { leftDown = false } else { rightDown = false }
        lock.unlock()
        CGEvent(mouseEventSource: source, mouseType: b == .left ? .leftMouseUp : .rightMouseUp, mouseCursorPosition: p, mouseButton: b)?.post(tap: .cghidEventTap)
    }

    static func modifierFlag(_ vk: Int) -> CGEventFlags? {
        switch vk {
        case 0x10, 0xA0, 0xA1: return .maskShift
        case 0x11, 0xA2, 0xA3: return .maskControl
        case 0x12, 0xA4, 0xA5: return .maskAlternate
        case 0x5B, 0x5C: return .maskCommand
        default: return nil
        }
    }
}

/// Windows virtual-key code → Mac virtual key code (kVK_*).
enum KeyMap {
    static let arrowsAndFunction: Set<Int> = [0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2E]

    static let mac: [Int: CGKeyCode] = {
        var m: [Int: CGKeyCode] = [:]
        let letters: [Character: CGKeyCode] = [
            "A": 0x00, "S": 0x01, "D": 0x02, "F": 0x03, "H": 0x04, "G": 0x05, "Z": 0x06, "X": 0x07, "C": 0x08, "V": 0x09,
            "B": 0x0B, "Q": 0x0C, "W": 0x0D, "E": 0x0E, "R": 0x0F, "Y": 0x10, "T": 0x11, "O": 0x1F, "U": 0x20, "I": 0x22,
            "P": 0x23, "L": 0x25, "J": 0x26, "K": 0x28, "N": 0x2D, "M": 0x2E,
        ]
        for (ch, code) in letters { m[Int(ch.asciiValue!)] = code }
        let digits: [CGKeyCode] = [0x1D, 0x12, 0x13, 0x14, 0x15, 0x17, 0x16, 0x1A, 0x1C, 0x19]   // 0…9
        for (i, code) in digits.enumerated() { m[0x30 + i] = code }
        let keypad: [CGKeyCode] = [0x52, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5B, 0x5C]   // numpad 0…9
        for (i, code) in keypad.enumerated() { m[0x60 + i] = code }
        let fkeys: [CGKeyCode] = [0x7A, 0x78, 0x63, 0x76, 0x60, 0x61, 0x62, 0x64, 0x65, 0x6D, 0x67, 0x6F]   // F1…F12
        for (i, code) in fkeys.enumerated() { m[0x70 + i] = code }
        let other: [Int: CGKeyCode] = [
            0x08: 0x33,   // Backspace → Delete
            0x09: 0x30,   // Tab
            0x0D: 0x24,   // Enter → Return
            0x10: 0x38, 0xA0: 0x38, 0xA1: 0x3C,   // Shift
            0x11: 0x3B, 0xA2: 0x3B, 0xA3: 0x3E,   // Control
            0x12: 0x3A, 0xA4: 0x3A, 0xA5: 0x3D,   // Alt → Option
            0x5B: 0x37, 0x5C: 0x36,               // Windows key → Command
            0x14: 0x39,   // Caps Lock
            0x1B: 0x35,   // Esc
            0x20: 0x31,   // Space
            0x21: 0x74, 0x22: 0x79, 0x23: 0x77, 0x24: 0x73,   // Page Up, Page Down, End, Home
            0x25: 0x7B, 0x26: 0x7E, 0x27: 0x7C, 0x28: 0x7D,   // arrows
            0x2D: 0x72,   // Insert → Help
            0x2E: 0x75,   // Delete → Forward Delete
            0x6A: 0x43, 0x6B: 0x45, 0x6D: 0x4E, 0x6E: 0x41, 0x6F: 0x4B,   // numpad * + - . /
            0xBA: 0x29, 0xBB: 0x18, 0xBC: 0x2B, 0xBD: 0x1B, 0xBE: 0x2F, 0xBF: 0x2C, 0xC0: 0x32,   // ; = , - . / `
            0xDB: 0x21, 0xDC: 0x2A, 0xDD: 0x1E, 0xDE: 0x27,   // [ \ ] '
            0xE2: 0x0A,   // ISO extra key
        ]
        for (k, v) in other { m[k] = v }
        return m
    }()
}
