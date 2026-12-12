import AppKit
import CoreGraphics
import ImageIO
import OfficeSightCore
import ScreenCaptureKit
import UniformTypeIdentifiers

/// Screen pictures of all displays put together, as JPEG.
/// macOS 14+: ScreenCaptureKit. macOS 13: CGDisplayCreateImage, looked up at run time because newer SDKs hide it.
enum Capture {
    /// The union of all displays in global coordinates (points, top-left origin), as CGEvent uses.
    static func desktopBounds() -> CGRect {
        var count: UInt32 = 0
        CGGetActiveDisplayList(0, nil, &count)
        guard count > 0 else { return CGDisplayBounds(CGMainDisplayID()) }
        var ids = [CGDirectDisplayID](repeating: 0, count: Int(count))
        let room = count
        CGGetActiveDisplayList(room, &ids, &count)
        var r = CGRect.null
        for id in ids.prefix(Int(count)) { r = r.union(CGDisplayBounds(id)) }
        return r.isNull ? CGDisplayBounds(CGMainDisplayID()) : r
    }

    static func displays() -> [CGDirectDisplayID] {
        var count: UInt32 = 0
        CGGetActiveDisplayList(0, nil, &count)
        var ids = [CGDirectDisplayID](repeating: 0, count: Int(max(count, 1)))
        let room = count
        CGGetActiveDisplayList(room, &ids, &count)
        return Array(ids.prefix(Int(count)))
    }

    /// Size in pixels of the whole picture at full resolution.
    static func nativeSize() -> (Int, Int) {
        let b = desktopBounds()
        let main = CGMainDisplayID()
        let scale = max(1, Double(CGDisplayPixelsWide(main)) / max(1, Double(CGDisplayBounds(main).width)))
        return (Int(b.width * scale), Int(b.height * scale))
    }

    static var hasPermission: Bool { CGPreflightScreenCaptureAccess() }

    /// A JPEG at most `maxWidth` wide, or nil when macOS doesn't allow screen recording yet.
    static func jpeg(maxWidth: Int, quality: Int) -> (Data, Int, Int)? {
        let bounds = desktopBounds()
        let (nw, nh) = nativeSize()
        guard nw > 0, nh > 0 else { return nil }
        let outW = min(maxWidth, nw)
        let outH = max(1, Int((Double(outW) * Double(nh) / Double(nw)).rounded()))
        let scale = Double(outW) / Double(bounds.width)
        guard let ctx = CGContext(data: nil, width: outW, height: outH, bitsPerComponent: 8, bytesPerRow: 0,
                                  space: CGColorSpaceCreateDeviceRGB(),
                                  bitmapInfo: CGImageAlphaInfo.noneSkipFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)
        else { return nil }
        ctx.setFillColor(CGColor(red: 0, green: 0, blue: 0, alpha: 1))
        ctx.fill(CGRect(x: 0, y: 0, width: outW, height: outH))
        ctx.interpolationQuality = .medium
        var drewAny = false
        for id in displays() {
            let f = CGDisplayBounds(id)
            let pw = max(1, Int((f.width * scale).rounded())), ph = max(1, Int((f.height * scale).rounded()))
            guard let img = displayImage(id, width: pw, height: ph) else { continue }
            let rect = CGRect(x: (f.minX - bounds.minX) * scale, y: (bounds.maxY - f.maxY) * scale,
                              width: f.width * scale, height: f.height * scale)
            ctx.draw(img, in: rect)
            drewAny = true
        }
        guard drewAny, let image = ctx.makeImage() else { return nil }
        guard let data = encode(image, quality: quality) else { return nil }
        return (data, outW, outH)
    }

    static func encode(_ image: CGImage, quality: Int) -> Data? {
        let out = NSMutableData()
        guard let dest = CGImageDestinationCreateWithData(out as CFMutableData, UTType.jpeg.identifier as CFString, 1, nil) else { return nil }
        let q = Double(min(95, max(10, quality))) / 100
        CGImageDestinationAddImage(dest, image, [kCGImageDestinationLossyCompressionQuality: q] as CFDictionary)
        guard CGImageDestinationFinalize(dest) else { return nil }
        return out as Data
    }

    static func displayImage(_ id: CGDirectDisplayID, width: Int, height: Int) -> CGImage? {
        if #available(macOS 14.0, *) {
            if let img = SCKCapture.image(display: id, width: width, height: height) { return img }
        }
        return legacyImage(id)
    }

    private typealias CreateImageFn = @convention(c) (CGDirectDisplayID) -> Unmanaged<CGImage>?
    private static let legacyFn: CreateImageFn? = {
        guard let h = dlopen(nil, RTLD_NOW), let sym = dlsym(h, "CGDisplayCreateImage") else { return nil }
        return unsafeBitCast(sym, to: CreateImageFn.self)
    }()

    static func legacyImage(_ id: CGDirectDisplayID) -> CGImage? {
        guard let fn = legacyFn else { return nil }
        return fn(id)?.takeRetainedValue()
    }
}

@available(macOS 14.0, *)
enum SCKCapture {
    private static let lock = NSLock()
    private static var cached: SCShareableContent?
    private static var cachedAt = Date.distantPast

    private static func content() -> SCShareableContent? {
        lock.lock()
        if let c = cached, Date().timeIntervalSince(cachedAt) < 10 { lock.unlock(); return c }
        lock.unlock()
        let done = DispatchSemaphore(value: 0)
        let result = Box<SCShareableContent?>(nil)
        SCShareableContent.getExcludingDesktopWindows(false, onScreenWindowsOnly: true) { c, _ in
            result.value = c
            done.signal()
        }
        if done.wait(timeout: .now() + 5) == .timedOut { return nil }
        lock.lock()
        cached = result.value
        cachedAt = Date()
        lock.unlock()
        return result.value
    }

    static func image(display id: CGDirectDisplayID, width: Int, height: Int) -> CGImage? {
        guard let content = content(), let display = content.displays.first(where: { $0.displayID == id }) else { return nil }
        let filter = SCContentFilter(display: display, excludingWindows: [])
        let cfg = SCStreamConfiguration()
        cfg.width = width
        cfg.height = height
        cfg.showsCursor = true
        cfg.scalesToFit = true
        let done = DispatchSemaphore(value: 0)
        let out = Box<CGImage?>(nil)
        SCScreenshotManager.captureImage(contentFilter: filter, configuration: cfg) { img, _ in
            out.value = img
            done.signal()
        }
        if done.wait(timeout: .now() + 5) == .timedOut { return nil }
        return out.value
    }

    static func forget() {
        lock.lock(); cached = nil; lock.unlock()
    }
}
