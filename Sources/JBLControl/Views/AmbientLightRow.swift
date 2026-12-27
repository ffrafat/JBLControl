import AppKit
import JBLControlKit
import SwiftUI

/// Ambient light controls (power, brightness, RGB color, theme, tempo) for Protocol 4 speakers with `LIGHT_SHOW`.
struct AmbientLightRow: View {
    @Environment(SpeakerManager.self) private var speaker
    @State private var expanded = true
    @State private var draftBrightness: Double?
    @State private var draftTempo: Double?
    @State private var lastWrite = Date.distantPast

    private static let swatches: [(name: String, rgb: LightRGB)] = [
        ("White", LightRGB(r: 255, g: 255, b: 255)),
        ("Warm", LightRGB(r: 255, g: 210, b: 125)),
        ("Red", LightRGB(r: 255, g: 59, b: 48)),
        ("Orange", LightRGB(r: 255, g: 110, b: 44)),
        ("Yellow", LightRGB(r: 255, g: 214, b: 10)),
        ("Green", LightRGB(r: 52, g: 199, b: 89)),
        ("Cyan", LightRGB(r: 50, g: 173, b: 230)),
        ("Blue", LightRGB(r: 0, g: 122, b: 255)),
        ("Purple", LightRGB(r: 175, g: 82, b: 222)),
    ]

    private var light: AmbientLightState { speaker.light ?? AmbientLightState() }
    private var isOn: Bool { light.isOn ?? false }
    private var brightnessValue: Double { draftBrightness ?? Double(light.brightness ?? 50) }
    private var tempoValue: Double { draftTempo ?? Double(light.tempo ?? 50) }
    private var currentTheme: UInt8 { light.theme ?? P4Light.themeRange.lowerBound }
    private var themeIndex: Int { Int(currentTheme) - Int(P4Light.themeRange.lowerBound) + 1 }
    private var themeCount: Int { Int(P4Light.themeRange.upperBound) - Int(P4Light.themeRange.lowerBound) + 1 }

    var body: some View {
        VStack(spacing: 10) {
            HStack(spacing: 8) {
                Button {
                    withAnimation(.smooth(duration: 0.25)) { expanded.toggle() }
                } label: {
                    HStack(spacing: 6) {
                        Image(systemName: isOn ? "lightbulb.fill" : "lightbulb.slash")
                            .font(.caption.weight(.semibold))
                            .foregroundStyle(isOn ? activeTint : .secondary)
                            .contentTransition(.symbolEffect(.replace))
                        Text("Ambient Light")
                            .font(.caption.weight(.medium))
                            .foregroundStyle(.secondary)
                        if isOn {
                            Image(systemName: "chevron.right")
                                .font(.system(size: 9, weight: .semibold))
                                .foregroundStyle(.tertiary)
                                .rotationEffect(.degrees(expanded ? 90 : 0))
                        }
                    }
                    .contentShape(.rect)
                }
                .buttonStyle(.plain)
                .focusEffectDisabled()

                Spacer(minLength: 4)

                Toggle("", isOn: Binding(
                    get: { isOn },
                    set: { speaker.setLightPower($0) }
                ))
                .labelsHidden()
                .toggleStyle(.switch)
                .controlSize(.mini)
                .disabled(!speaker.canWrite || speaker.light == nil)
            }

            if isOn && expanded {
                Divider().opacity(0.25)

                // Brightness (0x0D41)
                HStack(spacing: 8) {
                    Image(systemName: "sun.max.fill")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .frame(width: 16)
                    Slider(
                        value: Binding(
                            get: { brightnessValue },
                            set: { v in
                                draftBrightness = v
                                throttled { speaker.setLightBrightness(Int(v.rounded())) }
                            }
                        ),
                        in: 0...100
                    ) { editing in
                        if !editing, let v = draftBrightness {
                            speaker.setLightBrightness(Int(v.rounded()))
                            draftBrightness = nil
                        }
                    }
                    .controlSize(.small)
                    .disabled(!speaker.canWrite)
                    .accessibilityLabel("Brightness")

                    Text("\(Int(brightnessValue.rounded()))%")
                        .font(.caption2.weight(.medium))
                        .monospacedDigit()
                        .foregroundStyle(.secondary)
                        .frame(width: 30, alignment: .trailing)
                }

                // Color swatches + arbitrary RGB picker (0x0D80)
                HStack(spacing: 6) {
                    ForEach(Self.swatches, id: \.name) { swatch in
                        let selected = light.color == swatch.rgb
                        Button {
                            speaker.setLightColor(swatch.rgb)
                        } label: {
                            Circle()
                                .fill(Color(rgb: swatch.rgb))
                                .frame(width: 18, height: 18)
                                .overlay {
                                    Circle()
                                        .strokeBorder(selected ? Color.primary : Color.primary.opacity(0.2),
                                                      lineWidth: selected ? 2 : 0.75)
                                }
                        }
                        .buttonStyle(.plain)
                        .focusEffectDisabled()
                        .help(swatch.name)
                        .disabled(!speaker.canWrite)
                    }
                    Spacer(minLength: 2)
                    ColorPicker("", selection: Binding(
                        get: { Color(rgb: light.color ?? LightRGB(r: 255, g: 255, b: 255)) },
                        set: { color in
                            if let rgb = color.lightRGB {
                                throttled { speaker.setLightColor(rgb) }
                            }
                        }
                    ), supportsOpacity: false)
                    .labelsHidden()
                    .scaleEffect(0.85)
                    .frame(width: 24, height: 20)
                    .disabled(!speaker.canWrite)
                    .help("Custom color")
                }

                // Theme stepper (0x0D40) + Tempo slider (0x0D42)
                HStack(spacing: 8) {
                    Image(systemName: "sparkles")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .frame(width: 16)
                    Text("Theme")
                        .font(.caption2.weight(.medium))
                        .foregroundStyle(.secondary)
                    Spacer(minLength: 4)
                    HStack(spacing: 4) {
                        Button { stepTheme(-1) } label: {
                            Image(systemName: "chevron.left")
                                .font(.system(size: 10, weight: .semibold))
                                .frame(width: 22, height: 22)
                                .contentShape(.circle)
                        }
                        .buttonStyle(.plain)
                        .adaptiveGlass(.interactive, in: .circle)
                        .focusEffectDisabled()

                        Text("\(themeIndex) / \(themeCount)")
                            .font(.caption2.weight(.semibold))
                            .monospacedDigit()
                            .frame(minWidth: 44)

                        Button { stepTheme(1) } label: {
                            Image(systemName: "chevron.right")
                                .font(.system(size: 10, weight: .semibold))
                                .frame(width: 22, height: 22)
                                .contentShape(.circle)
                        }
                        .buttonStyle(.plain)
                        .adaptiveGlass(.interactive, in: .circle)
                        .focusEffectDisabled()
                    }
                    .disabled(!speaker.canWrite)
                }

                HStack(spacing: 8) {
                    Image(systemName: "metronome.fill")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .frame(width: 16)
                    Slider(
                        value: Binding(
                            get: { tempoValue },
                            set: { v in
                                draftTempo = v
                                throttled { speaker.setLightTempo(Int(v.rounded())) }
                            }
                        ),
                        in: 0...100
                    ) { editing in
                        if !editing, let v = draftTempo {
                            speaker.setLightTempo(Int(v.rounded()))
                            draftTempo = nil
                        }
                    }
                    .controlSize(.small)
                    .disabled(!speaker.canWrite)
                    .accessibilityLabel("Tempo")

                    Text("\(Int(tempoValue.rounded()))%")
                        .font(.caption2.weight(.medium))
                        .monospacedDigit()
                        .foregroundStyle(.secondary)
                        .frame(width: 30, alignment: .trailing)
                }
            }
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 8)
        .adaptiveGlass(.regular, in: .rect(cornerRadius: 16))
        .animation(.smooth(duration: 0.25), value: isOn)
        .animation(.smooth(duration: 0.25), value: expanded)
    }

    private var activeTint: Color {
        guard let c = light.color else { return Theme.accent }
        // Pure white blends into light mode; fall back to warm accent for the lightbulb icon.
        if c.r > 235 && c.g > 235 && c.b > 235 { return Theme.accent }
        return Color(rgb: c)
    }

    private func stepTheme(_ delta: Int) {
        let minVal = Int(P4Light.themeRange.lowerBound)
        let span = themeCount
        let offset = (Int(currentTheme) - minVal + delta + span) % span
        speaker.setLightTheme(UInt8(minVal + offset))
    }

    private func throttled(_ action: () -> Void) {
        let now = Date()
        guard now.timeIntervalSince(lastWrite) >= 0.12 else { return }
        lastWrite = now
        action()
    }
}

private extension Color {
    init(rgb: LightRGB) {
        self.init(red: Double(rgb.r) / 255, green: Double(rgb.g) / 255, blue: Double(rgb.b) / 255)
    }

    var lightRGB: LightRGB? {
        guard let ns = NSColor(self).usingColorSpace(.sRGB) else { return nil }
        return LightRGB(
            r: UInt8(clamping: Int((ns.redComponent * 255).rounded())),
            g: UInt8(clamping: Int((ns.greenComponent * 255).rounded())),
            b: UInt8(clamping: Int((ns.blueComponent * 255).rounded()))
        )
    }
}
