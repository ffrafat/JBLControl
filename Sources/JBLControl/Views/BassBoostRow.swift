import JBLControlKit
import SwiftUI

/// Bass Boost selector (Off / Deep / Punchy) and LED toggle for models with `BASS_BOOST_SUPPORT`.
struct BassBoostRow: View {
    @Environment(SpeakerManager.self) private var speaker
    @Namespace private var glass

    var body: some View {
        VStack(spacing: 8) {
            HStack(spacing: 10) {
                Label("Bass Boost", systemImage: "speaker.wave.3.fill")
                    .font(.caption.weight(.medium))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                Spacer(minLength: 4)
                AdaptiveGlassContainer(spacing: 4) {
                    HStack(spacing: 4) {
                        ForEach(BassBoostMode.allCases) { mode in
                            let selected = speaker.bassBoost == mode
                            Button {
                                withAnimation(.smooth(duration: 0.25)) { speaker.setBassBoost(mode) }
                            } label: {
                                Text(mode.name)
                                    .font(.caption.weight(selected ? .semibold : .medium))
                                    .foregroundStyle(selected ? .white : .primary)
                                    .padding(.horizontal, 10)
                                    .padding(.vertical, 5)
                                    .contentShape(.capsule)
                            }
                            .buttonStyle(.plain)
                            .adaptiveGlass(selected ? .tinted(Theme.accent) : .interactive, in: .capsule)
                            .adaptiveGlassID(mode.id, in: glass)
                            .accessibilityAddTraits(selected ? .isSelected : [])
                        }
                    }
                }
                .disabled(!speaker.canWrite)
            }

            Divider().opacity(0.25)

            HStack(spacing: 8) {
                let lightOn = speaker.bassBoostLight ?? true
                Label("Bass Boost Light", systemImage: lightOn ? "lightbulb.fill" : "lightbulb.slash")
                    .font(.caption.weight(.medium))
                    .foregroundStyle(.secondary)
                Spacer(minLength: 4)
                Toggle("", isOn: Binding(
                    get: { speaker.bassBoostLight ?? true },
                    set: { speaker.setBassBoostLight($0) }
                ))
                .labelsHidden()
                .toggleStyle(.switch)
                .controlSize(.mini)
                .disabled(!speaker.canWrite || speaker.bassBoostLight == nil)
            }
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 7)
        .adaptiveGlass(.regular, in: .rect(cornerRadius: 16))
    }
}
