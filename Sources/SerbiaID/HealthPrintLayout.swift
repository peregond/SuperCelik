import Foundation
#if os(macOS)
import AppKit
import SwiftUI
#else
import UIKit
#endif

/// One text (or, with a thickness, a rule) of the health card page: points on A4, `b` = baseline from the top.
struct HealthPrintItem {
    var text = ""
    var x: CGFloat = 0, b: CGFloat = 0, size: CGFloat = 9.8, width: CGFloat = 0, thickness: CGFloat = 0
    var bold = false, underline = false
}

/// A4 page with the data of a health insurance card: a plain extract (title, the sections and rows of the screen, a note),
/// not a copy of any official form. The whole page is Serbian Latin whatever the interface language is.
/// Same geometry as HealthPrintSpec (HealthData.cs: Windows, Linux) and Pdf.kt (Android).
enum HealthPrintSpec {
    static let title = "Podaci sa kartice zdravstvenog osiguranja"
    static let disclaimer = "Izvod podataka sa kartice, nije zvanični dokument."
    static let left: CGFloat = 39.4, valueX: CGFloat = 220, rowPitch: CGFloat = 13.2
    static let labelChars = 30, valueChars = 46, noteChars = 125

    static func label(_ key: String) -> String { Loc.cards[key]?[.sr] ?? key }

    /// Word wrap by character count (the same on every platform); a word longer than the line is cut.
    static func wrap(_ s: String, _ width: Int) -> [String] {
        var out: [String] = []
        var rest = s.trimmingCharacters(in: .whitespaces)
        while rest.count > width {
            var n = width
            if let space = String(rest.prefix(width + 1)).lastIndex(of: " ") {
                let at = String(rest.prefix(width + 1)).distance(from: rest.startIndex, to: space)
                if at > 0 { n = at }
            }
            out.append(String(rest.prefix(n)).trimmingCharacters(in: .whitespaces))
            rest = String(rest.dropFirst(n)).trimmingCharacters(in: .whitespaces)
        }
        if !rest.isEmpty { out.append(rest) }
        return out
    }

    static func build(_ h: HealthData, includeJmbg: Bool, note: String) -> [HealthPrintItem] {
        var r: [HealthPrintItem] = []
        func text(_ s: String, _ x: CGFloat, _ b: CGFloat, size: CGFloat = 9.8, bold: Bool = false, underline: Bool = false) {
            if !s.isEmpty { r.append(HealthPrintItem(text: s, x: x, b: b, size: size, bold: bold, underline: underline)) }
        }
        text(title, left, 62, size: 16, bold: true)
        r.append(HealthPrintItem(x: left, b: 74, width: 506.7, thickness: 2))
        text(h.fullName, left, 98, size: 13, bold: true)
        var y: CGFloat = 128
        for section in HealthRows.sections(h, includeJmbg: includeJmbg) where !section.rows.isEmpty {
            text(label(section.title), left, y, size: 12, underline: true)
            y += 18
            for row in section.rows {
                let names = wrap(label(row.key), labelChars)
                let values = wrap(row.key == "hPermanent" ? "Da" : row.value, valueChars)
                for (i, s) in names.enumerated() { text(s, left, y + rowPitch * CGFloat(i)) }
                for (i, s) in values.enumerated() { text(s, valueX, y + rowPitch * CGFloat(i), bold: true) }
                y += rowPitch * CGFloat(max(names.count, values.count, 1))
            }
            y += 12
        }
        for (i, s) in wrap(disclaimer + " " + note, noteChars).prefix(4).enumerated() {
            text(s, 41.5, 806 + 9 * CGFloat(i), size: 7.5)
        }
        return r
    }
}

/// Draws the page into the current graphics context (origin top-left), like VehiclePrintLayout.
final class HealthPrintLayout {
    static let pageSize = MupPrintLayout.pageSize
    private let items: [HealthPrintItem]

    init(_ h: HealthData, includeJmbg: Bool = true, printDate: Date = .now) {
        let f = DateFormatter(); f.dateFormat = "dd.MM.yyyy"
        items = HealthPrintSpec.build(h, includeJmbg: includeJmbg, note: "\(HealthPrintSpec.label("hNote"))   \(f.string(from: printDate))")
    }

    private static var context: CGContext? {
        #if os(macOS)
        NSGraphicsContext.current?.cgContext
        #else
        UIGraphicsGetCurrentContext()
        #endif
    }

    func draw() {
        PColor.white.setFill()
        PBezierPath(rect: CGRect(origin: .zero, size: Self.pageSize)).fill()
        guard let ctx = Self.context else { return }
        for item in items {
            if item.thickness > 0 {
                PColor.black.setFill()
                PBezierPath(rect: CGRect(x: item.x, y: item.b, width: item.width, height: item.thickness)).fill()
                continue
            }
            let font = PFont(name: item.bold ? "Verdana-Bold" : "Verdana", size: item.size)
                ?? (item.bold ? PFont.boldSystemFont(ofSize: item.size) : PFont.systemFont(ofSize: item.size))
            let color: PColor = item.size < 9 ? .gray : .black
            let line = CTLineCreateWithAttributedString(NSAttributedString(string: item.text, attributes: [
                NSAttributedString.Key(kCTFontAttributeName as String): font,
                NSAttributedString.Key(kCTForegroundColorAttributeName as String): color.cgColor,
            ]))
            ctx.saveGState()
            ctx.textMatrix = CGAffineTransform(scaleX: 1, y: -1)
            ctx.textPosition = CGPoint(x: item.x, y: item.b)
            CTLineDraw(line, ctx)
            ctx.restoreGState()
            if item.underline {
                color.setFill()
                PBezierPath(rect: CGRect(x: item.x, y: item.b + 0.09 * item.size + 0.2,
                                         width: CGFloat(CTLineGetTypographicBounds(line, nil, nil, nil)), height: 0.75)).fill()
            }
        }
    }
}

#if os(macOS)
final class HealthPrintView: NSView {
    private let layout: HealthPrintLayout
    init(_ h: HealthData, includeJmbg: Bool) {
        layout = HealthPrintLayout(h, includeJmbg: includeJmbg)
        super.init(frame: NSRect(origin: .zero, size: HealthPrintLayout.pageSize))
    }
    required init?(coder: NSCoder) { fatalError("not used") }
    override var isFlipped: Bool { true }
    override func draw(_ dirtyRect: NSRect) { layout.draw() }
}

struct HealthPrintSheet: NSViewRepresentable {
    let h: HealthData
    var includeJmbg: Bool = true
    func makeNSView(context: Context) -> HealthPrintView { HealthPrintView(h, includeJmbg: includeJmbg) }
    func updateNSView(_ view: HealthPrintView, context: Context) {}
}
#endif
