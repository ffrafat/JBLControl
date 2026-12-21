using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using JBLControlKit.Windows;
using Tmds.DBus.Protocol;

namespace JBLControl.Linux;

/// <summary>A JBL speaker seen advertising nearby, keyed by its (rotating) BLE address.</summary>
public sealed class DiscoveredSpeaker
{
    public required ulong Address { get; init; }
    public string Name { get; set; } = "";
    public ushort? ProductId { get; set; }
    public int Rssi { get; set; }
    public Dictionary<string, string> Advertisement { get; set; } = new();
    public SpeakerModel? Model => Catalog.Model(ProductId);

    public bool IsSameSpeaker(DiscoveredSpeaker other) =>
        SpeakerIdentity.Matches(Name, ProductId, other.Name, other.ProductId);
}

public enum SpeakerStatus { BluetoothOff, Searching, Connecting, Connected }

/// <summary>
/// Owns the BLE link to one JBL speaker and mirrors its state for the UI. Ported from the Windows app's
/// SpeakerManager.cs (itself a port of Sources/JBLControl/SpeakerManager.swift), with BlueZ in place of WinRT.
/// BlueZ's signals arrive on thread-pool threads; every one is moved to the UI thread first, and all state is
/// only touched there.
/// </summary>
public sealed class SpeakerManager : ObservableObject, IAsyncDisposable
{
    private static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(12);

    private readonly Preferences prefs = Preferences.Shared;
    private readonly List<DiscoveredSpeaker> discovered = new();
    private readonly Dictionary<ulong, DateTimeOffset> lastSeen = new();
    private readonly HashSet<ulong> ignoredAliases = new();
    private readonly Queue<Outgoing> writeQueue = new();
    private readonly List<TrafficEntry> traffic = new();
    private readonly DispatcherTimer pollTimer;
    private readonly DispatcherTimer pruneTimer;
    private readonly DispatcherTimer retryTimer;
    private DateTimeOffset lastReceived = DateTimeOffset.Now;
    private MessageDecoder decoder = new();
    private bool writing;
    private bool browsing;
    private int openPanels;
    private bool scanning;
    private bool lowBatteryNotified;
    private int connectAttempt;

    // BlueZ's view of the world: object path → interface → properties, kept current from its signals.
    private BlueZ? bluez;
    private readonly Dictionary<string, Dictionary<string, Dictionary<string, VariantValue>>> objects = new();
    private string? adapterPath;
    private bool powered;

    /// <summary>The speaker being controlled or connected to (CBPeripheral in the Mac app).</summary>
    private ulong? activeAddress;

    // The link: the device object, and the control characteristics once found.
    private string? devicePath;
    private string? txPath;
    private string? rxPath;
    private bool linkUp;

    // EQ writes: while one is in flight, newer ones replace each other, so a slider drag
    // sends at most one write per round trip.
    private bool eqInFlight;
    private List<byte[]>? eqNext;
    private CancellationTokenSource? eqTimeout;

    private readonly record struct Outgoing(byte[] Data, bool IsEqWrite);

    public enum Direction { Sent, Received }

    public readonly record struct TrafficEntry(DateTimeOffset Date, Direction Direction, byte[] Data);

    public SpeakerManager()
    {
        pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        pollTimer.Tick += (_, _) => Guard(() =>
        {
            // Every poll is answered; two unanswered ones mean the link died without BlueZ reporting it.
            if (Status == SpeakerStatus.Connected && DateTimeOffset.Now - lastReceived > TimeSpan.FromSeconds(130))
            {
                Debug.WriteLine("[ble] speaker stopped answering");
                Note("speaker stopped answering");
                connectAttempt++;
                Teardown();
                Reconnect();
                return;
            }
            Enqueue(InfoRequests());
            RequestEqIfUnknown();
        });
        pruneTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        pruneTimer.Tick += (_, _) => Guard(PruneSilentSpeakers);
        pruneTimer.Start();
        retryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        retryTimer.Tick += (_, _) => Guard(RetrySavedSpeaker);
        retryTimer.Start();
        prefs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Preferences.AllowExperimentalWrites)) OnPropertyChanged(nameof(CanWrite));
            if (e.PropertyName == nameof(Preferences.EqLocked)) OnPropertyChanged(nameof(EqLocked));
            if (e.PropertyName == nameof(Preferences.SavedEqs)) OnPropertyChanged(nameof(SavedCurves));
        };
    }

    private SpeakerStatus status = SpeakerStatus.Searching;
    public SpeakerStatus Status { get => status; private set => SetProperty(ref status, value); }

    private string? name;
    public string? Name { get => name; private set => SetProperty(ref name, value); }

    private ushort? productId;
    public ushort? ProductId { get => productId; private set => SetProperty(ref productId, value); }

    private byte? colorCode;
    public byte? ColorCode { get => colorCode; private set => SetProperty(ref colorCode, value); }

    private int? battery;
    public int? Battery { get => battery; private set => SetProperty(ref battery, value); }

    private bool charging;
    public bool Charging { get => charging; private set => SetProperty(ref charging, value); }

    private string? firmware;
    public string? Firmware { get => firmware; private set => SetProperty(ref firmware, value); }

    private BassBoostMode? bassBoost;
    public BassBoostMode? BassBoost { get => bassBoost; private set => SetProperty(ref bassBoost, value); }

    private bool? bassBoostLight;
    public bool? BassBoostLight { get => bassBoostLight; private set => SetProperty(ref bassBoostLight, value); }

    private EQSnapshot? eq;
    public EQSnapshot? Eq { get => eq; private set => SetProperty(ref eq, value); }

    /// <summary>Last known custom curve; survives replies that don't carry it.</summary>
    private float[] customGains = Array.Empty<float>();
    public IReadOnlyList<float> CustomGains => customGains;

    public IReadOnlyList<DiscoveredSpeaker> Discovered => discovered;
    public IReadOnlyList<TrafficEntry> Traffic => traffic;
    public List<string> GattSummary { get; } = new();

    /// <summary>Connection steps and failures, for the diagnostics report.</summary>
    private readonly List<(DateTimeOffset Date, string Event)> connectionLog = new();
    public IReadOnlyList<(DateTimeOffset Date, string Event)> ConnectionLog => connectionLog;

    /// <summary>Why Bluetooth can't be used at all: no BlueZ, or no adapter. Null when it can.</summary>
    private string? unavailableReason;
    public string? UnavailableReason { get => unavailableReason; private set => SetProperty(ref unavailableReason, value); }

    public bool AllowExperimentalWrites
    {
        get => prefs.AllowExperimentalWrites;
        set => prefs.AllowExperimentalWrites = value;
    }

    public SpeakerModel? Model => Catalog.Model(ProductId);
    public EQPreset? ActivePreset => Eq is { } e ? Model?.PickerPresets.FirstOrDefault(p => p.Category == e.ActiveCategory) : null;
    public bool IsCustomActive => Eq is not null && Eq.ActiveCategory == Model?.CustomCategory;
    public bool CanWrite => Model is { } m && (!m.WritesNeedOptIn || AllowExperimentalWrites);

    /// <summary>Equalizer lock: while on, presets and the custom EQ can't be changed by accident.</summary>
    public bool EqLocked
    {
        get => prefs.EqLocked;
        set => prefs.EqLocked = value;
    }

    /// <summary>EQ changes are allowed: the model can be written to and the equalizer isn't locked.</summary>
    public bool CanEditEq => CanWrite && !EqLocked;

    private string? SavedKey => Model is { CustomBands.Count: > 0 } m ? SavedEqs.LayoutKey(m.CustomBands) : null;

    /// <summary>Custom curves the user saved for this model's band layout.</summary>
    public IReadOnlyList<SavedEq> SavedCurves =>
        SavedKey is { } key && prefs.SavedEqs.TryGetValue(key, out var list) ? list : Array.Empty<SavedEq>();

    /// <summary>The saved curve the speaker is playing right now, if Custom is active and matches one.</summary>
    public SavedEq? ActiveSavedCurve => IsCustomActive ? SavedEqs.Matching(customGains, SavedCurves) : null;

    public ulong? ConnectedAddress => Status == SpeakerStatus.Connected ? activeAddress : null;
    public ulong? ActiveAddress => activeAddress;

    /// <summary>Advertised name of the speaker currently being connected to.</summary>
    public string? ConnectingName => discovered.FirstOrDefault(s => s.Address == activeAddress)?.Name;

    /// <summary>Nearby speakers the user can switch to (supported models, strongest signal first).</summary>
    public List<DiscoveredSpeaker> Switchable => discovered
        .Where(s => s.Model is { Support: not SupportLevel.Unsupported })
        .OrderByDescending(s => s.Rssi).ToList();

    private EQCodec? Codec => Model is { } m ? new EQCodec(m) : null;

    /// <summary>Runs on the UI thread, with anything it sets off logged rather than thrown.</summary>
    private static void Post(Action action) => Dispatcher.UIThread.Post(() => Guard(action));

    private static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
        }
    }

    /// <summary>Runs a BlueZ call in the background, logging (not throwing) a failure.</summary>
    private static async void Fire(Func<Task> call, string what)
    {
        try
        {
            await call();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ble] {what}: {BlueZ.Describe(ex)}");
        }
    }

    // MARK: Actions

    public async Task StartAsync()
    {
        try
        {
            bluez = await BlueZ.ConnectAsync();
        }
        catch (Exception ex)
        {
            Note($"couldn't reach BlueZ: {BlueZ.Describe(ex)}");
            UnavailableReason = "BlueZ isn't running";
            Status = SpeakerStatus.BluetoothOff;
            return;
        }
        bluez.PropertiesChanged += (path, iface, props) => Post(() => ObjectChanged(path, iface, props));
        bluez.InterfacesRemoved += (path, ifaces) => Post(() => ObjectRemoved(path, ifaces));
        try
        {
            var all = await bluez.GetManagedObjectsAsync();
            foreach (var (path, ifaces) in all) objects[path] = ifaces;
        }
        catch (Exception ex)
        {
            Note($"couldn't list Bluetooth objects: {BlueZ.Describe(ex)}");
        }
        PickAdapter();
        // Devices BlueZ saw recently enough to still report a signal strength count as sightings.
        foreach (var (path, ifaces) in objects.ToList())
        {
            if (ifaces.TryGetValue(BlueZ.DeviceInterface, out var props) && props.ContainsKey("RSSI")) ReadAdvertisement(path, props);
        }
    }

    /// <summary>Uses the first adapter BlueZ lists (hci0 on almost every machine).</summary>
    private void PickAdapter()
    {
        string? found = objects.Where(o => o.Value.ContainsKey(BlueZ.AdapterInterface)).Select(o => o.Key).OrderBy(p => p, StringComparer.Ordinal).FirstOrDefault();
        if (found is null)
        {
            if (adapterPath is not null) Note("Bluetooth adapter removed");
            adapterPath = null;
            UnavailableReason = "No Bluetooth adapter";
            SetPowered(false);
            return;
        }
        UnavailableReason = null;
        if (found != adapterPath)
        {
            adapterPath = found;
            scanning = false;
            Note($"using adapter {found}");
        }
        SetPowered(BlueZ.Bool(objects[found][BlueZ.AdapterInterface], "Powered") ?? false);
    }

    /// <summary>Turns the Bluetooth adapter on (the "Turn On" button where the Mac and Windows open settings).</summary>
    public void TurnBluetoothOn()
    {
        if (bluez is { } b && adapterPath is { } a) Fire(() => b.SetPoweredAsync(a, true), "couldn't turn Bluetooth on");
    }

    /// <summary>While a window is open, keep scanning so speakers turned on later show up to switch to.
    /// Each open is matched by a PanelClosed.</summary>
    public void PanelOpened()
    {
        bool first = openPanels++ == 0;
        browsing = true;
        // Drop speakers that may have gone away; anything still on air re-appears within a second.
        if (first && discovered.RemoveAll(s => s.Address != activeAddress) > 0) DiscoveredChanged();
        if (Status != SpeakerStatus.BluetoothOff) Scan();
        Refresh();
    }

    public void PanelClosed()
    {
        openPanels = Math.Max(0, openPanels - 1);
        browsing = openPanels > 0;
        if (!browsing && Status == SpeakerStatus.Connected) StopScan();
    }

    private List<byte[]> InfoRequests()
    {
        if (Model?.Family.UsesProtocol4() != true) return new List<byte[]> { Frame.RequestInfo.Encoded };
        var packets = P4Info.ReadRequest.Packets;
        if (Model.HasBassBoost)
        {
            packets.AddRange(P4BassBoost.ReadRequest.Packets);
            packets.AddRange(P4BassBoostLight.ReadRequest.Packets);
        }
        return packets;
    }

    public void Refresh()
    {
        if (Status != SpeakerStatus.Connected) return;
        var requests = InfoRequests();
        if (Codec is { } codec) requests.AddRange(codec.ReadRequests());
        Enqueue(requests);
    }

    public void SetBassBoost(BassBoostMode mode)
    {
        if (Status != SpeakerStatus.Connected || !CanWrite || Model?.HasBassBoost != true) return;
        BassBoost = mode;
        var packets = P4BassBoost.SetRequest(mode).Packets;
        packets.AddRange(P4BassBoost.ReadRequest.Packets);
        Enqueue(packets);
    }

    public void SetBassBoostLight(bool enabled)
    {
        if (Status != SpeakerStatus.Connected || !CanWrite || Model?.HasBassBoost != true) return;
        BassBoostLight = enabled;
        var packets = P4BassBoostLight.SetRequest(enabled).Packets;
        packets.AddRange(P4BassBoostLight.ReadRequest.Packets);
        Enqueue(packets);
    }

    public void Select(EQPreset preset)
    {
        if (!CanEditEq || Codec is not { } codec || Eq is not { } state) return;
        Eq = new EQSnapshot(preset.Category, state.Gains);
        SendEq(codec.Select(preset, customGains));
    }

    public void SetCustomGain(float gain, int band)
    {
        if (!CanEditEq || Codec is not { } codec || Model is not { } model) return;
        if (band < 0 || band >= model.CustomBands.Count || band >= customGains.Length) return;
        float snapped = model.CustomBands[band].Snap(gain);
        if (customGains[band] == snapped && IsCustomActive) return;
        customGains[band] = snapped;
        OnPropertyChanged(nameof(CustomGains));
        Eq = new EQSnapshot(model.CustomCategory, customGains.ToArray());
        SendEq(codec.SetCustom(customGains));
    }

    public void ResetCustom()
    {
        if (!CanEditEq || Codec is not { } codec || Model is not { } model) return;
        customGains = new float[model.CustomBands.Count];
        OnPropertyChanged(nameof(CustomGains));
        Eq = new EQSnapshot(model.CustomCategory, customGains.ToArray());
        SendEq(codec.SetCustom(customGains));
    }

    /// <summary>Selects Custom with a saved curve.</summary>
    public void Apply(SavedEq saved)
    {
        if (!CanEditEq || Codec is not { } codec || Model is not { } model) return;
        if (SavedEqs.Fitted(saved.Gains, model.CustomBands) is not { } gains) return;
        customGains = gains;
        OnPropertyChanged(nameof(CustomGains));
        Eq = new EQSnapshot(model.CustomCategory, customGains.ToArray());
        SendEq(codec.SetCustom(customGains));
    }

    /// <summary>Saves the current custom curve as <paramref name="curveName"/>, replacing one of the same name.</summary>
    public void SaveCurrentCurve(string curveName)
    {
        if (customGains.Length == 0) return;
        StoreSavedCurves(SavedEqs.Saving(curveName, customGains, SavedCurves));
    }

    public void DeleteSaved(SavedEq saved) => StoreSavedCurves(SavedEqs.Removing(saved.Id, SavedCurves));

    private void StoreSavedCurves(List<SavedEq> list)
    {
        if (SavedKey is not { } key) return;
        prefs.SavedEqs = new Dictionary<string, List<SavedEq>>(prefs.SavedEqs) { [key] = list }; // new, so it's saved and announced
    }

    /// <summary>Connect to a specific speaker from the list and remember it.</summary>
    public void Choose(DiscoveredSpeaker speaker)
    {
        Remember(speaker.Name, speaker.ProductId, speaker.Address);
        ClearDeviceInfo();
        if (speaker.ProductId is { } pid) SetProductId(pid);
        Connect(speaker.Address);
    }

    public void ForgetSpeaker()
    {
        prefs.SavedSpeakerName = null;
        prefs.SavedSpeakerProductId = null;
        prefs.SavedSpeakerAddress = null;
        connectAttempt++;
        Teardown(disconnect: true);
        activeAddress = null;
        ClearDeviceInfo();
        ProductId = null;
        Status = SpeakerStatus.Searching;
        Scan();
    }

    // MARK: Bluetooth adapter

    private void SetPowered(bool on)
    {
        bool was = powered;
        powered = on;
        if (on)
        {
            if (!was || Status == SpeakerStatus.BluetoothOff)
            {
                Note("Bluetooth is on");
                StartDiscovery();
            }
            return;
        }
        if (was) Note("Bluetooth is off");
        scanning = false;
        connectAttempt++;
        Teardown();
        ClearDeviceInfo();
        Status = SpeakerStatus.BluetoothOff;
    }

    private void StartDiscovery()
    {
        // The remembered address may have rotated since; scanning finds it again if so.
        if (prefs.AutoConnect && prefs.SavedSpeakerAddress is { } saved && PathFor(saved) is not null) Connect(saved);
        Status = activeAddress is null ? SpeakerStatus.Searching : SpeakerStatus.Connecting;
        Scan();
    }

    // MARK: BlueZ objects

    private void ObjectChanged(string path, string iface, Dictionary<string, VariantValue> changed)
    {
        if (!objects.TryGetValue(path, out var ifaces)) objects[path] = ifaces = new();
        if (!ifaces.TryGetValue(iface, out var props)) ifaces[iface] = props = new();
        foreach (var (key, value) in changed) props[key] = value;

        switch (iface)
        {
            case BlueZ.AdapterInterface:
                if (adapterPath is null || path == adapterPath) PickAdapter();
                if (path == adapterPath && BlueZ.Bool(changed, "Discovering") is false && scanning)
                {
                    // Another program (or BlueZ itself) stopped discovery; resume while it's still wanted.
                    scanning = false;
                    if (powered && (browsing || Status != SpeakerStatus.Connected)) Scan();
                }
                break;
            case BlueZ.DeviceInterface:
                if (path == devicePath) DeviceStateChanged(changed);
                // Only a fresh advertisement carries these; a connection change alone isn't a sighting.
                if (changed.ContainsKey("RSSI") || changed.ContainsKey("ManufacturerData") || changed.ContainsKey("ServiceData"))
                    ReadAdvertisement(path, props);
                break;
            case BlueZ.CharacteristicInterface:
                if (path == rxPath && changed.TryGetValue("Value", out var value) && BlueZ.Bytes(value) is { } bytes) Received(bytes);
                break;
        }
    }

    private void ObjectRemoved(string path, string[] ifaces)
    {
        if (objects.TryGetValue(path, out var known))
        {
            foreach (var i in ifaces) known.Remove(i);
            if (known.Count == 0) objects.Remove(path);
        }
        if (ifaces.Contains(BlueZ.AdapterInterface)) PickAdapter();
        if (ifaces.Contains(BlueZ.DeviceInterface) && path == devicePath && Status == SpeakerStatus.Connected)
        {
            Note("BlueZ removed the speaker");
            Reconnect();
        }
    }

    /// <summary>The device object for an address, if BlueZ knows it.</summary>
    private string? PathFor(ulong address)
    {
        foreach (var (path, ifaces) in objects)
        {
            if (ifaces.TryGetValue(BlueZ.DeviceInterface, out var props)
                && BlueZ.ParseAddress(BlueZ.String(props, "Address")) == address
                && (adapterPath is null || BlueZ.String(props, "Adapter") is not { } adapter || adapter == adapterPath))
                return path;
        }
        return null;
    }

    // MARK: Discovery

    /// <summary>Scanning continues until a link is up: speakers rotate their BLE address, so a remembered
    /// address can go stale and only a fresh advertisement leads back to it.</summary>
    private async void Scan()
    {
        if (scanning || bluez is not { } b || adapterPath is not { } adapter || !powered) return;
        scanning = true;
        try
        {
            await b.SetLowEnergyDiscoveryFilterAsync(adapter);
            await b.StartDiscoveryAsync(adapter);
        }
        catch (DBusException ex) when (ex.ErrorName == "org.bluez.Error.InProgress")
        {
            // Already scanning for us.
        }
        catch (Exception ex)
        {
            scanning = false;
            Note($"couldn't start scanning: {BlueZ.Describe(ex)}");
            // Retried by the next sighting, panel or retry tick.
        }
    }

    private void StopScan()
    {
        if (!scanning || bluez is not { } b || adapterPath is not { } adapter) return;
        scanning = false;
        Fire(() => b.StopDiscoveryAsync(adapter), "couldn't stop scanning");
    }

    /// <summary>Drops speakers that haven't advertised for a while (they were switched off or moved away).</summary>
    private void PruneSilentSpeakers()
    {
        var cutoff = DateTimeOffset.Now - SilenceLimit;
        // Only the connected speaker is exempt; one we're merely trying to reach may be switched off.
        int removed = discovered.RemoveAll(s => s.Address != ConnectedAddress
            && (!lastSeen.TryGetValue(s.Address, out var seen) || seen < cutoff));
        if (removed > 0) DiscoveredChanged();
    }

    /// <summary>A speaker that was switched off and on again can stop advertising once the desktop has reconnected
    /// its audio, so waiting for a sighting can wait forever: periodically try the remembered address directly.</summary>
    private void RetrySavedSpeaker()
    {
        if (powered && Status != SpeakerStatus.Connected && !scanning) Scan();
        if (Status != SpeakerStatus.Searching || activeAddress is not null || !powered) return;
        if (!prefs.AutoConnect || prefs.SavedSpeakerAddress is not { } saved || PathFor(saved) is null) return;
        Debug.WriteLine($"[ble] retrying the remembered speaker {saved:X12}");
        Connect(saved);
    }

    private void DiscoveredChanged()
    {
        OnPropertyChanged(nameof(Discovered));
        OnPropertyChanged(nameof(ConnectingName));
    }

    private void ReadAdvertisement(string path, Dictionary<string, VariantValue> props)
    {
        if (BlueZ.ParseAddress(BlueZ.String(props, "Address")) is not { } address) return;
        var summary = new Dictionary<string, string>();

        byte[]? manufacturer = null;
        ushort? pid = null;
        foreach (var (company, data) in BlueZ.ManufacturerData(props))
        {
            var bytes = new byte[2 + data.Length];
            bytes[0] = (byte)(company & 0xFF);
            bytes[1] = (byte)(company >> 8);
            data.CopyTo(bytes, 2);
            manufacturer ??= bytes;
            if (Jbl.ProductId(bytes) is { } found)
            {
                manufacturer = bytes;
                pid = found;
                break;
            }
        }
        if (manufacturer is not null) summary["manufacturerData"] = Hex(manufacturer);

        bool hasJblServiceData = false;
        foreach (var (uuid, data) in BlueZ.ServiceData(props))
        {
            string uuid16 = BlueZ.ShortUuid(uuid);
            summary[$"serviceData.{uuid16}"] = Hex(data);
            if (Jbl.AdvertisedServiceIds.Contains(uuid16)) hasJblServiceData = true;
            // Newer models (Go 5, Boombox 4, Essential 3 SE) carry the product ID here instead of in manufacturer data.
            if (pid is null && uuid16 == "FDDF") pid = Jbl.ProductIdFromServiceData(data);
        }
        foreach (var uuid in BlueZ.Strings(props, "UUIDs"))
        {
            if (Jbl.AdvertisedServiceIds.Contains(BlueZ.ShortUuid(uuid))) hasJblServiceData = true;
        }

        string advertisedName = BlueZ.String(props, "Name") ?? "";
        int rssi = BlueZ.Int(props, "RSSI") ?? -127;
        summary["name"] = advertisedName;
        summary["rssi"] = rssi.ToString();
        if (BlueZ.String(props, "AddressType") is { } type) summary["addressType"] = type;
        bool isJbl = pid is not null || hasJblServiceData || advertisedName.Contains("JBL", StringComparison.OrdinalIgnoreCase);
        HandleSighting(address, advertisedName, pid, rssi, summary, isJbl);
    }

    /// <summary>centralManager(_:didDiscover:advertisementData:rssi:) in the Mac app.</summary>
    private void HandleSighting(ulong address, string advertisedName, ushort? pid, int rssi, Dictionary<string, string> summary, bool isJbl)
    {
        var old = discovered.FirstOrDefault(s => s.Address == address);
        if (!isJbl && old is null) return;

        var speaker = new DiscoveredSpeaker { Address = address, Name = advertisedName, ProductId = pid, Rssi = rssi, Advertisement = summary };
        lastSeen[address] = DateTimeOffset.Now;
        if (old is not null)
        {
            speaker.ProductId = pid ?? old.ProductId;
            if (advertisedName.Length == 0) speaker.Name = old.Name;
        }

        // Our connected speaker also advertises under a fresh rotating address: not a second speaker.
        if (Status == SpeakerStatus.Connected && address != activeAddress && IsActiveSpeaker(speaker))
        {
            if (old is not null || !ignoredAliases.Contains(address))
            {
                Debug.WriteLine($"[ble] {speaker.Name} is also advertising as {address:X12}; same speaker");
                ignoredAliases.Add(address);
            }
            if (old is not null)
            {
                discovered.Remove(old);
                DiscoveredChanged();
            }
            return;
        }

        if (old is not null)
        {
            foreach (var kv in old.Advertisement) speaker.Advertisement.TryAdd(kv.Key, kv.Value);
            foreach (var kv in summary) speaker.Advertisement[kv.Key] = kv.Value;
            // Repeated advertisements mostly differ in signal strength; skip those to avoid redrawing.
            bool changed = old.Name != speaker.Name || old.ProductId != speaker.ProductId
                || !old.Advertisement.Where(kv => kv.Key != "rssi").OrderBy(kv => kv.Key)
                    .SequenceEqual(speaker.Advertisement.Where(kv => kv.Key != "rssi").OrderBy(kv => kv.Key));
            old.Rssi = rssi;
            if (changed)
            {
                discovered[discovered.IndexOf(old)] = speaker;
                DiscoveredChanged();
            }
        }
        else
        {
            Debug.WriteLine($"[ble] found {advertisedName} pid {pid ?? 0:X4}");
            discovered.Add(speaker);
            DiscoveredChanged();
        }
        // The same speaker seen earlier under an older address: keep only the newest sighting.
        if (discovered.RemoveAll(s => s.Address != address && s.Address != activeAddress && s.IsSameSpeaker(speaker)) > 0)
            DiscoveredChanged();

        // Auto-connect: the remembered speaker, or the first supported one when none is remembered.
        if (activeAddress is { } pending && pending != address
            && lastSeen.TryGetValue(pending, out var seen) && DateTimeOffset.Now - seen < TimeSpan.FromSeconds(5))
        {
            return; // still trying an address that's on air; don't flip-flop between aliases
        }
        if (!prefs.AutoConnect || Status == SpeakerStatus.Connected || activeAddress == address
            || speaker.Model is not { Support: not SupportLevel.Unsupported } model) return;
        if (IsRemembered(speaker) != false)
        {
            SetProductId(model.ProductId);
            Connect(address);
        }
    }

    /// <summary>Whether a sighting is the speaker we're already connected to, under another address.</summary>
    private bool IsActiveSpeaker(DiscoveredSpeaker s)
    {
        if (activeAddress is null) return false;
        var activeEntry = discovered.FirstOrDefault(d => d.Address == activeAddress);
        var candidates = new[] { Name, activeEntry?.Name, prefs.SavedSpeakerName }.OfType<string>();
        return candidates.Any(c => SpeakerIdentity.Matches(s.Name, s.ProductId, c, ProductId));
    }

    /// <summary>The remembered speaker, matched by advertised name and model (addresses rotate).</summary>
    private bool? IsRemembered(DiscoveredSpeaker s)
    {
        if (prefs.SavedSpeakerName is not { } savedName) return null;
        return SpeakerIdentity.Matches(s.Name, s.ProductId, savedName, prefs.SavedSpeakerProductId);
    }

    private void Remember(string? speakerName, ushort? pid, ulong address)
    {
        prefs.SavedSpeakerAddress = address;
        if (!string.IsNullOrEmpty(speakerName)) prefs.SavedSpeakerName = speakerName;
        if (pid is not null) prefs.SavedSpeakerProductId = pid;
    }

    // MARK: Connection

    private void Connect(ulong address)
    {
        if (activeAddress != address || devicePath is not null)
        {
            connectAttempt++;
            Teardown(disconnect: activeAddress != address);
        }
        activeAddress = address;
        Status = SpeakerStatus.Connecting;
        OnPropertyChanged(nameof(ConnectingName));
        if (discovered.FirstOrDefault(s => s.Address == address) is { } current
            && discovered.RemoveAll(s => s.Address != address && s.IsSameSpeaker(current)) > 0)
        {
            DiscoveredChanged();
        }
        Debug.WriteLine($"[ble] connecting to {address:X12}");
        Note("connecting");
        _ = ConnectAsync(address, ++connectAttempt);
    }

    private async Task ConnectAsync(ulong address, int attempt)
    {
        _ = WatchdogAsync(address, attempt);
        if (bluez is not { } b) return;
        try
        {
            if (PathFor(address) is not { } path)
            {
                Fail(attempt, "BlueZ doesn't know this speaker yet; waiting for an advertisement");
                return;
            }
            devicePath = path;
            Note($"connecting to {path}");
            await b.ConnectDeviceAsync(path);
            if (attempt != connectAttempt) return;
            Note("link up; waiting for services");

            // BlueZ discovers the services itself and says so with ServicesResolved.
            for (int i = 0; i < 40 && !ServicesResolved(path); i++)
            {
                await Task.Delay(200);
                if (attempt != connectAttempt) return;
            }
            if (!ServicesResolved(path))
            {
                Fail(attempt, "services weren't resolved");
                return;
            }

            string? service = objects.FirstOrDefault(o => o.Key.StartsWith(path + "/", StringComparison.Ordinal)
                && o.Value.TryGetValue(BlueZ.ServiceInterface, out var p)
                && string.Equals(BlueZ.String(p, "UUID"), Jbl.ServiceUuid, StringComparison.OrdinalIgnoreCase)).Key;
            if (service is null)
            {
                Fail(attempt, "control service not found");
                return;
            }
            string? Characteristic(string uuid) => objects.FirstOrDefault(o => o.Key.StartsWith(service + "/", StringComparison.Ordinal)
                && o.Value.TryGetValue(BlueZ.CharacteristicInterface, out var p)
                && string.Equals(BlueZ.String(p, "UUID"), uuid, StringComparison.OrdinalIgnoreCase)).Key;
            string? tx = Characteristic(Jbl.WriteUuid);
            string? rx = Characteristic(Jbl.NotifyUuid);
            if (tx is null || rx is null)
            {
                Fail(attempt, "write/notify characteristics not found");
                return;
            }
            txPath = tx;
            rxPath = rx;

            Note("turning on notifications");
            await b.StartNotifyAsync(rx);
            if (attempt != connectAttempt) return;

            Debug.WriteLine("[ble] control channel ready");
            Note("control channel ready");
            linkUp = true;
            if (!browsing) StopScan();
            var advertised = discovered.FirstOrDefault(s => s.Address == address);
            if (Name is null && advertised?.Name is { Length: > 0 } advName) Name = advName;
            Remember(advertised?.Name, advertised?.ProductId ?? ProductId, address);
            DescribeGatt(path);
            decoder = new MessageDecoder();
            lastReceived = DateTimeOffset.Now;
            Status = SpeakerStatus.Connected;
            var requests = InfoRequests();
            requests.Add(Frame.RequestVersion.Encoded);
            if (Codec is { } codec) requests.AddRange(codec.ReadRequests());
            Enqueue(requests);
            pollTimer.Start();
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (attempt == connectAttempt) RequestEqIfUnknown();
        }
        catch (Exception ex)
        {
            Fail(attempt, $"connect failed: {BlueZ.Describe(ex)}");
        }
    }

    private bool ServicesResolved(string path) =>
        objects.TryGetValue(path, out var i) && i.TryGetValue(BlueZ.DeviceInterface, out var p) && BlueZ.Bool(p, "ServicesResolved") == true;

    /// <summary>The presets stay disabled until the speaker reports its EQ; if that reply went missing, ask again.</summary>
    private void RequestEqIfUnknown()
    {
        if (Status == SpeakerStatus.Connected && Eq is null && Codec is { } codec) Enqueue(codec.ReadRequests());
    }

    /// <summary>A connect that hasn't finished in 15 s is abandoned and scanning resumes (BlueZ's own connect
    /// timeout is longer than the Mac's and Windows' 10 s, so this allows it a little more).</summary>
    private async Task WatchdogAsync(ulong address, int attempt)
    {
        await Task.Delay(TimeSpan.FromSeconds(15));
        if (attempt != connectAttempt || Status == SpeakerStatus.Connected || activeAddress != address) return;
        Fail(attempt, "connect stalled; rescanning");
    }

    private void Fail(int attempt, string reason)
    {
        if (attempt != connectAttempt) return;
        Debug.WriteLine($"[ble] {reason}");
        Note(reason);
        connectAttempt++;
        Teardown(disconnect: true);
        activeAddress = null;
        Status = SpeakerStatus.Searching;
        scanning = false; // BlueZ pauses discovery while connecting on some adapters; start it again
        Scan();
    }

    private void DeviceStateChanged(Dictionary<string, VariantValue> changed)
    {
        if (BlueZ.Bool(changed, "Connected") is false && linkUp && Status == SpeakerStatus.Connected)
        {
            Debug.WriteLine("[ble] disconnected");
            Note("disconnected");
            Reconnect();
        }
    }

    /// <summary>The link dropped (speaker switched off, out of range, adapter reset): forget its state and
    /// try again, scanning meanwhile so a speaker that comes back under a new address is found.</summary>
    private void Reconnect()
    {
        ClearDeviceInfo();
        if (activeAddress is { } address) Connect(address);
        Scan();
    }

    /// <param name="disconnect">Also drop BlueZ's link (switching speakers, forgetting one, quitting). Without it,
    /// a link that's already gone is just released.</param>
    private void Teardown(bool disconnect = false)
    {
        pollTimer.Stop();
        if (disconnect && devicePath is { } path && bluez is { } b) Fire(() => b.DisconnectDeviceAsync(path), "couldn't disconnect");
        writing = false; // a write to the old link may never return; the next link must not wait for it
        linkUp = false;
        devicePath = null;
        txPath = null;
        rxPath = null;
        writeQueue.Clear();
        eqInFlight = false;
        eqNext = null;
        eqTimeout?.Cancel();
    }

    /// <summary>Forget what the last speaker reported, so none of it shows for whichever speaker connects next.</summary>
    private void ClearDeviceInfo()
    {
        Name = null;
        ColorCode = null;
        Battery = null;
        Charging = false;
        Firmware = null;
        BassBoost = null;
        BassBoostLight = null;
        Eq = null;
    }

    private void SetProductId(ushort pid)
    {
        if (ProductId == pid) return;
        ProductId = pid;
        if (Model is { } model && customGains.Length != model.CustomBands.Count)
        {
            customGains = new float[model.CustomBands.Count];
            OnPropertyChanged(nameof(CustomGains));
        }
        OnPropertyChanged(nameof(SavedCurves));
    }

    /// <summary>Notifies once when the level drops to the threshold; re-arms after it recovers a little.</summary>
    private void BatteryChanged(int level, bool isCharging)
    {
        Battery = level;
        Charging = isCharging;
        if (isCharging || level > Notifier.LowBatteryThreshold + 5) lowBatteryNotified = false;
        if (isCharging || level > Notifier.LowBatteryThreshold || lowBatteryNotified || !prefs.LowBatteryAlert) return;
        lowBatteryNotified = true;
        Notifier.LowBattery(Name ?? Model?.Name ?? "JBL speaker", level);
    }

    // MARK: Writes

    private void Enqueue(List<byte[]> packets, bool eqWrite = false)
    {
        foreach (var p in packets) writeQueue.Enqueue(new Outgoing(p, eqWrite));
        Pump();
    }

    private async void Pump()
    {
        if (writing || txPath is not { } characteristic || bluez is not { } b || writeQueue.Count == 0) return;
        writing = true;
        int attempt = connectAttempt;
        try
        {
            while (writeQueue.Count > 0 && txPath == characteristic)
            {
                var next = writeQueue.Dequeue();
                Record(Direction.Sent, next.Data);
                try
                {
                    await b.WriteValueAsync(characteristic, next.Data);
                }
                catch (DBusException ex)
                {
                    Debug.WriteLine($"[ble] write failed: {BlueZ.Describe(ex)}");
                    Note($"write failed: {BlueZ.Describe(ex)}");
                    // The speaker is gone but BlueZ hasn't said so yet: treat it as a dropped link.
                    if (ex.ErrorName is "org.bluez.Error.NotConnected" or "org.freedesktop.DBus.Error.UnknownObject"
                        && attempt == connectAttempt && Status == SpeakerStatus.Connected)
                    {
                        Reconnect();
                        return;
                    }
                }
                if (attempt != connectAttempt) return;
                if (next.IsEqWrite && Codec is { WriteRepliesWithState: false } && !writeQueue.Any(o => o.IsEqWrite))
                {
                    // Acknowledged at the ATT layer; give the speaker a moment before reading back.
                    _ = Task.Delay(300).ContinueWith(_ => Post(EqWriteFinished), TaskScheduler.Default);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ble] write error: {ex.Message}");
        }
        // A link torn down meanwhile already reset this (Teardown); the flag now belongs to the newer link.
        if (attempt != connectAttempt) return;
        writing = false;
        if (txPath is not null && writeQueue.Count > 0) Pump();
    }

    private void SendEq(List<byte[]> packets)
    {
        if (packets.Count == 0) return;
        if (eqInFlight)
        {
            eqNext = packets;
            return;
        }
        eqInFlight = true;
        Enqueue(packets, eqWrite: true);
        eqTimeout?.Cancel();
        var cts = new CancellationTokenSource();
        eqTimeout = cts;
        _ = Task.Delay(TimeSpan.FromSeconds(2), cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) Post(EqWriteFinished);
        }, TaskScheduler.Default);
    }

    private void EqWriteFinished()
    {
        eqTimeout?.Cancel();
        if (!eqInFlight) return;
        eqInFlight = false;
        if (eqNext is { } next)
        {
            eqNext = null;
            SendEq(next);
        }
        else if (Codec is { WriteRepliesWithState: false } codec)
        {
            // These families acknowledge without state; read it back to confirm.
            Enqueue(codec.ReadRequests());
        }
    }

    // MARK: Incoming

    private void Received(byte[] bytes)
    {
        Record(Direction.Received, bytes);
        foreach (var message in decoder.Feed(bytes)) Handle(message);
    }

    private void Handle(Incoming message)
    {
        if (message is Incoming.P4 { Value: var p4 })
        {
            foreach (var token in P4Info.Parse(p4)) ApplyInfoToken(token);
            if (P4BassBoost.Parse(p4) is { } mode) BassBoost = mode;
            if (P4BassBoostLight.Parse(p4) is { } light) BassBoostLight = light;
        }
        if (Codec is { } codec && codec.Parse(message) is { } snapshot)
        {
            bool superseded = eqNext is not null;
            if (eqInFlight) EqWriteFinished();
            // A reply to an older write would undo a newer optimistic change; wait for the last one.
            if (!superseded)
            {
                if (snapshot.Gains is { } gains)
                {
                    customGains = gains.ToArray();
                    OnPropertyChanged(nameof(CustomGains));
                }
                Eq = new EQSnapshot(snapshot.ActiveCategory, customGains.ToArray());
            }
            return;
        }
        if (message is not Incoming.Legacy { Value: var frame }) return;
        switch ((Command)frame.CommandByte)
        {
            case Command.Info:
                foreach (var token in InfoToken.ParseAll(frame.Payload)) ApplyInfoToken(token);
                break;
            case Command.Version:
                Firmware = FirmwareVersion.Format(frame.Payload);
                break;
            case Command.NotifyEqChange:
                if (Codec is { } c2) Enqueue(c2.ReadRequests());
                break;
            case Command.Unsupported:
                byte rejected = frame.Payload.Length > 0 ? frame.Payload[0] : (byte)0;
                Debug.WriteLine($"[ble] speaker rejected command 0x{rejected:X2}");
                if (rejected == (byte)Command.SetAdvancedEq || rejected == 0x6E) EqWriteFinished();
                break;
        }
    }

    private void ApplyInfoToken(InfoToken token)
    {
        switch (token)
        {
            case InfoToken.Name n: Name = n.Value; break;
            case InfoToken.ProductId p: SetProductId(p.Value); break;
            case InfoToken.Color c: ColorCode = c.Value; break;
            case InfoToken.Battery bat: BatteryChanged(bat.Level, bat.Charging); break;
            case InfoToken.Firmware f: Firmware = f.Value; break;
        }
    }

    // MARK: Diagnostics

    private void Note(string text)
    {
        connectionLog.Add((DateTimeOffset.Now, text));
        if (connectionLog.Count > 40) connectionLog.RemoveRange(0, connectionLog.Count - 40);
    }

    private void Record(Direction direction, byte[] data)
    {
        if (direction == Direction.Received) lastReceived = DateTimeOffset.Now;
        traffic.Add(new TrafficEntry(DateTimeOffset.Now, direction, data));
        if (traffic.Count > 200) traffic.RemoveRange(0, traffic.Count - 200);
    }

    /// <summary>Every service and characteristic, from BlueZ's objects under the device.</summary>
    private void DescribeGatt(string device)
    {
        GattSummary.Clear();
        foreach (var (path, ifaces) in objects.Where(o => o.Key.StartsWith(device + "/", StringComparison.Ordinal)).OrderBy(o => o.Key, StringComparer.Ordinal))
        {
            if (ifaces.TryGetValue(BlueZ.ServiceInterface, out var s))
                GattSummary.Add($"service {BlueZ.String(s, "UUID")?.ToUpperInvariant()}");
            else if (ifaces.TryGetValue(BlueZ.CharacteristicInterface, out var c))
                GattSummary.Add($"  char {BlueZ.String(c, "UUID")?.ToUpperInvariant()} flags={string.Join(",", BlueZ.Strings(c, "Flags"))}");
        }
    }

    /// <summary>Sends every read-only request we know of, so the report shows how this speaker answers.</summary>
    public async Task RunDiagnosticProbeAsync()
    {
        if (Status != SpeakerStatus.Connected) return;
        if (GattSummary.Count == 0 && devicePath is { } path) DescribeGatt(path);
        var requests = new List<byte[]>
        {
            Frame.RequestInfo.Encoded, Frame.RequestVersion.Encoded, new Frame(0x61).Encoded,
            new Frame(0x6C, new byte[] { 0x00 }).Encoded, Frame.RequestEq.Encoded,
        };
        requests.AddRange(P4Info.ReadRequest.Packets);
        requests.AddRange(P4BassBoost.ReadRequest.Packets);
        requests.AddRange(P4BassBoostLight.ReadRequest.Packets);
        requests.AddRange(P4Message.Set(new[] { (P4EQ.Query, new byte[] { 0xFF }) }).Packets);
        Enqueue(requests);
        await Task.Delay(TimeSpan.FromSeconds(3));
    }

    /// <summary>A connected Flip 7 with nothing behind it, for checking the interface without a speaker
    /// (JBLCONTROL_DEMO=1; the Mac app's SnapshotMode). Writes go nowhere.</summary>
    public void LoadDemo()
    {
        discovered.Add(new DiscoveredSpeaker { Address = 0xC0FFEE000001, Name = "JBL Flip 7", ProductId = 0x2107, Rssi = -48 });
        discovered.Add(new DiscoveredSpeaker { Address = 0xC0FFEE000002, Name = "JBL Charge 5", ProductId = 0x2040, Rssi = -70 });
        foreach (var s in discovered) lastSeen[s.Address] = DateTimeOffset.MaxValue;
        activeAddress = 0xC0FFEE000001;
        SetProductId(0x2107);
        Name = "JBL Flip 7";
        ColorCode = 0x01;
        Firmware = "1.4.2";
        BatteryChanged(64, false);
        customGains = new float[] { 3, 1.5f, 0, -1, 0.5f, 2, 3.5f };
        OnPropertyChanged(nameof(CustomGains));
        Eq = new EQSnapshot(Model!.CustomCategory, customGains.ToArray());
        prefs.SavedEqs = new Dictionary<string, List<SavedEq>>(prefs.SavedEqs)
        {
            [SavedEqs.LayoutKey(Model.CustomBands)] = SavedEqs.Saving("Bass Boost", customGains, SavedEqs.Saving("Vocal", new float[] { -2, -1, 0, 2, 3, 1, 0 }, new List<SavedEq>())),
        };
        Status = SpeakerStatus.Connected;
        DiscoveredChanged();
    }

    public Dictionary<string, string> CurrentAdvertisement =>
        discovered.FirstOrDefault(s => s.Address == activeAddress)?.Advertisement ?? new();

    public static string Hex(byte[] data) => string.Join(" ", data.Select(b => b.ToString("X2")));

    public ValueTask DisposeAsync()
    {
        connectAttempt++;
        pruneTimer.Stop();
        retryTimer.Stop();
        StopScan();
        Teardown(disconnect: true);
        return ValueTask.CompletedTask;
    }
}
