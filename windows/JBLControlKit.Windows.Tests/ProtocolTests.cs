using JBLControlKit.Windows;
using Xunit;
using static JBLControlKit.Windows.Tests.TestFixtures;

namespace JBLControlKit.Windows.Tests;

public class ProtocolTests
{
    [Fact]
    public void RequestFramesEncode()
    {
        Assert.Equal(Bytes("AA 11 00"), Frame.RequestInfo.Encoded);
        Assert.Equal(Bytes("AA 41 00"), Frame.RequestVersion.Encoded);
        Assert.Equal(Bytes("AA 98 00 00"), Frame.RequestEq.Encoded);
    }

    [Fact]
    public void DecoderSplitsAndJoinsNotifications()
    {
        var d = new FrameDecoder();
        Assert.Empty(d.Feed(Bytes("AA 12 03 00 44")));
        var frames = d.Feed(Bytes("1E AA 42 04 00 07 02 00"));
        Assert.Equal(new[]
        {
            new Frame(0x12, new byte[] { 0x00, 0x44, 0x1E }),
            new Frame(0x42, new byte[] { 0x00, 0x07, 0x02, 0x00 }),
        }, frames);
    }

    [Fact]
    public void InfoTokensParse()
    {
        var d = new FrameDecoder();
        var frames = d.Feed(Bytes("""
            AA 12 11 00 C1 0E 46 46 52 20 4A 42 4C 20 46 6C 69 70 20 37
            AA 12 04 00 42 21 07 AA 12 03 00 43 01 AA 12 03 00 44 1E
            AA 12 03 00 47 00 AA 12 06 00 4D 00 07 02 00
            """));
        var tokens = frames.Select(f => InfoToken.Parse(f.Payload)).Where(t => t is not null).ToList();
        Assert.Equal(new InfoToken[]
        {
            new InfoToken.Name("FFR JBL Flip 7"),
            new InfoToken.ProductId(0x2107),
            new InfoToken.Color(0x01),
            new InfoToken.Battery(30, false),
            new InfoToken.AudioSourceConnected(false),
            new InfoToken.Firmware("0.7.2.0"),
        }, tokens);
    }

    // Captured from a Charge 4 (firmware 3.4.0.0): every token packed into one 0x12 frame (MAC replaced).
    [Fact]
    public void PackedInfoTokensParse()
    {
        var frame = new FrameDecoder().Feed(Bytes(
            "AA 12 21 00 C1 0C 4A 42 4C 20 43 68 61 72 67 65 20 34 42 1F 29 43 11 44 64 46 00 47 01 48 00 11 22 33 44 55")).Single();
        Assert.Equal(new InfoToken[]
        {
            new InfoToken.Name("JBL Charge 4"),
            new InfoToken.ProductId(0x1F29),
            new InfoToken.Color(0x11),
            new InfoToken.Battery(100, false),
            new InfoToken.AudioChannel(0x00),
            new InfoToken.AudioSourceConnected(true),
            new InfoToken.Other(0x48, Bytes("00 11 22 33 44 55")),
        }, InfoToken.ParseAll(frame.Payload));
        Assert.Equal("JBL Charge 4", Catalog.Model(0x1F29)?.Name);
    }

    [Fact]
    public void AdvancedEqReplyParses()
    {
        var d = new FrameDecoder();
        var frame = d.Feed(Bytes(Flip7EqReplyHex)).First();
        var state = EQState.TryParse(frame.Payload);
        Assert.NotNull(state);
        Assert.Equal(0x06, state!.ActiveCategory);
        Assert.Equal(0xC2, state.CurveCategory);
        Assert.Equal((uint)48000, state.SampleRate);
        Assert.Equal(new float[] { 4.5f, 3.5f, 2.5f, 1.5f, 2.5f, 3.5f, 4.5f }, state.Bands.Select(b => b.Gain));
        Assert.Equal(new float[] { 125, 250, 500, 1000, 2000, 4000, 8000 }, state.Bands.Select(b => b.Frequency));
    }

    [Fact]
    public void ManufacturerDataYieldsProductId()
    {
        Assert.Equal((ushort)0x2107, Jbl.ProductId(Bytes("57 00 07 21 01 28 ED 4D 20 31 29 00")));
        Assert.Null(Jbl.ProductId(Bytes("4C 00 07 21")));
    }

    // Go 4 (issues 4 and 22): token 4D is ASCII "0741", while AA 42 gives the same version in binary.
    [Fact]
    public void AsciiFirmwareFormatsLikeBinary()
    {
        Assert.Equal("0.7.4.1", FirmwareVersion.Format(Bytes("30 37 34 31")));
        Assert.Equal("0.7.4.1", FirmwareVersion.Format(Bytes("00 07 04 01")));
        Assert.Equal("0.7.2.0", FirmwareVersion.Format(Bytes("00 07 02 00")));
        Assert.Equal("", FirmwareVersion.Format(Array.Empty<byte>()));
    }

    // FDDF service data from user reports (issues 6, 13, 20, 23): these models send no manufacturer data.
    [Fact]
    public void FddfServiceDataYieldsProductId()
    {
        Assert.Equal((ushort)0x2168, Jbl.ProductIdFromServiceData(Bytes("68 21 C0 D7 05 CA 58 73 6A 19 80 90 C0 40 00 00"))); // Go 5
        Assert.Equal((ushort)0x214E, Jbl.ProductIdFromServiceData(Bytes("4E 21 C0 D7 00 70 53 B5 01 2A 80 90 C0 40 00 00"))); // Boombox 4
        Assert.Equal((ushort)0x218A, Jbl.ProductIdFromServiceData(Bytes("8A 21 C0 D7 26 A0 11 40 CB 5F 80 90 C0 40 00 00"))); // Charge Essential 3 SE
        Assert.Equal((ushort)0x2185, Jbl.ProductIdFromServiceData(Bytes("85 21 C0 D7 26 66 E3 42 29 B7 80 90 C0 40 00 00"))); // Flip Essential 3 SE
        Assert.Equal("JBL Go 5", Catalog.Model(0x2168)?.Name);
        Assert.Equal("JBL Boombox 4", Catalog.Model(0x214E)?.Name);
        // Unknown IDs (PartyBox Club 120, issue 26), short and empty data are ignored.
        Assert.Null(Jbl.ProductIdFromServiceData(Bytes("E2 20 01 D0 34 8F 22 18")));
        Assert.Null(Jbl.ProductIdFromServiceData(Bytes("68")));
        Assert.Null(Jbl.ProductIdFromServiceData(Array.Empty<byte>()));
    }

    [Fact]
    public void ResponseOfFlatCurveIsZeroAndBoostShows()
    {
        Assert.True(Math.Abs(EQResponse.Gain(1000, EQLayouts.ParametricShape)) < 0.001);
        var energetic = Flip7.Presets.First(p => p.Category == 0x08);
        Assert.True(EQResponse.Gain(200, energetic.Bands) > 6);
    }

    // Captured from the same Flip 7 while plugged in.
    [Fact]
    public void BatteryHighBitMeansCharging()
    {
        Assert.Equal(new InfoToken.Battery(10, true), InfoToken.Parse(new byte[] { 0x00, 0x44, 0x8A }));
        Assert.Equal(new InfoToken.Battery(100, false), InfoToken.Parse(new byte[] { 0x00, 0x44, 0x64 }));
    }
}
