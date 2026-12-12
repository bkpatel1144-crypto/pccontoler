import Foundation
import OfficeSightCore

/// Everything the service keeps on disk (root only): audit log, minute-by-minute activity, screenshot history.
/// Same file formats as the Windows agent.
final class Store {
    let dir: String
    private let lock = NSLock()

    init(dir: String) {
        self.dir = dir
        let fm = FileManager.default
        for d in [dir, activityDir, shotsDir] {
            try? fm.createDirectory(atPath: d, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        }
    }

    var activityDir: String { dir + "/activity" }
    var shotsDir: String { dir + "/shots" }
    var auditFile: String { dir + "/audit.log" }
    var policyFile: String { dir + "/policy.txt" }

    // MARK: audit

    func audit(_ text: String) {
        append(auditFile, Clock.format("yyyy-MM-dd HH:mm:ss") + "  " + text.replacingOccurrences(of: "\n", with: " ") + "\n")
        trim(auditFile, max: 2_000_000)
    }

    private func append(_ path: String, _ text: String) {
        lock.lock()
        defer { lock.unlock() }
        let data = Data(text.utf8)
        if let h = FileHandle(forWritingAtPath: path) {
            h.seekToEndOfFile()
            h.write(data)
            h.closeFile()
        } else {
            FileManager.default.createFile(atPath: path, contents: data, attributes: [.posixPermissions: 0o600])
        }
    }

    /// Keeps the newest half of a file once it grows past `max` bytes.
    private func trim(_ path: String, max: Int) {
        lock.lock()
        defer { lock.unlock() }
        guard let attrs = try? FileManager.default.attributesOfItem(atPath: path),
              let size = (attrs[.size] as? NSNumber)?.intValue, size > max,
              let data = FileManager.default.contents(atPath: path) else { return }
        var tail = data.suffix(max / 2)
        if let nl = tail.firstIndex(of: 10) { tail = tail.suffix(from: tail.index(after: nl)) }
        try? Data(tail).write(to: URL(fileURLWithPath: path), options: .atomic)
    }

    // MARK: activity: activity/yyyy-MM-dd.tsv, one line per minute: HH:mm \t a|i \t app \t title

    func recordMinute(day: String, minute: String, active: Bool, app: String, title: String) {
        guard Store.dayOk(day), minute.count == 5 else { return }
        let clean = { (s: String) in String(s.replacingOccurrences(of: "\t", with: " ").replacingOccurrences(of: "\n", with: " ")
            .replacingOccurrences(of: "\r", with: " ").prefix(200)) }
        append(activityDir + "/" + day + ".tsv", "\(minute)\t\(active ? "a" : "i")\t\(clean(app))\t\(clean(title))\n")
    }

    static let browsers: Set<String> = ["safari", "google chrome", "firefox", "microsoft edge", "brave browser", "arc",
                                        "opera", "vivaldi", "chromium", "orion", "safari technology preview"]

    func report(_ day: String) throws -> DayReport {
        guard Store.dayOk(day) else { throw RemoteError("Bad date") }
        var r = DayReport(date: day)
        guard let text = try? String(contentsOfFile: activityDir + "/" + day + ".tsv", encoding: .utf8) else { return r }
        var apps: [String: Int] = [:], sites: [String: Int] = [:]
        var seen = Set<String>()
        for line in text.split(whereSeparator: { $0 == "\n" || $0 == "\r" }) {
            let p = line.split(separator: "\t", omittingEmptySubsequences: false).map(String.init)
            guard p.count >= 2, p[0].count == 5, seen.insert(p[0]).inserted,
                  let hour = Int(p[0].prefix(2)), hour >= 0, hour < 24 else { continue }
            if p[1] == "a" {
                r.activeMinutes += 1
                r.hours[hour] += 1
                if r.first.isEmpty { r.first = p[0] }
                r.last = p[0]
                let app = p.count > 2 ? p[2] : ""
                apps[app.isEmpty ? "Other" : app, default: 0] += 1
                if Store.browsers.contains(app.lowercased()), p.count > 3 { sites[Store.pageName(p[3], app: app), default: 0] += 1 }
            } else {
                r.idleMinutes += 1
            }
        }
        let top = { (d: [String: Int]) in Array(d.sorted { $0.value != $1.value ? $0.value > $1.value : $0.key < $1.key }.prefix(20)).map { ($0.key, $0.value) } }
        r.apps = top(apps)
        r.sites = top(sites)
        return r
    }

    /// "YouTube – Google Chrome – Anna" → "YouTube"
    static func pageName(_ title: String, app: String) -> String {
        var t = title.trimmingCharacters(in: .whitespaces)
        let suffixes = [" - " + app, " — " + app, " – " + app, " - Google Chrome", " - Microsoft Edge", " — Mozilla Firefox",
                        " - Mozilla Firefox", " - Brave", " - Opera", " - Vivaldi"]
        var changed = true
        while changed {
            changed = false
            for s in suffixes where t.lowercased().hasSuffix(s.lowercased()) {
                t = String(t.dropLast(s.count)).trimmingCharacters(in: .whitespaces)
                changed = true
            }
            // Chrome and Edge add " - Profile name" before the browser name; drop a trailing " - Person 1" style part once.
            if let r = t.range(of: " - Person \\d+$", options: .regularExpression) { t.removeSubrange(r); changed = true }
        }
        return t.isEmpty ? "(new tab)" : t
    }

    func pruneActivity(keepDays: Int = 60) {
        prune(activityDir, keepDays: keepDays) { name in name.hasSuffix(".tsv") ? String(name.dropLast(4)) : nil }
    }

    // MARK: screenshots: shots/yyyy-MM-dd/HHmmss.jpg

    func saveShot(_ jpeg: Data, at date: Date = Date()) {
        let d = shotsDir + "/" + Clock.day(date)
        try? FileManager.default.createDirectory(atPath: d, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        FileManager.default.createFile(atPath: d + "/" + Clock.format("HHmmss", date) + ".jpg", contents: jpeg, attributes: [.posixPermissions: 0o600])
    }

    func shots(_ day: String) throws -> [String] {
        guard Store.dayOk(day) else { throw RemoteError("Bad date") }
        let names = (try? FileManager.default.contentsOfDirectory(atPath: shotsDir + "/" + day)) ?? []
        return names.filter { $0.hasSuffix(".jpg") }.map { String($0.dropLast(4)) }.filter(Store.nameOk).sorted()
    }

    func shot(_ day: String, _ name: String) throws -> Data {
        guard Store.dayOk(day), Store.nameOk(name) else { throw RemoteError("Bad screenshot name") }
        guard let d = FileManager.default.contents(atPath: shotsDir + "/" + day + "/" + name + ".jpg") else {
            throw RemoteError("That screenshot was deleted.")
        }
        return d
    }

    func pruneShots(keepDays: Int) {
        prune(shotsDir, keepDays: max(1, keepDays)) { Store.dayOk($0) ? $0 : nil }
    }

    private func prune(_ folder: String, keepDays: Int, day: (String) -> String?) {
        guard let cutoff = Calendar.current.date(byAdding: .day, value: -keepDays, to: Date()) else { return }
        let limit = Clock.day(cutoff)
        for name in (try? FileManager.default.contentsOfDirectory(atPath: folder)) ?? [] {
            if let d = day(name), d < limit { try? FileManager.default.removeItem(atPath: folder + "/" + name) }
        }
    }

    static func dayOk(_ s: String) -> Bool { s.range(of: "^\\d{4}-\\d{2}-\\d{2}$", options: .regularExpression) != nil }
    static func nameOk(_ s: String) -> Bool { s.range(of: "^\\d{6}$", options: .regularExpression) != nil }
}

/// Messages and alerts waiting for the admin, cleared when the admin reads them.
final class Queue {
    private var items: [String] = []
    private let lock = NSLock()
    let limit: Int

    init(limit: Int = 200) { self.limit = limit }

    func add(_ line: String) {
        lock.lock()
        items.append(line)
        if items.count > limit { items.removeFirst(items.count - limit) }
        lock.unlock()
    }

    var count: Int { lock.lock(); defer { lock.unlock() }; return items.count }

    func take() -> String {
        lock.lock()
        defer { lock.unlock() }
        let all = items.joined(separator: "\n")
        items.removeAll()
        return all
    }
}
