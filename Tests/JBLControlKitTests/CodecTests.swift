import Foundation
import Testing
@testable import JBLControlKit

// MARK: Catalog

@Test func catalogClassifiesModels() throws {
    let expectations: [(UInt16, ProtocolFamily, SupportLevel)] = [
        (0x2107, .legacyParametric, .verified),     // Flip 7
        (0x20E3, .legacyParametric, .verified),     // Charge 6
        (0x20DC, .legacyLevels, .beta),             // Xtreme 4
        (0x2040, .legacySimple, .verified),         // Charge 5 (issue #1)
        (0x214E, .protocol4Parametric, .experimental), // Boombox 4
        (0x2168, .protocol4Quantized, .experimental),  // Go 5
        (0x0023, .infoOnly, .unsupported),          // Flip 3 (SPP)
    ]
    for (pid, family, support) in expectations {
        let model = try #require(Catalog.model(pid))
        #expect(model.family == family, "\(model.name)")
        #expect(model.support == support, "\(model.name)")
    }
    #expect(Catalog.all.count == 37)
}

@Test func flip7PickerHasJBLPresetsThenCustom() {
    #expect(flip7.pickerPresets.map(\.name) == ["Signature", "Chill", "Energetic", "Vocal", "Custom"])
    #expect(flip7.pickerPresets.last?.category == 0xC2)
    #expect(flip7.color(0x01).name == "Black")
    #expect(Catalog.model(0x2168)!.color(0x1A).name == "Squad")
}

@Test func parametricGainGridSnapsLikeJBLApp() {
    let bands = flip7.customBands
    #expect(bands.map(\.label) == ["125", "250", "500", "1k", "2k", "4k", "8k"])
    #expect(bands[0].snap(-1.0) == -0.75)
    #expect(bands[0].snap(-12) == -9)
    #expect(bands[3].snap(2.3) == 2.5)
    #expect(bands[3].snap(9) == 6)
}

// MARK: Legacy parametric (verified on Flip 7)

@Test func legacyParametricRoundTripsSpeakerBytes() throws {
    let codec = EQCodec(model: flip7)
    var d = MessageDecoder()
    let reply = try #require(d.feed(bytes(flip7EQReply)).first)
    let snapshot = try #require(codec.parse(reply))
    #expect(snapshot == EQSnapshot(activeCategory: 0x06, gains: [4.5, 3.5, 2.5, 1.5, 2.5, 3.5, 4.5]))

    // Writing the speaker's own curve back reproduces its band bytes exactly.
    let write = try #require(codec.setCustom(snapshot.gains!).first)
    #expect(write.prefix(7) == bytes("AA 97 00 62 C2 C2 07"))
    #expect(write.dropFirst(6) == bytes(flip7EQReply).dropFirst(6))
}

@Test func legacyParametricPresetSelectSendsPresetBands() throws {
    let codec = EQCodec(model: flip7)
    let energetic = try #require(flip7.presets.first { $0.category == 0x08 })
    let write = try #require(codec.select(energetic, customGains: Array(repeating: 0, count: 7)).first)
    #expect(write.prefix(7) == bytes("AA 97 00 62 08 08 07"))
    let state = try #require(EQState(payload: Array(write.dropFirst(4))))
    #expect(state.bands == energetic.bands)
}

// MARK: Legacy levels / simple (from the JBL app, unconfirmed)

@Test func legacyLevelsWriteLayout() throws {
    let model = try #require(Catalog.model(0x20DC))
    #expect(model.customBands.count == 5)
    let write = try #require(EQCodec(model: model).setCustom([1, -2, 0, 3, -6]).first)
    #expect(write == bytes("AA 97 00 0E C1 C1 06 05 01 01 02 FE 03 00 04 03 05 FA"))
}

@Test func go4PresetSelectUsesLongFrame() throws {
    // Captured from JBL One (Bluetooth HCI log): preset writes are `AA 97 00 65 <category> <100 bytes>`,
    // where the 100 bytes match the tail of the speaker's own AA 99 reply for that preset.
    let model = try #require(Catalog.model(0x20E4))
    let codec = EQCodec(model: model)
    let expectedHeads: [(String, UInt8, String)] = [
        ("Signature", 0x06, "00 00 00 20 62 ED 6B C0"),
        ("Chill", 0x22, "50 F4 EB 1F FB A4 FC C0"),
        ("Vocal", 0x03, "75 9C E3 1F F0 DD E2 C0"),
        ("Energetic", 0x08, "A9 75 F4 1F 96 70 91 C0"),
    ]
    for (name, category, head) in expectedHeads {
        let preset = try #require(model.presets.first { $0.name == name })
        #expect(preset.category == category)
        let write = try #require(codec.select(preset, customGains: [4, 1, -1, 1, 2]).first)
        #expect(write.count == 4 + 101, Comment(rawValue: name))
        let expected = bytes("AA 97 00 65 " + String(format: "%02X", category) + " " + head)
        #expect(Data(write.prefix(13)) == expected, Comment(rawValue: name))
    }
}

@Test func levelsPresetsOnUnconfirmedModelKeepShortFrame() throws {
    // Xtreme 4 has no captured blocks yet, so it keeps the old custom-style frame.
    let model = try #require(Catalog.model(0x20DC))
    let preset = try #require(model.presets.first)
    let write = try #require(EQCodec(model: model).select(preset, customGains: [1, -2, 0, 3, -6]).first)
    #expect(Data(write.prefix(7)) == bytes("AA 97 00 0E 06 C1 06"))
}

@Test func legacySimpleWriteAndReply() throws {
    let model = try #require(Catalog.model(0x2040))
    let codec = EQCodec(model: model)
    #expect(codec.readRequests() == [bytes("AA 6C 01 00")])
    #expect(codec.setCustom([2, 0, -3]) == [bytes("AA 6E 08 C1 03 01 02 02 00 03 FD")])
    // scope 00, active C1, category C1 with bass +2, mid 0, treble −3
    let reply = Incoming.legacy(Frame(0x6D, [0x00, 0xC1, 0xC1, 0x03, 0x01, 0x02, 0x02, 0x00, 0x03, 0xFD]))
    #expect(codec.parse(reply) == EQSnapshot(activeCategory: 0xC1, gains: [2, 0, -3]))
}

// MARK: Protocol 4 (byte layout pinned by openjbl's test_protocol4_write_frame_is_byte_exact)

@Test func protocol4ParametricWriteIsByteExact() throws {
    let model = try #require(Catalog.model(0x214E))
    let packet = try #require(EQCodec(model: model).setCustom(Array(repeating: 0, count: 7)).first)
    let b = [UInt8](packet)
    #expect(Array(b[0..<6]) == [0x00, 0xDD, 0x02, 0x00, 0x01, 0x00])   // DD00, SET, 1 packet, index 0
    #expect(Int(b[6]) | Int(b[7]) << 8 == b.count - 8)
    #expect(Array(b[8..<10]) == [0x02, 0x0E])                           // feature 0E02
    let value = Array(b[12...])
    #expect(Int(b[10]) | Int(b[11]) << 8 == value.count)
    #expect(Array(value[0..<3]) == [0xC1, 0x01, 0x07])
    #expect(Array(value[3..<19]) == [0, 0, 0, 0, 0, 0, 0xBB, 0x80, 0, 0, 0, 0, 0, 0, 0, 0])
    // Band 1: low shelf, frequency before gain.
    #expect(value[19] == 0)
    #expect(EQState.float(value, 20) == 125 && EQState.float(value, 24) == 0)
}

@Test func protocol4ReplyRoundTrips() throws {
    let model = try #require(Catalog.model(0x214E))
    let codec = EQCodec(model: model)
    let gains: [Float] = [3, -1.5, 0, 2, 0, 1, -2]
    // A GET reply carrying the same feature value we would write.
    let value = P4EQ.parametricValue(category: 0xC1, bands: zip(EQLayouts.parametricShape, gains).map { var b = $0; b.gain = $1; return b })
    let reply = P4Message(command: P4Message.get, payload: [0x02, 0x0E, UInt8(value.count & 0xFF), UInt8(value.count >> 8)] + value)
    var d = MessageDecoder()
    let incoming = try #require(d.feed(reply.packets[0]).first)
    #expect(codec.parse(incoming) == EQSnapshot(activeCategory: 0xC1, gains: gains))
}

@Test func protocol4QuantizedUsesStepIndices() throws {
    let model = try #require(Catalog.model(0x2168))
    let packet = try #require(EQCodec(model: model).setCustom([6, 0, -6, 0.5, 0, 0, 0]).first)
    // value: C1 | band1 index of +6 = 0 | 0 dB = 12 | −6 dB = 24 | +0.5 = 11 | 12 | 12 | 12
    #expect(Array(packet.suffix(8)) == [0xC1, 0, 12, 24, 11, 12, 12, 12])
    #expect(P4EQ.quantizedValue([-9, 0, 0, 0, 0, 0, 0])?[1] == 24)
    #expect(P4EQ.quantizedValue([0.3, 0, 0, 0, 0, 0, 0]) == nil)
}

@Test func protocol4MessagesSplitAndReassemble() {
    let big = P4Message(command: P4Message.get, payload: Array(repeating: 0x5A, count: 1000))
    let packets = big.packets
    #expect(packets.count == 3)
    var d = MessageDecoder()
    #expect(d.feed(packets[0]).isEmpty)
    #expect(d.feed(packets[1]).isEmpty)
    #expect(d.feed(packets[2]) == [.p4(big)])
}

@Test func boombox4NotificationEQParses() throws {
    let model = try #require(Catalog.model(0x214E))
    let codec = EQCodec(model: model)
    var d = MessageDecoder()
    // Captured from a real JBL Boombox 4 (PID 214E, firmware 26.32.10) answering 0E01=FF with Signature (0x80 -> 0x06).
    let packet = bytes("""
    00 DD 03 00 01 00 74 00 00 00 02 0E 6E 00 80 01 07 00 00 00 00 00 00 BB 80 00 00 00 00 00 00 00 00 \
    00 42 FA 00 00 00 00 00 00 3F 34 FD F4 01 43 7A 00 00 00 00 00 00 40 00 00 00 01 43 FA 00 00 00 00 \
    00 00 40 00 00 00 01 44 7A 00 00 00 00 00 00 40 00 00 00 01 44 FA 00 00 00 00 00 00 40 00 00 00 01 \
    45 7A 00 00 00 00 00 00 40 00 00 00 02 45 FA 00 00 00 00 00 00 3F 34 FD F4
    """)
    let incoming = try #require(d.feed(packet).first)
    #expect(codec.parse(incoming) == EQSnapshot(activeCategory: 0x06, gains: nil))
}

@Test func boombox4InfoParses() throws {
    var d = MessageDecoder()
    // Captured from the same JBL Boombox 4 (PID 214E) answering P4 GET 0x0004..0x000D.
    let packet = bytes("""
    00 DD 01 00 01 00 2A 00 00 00 04 00 02 00 4E 21 05 00 01 00 00 \
    06 00 0D 00 4A 42 4C 20 42 6F 6F 6D 62 6F 78 20 34 \
    0C 00 03 00 1A 20 0A 0D 00 01 00 E4
    """)
    guard case .p4(let msg) = try #require(d.feed(packet).first) else {
        Issue.record("Expected P4 message")
        return
    }
    #expect(P4Info.parse(msg) == [
        .name("JBL Boombox 4"),
        .productID(0x214E),
        .color(0x00),
        .battery(level: 100, charging: true),
        .firmware("26.32.10"),
    ])
}

@Test func boombox4BassBoostParsesAndEncodes() throws {
    let boombox4 = try #require(Catalog.model(0x214E))
    #expect(boombox4.hasBassBoost)
    #expect(!flip7.hasBassBoost)

    var d = MessageDecoder()
    for (hex, expected): (String, BassBoostMode) in [
        ("00 DD 03 00 01 00 07 00 00 00 09 20 01 00 81", .deep),
        ("00 DD 03 00 01 00 07 00 00 00 09 20 01 00 82", .punchy),
        ("00 DD 03 00 01 00 07 00 00 00 09 20 01 00 01", .off),
    ] {
        guard case .p4(let msg) = try #require(d.feed(bytes(hex)).first) else {
            Issue.record("Expected P4 message")
            return
        }
        #expect(P4BassBoost.parse(msg) == expected)
    }
    #expect(P4BassBoost.readRequest.packets == [bytes("00 DD 01 00 01 00 02 00 09 20")])
    #expect(P4BassBoost.setRequest(.deep).packets == [bytes("00 DD 02 00 01 00 05 00 09 20 01 00 81")])
    #expect(P4BassBoost.setRequest(.punchy).packets == [bytes("00 DD 02 00 01 00 05 00 09 20 01 00 82")])
    #expect(P4BassBoost.setRequest(.off).packets == [bytes("00 DD 02 00 01 00 05 00 09 20 01 00 01")])
}

@Test func boombox4BassBoostLightParsesAndEncodes() throws {
    var d = MessageDecoder()
    for (hex, expected): (String, Bool) in [
        ("00 DD 03 00 01 00 07 00 00 00 45 0D 01 00 01", true),
        ("00 DD 03 00 01 00 07 00 00 00 45 0D 01 00 00", false),
    ] {
        guard case .p4(let msg) = try #require(d.feed(bytes(hex)).first) else {
            Issue.record("Expected P4 message")
            return
        }
        #expect(P4BassBoostLight.parse(msg) == expected)
    }
    #expect(P4BassBoostLight.readRequest.packets == [bytes("00 DD 01 00 01 00 02 00 45 0D")])
    #expect(P4BassBoostLight.setRequest(enabled: true).packets == [bytes("00 DD 02 00 01 00 05 00 45 0D 01 00 01")])
    #expect(P4BassBoostLight.setRequest(enabled: false).packets == [bytes("00 DD 02 00 01 00 05 00 45 0D 01 00 00")])
}

// MARK: Speaker identity

@Test func sameSpeakerAcrossRotatedAddressesAndTruncatedNames() {
    #expect(SpeakerIdentity.matches(name: "FFR JBL Fli", productID: 0x2107, name: "FFR JBL Flip 7", productID: 0x2107))
    #expect(SpeakerIdentity.matches(name: "FFR JBL Flip 7", productID: nil, name: "FFR JBL Fli", productID: 0x2107))
    #expect(!SpeakerIdentity.matches(name: "FFR JBL Flip 7", productID: 0x2107, name: "Kitchen", productID: 0x2107))
    #expect(!SpeakerIdentity.matches(name: "JBL Flip 7", productID: 0x2107, name: "JBL Flip 7", productID: 0x20E3))
    #expect(!SpeakerIdentity.matches(name: "", productID: 0x2107, name: "JBL Flip 7", productID: 0x2107))
}

// MARK: Charge 5, captured by @shortrockerz (issue #1): firmware 0.8.9.0, macOS 15.7.9

@Test func charge5InfoParses() {
    var d = FrameDecoder()
    let frames = d.feed(bytes("""
    AA 12 0F 00 C1 0C 4A 42 4C 20 43 68 61 72 67 65 20 35 AA 12 04 00 42 20 40 \
    AA 12 03 00 44 94 AA 42 04 00 08 09 00
    """))
    #expect(frames.prefix(3).compactMap { InfoToken.parse($0.payload) } == [
        .name("JBL Charge 5"), .productID(0x2040), .battery(level: 20, charging: true),
    ])
    #expect(frames.last.map { FirmwareVersion.format($0.payload) } == "0.8.9.0")
}

@Test func charge5EQReplySplitAcrossNotifications() throws {
    let model = try #require(Catalog.model(0x2040))
    let codec = EQCodec(model: model)
    var d = MessageDecoder()
    // The 18-byte 0x6D reply arrived as two notifications.
    #expect(d.feed(bytes("AA 6D 12 02 01 01 03 01 00 02 00")).isEmpty)
    let reply = try #require(d.feed(bytes("03 00 C1 03 01 00 02 00 03 00")).first)
    // Before the write: category 01 active; custom C1 at 0/0/0.
    #expect(codec.parse(reply) == EQSnapshot(activeCategory: 0x01, gains: [0, 0, 0]))

    #expect(d.feed(bytes("AA 6D 12 02 C1 01 03 01 00 02 00")).isEmpty)
    let after = try #require(d.feed(bytes("03 00 C1 03 01 00 02 00 03 00")).first)
    #expect(codec.parse(after) == EQSnapshot(activeCategory: 0xC1, gains: [0, 0, 0]))
}

@Test func charge5CustomWriteMatchesCaptureAndIsAcknowledged() throws {
    let model = try #require(Catalog.model(0x2040))
    #expect(!model.writesNeedOptIn)
    #expect(EQCodec(model: model).setCustom([0, 0, 0]) == [bytes("AA 6E 08 C1 03 01 00 02 00 03 00")])
    var d = FrameDecoder()
    // DEV_ACK for 0x6E with status 00 (success).
    #expect(d.feed(bytes("AA 00 02 6E 00")) == [Frame(0x00, [0x6E, 0x00])])
}
