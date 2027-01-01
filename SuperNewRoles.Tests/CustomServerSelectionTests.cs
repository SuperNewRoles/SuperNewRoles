using SuperNewRoles.Modules;
using Xunit;
using RegionChoice = SuperNewRoles.Modules.CustomServer.RegionChoice;

namespace SuperNewRoles.Tests;

public class CustomServerSelectionTests
{
    [Theory]
    [InlineData(200, true, true, true)]
    [InlineData(200, true, false, false)]
    [InlineData(405, false, true, false)]
    [InlineData(0, false, true, false)]
    [InlineData(429, false, true, true)]
    [InlineData(429, false, false, true)]
    public void StopProbing_RespectsReachabilityAndRateLimits(int code, bool success, bool reachabilityOnly, bool expected)
    {
        Assert.Equal(expected, CustomServer.ShouldStopProbing(code, success, reachabilityOnly));
    }

    [Theory]
    [InlineData("Tokyo Standard Time", nameof(RegionChoice.Tokyo))]
    [InlineData("Asia/Tokyo", nameof(RegionChoice.Tokyo))]
    [InlineData("Japan", nameof(RegionChoice.Tokyo))]
    [InlineData("Asia/Seoul", nameof(RegionChoice.UsEast))]
    [InlineData("Korea Standard Time", nameof(RegionChoice.UsEast))]
    [InlineData("UTC", nameof(RegionChoice.UsEast))]
    [InlineData(null, nameof(RegionChoice.UsEast))]
    public void SlowTokyo_IsPreferredOnlyForJapanTimeZone(string id, string expected)
    {
        bool preferTokyo = CustomServer.IsJapanTimeZone(id);
        Assert.Equal(expected, CustomServer.ChooseRegion(400, 171, preferTokyo).ToString());
    }

    [Fact]
    public void JapanTimeZone_StillRequiresAUsableTokyoResponse()
    {
        Assert.Equal(RegionChoice.Tokyo, CustomServer.ChooseRegion(400, null, true));
        Assert.Equal(RegionChoice.UsEast, CustomServer.ChooseRegion(null, 171, true));
        Assert.Equal(RegionChoice.Fallback, CustomServer.ChooseRegion(null, null, true));
    }

    [Theory]
    [InlineData(false, 21, 23, 21, false)]
    [InlineData(false, 119, 25, 20, false)]
    [InlineData(false, 120, 25, 20, true)]
    [InlineData(true, 21, 23, 21, true)]
    public void AdditionalProbes_CheckTimeoutAndSpread(bool timedOut, int a, int b, int c, bool expected)
    {
        Assert.Equal(expected, CustomServer.NeedsAdditionalProbes(timedOut, new() { a, b, c }));
    }

    [Fact]
    public void AdditionalProbes_HandleMissingSamples()
    {
        Assert.True(CustomServer.NeedsAdditionalProbes(true, new()));
        Assert.True(CustomServer.NeedsAdditionalProbes(true, new() { 40 }));
        Assert.False(CustomServer.NeedsAdditionalProbes(false, new()));
        Assert.False(CustomServer.NeedsAdditionalProbes(false, new() { 40 }));
    }

    [Fact]
    public void AdditionalProbes_UseAllSuccessfulSamplesAfterTokyoTimeout()
    {
        var samples = new System.Collections.Generic.List<int> { 400, 44 };
        Assert.Equal(RegionChoice.UsEast, CustomServer.ChooseRegion(CustomServer.GetMedianLatencyMs(samples), 171));
        Assert.True(CustomServer.NeedsAdditionalProbes(true, samples));
        samples.AddRange(new[] { 19, 24 });
        Assert.Equal(34d, CustomServer.GetMedianLatencyMs(samples));
        Assert.Equal(RegionChoice.Tokyo, CustomServer.ChooseRegion(CustomServer.GetMedianLatencyMs(samples), 171));
    }

    [Theory]
    [InlineData(0, 3002, "", true)]
    [InlineData(0, 2990, "Request timeout", true)]
    [InlineData(0, 2990, "Operation timed out", true)]
    [InlineData(408, 200, "", true)]
    [InlineData(504, 200, "", true)]
    [InlineData(0, 50, "Cannot resolve destination host", false)]
    [InlineData(405, 15, "Method Not Allowed", false)]
    [InlineData(429, 15, "Too Many Requests", false)]
    public void Timeout_DistinguishesMethodFallbackAndOtherErrors(int code, int elapsedMs, string error, bool expected)
    {
        Assert.Equal(expected, CustomServer.IsProbeTimeout(code, elapsedMs, error));
    }

    [Fact]
    public void Fallback_MatchesRegisteredNamesEvenWhenInstancesDiffer()
    {
        string[] names = { "Tokyo (JP)", "USEast" };
        Assert.True(CustomServer.IsRegisteredRegion(new string("USEast".ToCharArray()), names));
        Assert.False(CustomServer.IsRegisteredRegion("Tokyo", names));
        Assert.False(CustomServer.IsRegisteredRegion("", names));
    }

    [Theory]
    [InlineData(30, 120, nameof(RegionChoice.Tokyo))]
    [InlineData(60, 60, nameof(RegionChoice.Tokyo))]
    [InlineData(109, 60, nameof(RegionChoice.Tokyo))]
    [InlineData(110, 60, nameof(RegionChoice.Tokyo))]
    [InlineData(111, 60, nameof(RegionChoice.UsEast))]
    [InlineData(120, null, nameof(RegionChoice.Tokyo))]
    [InlineData(null, 120, nameof(RegionChoice.UsEast))]
    [InlineData(null, null, nameof(RegionChoice.Fallback))]
    public void ChooseRegion_UsesInclusiveMarginAndAvailableProbes(int? tokyoMs, int? usEastMs, string expected)
    {
        Assert.Equal(expected, CustomServer.ChooseRegion(tokyoMs, usEastMs).ToString());
    }

    [Fact]
    public void Median_PreservesHalfMillisecondAtSelectionBoundary()
    {
        var tokyo = CustomServer.GetMedianLatencyMs(new() { 111, 110 });
        var usEast = CustomServer.GetMedianLatencyMs(new() { 600, 55, 60 });
        Assert.Equal(110.5, tokyo);
        Assert.Equal(60d, usEast);
        Assert.Equal(RegionChoice.UsEast, CustomServer.ChooseRegion(tokyo, usEast));
        Assert.Null(CustomServer.GetMedianLatencyMs(new()));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(200, true)]
    [InlineData(404, true)]
    [InlineData(405, false)]
    [InlineData(408, false)]
    [InlineData(429, false)]
    [InlineData(500, false)]
    [InlineData(503, false)]
    public void Probe_FiltersUnavailableResponses(int code, bool expected)
    {
        Assert.Equal(expected, CustomServer.IsUsableProbeResponse(code));
    }
}
