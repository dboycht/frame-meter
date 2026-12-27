import Foundation

/// Keep the last complete observation across duplicate or immediate preview reads.
struct CounterWindow<Counters> {
    private var previous: (time: TimeInterval, counters: Counters)?

    mutating func reset() { previous = nil }

    mutating func observe(_ counters: Counters?, at time: TimeInterval) -> (Counters, TimeInterval)? {
        guard let counters, time.isFinite else { reset(); return nil }
        guard let previous else {
            self.previous = (time, counters)
            return nil
        }
        let elapsed = time - previous.time
        guard elapsed >= 0.05 else { return nil }
        self.previous = (time, counters)
        guard elapsed <= 8 else { return nil }
        return (previous.counters, elapsed)
    }
}
