using System.Diagnostics;
using Tmds.DBus.Protocol;

namespace JBLControl.Linux;

/// <summary>
/// A small BlueZ client over the system D-Bus: the Linux counterpart of CoreBluetooth on the Mac and
/// Windows.Devices.Bluetooth on Windows. BlueZ keeps one object per adapter, device, GATT service and
/// characteristic; this mirrors their properties from ObjectManager and PropertiesChanged signals and calls
/// their methods. Events fire on a thread-pool thread: the caller moves them to its own thread.
/// See https://github.com/bluez/bluez/tree/master/doc (org.bluez.Adapter, Device, GattCharacteristic).
/// </summary>
public sealed class BlueZ : IDisposable
{
    public const string AdapterInterface = "org.bluez.Adapter1";
    public const string DeviceInterface = "org.bluez.Device1";
    public const string ServiceInterface = "org.bluez.GattService1";
    public const string CharacteristicInterface = "org.bluez.GattCharacteristic1";
    private const string Bus = "org.bluez";

    private readonly Connection connection;
    private readonly List<IDisposable> subscriptions = new();

    /// <summary>An object gained interfaces, or its properties changed: path, interface, the changed properties.</summary>
    public event Action<string, string, Dictionary<string, VariantValue>>? PropertiesChanged;

    /// <summary>An object lost interfaces (a device BlueZ forgot, a service gone after a disconnect).</summary>
    public event Action<string, string[]>? InterfacesRemoved;

    private BlueZ(Connection connection) => this.connection = connection;

    /// <summary>Connects to the system bus and subscribes to BlueZ's signals.</summary>
    public static async Task<BlueZ> ConnectAsync()
    {
        var connection = new Connection(Address.System!);
        await connection.ConnectAsync();
        var bluez = new BlueZ(connection);
        await bluez.SubscribeAsync();
        return bluez;
    }

    private async Task SubscribeAsync()
    {
        subscriptions.Add(await connection.AddMatchAsync(
            new MatchRule { Type = MessageType.Signal, Sender = Bus, Interface = "org.freedesktop.DBus.ObjectManager", Member = "InterfacesAdded" },
            (Message m, object? _) =>
            {
                var r = m.GetBodyReader();
                string path = r.ReadObjectPathAsString();
                return (path, ReadInterfaces(ref r));
            },
            (Exception? e, (string Path, Dictionary<string, Dictionary<string, VariantValue>> Interfaces) added, object? _, object? _) =>
            {
                if (e is not null) return;
                foreach (var (iface, props) in added.Interfaces) PropertiesChanged?.Invoke(added.Path, iface, props);
            },
            null, null, emitOnCapturedContext: false, ObserverFlags.None));

        subscriptions.Add(await connection.AddMatchAsync(
            new MatchRule { Type = MessageType.Signal, Sender = Bus, Interface = "org.freedesktop.DBus.ObjectManager", Member = "InterfacesRemoved" },
            (Message m, object? _) =>
            {
                var r = m.GetBodyReader();
                return (r.ReadObjectPathAsString(), r.ReadArrayOfString());
            },
            (Exception? e, (string Path, string[] Interfaces) removed, object? _, object? _) =>
            {
                if (e is null) InterfacesRemoved?.Invoke(removed.Path, removed.Interfaces);
            },
            null, null, emitOnCapturedContext: false, ObserverFlags.None));

        subscriptions.Add(await connection.AddMatchAsync(
            new MatchRule { Type = MessageType.Signal, Sender = Bus, Interface = "org.freedesktop.DBus.Properties", Member = "PropertiesChanged", PathNamespace = "/org/bluez" },
            (Message m, object? _) =>
            {
                var r = m.GetBodyReader();
                string iface = r.ReadString();
                var changed = r.ReadDictionaryOfStringToVariantValue();
                return (m.PathAsString ?? "", iface, changed);
            },
            (Exception? e, (string Path, string Interface, Dictionary<string, VariantValue> Changed) c, object? _, object? _) =>
            {
                if (e is null) PropertiesChanged?.Invoke(c.Path, c.Interface, c.Changed);
            },
            null, null, emitOnCapturedContext: false, ObserverFlags.None));
    }

    private static Dictionary<string, Dictionary<string, VariantValue>> ReadInterfaces(ref Reader r)
    {
        var interfaces = new Dictionary<string, Dictionary<string, VariantValue>>();
        var end = r.ReadDictionaryStart();
        while (r.HasNext(end))
        {
            string name = r.ReadString();
            interfaces[name] = r.ReadDictionaryOfStringToVariantValue();
        }
        return interfaces;
    }

    /// <summary>Every BlueZ object and its interfaces' properties.</summary>
    public Task<Dictionary<string, Dictionary<string, Dictionary<string, VariantValue>>>> GetManagedObjectsAsync()
    {
        using var w = connection.GetMessageWriter();
        w.WriteMethodCallHeader(destination: Bus, path: "/", @interface: "org.freedesktop.DBus.ObjectManager", member: "GetManagedObjects");
        return connection.CallMethodAsync(w.CreateMessage(), (Message m, object? _) =>
        {
            var objects = new Dictionary<string, Dictionary<string, Dictionary<string, VariantValue>>>();
            var r = m.GetBodyReader();
            var end = r.ReadDictionaryStart();
            while (r.HasNext(end))
            {
                string path = r.ReadObjectPathAsString();
                objects[path] = ReadInterfaces(ref r);
            }
            return objects;
        }, null);
    }

    private Task CallAsync(string path, string iface, string member, string? signature = null, Action<MessageWriter>? body = null)
    {
        using var w = connection.GetMessageWriter();
        w.WriteMethodCallHeader(destination: Bus, path: path, @interface: iface, member: member, signature: signature);
        body?.Invoke(w);
        return connection.CallMethodAsync(w.CreateMessage());
    }

    // MARK: Adapter

    /// <summary>Only Bluetooth LE advertisements, and every one of them (not just the first per device), so RSSI
    /// and advertisement data stay current while scanning.</summary>
    public Task SetLowEnergyDiscoveryFilterAsync(string adapter) =>
        CallAsync(adapter, AdapterInterface, "SetDiscoveryFilter", "a{sv}", w => w.WriteDictionary(new Dictionary<string, VariantValue>
        {
            ["Transport"] = VariantValue.String("le"),
            ["DuplicateData"] = VariantValue.Bool(true),
        }));

    public Task StartDiscoveryAsync(string adapter) => CallAsync(adapter, AdapterInterface, "StartDiscovery");

    public Task StopDiscoveryAsync(string adapter) => CallAsync(adapter, AdapterInterface, "StopDiscovery");

    public Task SetPoweredAsync(string adapter, bool on) =>
        CallAsync(adapter, "org.freedesktop.DBus.Properties", "Set", "ssv", w =>
        {
            w.WriteString(AdapterInterface);
            w.WriteString("Powered");
            w.WriteVariantBool(on);
        });

    // MARK: Device

    public Task ConnectDeviceAsync(string device) => CallAsync(device, DeviceInterface, "Connect");

    public Task DisconnectDeviceAsync(string device) => CallAsync(device, DeviceInterface, "Disconnect");

    // MARK: GATT

    public Task StartNotifyAsync(string characteristic) => CallAsync(characteristic, CharacteristicInterface, "StartNotify");

    /// <summary>A write with response, like CoreBluetooth's .withResponse and WinRT's WriteWithResponse.</summary>
    public Task WriteValueAsync(string characteristic, byte[] value) =>
        CallAsync(characteristic, CharacteristicInterface, "WriteValue", "aya{sv}", w =>
        {
            w.WriteArray(value);
            w.WriteDictionary(new Dictionary<string, VariantValue> { ["type"] = VariantValue.String("request") });
        });

    public void Dispose()
    {
        foreach (var s in subscriptions) s.Dispose();
        connection.Dispose();
    }

    // MARK: Reading properties

    /// <summary>D-Bus variants can hold variants; BlueZ wraps advertisement data that way.</summary>
    public static VariantValue Unwrap(VariantValue v)
    {
        while (v.Type == VariantValueType.Variant) v = v.GetVariantValue();
        return v;
    }

    public static string? String(Dictionary<string, VariantValue> props, string key) =>
        props.TryGetValue(key, out var v) && Unwrap(v) is { Type: VariantValueType.String or VariantValueType.ObjectPath } s
            ? (s.Type == VariantValueType.String ? s.GetString() : s.GetObjectPathAsString())
            : null;

    public static bool? Bool(Dictionary<string, VariantValue> props, string key) =>
        props.TryGetValue(key, out var v) && Unwrap(v) is { Type: VariantValueType.Bool } b ? b.GetBool() : null;

    public static int? Int(Dictionary<string, VariantValue> props, string key)
    {
        if (!props.TryGetValue(key, out var v)) return null;
        v = Unwrap(v);
        return v.Type switch
        {
            VariantValueType.Int16 => v.GetInt16(),
            VariantValueType.Int32 => v.GetInt32(),
            VariantValueType.UInt16 => v.GetUInt16(),
            VariantValueType.Byte => v.GetByte(),
            _ => null,
        };
    }

    public static byte[]? Bytes(VariantValue v)
    {
        v = Unwrap(v);
        if (v.Type != VariantValueType.Array || v.ItemType != VariantValueType.Byte) return null;
        return v.GetArray<byte>();
    }

    public static string[] Strings(Dictionary<string, VariantValue> props, string key)
    {
        if (!props.TryGetValue(key, out var v)) return Array.Empty<string>();
        v = Unwrap(v);
        return v.Type == VariantValueType.Array && v.ItemType == VariantValueType.String ? v.GetArray<string>() : Array.Empty<string>();
    }

    /// <summary>ManufacturerData (a{qv}): company ID → data.</summary>
    public static Dictionary<ushort, byte[]> ManufacturerData(Dictionary<string, VariantValue> props)
    {
        var result = new Dictionary<ushort, byte[]>();
        if (!props.TryGetValue("ManufacturerData", out var v)) return result;
        v = Unwrap(v);
        if (v.Type != VariantValueType.Dictionary) return result;
        for (int i = 0; i < v.Count; i++)
        {
            var entry = v.GetDictionaryEntry(i);
            if (Unwrap(entry.Key) is not { Type: VariantValueType.UInt16 } key) continue;
            if (Bytes(entry.Value) is { } data) result[key.GetUInt16()] = data;
        }
        return result;
    }

    /// <summary>ServiceData (a{sv}): service UUID → data.</summary>
    public static Dictionary<string, byte[]> ServiceData(Dictionary<string, VariantValue> props)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (!props.TryGetValue("ServiceData", out var v)) return result;
        v = Unwrap(v);
        if (v.Type != VariantValueType.Dictionary) return result;
        for (int i = 0; i < v.Count; i++)
        {
            var entry = v.GetDictionaryEntry(i);
            if (Unwrap(entry.Key) is not { Type: VariantValueType.String } key) continue;
            if (Bytes(entry.Value) is { } data) result[key.GetString()] = data;
        }
        return result;
    }

    /// <summary>"0000fddf-0000-1000-8000-00805f9b34fb" → "FDDF"; other UUIDs come back in upper case.</summary>
    public static string ShortUuid(string uuid)
    {
        const string baseSuffix = "-0000-1000-8000-00805f9b34fb";
        return uuid.Length == 36 && uuid.StartsWith("0000", StringComparison.Ordinal)
            && uuid.EndsWith(baseSuffix, StringComparison.OrdinalIgnoreCase)
            ? uuid.Substring(4, 4).ToUpperInvariant()
            : uuid.ToUpperInvariant();
    }

    /// <summary>"AA:BB:CC:DD:EE:FF" → 0xAABBCCDDEEFF, the form the Windows app keeps addresses in.</summary>
    public static ulong? ParseAddress(string? text)
    {
        if (text is null) return null;
        string hex = text.Replace(":", "");
        return hex.Length == 12 && ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var value) ? value : null;
    }

    public static string FormatAddress(ulong address) =>
        string.Join(":", Enumerable.Range(0, 6).Select(i => ((byte)(address >> (40 - 8 * i))).ToString("X2")));

    /// <summary>A short, readable error for the connection log.</summary>
    public static string Describe(Exception ex) => ex is DBusException d ? $"{d.ErrorName}: {d.ErrorMessage}" : ex.Message;
}

/// <summary>
/// Desktop notifications (org.freedesktop.Notifications on the session bus): GNOME, KDE and most other desktops
/// show them. A notification's button opens its URL.
/// </summary>
public static class Notifier
{
    public const int LowBatteryThreshold = 20;
    private const string Bus = "org.freedesktop.Notifications";
    private const string ObjectPath = "/org/freedesktop/Notifications";
    private static Connection? connection;
    private static readonly Dictionary<uint, string> urls = new();
    private static readonly Dictionary<string, uint> replaces = new();

    public static async Task StartAsync()
    {
        try
        {
            var c = new Connection(Address.Session!);
            await c.ConnectAsync();
            await c.AddMatchAsync(
                new MatchRule { Type = MessageType.Signal, Interface = Bus, Member = "ActionInvoked", Path = ObjectPath },
                (Message m, object? _) =>
                {
                    var r = m.GetBodyReader();
                    return (r.ReadUInt32(), r.ReadString());
                },
                (Exception? e, (uint Id, string Action) a, object? _, object? _) =>
                {
                    if (e is not null) return;
                    string? url;
                    lock (urls) urls.TryGetValue(a.Id, out url);
                    if (url is not null) AppInfo.Open(url);
                },
                null, null, emitOnCapturedContext: false, ObserverFlags.None);
            connection = c;
        }
        catch (Exception ex)
        {
            CrashLog.Write(new InvalidOperationException("Notifications unavailable", ex));
        }
    }

    /// <summary>Whether the desktop shows tray icons (a StatusNotifierItem host: KDE, Cinnamon, Xfce, Ubuntu's GNOME,
    /// or GNOME with the AppIndicator extension). Stock GNOME has none.</summary>
    public static async Task<bool> HasTrayAsync()
    {
        if (connection is not { } c) return true; // can't tell; assume the usual
        try
        {
            return (await c.ListServicesAsync()).Contains("org.kde.StatusNotifierWatcher");
        }
        catch (Exception)
        {
            return true;
        }
    }

    public static void LowBattery(string speaker, int level) =>
        Show("lowBattery", $"{speaker} battery low", $"{level}% left. Time to plug it in.", icon: "battery-caution");

    public static void DiagnosticsCopied() =>
        Show("diagnostics", "Diagnostics copied", "Paste it into a GitHub issue to help add or fix support for your speaker.",
            AppInfo.IssuesUrl, "Report an Issue");

    public static void UpdateAvailable(string version, string url) =>
        Show("update", $"{AppInfo.Name} {version} is available",
            $"You have {AppInfo.Version}. Download the new version from GitHub.", url, "Download");

    private static MessageBuffer NotifyMessage(Connection c, uint replaces, string title, string body, string? url, string? button, string? icon)
    {
        using var w = c.GetMessageWriter();
        w.WriteMethodCallHeader(destination: Bus, path: ObjectPath, @interface: Bus, member: "Notify", signature: "susssasa{sv}i");
        w.WriteString(AppInfo.Name);
        w.WriteUInt32(replaces); // replaces the earlier one of the same kind instead of stacking up
        w.WriteString(icon ?? (File.Exists(AppInfo.IconPngPath) ? AppInfo.IconPngPath : ""));
        w.WriteString(title);
        w.WriteString(body);
        w.WriteArray(url is null ? Array.Empty<string>() : new[] { "default", button ?? "Open", "open", button ?? "Open" });
        w.WriteDictionary(new Dictionary<string, VariantValue> { ["desktop-entry"] = VariantValue.String(AppInfo.Id) });
        w.WriteInt32(-1);
        return w.CreateMessage();
    }

    private static async void Show(string tag, string title, string body, string? url = null, string? button = null, string? icon = null)
    {
        if (connection is not { } c) return;
        try
        {
            uint previous;
            lock (urls) replaces.TryGetValue(tag, out previous);
            var message = NotifyMessage(c, previous, title, body, url, button, icon);
            uint id = await c.CallMethodAsync(message, (Message m, object? _) => m.GetBodyReader().ReadUInt32(), null);
            lock (urls)
            {
                replaces[tag] = id;
                if (url is not null) urls[id] = url;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[notify] {ex.Message}");
        }
    }
}
