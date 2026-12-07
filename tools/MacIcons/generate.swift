// Renders the icon of Meerkat.app from the logo, for build/Publish-MacOS.sh.
// Run it from the root of the repository when the logo changes:
//   swift tools/MacIcons/generate.swift
// It writes build/macos/Meerkat.icns, which is kept in the repository.
import AppKit

let root = FileManager.default.currentDirectoryPath
let logo = URL(fileURLWithPath: "\(root)/assets/logo/meerkat-tile.svg")
guard let image = NSImage(contentsOf: logo) else {
    FileHandle.standardError.write("Cannot read \(logo.path)\n".data(using: .utf8)!)
    exit(1)
}

let iconset = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("Meerkat.iconset")
try? FileManager.default.removeItem(at: iconset)
try FileManager.default.createDirectory(at: iconset, withIntermediateDirectories: true)

// The tile of the logo fills its square; an app icon of macOS leaves a margin of about a tenth around it.
func write(_ pixels: Int, _ name: String) throws {
    let bitmap = NSBitmapImageRep(
        bitmapDataPlanes: nil, pixelsWide: pixels, pixelsHigh: pixels, bitsPerSample: 8, samplesPerPixel: 4,
        hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: bitmap)
    let margin = Double(pixels) * 0.1
    image.draw(in: NSRect(x: margin, y: margin, width: Double(pixels) - 2 * margin, height: Double(pixels) - 2 * margin))
    NSGraphicsContext.restoreGraphicsState()
    try bitmap.representation(using: .png, properties: [:])!.write(to: iconset.appendingPathComponent(name))
}

for size in [16, 32, 128, 256, 512] {
    try write(size, "icon_\(size)x\(size).png")
    try write(size * 2, "icon_\(size)x\(size)@2x.png")
}

let iconutil = Process()
iconutil.executableURL = URL(fileURLWithPath: "/usr/bin/iconutil")
iconutil.arguments = ["--convert", "icns", "--output", "\(root)/build/macos/Meerkat.icns", iconset.path]
try iconutil.run()
iconutil.waitUntilExit()
exit(iconutil.terminationStatus)
