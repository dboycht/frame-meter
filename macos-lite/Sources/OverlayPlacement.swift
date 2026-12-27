import CoreGraphics
import Foundation

enum OverlayPlacement {
    struct Screen {
        let frame: CGRect
        let visible: CGRect
    }

    static func upperRight(in area: CGRect, size: CGSize) -> SavedPosition {
        let fitted = fittedSize(size, in: area)
        return SavedPosition(x: max(area.minX, area.maxX - fitted.width - 20),
                             y: area.maxY - min(24, area.height / 2))
    }

    static func frame(for anchor: SavedPosition, size: CGSize, screens: [Screen]) -> CGRect? {
        let point = CGPoint(x: anchor.x, y: anchor.y)
        let available = screens.filter { !$0.visible.isEmpty }
        let area = (available.first { $0.frame.contains(CGPoint(x: point.x + 1, y: point.y - 1)) } ??
            available.min { distance(from: point, to: $0.visible) < distance(from: point, to: $1.visible) })?.visible
        guard let area, size.width > 0, size.height > 0 else { return nil }
        let fitted = fittedSize(size, in: area)
        return CGRect(x: max(area.minX, min(area.maxX - fitted.width, point.x)),
                      y: max(area.minY, min(area.maxY - fitted.height, point.y - fitted.height)),
                      width: fitted.width, height: fitted.height)
    }

    private static func fittedSize(_ size: CGSize, in area: CGRect) -> CGSize {
        guard size.width > 0, size.height > 0 else { return .zero }
        let scale = min(1, area.width / size.width, area.height / size.height)
        return CGSize(width: size.width * scale, height: size.height * scale)
    }

    private static func distance(from point: CGPoint, to area: CGRect) -> CGFloat {
        let dx = max(0, area.minX - point.x, point.x - area.maxX)
        let dy = max(0, area.minY - point.y, point.y - area.maxY)
        return hypot(dx, dy)
    }
}
