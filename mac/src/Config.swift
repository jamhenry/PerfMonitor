// ============================================================================
//  Config —— 设置保存在 ~/Library/Application Support/PerfMonitor/Monitor.ini
// ============================================================================

import Foundation

final class Config {
    var topMost = true
    var sizeMode = 1     // 0=紧凑(2×2) 1=标准(进度条) 2=统计图(折线)
    var updateMs = 1000  // 采样 / 刷新频率
    var chartFixed = false
    var positioned = false
    var x: CGFloat = 16
    var y: CGFloat = 16
    var themeMode = 0    // 0=深色 1=液态玻璃

    static var dirPath: String {
        let base = FileManager.default.urls(for: .applicationSupportDirectory,
                                           in: .userDomainMask)[0]
            .appendingPathComponent("PerfMonitor", isDirectory: true)
        try? FileManager.default.createDirectory(at: base, withIntermediateDirectories: true,
                                                 attributes: nil)
        return base.path
    }

    static var filePath: String { return dirPath + "/Monitor.ini" }

    static func snapUpdateMs(_ ms: Int) -> Int {
        if ms <= 750 { return 500 }
        if ms <= 1500 { return 1000 }
        if ms <= 3500 { return 2000 }
        return 5000
    }

    static func load() -> Config {
        let c = Config()
        guard let text = try? String(contentsOfFile: filePath, encoding: .utf8) else { return c }
        var hasX = false, hasY = false
        for raw in text.split(separator: "\n") {
            let line = raw.trimmingCharacters(in: .whitespaces)
            if line.isEmpty || line.hasPrefix("#") || line.hasPrefix(";") { continue }
            guard let eq = line.firstIndex(of: "=") else { continue }
            let key = line[..<eq].trimmingCharacters(in: .whitespaces).lowercased()
            let val = line[line.index(after: eq)...].trimmingCharacters(in: .whitespaces)
            switch key {
            case "topmost": c.topMost = parseBool(val, true)
            case "sizemode":
                if let n = Int(val) { c.sizeMode = max(0, min(2, n)) }
            case "updatems":
                if let n = Int(val) { c.updateMs = snapUpdateMs(n) }
            case "chartfixed": c.chartFixed = parseBool(val, false)
            case "positioned": c.positioned = parseBool(val, false)
            case "x":
                if let n = Double(val) { c.x = CGFloat(n); hasX = true }
            case "y":
                if let n = Double(val) { c.y = CGFloat(n); hasY = true }
            case "thememode":
                if let n = Int(val) { c.themeMode = max(0, min(1, n)) }
            default: break
            }
        }
        if hasX && hasY { c.positioned = true }
        return c
    }

    func save() {
        var s = "# 性能监控设置\n"
        s += "TopMost=\(topMost ? 1 : 0)\n"
        s += "SizeMode=\(sizeMode)\n"
        s += "UpdateMs=\(updateMs)\n"
        s += "ChartFixed=\(chartFixed ? 1 : 0)\n"
        s += "Positioned=\(positioned ? 1 : 0)\n"
        s += "X=\(Int(x))\n"
        s += "Y=\(Int(y))\n"
        s += "ThemeMode=\(themeMode)\n"
        try? s.write(toFile: Config.filePath, atomically: true, encoding: .utf8)
    }

    private static func parseBool(_ v: String, _ fallback: Bool) -> Bool {
        switch v.lowercased() {
        case "1", "true", "yes", "on": return true
        case "0", "false", "no", "off": return false
        default: return fallback
        }
    }
}
