import Foundation

/// Office rules the admin sets once; every computer keeps a copy and enforces it while the admin app is closed.
public struct Policy: Equatable {
    public var blockedApps: [String] = []
    public var blockedSites: [String] = []
    public var blockUsb = false
    public var shotMinutes = 5
    public var keepDays = 7
    public var version: Int64 = 0
    public var hoursOn = false
    public var from = "09:00", to = "18:00"
    public var days: [Int] = [1, 2, 3, 4, 5, 6]   // 1 = Monday ... 7 = Sunday

    public init() {}

    public func toMsg(_ op: String) -> Msg {
        Msg(op)
            .set("apps", blockedApps.joined(separator: "\n"))
            .set("sites", blockedSites.joined(separator: "\n"))
            .set("usb", blockUsb)
            .set("shotMin", shotMinutes)
            .set("keepDays", keepDays)
            .set("pv", version)
            .set("hoursOn", hoursOn)
            .set("from", from)
            .set("to", to)
            .set("days", days.map(String.init).joined(separator: ","))
    }

    public static func fromMsg(_ m: Msg) -> Policy {
        var p = Policy()
        p.blockedApps = splitApps(m.get("apps"))
        p.blockedSites = splitSites(m.get("sites"))
        p.blockUsb = m.bool("usb")
        p.shotMinutes = max(0, min(120, m.int("shotMin", 5)))
        p.keepDays = max(1, min(90, m.int("keepDays", 7)))
        p.version = m.int64("pv", 0)
        p.hoursOn = m.bool("hoursOn")
        p.from = cleanTime(m.get("from"), "09:00")
        p.to = cleanTime(m.get("to"), "18:00")
        if let d = m.get("days") {
            var seen = Set<Int>()
            p.days = d.split(separator: ",").compactMap { Int($0.trimmingCharacters(in: .whitespaces)) }
                .filter { $0 >= 1 && $0 <= 7 && seen.insert($0).inserted }.sorted()
        }
        return p
    }

    /// "9:5" is refused, "9:05" -> "09:05".
    public static func cleanTime(_ s: String?, _ def: String) -> String {
        let parts = (s ?? "").trimmingCharacters(in: .whitespaces).split(separator: ":")
        guard parts.count == 2, parts[1].count == 2, let h = Int(parts[0]), let m = Int(parts[1]),
              (0...23).contains(h), (0...59).contains(m), parts[0].count <= 2 else { return def }
        return String(format: "%02d:%02d", h, m)
    }

    static func minutes(_ hhmm: String) -> Int {
        let p = hhmm.split(separator: ":")
        return (Int(p.first ?? "0") ?? 0) * 60 + (Int(p.count > 1 ? p[1] : "0") ?? 0)
    }

    /// True when app and website blocks apply right now (always, unless limited to work hours).
    public func blocksActive(_ now: Date = Date(), calendar: Calendar = .current) -> Bool {
        if !hoursOn { return true }
        let wd = calendar.component(.weekday, from: now)      // 1 = Sunday
        let day = wd == 1 ? 7 : wd - 1
        let f = Policy.minutes(from), t = Policy.minutes(to)
        let cur = calendar.component(.hour, from: now) * 60 + calendar.component(.minute, from: now)
        if f == t { return days.contains(day) }
        if f < t { return days.contains(day) && cur >= f && cur < t }
        if cur >= f { return days.contains(day) }
        let prev = day == 1 ? 7 : day - 1
        return cur < t && days.contains(prev)
    }

    public var hoursText: String {
        if !hoursOn { return "All the time" }
        let names = ["", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"]
        let d = days.count == 7 ? "Every day" : days.map { names[$0] }.joined(separator: ", ")
        return "\(d), \(from)–\(to)"
    }

    /// "WhatsApp.exe", " Steam " -> "whatsapp", "steam"
    public static func splitApps(_ text: String?) -> [String] {
        var out: [String] = []
        for raw in (text ?? "").split(whereSeparator: { $0 == "\n" || $0 == "\r" || $0 == "," }) {
            var a = raw.trimmingCharacters(in: .whitespaces).lowercased()
            if a.hasSuffix(".exe") { a = String(a.dropLast(4)) }
            if a.hasSuffix(".app") { a = String(a.dropLast(4)) }
            if a.isEmpty || a.contains("/") || a.contains("\\") || a.contains(":") { continue }
            if !out.contains(a) { out.append(a) }
        }
        return out
    }

    /// "https://www.YouTube.com/watch" -> "youtube.com"
    public static func splitSites(_ text: String?) -> [String] {
        var out: [String] = []
        let ok = try! NSRegularExpression(pattern: "^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$")
        for raw in (text ?? "").split(whereSeparator: { $0 == "\n" || $0 == "\r" || $0 == "," || $0 == " " }) {
            var s = raw.trimmingCharacters(in: .whitespaces).lowercased()
            if let r = s.range(of: "://") { s = String(s[r.upperBound...]) }
            if let i = s.firstIndex(where: { "/?#:".contains($0) }) { s = String(s[..<i]) }
            if s.hasPrefix("www.") { s = String(s.dropFirst(4)) }
            let range = NSRange(s.startIndex..., in: s)
            if ok.firstMatch(in: s, range: range) != nil, !out.contains(s) { out.append(s) }
        }
        return out
    }

    // MARK: file storage: key=value lines, same as the Windows policy.txt

    public func save(to url: URL) throws {
        var text = ""
        for (k, v) in toMsg("policy").fields {
            text += k + "=" + v.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\n", with: "\\n") + "\n"
        }
        let tmp = url.appendingPathExtension("tmp")
        try text.write(to: tmp, atomically: false, encoding: .utf8)
        _ = try? FileManager.default.removeItem(at: url)
        try FileManager.default.moveItem(at: tmp, to: url)
    }

    public static func load(from url: URL) -> Policy {
        guard let text = try? String(contentsOf: url, encoding: .utf8) else { return Policy() }
        let m = Msg()
        for line in text.split(whereSeparator: { $0 == "\n" || $0 == "\r" }) {
            guard let i = line.firstIndex(of: "="), i != line.startIndex else { continue }
            m.set(String(line[..<i]), unescape(String(line[line.index(after: i)...])))
        }
        return fromMsg(m)
    }

    static func unescape(_ s: String) -> String {
        var out = ""
        var it = s.makeIterator()
        while let c = it.next() {
            if c == "\\", let n = it.next() { out.append(n == "n" ? "\n" : n) } else { out.append(c) }
        }
        return out
    }
}
