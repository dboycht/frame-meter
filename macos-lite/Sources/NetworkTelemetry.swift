import Darwin
import Foundation

struct NetworkInterface: Hashable {
    let index: Int32
    let name: String
}

struct NetworkBytes {
    let received: UInt64
    let sent: UInt64
}

struct NetworkRate {
    let download: Double
    let upload: Double
}

struct NetworkDeltas {
    private var window = CounterWindow<[NetworkInterface: NetworkBytes]>()

    mutating func reset() { window.reset() }

    mutating func sample(_ counters: [NetworkInterface: NetworkBytes]?, at time: TimeInterval) -> NetworkRate? {
        guard let counters, !counters.isEmpty else { reset(); return nil }
        guard let (old, elapsed) = window.observe(counters, at: time), counters.count == old.count else { return nil }
        var down = 0.0, up = 0.0
        for (interface, current) in counters {
            guard let before = old[interface], current.received >= before.received,
                  current.sent >= before.sent else { return nil }
            down += Double(current.received - before.received)
            up += Double(current.sent - before.sent)
        }
        return NetworkRate(download: down / elapsed, upload: up / elapsed)
    }
}

final class NetworkTelemetry {
    // IANA ifType ieee80211 (71); Darwin often reports Wi-Fi as IFT_ETHER.
    private static let ieee80211: UInt8 = 0x47
    private var deltas = NetworkDeltas()

    func reset() { deltas.reset() }

    func sample(at time: TimeInterval) -> NetworkRate? {
        var list: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&list) == 0, let list else { return deltas.sample(nil, at: time) }
        defer { freeifaddrs(list) }

        var counters = [NetworkInterface: NetworkBytes]()
        var item: UnsafeMutablePointer<ifaddrs>? = list
        while let entry = item {
            let interface = entry.pointee
            item = interface.ifa_next
            guard let address = interface.ifa_addr, address.pointee.sa_family == UInt8(AF_LINK),
                  interface.ifa_flags & UInt32(IFF_LOOPBACK) == 0,
                  interface.ifa_flags & UInt32(IFF_UP | IFF_RUNNING) == UInt32(IFF_UP | IFF_RUNNING),
                  let name = interface.ifa_name else { continue }
            let link = UnsafeRawPointer(address).assumingMemoryBound(to: sockaddr_dl.self).pointee
            // Restrict to Ethernet/Wi-Fi link types. IP tunnels and bridges can double-count traffic.
            guard link.sdl_type == UInt8(IFT_ETHER) || link.sdl_type == Self.ieee80211 else { continue }
            let key = NetworkInterface(index: Int32(link.sdl_index), name: String(cString: name))
            // An incomplete total is unknown, even if the same interface fails twice in a row.
            guard let value = readCounters(key.index) else { return deltas.sample(nil, at: time) }
            counters[key] = value
        }
        return deltas.sample(counters, at: time)
    }

    private func readCounters(_ index: Int32) -> NetworkBytes? {
        var path = [CTL_NET, PF_LINK, NETLINK_GENERIC, IFMIB_IFDATA, index, IFDATA_GENERAL]
        var data = ifmibdata()
        var length = MemoryLayout<ifmibdata>.size
        guard sysctl(&path, UInt32(path.count), &data, &length, nil, 0) == 0,
              length == MemoryLayout<ifmibdata>.size else { return nil }
        return NetworkBytes(received: data.ifmd_data.ifi_ibytes, sent: data.ifmd_data.ifi_obytes)
    }
}
