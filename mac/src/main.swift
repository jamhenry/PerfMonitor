// ============================================================================
//  main —— 应用入口：悬浮面板 + 菜单栏状态项 + 单实例保护
// ============================================================================

import Cocoa

final class OverlayController: NSObject, NSMenuDelegate {

    let cfg: Config
    let sampler = Sampler()
    var window: OverlayPanel!
    var view: OverlayView!
    var statusItem: NSStatusItem?
    private var ticker: Timer?
    private var lastTrayText = ""
    private var lastTrayAt = Date.distantPast

    init(cfg: Config) {
        self.cfg = cfg
        super.init()

        let v = OverlayView(cfg: cfg, sampler: sampler)
        self.view = v

        let size = v.measureSize(cfg.sizeMode)
        let origin = Self.initialOrigin(cfg: cfg, size: size)
        let win = OverlayPanel(contentRect: NSRect(origin: origin, size: size),
                               styleMask: [.borderless, .nonactivatingPanel],
                               backing: .buffered, defer: false)
        win.isOpaque = false
        win.backgroundColor = .clear
        win.hasShadow = false
        win.hidesOnDeactivate = false
        win.isMovableByWindowBackground = false
        win.acceptsMouseMovedEvents = true
        win.isReleasedWhenClosed = false
        win.level = cfg.topMost ? .floating : .normal
        win.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        win.alphaValue = cfg.themeMode == 1 ? 0.82 : 1.0
        win.contentView = v
        self.window = win
        v.controller = self

        sampler.intervalMs = cfg.updateMs
        sampler.start()

        setupStatusItem()
        win.orderFrontRegardless()

        let t = Timer(timeInterval: 1.0 / 30.0, repeats: true) { [weak self] _ in
            self?.view.tickUI()
        }
        RunLoop.main.add(t, forMode: .common)
        ticker = t
    }

    private static func initialOrigin(cfg: Config, size: NSSize) -> NSPoint {
        guard let vf = NSScreen.main?.visibleFrame else { return NSPoint(x: 16, y: 16) }
        if cfg.positioned {
            let x = max(vf.minX, min(cfg.x, vf.maxX - size.width))
            let y = max(vf.minY, min(cfg.y, vf.maxY - size.height))
            return NSPoint(x: x, y: y)
        }
        return NSPoint(x: vf.minX + 16, y: vf.maxY - size.height - 16)
    }

    // ------------------------------------------------------------------
    //  菜单栏
    // ------------------------------------------------------------------
    private func setupStatusItem() {
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        if let button = item.button {
            if let img = NSImage(systemSymbolName: "speedometer",
                                 accessibilityDescription: "性能监控") {
                button.image = img
            } else {
                button.title = "◉"
            }
            button.toolTip = "性能监控"
        }
        let menu = NSMenu()
        menu.delegate = self
        item.menu = menu
        statusItem = item
    }

    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        view.populateMenu(menu)
    }

    func updateTray(_ snap: Snapshot) {
        let now = Date()
        if now.timeIntervalSince(lastTrayAt) < 1.0 { return }
        lastTrayAt = now

        var text = "性能监控"
        if snap.ready {
            text += String(format: " · CPU %.0f%% · 内存 %.0f%%", snap.cpuPercent, snap.ramPercent)
            if snap.diskAvailable {
                text += String(format: " · 磁盘 %.0f%%", snap.diskPercent)
            }
        }
        if text != lastTrayText {
            lastTrayText = text
            statusItem?.button?.toolTip = text
        }
    }

    func shutdown() {
        ticker?.invalidate()
        ticker = nil
        sampler.stop()
        cfg.save()
    }
}

// ---------------------------------------------------------------------------
//  AppDelegate
// ---------------------------------------------------------------------------
final class AppDelegate: NSObject, NSApplicationDelegate {
    private var controller: OverlayController?

    func applicationDidFinishLaunching(_ notification: Notification) {
        let cfg = Config.load()
        controller = OverlayController(cfg: cfg)
    }

    func applicationWillTerminate(_ notification: Notification) {
        controller?.shutdown()
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        return false
    }
}

// ---------------------------------------------------------------------------
//  单实例（flock）
// ---------------------------------------------------------------------------
func acquireInstanceLock() -> Int32? {
    let dir = Config.dirPath
    try? FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true,
                                             attributes: nil)
    let path = (dir as NSString).appendingPathComponent("monitor.lock")
    let fd = open(path, O_CREAT | O_RDWR, 0o644)
    if fd < 0 { return nil }
    if flock(fd, LOCK_EX | LOCK_NB) != 0 {
        close(fd)
        return nil
    }
    return fd
}

let app = NSApplication.shared
_ = app.setActivationPolicy(.accessory)

guard let lockFd = acquireInstanceLock() else {
    // 已有实例在运行
    exit(0)
}

let delegate = AppDelegate()
app.delegate = delegate
app.run()
close(lockFd)
