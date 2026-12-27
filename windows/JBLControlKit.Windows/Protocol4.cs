namespace JBLControlKit.Windows;

/// <summary>
/// "Protocol 4", the frame format of newer JBL speakers (Go 5, Grip, Xtreme 5, Boombox 4).
/// From the JBL Portable app via openjbl; not yet confirmed on hardware.
/// Ported from Sources/JBLControlKit/Protocol4.swift.
///
/// Header, little-endian: `identifier:u16 (DD00, DD01 forwarded) | command:u16 | count:u8 | index:u8 | length:u16`.
/// Payload of GET/SET: a list of `feature:u16le | length:u16le | value`.
/// </summary>
public sealed class P4Message : IEquatable<P4Message>
{
    public const ushort CommandGet = 0x0001;
    public const ushort CommandSet = 0x0002;
    public const ushort CommandNotification = 0x0003;
    private const int MaxPacketPayload = 490;

    public ushort Command { get; }
    public byte[] Payload { get; }

    public P4Message(ushort command, byte[] payload)
    {
        Command = command;
        Payload = payload;
    }

    /// <summary>One or more packets, split at 490 payload bytes.</summary>
    public List<byte[]> Packets
    {
        get
        {
            var chunks = new List<byte[]>();
            int total = Math.Max(Payload.Length, 1);
            for (int start = 0; start < total; start += MaxPacketPayload)
            {
                int end = Math.Min(start + MaxPacketPayload, Payload.Length);
                chunks.Add(Payload[start..end]);
            }
            var packets = new List<byte[]>();
            for (int index = 0; index < chunks.Count; index++)
            {
                var chunk = chunks[index];
                var p = new List<byte> { 0x00, 0xDD };
                p.AddRange(Le16(Command));
                p.Add((byte)chunks.Count);
                p.Add((byte)index);
                p.AddRange(Le16((ushort)chunk.Length));
                p.AddRange(chunk);
                packets.Add(p.ToArray());
            }
            return packets;
        }
    }

    public static P4Message Set(IEnumerable<(ushort Feature, byte[] Value)> features)
    {
        var payload = new List<byte>();
        foreach (var (feature, value) in features)
        {
            payload.AddRange(Le16(feature));
            payload.AddRange(Le16((ushort)value.Length));
            payload.AddRange(value);
        }
        return new P4Message(CommandSet, payload.ToArray());
    }

    public static P4Message Get(IEnumerable<ushort> features)
    {
        var payload = new List<byte>();
        foreach (var f in features) payload.AddRange(Le16(f));
        return new P4Message(CommandGet, payload.ToArray());
    }

    /// <summary>
    /// <c>feature → value</c> pairs of a GET reply or notification.
    /// Real Protocol 4 replies and notifications (<c>0x0001</c>, <c>0x0003</c>) carry a 2-byte <c>00 00</c> status prefix before the TLV list.
    /// </summary>
    public Dictionary<ushort, byte[]> Features
    {
        get
        {
            bool hasStatusPrefix = Command == CommandNotification || (Payload.Length >= 2 && Payload[0] == 0x00 && Payload[1] == 0x00);
            if (hasStatusPrefix && TryParseFeatures(2) is { } prefixed) return prefixed;
            if (TryParseFeatures(0) is { } direct) return direct;
            if (Payload.Length >= 2 && Payload[0] == 0x00 && Payload[1] == 0x00 && TryParseFeatures(2) is { } fallback) return fallback;
            return new Dictionary<ushort, byte[]>();
        }
    }

    private Dictionary<ushort, byte[]>? TryParseFeatures(int start)
    {
        if (start > Payload.Length) return null;
        var outDict = new Dictionary<ushort, byte[]>();
        int o = start;
        while (o + 4 <= Payload.Length)
        {
            ushort feature = (ushort)(Payload[o] | (Payload[o + 1] << 8));
            int length = Payload[o + 2] | (Payload[o + 3] << 8);
            if (o + 4 + length > Payload.Length) return null;
            outDict[feature] = Payload[(o + 4)..(o + 4 + length)];
            o += 4 + length;
        }
        return o == Payload.Length ? outDict : null;
    }

    private static byte[] Le16(ushort v) => new[] { (byte)(v & 0xFF), (byte)(v >> 8) };

    public bool Equals(P4Message? other) => other is not null && Command == other.Command && Payload.AsSpan().SequenceEqual(other.Payload);
    public override bool Equals(object? obj) => obj is P4Message m && Equals(m);

    public override int GetHashCode()
    {
        var h = new HashCode();
        h.Add(Command);
        foreach (var b in Payload) h.Add(b);
        return h.ToHashCode();
    }
}

/// <summary>Protocol 4 device-info features (<c>0x0001</c> GET / <c>0x0003</c> notification), confirmed on JBL Grip (<c>0x2132</c>).</summary>
public static class P4Info
{
    public const ushort ProductId = 0x0004;
    public const ushort Color = 0x0005;
    public const ushort Name = 0x0006;
    public const ushort Firmware = 0x000C;
    public const ushort Battery = 0x000D;

    public static P4Message ReadRequest => P4Message.Get(new[] { ProductId, Color, Name, Firmware, Battery });

    public static List<InfoToken> Parse(P4Message message)
    {
        var f = message.Features;
        var tokens = new List<InfoToken>();
        if (f.TryGetValue(Name, out var nameBytes) && nameBytes.Length > 0)
            tokens.Add(new InfoToken.Name(System.Text.Encoding.UTF8.GetString(nameBytes)));
        if (f.TryGetValue(ProductId, out var pidBytes) && pidBytes.Length >= 2)
            tokens.Add(new InfoToken.ProductId((ushort)(pidBytes[0] | (pidBytes[1] << 8))));
        if (f.TryGetValue(Color, out var colorBytes) && colorBytes.Length > 0)
            tokens.Add(new InfoToken.Color(colorBytes[0]));
        if (f.TryGetValue(Battery, out var batteryBytes) && batteryBytes.Length > 0)
            tokens.Add(new InfoToken.Battery(batteryBytes[0] & 0x7F, (batteryBytes[0] & 0x80) != 0));
        if (f.TryGetValue(Firmware, out var fwBytes) && fwBytes.Length > 0)
            tokens.Add(new InfoToken.Firmware(FirmwareVersion.Format(fwBytes)));
        return tokens;
    }
}

/// <summary>RGB color for Protocol 4 ambient light control (<c>0x0D80</c>).</summary>
public readonly record struct LightRgb(byte R, byte G, byte B);

/// <summary>Current ambient light state on Protocol 4 speakers with <c>LIGHT_SHOW</c> (confirmed on JBL Grip <c>0x2132</c>).</summary>
public sealed record AmbientLightState
{
    public bool? IsOn { get; init; }
    /// <summary>Active theme byte (<c>0x81..0x8C</c>), preserved across power-off (<c>0xFF</c>).</summary>
    public byte? Theme { get; init; }
    /// <summary>0..100</summary>
    public int? Brightness { get; init; }
    /// <summary>0..100</summary>
    public int? Tempo { get; init; }
    public LightRgb? Color { get; init; }
}

/// <summary>Protocol 4 ambient light features (<c>0x0D00</c>/<c>0x0D40</c>/<c>0x0D41</c>/<c>0x0D42</c>/<c>0x0D80</c>), confirmed on JBL Grip (<c>0x2132</c>).</summary>
public static class P4Light
{
    public const ushort Power = 0x0D00;
    public const ushort Theme = 0x0D40;
    public const ushort Brightness = 0x0D41;
    public const ushort Tempo = 0x0D42;
    public const ushort Color = 0x0D80;
    public const byte MinTheme = 0x81;
    public const byte MaxTheme = 0x8C;

    public static P4Message ReadRequest => P4Message.Get(new[] { Power, Theme, Brightness, Tempo, Color });

    public static P4Message SetPower(bool on) => P4Message.Set(new[] { (Power, new[] { on ? (byte)0x80 : (byte)0x00 }) });

    public static P4Message SetTheme(byte id) =>
        P4Message.Set(new[] { (Theme, new[] { Math.Clamp(id, MinTheme, MaxTheme) }) });

    public static P4Message SetBrightness(int percent) =>
        P4Message.Set(new[] { (Brightness, new[] { (byte)(0x80 | Math.Clamp(percent, 0, 100)) }) });

    public static P4Message SetTempo(int percent) =>
        P4Message.Set(new[] { (Tempo, new[] { (byte)(0x80 | Math.Clamp(percent, 0, 100)) }) });

    public static P4Message SetColor(LightRgb rgb) =>
        P4Message.Set(new[] { (Color, new byte[] { 0x01, rgb.R, rgb.G, rgb.B }) });

    /// <summary>Merges any ambient light features present in <paramref name="message"/> into <paramref name="state"/>.</summary>
    public static bool Merge(P4Message message, ref AmbientLightState state)
    {
        var f = message.Features;
        bool updated = false;
        var next = state;
        if (f.TryGetValue(Power, out var p) && p.Length > 0)
        {
            next = next with { IsOn = (p[0] & 0x80) != 0 };
            updated = true;
        }
        if (f.TryGetValue(Theme, out var t) && t.Length > 0)
        {
            if (t[0] != 0xFF) next = next with { Theme = t[0] };
            updated = true;
        }
        if (f.TryGetValue(Brightness, out var b) && b.Length > 0)
        {
            next = next with { Brightness = Math.Min(b[0] & 0x7F, 100) };
            updated = true;
        }
        if (f.TryGetValue(Tempo, out var tp) && tp.Length > 0)
        {
            next = next with { Tempo = Math.Min(tp[0] & 0x7F, 100) };
            updated = true;
        }
        if (f.TryGetValue(Color, out var c) && c.Length >= 4)
        {
            next = next with { Color = new LightRgb(c[1], c[2], c[3]) };
            updated = true;
        }
        if (updated) state = next;
        return updated;
    }
}

/// <summary>Anything the speaker sends on the notify characteristic.</summary>
public abstract record Incoming
{
    public sealed record Legacy(Frame Value) : Incoming;

    public sealed record P4(P4Message Value) : Incoming;
}

/// <summary>Splits notifications into legacy `AA` frames and (reassembled) Protocol 4 messages.</summary>
public sealed class MessageDecoder
{
    private readonly FrameDecoder legacy = new();
    private Dictionary<byte, byte[]> p4Parts = new();
    private ushort p4Command;

    public List<Incoming> Feed(byte[] data)
    {
        if (data.Length >= 8 && data[1] == 0xDD && data[0] <= 0x01)
        {
            ushort command = (ushort)(data[2] | (data[3] << 8));
            byte count = data[4];
            byte index = data[5];
            int length = data[6] | (data[7] << 8);
            var chunk = data.Skip(8).Take(length).ToArray();
            if (index == 0)
            {
                p4Parts = new();
                p4Command = command;
            }
            p4Parts[index] = chunk;
            int expected = Math.Max(count, (byte)1);
            if (p4Parts.Count != expected) return new List<Incoming>();
            var payload = new List<byte>();
            for (byte i = 0; i < expected; i++)
            {
                if (p4Parts.TryGetValue(i, out var part)) payload.AddRange(part);
            }
            p4Parts = new();
            return new List<Incoming> { new Incoming.P4(new P4Message(p4Command, payload.ToArray())) };
        }
        return legacy.Feed(data).Select(f => (Incoming)new Incoming.Legacy(f)).ToList();
    }
}
