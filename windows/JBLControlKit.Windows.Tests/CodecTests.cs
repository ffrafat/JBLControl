using JBLControlKit.Windows;
using Xunit;
using static JBLControlKit.Windows.Tests.TestFixtures;

namespace JBLControlKit.Windows.Tests;

public class CodecTests
{
    // MARK: Catalog

    [Theory]
    [InlineData(0x2107, ProtocolFamily.LegacyParametric, SupportLevel.Verified)] // Flip 7
    [InlineData(0x20E3, ProtocolFamily.LegacyParametric, SupportLevel.Verified)] // Charge 6
    [InlineData(0x20DC, ProtocolFamily.LegacyLevels, SupportLevel.Beta)] // Xtreme 4
    [InlineData(0x2040, ProtocolFamily.LegacySimple, SupportLevel.Verified)] // Charge 5 (issue #1)
    [InlineData(0x214E, ProtocolFamily.Protocol4Parametric, SupportLevel.Experimental)] // Boombox 4
    [InlineData(0x2168, ProtocolFamily.Protocol4Quantized, SupportLevel.Experimental)] // Go 5
    [InlineData(0x0023, ProtocolFamily.InfoOnly, SupportLevel.Unsupported)] // Flip 3 (SPP)
    public void CatalogClassifiesModels(int pid, ProtocolFamily family, SupportLevel support)
    {
        var model = Catalog.Model((ushort)pid);
        Assert.NotNull(model);
        Assert.Equal(family, model!.Family);
        Assert.Equal(support, model.Support);
    }

    [Fact]
    public void CatalogHas37Models() => Assert.Equal(37, Catalog.All.Count);

    [Fact]
    public void Flip7PickerHasJblPresetsThenCustom()
    {
        Assert.Equal(new[] { "Signature", "Chill", "Energetic", "Vocal", "Custom" }, Flip7.PickerPresets.Select(p => p.Name));
        Assert.Equal(0xC2, Flip7.PickerPresets.Last().Category);
        Assert.Equal("Black", Flip7.Color(0x01).Name);
        Assert.Equal("Squad", Catalog.Model(0x2168)!.Color(0x1A).Name);
    }

    [Fact]
    public void ParametricGainGridSnapsLikeJblApp()
    {
        var bands = Flip7.CustomBands;
        Assert.Equal(new[] { "125", "250", "500", "1k", "2k", "4k", "8k" }, bands.Select(b => b.Label));
        Assert.Equal(-0.75f, bands[0].Snap(-1.0f));
        Assert.Equal(-9f, bands[0].Snap(-12f));
        Assert.Equal(2.5f, bands[3].Snap(2.3f));
        Assert.Equal(6f, bands[3].Snap(9f));
    }

    // MARK: Legacy parametric (verified on Flip 7)

    [Fact]
    public void LegacyParametricRoundTripsSpeakerBytes()
    {
        var codec = new EQCodec(Flip7);
        var d = new MessageDecoder();
        var reply = d.Feed(Bytes(Flip7EqReplyHex)).First();
        var snapshot = codec.Parse(reply);
        Assert.NotNull(snapshot);
        Assert.Equal(new EQSnapshot(0x06, new float[] { 4.5f, 3.5f, 2.5f, 1.5f, 2.5f, 3.5f, 4.5f }), snapshot);

        // Writing the speaker's own curve back reproduces its band bytes exactly.
        var write = codec.SetCustom(snapshot!.Gains!).First();
        Assert.Equal(Bytes("AA 97 00 62 C2 C2 07"), write.Take(7));
        Assert.Equal(Bytes(Flip7EqReplyHex).Skip(6), write.Skip(6));
    }

    [Fact]
    public void LegacyParametricPresetSelectSendsPresetBands()
    {
        var codec = new EQCodec(Flip7);
        var energetic = Flip7.Presets.First(p => p.Category == 0x08);
        var write = codec.Select(energetic, new float[7]).First();
        Assert.Equal(Bytes("AA 97 00 62 08 08 07"), write.Take(7));
        var state = EQState.TryParse(write.Skip(4).ToArray());
        Assert.NotNull(state);
        Assert.Equal(energetic.Bands, state!.Bands);
    }

    // MARK: Legacy levels / simple (from the JBL app, unconfirmed)

    [Fact]
    public void LegacyLevelsWriteLayout()
    {
        var model = Catalog.Model(0x20DC)!;
        Assert.Equal(5, model.CustomBands.Count);
        var write = new EQCodec(model).SetCustom(new float[] { 1, -2, 0, 3, -6 }).First();
        Assert.Equal(Bytes("AA 97 00 0E C1 C1 06 05 01 01 02 FE 03 00 04 03 05 FA"), write);
    }

    [Fact]
    public void LegacySimpleWriteAndReply()
    {
        var model = Catalog.Model(0x2040)!;
        var codec = new EQCodec(model);
        Assert.Equal(new[] { Bytes("AA 6C 01 00") }, codec.ReadRequests());
        Assert.Equal(new[] { Bytes("AA 6E 08 C1 03 01 02 02 00 03 FD") }, codec.SetCustom(new float[] { 2, 0, -3 }));
        // scope 00, active C1, category C1 with bass +2, mid 0, treble -3
        var reply = new Incoming.Legacy(new Frame(0x6D, new byte[] { 0x00, 0xC1, 0xC1, 0x03, 0x01, 0x02, 0x02, 0x00, 0x03, 0xFD }));
        Assert.Equal(new EQSnapshot(0xC1, new float[] { 2, 0, -3 }), codec.Parse(reply));
    }

    // MARK: Protocol 4 (byte layout pinned by openjbl's test_protocol4_write_frame_is_byte_exact)

    [Fact]
    public void Protocol4ParametricWriteIsByteExact()
    {
        var model = Catalog.Model(0x214E)!;
        var b = new EQCodec(model).SetCustom(new float[7]).First();
        Assert.Equal(new byte[] { 0x00, 0xDD, 0x02, 0x00, 0x01, 0x00 }, b.Take(6)); // DD00, SET, 1 packet, index 0
        Assert.Equal(b.Length - 8, b[6] | (b[7] << 8));
        Assert.Equal(new byte[] { 0x02, 0x0E }, b.Skip(8).Take(2)); // feature 0E02
        var value = b.Skip(12).ToArray();
        Assert.Equal(value.Length, b[10] | (b[11] << 8));
        Assert.Equal(new byte[] { 0xC1, 0x01, 0x07 }, value.Take(3));
        Assert.Equal(new byte[] { 0, 0, 0, 0, 0, 0, 0xBB, 0x80, 0, 0, 0, 0, 0, 0, 0, 0 }, value.Skip(3).Take(16));
        // Band 1: low shelf, frequency before gain.
        Assert.Equal(0, value[19]);
        Assert.Equal(125, EQState.ReadFloat(value, 20));
        Assert.Equal(0, EQState.ReadFloat(value, 24));
    }

    [Fact]
    public void Protocol4ReplyRoundTrips()
    {
        var model = Catalog.Model(0x214E)!;
        var codec = new EQCodec(model);
        float[] gains = { 3, -1.5f, 0, 2, 0, 1, -2 };
        // A GET reply carrying the same feature value we would write.
        var bands = EQLayouts.ParametricShape.Zip(gains, (band, g) => new EQBand(band.Type, band.Frequency, g, band.Q)).ToArray();
        var value = P4EQ.ParametricValue(0xC1, bands);
        var header = new byte[] { 0x02, 0x0E, (byte)(value.Length & 0xFF), (byte)(value.Length >> 8) };
        var reply = new P4Message(P4Message.CommandGet, header.Concat(value).ToArray());
        var d = new MessageDecoder();
        var incoming = d.Feed(reply.Packets[0]).First();
        Assert.Equal(new EQSnapshot(0xC1, gains), codec.Parse(incoming));
    }

    [Fact]
    public void Protocol4QuantizedUsesStepIndices()
    {
        var model = Catalog.Model(0x2168)!;
        var packet = new EQCodec(model).SetCustom(new float[] { 6, 0, -6, 0.5f, 0, 0, 0 }).First();
        // DD00 | SET | 1 | 0 | len (152) | feature 0E7F | len (148) | C1 | 7 step indices | 7 × 20-byte Q29 biquads
        Assert.Equal(new byte[] { 0x00, 0xDD, 0x02, 0x00, 0x01, 0x00 }, packet.Take(6));
        Assert.Equal(new byte[] { 0x7F, 0x0E }, packet.Skip(8).Take(2));
        byte[] value = packet.Skip(12).ToArray();
        Assert.Equal(148, value.Length);
        // value: C1 | band1 index of +6 = 0 | 0 dB = 12 | -6 dB = 24 | +0.5 = 11 | 12 | 12 | 12
        Assert.Equal(new byte[] { 0xC1, 0, 12, 24, 11, 12, 12, 12 }, value.Take(8));
        var quantized = P4EQ.QuantizedValue(new float[] { -9, 0, 0, 0, 0, 0, 0 });
        Assert.NotNull(quantized);
        Assert.Equal(24, quantized![1]);
        Assert.Null(P4EQ.QuantizedValue(new float[] { 0.3f, 0, 0, 0, 0, 0, 0 }));
    }

    [Fact]
    public void GripInfoAndEqParseAndEncode()
    {
        var grip = Catalog.Model(0x2132)!;
        Assert.Equal(SupportLevel.Verified, grip.Support);
        Assert.False(grip.WritesNeedOptIn);
        Assert.Equal(new[] { "Signature", "Chill", "Energetic", "Vocal", "Custom" }, grip.PickerPresets.Select(p => p.Name));
        Assert.Equal("Blue", grip.Color(0x02).Name);

        var d = new MessageDecoder();
        var infoPacket = Bytes("""
            00 DD 01 00 01 00 25 00 00 00 04 00 02 00 32 21 05 00 01 00 02
            06 00 08 00 4A 42 4C 20 47 72 69 70 0C 00 03 00 1A 0E 0C 0D 00 01 00 17
            """);
        var incomingInfo = Assert.IsType<Incoming.P4>(d.Feed(infoPacket).First());
        Assert.Equal(new InfoToken[]
        {
            new InfoToken.Name("JBL Grip"),
            new InfoToken.ProductId(0x2132),
            new InfoToken.Color(0x02),
            new InfoToken.Battery(23, false),
            new InfoToken.Firmware("26.14.12"),
        }, P4Info.Parse(incomingInfo.Value));

        var charging = Assert.IsType<Incoming.P4>(d.Feed(Bytes("00 DD 03 00 01 00 07 00 00 00 0D 00 01 00 96")).First());
        Assert.Equal(new InfoToken[] { new InfoToken.Battery(22, true) }, P4Info.Parse(charging.Value));

        var codec = new EQCodec(grip);
        Assert.True(codec.WriteRepliesWithState);
        var sigNotification = Bytes("""
            00 DD 03 00 01 00 93 00 00 00 7E 0E 8D 00 80
            00 00 00 20 2B 95 BD C0 E0 95 44 1F D6 6A 42 3F 21 6A BB E0
            00 00 00 20 8E A1 8D C0 EA 11 7B 1F 73 5E 72 3F 17 EE 84 E0
            00 00 00 20 B6 18 2A C1 25 6B F8 1E 4B E7 D5 3E DC 94 07 E1
            00 00 00 20 8B 7A 8D C2 67 42 FA 1D 76 85 72 3D 9A BD 05 E2
            00 00 00 20 51 0A F0 C5 B0 4D 1C 1C B0 F5 0F 3A 51 B2 E3 E3
            00 00 00 20 51 97 BB CE 36 8E E3 18 B0 68 44 31 CB 71 1C E7
            00 00 00 20 65 94 27 EC 59 D7 B0 07 9C 6B D8 13 A8 28 4F F8
            """);
        Assert.Equal(new EQSnapshot(0x06, null), codec.Parse(d.Feed(sigNotification).First()));

        var customNotification = Bytes("""
            00 DD 03 00 01 00 9A 00 00 00 7E 0E 94 00 C1 08 0C 0C 0C 0C 0C 0C
            33 ED 0A 20 AE 3A B3 C0 49 47 44 1F 67 05 4D 3F 9A 0B B1 E0
            00 00 00 20 8D A1 8D C0 EA 11 7B 1F 73 5E 72 3F 16 EE 84 E0
            00 00 00 20 B5 18 2A C1 26 6B F8 1E 4B E7 D5 3E DA 94 07 E1
            00 00 00 20 89 7A 8D C2 68 42 FA 1D 77 85 72 3D 98 BD 05 E2
            00 00 00 20 4D 0A F0 C5 B2 4D 1C 1C B3 F5 0F 3A 4E B2 E3 E3
            00 00 00 20 46 97 BB CE 39 8E E3 18 BA 68 44 31 C7 71 1C E7
            00 00 00 20 54 94 27 EC 57 D7 B0 07 AC 6B D8 13 A9 28 4F F8
            """);
        Assert.Equal(new EQSnapshot(0xC1, new float[] { 2, 0, 0, 0, 0, 0, 0 }), codec.Parse(d.Feed(customNotification).First()));
        var customWrite = codec.SetCustom(new float[] { 2, 0, 0, 0, 0, 0, 0 }).First();
        byte[] customWrittenValue = customWrite.Skip(12).ToArray();
        byte[] customCapturedValue = customNotification.Skip(14).ToArray();
        Assert.Equal(148, customWrittenValue.Length);
        Assert.Equal(customCapturedValue.Take(8), customWrittenValue.Take(8));
        for (int i = 0; i < 35; i++)
        {
            int o = 8 + i * 4;
            int a = BitConverter.ToInt32(customWrittenValue, o);
            int b = BitConverter.ToInt32(customCapturedValue, o);
            Assert.True(Math.Abs((long)a - b) <= 16, $"custom coeff {i}: {a} vs {b}");
        }
    }

    [Fact]
    public void GripAmbientLightParsesAndEncodes()
    {
        var grip = Catalog.Model(0x2132)!;
        Assert.True(grip.HasLightShow);
        Assert.False(Flip7.HasLightShow);

        var d = new MessageDecoder();
        var state = new AmbientLightState();
        var baseline = Bytes("00 DD 01 00 01 00 28 00 00 00 00 0D 01 00 80 40 0D 01 00 8A 41 0D 01 00 B5 42 0D 01 00 B2 43 0D 01 00 81 46 0D 01 00 01 80 0D 04 00 01 FF FF FF");
        var msg = Assert.IsType<Incoming.P4>(d.Feed(baseline).First());
        Assert.True(P4Light.Merge(msg.Value, ref state));
        Assert.Equal(new AmbientLightState { IsOn = true, Theme = 0x8A, Brightness = 53, Tempo = 50, Color = new LightRgb(255, 255, 255) }, state);

        var offReply = Bytes("00 DD 01 00 01 00 28 00 00 00 00 0D 01 00 00 40 0D 01 00 FF 41 0D 01 00 35 42 0D 01 00 B2 43 0D 01 00 81 46 0D 01 00 01 80 0D 04 00 01 FF FF FF");
        var offMsg = Assert.IsType<Incoming.P4>(d.Feed(offReply).First());
        Assert.True(P4Light.Merge(offMsg.Value, ref state));
        Assert.Equal(false, state.IsOn);
        Assert.Equal((byte)0x8A, state.Theme);
        Assert.Equal(53, state.Brightness);

        Assert.Equal(new[] { Bytes("00 DD 02 00 01 00 05 00 00 0D 01 00 00") }, P4Light.SetPower(false).Packets);
        Assert.Equal(new[] { Bytes("00 DD 02 00 01 00 05 00 00 0D 01 00 80") }, P4Light.SetPower(true).Packets);
        Assert.Equal(new[] { Bytes("00 DD 02 00 01 00 05 00 41 0D 01 00 90") }, P4Light.SetBrightness(16).Packets);
        Assert.Equal(new[] { Bytes("00 DD 02 00 01 00 05 00 42 0D 01 00 B2") }, P4Light.SetTempo(50).Packets);
        Assert.Equal(new[] { Bytes("00 DD 02 00 01 00 05 00 40 0D 01 00 81") }, P4Light.SetTheme(0x81).Packets);
        Assert.Equal(new[] { Bytes("00 DD 02 00 01 00 08 00 80 0D 04 00 01 00 66 FF") }, P4Light.SetColor(new LightRgb(0, 0x66, 0xFF)).Packets);
    }

    [Fact]
    public void Protocol4MessagesSplitAndReassemble()
    {
        var big = new P4Message(P4Message.CommandGet, Enumerable.Repeat((byte)0x5A, 1000).ToArray());
        var packets = big.Packets;
        Assert.Equal(3, packets.Count);
        var d = new MessageDecoder();
        Assert.Empty(d.Feed(packets[0]));
        Assert.Empty(d.Feed(packets[1]));
        Assert.Equal(new Incoming[] { new Incoming.P4(big) }, d.Feed(packets[2]));
    }

    // MARK: Speaker identity

    [Fact]
    public void SameSpeakerAcrossRotatedAddressesAndTruncatedNames()
    {
        Assert.True(SpeakerIdentity.Matches("FFR JBL Fli", 0x2107, "FFR JBL Flip 7", 0x2107));
        Assert.True(SpeakerIdentity.Matches("FFR JBL Flip 7", null, "FFR JBL Fli", 0x2107));
        Assert.False(SpeakerIdentity.Matches("FFR JBL Flip 7", 0x2107, "Kitchen", 0x2107));
        Assert.False(SpeakerIdentity.Matches("JBL Flip 7", 0x2107, "JBL Flip 7", 0x20E3));
        Assert.False(SpeakerIdentity.Matches("", 0x2107, "JBL Flip 7", 0x2107));
    }

    // MARK: Charge 5, captured by @shortrockerz (issue #1): firmware 0.8.9.0, macOS 15.7.9

    [Fact]
    public void Charge5InfoParses()
    {
        var d = new FrameDecoder();
        var frames = d.Feed(Bytes("""
            AA 12 0F 00 C1 0C 4A 42 4C 20 43 68 61 72 67 65 20 35 AA 12 04 00 42 20 40
            AA 12 03 00 44 94 AA 42 04 00 08 09 00
            """));
        var tokens = frames.Take(3).Select(f => InfoToken.Parse(f.Payload)).Where(t => t is not null).ToList();
        Assert.Equal(new InfoToken[]
        {
            new InfoToken.Name("JBL Charge 5"),
            new InfoToken.ProductId(0x2040),
            new InfoToken.Battery(20, true),
        }, tokens);
        Assert.Equal("0.8.9.0", FirmwareVersion.Format(frames.Last().Payload));
    }

    [Fact]
    public void Charge5EqReplySplitAcrossNotifications()
    {
        var model = Catalog.Model(0x2040)!;
        var codec = new EQCodec(model);
        var d = new MessageDecoder();
        // The 18-byte 0x6D reply arrived as two notifications.
        Assert.Empty(d.Feed(Bytes("AA 6D 12 02 01 01 03 01 00 02 00")));
        var reply = d.Feed(Bytes("03 00 C1 03 01 00 02 00 03 00")).First();
        // Before the write: category 01 active; custom C1 at 0/0/0.
        Assert.Equal(new EQSnapshot(0x01, new float[] { 0, 0, 0 }), codec.Parse(reply));

        Assert.Empty(d.Feed(Bytes("AA 6D 12 02 C1 01 03 01 00 02 00")));
        var after = d.Feed(Bytes("03 00 C1 03 01 00 02 00 03 00")).First();
        Assert.Equal(new EQSnapshot(0xC1, new float[] { 0, 0, 0 }), codec.Parse(after));
    }

    [Fact]
    public void Charge5CustomWriteMatchesCaptureAndIsAcknowledged()
    {
        var model = Catalog.Model(0x2040)!;
        Assert.False(model.WritesNeedOptIn);
        Assert.Equal(new[] { Bytes("AA 6E 08 C1 03 01 00 02 00 03 00") }, new EQCodec(model).SetCustom(new float[] { 0, 0, 0 }));
        var d = new FrameDecoder();
        // DEV_ACK for 0x6E with status 00 (success).
        Assert.Equal(new[] { new Frame((byte)0x00, new byte[] { 0x6E, 0x00 }) }, d.Feed(Bytes("AA 00 02 6E 00")));
    }
}
