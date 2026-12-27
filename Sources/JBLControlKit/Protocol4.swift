import Foundation

/// "Protocol 4", the frame format of newer JBL speakers (Go 5, Grip, Xtreme 5, Boombox 4).
/// From the JBL Portable app via openjbl; not yet confirmed on hardware.
///
/// Header, little-endian: `identifier:u16 (DD00, DD01 forwarded) | command:u16 | count:u8 | index:u8 | length:u16`.
/// Payload of GET/SET: a list of `feature:u16le | length:u16le | value`.
public struct P4Message: Equatable, Sendable {
    public static let get: UInt16 = 0x0001
    public static let set: UInt16 = 0x0002
    public static let notification: UInt16 = 0x0003
    static let maxPacketPayload = 490

    public var command: UInt16
    public var payload: [UInt8]

    public init(command: UInt16, payload: [UInt8]) {
        self.command = command
        self.payload = payload
    }

    /// One or more packets, split at 490 payload bytes.
    public var packets: [Data] {
        let chunks = stride(from: 0, to: max(payload.count, 1), by: Self.maxPacketPayload).map {
            Array(payload[$0..<min($0 + Self.maxPacketPayload, payload.count)])
        }
        return chunks.enumerated().map { index, chunk in
            var p: [UInt8] = [0x00, 0xDD]
            p += le16(command) + [UInt8(chunks.count), UInt8(index)] + le16(UInt16(chunk.count))
            return Data(p + chunk)
        }
    }

    public static func set(_ features: [(UInt16, [UInt8])]) -> P4Message {
        P4Message(command: set, payload: features.flatMap { le16($0.0) + le16(UInt16($0.1.count)) + $0.1 })
    }

    public static func get(_ features: [UInt16]) -> P4Message {
        P4Message(command: get, payload: features.flatMap(le16))
    }

    /// `feature → value` pairs of a GET reply or notification.
    /// Real Protocol 4 replies and notifications (`0x0001`, `0x0003`) carry a 2-byte `00 00` status prefix before the TLV list.
    public var features: [UInt16: [UInt8]] {
        let hasStatusPrefix = command == Self.notification || (payload.count >= 2 && payload[0] == 0x00 && payload[1] == 0x00)
        if hasStatusPrefix, let parsed = parseFeatures(startingAt: 2) {
            return parsed
        }
        if let parsed = parseFeatures(startingAt: 0) {
            return parsed
        }
        if payload.count >= 2, payload[0] == 0x00, payload[1] == 0x00, let parsed = parseFeatures(startingAt: 2) {
            return parsed
        }
        return [:]
    }

    private func parseFeatures(startingAt start: Int) -> [UInt16: [UInt8]]? {
        guard start <= payload.count else { return nil }
        var out: [UInt16: [UInt8]] = [:]
        var o = start
        while o + 4 <= payload.count {
            let feature = UInt16(payload[o]) | UInt16(payload[o + 1]) << 8
            let length = Int(payload[o + 2]) | Int(payload[o + 3]) << 8
            guard o + 4 + length <= payload.count else { return nil }
            out[feature] = Array(payload[(o + 4)..<(o + 4 + length)])
            o += 4 + length
        }
        return o == payload.count ? out : nil
    }
}

/// Protocol 4 device-info features (`0x0001` GET / `0x0003` notification), confirmed on JBL Grip (`0x2132`).
public enum P4Info {
    public static let productID: UInt16 = 0x0004
    public static let color: UInt16 = 0x0005
    public static let name: UInt16 = 0x0006
    public static let firmware: UInt16 = 0x000C
    public static let battery: UInt16 = 0x000D

    public static let readRequest = P4Message.get([productID, color, name, firmware, battery])

    public static func parse(_ message: P4Message) -> [InfoToken] {
        let f = message.features
        var tokens: [InfoToken] = []
        if let v = f[name], !v.isEmpty {
            tokens.append(.name(String(decoding: v, as: UTF8.self)))
        }
        if let v = f[productID], v.count >= 2 {
            tokens.append(.productID(UInt16(v[0]) | UInt16(v[1]) << 8))
        }
        if let v = f[color], !v.isEmpty {
            tokens.append(.color(v[0]))
        }
        if let v = f[battery], !v.isEmpty {
            tokens.append(.battery(level: Int(v[0] & 0x7F), charging: v[0] & 0x80 != 0))
        }
        if let v = f[firmware], !v.isEmpty {
            tokens.append(.firmware(FirmwareVersion.format(v)))
        }
        return tokens
    }
}

/// RGB color for Protocol 4 ambient light control (`0x0D80`).
public struct LightRGB: Equatable, Sendable {
    public var r: UInt8
    public var g: UInt8
    public var b: UInt8

    public init(r: UInt8, g: UInt8, b: UInt8) {
        self.r = r
        self.g = g
        self.b = b
    }
}

/// Current ambient light state on Protocol 4 speakers with `LIGHT_SHOW` (confirmed on JBL Grip `0x2132`).
public struct AmbientLightState: Equatable, Sendable {
    public var isOn: Bool?
    /// Active theme byte (`0x81...0x8C`), preserved across power-off (`0xFF`).
    public var theme: UInt8?
    /// 0...100
    public var brightness: Int?
    /// 0...100
    public var tempo: Int?
    public var color: LightRGB?

    public init(isOn: Bool? = nil, theme: UInt8? = nil, brightness: Int? = nil, tempo: Int? = nil, color: LightRGB? = nil) {
        self.isOn = isOn
        self.theme = theme
        self.brightness = brightness
        self.tempo = tempo
        self.color = color
    }
}

/// Protocol 4 ambient light features (`0x0D00` / `0x0D40` / `0x0D41` / `0x0D42` / `0x0D80`), confirmed on JBL Grip (`0x2132`).
public enum P4Light {
    public static let power: UInt16 = 0x0D00
    public static let theme: UInt16 = 0x0D40
    public static let brightness: UInt16 = 0x0D41
    public static let tempo: UInt16 = 0x0D42
    public static let color: UInt16 = 0x0D80
    /// Valid theme ID range confirmed on JBL Grip (`0x81` through `0x8C`).
    public static let themeRange: ClosedRange<UInt8> = 0x81...0x8C

    public static let readRequest = P4Message.get([power, theme, brightness, tempo, color])

    public static func setPower(_ on: Bool) -> P4Message {
        P4Message.set([(power, [on ? 0x80 : 0x00])])
    }

    public static func setTheme(_ id: UInt8) -> P4Message {
        let clamped = min(max(id, themeRange.lowerBound), themeRange.upperBound)
        return P4Message.set([(theme, [clamped])])
    }

    public static func setBrightness(_ percent: Int) -> P4Message {
        let clamped = UInt8(min(max(percent, 0), 100))
        return P4Message.set([(brightness, [0x80 | clamped])])
    }

    public static func setTempo(_ percent: Int) -> P4Message {
        let clamped = UInt8(min(max(percent, 0), 100))
        return P4Message.set([(tempo, [0x80 | clamped])])
    }

    public static func setColor(_ rgb: LightRGB) -> P4Message {
        P4Message.set([(color, [0x01, rgb.r, rgb.g, rgb.b])])
    }

    /// Merges any ambient light features present in `message` into `state`. Returns `true` if any field matched.
    @discardableResult
    public static func merge(_ message: P4Message, into state: inout AmbientLightState) -> Bool {
        let f = message.features
        var updated = false
        if let v = f[power], let byte = v.first {
            state.isOn = (byte & 0x80) != 0
            updated = true
        }
        if let v = f[theme], let byte = v.first {
            if byte != 0xFF { state.theme = byte }
            updated = true
        }
        if let v = f[brightness], let byte = v.first {
            state.brightness = min(Int(byte & 0x7F), 100)
            updated = true
        }
        if let v = f[tempo], let byte = v.first {
            state.tempo = min(Int(byte & 0x7F), 100)
            updated = true
        }
        if let v = f[color], v.count >= 4 {
            state.color = LightRGB(r: v[1], g: v[2], b: v[3])
            updated = true
        }
        return updated
    }
}

private func le16(_ v: UInt16) -> [UInt8] { [UInt8(v & 0xFF), UInt8(v >> 8)] }

/// Anything the speaker sends on the notify characteristic.
public enum Incoming: Equatable, Sendable {
    case legacy(Frame)
    case p4(P4Message)
}

/// Splits notifications into legacy `AA` frames and (reassembled) Protocol 4 messages.
public struct MessageDecoder: Sendable {
    private var legacy = FrameDecoder()
    private var p4Parts: [UInt8: [UInt8]] = [:]
    private var p4Command: UInt16 = 0

    public init() {}

    public mutating func feed(_ data: Data) -> [Incoming] {
        let b = [UInt8](data)
        if b.count >= 8, b[1] == 0xDD, b[0] <= 0x01 {
            let command = UInt16(b[2]) | UInt16(b[3]) << 8
            let count = b[4], index = b[5]
            let length = Int(b[6]) | Int(b[7]) << 8
            let chunk = Array(b.dropFirst(8).prefix(length))
            if index == 0 { p4Parts = [:]; p4Command = command }
            p4Parts[index] = chunk
            guard p4Parts.count == Int(max(count, 1)) else { return [] }
            let payload = (0..<max(count, 1)).flatMap { p4Parts[$0] ?? [] }
            p4Parts = [:]
            return [.p4(P4Message(command: p4Command, payload: payload))]
        }
        return legacy.feed(data).map(Incoming.legacy)
    }
}
