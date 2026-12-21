import Foundation
import Testing
@testable import JBLControlKit

func bytes(_ hex: String) -> Data {
    let h = Array(hex.filter(\.isHexDigit))
    return Data(stride(from: 0, to: h.count, by: 2).map { UInt8(String(h[$0..<$0 + 2]), radix: 16)! })
}

// Captured from a real Flip 7 (firmware 0.7.2.0) on 2026-10-10.
let flip7EQReply = """
AA 99 00 62 06 C2 07 00 00 BB 80 00 40 90 00 00 42 FA 00 00 3F 34 FD F4 01 40 60 00 00 43 7A 00 00 40 00 00 00 \
01 40 20 00 00 43 FA 00 00 40 00 00 00 01 3F C0 00 00 44 7A 00 00 40 00 00 00 01 40 20 00 00 44 FA 00 00 40 00 \
00 00 01 40 60 00 00 45 7A 00 00 40 00 00 00 02 40 90 00 00 45 FA 00 00 3F 34 FD F4
"""

let flip7 = Catalog.model(0x2107)!

@Test func requestFramesEncode() {
    #expect(Frame.requestInfo.encoded == bytes("AA 11 00"))
    #expect(Frame.requestVersion.encoded == bytes("AA 41 00"))
    #expect(Frame.requestEQ.encoded == bytes("AA 98 00 00"))
}

@Test func decoderSplitsAndJoinsNotifications() {
    var d = FrameDecoder()
    #expect(d.feed(bytes("AA 12 03 00 44")).isEmpty)
    let frames = d.feed(bytes("1E AA 42 04 00 07 02 00"))
    #expect(frames == [Frame(0x12, [0x00, 0x44, 0x1E]), Frame(0x42, [0x00, 0x07, 0x02, 0x00])])
}

@Test func infoTokensParse() {
    var d = FrameDecoder()
    let frames = d.feed(bytes("""
    AA 12 11 00 C1 0E 46 46 52 20 4A 42 4C 20 46 6C 69 70 20 37 \
    AA 12 04 00 42 21 07 AA 12 03 00 43 01 AA 12 03 00 44 1E \
    AA 12 03 00 47 00 AA 12 06 00 4D 00 07 02 00
    """))
    let tokens = frames.compactMap { InfoToken.parse($0.payload) }
    #expect(tokens == [
        .name("FFR JBL Flip 7"), .productID(0x2107), .color(0x01), .battery(level: 30, charging: false),
        .audioSourceConnected(false), .firmware("0.7.2.0"),
    ])
}

// Captured from a Charge 4 (firmware 3.4.0.0): every token packed into one 0x12 frame (MAC replaced).
@Test func packedInfoTokensParse() throws {
    var d = FrameDecoder()
    let frame = try #require(d.feed(bytes("""
    AA 12 21 00 C1 0C 4A 42 4C 20 43 68 61 72 67 65 20 34 42 1F 29 43 11 44 64 46 00 47 01 48 00 11 22 33 44 55
    """)).first)
    #expect(InfoToken.parseAll(frame.payload) == [
        .name("JBL Charge 4"), .productID(0x1F29), .color(0x11), .battery(level: 100, charging: false),
        .audioChannel(0x00), .audioSourceConnected(true), .other(token: 0x48, value: [0x00, 0x11, 0x22, 0x33, 0x44, 0x55]),
    ])
    #expect(Catalog.model(0x1F29)?.name == "JBL Charge 4")
}

@Test func advancedEQReplyParses() throws {
    var d = FrameDecoder()
    let frame = try #require(d.feed(bytes(flip7EQReply)).first)
    let state = try #require(EQState(payload: frame.payload))
    #expect(state.activeCategory == 0x06)
    #expect(state.curveCategory == 0xC2)
    #expect(state.sampleRate == 48000)
    #expect(state.bands.map(\.gain) == [4.5, 3.5, 2.5, 1.5, 2.5, 3.5, 4.5])
    #expect(state.bands.map(\.frequency) == [125, 250, 500, 1000, 2000, 4000, 8000])
}

@Test func manufacturerDataYieldsProductID() {
    #expect(JBL.productID(fromManufacturerData: bytes("57 00 07 21 01 28 ED 4D 20 31 29 00")) == 0x2107)
    #expect(JBL.productID(fromManufacturerData: bytes("4C 00 07 21")) == nil)
}

// Go 4 (issues 4 and 22): token 4D is ASCII "0741", while AA 42 gives the same version in binary.
@Test func asciiFirmwareFormatsLikeBinary() {
    #expect(FirmwareVersion.format([0x30, 0x37, 0x34, 0x31]) == "0.7.4.1")
    #expect(FirmwareVersion.format([0x00, 0x07, 0x04, 0x01]) == "0.7.4.1")
    #expect(FirmwareVersion.format([0x00, 0x07, 0x02, 0x00]) == "0.7.2.0")
    #expect(FirmwareVersion.format([]) == "")
}

// FDDF service data from user reports (issues 6, 13, 20, 23): these models send no manufacturer data.
@Test func fddfServiceDataYieldsProductID() {
    #expect(JBL.productID(fromServiceData: bytes("68 21 C0 D7 05 CA 58 73 6A 19 80 90 C0 40 00 00")) == 0x2168) // Go 5
    #expect(JBL.productID(fromServiceData: bytes("4E 21 C0 D7 00 70 53 B5 01 2A 80 90 C0 40 00 00")) == 0x214E) // Boombox 4
    #expect(JBL.productID(fromServiceData: bytes("8A 21 C0 D7 26 A0 11 40 CB 5F 80 90 C0 40 00 00")) == 0x218A) // Charge Essential 3 SE
    #expect(JBL.productID(fromServiceData: bytes("85 21 C0 D7 26 66 E3 42 29 B7 80 90 C0 40 00 00")) == 0x2185) // Flip Essential 3 SE
    #expect(Catalog.model(0x2168)?.name == "JBL Go 5")
    #expect(Catalog.model(0x214E)?.name == "JBL Boombox 4")
    // Unknown IDs (PartyBox Club 120, issue 26), short and empty data are ignored.
    #expect(JBL.productID(fromServiceData: bytes("E2 20 01 D0 34 8F 22 18")) == nil)
    #expect(JBL.productID(fromServiceData: bytes("68")) == nil)
    #expect(JBL.productID(fromServiceData: Data()) == nil)
}

@Test func responseOfFlatCurveIsZeroAndBoostShows() throws {
    #expect(abs(EQResponse.gain(at: 1000, bands: EQLayouts.parametricShape)) < 0.001)
    let energetic = try #require(flip7.presets.first { $0.category == 0x08 })
    #expect(EQResponse.gain(at: 200, bands: energetic.bands) > 6)
}

// Captured from the same Flip 7 while plugged in.
@Test func batteryHighBitMeansCharging() {
    #expect(InfoToken.parse([0x00, 0x44, 0x8A]) == .battery(level: 10, charging: true))
    #expect(InfoToken.parse([0x00, 0x44, 0x64]) == .battery(level: 100, charging: false))
}
