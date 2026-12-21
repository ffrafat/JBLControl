#!/usr/bin/env swift
// Renders every icon outside the Mac app from the Mac icon's layers (Resources/AppIcon.icon, written by
// scripts/make-icon.py): a white speaker with orange EQ sliders on an orange gradient.
//
//   Windows  windows/JBLControl.Windows/Assets/AppIcon.ico|png, TrayIcons.Generated.cs (the tray icon as raw
//            pixels per size), Assets/Store/*.png (Store logos and listing art), windows/Installer/Wizard*.bmp
//   Linux    linux/JBLControl.Linux/Assets/AppIcon.png (window, tray, app menu)
//   Web      docs/images/icon.png (README), site/images/icon.png, favicon.png, apple-touch-icon.png
//
// Usage, on a Mac (it uses macOS's own SVG renderer):  swift scripts/make-icons.swift
// Re-run after changing the icon (scripts/make-icon.py).

import AppKit

let root = URL(fileURLWithPath: CommandLine.arguments[0]).deletingLastPathComponent().deletingLastPathComponent()
func path(_ p: String) -> URL { root.appendingPathComponent(p) }

func inner(_ file: String) -> String {
    let text = try! String(contentsOf: path("Resources/AppIcon.icon/Assets/\(file)"), encoding: .utf8)
    let start = text.range(of: ">", range: text.range(of: "<svg")!.upperBound..<text.endIndex)!.upperBound
    return String(text[start..<text.range(of: "</svg>", options: .backwards)!.lowerBound])
}
let mark = inner("body.svg") + inner("controls.svg")

let gradient = """
<linearGradient id="bg" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#FF8A1F"/><stop offset="1" stop-color="#FF5A00"/></linearGradient>
"""

/// The app icon: the mark on the gradient in a rounded square (Windows 11 and GNOME style; macOS masks its own).
let iconSvg = """
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1024 1024"><defs>\(gradient)</defs>
<rect x="40" y="40" width="944" height="944" rx="210" fill="url(#bg)"/>\(mark)</svg>
"""

/// Just the mark, for artwork that has the gradient full bleed.
let markSvg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1024 1024\">\(mark)</svg>"
/// The mark's bounds in its 1024 canvas (make-icon.py: a 1200×592 speaker at 0.62, centred, 8 lower).
let markBox = NSRect(x: 140, y: 1024 - 336.48 - 367.04, width: 744, height: 367.04)

func image(_ svg: String) -> NSImage {
    let url = FileManager.default.temporaryDirectory.appendingPathComponent("jblcontrol-icon-\(UUID().uuidString).svg")
    try! svg.write(to: url, atomically: true, encoding: .utf8)
    defer { try? FileManager.default.removeItem(at: url) }
    let img = NSImage(contentsOf: url)!
    _ = img.cgImage(forProposedRect: nil, context: nil, hints: nil) // load before the file goes
    return img
}
let icon = image(iconSvg)
let markImage = image(markSvg)

func canvas(_ w: Int, _ h: Int, _ draw: (NSRect) -> Void) -> NSBitmapImageRep {
    let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: w, pixelsHigh: h, bitsPerSample: 8, samplesPerPixel: 4,
                               hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: w * 4, bitsPerPixel: 32)!
    NSGraphicsContext.saveGraphicsState()
    let context = NSGraphicsContext(bitmapImageRep: rep)!
    context.imageInterpolation = .high
    NSGraphicsContext.current = context
    draw(NSRect(x: 0, y: 0, width: w, height: h))
    NSGraphicsContext.restoreGraphicsState()
    return rep
}

func iconRep(_ s: Int) -> NSBitmapImageRep { canvas(s, s) { icon.draw(in: $0) } }

func png(_ rep: NSBitmapImageRep) -> Data { rep.representation(using: .png, properties: [:])! }

func write(_ data: Data, _ p: String) {
    try! FileManager.default.createDirectory(at: path(p).deletingLastPathComponent(), withIntermediateDirectories: true)
    try! data.write(to: path(p))
    print("wrote \(p)")
}

/// Straight-alpha RGBA (NSBitmapImageRep holds premultiplied pixels).
func rgba(_ rep: NSBitmapImageRep) -> [UInt8] {
    let n = rep.pixelsWide * rep.pixelsHigh * 4
    var out = Array(UnsafeBufferPointer(start: rep.bitmapData!, count: n))
    for i in stride(from: 0, to: n, by: 4) where out[i + 3] > 0 && out[i + 3] < 255 {
        let a = Double(out[i + 3])
        for c in 0..<3 { out[i + c] = UInt8(min(255, (Double(out[i + c]) * 255 / a).rounded())) }
    }
    return out
}

/// A 24-bit BMP (what every Inno Setup version reads), flattened onto white like the wizard page behind it.
func bmp(_ rep: NSBitmapImageRep) -> Data {
    let w = rep.pixelsWide, h = rep.pixelsHigh, px = rgba(rep)
    let row = (w * 3 + 3) & ~3, size = 54 + row * h
    var d = Data()
    func u16(_ v: Int) { d.append(contentsOf: [UInt8(v & 0xFF), UInt8(v >> 8 & 0xFF)]) }
    func u32(_ v: Int) { u16(v & 0xFFFF); u16(v >> 16 & 0xFFFF) }
    d.append(contentsOf: [0x42, 0x4D]); u32(size); u32(0); u32(54)
    u32(40); u32(w); u32(h); u16(1); u16(24); u32(0); u32(row * h); u32(3780); u32(3780); u32(0); u32(0)
    for y in (0..<h).reversed() {
        for x in 0..<w {
            let i = (y * w + x) * 4, a = Double(px[i + 3]) / 255
            for c in [2, 1, 0] { d.append(UInt8((Double(px[i + c]) * a + 255 * (1 - a)).rounded())) }
        }
        d.append(contentsOf: [UInt8](repeating: 0, count: row - w * 3))
    }
    return d
}

/// Full-bleed artwork: the gradient, a soft glow, the mark centred at markX/markY (fractions of the canvas,
/// its width a fraction of the canvas width), and optional title lines below it.
func artwork(_ w: Int, _ h: Int, markWidth: Double, markY: Double, lines: [(String, Double, NSFont.Weight, Double)] = [],
             textY: Double = 0) -> NSBitmapImageRep {
    canvas(w, h) { r in
        NSGradient(colors: [NSColor(srgbRed: 1, green: 0x8A / 255.0, blue: 0x1F / 255.0, alpha: 1),
                            NSColor(srgbRed: 1, green: 0x5A / 255.0, blue: 0, alpha: 1)])!.draw(in: r, angle: -90)
        NSGradient(colors: [NSColor(white: 1, alpha: 0.22), NSColor(white: 1, alpha: 0)])!
            .draw(fromCenter: NSPoint(x: r.width * 0.25, y: r.height * 0.88), radius: 0,
                  toCenter: NSPoint(x: r.width * 0.25, y: r.height * 0.88), radius: max(r.width, r.height) * 0.65, options: [])
        let k = r.width * markWidth / markBox.width
        let mw = 1024 * k, cy = r.height * (1 - markY)
        markImage.draw(in: NSRect(x: r.midX - mw / 2 - (markBox.midX - 512) * k, y: cy - mw / 2 - (markBox.midY - 512) * k,
                                  width: mw, height: mw))
        var y = r.height * (1 - textY)
        for (text, size, weight, gap) in lines {
            let font = NSFont.systemFont(ofSize: r.width * size, weight: weight)
            let style = NSMutableParagraphStyle()
            style.alignment = .center
            let attributed = NSAttributedString(string: text, attributes: [.font: font, .foregroundColor: NSColor.white, .paragraphStyle: style])
            let height = attributed.boundingRect(with: NSSize(width: r.width * 0.9, height: 10000), options: .usesLineFragmentOrigin).height
            y -= r.width * gap + height
            attributed.draw(with: NSRect(x: r.width * 0.05, y: y, width: r.width * 0.9, height: height), options: .usesLineFragmentOrigin)
        }
    }
}

// MARK: Windows

let win = "windows/JBLControl.Windows"
do {
    // ICO with PNG-compressed entries (supported since Windows Vista).
    let entries = [16, 20, 24, 32, 40, 48, 64, 128, 256].map { ($0, png(iconRep($0))) }
    var ico = Data([0, 0, 1, 0, UInt8(entries.count), 0])
    var offset = 6 + 16 * entries.count
    for (s, data) in entries {
        let dim = UInt8(s >= 256 ? 0 : s)
        ico.append(contentsOf: [dim, dim, 0, 0, 1, 0, 32, 0])
        for v in [data.count, offset] { ico.append(contentsOf: (0..<4).map { UInt8(v >> (8 * $0) & 0xFF) }) }
        offset += data.count
    }
    for (_, data) in entries { ico.append(data) }
    write(ico, "\(win)/Assets/AppIcon.ico")
    write(entries.last!.1, "\(win)/Assets/AppIcon.png")
}

do {
    // The icon as straight-alpha RGBA at every notification-area size, so TrayIcon can draw its Keep Awake
    // badge over it at runtime without an image decoder.
    let lines = [16, 20, 24, 28, 32, 36, 40, 48, 64].map { s in
        "        [\(s)] = \"\(Data(rgba(iconRep(s))).base64EncodedString())\","
    }
    let cs = """
    // <auto-generated>
    // Generated by scripts/make-icons.swift from Resources/AppIcon.icon. Do not edit.
    // </auto-generated>
    namespace JBLControl.Windows;

    /// <summary>The app icon as straight-alpha RGBA pixels, keyed by (square) size.</summary>
    internal static class TrayIcons
    {
        public static readonly Dictionary<int, string> Rgba = new()
        {
    \(lines.joined(separator: "\r\n"))
        };
    }

    """
    write(Data(cs.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\n", with: "\r\n").utf8),
          "\(win)/TrayIcons.Generated.cs")
}

// Package.appxmanifest's logos and Partner Center's listing art. Super hero art may not carry the app's
// name (Store policy), so it is the mark alone; Poster art has the wordmark.
for (name, s) in [("Square44x44Logo", 44), ("Square150x150Logo", 150), ("StoreLogo", 50), ("StoreDisplay-71", 71),
                  ("StoreDisplay-150", 150), ("StoreDisplay-300", 300), ("BoxArt", 2160)] {
    write(png(iconRep(s)), "\(win)/Assets/Store/\(name).png")
}
write(png(artwork(1440, 2160, markWidth: 0.62, markY: 0.42, lines: [("JBLControl", 0.08, .bold, 0)], textY: 0.62)),
      "\(win)/Assets/Store/PosterArt.png")
write(png(artwork(3840, 2160, markWidth: 0.34, markY: 0.5)), "\(win)/Assets/Store/SuperHeroArt.png")

// Inno Setup's wizard images at 100/150/200%: the tall banner on the Welcome and Finished pages, and the
// small image in the corner of the other pages.
for (n, w, h) in [(100, 164, 314), (150, 246, 471), (200, 328, 628)] {
    let rep = artwork(w, h, markWidth: 0.72, markY: 0.38,
                      lines: [("JBLControl", 0.128, .bold, 0), ("JBL speaker control\nfor Windows", 0.067, .regular, 0.03)], textY: 0.55)
    write(bmp(rep), "windows/Installer/WizardImage-\(n).bmp")
}
for (n, s) in [(100, 55), (150, 83), (200, 110)] {
    write(bmp(iconRep(s)), "windows/Installer/WizardSmallImage-\(n).bmp")
}

// MARK: Linux and web

write(png(iconRep(256)), "linux/JBLControl.Linux/Assets/AppIcon.png")
write(png(iconRep(512)), "docs/images/icon.png")
for (name, s) in [("icon", 128), ("favicon", 64)] {
    let size = NSImage(contentsOf: path("site/images/\(name).png"))?.representations.first.map { max($0.pixelsWide, 16) } ?? s
    write(png(iconRep(size)), "site/images/\(name).png")
}
// iOS rounds the corners itself, so this one is full bleed.
write(png(artwork(180, 180, markWidth: 744 / 1024, markY: 0.5)), "site/images/apple-touch-icon.png")
