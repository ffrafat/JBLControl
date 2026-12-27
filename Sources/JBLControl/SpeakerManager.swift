import AppKit
import CoreBluetooth
import JBLControlKit
import Observation
import os

let log = Logger(subsystem: "io.github.jblcontrol", category: "ble")

/// A JBL speaker seen advertising nearby.
struct DiscoveredSpeaker: Identifiable {
    let peripheral: CBPeripheral
    var name: String
    var productID: UInt16?
    var rssi: Int
    var advertisement: [String: String]
    var id: UUID { peripheral.identifier }
    var model: SpeakerModel? { Catalog.model(productID) }

    func isSameSpeaker(as other: DiscoveredSpeaker) -> Bool {
        SpeakerIdentity.matches(name: name, productID: productID, name: other.name, productID: other.productID)
    }
}

/// Owns the BLE link to one JBL speaker and mirrors its state for the UI.
@MainActor @Observable
final class SpeakerManager: NSObject {
    enum Status: Equatable {
        case bluetoothOff, unauthorized, searching, connecting, connected
    }

    private(set) var status: Status = .searching
    private(set) var discovered: [DiscoveredSpeaker] = []
    private(set) var name: String?
    private(set) var productID: UInt16?
    private(set) var colorCode: UInt8?
    private(set) var battery: Int?
    private(set) var isCharging = false
    private(set) var firmware: String?
    private(set) var light: AmbientLightState?
    private(set) var eq: EQSnapshot?
    /// Last known custom curve; survives replies that don't carry it.
    private(set) var customGains: [Float] = []
    private(set) var traffic: [TrafficEntry] = []

    var allowExperimentalWrites: Bool = UserDefaults.standard.bool(forKey: Pref.allowExperimentalWrites) {
        didSet { UserDefaults.standard.set(allowExperimentalWrites, forKey: Pref.allowExperimentalWrites) }
    }

    /// Equalizer lock: while on, presets and the custom EQ can't be changed by accident.
    var eqLocked: Bool = UserDefaults.standard.bool(forKey: Pref.eqLocked) {
        didSet { UserDefaults.standard.set(eqLocked, forKey: Pref.eqLocked) }
    }

    /// Custom curves the user saved for this model's band layout.
    private(set) var savedEQs: [SavedEQ] = []

    var model: SpeakerModel? { Catalog.model(productID) }
    var activePreset: EQPreset? { eq.flatMap { e in model?.pickerPresets.first { $0.category == e.activeCategory } } }
    var isCustomActive: Bool { eq != nil && eq?.activeCategory == model?.customCategory }
    var canWrite: Bool { model.map { !$0.writesNeedOptIn || allowExperimentalWrites } ?? false }
    /// EQ changes are allowed: the model can be written to and the equalizer isn't locked.
    var canEditEQ: Bool { canWrite && !eqLocked }
    /// The saved curve the speaker is playing right now, if Custom is active and matches one.
    var activeSavedEQ: SavedEQ? { isCustomActive ? SavedEQs.matching(customGains, in: savedEQs) : nil }
    var connectedID: UUID? { status == .connected ? peripheral?.identifier : nil }
    /// Advertised name of the speaker currently being connected to.
    var connectingName: String? { discovered.first { $0.id == peripheral?.identifier }?.name }
    /// The speaker being controlled or connected to.
    var activeID: UUID? { peripheral?.identifier }
    /// Nearby speakers the user can switch to (supported models, strongest signal first).
    var switchable: [DiscoveredSpeaker] {
        discovered.filter { $0.model.map { $0.support != .unsupported } ?? false }.sorted { $0.rssi > $1.rssi }
    }

    @ObservationIgnored private var central: CBCentralManager!
    @ObservationIgnored private var peripheral: CBPeripheral?
    @ObservationIgnored private var tx: CBCharacteristic?
    @ObservationIgnored private var decoder = MessageDecoder()
    @ObservationIgnored private var writeQueue: [Outgoing] = []
    @ObservationIgnored private var writing: Outgoing?
    // EQ writes: while one is in flight, newer ones replace each other, so a slider drag
    // sends at most one write per round trip.
    @ObservationIgnored private var eqInFlight = false
    @ObservationIgnored private var eqNext: [Data]?
    @ObservationIgnored private var eqTimeout: Task<Void, Never>?
    @ObservationIgnored private var pollTask: Task<Void, Never>?
    @ObservationIgnored private var connectWatchdog: Task<Void, Never>?
    @ObservationIgnored private var browsing = false
    @ObservationIgnored private var openPanels = 0
    @ObservationIgnored private var lowBatteryNotified = false
    @ObservationIgnored private var ignoredAliases: Set<UUID> = []
    @ObservationIgnored private var lastSeen: [UUID: Date] = [:]
    @ObservationIgnored private var pruneTask: Task<Void, Never>?
    private static let silenceLimit: TimeInterval = 12
    @ObservationIgnored private(set) var gattSummary: [String] = []
    /// Connection steps and failures, for the diagnostics report: without them a speaker stuck on
    /// "connecting" leaves an empty report.
    @ObservationIgnored private(set) var connectionLog: [(date: Date, event: String)] = []

    private struct Outgoing {
        let data: Data
        let isEQWrite: Bool
    }

    private enum Saved {
        static let name = "savedSpeakerName"
        static let productID = "savedSpeakerPID"
        static let identifier = "savedSpeakerID"
    }

    private let service = CBUUID(string: JBL.serviceUUID)
    private let notifyUUID = CBUUID(string: JBL.notifyUUID)
    private let writeUUID = CBUUID(string: JBL.writeUUID)

    override init() {
        super.init()
        central = CBCentralManager(delegate: self, queue: .main)
        pruneTask = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(4))
                self?.pruneSilentSpeakers()
            }
        }
    }

    private var codec: EQCodec? { model.map(EQCodec.init) }

    // MARK: Actions

    /// While a panel is open (the menu bar popover or the main window), keep scanning so speakers
    /// turned on later show up to switch to. Each open is matched by a `panelClosed()`.
    func panelOpened() {
        let first = openPanels == 0
        openPanels += 1
        browsing = true
        // Drop speakers that may have gone away; anything still on air re-appears within a second.
        if first { discovered.removeAll { $0.id != activeID } }
        if central.state == .poweredOn { scan() }
        refresh()
    }

    func panelClosed() {
        openPanels = max(0, openPanels - 1)
        browsing = openPanels > 0
        if !browsing, status == .connected { central.stopScan() }
    }

    private func infoRequests() -> [Data] {
        guard model?.family.usesProtocol4 == true else { return [Frame.requestInfo.encoded] }
        let extra = model?.hasLightShow == true ? P4Light.readRequest.packets : []
        return P4Info.readRequest.packets + extra
    }

    func refresh() {
        guard status == .connected else { return }
        enqueue(infoRequests() + (codec?.readRequests() ?? []))
    }

    func setLightPower(_ on: Bool) {
        guard status == .connected, canWrite, model?.hasLightShow == true else { return }
        var state = light ?? AmbientLightState()
        state.isOn = on
        light = state
        enqueue(P4Light.setPower(on).packets)
    }

    func setLightBrightness(_ percent: Int) {
        guard status == .connected, canWrite, model?.hasLightShow == true else { return }
        let clamped = min(max(percent, 0), 100)
        var state = light ?? AmbientLightState()
        state.brightness = clamped
        state.isOn = true
        light = state
        enqueue(P4Light.setBrightness(clamped).packets)
    }

    func setLightTempo(_ percent: Int) {
        guard status == .connected, canWrite, model?.hasLightShow == true else { return }
        let clamped = min(max(percent, 0), 100)
        var state = light ?? AmbientLightState()
        state.tempo = clamped
        light = state
        enqueue(P4Light.setTempo(clamped).packets)
    }

    func setLightColor(_ rgb: LightRGB) {
        guard status == .connected, canWrite, model?.hasLightShow == true else { return }
        var state = light ?? AmbientLightState()
        state.color = rgb
        light = state
        enqueue(P4Light.setColor(rgb).packets)
    }

    func setLightTheme(_ id: UInt8) {
        guard status == .connected, canWrite, model?.hasLightShow == true else { return }
        var state = light ?? AmbientLightState()
        state.theme = id
        state.isOn = true
        light = state
        enqueue(P4Light.setTheme(id).packets + P4Light.readRequest.packets)
    }

    func select(_ preset: EQPreset) {
        guard canEditEQ, let codec, var state = eq else { return }
        state.activeCategory = preset.category
        eq = state
        sendEQ(codec.select(preset, customGains: customGains))
    }

    func setCustomGain(_ gain: Float, band: Int) {
        guard canEditEQ, let codec, let model, model.customBands.indices.contains(band),
              customGains.indices.contains(band) else { return }
        let snapped = model.customBands[band].snap(gain)
        guard customGains[band] != snapped || !isCustomActive else { return }
        customGains[band] = snapped
        eq = EQSnapshot(activeCategory: model.customCategory, gains: customGains)
        sendEQ(codec.setCustom(customGains))
    }

    func resetCustom() {
        guard canEditEQ, let codec, let model else { return }
        customGains = Array(repeating: 0, count: model.customBands.count)
        eq = EQSnapshot(activeCategory: model.customCategory, gains: customGains)
        sendEQ(codec.setCustom(customGains))
    }

    // MARK: Saved curves

    /// Selects Custom with a saved curve.
    func apply(_ saved: SavedEQ) {
        guard canEditEQ, let codec, let model, let gains = SavedEQs.fitted(saved.gains, to: model.customBands) else { return }
        customGains = gains
        eq = EQSnapshot(activeCategory: model.customCategory, gains: customGains)
        sendEQ(codec.setCustom(customGains))
    }

    /// Saves the current custom curve as `name`, replacing a saved curve of the same name.
    func saveCurrentCurve(as name: String) {
        guard model != nil, !customGains.isEmpty else { return }
        storeSavedEQs(SavedEQs.saving(name, gains: customGains, to: savedEQs))
    }

    func deleteSaved(_ saved: SavedEQ) {
        storeSavedEQs(SavedEQs.removing(saved.id, from: savedEQs))
    }

    private var savedEQsKey: String? {
        guard let bands = model?.customBands, !bands.isEmpty else { return nil }
        return Pref.savedEQsPrefix + SavedEQs.layoutKey(bands)
    }

    private func loadSavedEQs() {
        savedEQs = savedEQsKey.map { SavedEQs.decode(UserDefaults.standard.data(forKey: $0)) } ?? []
    }

    private func storeSavedEQs(_ list: [SavedEQ]) {
        guard let key = savedEQsKey else { return }
        savedEQs = list
        UserDefaults.standard.set(SavedEQs.encode(list), forKey: key)
    }

    /// Connect to a specific speaker from the list and remember it.
    func choose(_ speaker: DiscoveredSpeaker) {
        remember(name: speaker.name, productID: speaker.productID, id: speaker.id)
        clearDeviceState()
        name = nil; colorCode = nil; battery = nil; firmware = nil; light = nil; eq = nil
        if let pid = speaker.productID { setProductID(pid) }
        connect(speaker.peripheral)
    }

    func forgetSpeaker() {
        for key in [Saved.name, Saved.productID, Saved.identifier] { UserDefaults.standard.removeObject(forKey: key) }
        if let peripheral { central.cancelPeripheralConnection(peripheral) }
        peripheral = nil
        clearDeviceState()
        name = nil; productID = nil; colorCode = nil; battery = nil; firmware = nil; light = nil; eq = nil
        status = .searching
        scan()
    }

    // MARK: Connection

    private func startDiscovery() {
        guard central.state == .poweredOn else { return }
        if autoConnect {
            let saved = UserDefaults.standard.string(forKey: Saved.identifier).flatMap(UUID.init)
            let connected = central.retrieveConnectedPeripherals(withServices: [service])
            if let known = saved.flatMap({ id in connected.first { $0.identifier == id } })
                ?? connected.first
                ?? saved.flatMap({ central.retrievePeripherals(withIdentifiers: [$0]).first }) {
                connect(known)
            }
        }
        status = peripheral == nil ? .searching : .connecting
        scan()
    }

    /// Scanning continues until a link is up: speakers rotate their BLE address, so a remembered
    /// identifier can go stale and only a fresh advertisement leads back to it.
    private func scan() {
        central.stopScan()
        // While searching or while the panel is open, keep hearing every advertisement so speakers
        // that go quiet (switched off) can drop off the list. Otherwise one report per speaker is enough.
        let continuous = status != .connected || browsing
        central.scanForPeripherals(withServices: nil, options: [CBCentralManagerScanOptionAllowDuplicatesKey: continuous])
    }

    /// Drops speakers that haven't advertised for a while (they were switched off or moved away).
    private func pruneSilentSpeakers() {
        let cutoff = Date.now.addingTimeInterval(-Self.silenceLimit)
        // Only the connected speaker is exempt; one we're merely trying to reach may be switched off.
        let silent = discovered.filter { $0.id != connectedID && (lastSeen[$0.id] ?? .distantPast) < cutoff }
        guard !silent.isEmpty else { return }
        let ids = Set(silent.map(\.id))
        discovered.removeAll { ids.contains($0.id) }
    }

    private func connect(_ p: CBPeripheral) {
        if peripheral?.identifier != p.identifier, let old = peripheral {
            central.cancelPeripheralConnection(old)
        }
        peripheral = p
        p.delegate = self
        status = .connecting
        if let current = discovered.first(where: { $0.id == p.identifier }) {
            discovered.removeAll { $0.id != p.identifier && $0.isSameSpeaker(as: current) }
        }
        log.info("connecting to \(p.identifier, privacy: .public)")
        note("connecting")
        central.connect(p)
        connectWatchdog?.cancel()
        connectWatchdog = Task { [weak self] in
            try? await Task.sleep(for: .seconds(10))
            guard !Task.isCancelled, let self, self.status != .connected, self.peripheral?.identifier == p.identifier else { return }
            log.notice("connect to \(p.identifier, privacy: .public) stalled; rescanning")
            self.note("connect stalled after 10 s; rescanning")
            self.central.cancelPeripheralConnection(p)
            self.peripheral = nil
            if let connected = self.central.retrieveConnectedPeripherals(withServices: [self.service]).first(where: { $0.identifier != p.identifier }) {
                self.connect(connected)
            } else {
                self.status = .searching
                self.scan()
            }
        }
    }

    private func remember(name: String?, productID: UInt16?, id: UUID) {
        let d = UserDefaults.standard
        d.set(id.uuidString, forKey: Saved.identifier)
        if let name { d.set(name, forKey: Saved.name) }
        if let productID { d.set(Int(productID), forKey: Saved.productID) }
    }

    /// The remembered speaker, matched by advertised name and model (identifiers rotate).
    private func isRemembered(_ s: DiscoveredSpeaker) -> Bool? {
        let d = UserDefaults.standard
        guard let savedName = d.string(forKey: Saved.name) else { return nil }
        let savedPID = (d.object(forKey: Saved.productID) as? Int).map(UInt16.init)
        return SpeakerIdentity.matches(name: s.name, productID: s.productID, name: savedName, productID: savedPID)
    }

    /// Forget what the last speaker reported, so none of it shows for whichever speaker connects next.
    private func clearDeviceInfo() {
        name = nil; colorCode = nil; battery = nil; isCharging = false; firmware = nil; light = nil; eq = nil
    }

    private func clearDeviceState() {
        tx = nil
        writeQueue.removeAll()
        writing = nil
        eqInFlight = false
        eqNext = nil
        eqTimeout?.cancel()
        pollTask?.cancel()
    }

    // MARK: Writes

    private func enqueue(_ packets: [Data], eqWrite: Bool = false) {
        writeQueue += packets.map { Outgoing(data: $0, isEQWrite: eqWrite) }
        pump()
    }

    private func pump() {
        guard writing == nil, let tx, let peripheral, !writeQueue.isEmpty else { return }
        let next = writeQueue.removeFirst()
        writing = next
        record(.sent, next.data)
        peripheral.writeValue(next.data, for: tx, type: .withResponse)
    }

    private func sendEQ(_ packets: [Data]) {
        guard !packets.isEmpty else { return }
        if eqInFlight {
            eqNext = packets
            return
        }
        eqInFlight = true
        enqueue(packets, eqWrite: true)
        eqTimeout?.cancel()
        eqTimeout = Task { [weak self] in
            try? await Task.sleep(for: .seconds(2))
            guard !Task.isCancelled else { return }
            self?.eqWriteFinished()
        }
    }

    private func eqWriteFinished() {
        eqTimeout?.cancel()
        guard eqInFlight else { return }
        eqInFlight = false
        if let next = eqNext {
            eqNext = nil
            sendEQ(next)
        } else if let codec, !codec.writeRepliesWithState {
            // These families acknowledge without state; read it back to confirm.
            enqueue(codec.readRequests())
        }
    }

    private func startPolling() {
        pollTask?.cancel()
        pollTask = Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(60))
                guard let self else { return }
                self.enqueue(self.infoRequests())
            }
        }
    }

    // MARK: Incoming

    private func handle(_ message: Incoming) {
        if case .p4(let p4) = message {
            for token in P4Info.parse(p4) { applyInfoToken(token) }
            if model?.hasLightShow == true {
                var state = light ?? AmbientLightState()
                if P4Light.merge(p4, into: &state) { light = state }
            }
        }
        if let codec, let snapshot = codec.parse(message) {
            let superseded = eqNext != nil
            if eqInFlight { eqWriteFinished() }
            // A reply to an older write would undo a newer optimistic change; wait for the last one.
            if !superseded {
                if let gains = snapshot.gains { customGains = gains }
                eq = EQSnapshot(activeCategory: snapshot.activeCategory, gains: customGains)
            }
            return
        }
        guard case .legacy(let frame) = message else { return }
        switch Command(rawValue: frame.command) {
        case .info:
            for token in InfoToken.parseAll(frame.payload) { applyInfoToken(token) }
        case .version:
            firmware = FirmwareVersion.format(frame.payload)
        case .notifyEQChange:
            enqueue(codec?.readRequests() ?? [])
        case .unsupported:
            log.notice("speaker rejected command \(frame.payload.first ?? 0, format: .hex)")
            if [Command.setAdvancedEQ.rawValue, 0x6E].contains(frame.payload.first) { eqWriteFinished() }
        default:
            break
        }
    }

    private func applyInfoToken(_ token: InfoToken) {
        switch token {
        case .name(let n): name = n
        case .productID(let pid): setProductID(pid)
        case .color(let c): colorCode = c
        case .battery(let level, let charging): batteryChanged(level, charging: charging)
        case .firmware(let f): firmware = f
        default: break
        }
    }

    /// Whether a sighting is the speaker we're already connected to, under another address.
    private func isActiveSpeaker(_ s: DiscoveredSpeaker) -> Bool {
        guard activeID != nil else { return false }
        let activeEntry = discovered.first { $0.id == activeID }
        let candidates = [name, activeEntry?.name, UserDefaults.standard.string(forKey: Saved.name)].compactMap { $0 }
        return candidates.contains { SpeakerIdentity.matches(name: s.name, productID: s.productID, name: $0, productID: productID) }
    }

    private var autoConnect: Bool { UserDefaults.standard.bool(forKey: Pref.autoConnect) }

    /// Notifies once when the level drops to the threshold; re-arms after it recovers a little.
    private func batteryChanged(_ level: Int, charging: Bool) {
        battery = level
        isCharging = charging
        if charging || level > Notifier.lowBatteryThreshold + 5 { lowBatteryNotified = false }
        guard !charging, level <= Notifier.lowBatteryThreshold, !lowBatteryNotified,
              UserDefaults.standard.bool(forKey: Pref.lowBatteryAlert) else { return }
        lowBatteryNotified = true
        Notifier.lowBattery(speaker: name ?? model?.name ?? "JBL speaker", level: level)
    }

    private func setProductID(_ pid: UInt16) {
        guard productID != pid else { return }
        let wasUnknown = productID == nil
        productID = pid
        loadSavedEQs()
        if let model, customGains.count != model.customBands.count {
            customGains = Array(repeating: 0, count: model.customBands.count)
        }
        if wasUnknown, status == .connected {
            var extra: [Data] = []
            if model?.hasLightShow == true, light == nil { extra += P4Light.readRequest.packets }
            if eq == nil, let codec { extra += codec.readRequests() }
            if !extra.isEmpty { enqueue(extra) }
        }
    }

    // MARK: Diagnostics

    struct TrafficEntry {
        enum Direction { case sent, received }
        let date: Date
        let direction: Direction
        let data: Data
    }

    private func note(_ event: String) {
        connectionLog.append((.now, event))
        if connectionLog.count > 40 { connectionLog.removeFirst(connectionLog.count - 40) }
    }

    private func record(_ direction: TrafficEntry.Direction, _ data: Data) {
        traffic.append(TrafficEntry(date: .now, direction: direction, data: data))
        if traffic.count > 200 { traffic.removeFirst(traffic.count - 200) }
    }

    /// Sends every read-only request we know of, so the report shows how this speaker answers.
    func runDiagnosticProbe() async {
        guard status == .connected else { return }
        enqueue([
            Frame.requestInfo.encoded, Frame.requestVersion.encoded, Frame(0x61).encoded,
            Frame(0x6C, [0x00]).encoded, Frame.requestEQ.encoded,
        ] + P4Info.readRequest.packets
          + (model?.hasLightShow == true ? P4Light.readRequest.packets : [])
          + P4Message.set([(P4EQ.query, [0xFF])]).packets)
        try? await Task.sleep(for: .seconds(3))
    }

    var currentAdvertisement: [String: String] {
        discovered.first { $0.id == peripheral?.identifier }?.advertisement ?? [:]
    }
}

// MARK: - CBCentralManagerDelegate

extension SpeakerManager: @preconcurrency CBCentralManagerDelegate {
    func centralManagerDidUpdateState(_ central: CBCentralManager) {
        switch central.state {
        case .poweredOn: startDiscovery()
        case .unauthorized: status = .unauthorized
        default:
            status = .bluetoothOff
            clearDeviceState()
            clearDeviceInfo()
        }
    }

    func centralManager(_ central: CBCentralManager, didDiscover p: CBPeripheral,
                        advertisementData ad: [String: Any], rssi: NSNumber) {
        let serviceData = ad[CBAdvertisementDataServiceDataKey] as? [CBUUID: Data] ?? [:]
        let manufacturer = ad[CBAdvertisementDataManufacturerDataKey] as? Data
        let advertisedName = (ad[CBAdvertisementDataLocalNameKey] as? String) ?? p.name ?? ""
        // Newer models (Go 5, Boombox 4, Essential 3 SE) carry the product ID in FDDF service data instead.
        let pid = manufacturer.flatMap(JBL.productID(fromManufacturerData:))
            ?? serviceData[CBUUID(string: "FDDF")].flatMap(JBL.productID(fromServiceData:))
        let isJBL = serviceData.keys.contains { JBL.advertisedServiceIDs.contains($0.uuidString) }
            || advertisedName.localizedCaseInsensitiveContains("JBL") || pid != nil
        guard isJBL || discovered.contains(where: { $0.id == p.identifier }) else { return }

        var summary = ["name": advertisedName, "rssi": "\(rssi)"]
        if let manufacturer { summary["manufacturerData"] = manufacturer.hex }
        for (key, value) in serviceData { summary["serviceData.\(key.uuidString)"] = value.hex }
        var speaker = DiscoveredSpeaker(peripheral: p, name: advertisedName, productID: pid,
                                        rssi: rssi.intValue, advertisement: summary)
        lastSeen[p.identifier] = .now
        if let old = discovered.first(where: { $0.id == p.identifier }) {
            speaker.productID = pid ?? old.productID
            if advertisedName.isEmpty { speaker.name = old.name }
        }
        // Our connected speaker also advertises under a fresh rotating address: not a second speaker.
        if status == .connected, p.identifier != activeID, isActiveSpeaker(speaker) {
            if discovered.contains(where: { $0.id == p.identifier }) || !ignoredAliases.contains(p.identifier) {
                log.info("\(speaker.name, privacy: .public) is also advertising as \(p.identifier, privacy: .public); same speaker")
                ignoredAliases.insert(p.identifier)
            }
            if discovered.contains(where: { $0.id == p.identifier }) {
                discovered.removeAll { $0.id == p.identifier }
            }
            return
        }
        if let i = discovered.firstIndex(where: { $0.id == p.identifier }) {
            // Advertisement and scan response arrive separately; merge rather than lose fields.
            let old = discovered[i]
            speaker.productID = pid ?? old.productID
            if advertisedName.isEmpty { speaker.name = old.name }
            speaker.advertisement = old.advertisement.merging(summary) { _, new in new }
            // Repeated advertisements mostly differ in signal strength; skip those to avoid redrawing.
            let changed = old.name != speaker.name || old.productID != speaker.productID
                || old.advertisement.filter { $0.key != "rssi" } != speaker.advertisement.filter { $0.key != "rssi" }
            if changed { discovered[i] = speaker }
        } else {
            log.info("found \(advertisedName, privacy: .public) pid \(pid ?? 0, format: .hex)")
            discovered.append(speaker)
        }
        // The same speaker seen earlier under an older address: keep only the newest sighting.
        if discovered.contains(where: { $0.id != p.identifier && $0.id != activeID && $0.isSameSpeaker(as: speaker) }) {
            discovered.removeAll { $0.id != p.identifier && $0.id != activeID && $0.isSameSpeaker(as: speaker) }
        }

        // Auto-connect: the remembered speaker, or the first supported one when none is remembered.
        if let pending = peripheral, pending.identifier != p.identifier {
            if pending.state == .connected { return }
            if let seen = lastSeen[pending.identifier], Date.now.timeIntervalSince(seen) < 5 {
                return  // still trying an address that's on air; don't flip-flop between aliases
            }
        }
        guard autoConnect, status != .connected, peripheral?.identifier != p.identifier,
              let model = speaker.model, model.support != .unsupported else { return }
        switch isRemembered(speaker) {
        case true?, nil:
            setProductID(model.productID)
            connect(p)
        case false?:
            break
        }
    }

    func centralManager(_ central: CBCentralManager, didConnect p: CBPeripheral) {
        log.info("connected to \(p.identifier, privacy: .public)")
        note("link up; discovering services")
        if !browsing { central.stopScan() }
        connectWatchdog?.cancel()
        let advertised = discovered.first { $0.id == p.identifier }
        if name == nil { name = advertised?.name ?? p.name }
        remember(name: advertised?.name ?? p.name, productID: advertised?.productID ?? productID, id: p.identifier)
        gattSummary = []
        p.discoverServices(nil)
    }

    func centralManager(_ central: CBCentralManager, didFailToConnect p: CBPeripheral, error: Error?) {
        log.error("connect failed: \(error?.localizedDescription ?? "?", privacy: .public)")
        note("connect failed: \(error?.localizedDescription ?? "no error given")")
        central.connect(p)
    }

    func centralManager(_ central: CBCentralManager, didDisconnectPeripheral p: CBPeripheral, error: Error?) {
        guard p.identifier == peripheral?.identifier else { return }
        log.notice("disconnected: \(error?.localizedDescription ?? "no error", privacy: .public)")
        note("disconnected: \(error?.localizedDescription ?? "no error given")")
        clearDeviceState()
        clearDeviceInfo()
        connect(p)
        scan()
    }
}

// MARK: - CBPeripheralDelegate

extension SpeakerManager: @preconcurrency CBPeripheralDelegate {
    func peripheral(_ p: CBPeripheral, didDiscoverServices error: Error?) {
        if let error { note("service discovery failed: \(error.localizedDescription)") }
        if !(p.services ?? []).contains(where: { $0.uuid == service }) { note("control service not found") }
        for s in p.services ?? [] { p.discoverCharacteristics(nil, for: s) }
    }

    func peripheral(_ p: CBPeripheral, didDiscoverCharacteristicsFor s: CBService, error: Error?) {
        gattSummary.append("service \(s.uuid.uuidString)")
        for c in s.characteristics ?? [] {
            gattSummary.append("  char \(c.uuid.uuidString) props=0x\(String(c.properties.rawValue, radix: 16))")
        }
        guard s.uuid == service else { return }
        if let error { note("characteristic discovery failed: \(error.localizedDescription)") }
        tx = s.characteristics?.first { $0.uuid == writeUUID }
        if let rx = s.characteristics?.first(where: { $0.uuid == notifyUUID }) {
            note("turning on notifications")
            p.setNotifyValue(true, for: rx)
        } else {
            note("notify characteristic not found")
        }
        if tx == nil { note("write characteristic not found") }
    }

    func peripheral(_ p: CBPeripheral, didUpdateNotificationStateFor c: CBCharacteristic, error: Error?) {
        if let error { note("couldn't turn on notifications: \(error.localizedDescription)") }
        guard c.isNotifying else { return }
        note("control channel ready")
        log.info("control channel ready")
        decoder = MessageDecoder()
        status = .connected
        let initial = model == nil
            ? [Frame.requestInfo.encoded, Frame.requestVersion.encoded] + P4Info.readRequest.packets
            : infoRequests() + (model?.family.usesProtocol4 == true ? [] : [Frame.requestVersion.encoded])
        enqueue(initial + (codec?.readRequests() ?? []))
        startPolling()
    }

    func peripheral(_ p: CBPeripheral, didWriteValueFor c: CBCharacteristic, error: Error?) {
        if let error {
            log.error("write failed: \(error.localizedDescription, privacy: .public)")
            note("write failed: \(error.localizedDescription)")
        }
        let finished = writing
        writing = nil
        if finished?.isEQWrite == true, codec?.writeRepliesWithState == false, writeQueue.allSatisfy({ !$0.isEQWrite }) {
            // Acknowledged at the ATT layer; give the speaker a moment before reading back.
            Task { [weak self] in
                try? await Task.sleep(for: .milliseconds(300))
                self?.eqWriteFinished()
            }
        }
        pump()
    }

    func peripheral(_ p: CBPeripheral, didUpdateValueFor c: CBCharacteristic, error: Error?) {
        guard let value = c.value else { return }
        record(.received, value)
        for message in decoder.feed(value) { handle(message) }
    }
}

extension Data {
    var hex: String { map { String(format: "%02X", $0) }.joined(separator: " ") }
}
