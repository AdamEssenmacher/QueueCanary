// Run from the checkout root with swift scripts/icon.swift, then iconutil -c icns.
import AppKit

let folder = URL(fileURLWithPath: "artifacts/QueueCanary.iconset")
try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)

func color(_ hex: Int) -> NSColor {
    NSColor(srgbRed: CGFloat(hex >> 16) / 255, green: CGFloat(hex >> 8 & 255) / 255,
            blue: CGFloat(hex & 255) / 255, alpha: 1)
}
func fill(_ p: NSBezierPath, _ a: Int, _ b: Int) {
    NSGradient(starting: color(a), ending: color(b))!.draw(in: p, angle: -72)
}
func shape(_ start: NSPoint, _ draw: (NSBezierPath) -> Void) -> NSBezierPath {
    let p = NSBezierPath()
    p.move(to: start)
    draw(p)
    p.close()
    return p
}
func drawIcon(_ size: Int) {
    let base = NSBezierPath(roundedRect: NSRect(x: 100, y: 100, width: 824, height: 824), xRadius: 186, yRadius: 186)
    NSGraphicsContext.saveGraphicsState()
    let shadow = NSShadow()
    shadow.shadowColor = NSColor.black.withAlphaComponent(0.34)
    shadow.shadowOffset = NSSize(width: 0, height: -13)
    shadow.shadowBlurRadius = 25
    shadow.set()
    color(0x152039).setFill()
    base.fill()
    NSGraphicsContext.restoreGraphicsState()
    fill(base, 0x354969, 0x0b1429)
    NSColor.white.withAlphaComponent(0.14).setStroke()
    base.lineWidth = 4
    base.stroke()
    for i in 0..<5 {
        let block = NSBezierPath(roundedRect: NSRect(x: 238 + i * 114, y: 237, width: 92, height: 50),
                                  xRadius: 16, yRadius: 16)
        if i < 4 { fill(block, 0x8de6ff, 0x328cff) } else { fill(block, 0x445677, 0x30415d) }
    }
    // The tail, breast and crown share a continuous contour.
    let body = shape(NSPoint(x: 195, y: 460)) { p in
        p.curve(to: NSPoint(x: 487, y: 655), controlPoint1: NSPoint(x: 350, y: 459), controlPoint2: NSPoint(x: 420, y: 493))
        p.curve(to: NSPoint(x: 768, y: 647), controlPoint1: NSPoint(x: 552, y: 817), controlPoint2: NSPoint(x: 735, y: 765))
        p.curve(to: NSPoint(x: 521, y: 322), controlPoint1: NSPoint(x: 812, y: 482), controlPoint2: NSPoint(x: 694, y: 322))
        p.curve(to: NSPoint(x: 345, y: 377), controlPoint1: NSPoint(x: 428, y: 322), controlPoint2: NSPoint(x: 386, y: 346))
        p.line(to: NSPoint(x: 244, y: 348))
    }
    fill(body, 0xfff485, 0xffab0b)
    fill(shape(NSPoint(x: 752, y: 650)) { p in
        p.line(to: NSPoint(x: 846, y: 609))
        p.line(to: NSPoint(x: 758, y: 577))
    }, 0xffae37, 0xf0530e)
    let wing = shape(NSPoint(x: 283, y: 596)) { p in
        p.curve(to: NSPoint(x: 585, y: 509), controlPoint1: NSPoint(x: 391, y: 528), controlPoint2: NSPoint(x: 556, y: 654))
        p.curve(to: NSPoint(x: 283, y: 596), controlPoint1: NSPoint(x: 615, y: 355), controlPoint2: NSPoint(x: 328, y: 342))
    }
    fill(wing, 0xffbf1e, 0xf36912)
    color(0x192337).setFill()
    NSBezierPath(ovalIn: NSRect(x: 638, y: 611, width: 65, height: 65)).fill()
    if size >= 64 {
        NSColor.white.setFill()
        NSBezierPath(ovalIn: NSRect(x: 671, y: 647, width: 18, height: 18)).fill()
    }
}
for side in [16, 32, 128, 256, 512] {
    for scale in [1, 2] {
        let n = side * scale
        let image = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: n, pixelsHigh: n, bitsPerSample: 8,
            samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: image)
        NSGraphicsContext.current!.cgContext.scaleBy(x: CGFloat(n) / 1024, y: CGFloat(n) / 1024)
        drawIcon(n)
        NSGraphicsContext.restoreGraphicsState()
        let file = "icon_\(side)x\(side)\(scale == 2 ? "@2x" : "").png"
        try image.representation(using: .png, properties: [:])!.write(to: folder.appendingPathComponent(file))
    }
}
