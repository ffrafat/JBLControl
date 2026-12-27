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
        (0x2132, .protocol4Quantized, .verified),   // Grip (Protocol 4)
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
    // DD00 | SET | 1 | 0 | len (152) | feature 0E7F | len (148) | C1 | 7 step indices | 7 × 20-byte Q29 biquads
    let b = [UInt8](packet)
    #expect(Array(b[0..<6]) == [0x00, 0xDD, 0x02, 0x00, 0x01, 0x00])
    #expect(Array(b[8..<10]) == [0x7F, 0x0E])
    let value = Array(b[12...])
    #expect(value.count == 148)
    // value: C1 | band1 index of +6 = 0 | 0 dB = 12 | −6 dB = 24 | +0.5 = 11 | 12 | 12 | 12
    #expect(Array(value[0..<8]) == [0xC1, 0, 12, 24, 11, 12, 12, 12])
    #expect(P4EQ.quantizedValue([-9, 0, 0, 0, 0, 0, 0])?[1] == 24)
    #expect(P4EQ.quantizedValue([0.3, 0, 0, 0, 0, 0, 0]) == nil)
}

@Test func gripInfoParses() throws {
    let grip = try #require(Catalog.model(0x2132))
    #expect(!grip.writesNeedOptIn)
    #expect(grip.pickerPresets.map(\.name) == ["Signature", "Chill", "Energetic", "Vocal", "Custom"])
    #expect(grip.color(0x02).name == "Blue")

    var d = MessageDecoder()
    // Captured from a real JBL Grip (PID 2132, Blue, firmware 26.14.12) answering P4 GET 0x0004..0x000D.
    let infoReply = bytes("""
    00 DD 01 00 01 00 25 00 00 00 04 00 02 00 32 21 05 00 01 00 02 \
    06 00 08 00 4A 42 4C 20 47 72 69 70 0C 00 03 00 1A 0E 0C 0D 00 01 00 17
    """)
    guard case .p4(let msg) = try #require(d.feed(infoReply).first) else {
        Issue.record("Expected P4 message")
        return
    }
    #expect(P4Info.parse(msg) == [
        .name("JBL Grip"),
        .productID(0x2132),
        .color(0x02),
        .battery(level: 23, charging: false),
        .firmware("26.14.12"),
    ])

    // Unsolicited battery notifications (0x1B = 27% discharging, 0x96 = 22% charging).
    for (hex, level, charging): (String, Int, Bool) in [
        ("00 DD 03 00 01 00 07 00 00 00 0D 00 01 00 1B", 27, false),
        ("00 DD 03 00 01 00 07 00 00 00 0D 00 01 00 96", 22, true),
    ] {
        guard case .p4(let n) = try #require(d.feed(bytes(hex)).first) else {
            Issue.record("Expected P4 notification")
            return
        }
        #expect(P4Info.parse(n) == [.battery(level: level, charging: charging)])
    }
}

@Test func gripEQPresetsAndCustomRoundTrip() throws {
    let grip = try #require(Catalog.model(0x2132))
    let codec = EQCodec(model: grip)
    #expect(codec.writeRepliesWithState)
    var d = MessageDecoder()

    // Captured 0x0E7E Signature notification (0x80 -> 0x06) from JBL Grip firmware 26.14.12.
    let sigNotification = bytes("""
    00 DD 03 00 01 00 93 00 00 00 7E 0E 8D 00 80 \
    00 00 00 20 2B 95 BD C0 E0 95 44 1F D6 6A 42 3F 21 6A BB E0 \
    00 00 00 20 8E A1 8D C0 EA 11 7B 1F 73 5E 72 3F 17 EE 84 E0 \
    00 00 00 20 B6 18 2A C1 25 6B F8 1E 4B E7 D5 3E DC 94 07 E1 \
    00 00 00 20 8B 7A 8D C2 67 42 FA 1D 76 85 72 3D 9A BD 05 E2 \
    00 00 00 20 51 0A F0 C5 B0 4D 1C 1C B0 F5 0F 3A 51 B2 E3 E3 \
    00 00 00 20 51 97 BB CE 36 8E E3 18 B0 68 44 31 CB 71 1C E7 \
    00 00 00 20 65 94 27 EC 59 D7 B0 07 9C 6B D8 13 A8 28 4F F8
    """)
    let sigIncoming = try #require(d.feed(sigNotification).first)
    #expect(codec.parse(sigIncoming) == EQSnapshot(activeCategory: 0x06, gains: nil))

    // Computed Signature Q29 biquads match the hardware's own 0x0E7E bytes within float32 rounding (~32 LSB on 2^29).
    let sigPreset = try #require(grip.presets.first { $0.category == 0x06 })
    let sigWrite = try #require(codec.select(sigPreset, customGains: Array(repeating: 0, count: 7)).first)
    let writtenValue = Array([UInt8](sigWrite).dropFirst(12))
    let capturedValue = Array([UInt8](sigNotification).dropFirst(14))
    #expect(writtenValue.count == 141 && capturedValue.count == 141)
    #expect(writtenValue[0] == 0x80)
    for i in 0..<35 {
        let o = 1 + i * 4
        let a = Int32(bitPattern: UInt32(writtenValue[o]) | UInt32(writtenValue[o + 1]) << 8 | UInt32(writtenValue[o + 2]) << 16 | UInt32(writtenValue[o + 3]) << 24)
        let b = Int32(bitPattern: UInt32(capturedValue[o]) | UInt32(capturedValue[o + 1]) << 8 | UInt32(capturedValue[o + 2]) << 16 | UInt32(capturedValue[o + 3]) << 24)
        #expect(abs(Int64(a) - Int64(b)) <= 32, "coeff \(i): \(a) vs \(b)")
    }

    // Captured 0x0E7E Energetic notification (0x82 -> 0x08).
    let energeticNotification = bytes("""
    00 DD 03 00 01 00 93 00 00 00 7E 0E 8D 00 82 \
    9F C2 FA 1F 46 56 60 C0 B9 59 A5 1F E3 9A 9F 3F D1 D4 5F E0 \
    C4 D5 3A 20 33 93 64 C0 FC 2B 66 1F CD 6C 9B 3F 40 FE 5E E0 \
    00 00 00 20 B5 18 2A C1 26 6B F8 1E 4B E7 D5 3E DA 94 07 E1 \
    D0 37 85 20 41 40 B4 C3 69 EF F4 1C BF BF 4B 3C C7 D8 85 E2 \
    00 00 00 20 4D 0A F0 C5 B2 4D 1C 1C B3 F5 0F 3A 4E B2 E3 E3 \
    06 A0 3E 21 DD 4B E4 DE 9D 3D 24 15 23 B4 1B 21 5C 22 9D E9 \
    00 00 00 20 54 94 27 EC 57 D7 B0 07 AC 6B D8 13 A9 28 4F F8
    """)
    #expect(codec.parse(try #require(d.feed(energeticNotification).first)) == EQSnapshot(activeCategory: 0x08, gains: nil))

    // Captured 0x0E7E Custom notification (0xC1, [+2, 0, 0, 0, 0, 0, 0]) echoed after writing 0x0E7F.
    let customNotification = bytes("""
    00 DD 03 00 01 00 9A 00 00 00 7E 0E 94 00 C1 08 0C 0C 0C 0C 0C 0C \
    33 ED 0A 20 AE 3A B3 C0 49 47 44 1F 67 05 4D 3F 9A 0B B1 E0 \
    00 00 00 20 8D A1 8D C0 EA 11 7B 1F 73 5E 72 3F 16 EE 84 E0 \
    00 00 00 20 B5 18 2A C1 26 6B F8 1E 4B E7 D5 3E DA 94 07 E1 \
    00 00 00 20 89 7A 8D C2 68 42 FA 1D 77 85 72 3D 98 BD 05 E2 \
    00 00 00 20 4D 0A F0 C5 B2 4D 1C 1C B3 F5 0F 3A 4E B2 E3 E3 \
    00 00 00 20 46 97 BB CE 39 8E E3 18 BA 68 44 31 C7 71 1C E7 \
    00 00 00 20 54 94 27 EC 57 D7 B0 07 AC 6B D8 13 A9 28 4F F8
    """)
    #expect(codec.parse(try #require(d.feed(customNotification).first)) == EQSnapshot(activeCategory: 0xC1, gains: [2, 0, 0, 0, 0, 0, 0]))
    let customWrite = try #require(codec.setCustom([2, 0, 0, 0, 0, 0, 0]).first)
    let customWrittenValue = Array([UInt8](customWrite).dropFirst(12))
    let customCapturedValue = Array([UInt8](customNotification).dropFirst(14))
    #expect(customWrittenValue.count == 148 && customCapturedValue.count == 148)
    #expect(Array(customWrittenValue[0..<8]) == Array(customCapturedValue[0..<8]))
    for i in 0..<35 {
        let o = 8 + i * 4
        let a = Int32(bitPattern: UInt32(customWrittenValue[o]) | UInt32(customWrittenValue[o + 1]) << 8 | UInt32(customWrittenValue[o + 2]) << 16 | UInt32(customWrittenValue[o + 3]) << 24)
        let b = Int32(bitPattern: UInt32(customCapturedValue[o]) | UInt32(customCapturedValue[o + 1]) << 8 | UInt32(customCapturedValue[o + 2]) << 16 | UInt32(customCapturedValue[o + 3]) << 24)
        #expect(abs(Int64(a) - Int64(b)) <= 16, "custom coeff \(i): \(a) vs \(b)")
    }
}

@Test func gripAmbientLightParsesAndEncodes() throws {
    let grip = try #require(Catalog.model(0x2132))
    #expect(grip.hasLightShow)
    #expect(!flip7.hasLightShow)

    var d = MessageDecoder()
    var state = AmbientLightState()
    // Captured from a real JBL Grip (PID 2132, firmware 26.14.12) answering P4 GET 0x0D00..0x0D80.
    let baseline = bytes("00 DD 01 00 01 00 28 00 00 00 00 0D 01 00 80 40 0D 01 00 8A 41 0D 01 00 B5 42 0D 01 00 B2 43 0D 01 00 81 46 0D 01 00 01 80 0D 04 00 01 FF FF FF")
    guard case .p4(let msg) = try #require(d.feed(baseline).first) else {
        Issue.record("Expected P4 message")
        return
    }
    #expect(P4Light.merge(msg, into: &state))
    #expect(state == AmbientLightState(isOn: true, theme: 0x8A, brightness: 53, tempo: 50, color: LightRGB(r: 255, g: 255, b: 255)))

    // Power-off reply sets 0x0D00=00, 0x0D40=FF, 0x0D41=35 (bit 7 cleared); theme 0x8A is preserved.
    let offReply = bytes("00 DD 01 00 01 00 28 00 00 00 00 0D 01 00 00 40 0D 01 00 FF 41 0D 01 00 35 42 0D 01 00 B2 43 0D 01 00 81 46 0D 01 00 01 80 0D 04 00 01 FF FF FF")
    guard case .p4(let offMsg) = try #require(d.feed(offReply).first) else { return }
    #expect(P4Light.merge(offMsg, into: &state))
    #expect(state.isOn == false)
    #expect(state.theme == 0x8A)
    #expect(state.brightness == 53)

    // Color notification (0x0D80 = 01 00 66 FF) and brightness notification (0x0D41 = 90 -> 16%).
    guard case .p4(let colorMsg) = try #require(d.feed(bytes("00 DD 03 00 01 00 0A 00 00 00 80 0D 04 00 01 00 66 FF")).first) else { return }
    #expect(P4Light.merge(colorMsg, into: &state))
    #expect(state.color == LightRGB(r: 0, g: 0x66, b: 0xFF))

    #expect(P4Light.setPower(false).packets == [bytes("00 DD 02 00 01 00 05 00 00 0D 01 00 00")])
    #expect(P4Light.setPower(true).packets == [bytes("00 DD 02 00 01 00 05 00 00 0D 01 00 80")])
    #expect(P4Light.setBrightness(16).packets == [bytes("00 DD 02 00 01 00 05 00 41 0D 01 00 90")])
    #expect(P4Light.setTempo(50).packets == [bytes("00 DD 02 00 01 00 05 00 42 0D 01 00 B2")])
    #expect(P4Light.setTheme(0x81).packets == [bytes("00 DD 02 00 01 00 05 00 40 0D 01 00 81")])
    #expect(P4Light.setColor(LightRGB(r: 0, g: 0x66, b: 0xFF)).packets == [bytes("00 DD 02 00 01 00 08 00 80 0D 04 00 01 00 66 FF")])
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
