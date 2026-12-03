// ============================================================================
//  Metrics —— 后台采样 CPU / 内存 / 磁盘 / 网络（macOS 版无 GPU 行）
//  · CPU:   host_processor_info 时钟滴答差分
//  · 内存:  host_statistics64（active + wired + compressor）
//  · 磁盘:  IOKit IOBlockStorageDriver 统计（读写字节差分，百分比按 500 MB/s 基准）
//  · 网络:  getifaddrs en* 接口字节差分，百分比按接口协商速率
// ============================================================================

import Foundation
import Darwin
import IOKit

struct Snapshot {
    var id = 0
    var ready = false

    var cpuPercent = 0.0
    var cpuThreads = 0

    var ramPercent = 0.0
    var ramUsedGb = 0.0
    var ramTotalGb = 0.0

    var diskAvailable = false
    var diskPercent = 0.0
    var diskReadMbps = 0.0
    var diskWriteMbps = 0.0

    var netAvailable = false
    var netPercent = 0.0
    var netDownMbps = 0.0
    var netUpMbps = 0.0
}

final class Sampler {
    private let stateLock = NSLock()
    private var latest = Snapshot()
    private var stopped = false
    private var interval = 1000

    private var prevCpuTicks: [UInt32] = []
    private var prevDiskRead: UInt64 = 0
    private var prevDiskWrite: UInt64 = 0
    private var prevNet: [String: (rx: UInt32, tx: UInt32)] = [:]
    private var prevTime = Date().timeIntervalSinceReferenceDate

    var intervalMs: Int {
        get { stateLock.lock(); defer { stateLock.unlock() }; return interval }
        set {
            stateLock.lock()
            interval = max(250, min(10000, newValue))
            stateLock.unlock()
        }
    }

    var latestSnapshot: Snapshot {
        stateLock.lock(); defer { stateLock.unlock() }
        return latest
    }

    func start() {
        let t = Thread { [weak self] in
            guard let self = self else { return }
            while true {
                self.stateLock.lock()
                let stop = self.stopped
                let ms = self.interval
                self.stateLock.unlock()
                if stop { break }

                self.sampleOnce()
                Thread.sleep(forTimeInterval: Double(ms) / 1000.0)
            }
        }
        t.name = "PerfMonitor.Sampler"
        t.stackSize = 256 * 1024
        t.start()
    }

    func stop() {
        stateLock.lock()
        stopped = true
        stateLock.unlock()
    }

    // ------------------------------------------------------------------
    private func sampleOnce() {
        let now = Date().timeIntervalSinceReferenceDate
        let dt = max(0.2, now - prevTime)
        prevTime = now

        var s = Snapshot()
        s.ready = true
        sampleCpu(&s)
        sampleRam(&s)
        sampleDisk(&s, dt)
        sampleNet(&s, dt)

        stateLock.lock()
        s.id = latest.id + 1
        latest = s
        stateLock.unlock()
    }

    // ------------------------------------------------------------------
    //  CPU
    // ------------------------------------------------------------------
    private func sampleCpu(_ s: inout Snapshot) {
        var cpuCount: natural_t = 0
        var infoPtr: processor_info_array_t?
        var infoCount: mach_msg_type_number_t = 0
        let kr = host_processor_info(mach_host_self(), PROCESSOR_CPU_LOAD_INFO,
                                     &cpuCount, &infoPtr, &infoCount)
        guard kr == KERN_SUCCESS, let info = infoPtr else { return }
        defer {
            vm_deallocate(mach_task_self_,
                          vm_address_t(bitPattern: info),
                          vm_size_t(infoCount) * vm_size_t(MemoryLayout<integer_t>.stride))
        }

        let n = Int(cpuCount)
        // 每个核 4 个状态: user / system / idle / nice
        var ticks = [UInt32](repeating: 0, count: n * 4)
        for i in 0..<(n * 4) {
            ticks[i] = UInt32(bitPattern: info[i])
        }

        if prevCpuTicks.count == ticks.count {
            var busy: UInt64 = 0
            var total: UInt64 = 0
            var i = 0
            while i < ticks.count {
                let du = UInt64(ticks[i] &- prevCpuTicks[i])
                let ds = UInt64(ticks[i + 1] &- prevCpuTicks[i + 1])
                let di = UInt64(ticks[i + 2] &- prevCpuTicks[i + 2])
                let dn = UInt64(ticks[i + 3] &- prevCpuTicks[i + 3])
                busy += du + ds + dn
                total += du + ds + di + dn
                i += 4
            }
            if total > 0 {
                s.cpuPercent = min(100, max(0, Double(busy) * 100.0 / Double(total)))
            }
        }
        prevCpuTicks = ticks
        s.cpuThreads = ProcessInfo.processInfo.activeProcessorCount
    }

    // ------------------------------------------------------------------
    //  内存
    // ------------------------------------------------------------------
    private func sampleRam(_ s: inout Snapshot) {
        var stats = vm_statistics64()
        var count = mach_msg_type_number_t(
            MemoryLayout<vm_statistics64_data_t>.size / MemoryLayout<integer_t>.size)
        let kr = withUnsafeMutablePointer(to: &stats) { ptr -> kern_return_t in
            ptr.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { ip in
                host_statistics64(mach_host_self(), HOST_VM_INFO64, ip, &count)
            }
        }
        guard kr == KERN_SUCCESS else { return }

        let page = UInt64(vm_kernel_page_size)
        let used = (UInt64(stats.active_count)
                    + UInt64(stats.wire_count)
                    + UInt64(stats.compressor_page_count)) * page
        let total = ProcessInfo.processInfo.physicalMemory
        s.ramUsedGb = Double(used) / 1_073_741_824.0
        s.ramTotalGb = Double(total) / 1_073_741_824.0
        if total > 0 {
            s.ramPercent = min(100, max(0, Double(used) * 100.0 / Double(total)))
        }
    }

    // ------------------------------------------------------------------
    //  磁盘
    // ------------------------------------------------------------------
    private func diskBytes() -> (read: UInt64, write: UInt64)? {
        let match = IOServiceMatching("IOBlockStorageDriver")
        var iter: io_iterator_t = 0
        guard IOServiceGetMatchingServices(kIOMasterPortDefault, match, &iter) == KERN_SUCCESS else {
            return nil
        }
        defer { IOObjectRelease(iter) }

        var totalRead: UInt64 = 0
        var totalWrite: UInt64 = 0
        var found = false
        var service = IOIteratorNext(iter)
        while service != 0 {
            found = true
            if let prop = IORegistryEntryCreateCFProperty(service, "Statistics" as CFString,
                                                          kCFAllocatorDefault, 0)?.takeRetainedValue(),
               let dict = prop as? [String: Any] {
                if let r = dict["Bytes (Read)"] as? NSNumber { totalRead += r.uint64Value }
                if let w = dict["Bytes (Write)"] as? NSNumber { totalWrite += w.uint64Value }
            }
            IOObjectRelease(service)
            service = IOIteratorNext(iter)
        }
        return found ? (totalRead, totalWrite) : nil
    }

    private func sampleDisk(_ s: inout Snapshot, _ dt: Double) {
        guard let now = diskBytes() else { return }
        s.diskAvailable = true

        if prevDiskRead == 0 && prevDiskWrite == 0 {
            prevDiskRead = now.read
            prevDiskWrite = now.write
            return
        }
        let dRead = now.read &- prevDiskRead
        let dWrite = now.write &- prevDiskWrite
        prevDiskRead = now.read
        prevDiskWrite = now.write

        s.diskReadMbps = Double(dRead) / 1_048_576.0 / dt
        s.diskWriteMbps = Double(dWrite) / 1_048_576.0 / dt
        // macOS 没有公开的磁盘忙时占比，用带宽基准近似：500 MB/s 记 100%
        s.diskPercent = min(100, max(0, (s.diskReadMbps + s.diskWriteMbps) * 100.0 / 500.0))
    }

    // ------------------------------------------------------------------
    //  网络（只统计 en* 物理接口）
    // ------------------------------------------------------------------
    private func sampleNet(_ s: inout Snapshot, _ dt: Double) {
        var addrsPtr: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&addrsPtr) == 0, addrsPtr != nil else { return }
        defer { freeifaddrs(addrsPtr) }

        var dRx: UInt64 = 0
        var dTx: UInt64 = 0
        var baud: UInt64 = 0
        var found = false
        var next: [String: (rx: UInt32, tx: UInt32)] = [:]

        var cur: UnsafeMutablePointer<ifaddrs>? = addrsPtr
        while let p = cur {
            let ifa = p.pointee
            if let namePtr = ifa.ifa_name, let addrPtr = ifa.ifa_addr,
               let dataPtr = ifa.ifa_data {
                let name = String(cString: namePtr)
                if name.hasPrefix("en") && addrPtr.pointee.sa_family == UInt8(AF_LINK) {
                    let d = dataPtr.assumingMemoryBound(to: if_data.self).pointee
                    if let prev = prevNet[name] {
                        dRx += UInt64(d.ifi_ibytes &- prev.rx)
                        dTx += UInt64(d.ifi_obytes &- prev.tx)
                    }
                    next[name] = (d.ifi_ibytes, d.ifi_obytes)
                    if d.ifi_baudrate > 0 {
                        baud = max(baud, UInt64(d.ifi_baudrate))
                    }
                    found = true
                }
            }
            cur = ifa.ifa_next
        }
        prevNet = next
        s.netAvailable = found
        guard found else { return }

        s.netDownMbps = Double(dRx) * 8.0 / dt / 1_000_000.0
        s.netUpMbps = Double(dTx) * 8.0 / dt / 1_000_000.0
        let linkBps = baud > 0 ? Double(baud) : 1_000_000_000.0
        s.netPercent = min(100, max(0, Double(dRx + dTx) * 8.0 * 100.0 / dt / linkBps))
    }
}

// ---------------------------------------------------------------------------
//  CPU 型号缩写（"Apple M1 Pro" → "M1 Pro"）
// ---------------------------------------------------------------------------
enum ChipInfo {
    static func sysctlString(_ name: String) -> String {
        var size = 0
        guard sysctlbyname(name, nil, &size, nil, 0) == 0, size > 0 else { return "" }
        var buf = [CChar](repeating: 0, count: size + 1)
        guard sysctlbyname(name, &buf, &size, nil, 0) == 0 else { return "" }
        return String(cString: buf).trimmingCharacters(in: .whitespaces)
    }

    static var cpuName: String {
        return sysctlString("machdep.cpu.brand_string")
    }

    static func shortChip(_ name: String) -> String {
        var s = name.trimmingCharacters(in: .whitespaces)
            .replacingOccurrences(of: "(R)", with: "")
            .replacingOccurrences(of: "(TM)", with: "")
        let prefixes = ["Apple ", "NVIDIA GeForce ", "NVIDIA ", "AMD Radeon ",
                        "AMD ", "Intel Core ", "Intel "]
        for p in prefixes where s.hasPrefix(p) {
            s = String(s.dropFirst(p.count))
            break
        }
        for cut in [" CPU @", " Processor"] {
            if let r = s.range(of: cut) {
                s = String(s[..<r.lowerBound])
            }
        }
        if let r = s.range(of: "-Core") {
            let head = String(s[..<r.lowerBound])
            if let sp = head.lastIndex(of: " ") {
                s = String(head[..<sp])
            } else {
                s = head
            }
        }
        return s.trimmingCharacters(in: .whitespaces)
    }
}
