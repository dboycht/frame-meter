import Darwin
import Foundation
import IOKit.ps

struct CPUTicks {
    var user, system, idle, nice: UInt32

    func usage(since previous: Self) -> Double? {
        let active = UInt64(user &- previous.user) + UInt64(system &- previous.system) + UInt64(nice &- previous.nice)
        let total = active + UInt64(idle &- previous.idle)
        return total == 0 ? nil : Double(active) / Double(total)
    }
}

final class Telemetry {
    private let host = mach_host_self()
    private let volume = URL(fileURLWithPath: NSHomeDirectory(), isDirectory: true)
    private var cpuWindow = CounterWindow<CPUTicks>()
    private var lastOptionalRead: TimeInterval = -.infinity
    private var lastBatteryRead: TimeInterval = -.infinity
    private var lastSwapRead: TimeInterval = -.infinity
    private var battery: (level: Double?, state: PowerState?)?
    private var disk: (used: UInt64, total: UInt64)?
    private var swap: (used: UInt64, total: UInt64)?
    private let network = NetworkTelemetry()

    deinit { mach_port_deallocate(mach_task_self_, host) }

    func pause() {
        cpuWindow.reset()
        lastBatteryRead = -.infinity
        lastSwapRead = -.infinity
        network.reset()
    }

    func sample(optional: Bool, network enabled: Bool = false, health: Bool = false) -> Sample {
        let now = ProcessInfo.processInfo.systemUptime
        let cpu = cpuTicks()
        let previous = cpuWindow.observe(cpu, at: now)
        let usage = cpu.flatMap { current in previous.flatMap { current.usage(since: $0.0) } }
        let memory = memoryUsage()
        if (optional || health) && now - lastBatteryRead >= 5 {
            battery = batteryReading()
            lastBatteryRead = now
        }
        if optional && now - lastOptionalRead >= 15 {
            disk = diskUsage()
            lastOptionalRead = now
        }
        if health && now - lastSwapRead >= 2 {
            swap = swapUsage()
            lastSwapRead = now
        }
        if !enabled { network.reset() }
        let rate = enabled ? network.sample(at: now) : nil
        return Sample(cpu: usage, memoryUsed: memory?.used, memoryTotal: memory?.total,
                      battery: optional ? battery?.level : nil, diskUsed: optional ? disk?.used : nil,
                      diskTotal: optional ? disk?.total : nil, download: rate?.download, upload: rate?.upload,
                      thermal: health ? ProcessInfo.processInfo.thermalState : nil, power: health ? battery?.state : nil,
                      swapUsed: health ? swap?.used : nil, swapTotal: health ? swap?.total : nil)
    }

    private func cpuTicks() -> CPUTicks? {
        var load = host_cpu_load_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout<host_cpu_load_info_data_t>.size / MemoryLayout<integer_t>.size)
        let capacity = Int(count)
        let status = withUnsafeMutablePointer(to: &load) {
            $0.withMemoryRebound(to: integer_t.self, capacity: capacity) {
                host_statistics(host, HOST_CPU_LOAD_INFO, $0, &count)
            }
        }
        guard status == KERN_SUCCESS else { return nil }
        let ticks = load.cpu_ticks
        return CPUTicks(user: ticks.0, system: ticks.1, idle: ticks.2, nice: ticks.3)
    }

    private func memoryUsage() -> (used: UInt64, total: UInt64)? {
        var vm = vm_statistics64_data_t()
        var count = mach_msg_type_number_t(MemoryLayout<vm_statistics64_data_t>.stride / MemoryLayout<integer_t>.size)
        let capacity = Int(count)
        let status = withUnsafeMutablePointer(to: &vm) {
            $0.withMemoryRebound(to: integer_t.self, capacity: capacity) {
                host_statistics64(host, HOST_VM_INFO64, $0, &count)
            }
        }
        var pageSize: vm_size_t = 0
        guard status == KERN_SUCCESS, host_page_size(host, &pageSize) == KERN_SUCCESS, pageSize > 0 else { return nil }
        let app = UInt64(vm.internal_page_count) - min(UInt64(vm.internal_page_count), UInt64(vm.purgeable_count))
        let pages = app + UInt64(vm.wire_count) + UInt64(vm.compressor_page_count)
        let total = ProcessInfo.processInfo.physicalMemory
        guard total > 0 else { return nil }
        return (min(total, pages * UInt64(pageSize)), total)
    }

    private func batteryReading() -> (level: Double?, state: PowerState?)? {
        guard let blob = IOPSCopyPowerSourcesInfo()?.takeRetainedValue(),
              let sources = IOPSCopyPowerSourcesList(blob)?.takeRetainedValue() as? [CFTypeRef] else { return nil }
        var missingDescription = false
        for source in sources {
            guard let description = IOPSGetPowerSourceDescription(blob, source)?.takeUnretainedValue() as? [String: Any],
                  let type = description[kIOPSTypeKey] as? String else {
                missingDescription = true
                continue
            }
            guard type == kIOPSInternalBatteryType else { continue }
            var level: Double?
            if let current = description[kIOPSCurrentCapacityKey] as? Int,
               let maximum = description[kIOPSMaxCapacityKey] as? Int, maximum > 0 {
                level = min(1, max(0, Double(current) / Double(maximum)))
            }
            return (level, Self.powerState(source: description[kIOPSPowerSourceStateKey] as? String,
                                           charging: description[kIOPSIsChargingKey] as? Bool))
        }
        return missingDescription ? nil : (nil, .notApplicable)
    }

    static func powerState(source: String?, charging: Bool?) -> PowerState? {
        switch source {
        case kIOPSACPowerValue: return charging == true ? .charging : .external
        case kIOPSBatteryPowerValue: return .battery
        default: return nil
        }
    }

    private func swapUsage() -> (used: UInt64, total: UInt64)? {
        var usage = xsw_usage()
        var size = MemoryLayout<xsw_usage>.size
        guard sysctlbyname("vm.swapusage", &usage, &size, nil, 0) == 0,
              size == MemoryLayout<xsw_usage>.size else { return nil }
        return Self.validSwap(used: usage.xsu_used, total: usage.xsu_total)
    }

    static func validSwap(used: UInt64, total: UInt64) -> (used: UInt64, total: UInt64)? {
        guard used <= total else { return nil }
        return (used, total)
    }

    private func diskUsage() -> (used: UInt64, total: UInt64)? {
        guard let values = try? volume.resourceValues(forKeys: [.volumeTotalCapacityKey, .volumeAvailableCapacityKey]),
              let capacity = values.volumeTotalCapacity, capacity > 0,
              let available = values.volumeAvailableCapacity else { return nil }
        return (UInt64(capacity - min(capacity, max(0, available))), UInt64(capacity))
    }
}
