import Foundation
import SystemConfiguration
import IOKit
import CoreWLAN
import OfficeSightCore

/// Facts about this Mac for the admin's "Details" window and the `hello` message.
enum Inventory {
    static func sysctlString(_ name: String) -> String {
        var size = 0
        guard sysctlbyname(name, nil, &size, nil, 0) == 0, size > 0 else { return "" }
        var buf = [CChar](repeating: 0, count: size)
        guard sysctlbyname(name, &buf, &size, nil, 0) == 0 else { return "" }
        return String(cString: buf)
    }

    static func sysctlInt(_ name: String) -> Int64 {
        var v: Int64 = 0
        var size = MemoryLayout<Int64>.size
        if sysctlbyname(name, &v, &size, nil, 0) == 0 {
            if size == 4 { return Int64(Int32(truncatingIfNeeded: v)) }
            return v
        }
        return 0
    }

    static var osText: String {
        let v = ProcessInfo.processInfo.operatingSystemVersion
        let name: String
        switch v.majorVersion {
        case 13: name = "Ventura"
        case 14: name = "Sonoma"
        case 15: name = "Sequoia"
        case 26: name = "Tahoe"
        default: name = ""
        }
        let num = v.patchVersion > 0 ? "\(v.majorVersion).\(v.minorVersion).\(v.patchVersion)" : "\(v.majorVersion).\(v.minorVersion)"
        return name.isEmpty ? "macOS \(num)" : "macOS \(name) \(num)"
    }

    static var osBuild: String { sysctlString("kern.osversion") }

    /// "Anna's MacBook Air" as set in System Settings > General > Sharing.
    static var computerName: String {
        if let n = SCDynamicStoreCopyComputerName(nil, nil) as String?, !n.isEmpty { return n }
        return ProcessInfo.processInfo.hostName.components(separatedBy: ".").first ?? "Mac"
    }

    /// The person at the screen right now: (uid, short name). uid 0 / "" when the login window is showing.
    static func consoleUser() -> (uid: uid_t, name: String) {
        var uid: uid_t = 0, gid: gid_t = 0
        guard let n = SCDynamicStoreCopyConsoleUser(nil, &uid, &gid) as String?, n != "loginwindow", uid >= 500 else { return (0, "") }
        return (uid, n)
    }

    static func fullName(of shortName: String) -> String {
        guard !shortName.isEmpty, let pw = getpwnam(shortName), let gecos = pw.pointee.pw_gecos else { return shortName }
        let full = String(cString: gecos).components(separatedBy: ",").first ?? ""
        return full.isEmpty ? shortName : full
    }

    static var primaryMac: String {
        LocalNet.macAddresses().first ?? ""
    }

    /// This Mac's own id: its hardware UUID plus a short hash of the computer name (so a copied disk that was
    /// renamed still counts as a different Mac). It doesn't change when the Mac moves to another Wi-Fi.
    static let machineId: String = {
        let name = computerName.lowercased()
        let hash = Crypto.hmac(Data("officesight-id".utf8), Data(name.utf8)).prefix(4).map { String(format: "%02x", $0) }.joined()
        var uuid = ""
        let service = IOServiceGetMatchingService(kIOMainPortDefault, IOServiceMatching("IOPlatformExpertDevice"))
        if service != 0 {
            if let v = IORegistryEntryCreateCFProperty(service, "IOPlatformUUID" as CFString, kCFAllocatorDefault, 0)?.takeRetainedValue() as? String {
                uuid = v.lowercased()
            }
            IOObjectRelease(service)
        }
        if !Callback.isValidId(uuid) { uuid = primaryMac.replacingOccurrences(of: ":", with: "") }
        if uuid.isEmpty { uuid = "mac" }
        return "m-\(uuid)-\(hash)"
    }()

    /// The network this Mac is on, with the Wi-Fi name when macOS shares it (it needs Location access on macOS 14 and later).
    static var network: NetInfo {
        var n = NetInfo.current()
        wifiLock.lock()
        if Date().timeIntervalSince(wifiAt) > 60 {
            wifiAt = Date()
            wifiName = CWWiFiClient.shared().interface()?.ssid() ?? ""
        }
        n.wifi = wifiName
        wifiLock.unlock()
        return n
    }
    private static let wifiLock = NSLock()
    private static var wifiAt = Date.distantPast
    private static var wifiName = ""

    static var uptimeMinutes: Int {
        var tv = timeval()
        var size = MemoryLayout<timeval>.size
        var mib: [Int32] = [CTL_KERN, KERN_BOOTTIME]
        guard sysctl(&mib, 2, &tv, &size, nil, 0) == 0, tv.tv_sec > 0 else { return 0 }
        return max(0, Int(Date().timeIntervalSince1970) - tv.tv_sec) / 60
    }

    static func disk() -> (totalGB: Int, freeGB: Int) {
        var st = statfs()
        guard statfs("/", &st) == 0 else { return (0, 0) }
        let block = UInt64(st.f_bsize)
        let gb: UInt64 = 1_000_000_000
        // On APFS the data volume holds the free space that matters.
        var data = statfs()
        let free = statfs("/System/Volumes/Data", &data) == 0 ? UInt64(data.f_bavail) * UInt64(data.f_bsize) : UInt64(st.f_bavail) * block
        return (Int(UInt64(st.f_blocks) * block / gb), Int(free / gb))
    }

    static func battery() -> Int {
        guard let out = run("/usr/bin/pmset", ["-g", "batt"]),
              let r = out.range(of: "\\d+%", options: .regularExpression) else { return -1 }
        return Int(out[r].dropLast()) ?? -1
    }

    static var model: String {
        let id = sysctlString("hw.model")
        if let name = run("/usr/sbin/system_profiler", ["SPHardwareDataType", "-detailLevel", "mini"], timeout: 8),
           let line = name.components(separatedBy: "\n").first(where: { $0.contains("Model Name:") }) {
            let n = line.components(separatedBy: "Model Name:").last?.trimmingCharacters(in: .whitespaces) ?? ""
            if !n.isEmpty { return id.isEmpty ? n : "\(n) (\(id))" }
        }
        return id
    }

    static var cpu: String {
        let brand = sysctlString("machdep.cpu.brand_string")
        return brand.isEmpty ? "Apple silicon" : brand
    }

    private static var cachedModel: String?
    private static let modelLock = NSLock()

    static func build(user: String) -> Msg {
        modelLock.lock()
        if cachedModel == nil { cachedModel = model }
        let mdl = cachedModel ?? ""
        modelLock.unlock()
        let d = disk()
        let ips = LocalNet.interfaces().map { $0.ip }
        return Msg("info")
            .set("platform", "macos")
            .set("os", osText)
            .set("osBuild", osBuild)
            .set("model", mdl)
            .set("cpu", cpu)
            .set("cores", Int(sysctlInt("hw.ncpu")))
            .set("ramMB", Int(sysctlInt("hw.memsize") / 1_048_576))
            .set("diskGB", d.totalGB)
            .set("diskFreeGB", d.freeGB)
            .set("uptimeMin", uptimeMinutes)
            .set("ips", ips.joined(separator: ","))
            .set("macs", LocalNet.macAddresses().joined(separator: ","))
            .set("battery", battery())
            .set("user", user)
            .set("machine", computerName)
            .set("v", Const.version)
    }

    /// Runs a tool and returns what it printed, or nil if it failed or took too long.
    @discardableResult
    static func run(_ path: String, _ arguments: [String], timeout: TimeInterval = 15) -> String? {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: path)
        p.arguments = arguments
        let out = Pipe()
        p.standardOutput = out
        p.standardError = FileHandle.nullDevice
        do { try p.run() } catch { return nil }
        let done = DispatchSemaphore(value: 0)
        let data = Box(Data())
        DispatchQueue.global().async {
            data.value = out.fileHandleForReading.readDataToEndOfFile()
            done.signal()
        }
        if done.wait(timeout: .now() + timeout) == .timedOut {
            p.terminate()
            return nil
        }
        p.waitUntilExit()
        guard p.terminationStatus == 0 else { return nil }
        return String(data: data.value, encoding: .utf8)
    }

    /// Runs a tool and returns its exit code.
    @discardableResult
    static func status(_ path: String, _ arguments: [String]) -> Int32 {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: path)
        p.arguments = arguments
        p.standardOutput = FileHandle.nullDevice
        p.standardError = FileHandle.nullDevice
        do { try p.run() } catch { return -1 }
        p.waitUntilExit()
        return p.terminationStatus
    }
}
