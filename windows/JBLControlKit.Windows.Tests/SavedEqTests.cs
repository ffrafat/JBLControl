using System.Text.Json;
using JBLControlKit.Windows;
using Xunit;

namespace JBLControlKit.Windows.Tests;

/// <summary>Mirrors Tests/JBLControlKitTests/SavedEQTests.swift.</summary>
public class SavedEqTests
{
    [Fact]
    public void SavedCurvesAreSharedBySameBandLayout()
    {
        Assert.Equal("125,250,500,1000,2000,4000,8000", SavedEqs.LayoutKey(Catalog.Model(0x2107)!.CustomBands));
        Assert.Equal("100,1000,8000", SavedEqs.LayoutKey(Catalog.Model(0x2040)!.CustomBands));
    }

    [Fact]
    public void SavingAddsReplacesByNameAndRefusesBlankNames()
    {
        var list = SavedEqs.Saving("  Bass Boost ", new float[] { 3, 2, 0 }, new List<SavedEq>());
        Assert.Equal(new[] { "Bass Boost" }, list.Select(s => s.Name));
        list = SavedEqs.Saving("Vocal", new float[] { -2, 0, 3 }, list);
        var firstId = list[0].Id;
        list = SavedEqs.Saving("bass boost", new float[] { 6, 4, 0 }, list);
        Assert.Equal(2, list.Count);
        Assert.Equal(firstId, list[0].Id);
        Assert.Equal("bass boost", list[0].Name);
        Assert.Equal(new float[] { 6, 4, 0 }, list[0].Gains);
        Assert.Equal(2, SavedEqs.Saving("   ", new float[] { 1, 1, 1 }, list).Count);
        Assert.Equal(SavedEqs.MaxNameLength, SavedEqs.CleanName(new string('x', 50))!.Length);
    }

    [Fact]
    public void RemovingMatchingAndJsonRoundTrip()
    {
        var list = SavedEqs.Saving("B", new float[] { 1, 2, 3 }, SavedEqs.Saving("A", new float[] { 0, 0, 0 }, new List<SavedEq>()));
        Assert.Equal("B", SavedEqs.Matching(new float[] { 1, 2.001f, 3 }, list)?.Name);
        Assert.Null(SavedEqs.Matching(new float[] { 1, 2, 4 }, list));
        Assert.Equal(new[] { "B" }, SavedEqs.Removing(list[0].Id, list).Select(s => s.Name));
        var back = JsonSerializer.Deserialize<List<SavedEq>>(JsonSerializer.Serialize(list))!;
        Assert.Equal(list.Select(s => (s.Id, s.Name, string.Join(",", s.Gains))), back.Select(s => (s.Id, s.Name, string.Join(",", s.Gains))));
    }

    [Fact]
    public void FittedSnapsToBandLimitsAndChecksCount()
    {
        var specs = Catalog.Model(0x2107)!.CustomBands;
        // Band 1: −9…+6, 0.75 dB steps below zero; the others ±6 in 0.5 dB steps.
        Assert.Equal(new float[] { -9, 6, 0.5f, 0, 6, -6, 1.5f }, SavedEqs.Fitted(new float[] { -20, 7, 0.3f, -0.2f, 6, -6, 1.26f }, specs));
        Assert.Null(SavedEqs.Fitted(new float[] { 1, 2, 3 }, specs));
    }

    [Theory]
    [InlineData(100, BatteryTier.High)]
    [InlineData(50, BatteryTier.High)]
    [InlineData(49, BatteryTier.Medium)]
    [InlineData(30, BatteryTier.Medium)]
    [InlineData(29, BatteryTier.Low)]
    [InlineData(21, BatteryTier.Low)]
    [InlineData(20, BatteryTier.Critical)]
    [InlineData(0, BatteryTier.Critical)]
    public void BatteryTiersFollowTheRequestedColors(int level, BatteryTier tier) => Assert.Equal(tier, BatteryTiers.For(level));
}
