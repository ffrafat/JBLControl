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
    /// Real Protocol 4 replies/notifications (`0x0001`, `0x0003`) carry a 2-byte `00 00` status prefix before the TLV list.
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

/// Protocol 4 device-info features (`0x0001` GET / `0x0003` notification), confirmed on JBL Boombox 4 (`0x214E`).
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

/// Bass Boost modes on Protocol 4 speakers with `BASS_BOOST_SUPPORT` (confirmed on JBL Boombox 4, feature `0x2009`).
public enum BassBoostMode: UInt8, CaseIterable, Identifiable, Sendable {
    case off = 0x01
    case deep = 0x81
    case punchy = 0x82

    public var id: UInt8 { rawValue }

    public var name: String {
        switch self {
        case .off: "Off"
        case .deep: "Deep"
        case .punchy: "Punchy"
        }
    }

    public static func decode(_ byte: UInt8) -> BassBoostMode {
        guard byte & 0x80 != 0 else { return .off }
        return byte == 0x82 ? .punchy : .deep
    }
}

/// Protocol 4 Bass Boost control (`0x2009`), confirmed on JBL Boombox 4 (`0x214E`).
public enum P4BassBoost {
    public static let featureID: UInt16 = 0x2009

    public static let readRequest = P4Message.get([featureID])

    public static func setRequest(_ mode: BassBoostMode) -> P4Message {
        P4Message.set([(featureID, [mode.rawValue])])
    }

    public static func parse(_ message: P4Message) -> BassBoostMode? {
        guard let v = message.features[featureID], let byte = v.first else { return nil }
        return BassBoostMode.decode(byte)
    }
}

/// Protocol 4 Bass Boost Light (horn/logo LED) control (`0x0D45`), from JBL One (`V5BassBoostLight`).
public enum P4BassBoostLight {
    public static let featureID: UInt16 = 0x0D45

    public static let readRequest = P4Message.get([featureID])

    public static func setRequest(enabled: Bool) -> P4Message {
        P4Message.set([(featureID, [enabled ? 0x01 : 0x00])])
    }

    public static func parse(_ message: P4Message) -> Bool? {
        guard let v = message.features[featureID], let byte = v.first else { return nil }
        return byte != 0x00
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
