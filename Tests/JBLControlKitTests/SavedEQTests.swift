import Foundation
import Testing
@testable import JBLControlKit

@Test func savedCurvesAreSharedBySameBandLayout() throws {
    let flip7 = try #require(Catalog.model(0x2107))
    let charge5 = try #require(Catalog.model(0x2040))
    #expect(SavedEQs.layoutKey(flip7.customBands) == "125,250,500,1000,2000,4000,8000")
    #expect(SavedEQs.layoutKey(charge5.customBands) == "100,1000,8000")
}

@Test func savingAddsReplacesByNameAndRefusesBlankNames() {
    var list = SavedEQs.saving("  Bass Boost ", gains: [3, 2, 0], to: [])
    #expect(list.map(\.name) == ["Bass Boost"])
    list = SavedEQs.saving("Vocal", gains: [-2, 0, 3], to: list)
    let firstID = list[0].id
    list = SavedEQs.saving("bass boost", gains: [6, 4, 0], to: list)
    #expect(list.count == 2)
    #expect(list[0].id == firstID)
    #expect(list[0].name == "bass boost")
    #expect(list[0].gains == [6, 4, 0])
    #expect(SavedEQs.saving("   ", gains: [1, 1, 1], to: list) == list)
    #expect(SavedEQs.cleanName(String(repeating: "x", count: 50))?.count == SavedEQs.maxNameLength)
}

@Test func removingMatchingAndRoundTrip() {
    let list = SavedEQs.saving("B", gains: [1, 2, 3], to: SavedEQs.saving("A", gains: [0, 0, 0], to: []))
    #expect(SavedEQs.matching([1, 2.001, 3], in: list)?.name == "B")
    #expect(SavedEQs.matching([1, 2, 4], in: list) == nil)
    #expect(SavedEQs.removing(list[0].id, from: list).map(\.name) == ["B"])
    #expect(SavedEQs.decode(SavedEQs.encode(list)) == list)
    #expect(SavedEQs.decode(Data("not json".utf8)).isEmpty)
    #expect(SavedEQs.decode(nil).isEmpty)
}

@Test func fittedSnapsToBandLimitsAndChecksCount() throws {
    let flip7 = try #require(Catalog.model(0x2107))
    // Band 1: −9…+6, 0.75 dB steps below zero; the others ±6 in 0.5 dB steps.
    #expect(SavedEQs.fitted([-20, 7, 0.3, -0.2, 6, -6, 1.26], to: flip7.customBands) == [-9, 6, 0.5, 0, 6, -6, 1.5])
    #expect(SavedEQs.fitted([1, 2, 3], to: flip7.customBands) == nil)
}

@Test func batteryTiersFollowTheRequestedColors() {
    #expect(BatteryTier(level: 100) == .high)
    #expect(BatteryTier(level: 50) == .high)
    #expect(BatteryTier(level: 49) == .medium)
    #expect(BatteryTier(level: 30) == .medium)
    #expect(BatteryTier(level: 29) == .low)
    #expect(BatteryTier(level: 21) == .low)
    #expect(BatteryTier(level: 20) == .critical)
    #expect(BatteryTier(level: 0) == .critical)
}
