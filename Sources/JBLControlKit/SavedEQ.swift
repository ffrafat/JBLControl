import Foundation

/// A custom EQ curve the user saved under a name, like the custom presets in JBL's app.
public struct SavedEQ: Codable, Equatable, Identifiable, Sendable {
    public var id: UUID
    public var name: String
    /// One gain per band of the layout it was saved for, in dB.
    public var gains: [Float]

    public init(id: UUID = UUID(), name: String, gains: [Float]) {
        self.id = id
        self.name = name
        self.gains = gains
    }
}

/// Rules for the saved-curve list. Storage is up to each app (UserDefaults on the Mac, settings.json on Windows).
public enum SavedEQs {
    public static let maxNameLength = 30

    /// Saved curves belong to a band layout, not a model, so every model with the same custom bands
    /// shares them (the Flip 7, Charge 6 and the other 7-band models, say): `"125,250,500,1000,2000,4000,8000"`.
    public static func layoutKey(_ specs: [EQBandSpec]) -> String {
        specs.map { String(Int($0.frequency)) }.joined(separator: ",")
    }

    /// The name as it will be stored: trimmed and shortened, or nil when nothing is left.
    public static func cleanName(_ name: String) -> String? {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.isEmpty ? nil : String(trimmed.prefix(maxNameLength))
    }

    /// The list with `gains` saved as `name`. A curve with the same name (ignoring case) is replaced in
    /// place; otherwise the new one goes at the end. A blank name leaves the list unchanged.
    public static func saving(_ name: String, gains: [Float], to list: [SavedEQ]) -> [SavedEQ] {
        guard let name = cleanName(name) else { return list }
        var list = list
        if let i = list.firstIndex(where: { $0.name.caseInsensitiveCompare(name) == .orderedSame }) {
            list[i].name = name
            list[i].gains = gains
        } else {
            list.append(SavedEQ(name: name, gains: gains))
        }
        return list
    }

    public static func removing(_ id: UUID, from list: [SavedEQ]) -> [SavedEQ] {
        list.filter { $0.id != id }
    }

    /// The saved curve that equals `gains` (to within 0.01 dB), if any.
    public static func matching(_ gains: [Float], in list: [SavedEQ]) -> SavedEQ? {
        list.first { saved in
            saved.gains.count == gains.count && zip(saved.gains, gains).allSatisfy { abs($0 - $1) < 0.01 }
        }
    }

    /// `gains` snapped to each band's range and step, or nil when the band count doesn't match the layout.
    public static func fitted(_ gains: [Float], to specs: [EQBandSpec]) -> [Float]? {
        guard gains.count == specs.count, !specs.isEmpty else { return nil }
        return zip(specs, gains).map { $0.snap($1) }
    }

    public static func decode(_ data: Data?) -> [SavedEQ] {
        guard let data, let list = try? JSONDecoder().decode([SavedEQ].self, from: data) else { return [] }
        return list
    }

    public static func encode(_ list: [SavedEQ]) -> Data {
        (try? JSONEncoder().encode(list)) ?? Data("[]".utf8)
    }
}

/// The battery colors: green from 50%, yellow from 30%, orange above the low-battery threshold, red at or below it.
public enum BatteryTier: Sendable, Equatable {
    case high, medium, low, critical

    public static let lowThreshold = 20

    public init(level: Int) {
        switch level {
        case 50...: self = .high
        case 30..<50: self = .medium
        case (Self.lowThreshold + 1)..<30: self = .low
        default: self = .critical
        }
    }
}
