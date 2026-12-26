import Foundation

enum TrendMetric: CaseIterable {
    case cpu, ram, battery, disk, download, upload, swap

    var isRate: Bool { self == .download || self == .upload }

    func reading(in sample: Sample) -> Double? {
        switch self {
        case .cpu: return sample.cpu
        case .ram: return sample.memoryFraction
        case .battery: return sample.battery
        case .disk: return sample.diskFraction
        case .download: return sample.download
        case .upload: return sample.upload
        case .swap: return sample.swapFraction
        }
    }
}

final class TrendSeries {
    private var values: [Double?]
    private var next = 0
    private(set) var count = 0

    init(capacity: Int) { values = Array(repeating: nil, count: max(1, capacity)) }

    func append(_ value: Double?) {
        values[next] = value
        next = (next + 1) % values.count
        count = min(count + 1, values.count)
    }

    subscript(index: Int) -> Double? { values[(next - count + index + values.count) % values.count] }
}

final class TrendHistory {
    private(set) var revision: UInt = 0
    let length: Int
    private let buffers: [TrendMetric: TrendSeries]

    static func capacity(_ requested: Int) -> Int { min(120, max(10, requested)) }

    init(length: Int) {
        self.length = Self.capacity(length)
        buffers = Dictionary(uniqueKeysWithValues: TrendMetric.allCases.map {
            ($0, TrendSeries(capacity: Self.capacity(length)))
        })
    }

    func append(_ sample: Sample) {
        for (key, buffer) in buffers { buffer.append(key.reading(in: sample)) }
        revision &+= 1
    }

    func series(for metric: TrendMetric) -> TrendSeries? { buffers[metric] }
}
