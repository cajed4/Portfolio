namespace VolumePivotZones.Core;

/// <summary>Settings. VolMa/VolMult/ZoneAtrMultiple/MaxZonesShown/PivotLookback
/// are exposed as ATAS settings-panel properties. VolMa/VolMult/PivotLookback=90/1.2/65
/// is the same mechanic as the reference Python version (`vol_ok = v >
/// vol_mult * rolling(vol_ma).mean()`). AtrLength remains internal-only (only affects zone padding width, not
/// pivot frequency).</summary>
public sealed class PivotZoneSettings
{
    public int VolMa { get; init; } = 90;
    public double VolMult { get; init; } = 1.2;
    /// <summary>Zone height in ATRs, measured from the pivot bar's BODY edge outward
    /// (the Python version: resistance [bodyTop, bodyTop + ATR], support [bodyBot - ATR, bodyBot]).
    /// 1.0 = the reference geometry.</summary>
    public double ZoneAtrMultiple { get; init; } = 1.0;

    /// <summary>Zone edges are rounded to this tick (the Python version rounds to 0.25, NQ/MNQ).</summary>
    public decimal TickSize { get; init; } = 0.25m;
    public int MaxZonesShown { get; init; } = 12;
    public int PivotLookback { get; init; } = 65;

    public int AtrLength { get; init; } = 100;

    public TimeSpan SessionWindowStartEt { get; init; } = new(8, 0, 0);
    public TimeSpan SessionWindowEndEt { get; init; } = new(10, 0, 0);
}

/// <summary>Core engine: volume-pivot zone detection, CVD, and the breakout signal. Pure
/// math over <see cref="Bar"/> values -- no ATAS types anywhere in this file -- so it can
/// run and be unit-tested completely outside the platform.</summary>
public sealed class PivotZoneEngine
{
    private readonly PivotZoneSettings _settings;
    private readonly SimpleMovingAverage _volumeSma;
    private readonly AtrCalculator _atr;

    private readonly List<Bar> _bars = new();
    private readonly List<decimal?> _volSmaAtBar = new();
    private readonly List<decimal?> _atrAtBar = new();
    private readonly List<decimal> _cvdAtBar = new();
    private readonly List<Zone> _zones = new();

    private decimal _cvd;

    public PivotZoneEngine(PivotZoneSettings settings)
    {
        _settings = settings;
        _volumeSma = new SimpleMovingAverage(settings.VolMa);
        _atr = new AtrCalculator(settings.AtrLength);
    }

    public int BarCount => _bars.Count;
    public decimal Cvd => _cvd;

    /// <summary>Every zone still being shown (live or recently broken), oldest first,
    /// already capped at MaxZonesShown.</summary>
    public IReadOnlyList<Zone> DisplayedZones => _zones;

    /// <summary>Only the zones that haven't broken yet.</summary>
    public IReadOnlyList<Zone> ActiveZones =>
        _zones.Where(z => z.State != ZoneState.Broken).ToList();

    /// <summary>Net CVD change over the last `lookback` bars -- a simple directional bias
    /// for the corner panel, not a trading condition.</summary>
    public double CvdBiasOverLastBars(int lookback)
    {
        if (_cvdAtBar.Count < 2) return 0;
        var n = Math.Min(lookback, _cvdAtBar.Count - 1);
        return (double)(_cvdAtBar[^1] - _cvdAtBar[^(n + 1)]);
    }

    /// <summary>Feed one newly closed bar, in time order. Returns any breakout, flip-retest,
    /// and hold-rejection signals that fired on this bar (normally 0 or 1 each; both a
    /// resistance and a support zone could fire on the same bar, hence lists).</summary>
    public (IReadOnlyList<BreakoutSignal> Breakouts, IReadOnlyList<FlipRetestSignal> FlipRetests,
        IReadOnlyList<HoldRejectionSignal> HoldRejections) OnBarClose(Bar bar)
    {
        var barIndex = _bars.Count;

        // Self-inclusive, matching pandas' rolling(vol_ma).mean(): this bar's own volume
        // is part of its own SMA (the Python version never excludes the current row).
        _volumeSma.Observe(bar.Volume);
        _atr.Observe(bar.High, bar.Low, bar.Close);
        _cvd += bar.Delta;

        _bars.Add(bar);
        _volSmaAtBar.Add(_volumeSma.HasValue ? _volumeSma.Current : null);
        _atrAtBar.Add(_atr.HasValue ? _atr.Current : null);
        _cvdAtBar.Add(_cvd);

        var breakouts = new List<BreakoutSignal>();
        var flipRetests = new List<FlipRetestSignal>();
        var holdRejections = new List<HoldRejectionSignal>();

        foreach (var zone in _zones)
        {
            // Keeps accumulating even after the zone breaks, until it's evicted --
            // matches BigBeluga's cumResDelta/cumSupDelta, which never stops updating
            // just because the box flipped to "broken" coloring.
            zone.CvdSinceFormation += bar.Delta;

            if (zone.State == ZoneState.Broken)
            {
                // Flip retest: price comes back and retests the broken level from its new,
                // flipped role. Excludes the break bar itself and the bar right after it
                // (BigBeluga's "not (change or change[1])" guard), so the breakout's own
                // follow-through isn't mistaken for a retest.
                var brokenAt = zone.BrokenAtBarIndex ?? barIndex;
                if (barIndex > brokenAt + 1)
                {
                    var prev = _bars[barIndex - 1];
                    var flipRetested = zone.Kind == ZoneKind.Resistance
                        ? prev.Low <= zone.Top && bar.Low > zone.Top
                        : prev.High >= zone.Bottom && bar.High < zone.Bottom;

                    if (flipRetested)
                    {
                        zone.FlipRetestCount++;
                        zone.LastSeenBarIndex = barIndex;
                        flipRetests.Add(new FlipRetestSignal(barIndex, bar.TimeEt, zone,
                            bar.Close, InSessionWindow(bar.TimeEt)));
                    }
                }

                continue;
            }

            var brokeUp = zone.Kind == ZoneKind.Resistance && bar.Close > zone.Top;
            var brokeDown = zone.Kind == ZoneKind.Support && bar.Close < zone.Bottom;

            if (brokeUp || brokeDown)
            {
                zone.State = ZoneState.Broken;
                zone.BrokenAtBarIndex = barIndex;
                zone.LastSeenBarIndex = barIndex;

                var direction = brokeUp ? BreakoutDirection.Up : BreakoutDirection.Down;
                var cvdAgrees = direction == BreakoutDirection.Up ? bar.Delta > 0 : bar.Delta < 0;
                var inWindow = InSessionWindow(bar.TimeEt);

                breakouts.Add(new BreakoutSignal(barIndex, bar.TimeEt, direction, zone,
                    bar.Close, cvdAgrees, inWindow));
                continue;
            }

            // Hold rejection: price approaches this STILL-ACTIVE zone's near edge from
            // outside and pulls back without penetrating through -- BigBeluga's "Hold
            // Retest". Checked at the near edge the zone would be approached from
            // (Resistance's Bottom from below, Support's Top from above), separate from
            // the broader touchedInside overlap check below.
            if (barIndex > 0)
            {
                var prev = _bars[barIndex - 1];
                var holdRejected = zone.Kind == ZoneKind.Resistance
                    ? prev.High >= zone.Bottom && bar.High < zone.Bottom
                    : prev.Low <= zone.Top && bar.Low > zone.Top;

                if (holdRejected)
                {
                    zone.HoldRejectionCount++;
                    zone.LastSeenBarIndex = barIndex;
                    holdRejections.Add(new HoldRejectionSignal(barIndex, bar.TimeEt, zone,
                        bar.Close, InSessionWindow(bar.TimeEt)));
                }
            }

            var touchedInside = bar.Low <= zone.Top && bar.High >= zone.Bottom;
            if (touchedInside)
            {
                if (zone.State == ZoneState.Fresh) zone.State = ZoneState.Retested;
                zone.RetestCount++;
                zone.LastSeenBarIndex = barIndex;
            }
        }

        // A candidate pivot bar is confirmed once PivotLookback bars exist on both sides
        // of it (classic centered swing-high/low definition) -- so confirmation lags the
        // pivot bar itself by PivotLookback bars.
        var lookback = _settings.PivotLookback;
        var candidateIndex = barIndex - lookback;
        if (candidateIndex >= lookback)
            TryConfirmPivot(candidateIndex, lookback);

        while (_zones.Count > _settings.MaxZonesShown)
            _zones.RemoveAt(0);

        return (breakouts, flipRetests, holdRejections);
    }

    private bool InSessionWindow(DateTime timeEt)
    {
        var tod = timeEt.TimeOfDay;
        return tod >= _settings.SessionWindowStartEt && tod < _settings.SessionWindowEndEt;
    }

    private void TryConfirmPivot(int candidateIndex, int lookback)
    {
        var candidate = _bars[candidateIndex];
        var isHigh = true;
        var isLow = true;

        // Same tie rule as the Python version: strictly beyond every bar on the LEFT
        // (h > left_max), at least equal to every bar on the RIGHT (h >= right_max).
        for (var i = candidateIndex - lookback; i <= candidateIndex + lookback; i++)
        {
            if (i == candidateIndex) continue;
            var b = _bars[i];
            var left = i < candidateIndex;
            if (left ? b.High >= candidate.High : b.High > candidate.High) isHigh = false;
            if (left ? b.Low <= candidate.Low : b.Low < candidate.Low) isLow = false;
        }

        if (!isHigh && !isLow) return;

        // NaN-equivalent (not enough bars yet for a full vol_ma / ATR window) never
        // qualifies -- matches the Python version's `v > NaN` and `~np.isnan(atr)`.
        var sma = _volSmaAtBar[candidateIndex];
        var atr = _atrAtBar[candidateIndex];
        if (sma is null || atr is null) return;
        if (!(candidate.Volume > (decimal)_settings.VolMult * sma.Value)) return;

        var volumeRatio = sma.Value > 0 ? (double)(candidate.Volume / sma.Value) : 0.0;
        var height = atr.Value * (decimal)_settings.ZoneAtrMultiple;
        var bodyTop = Math.Max(candidate.Open, candidate.Close);
        var bodyBottom = Math.Min(candidate.Open, candidate.Close);

        // the Python version can flag one bar as both a pivot high and a pivot low; it then
        // creates both zones (resistance first), so this does too.
        if (isHigh)
            AddZone(ZoneKind.Resistance, candidateIndex, candidate,
                bottom: RoundToTick(bodyTop), top: RoundToTick(bodyTop + height), volumeRatio);
        if (isLow)
            AddZone(ZoneKind.Support, candidateIndex, candidate,
                bottom: RoundToTick(bodyBottom - height), top: RoundToTick(bodyBottom), volumeRatio);
    }

    private void AddZone(ZoneKind kind, int index, Bar bar, decimal bottom, decimal top, double volumeRatio) =>
        _zones.Add(new Zone
        {
            Kind = kind,
            PivotBarIndex = index,
            PivotTimeEt = bar.TimeEt,
            Top = top,
            Bottom = bottom,
            VolumeRatio = volumeRatio,
            PivotVolume = bar.Volume,
        });

    /// <summary>Nearest tick, halves to even -- same as Python's round() in the Python version's tk().</summary>
    private decimal RoundToTick(decimal price) =>
        Math.Round(price / _settings.TickSize, MidpointRounding.ToEven) * _settings.TickSize;
}
