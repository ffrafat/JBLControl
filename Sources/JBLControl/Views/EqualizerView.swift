import AppKit
import JBLControlKit
import SwiftUI

/// The custom equalizer. Shown only while Custom is selected (or on models without presets):
/// JBL's presets are fixed tunings, so there's nothing to edit or chart for them.
struct EqualizerView: View {
    @Environment(SpeakerManager.self) private var speaker

    private var specs: [EQBandSpec] { speaker.model?.customBands ?? [] }

    /// Display range in dB: the bands' own limits plus a little headroom, so the chart has no empty
    /// space the sliders can't reach (the 7-band EQ goes from −9 to +6).
    private var range: ClosedRange<Double> {
        let low = Double(specs.map(\.range.lowerBound).min() ?? -6)
        let high = Double(specs.map(\.range.upperBound).max() ?? 6)
        return (low - 1)...(high + 1)
    }

    /// The combined response, on models whose custom EQ is the 7-band parametric one.
    private var curveBands: [EQBand]? {
        guard let family = speaker.model?.family,
              [.legacyParametric, .protocol4Parametric, .protocol4Quantized].contains(family) else { return nil }
        return zip(EQLayouts.parametricShape, speaker.customGains).map { band, gain in
            var b = band
            b.gain = gain
            return b
        }
    }

    private func value(at index: Int) -> Double {
        speaker.customGains.indices.contains(index) ? Double(speaker.customGains[index]) : 0
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Label("Equalizer", systemImage: "slider.vertical.3")
                    .font(.headline)
                if let saved = speaker.activeSavedEQ {
                    Text(saved.name)
                        .font(.caption.weight(.medium))
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
                Spacer()
                if speaker.canWrite, speaker.eqLocked {
                    Label("Locked", systemImage: "lock.fill")
                        .font(.caption.weight(.medium))
                        .foregroundStyle(.secondary)
                        .help("The equalizer is locked. Unlock it in Settings or the ••• menu.")
                }
                if speaker.canEditEQ {
                    // A SwiftUI Menu doesn't open inside the menu bar panel, so this pops an NSMenu (see MoreMenu).
                    Button("Saved", systemImage: "bookmark") { SavedEQMenu.show(speaker) }
                        .labelStyle(.titleAndIcon)
                        .font(.caption.weight(.medium))
                        .adaptiveGlassButtonStyle()
                        .controlSize(.small)
                        .help("Save this curve, or switch to one you saved")
                }
                if speaker.canEditEQ {
                    Button("Reset", systemImage: "arrow.counterclockwise") {
                        withAnimation(.smooth) { speaker.resetCustom() }
                    }
                    .labelStyle(.titleAndIcon)
                    .font(.caption.weight(.medium))
                    .adaptiveGlassButtonStyle()
                    .controlSize(.small)
                }
            }

            ZStack {
                if let curveBands {
                    ResponseCurve(bands: curveBands, frequencies: specs.map(\.frequency), range: range)
                        .stroke(Theme.accent.opacity(0.55),
                                style: StrokeStyle(lineWidth: 2, lineCap: .round, lineJoin: .round))
                }
                HStack(spacing: 0) {
                    ForEach(specs.indices, id: \.self) { i in
                        BandColumn(index: i, spec: specs[i], value: value(at: i), range: range,
                                   editable: speaker.canEditEQ)
                    }
                }
            }
            .frame(height: 150)
            .overlay(alignment: .bottom) { experimentalPrompt.padding(.bottom, 8) }

            HStack(spacing: 0) {
                ForEach(specs.indices, id: \.self) { i in
                    Text(specs[i].label).frame(maxWidth: .infinity)
                }
            }
            .font(.caption2.monospacedDigit())
            .foregroundStyle(.secondary)
        }
        .padding(14)
        .adaptiveGlass(.regular, in: .rect(cornerRadius: 22))
    }

    /// Models not yet confirmed on hardware need an explicit opt-in before EQ writes.
    @ViewBuilder private var experimentalPrompt: some View {
        if speaker.eq != nil, !speaker.canWrite, let model = speaker.model {
            Button("Enable experimental EQ for \(model.shortName)") {
                speaker.allowExperimentalWrites = true
            }
            .help("EQ changes on this model use JBL's protocol but haven't been tested on hardware yet.")
            .font(.caption.weight(.medium))
            .adaptiveGlassButtonStyle()
            .controlSize(.small)
        }
    }
}

/// Combined filter response drawn across the bar area. Bars are evenly spaced, so x follows
/// band index; between bands the frequency is interpolated logarithmically.
struct ResponseCurve: Shape {
    var bands: [EQBand]
    var frequencies: [Float]
    var range: ClosedRange<Double>

    func path(in rect: CGRect) -> Path {
        var path = Path()
        guard frequencies.count > 1 else { return path }
        let n = frequencies.count
        let logs = frequencies.map { log2(Double($0)) }
        let steps = 120
        for i in 0...steps {
            // Half a column beyond each end.
            let position = -0.5 + Double(n) * Double(i) / Double(steps)
            let lower = min(max(Int(floor(position)), 0), n - 2)
            let t = position - Double(lower)
            let f = pow(2, logs[lower] + (logs[lower + 1] - logs[lower]) * t)
            let column = rect.width / CGFloat(n)
            let point = CGPoint(
                x: column / 2 + CGFloat(position) * column,
                y: BandColumn.y(EQResponse.gain(at: f, bands: bands), range: range, height: rect.height)
            )
            i == 0 ? path.move(to: point) : path.addLine(to: point)
        }
        return path
    }
}

struct BandColumn: View {
    @Environment(SpeakerManager.self) private var speaker
    let index: Int
    let spec: EQBandSpec
    let value: Double
    let range: ClosedRange<Double>
    let editable: Bool

    @State private var dragging = false
    @State private var hovering = false

    static func y(_ g: Double, range: ClosedRange<Double>, height: CGFloat) -> CGFloat {
        let clamped = min(max(g, range.lowerBound), range.upperBound)
        return height * (1 - (clamped - range.lowerBound) / (range.upperBound - range.lowerBound))
    }

    var body: some View {
        GeometryReader { geo in
            let h = geo.size.height
            let zeroY = Self.y(0, range: range, height: h)
            let valueY = Self.y(value, range: range, height: h)

            ZStack(alignment: .top) {
                Capsule()
                    .fill(.primary.opacity(0.08))
                    .frame(width: 8)
                    .frame(maxHeight: .infinity)

                Capsule()
                    .fill(LinearGradient(
                        colors: [Theme.start, Theme.end],
                        startPoint: value >= 0 ? .top : .bottom, endPoint: value >= 0 ? .bottom : .top
                    ))
                    .frame(width: 8, height: max(abs(zeroY - valueY), 2))
                    .offset(y: min(zeroY, valueY))
                    .opacity(editable ? 1 : 0.45)

                if editable {
                    Circle()
                        .fill(.white)
                        .frame(width: 18, height: 18)
                        .shadow(color: .black.opacity(0.25), radius: 3, y: 1)
                        .adaptiveGlass(.interactive, in: .circle)
                        .scaleEffect(dragging ? 1.2 : hovering ? 1.08 : 1)
                        .offset(y: valueY - 9)

                    if dragging || hovering {
                        Text(String(format: spec.step < 1 ? "%+.1f" : "%+.0f", value))
                            .font(.caption2.weight(.semibold).monospacedDigit())
                            .padding(.horizontal, 5)
                            .padding(.vertical, 2)
                            .adaptiveGlass(.regular, in: .capsule)
                            .offset(y: max(valueY - 34, -6))
                            .transition(.opacity)
                    }
                }
            }
            .frame(width: geo.size.width)
            .contentShape(.rect)
            .onHover { hovering = $0 && editable }
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { drag in
                        guard editable else { return }
                        dragging = true
                        let g = range.upperBound - Double(drag.location.y / h) * (range.upperBound - range.lowerBound)
                        speaker.setCustomGain(Float(g), band: index)
                    }
                    .onEnded { _ in dragging = false }
            )
            .animation(.smooth(duration: 0.18), value: value)
            .animation(.smooth(duration: 0.15), value: dragging)
        }
    }
}

/// The equalizer's Saved menu: switch to a saved curve, save the current one, or delete one.
@MainActor
enum SavedEQMenu {
    static func show(_ speaker: SpeakerManager) {
        let menu = NSMenu()
        let active = speaker.activeSavedEQ
        for saved in speaker.savedEQs {
            let item = MoreMenu.ActionItem(saved.name, symbol: nil) { speaker.apply(saved) }
            item.state = saved.id == active?.id ? .on : .off
            menu.addItem(item)
        }
        if !speaker.savedEQs.isEmpty { menu.addItem(.separator()) }
        menu.addItem(MoreMenu.ActionItem("Save Current Curve…", symbol: "bookmark") {
            if let name = askName(suggested: active?.name ?? "My EQ \(speaker.savedEQs.count + 1)") {
                speaker.saveCurrentCurve(as: name)
            }
        })
        if !speaker.savedEQs.isEmpty {
            let delete = NSMenuItem(title: "Delete", action: nil, keyEquivalent: "")
            delete.image = NSImage(systemSymbolName: "trash", accessibilityDescription: nil)
            let submenu = NSMenu()
            for saved in speaker.savedEQs {
                submenu.addItem(MoreMenu.ActionItem(saved.name, symbol: nil) { speaker.deleteSaved(saved) })
            }
            delete.submenu = submenu
            menu.addItem(delete)
        }
        menu.popUp(positioning: nil, at: NSEvent.mouseLocation, in: nil)
    }

    /// Asks for a name; saving under an existing name replaces that curve.
    private static func askName(suggested: String) -> String? {
        let alert = NSAlert()
        alert.messageText = "Save Curve"
        alert.informativeText = "Saving under a name you already use replaces that curve."
        alert.addButton(withTitle: "Save")
        alert.addButton(withTitle: "Cancel")
        let field = NSTextField(string: suggested)
        field.frame = NSRect(x: 0, y: 0, width: 240, height: 24)
        field.placeholderString = "Name"
        alert.accessoryView = field
        alert.window.initialFirstResponder = field
        NSApp.activate(ignoringOtherApps: true)
        guard alert.runModal() == .alertFirstButtonReturn else { return nil }
        return SavedEQs.cleanName(field.stringValue)
    }
}
