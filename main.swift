// RAMTree: see which apps use this Mac's memory as a live circle or as bars.
//
// Build:       ./build.sh
// Self-check:  ~/Applications/RAMTree.app/Contents/MacOS/RAMTree --test
// Text only:   ... --list
// README art:  ... --screenshots docs   (made-up sample data, not your apps)
//
// Update now:  ... --update   (what "Install and Restart" does, without asking)
//
// Nothing is quit unless you confirm it. The only thing it contacts is GitHub, to look for a newer version.
import AppKit
import CryptoKit

/// Memory in the same binary units Activity Monitor uses.
func sizeText(_ bytes: Int64) -> String {
    let units = ["bytes", "KB", "MB", "GB", "TB"]
    var b = Double(bytes), i = 0
    while b >= 999.5 && i < 4 { b /= 1024; i += 1 }
    return String(format: i > 2 && b < 100 ? "%.1f " : "%.0f ", b) + units[i]
}

func percentText(_ n: Int64, _ total: Int64) -> String {
    let p = total > 0 ? Double(n) / Double(total) * 100 : 0
    return p > 0 && p < 0.1 ? "<0.1%" : String(format: "%.1f%%", p)
}

// MARK: - Sampling

/// Which app a program belongs to: the first ".app" in its path, so helpers count towards the app that contains them.
func owner(_ path: String) -> (app: String, bundle: String)? {
    var bundle = ""
    for part in path.split(separator: "/") {
        bundle += "/" + part
        if part.hasSuffix(".app") && part.count > 4 { return (String(part.dropLast(4)), bundle) }
    }
    return nil
}

func isSystem(_ path: String) -> Bool {
    if path.hasPrefix("/usr/local/") { return false }
    return ["/System/", "/usr/", "/sbin/", "/bin/", "/Library/Apple/"].contains { path.hasPrefix($0) }
}

/// What a Chromium/Electron helper does, from its --type flags; "" for anything else.
func role(_ args: [String]) -> String {
    func value(_ flag: String) -> String? { args.first { $0.hasPrefix(flag) }.map { String($0.dropFirst(flag.count)) } }
    guard let type = value("--type=") else { return "" }
    if args.contains("--extension-process") { return "extension" }
    if type == "renderer" { return "tab / window" }
    if type == "gpu-process" { return "graphics (GPU)" }
    if let sub = value("--utility-sub-type=")?.split(separator: ".").first { return sub + " service" }
    return type
}

func arguments(_ pid: pid_t) -> [String] {
    var mib = [CTL_KERN, KERN_PROCARGS2, pid], size = 0
    guard sysctl(&mib, 3, nil, &size, nil, 0) == 0, size > 4 else { return [] }
    var raw = [UInt8](repeating: 0, count: size)
    guard sysctl(&mib, 3, &raw, &size, nil, 0) == 0, size > 4 else { return [] }
    // Layout: argument count, program path, padding, arguments, then the environment (which is left alone).
    let count = raw.withUnsafeBytes { Int($0.loadUnaligned(as: Int32.self)) }
    let parts = raw[4..<size].split(separator: 0, maxSplits: max(0, count) + 1)
    return parts.dropFirst().prefix(max(0, count)).map { String(decoding: $0, as: UTF8.self) }
}

/// Memory use and start time of one process, or nil when it is gone or belongs to another user.
func usage(_ pid: pid_t) -> (size: Int64, started: UInt64)? {
    var info = rusage_info_v4()
    let error = withUnsafeMutablePointer(to: &info) {
        $0.withMemoryRebound(to: rusage_info_t?.self, capacity: 1) { proc_pid_rusage(pid, RUSAGE_INFO_V4, $0) }
    }
    return error == 0 ? (Int64(info.ri_phys_footprint), info.ri_proc_start_abstime) : nil
}

func programPath(_ pid: pid_t) -> String {
    withUnsafeTemporaryAllocation(byteCount: 4 * Int(MAXPATHLEN), alignment: 1) {
        let n = proc_pidpath(pid, $0.baseAddress, UInt32($0.count))
        return n > 0 ? String(decoding: $0[..<Int(n)], as: UTF8.self) : ""
    }
}

final class Proc {
    let pid: pid_t, started: UInt64
    var path: String { didSet { if path != oldValue { app = owner(path) } } }
    private(set) var app: (app: String, bundle: String)?  // worked out once, not on every reading
    var size: Int64 = 0, looks = 0
    lazy var job = role(arguments(pid))
    var name: String { path.isEmpty ? "Process \(pid)" : (path as NSString).lastPathComponent }
    init(pid: pid_t, started: UInt64, path: String) { (self.pid, self.started, self.path, app) = (pid, started, path, owner(path)) }
}

/// Reads every process. Paths are remembered, so a repeat reading is one cheap call per process.
final class Sampler {
    private(set) var procs: [pid_t: Proc] = [:]
    private(set) var hidden: [pid_t] = []  // processes of other users, which macOS does not let us measure
    private var pids = [pid_t](repeating: 0, count: 4096)

    func read() {
        var n = Int(proc_listallpids(&pids, Int32(pids.count * MemoryLayout<pid_t>.size)))
        while n >= pids.count {
            pids = [pid_t](repeating: 0, count: pids.count * 2)
            n = Int(proc_listallpids(&pids, Int32(pids.count * MemoryLayout<pid_t>.size)))
        }
        var next: [pid_t: Proc] = [:]
        next.reserveCapacity(max(0, n))
        hidden.removeAll(keepingCapacity: true)
        for pid in pids.prefix(max(0, n)) where pid > 0 {
            guard let now = usage(pid) else {
                if errno == EPERM { hidden.append(pid) }
                continue
            }
            let p: Proc
            if let old = procs[pid], old.started == now.started {
                p = old
                // Look twice: the first reading can catch a process just before it becomes another program.
                if p.looks < 2 { p.path = programPath(pid) }
            } else {
                p = Proc(pid: pid, started: now.started, path: programPath(pid))
            }
            p.looks += 1
            p.size = now.size
            next[pid] = p
        }
        procs = next
    }
}

struct Memory {
    var total: Int64 = 0, used: Int64 = 0
    var demand: Int64 = 0  // like `used`, but with compressed memory at its full size, which is how processes are measured
    private static let host = mach_host_self()

    init?() {
        var v = vm_statistics64(), count = mach_msg_type_number_t(MemoryLayout<vm_statistics64>.size / MemoryLayout<integer_t>.size)
        let error = withUnsafeMutablePointer(to: &v) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { host_statistics64(Self.host, HOST_VM_INFO64, $0, &count) }
        }
        guard error == KERN_SUCCESS else { return nil }
        let page = Int64(getpagesize())
        let plain = Int64(v.internal_page_count) - Int64(v.purgeable_count) + Int64(v.wire_count)
        total = Int64(ProcessInfo.processInfo.physicalMemory)
        used = min(total, (plain + Int64(v.compressor_page_count)) * page)
        demand = (plain + Int64(v.total_uncompressed_pages_in_compressor)) * page
    }
}

/// Memory of every process as `top` sees it. It may look at other users' processes, but one reading costs
/// about half a second of CPU, so it only runs while the system view is open.
func readTop() -> [pid_t: Int64] {
    let task = Process(), pipe = Pipe()
    task.executableURL = URL(fileURLWithPath: "/usr/bin/top")
    task.arguments = ["-l", "1", "-stats", "pid,mem"]
    task.standardOutput = pipe
    task.standardError = FileHandle.nullDevice
    guard (try? task.run()) != nil else { return [:] }
    let text = String(decoding: pipe.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
    task.waitUntilExit()
    return parseTop(text)
}

func parseTop(_ text: String) -> [pid_t: Int64] {
    var out: [pid_t: Int64] = [:]
    for line in text.split(separator: "\n") {
        let f = line.split(separator: " ")
        guard f.count == 2, let pid = pid_t(f[0]) else { continue }
        let mem = f[1].filter { $0 != "+" && $0 != "-" }
        guard let shift = ["B": 0, "K": 10, "M": 20, "G": 30][mem.last ?? " "], let n = Double(mem.dropLast()) else { continue }
        out[pid] = Int64(n * Double(1 << shift))
    }
    return out
}

struct Group {
    let name: String, place: String
    var size: Int64 = 0, procs: [Proc] = []
}

struct Item {
    enum Kind: Hashable { case app(String), background, system, program(String), process(pid_t), kernel, free }
    let name: String, path: String, size: Int64, kind: Kind
    var procs: [Proc] = []  // what Quit would act on; empty when quitting makes no sense
    var opens: Bool {
        switch kind {
        case .app, .program: procs.count > 1
        case .background, .system: true
        default: false
        }
    }
}

/// One reading, split so that every byte in use lands in exactly one place.
struct Snapshot {
    let memory: Memory
    var apps: [String: Group] = [:], background: [String: Group] = [:], system: [String: Group] = [:]  // by bundle or program path

    init(memory: Memory, procs: some Sequence<Proc>) {
        self.memory = memory
        for p in procs {
            if let o = p.app { Self.add(p, &apps, o.bundle, o.app) }
            else if isSystem(p.path) { Self.add(p, &system, p.path, p.name) }
            else { Self.add(p, &background, p.path, p.name) }
        }
    }
    private static func add(_ p: Proc, _ groups: inout [String: Group], _ key: String, _ name: String) {
        groups[key, default: Group(name: name, place: key)].procs.append(p)
        groups[key]!.size += p.size
    }
    /// Adds other users' processes, measured by `top`.
    mutating func add(hidden: [Proc]) {
        for p in hidden { Self.add(p, &system, p.path, p.name) }
    }

    private func sum(_ groups: [String: Group]) -> Int64 { groups.values.reduce(0) { $0 + $1.size } }
    /// Whatever the readable processes do not explain: other users' processes, the kernel and shared memory.
    private var unexplained: Int64 { max(0, memory.demand - sum(apps) - sum(background) - sum(system)) }

    private func items(_ groups: [String: Group], _ kind: (String) -> Item.Kind) -> [Item] {
        groups.map { key, g in
            let count = g.procs.count > 1 ? "\(g.procs.count) processes · " : ""
            return Item(name: g.name, path: count + g.place, size: g.size, kind: kind(key), procs: g.procs)
        }
    }
    private func sorted(_ items: [Item]) -> [Item] { items.sorted { ($0.size, $1.name) > ($1.size, $0.name) } }

    func overview() -> [Item] {
        var out = items(apps) { .app($0) }
        if !background.isEmpty {
            out.append(Item(name: "Background processes", path: "Command line tools and helpers outside any app", size: sum(background), kind: .background))
        }
        out.append(Item(name: "macOS and system", path: "System processes, the kernel and shared memory", size: sum(system) + unexplained, kind: .system))
        out.append(Item(name: "Free memory", path: "Available, or holding files macOS can drop", size: memory.total - memory.used, kind: .free))
        return sorted(out)
    }

    /// What is inside something that opens; nil once it is gone.
    func children(_ kind: Item.Kind) -> [Item]? {
        switch kind {
        case .background: return sorted(items(background) { .program($0) })
        case .system:
            let rest = Item(name: "Kernel and other system memory", path: "Not part of a process that can be measured", size: unexplained, kind: .kernel)
            return sorted(items(system) { .program($0) } + (rest.size > 0 ? [rest] : []))
        case .app(let key), .program(let key):
            guard let g = apps[key] ?? background[key] ?? system[key] else { return nil }
            return sorted(g.procs.map {
                Item(name: $0.name + ($0.job.isEmpty ? "" : " · " + $0.job), path: "Process \($0.pid)", size: $0.size, kind: .process($0.pid), procs: [$0])
            })
        default: return nil
        }
    }
}

/// Asks processes to quit. Returns how many macOS did not let us touch.
func quit(_ procs: [Proc]) -> Int {
    // Skip any process that ended since it was listed: its number may belong to something else by now.
    let alive = procs.filter { p in usage(p.pid).map { $0.started == p.started } ?? (p.started == 0) }
    // Real apps get a normal Quit, so they can offer to save; their helpers follow. A signal would skip that.
    let apps = alive.compactMap { NSRunningApplication(processIdentifier: $0.pid) }.filter { $0.activationPolicy != .prohibited }
    if !apps.isEmpty { return apps.filter { !$0.terminate() }.count }
    return alive.filter { kill($0.pid, SIGTERM) != 0 && errno == EPERM }.count
}

// MARK: - Updates

let updateFeed = URL(string: "https://api.github.com/repos/brandonchanfennimore/RamTree/releases/latest")!
let downloadPage = URL(string: "https://github.com/brandonchanfennimore/RamTree/releases/latest")!
var appVersion: String { Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "0.0" }

struct Failure: LocalizedError {
    let errorDescription: String?
    init(_ text: String) { errorDescription = text }
}

func isNewer(_ a: String, than b: String) -> Bool {
    func parts(_ s: String) -> [Int] { (s.split(separator: ".").map { Int($0) ?? 0 } + [0, 0, 0]).prefix(3).map { $0 } }
    return parts(b).lexicographicallyPrecedes(parts(a))
}

struct Update {
    let version: String, file: URL, sha256: String

    /// Reads GitHub's description of a release.
    init(release: Data) throws {
        struct Release: Decodable {
            struct Asset: Decodable { let name: String, browser_download_url: URL, digest: String? }
            let tag_name: String, assets: [Asset]
        }
        let r = try JSONDecoder().decode(Release.self, from: release)
        guard let a = r.assets.first(where: { $0.name == "RAMTree-mac.zip" }), let digest = a.digest, digest.hasPrefix("sha256:") else {
            throw Failure("The latest release has no download for the Mac.")
        }
        (version, file, sha256) = (r.tag_name.hasPrefix("v") ? String(r.tag_name.dropFirst()) : r.tag_name, a.browser_download_url, String(digest.dropFirst(7)))
    }

    /// The newest release, or nil when this copy is up to date.
    static func find(_ feed: URL = updateFeed) async throws -> Update? {
        let (data, response) = try await URLSession.shared.data(for: URLRequest(url: feed, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 20))
        if let http = response as? HTTPURLResponse, http.statusCode != 200 { throw Failure("GitHub answered with error \(http.statusCode).") }
        let update = try Update(release: data)
        return isNewer(update.version, than: appVersion) ? update : nil
    }

    /// Downloads the new version, checks it, and puts it where this copy is. This copy stays as it is if anything fails.
    func install() async throws {
        func run(_ tool: String, _ arguments: String...) throws {
            let p = Process()
            (p.executableURL, p.arguments, p.standardError) = (URL(fileURLWithPath: tool), arguments, FileHandle.nullDevice)
            try p.run()
            p.waitUntilExit()
            if p.terminationStatus != 0 { throw Failure("The download is damaged.") }
        }
        let (zip, _) = try await URLSession.shared.download(from: file)
        defer { try? FileManager.default.removeItem(at: zip) }
        let sum = SHA256.hash(data: try Data(contentsOf: zip)).map { String(format: "%02x", $0) }.joined()
        guard sum == sha256.lowercased() else { throw Failure("The download is damaged.") }

        let here = Bundle.main.bundleURL
        let temp = try FileManager.default.url(for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: here, create: true)
        defer { try? FileManager.default.removeItem(at: temp) }
        try run("/usr/bin/ditto", "-x", "-k", zip.path, temp.path)
        let new = temp.appendingPathComponent("RAMTree.app")
        try run("/usr/bin/codesign", "--verify", "--strict", new.path)
        let info = NSDictionary(contentsOf: new.appendingPathComponent("Contents/Info.plist"))
        guard info?["CFBundleIdentifier"] as? String == Bundle.main.bundleIdentifier, info?["CFBundleShortVersionString"] as? String == version else {
            throw Failure("The download is not RAMTree \(version).")
        }
        _ = try FileManager.default.replaceItemAt(here, withItemAt: new)
    }

    /// Opens the new copy once this one has ended.
    static func restart() {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/bin/sh")
        p.arguments = ["-c", "while kill -0 \"$0\" 2>/dev/null; do sleep 0.2; done; open \"$1\"", "\(getpid())", Bundle.main.bundleURL.path]
        try? p.run()
        NSApp.terminate(nil)
    }
}

// MARK: - Views

func adaptive(_ light: Int, _ dark: Int) -> NSColor {
    func color(_ v: Int) -> NSColor {
        NSColor(srgbRed: CGFloat(v >> 16) / 255, green: CGFloat(v >> 8 & 255) / 255, blue: CGFloat(v & 255) / 255, alpha: 1)
    }
    return NSColor(name: nil) { $0.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua ? color(dark) : color(light) }
}
let palette = [adaptive(0x257de0, 0x338ced), adaptive(0xf47230, 0xe76624), adaptive(0x00b894, 0x00a888), adaptive(0xf2a600, 0xd28e05),
               adaptive(0xee7fac, 0xe24d8b), adaptive(0x008a17, 0x0aac23), adaptive(0x6a4ce2, 0x9887ef)]
let restColor = adaptive(0xa9adb5, 0x6b6f78), freeColor = adaptive(0xe3e5ea, 0x34373d)

func style(_ size: CGFloat, _ color: NSColor, bold: Bool = false, align: NSTextAlignment = .left,
           cut: NSLineBreakMode = .byTruncatingMiddle) -> [NSAttributedString.Key: Any] {
    let p = NSMutableParagraphStyle()
    p.alignment = align
    p.lineBreakMode = cut
    return [.font: NSFont.monospacedDigitSystemFont(ofSize: size, weight: bold ? .semibold : .regular), .foregroundColor: color, .paragraphStyle: p]
}

struct Slice {
    let name: String, size: Int64, color: NSColor, opens: Bool, labelColor: NSColor
}

/// The chart, as a circle or as bars. It redraws only when the pointer moves onto a different slice.
final class RingView: NSView {
    var slices: [Slice] = [], total: Int64 = 0, centre: Int64 = 0, title = "", canGoBack = false
    var asBar = false { didSet { if asBar != oldValue { needsDisplay = true } } }
    var hover: Int? { didSet { if hover != oldValue { needsDisplay = true } } }
    var onHover: (Int?) -> Void = { _ in }, onOpen: (Int) -> Void = { _ in }, onBack: () -> Void = {}
    override var isFlipped: Bool { true }

    private var radius: CGFloat { min(bounds.width, bounds.height) / 2 - 4 }
    private var hole: CGFloat { radius * 0.575 }

    // Bars: a heading, then one row per slice with its name above its bar.
    private let heading: CGFloat = 64
    private var rowHeight: CGFloat { min(46, (bounds.height - heading) / CGFloat(max(slices.count, 1))) }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(rect: bounds, options: [.mouseMoved, .mouseEnteredAndExited, .activeInKeyWindow], owner: self))
    }

    private func hit(inWindow p: NSPoint) -> (slice: Int?, inHole: Bool) { hit(convert(p, from: nil)) }
    func hit(_ p: NSPoint) -> (slice: Int?, inHole: Bool) {
        if asBar {
            let row = Int(((p.y - heading) / rowHeight).rounded(.down))
            return (bounds.contains(p) && slices.indices.contains(row) ? row : nil, false)
        }
        let x = p.x - bounds.midX, y = p.y - bounds.midY, d = hypot(x, y)
        guard d > hole && d < radius && total > 0 else { return (nil, d <= hole) }
        var angle = atan2(x, -y) / (2 * .pi)
        if angle < 0 { angle += 1 }
        var left = Int64(angle * Double(total))
        for (i, s) in slices.enumerated() where s.size > 0 {
            left -= s.size
            if left < 0 { return (i, false) }
        }
        return (nil, false)
    }
    /// The slices moved under a still pointer, so look again.
    func updateHover() { if hover != nil, let window { onHover(hit(inWindow: window.mouseLocationOutsideOfEventStream).slice) } }
    override func mouseMoved(with event: NSEvent) {
        let at = hit(inWindow: event.locationInWindow)
        let clickable = at.slice.map { slices[$0].opens } ?? (at.inHole && canGoBack)
        (clickable ? NSCursor.pointingHand : .arrow).set()
        if at.slice != hover { onHover(at.slice) }
    }
    override func mouseExited(with event: NSEvent) { NSCursor.arrow.set(); onHover(nil) }
    override func mouseUp(with event: NSEvent) {
        let at = hit(inWindow: event.locationInWindow)
        if let i = at.slice { if slices[i].opens { onOpen(i) } } else if at.inHole && canGoBack { onBack() }
    }

    override func draw(_ dirty: NSRect) { if asBar { drawBars() } else { drawRing() } }

    private func drawBars() {
        let w = bounds.width, valueWidth: CGFloat = 80, thick = min(16, rowHeight - 20)
        (sizeText(centre) as NSString).draw(in: NSRect(x: 0, y: 0, width: w, height: 36), withAttributes: style(28, .labelColor, bold: true))
        (title as NSString).draw(in: NSRect(x: 0, y: 36, width: w, height: 18), withAttributes: style(13, .secondaryLabelColor))
        let largest = Double(max(slices.map(\.size).max() ?? 0, 1))
        for (i, s) in slices.enumerated() {
            let y = heading + CGFloat(i) * rowHeight, length = max(2, (w - valueWidth) * Double(s.size) / largest)
            (s.name as NSString).draw(in: NSRect(x: 0, y: y, width: w - 60, height: 17), withAttributes: style(13, .labelColor))
            if hover == i {
                (percentText(s.size, total) as NSString).draw(in: NSRect(x: w - 60, y: y, width: 60, height: 17),
                                                              withAttributes: style(13, .secondaryLabelColor, align: .right))
            }
            s.color.withAlphaComponent(hover == nil || hover == i ? 1 : 0.35).setFill()
            // Rounded at the end, square at the baseline.
            let bar = NSRect(x: 0, y: y + 18, width: length, height: thick), r = min(4, length / 2, thick / 2)
            let shape = NSBezierPath()
            shape.move(to: bar.origin)
            shape.appendArc(from: NSPoint(x: bar.maxX, y: bar.minY), to: NSPoint(x: bar.maxX, y: bar.maxY), radius: r)
            shape.appendArc(from: NSPoint(x: bar.maxX, y: bar.maxY), to: NSPoint(x: bar.minX, y: bar.maxY), radius: r)
            shape.line(to: NSPoint(x: bar.minX, y: bar.maxY))
            shape.close()
            shape.fill()
            (sizeText(s.size) as NSString).draw(in: NSRect(x: length + 8, y: bar.midY - 8, width: valueWidth - 8, height: 16),
                                                withAttributes: style(12, .secondaryLabelColor))
        }
    }

    private func drawRing() {
        let c = NSPoint(x: bounds.midX, y: bounds.midY), mid = (radius + hole) / 2
        if total == 0 {
            let ring = NSBezierPath(ovalIn: NSRect(x: c.x - mid, y: c.y - mid, width: mid * 2, height: mid * 2))
            ring.lineWidth = radius - hole
            freeColor.setStroke()
            ring.stroke()
        }
        var start = -90.0
        for (i, s) in slices.enumerated() where s.size > 0 {
            let sweep = Double(s.size) / Double(total) * 360, end = start + sweep
            let path = NSBezierPath()
            path.appendArc(withCenter: c, radius: radius, startAngle: start, endAngle: end)
            path.appendArc(withCenter: c, radius: hole, startAngle: end, endAngle: start, clockwise: true)
            path.close()
            s.color.withAlphaComponent(hover == nil || hover == i ? 1 : 0.35).setFill()
            path.fill()
            if sweep < 359.9 {
                NSColor.windowBackgroundColor.setStroke()
                path.lineWidth = 2
                path.stroke()
            }
            if sweep > 17 {
                let a = (start + sweep / 2) * .pi / 180
                ("\(Int((Double(s.size) / Double(total) * 100).rounded()))%" as NSString).draw(
                    in: NSRect(x: c.x + mid * cos(a) - 30, y: c.y + mid * sin(a) - 8, width: 60, height: 16),
                    withAttributes: style(13, s.labelColor, bold: true, align: .center))
            }
            start = end
        }
        let s = hover.map { slices[$0] }, w = hole * 1.6
        func line(_ text: String, _ y: CGFloat, _ h: CGFloat, _ attributes: [NSAttributedString.Key: Any]) {
            (text as NSString).draw(in: NSRect(x: c.x - w / 2, y: c.y + y, width: w, height: h), withAttributes: attributes)
        }
        line(sizeText(s?.size ?? centre), -34, 40, style(30, .labelColor, bold: true, align: .center))
        line(s?.name ?? title, 8, 20, style(13, .secondaryLabelColor, align: .center))
        if let s { line(percentText(s.size, total), 30, 20, style(13, .secondaryLabelColor, align: .center)) }
        else if canGoBack { line("Go back", 30, 20, style(13, .controlAccentColor, align: .center)) }
    }
}

/// One row, drawn directly instead of built from five subviews.
final class RowView: NSView {
    static let name = style(14, .labelColor), link = style(14, .controlAccentColor), path = style(12, .secondaryLabelColor)
    static let size = style(14, .labelColor, align: .right), percent = style(12, .secondaryLabelColor, align: .right)
    var item: Item?, pathText = "", percentText = "", color = restColor
    var lit = false { didSet { if lit != oldValue { needsDisplay = true } } }
    override var isFlipped: Bool { true }

    override func draw(_ dirty: NSRect) {
        guard let item else { return }
        if lit {
            NSColor.labelColor.withAlphaComponent(0.07).setFill()
            NSBezierPath(roundedRect: bounds, xRadius: 8, yRadius: 8).fill()
        }
        color.setFill()
        NSBezierPath(roundedRect: NSRect(x: 10, y: 10, width: 12, height: 12), xRadius: 3, yRadius: 3).fill()
        let right: CGFloat = 90, w = bounds.width - 32 - right - 20
        (item.name as NSString).draw(in: NSRect(x: 32, y: 6, width: w, height: 19), withAttributes: item.opens ? Self.link : Self.name)
        (pathText as NSString).draw(in: NSRect(x: 32, y: 26, width: w, height: 16), withAttributes: Self.path)
        let x = bounds.width - right - 10
        (sizeText(item.size) as NSString).draw(in: NSRect(x: x, y: 6, width: right, height: 19), withAttributes: Self.size)
        (percentText as NSString).draw(in: NSRect(x: x, y: 26, width: right, height: 16), withAttributes: Self.percent)
    }
}

final class ListView: NSTableView {
    var onHover: (Int?) -> Void = { _ in }, onReturn: () -> Void = {}
    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.filter { $0.owner === self && $0.options.contains(.mouseMoved) }.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.mouseMoved, .mouseEnteredAndExited, .activeInKeyWindow, .inVisibleRect], owner: self))
    }
    override func mouseMoved(with event: NSEvent) { hover(event.locationInWindow) }
    func hover(_ inWindow: NSPoint) {
        let r = row(at: convert(inWindow, from: nil))
        onHover(r < 0 ? nil : r)
    }
    override func mouseExited(with event: NSEvent) { onHover(nil) }
    override func keyDown(with event: NSEvent) {
        if event.keyCode == 36 || event.keyCode == 76 { onReturn() } else { super.keyDown(with: event) }
    }
}

/// Lays out with plain frames; there is no constraint solver to run.
final class RootView: NSView {
    var arrange: (NSSize) -> Void = { _ in }
    override var isFlipped: Bool { true }
    override func setFrameSize(_ size: NSSize) { super.setFrameSize(size); arrange(size) }
}

// MARK: - App

final class App: NSObject, NSApplicationDelegate, NSWindowDelegate, NSTableViewDataSource, NSTableViewDelegate, NSMenuItemValidation {
    struct Place {
        let node: Item.Kind?, name: String, skip: Int  // no node: the overview
    }
    var window: NSWindow!
    let root = RootView(), ring = RingView(), list = ListView(), scroll = NSScrollView(), crumbs = NSPathControl()
    lazy var back = NSButton(title: "Back", target: self, action: #selector(goBack))
    lazy var quitButton = NSButton(title: "Quit…", target: self, action: #selector(quitSelected))
    lazy var views = NSSegmentedControl(labels: ["Circle", "Bars"], trackingMode: .selectOne, target: self, action: #selector(pickView))
    lazy var help = NSButton(title: "How Memory Is Measured", target: self, action: #selector(showHelp))

    let sampler = Sampler()
    var snapshot: Snapshot?, trail = [Place(node: nil, name: "This Mac", skip: 0)]
    var items: ArraySlice<Item> = [], slices: [Slice] = [], total: Int64 = 0, colored = 0, litRow: Int?
    var colorOf: [Item.Kind: Int] = [:]  // palette index by item, so colours stay put while the order changes
    var timer: Timer?
    var asBar = UserDefaults.standard.bool(forKey: "asBar")
    var sample: Snapshot?  // shown instead of this Mac's own memory, for the README pictures
    var hidden: [Proc] = [], topTime = -Double.infinity, topRunning = false

    func applicationDidFinishLaunching(_ note: Notification) {
        buildMenu()
        for v in [ring, scroll, crumbs, back, views, quitButton, help] as [NSView] { root.addSubview(v) }
        let column = NSTableColumn()
        column.resizingMask = .autoresizingMask
        list.addTableColumn(column)
        list.headerView = nil
        list.rowHeight = 48
        list.style = .plain
        list.backgroundColor = .clear
        list.dataSource = self
        list.delegate = self
        list.target = self
        list.action = #selector(clickRow)
        list.menu = NSMenu()
        list.menu!.addItem(withTitle: "Quit…", action: #selector(quitRow), keyEquivalent: "").target = self
        list.menu!.addItem(withTitle: "Show in Finder", action: #selector(revealRow), keyEquivalent: "").target = self
        list.setAccessibilityLabel("Memory use, largest first")
        list.onReturn = { [unowned self] in open(row: list.selectedRow) }
        list.onHover = { [unowned self] row in highlight(row: row, slice: row.flatMap { $0 < colored ? $0 : nil }) }
        scroll.documentView = list
        scroll.hasVerticalScroller = true
        scroll.drawsBackground = false
        ring.onHover = { [unowned self] i in highlight(row: i.flatMap { $0 < colored ? $0 : nil }, slice: i) }
        ring.onOpen = { [unowned self] i in i < colored ? open(row: i) : openRest() }
        ring.onBack = { [unowned self] in goBack() }
        ring.setAccessibilityElement(true)
        ring.setAccessibilityRole(.image)
        crumbs.isEditable = false
        crumbs.refusesFirstResponder = true
        crumbs.target = self
        crumbs.action = #selector(clickCrumb)
        root.arrange = { [unowned self] in arrange($0) }
        views.setAccessibilityLabel("Chart type")
        ring.asBar = asBar
        views.selectedSegment = asBar ? 1 : 0

        window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 1040, height: 640),
                          styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
        window.title = "RAMTree"
        window.contentMinSize = NSSize(width: 720, height: 460)
        window.isReleasedWhenClosed = false
        window.contentView = root
        window.delegate = self
        window.center()
        if sample == nil { window.setFrameAutosaveName("main") }
        go(trail)
        window.makeKeyAndOrderFront(nil)
        window.makeFirstResponder(list)
        NSApp.activate()
        if sample == nil && appVersion != "0.0" { lookForUpdate(asked: false) }
    }
    func applicationShouldTerminateAfterLastWindowClosed(_ app: NSApplication) -> Bool { true }
    func applicationSupportsSecureRestorableState(_ app: NSApplication) -> Bool { true }

    /// Reads only while the window can be seen; covered, minimised or hidden, the app does nothing at all.
    func windowDidChangeOcclusionState(_ note: Notification) {
        let visible = window.occlusionState.contains(.visible)
        if visible == (timer != nil) { return }
        timer?.invalidate()
        timer = nil
        guard visible else { return }
        refresh()
        timer = Timer.scheduledTimer(withTimeInterval: 3, repeats: true) { [unowned self] _ in refresh() }
        timer!.tolerance = 1
    }

    func buildMenu() {
        let bar = NSMenu()
        func menu(_ title: String, _ entries: [(String, Selector, String)]) {
            let m = NSMenu(title: title)
            for (name, action, key) in entries { m.addItem(withTitle: name, action: action, keyEquivalent: key) }
            bar.addItem(withTitle: title, action: nil, keyEquivalent: "").submenu = m
        }
        menu("RAMTree", [("About RAMTree", #selector(NSApplication.orderFrontStandardAboutPanel(_:)), ""),
                         ("Check for Updates…", #selector(checkForUpdates), ""),
                         ("Hide RAMTree", #selector(NSApplication.hide(_:)), "h"),
                         ("Quit RAMTree", #selector(NSApplication.terminate(_:)), "q")])
        menu("View", [("Show as Circle", #selector(showCircle), "1"), ("Show as Bars", #selector(showBars), "2"), ("Back", #selector(goBack), "["), ("Refresh Now", #selector(refreshNow), "r")])
        menu("Window", [("Minimize", #selector(NSWindow.performMiniaturize(_:)), "m"), ("Close", #selector(NSWindow.performClose(_:)), "w")])
        NSApp.mainMenu = bar
    }
    func validateMenuItem(_ item: NSMenuItem) -> Bool {
        switch item.action {
        case #selector(goBack): return trail.count > 1
        case #selector(showCircle): item.state = asBar ? .off : .on; return true
        case #selector(showBars): item.state = asBar ? .on : .off; return true
        case #selector(quitRow):
            let x = self.item(list.clickedRow)
            item.title = x.map { $0.procs.isEmpty ? "Quit…" : "Quit \($0.name)…" } ?? "Quit…"
            return x?.procs.isEmpty == false
        case #selector(revealRow): return self.item(list.clickedRow)?.procs.first?.path.isEmpty == false
        default: return true
        }
    }

    func arrange(_ size: NSSize) {
        let w = size.width, h = size.height, pad: CGFloat = 20
        back.frame = NSRect(x: pad, y: 14, width: 70, height: 28)
        quitButton.frame = NSRect(x: w - pad - 220, y: 14, width: 220, height: 28)
        crumbs.frame = NSRect(x: 100, y: 16, width: w - 100 - 402, height: 24)
        views.frame = NSRect(x: w - pad - 220 - 142, y: 14, width: 130, height: 28)
        let side = min(480, w * 0.42), body = h - 56 - 52
        ring.frame = NSRect(x: pad, y: 56, width: side, height: asBar ? body : min(side, body))
        scroll.frame = NSRect(x: pad + side + 24, y: 56, width: w - side - 24 - pad * 2, height: body)
        help.frame = NSRect(x: pad, y: h - 40, width: 200, height: 28)
    }

    @objc func pickView() { setView(bar: views.selectedSegment == 1) }
    @objc func showCircle() { setView(bar: false) }
    @objc func showBars() { setView(bar: true) }
    func setView(bar: Bool) {
        asBar = bar
        if sample == nil { UserDefaults.standard.set(bar, forKey: "asBar") }
        views.selectedSegment = bar ? 1 : 0
        highlight(row: nil, slice: nil)
        ring.asBar = bar
        arrange(root.bounds.size)
        show()
    }

    // MARK: Reading

    @objc func refreshNow() { topTime = -.infinity; refresh() }
    func refresh() {
        if let sample { snapshot = sample; return show() }
        sampler.read()
        guard let memory = Memory() else { return }
        var s = Snapshot(memory: memory, procs: sampler.procs.values)
        // The place or its parent: a system program was opened from the system view.
        if trail.contains(where: { $0.node == .system }) {
            if !topRunning && ProcessInfo.processInfo.systemUptime - topTime > 60 { startTop() }
            s.add(hidden: hidden)
        }
        snapshot = s
        show()
    }

    func startTop() {
        topRunning = true
        let pids = sampler.hidden
        DispatchQueue.global(qos: .utility).async { [self] in
            let sizes = readTop()
            let found = pids.compactMap { pid -> Proc? in
                guard let size = sizes[pid] else { return nil }
                let p = Proc(pid: pid, started: 0, path: programPath(pid))
                p.size = size
                return p
            }
            DispatchQueue.main.async { [self] in
                (hidden, topRunning, topTime) = (found, false, ProcessInfo.processInfo.systemUptime)
                if timer != nil { refresh() }
            }
        }
    }

    // MARK: Browsing

    func go(_ to: [Place]) {
        trail = to
        colorOf = [:]
        ring.hover = nil
        litRow = nil
        list.deselectAll(nil)
        refresh()
        if !items.isEmpty { list.scrollRowToVisible(0) }
    }

    /// Puts the current reading on screen, keeping the selection and scroll position.
    func show() {
        guard let snapshot else { return }
        var all: [Item] = []
        while let here = trail.last {
            all = here.node.map { snapshot.children($0) ?? [] } ?? snapshot.overview()
            if all.count > here.skip || trail.count == 1 { break }
            trail.removeLast()  // it quit while open
            colorOf = [:]
        }
        let here = trail.last!, selected = item(list.selectedRow)?.kind
        items = all.dropFirst(here.skip)
        total = items.reduce(0) { $0 + $1.size }

        // Colour the biggest items; fold the rest into one slice that can be opened too.
        slices = []
        var top: [Item] = []
        for x in items {
            let used = top.count { $0.kind != .free }
            if x.kind != .free && (used >= palette.count || x.size == 0 || (used > 0 && Double(x.size) < Double(total) * 0.005)) { break }
            top.append(x)
        }
        colorOf = colorOf.filter { key, _ in top.contains { $0.kind == key } }
        for x in top {
            if x.kind == .free {
                slices.append(Slice(name: x.name, size: x.size, color: freeColor, opens: false, labelColor: .labelColor))
                continue
            }
            let c = colorOf[x.kind] ?? palette.indices.first { !colorOf.values.contains($0) }!
            colorOf[x.kind] = c
            slices.append(Slice(name: x.name, size: x.size, color: palette[c], opens: x.opens, labelColor: c == 3 ? .black : .white))
        }
        colored = slices.count
        let rest = items.dropFirst(colored), restSize = rest.reduce(0) { $0 + $1.size }
        if rest.count == 1, let x = rest.first, restSize > 0 {
            slices.append(Slice(name: x.name, size: x.size, color: restColor, opens: x.opens, labelColor: .white))
            colored += 1
        } else if restSize > 0 {
            slices.append(Slice(name: "\(rest.count.formatted()) smaller items", size: restSize, color: restColor, opens: true, labelColor: .white))
        }

        let overview = trail.count == 1
        (ring.slices, ring.total, ring.canGoBack) = (slices, total, !overview)
        ring.centre = overview ? snapshot.memory.used : total
        ring.title = overview ? "used of \(sizeText(snapshot.memory.total))" : here.name
        if let h = ring.hover, h >= slices.count { ring.hover = nil }
        ring.needsDisplay = true
        ring.setAccessibilityLabel("\(here.name), \(sizeText(ring.centre)) \(overview ? ring.title : ""). The list has the same data.")
        let wasLit = litRow != nil
        if let r = litRow, r >= items.count { litRow = nil }
        list.reloadData()
        if let selected, let i = items.firstIndex(where: { $0.kind == selected }) {
            list.selectRowIndexes([i - items.startIndex], byExtendingSelection: false)
        } else { list.deselectAll(nil) }
        // Rows and slices may have moved under a still pointer.
        if wasLit || ring.hover != nil {
            let p = window.mouseLocationOutsideOfEventStream
            if scroll.frame.contains(root.convert(p, from: nil)) { list.hover(p) } else { ring.updateHover() }
        }
        back.isEnabled = !overview
        if crumbs.pathItems.map(\.title) != trail.map(\.name) {
            crumbs.pathItems = trail.map { let item = NSPathControlItem(); item.title = $0.name; return item }
        }
        updateQuit()
    }

    func item(_ row: Int) -> Item? {
        let i = items.startIndex + row
        return row >= 0 && items.indices.contains(i) ? items[i] : nil
    }
    func open(row: Int) {
        guard let x = item(row), x.opens else { return }
        go(trail + [Place(node: x.kind, name: x.name, skip: 0)])
    }
    func openRest() {
        guard let here = trail.last else { return }
        go(trail + [Place(node: here.node, name: "Smaller items", skip: here.skip + colored)])
    }
    @objc func goBack() { if trail.count > 1 { go(trail.dropLast()) } }
    @objc func clickRow() { open(row: list.clickedRow) }
    @objc func clickCrumb() {
        guard let hit = crumbs.clickedPathItem, let i = crumbs.pathItems.firstIndex(where: { $0 === hit }), i < trail.count - 1 else { return }
        go(Array(trail[...i]))
    }

    func highlight(row: Int?, slice: Int?) {
        ring.hover = slice
        guard row != litRow else { return }
        for (r, on) in [(litRow, false), (row, true)] {
            if let r, r < list.numberOfRows { (list.view(atColumn: 0, row: r, makeIfNecessary: false) as? RowView)?.lit = on }
        }
        litRow = row
    }

    func numberOfRows(in table: NSTableView) -> Int { items.count }
    func tableViewSelectionDidChange(_ note: Notification) { updateQuit() }
    func tableView(_ table: NSTableView, viewFor column: NSTableColumn?, row: Int) -> NSView? {
        let id = NSUserInterfaceItemIdentifier("row")
        let v = table.makeView(withIdentifier: id, owner: nil) as? RowView ?? RowView()
        guard let x = item(row) else { return v }
        v.identifier = id
        (v.item, v.pathText, v.percentText) = (x, x.path, percentText(x.size, total))
        v.color = row < colored ? slices[row].color : restColor
        v.lit = row == litRow
        v.needsDisplay = true
        v.setAccessibilityElement(true)
        v.setAccessibilityRole(x.opens ? .button : .staticText)
        v.setAccessibilityLabel("\(x.name), \(sizeText(x.size)), \(v.percentText)")
        return v
    }

    // MARK: Updating

    @objc func checkForUpdates() { lookForUpdate(asked: true) }

    /// Runs each time the app opens. Unless you asked, it says nothing when there is no news or no connection.
    func lookForUpdate(asked: Bool) {
        Task { @MainActor in
            do {
                if let update = try await Update.find() { offer(update) }
                else if asked { tell("RAMTree is up to date", "You have version \(appVersion).") }
            } catch { if asked { tell("Could not check for updates", error.localizedDescription) } }
        }
    }

    func offer(_ update: Update) {
        guard window.isVisible, window.attachedSheet == nil else { return }
        let a = NSAlert()
        a.messageText = "RAMTree \(update.version) is available"
        a.informativeText = "You have version \(appVersion). RAMTree will download the new version and reopen."
        a.addButton(withTitle: "Install and Restart")
        a.addButton(withTitle: "Skip for Now").keyEquivalent = "\u{1b}"
        a.beginSheetModal(for: window) { [self] in
            guard $0 == .alertFirstButtonReturn else { return }
            window.subtitle = "Downloading update…"
            Task { @MainActor in
                do {
                    try await update.install()
                    Update.restart()
                } catch {
                    window.subtitle = ""
                    let b = NSAlert()
                    b.messageText = "RAMTree could not be updated"
                    b.informativeText = "\(error.localizedDescription) Your current version still works. You can also download the new one yourself."
                    b.addButton(withTitle: "Open Download Page")
                    b.addButton(withTitle: "Cancel")
                    guard window.attachedSheet == nil else { return }
                    b.beginSheetModal(for: window) { if $0 == .alertFirstButtonReturn { NSWorkspace.shared.open(downloadPage) } }
                }
            }
        }
    }

    func tell(_ title: String, _ text: String) {
        guard window.isVisible, window.attachedSheet == nil else { return }
        let a = NSAlert()
        (a.messageText, a.informativeText) = (title, text)
        a.beginSheetModal(for: window)
    }

    // MARK: Quitting

    /// The selected row, or else the app that is open.
    var quitTarget: (name: String, procs: [Proc])? {
        if let x = item(list.selectedRow) { return x.procs.isEmpty ? nil : (x.name, x.procs) }
        guard let node = trail.last?.node, let place = trail.last(where: { $0.node == node && $0.skip == 0 }) else { return nil }
        switch node {
        case .app(let key), .program(let key):
            return (snapshot?.apps[key] ?? snapshot?.background[key] ?? snapshot?.system[key]).map { (place.name, $0.procs) }
        default: return nil
        }
    }
    func updateQuit() {
        let target = quitTarget
        quitButton.title = target.map { "Quit \($0.name)…" } ?? "Quit…"
        quitButton.isEnabled = target != nil
    }
    @objc func quitSelected() { if let t = quitTarget { confirmQuit(t.name, t.procs) } }
    @objc func quitRow() { if let x = item(list.clickedRow), !x.procs.isEmpty { confirmQuit(x.name, x.procs) } }
    @objc func revealRow() {
        guard let p = item(list.clickedRow)?.procs.first?.path else { return }
        NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: owner(p)?.bundle ?? p)])
    }

    func confirmQuit(_ name: String, _ procs: [Proc]) {
        guard window.attachedSheet == nil else { return }
        let a = NSAlert()
        a.messageText = "Quit \(name)?"
        let size = sizeText(procs.reduce(0) { $0 + $1.size })
        a.informativeText = (procs.count > 1 ? "\(procs.count) processes, " : "") + "\(size)."
            + (procs.contains { isSystem($0.path) } ? " This is part of macOS. Quitting it may make your Mac unstable." : "")
        a.addButton(withTitle: "Quit").hasDestructiveAction = true
        a.addButton(withTitle: "Cancel")
        a.beginSheetModal(for: window) { [self] in
            guard $0 == .alertFirstButtonReturn else { return }
            let refused = RAMTree.quit(procs)
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.8) { [self] in
                refreshNow()
                guard refused > 0, window.attachedSheet == nil else { return }
                let b = NSAlert()
                b.messageText = "\(name) could not be quit"
                b.informativeText = "macOS refused for \(refused) of its processes, usually because they belong to the system or another user."
                b.beginSheetModal(for: window)
            }
        }
    }

    @objc func showHelp() {
        let a = NSAlert()
        a.messageText = "How memory is measured"
        a.informativeText = "Each size is the memory footprint that Activity Monitor shows, including helpers inside the app. macOS compresses memory that is not being used, but a footprint counts it at full size, so the slices can add up to more than the memory in use. Free memory includes files macOS keeps around and can drop at any time.\n\nThe chart updates every 3 seconds and stops while the window is out of sight. System processes of other users are measured once a minute, only while you look at them."
        a.beginSheetModal(for: window)
    }
}

// MARK: - Self-check

func check(_ ok: Bool, _ what: String) { if !ok { print("FAILED: " + what); exit(1) } }

func test() {
    let app = "/Applications/Helium.app/Contents/Frameworks/Helium Helper (Renderer).app/Contents/MacOS/Helium Helper (Renderer)"
    check(owner(app)?.app == "Helium" && owner(app)?.bundle == "/Applications/Helium.app", "helper belongs to the outer app")
    check(owner("/usr/libexec/foo") == nil && owner("/x/a.application/b") == nil, "not an app")
    check(isSystem("/usr/libexec/foo") && !isSystem("/usr/local/bin/node"), "system path")
    check(role(["--type=renderer", "--extension-process"]) == "extension", "extension role")
    check(role(["--type=renderer", "--lang=en"]) == "tab / window", "renderer role")
    check(role(["--type=gpu-process"]) == "graphics (GPU)", "GPU role")
    check(role(["--type=utility", "--utility-sub-type=network.mojom.NetworkService"]) == "network service", "utility role")
    check(role(["--type=utility"]) == "utility" && role(["-x"]) == "", "plain roles")
    check(parseTop("Load Avg: 1\nPID MEM\n414 1190M\n5 12K+\n6 1.5G-\n") == [414: 1190 << 20, 5: 12 << 10, 6: 3 << 29], "top output")
    check(sizeText(1536 << 20) == "1.5 GB" && sizeText(512) == "512 bytes", "size text")
    check(isNewer("1.10", than: "1.9") && isNewer("2.0", than: "1.9.9") && isNewer("1.0.1", than: "1.0"), "newer version")
    check(!isNewer("1.0", than: "1.0.0") && !isNewer("1.0", than: "1.1") && !isNewer("", than: "0.0"), "not a newer version")
    let release = #"{"tag_name":"v1.2","assets":[{"name":"x","browser_download_url":"https://e.com/x"},{"name":"RAMTree-mac.zip","browser_download_url":"https://e.com/z","digest":"sha256:ab"}]}"#
    let update = try? Update(release: Data(release.utf8))
    check(update?.version == "1.2" && update?.file.absoluteString == "https://e.com/z" && update?.sha256 == "ab", "release details")
    check((try? Update(release: Data(release.replacingOccurrences(of: "sha256:ab", with: "").utf8))) == nil, "a download without a checksum was accepted")

    func proc(_ pid: pid_t, _ path: String, _ mb: Int64) -> Proc {
        let p = Proc(pid: pid, started: 1, path: path)
        p.size = mb << 20
        return p
    }
    guard var memory = Memory() else { return check(false, "memory statistics") }
    check(memory.used > 0 && memory.used <= memory.total && memory.demand > 0, "memory statistics")
    (memory.total, memory.used, memory.demand) = (1000 << 20, 600 << 20, 700 << 20)
    var s = Snapshot(memory: memory, procs: [proc(1, app, 100), proc(2, "/Applications/Helium.app/Contents/MacOS/Helium", 200),
                                             proc(3, "/usr/local/bin/node", 50), proc(4, "/usr/libexec/foo", 30)])
    func sizes(_ items: [Item]?) -> [String: Int64] { Dictionary(uniqueKeysWithValues: (items ?? []).map { ($0.name, $0.size >> 20) }) }
    let want: [String: Int64] = ["Helium": 300, "Background processes": 50, "macOS and system": 350, "Free memory": 400]
    check(sizes(s.overview()) == want, "overview \(sizes(s.overview()))")
    s.add(hidden: [proc(5, "/usr/sbin/bar", 120)])
    check(sizes(s.overview()) == want, "measuring other users must not change the total")
    check(sizes(s.children(.system)) == ["foo": 30, "bar": 120, "Kernel and other system memory": 200], "system view")
    check(s.children(.app("/Applications/Helium.app"))?.count == 2 && s.children(.app("/gone.app")) == nil, "app view")

    let chart = RingView()
    chart.frame = NSRect(x: 0, y: 0, width: 400, height: 400)
    chart.slices = [60, 40].map { Slice(name: "", size: $0, color: restColor, opens: false, labelColor: .white) }
    (chart.total, chart.asBar) = (100, true)
    check(chart.hit(NSPoint(x: 5, y: 70)).slice == 0 && chart.hit(NSPoint(x: 5, y: 115)).slice == 1, "bar hit test")
    check(chart.hit(NSPoint(x: 5, y: 10)).slice == nil && chart.hit(NSPoint(x: 5, y: 300)).slice == nil, "bar hit outside rows")
    chart.asBar = false
    check(chart.hit(NSPoint(x: 350, y: 200)).slice == 0 && chart.hit(NSPoint(x: 50, y: 190)).slice == 1, "circle hit test")

    // A real child process: found with its arguments, not touched when its identity differs, then quit.
    let child = Process()
    child.executableURL = URL(fileURLWithPath: "/bin/sleep")
    child.arguments = ["60"]
    try! child.run()
    let sampler = Sampler()
    sampler.read()
    let pid = child.processIdentifier
    guard let p = sampler.procs[pid] else { return check(false, "child not listed") }
    check(p.path == "/bin/sleep" && p.size > 0 && arguments(pid).last == "60", "child details")
    _ = quit([Proc(pid: pid, started: p.started + 1, path: p.path)])
    usleep(100_000)
    check(child.isRunning, "a reused process number was quit")
    check(quit([p]) == 0, "quit refused")
    child.waitUntilExit()
    check(child.terminationReason == .uncaughtSignal, "child did not quit")
    print("ok")
}

// MARK: - README pictures

/// Made-up apps, so that the pictures do not show what anyone really runs.
func sampleSnapshot() -> Snapshot? {
    guard var memory = Memory() else { return nil }
    (memory.total, memory.used, memory.demand) = (16 << 30, 11 << 30, 11 << 30)
    var pid: pid_t = 500
    func proc(_ path: String, _ mb: Int64, _ job: String = "") -> Proc {
        pid += 7
        let p = Proc(pid: pid, started: 1, path: path)
        (p.size, p.job) = (mb << 20, job)
        return p
    }
    let web = "/Applications/Browser.app/Contents/", helper = web + "Helpers/Browser Helper.app/Contents/MacOS/Browser Helper"
    var procs = [proc(web + "MacOS/Browser", 610), proc(helper, 420, "graphics (GPU)"), proc(helper, 96, "network service"), proc(helper, 180, "extension")]
    procs += [720, 510, 340, 260, 150].map { proc(helper, $0, "tab / window") }
    for (name, mb) in [("Code Editor", 1480), ("Music", 410), ("Chat", 890), ("Photos", 640), ("Notes", 190), ("Mail", 330), ("Calendar", 120), ("Terminal", 85)] {
        procs.append(proc("/Applications/\(name).app/Contents/MacOS/\(name)", Int64(mb)))
    }
    procs += [proc("/usr/local/bin/node", 310), proc("/usr/local/bin/python3", 140), proc("/usr/libexec/sample", 700)]
    return Snapshot(memory: memory, procs: procs)
}

func screenshots(_ folder: String) {
    let app = NSApplication.shared, delegate = App()
    app.setActivationPolicy(.accessory)
    delegate.sample = sampleSnapshot()
    delegate.applicationDidFinishLaunching(Notification(name: NSApplication.didFinishLaunchingNotification))
    func save(_ name: String, bar: Bool, dark: Bool = false) {
        app.appearance = NSAppearance(named: dark ? .darkAqua : .aqua)
        delegate.setView(bar: bar)
        RunLoop.main.run(until: Date(timeIntervalSinceNow: 0.6))
        let view = delegate.window.contentView!.superview!
        guard let image = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { return check(false, "picture \(name)") }
        view.cacheDisplay(in: view.bounds, to: image)
        let file = URL(fileURLWithPath: folder).appendingPathComponent(name + ".png")
        do { try image.representation(using: .png, properties: [:])!.write(to: file) } catch { check(false, "\(error)") }
        print(file.path)
    }
    save("circle", bar: false)
    save("bar", bar: true)
    save("bar-dark", bar: true, dark: true)
    delegate.open(row: delegate.items.firstIndex { $0.name == "Browser" }!)
    save("inside-app", bar: false)
}

if let i = CommandLine.arguments.firstIndex(of: "--screenshots"), i + 1 < CommandLine.arguments.count {
    screenshots(CommandLine.arguments[i + 1])
} else if let i = CommandLine.arguments.firstIndex(of: "--update") {
    // Another feed can be named after it, for testing.
    let feed = i + 1 < CommandLine.arguments.count ? URL(string: CommandLine.arguments[i + 1])! : updateFeed
    Task.detached {
        do {
            guard let update = try await Update.find(feed) else { print("Up to date (\(appVersion))"); exit(0) }
            try await update.install()
            print("Updated from \(appVersion) to \(update.version)")
            exit(0)
        } catch { print("Not updated: \(error.localizedDescription)"); exit(1) }
    }
    dispatchMain()
} else if CommandLine.arguments.contains("--test") {
    test()
} else if CommandLine.arguments.contains("--list") {
    let sampler = Sampler()
    sampler.read()
    if let memory = Memory() {
        for x in Snapshot(memory: memory, procs: sampler.procs.values).overview() { print(sizeText(x.size), x.name, separator: "\t") }
        print("\(sizeText(memory.used)) used of \(sizeText(memory.total)), \(sampler.procs.count) processes, \(sampler.hidden.count) of other users")
    }
} else {
    let app = NSApplication.shared, delegate = App()
    app.delegate = delegate
    app.run()
}
