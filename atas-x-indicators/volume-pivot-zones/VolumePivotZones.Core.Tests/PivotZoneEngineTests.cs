using VolumePivotZones.Core;
using Xunit;

namespace VolumePivotZones.Core.Tests;

public class SimpleMovingAverageTests
{
    [Fact]
    public void HasValue_IsFalse_UntilTheWindowFills()
    {
        var sma = new SimpleMovingAverage(length: 3);
        sma.Observe(10);
        Assert.False(sma.HasValue);
        sma.Observe(20);
        Assert.False(sma.HasValue);
        sma.Observe(30);
        Assert.True(sma.HasValue);
    }

    [Fact]
    public void Current_IsSelfInclusive_MatchingPandasRollingMean()
    {
        var sma = new SimpleMovingAverage(length: 2);
        sma.Observe(100);
        sma.Observe(200); // window = {100, 200} -- includes this bar itself
        Assert.Equal(150m, sma.Current);

        sma.Observe(300); // window drops 100, now {200, 300}
        Assert.Equal(250m, sma.Current);
    }
}

public class AtrCalculatorTests
{
    // Mirrors the Python version's rma(): NaN until `length` bars, seeded with the plain mean of the
    // first `length` true ranges, then Wilder smoothing prev + (TR - prev) / length.
    [Fact]
    public void NoValue_UntilLengthBars_ThenSeedsWithPlainMean()
    {
        var atr = new AtrCalculator(length: 2);
        atr.Observe(high: 110, low: 100, close: 105);  // first bar: TR = H-L = 10
        Assert.False(atr.HasValue);
        atr.Observe(high: 108, low: 103, close: 106);  // TR = max(5, |108-105|, |103-105|) = 5
        Assert.True(atr.HasValue);
        Assert.Equal(7.5m, atr.Current);               // (10 + 5) / 2
    }

    [Fact]
    public void AfterSeed_UsesWilderSmoothing_NotARollingWindow()
    {
        var atr = new AtrCalculator(length: 2);
        atr.Observe(high: 110, low: 100, close: 105);  // TR 10
        atr.Observe(high: 108, low: 103, close: 106);  // TR 5 -> 7.5
        atr.Observe(high: 120, low: 115, close: 118);  // TR = max(5, 14, 9) = 14
        Assert.Equal(10.75m, atr.Current);             // 7.5 + (14 - 7.5) / 2 (a rolling SMA would give 9.5)
    }
}

public class PivotZoneEngineTests
{
    // VolMa/VolMult/PivotLookback = 90/1.2/65 is the reference config
    // (the Python version). Tests use smaller numbers so each scenario stays short and legible;
    // the mechanic under test (vol_ok = v > vol_mult * rolling(vol_ma).mean()) is identical.
    private static PivotZoneSettings DefaultSettings => new()
    {
        VolMa = 5,
        VolMult = 1.5,
        ZoneAtrMultiple = 1.0,
        MaxZonesShown = 10,
        PivotLookback = 3,
        AtrLength = 5,
        SessionWindowStartEt = new TimeSpan(8, 0, 0),
        SessionWindowEndEt = new TimeSpan(10, 0, 0),
    };

    /// <summary>Feeds enough flat lead-in bars (volume=100) for the volume SMA to fill its
    /// window AND for the pivot's left-side confirmation window to exist, then a
    /// volume+price spike bar, then PivotLookback flat bars so the spike becomes a
    /// confirmed pivot the moment the loop ends.</summary>
    private static (PivotZoneEngine Engine, DateTime SpikeTime) SeedEngineWithOnePendingPivot(
        DateTime testStartEt, decimal spikeHigh, decimal spikeVolume, decimal spikeDelta,
        PivotZoneSettings? settings = null)
    {
        var s = settings ?? DefaultSettings;
        var engine = new PivotZoneEngine(s);
        var t = testStartEt;

        var leadBars = Math.Max(s.VolMa - 1, s.PivotLookback);
        for (var i = 0; i < leadBars; i++)
        {
            engine.OnBarClose(new Bar(t, 100, 101, 99, 100, 100, 0));
            t = t.AddMinutes(1);
        }

        var spikeTime = t;
        engine.OnBarClose(new Bar(spikeTime, 100, spikeHigh, 99, spikeHigh - 1, spikeVolume, spikeDelta));
        t = t.AddMinutes(1);

        for (var i = 0; i < s.PivotLookback; i++)
        {
            engine.OnBarClose(new Bar(t, 100, 101, 99, 100, 100, 0));
            t = t.AddMinutes(1);
        }

        return (engine, spikeTime);
    }

    [Fact]
    public void ConfirmedPivot_CreatesResistanceZone_FromBodyTopUpOneAtr()
    {
        var (engine, spikeTime) = SeedEngineWithOnePendingPivot(
            new DateTime(2026, 1, 6, 9, 30, 0), spikeHigh: 110, spikeVolume: 1000, spikeDelta: 50);

        var zone = Assert.Single(engine.DisplayedZones);
        Assert.Equal(ZoneKind.Resistance, zone.Kind);
        Assert.Equal(spikeTime, zone.PivotTimeEt);
        Assert.True(zone.VolumeRatio > DefaultSettings.VolMult);
        // Spike bar O=100 H=110 L=99 C=109 -> body top 109. ATR(5) at the spike =
        // (4 flat bars x TR 2 + spike TR 11) / 5 = 3.8. the Python version: [bodyTop, bodyTop + ATR],
        // rounded to 0.25 -> [109, 112.75].
        Assert.Equal(109m, zone.Bottom);
        Assert.Equal(112.75m, zone.Top);
        Assert.Equal(1000m, zone.PivotVolume); // the raw pivot-bar volume, not the ratio
    }

    [Fact]
    public void ConfirmedPivot_CreatesSupportZone_FromBodyBottomDownOneAtr()
    {
        var engine = new PivotZoneEngine(DefaultSettings);
        var t = new DateTime(2026, 1, 6, 9, 30, 0);
        void Flat() { engine.OnBarClose(new Bar(t, 100, 101, 99, 100, 100, 0)); t = t.AddMinutes(1); }

        for (var i = 0; i < 4; i++) Flat();
        engine.OnBarClose(new Bar(t, 100, 101, 90, 91, 1000, -50)); // body bottom 91, TR 11
        t = t.AddMinutes(1);
        for (var i = 0; i < DefaultSettings.PivotLookback; i++) Flat();

        var zone = Assert.Single(engine.DisplayedZones);
        Assert.Equal(ZoneKind.Support, zone.Kind);
        Assert.Equal(91m, zone.Top);
        Assert.Equal(87.25m, zone.Bottom); // 91 - 3.8 = 87.2 -> nearest tick 87.25
    }

    [Fact]
    public void EqualHighOnTheRightSide_StillCountsAsPivot_LikeThePythonVersion()
    {
        // the Python version: h > left_max AND h >= right_max -- a later bar tying the high doesn't
        // cancel the pivot (a tie on the LEFT does).
        var engine = new PivotZoneEngine(DefaultSettings);
        var t = new DateTime(2026, 1, 6, 9, 30, 0);
        void Add(decimal o, decimal h, decimal l, decimal c, decimal v)
        { engine.OnBarClose(new Bar(t, o, h, l, c, v, 0)); t = t.AddMinutes(1); }

        for (var i = 0; i < 4; i++) Add(100, 101, 99, 100, 100);
        Add(100, 110, 99, 109, 1000);  // pivot high
        Add(105, 110, 104, 105, 100);  // ties the high on the right
        Add(100, 101, 99, 100, 100);
        Add(100, 101, 99, 100, 100);

        var zone = Assert.Single(engine.DisplayedZones);
        Assert.Equal(ZoneKind.Resistance, zone.Kind);
    }

    [Fact]
    public void BeforeAtrWindowFills_DoesNotFormAZone()
    {
        var settings = new PivotZoneSettings
        {
            VolMa = DefaultSettings.VolMa,
            VolMult = DefaultSettings.VolMult,
            ZoneAtrMultiple = 1.0,
            MaxZonesShown = DefaultSettings.MaxZonesShown,
            PivotLookback = DefaultSettings.PivotLookback,
            AtrLength = 50,
        };
        var (engine, _) = SeedEngineWithOnePendingPivot(
            new DateTime(2026, 1, 6, 9, 30, 0), spikeHigh: 110, spikeVolume: 1000, spikeDelta: 50, settings);

        Assert.Empty(engine.DisplayedZones);
    }

    [Fact]
    public void BelowVolMult_DoesNotFormAZone()
    {
        // Spike volume barely above baseline -> ratio should fall under vol_mult.
        var (engine, _) = SeedEngineWithOnePendingPivot(
            new DateTime(2026, 1, 6, 9, 30, 0), spikeHigh: 110, spikeVolume: 101, spikeDelta: 5);

        Assert.Empty(engine.DisplayedZones);
    }

    [Fact]
    public void BeforeVolMaWindowFills_DoesNotFormAZone()
    {
        // VolMa=50 but only 3 lead bars are fed -- far short of a full window, matching
        // pandas' "v > NaN is always False" rather than silently treating it as qualifying.
        // (Deliberately NOT using the shared helper: its lead-in formula always provides
        // exactly enough bars, so it can never exercise this "not enough history" case.)
        var settings = new PivotZoneSettings
        {
            VolMa = 50,
            VolMult = DefaultSettings.VolMult,
            ZoneAtrMultiple = DefaultSettings.ZoneAtrMultiple,
            MaxZonesShown = DefaultSettings.MaxZonesShown,
            PivotLookback = 3,
            AtrLength = DefaultSettings.AtrLength,
        };
        var engine = new PivotZoneEngine(settings);
        var t = new DateTime(2026, 1, 6, 9, 30, 0);

        for (var i = 0; i < 3; i++)
        {
            engine.OnBarClose(new Bar(t, 100, 101, 99, 100, 100, 0));
            t = t.AddMinutes(1);
        }

        engine.OnBarClose(new Bar(t, 100, 110, 99, 109, 1000, 50));
        t = t.AddMinutes(1);

        for (var i = 0; i < settings.PivotLookback; i++)
        {
            engine.OnBarClose(new Bar(t, 100, 101, 99, 100, 100, 0));
            t = t.AddMinutes(1);
        }

        Assert.Empty(engine.DisplayedZones);
    }

    [Fact]
    public void BreakoutWithAgreeingCvd_InSessionWindow_ShouldAlert()
    {
        var (engine, _) = SeedEngineWithOnePendingPivot(
            new DateTime(2026, 1, 6, 9, 30, 0), spikeHigh: 110, spikeVolume: 1000, spikeDelta: 50);
        var zone = Assert.Single(engine.DisplayedZones);

        var breakoutBar = new Bar(new DateTime(2026, 1, 6, 9, 45, 0),
            100, zone.Top + 2, 100, zone.Top + 1, 100, 10);
        var signal = Assert.Single(engine.OnBarClose(breakoutBar).Breakouts);

        Assert.Equal(BreakoutDirection.Up, signal.Direction);
        Assert.True(signal.CvdAgrees);
        Assert.True(signal.InSessionWindow);
        Assert.True(signal.ShouldAlert);
    }

    [Fact]
    public void BreakoutWithDisagreeingCvd_DoesNotAlert_ButZoneStillBreaks()
    {
        var (engine, _) = SeedEngineWithOnePendingPivot(
            new DateTime(2026, 1, 6, 9, 30, 0), spikeHigh: 110, spikeVolume: 1000, spikeDelta: 50);
        var zone = Assert.Single(engine.DisplayedZones);

        var breakoutBar = new Bar(new DateTime(2026, 1, 6, 9, 45, 0),
            100, zone.Top + 2, 100, zone.Top + 1, 100, -10);
        var signal = Assert.Single(engine.OnBarClose(breakoutBar).Breakouts);

        Assert.False(signal.CvdAgrees);
        Assert.False(signal.ShouldAlert);
        Assert.Equal(ZoneState.Broken, zone.State);
    }

    [Fact]
    public void BreakoutOutsideSessionWindow_DoesNotAlert()
    {
        var (engine, _) = SeedEngineWithOnePendingPivot(
            new DateTime(2026, 1, 6, 9, 30, 0), spikeHigh: 110, spikeVolume: 1000, spikeDelta: 50);
        var zone = Assert.Single(engine.DisplayedZones);

        // 10:30am ET is outside the 8:00-10:00 window.
        var breakoutBar = new Bar(new DateTime(2026, 1, 6, 10, 30, 0),
            100, zone.Top + 2, 100, zone.Top + 1, 100, 10);
        var signal = Assert.Single(engine.OnBarClose(breakoutBar).Breakouts);

        Assert.True(signal.CvdAgrees);
        Assert.False(signal.InSessionWindow);
        Assert.False(signal.ShouldAlert);
    }

    [Fact]
    public void FlipRetest_FiresOnceEligible_ButNotOnTheBreakBarOrTheBarRightAfter()
    {
        var (engine, _) = SeedEngineWithOnePendingPivot(
            new DateTime(2026, 1, 6, 9, 30, 0), spikeHigh: 110, spikeVolume: 1000, spikeDelta: 50);
        var zone = Assert.Single(engine.DisplayedZones);

        var t0 = new DateTime(2026, 1, 6, 9, 45, 0);
        var breakoutBar = new Bar(t0, 100, zone.Top + 2, 100, zone.Top + 1, 100, 10);
        var (breakouts, _, _) = engine.OnBarClose(breakoutBar);
        Assert.Single(breakouts);
        Assert.Equal(ZoneState.Broken, zone.State);

        // The bar right after the break dips back to Top and "bounces" price-wise, but
        // BigBeluga's own guard excludes the break bar and the bar right after it --
        // this must NOT count as a flip retest despite matching the price pattern.
        var barRightAfter = new Bar(t0.AddMinutes(1), 100, zone.Top + 3, zone.Top - 0.05m, zone.Top + 2, 100, 5);
        var (_, flipsRightAfter, _) = engine.OnBarClose(barRightAfter);
        Assert.Empty(flipsRightAfter);
        Assert.Equal(0, zone.FlipRetestCount);

        // Two bars after the break: now eligible. Low bounces back above the flipped
        // level (Top), with the previous bar (barRightAfter) having dipped to/below it.
        var flipBar = new Bar(t0.AddMinutes(2), 100, zone.Top + 3, zone.Top + 0.5m, zone.Top + 2, 100, 3);
        var (_, flips, _) = engine.OnBarClose(flipBar);

        var flip = Assert.Single(flips);
        Assert.Equal(zone, flip.Zone);
        Assert.Equal(1, zone.FlipRetestCount);
        Assert.True(flip.InSessionWindow);
        Assert.True(flip.ShouldAlert);
    }

    [Fact]
    public void HoldRejection_FiresWhenPriceDipsIntoTheNearEdgeAndPullsBackOut_WithoutBreaking()
    {
        var (engine, _) = SeedEngineWithOnePendingPivot(
            new DateTime(2026, 1, 6, 9, 30, 0), spikeHigh: 110, spikeVolume: 1000, spikeDelta: 50);
        var zone = Assert.Single(engine.DisplayedZones);

        // Resistance zone's near edge (approached from below) is its Bottom. First bar
        // dips its High up to/into the zone from below...
        var t0 = new DateTime(2026, 1, 6, 9, 45, 0);
        var dipBar = new Bar(t0, 100, zone.Bottom + 0.05m, 99, 100, 100, 2);
        engine.OnBarClose(dipBar);

        // ...then the next bar's High pulls back below Bottom again -- rejected, zone
        // never broke.
        var rejectBar = new Bar(t0.AddMinutes(1), 100, zone.Bottom - 0.2m, 99, 100, 100, -2);
        var (breakouts, _, holdRejections) = engine.OnBarClose(rejectBar);

        Assert.Empty(breakouts);
        Assert.NotEqual(ZoneState.Broken, zone.State);
        var hold = Assert.Single(holdRejections);
        Assert.Equal(zone, hold.Zone);
        Assert.Equal(1, zone.HoldRejectionCount);
        Assert.True(hold.InSessionWindow);
        Assert.True(hold.ShouldAlert);
    }

    [Fact]
    public void PerZoneCvd_StartsAtZero_AccumulatesEveryBarAfter_IncludingTheBreakoutBar()
    {
        var (engine, _) = SeedEngineWithOnePendingPivot(
            new DateTime(2026, 1, 6, 9, 30, 0), spikeHigh: 110, spikeVolume: 1000, spikeDelta: 50);
        var zone = Assert.Single(engine.DisplayedZones);

        // The seed helper's trailing bars all carry Delta=0, so the zone's own CVD should
        // still be exactly zero right after formation -- the pivot bar's own Delta=50 must
        // NOT be counted (it predates the zone).
        Assert.Equal(0m, zone.CvdSinceFormation);

        var touchBar = new Bar(new DateTime(2026, 1, 6, 9, 45, 0),
            100, zone.Top - 0.1m, zone.Bottom + 0.1m, 100, 100, 7);
        engine.OnBarClose(touchBar);
        Assert.Equal(7m, zone.CvdSinceFormation);

        // The breakout bar's own delta is included too (matches BigBeluga: cumResDelta is
        // updated in the same branch that checks the breakout condition).
        var breakoutBar = new Bar(new DateTime(2026, 1, 6, 9, 46, 0),
            100, zone.Top + 2, 100, zone.Top + 1, 100, 10);
        var signal = Assert.Single(engine.OnBarClose(breakoutBar).Breakouts);

        Assert.Equal(17m, zone.CvdSinceFormation);
        Assert.Equal(ZoneState.Broken, signal.Zone.State);
    }

    [Fact]
    public void Retest_IncrementsCountWithoutBreaking()
    {
        var (engine, _) = SeedEngineWithOnePendingPivot(
            new DateTime(2026, 1, 6, 9, 30, 0), spikeHigh: 110, spikeVolume: 1000, spikeDelta: 50);
        var zone = Assert.Single(engine.DisplayedZones);
        var retestCountBefore = zone.RetestCount;

        // Touches inside the band but closes back below Top -- a retest, not a break.
        var retestBar = new Bar(new DateTime(2026, 1, 6, 9, 45, 0),
            100, zone.Top - 0.1m, zone.Bottom + 0.1m, 100, 100, 5);
        var (breakouts, flipRetests, _) = engine.OnBarClose(retestBar);

        Assert.Empty(breakouts);
        Assert.Empty(flipRetests);
        Assert.Equal(ZoneState.Retested, zone.State);
        Assert.Equal(retestCountBefore + 1, zone.RetestCount);
    }

    [Fact]
    public void MaxZonesShown_EvictsTheOldestZoneFirst()
    {
        // VolMult=0 makes any positive volume qualify (trivial pass-through), isolating
        // this test to just the eviction-order behavior.
        var settings = new PivotZoneSettings
        {
            VolMa = 2,
            VolMult = 0.0,
            ZoneAtrMultiple = 1.0,
            MaxZonesShown = 1,
            PivotLookback = 2,
            AtrLength = 3,
        };
        var engine = new PivotZoneEngine(settings);
        var t = new DateTime(2026, 1, 1, 9, 30, 0);

        void Flat() { engine.OnBarClose(new Bar(t, 100, 101, 99, 100, 100, 0)); t = t.AddMinutes(1); }

        Flat(); Flat();                                                       // lead-in
        engine.OnBarClose(new Bar(t, 100, 115, 99, 114, 150, 20));             // pivot high
        t = t.AddMinutes(1);
        Flat(); Flat();                                                       // confirms the high (Resistance)

        engine.OnBarClose(new Bar(t, 100, 100, 85, 86, 150, -20));             // pivot low
        t = t.AddMinutes(1);
        Flat(); Flat();                                                       // confirms the low (Support)

        var zone = Assert.Single(engine.DisplayedZones);
        Assert.Equal(ZoneKind.Support, zone.Kind); // the later-confirmed pivot survives the cap
    }
}
