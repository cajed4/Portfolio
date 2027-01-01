namespace VolumePivotGrades.Core;

public sealed class GraderSettings
{
    // ---- Pivots ----
    public int ResLen { get; init; } = 30;
    public int SupLen { get; init; } = 30;
    public int VolAvgLen { get; init; } = 90;
    public double VolMult { get; init; } = 1.2;
    public VolumeTest VolumeTest { get; init; } = VolumeTest.PivotBarOnly;
    public int AtrLen { get; init; } = 100;
    /// <summary>Zone = pivot candle body edge outward by this many ATR (BigBeluga uses 1).</summary>
    public double ZoneAtrMult { get; init; } = 1.0;
    public int BreakConfirmCloses { get; init; } = 1;
    /// <summary>A zone stops being tracked after this many bars (1,440 = one day of 1-minute bars).</summary>
    public int ZoneLifetimeBars { get; init; } = 1440;
    public CvdSource CvdSource { get; init; } = CvdSource.RealDelta;

    // ---- Grading ----
    /// <summary>A level counts as confluence if it is inside the zone or within this many ATR of it.</summary>
    public double ConfluenceTolAtr { get; init; } = 0.5;
    /// <summary>Two pivots are in "the same area" if their zones overlap or sit within this many ATR.</summary>
    public double StackTolAtr { get; init; } = 1.0;
    /// <summary>Only pivots formed within this many bars of each other count as stacked.</summary>
    public int StackLookbackBars { get; init; } = 1440;
    /// <summary>Relative volume for +1 / +2 volume points.</summary>
    public double StrongVolume { get; init; } = 1.5;
    public double VeryStrongVolume { get; init; } = 2.0;
    /// <summary>Score out of 7 needed for grade A / B (below B = C).</summary>
    public int GradeAMin { get; init; } = 5;
    public int GradeBMin { get; init; } = 3;

    public KeyLevelSettings Levels { get; init; } = new();
    public decimal TickSize { get; init; } = 0.25m;
}

/// <summary>
/// Places every volume-validated pivot zone and grades it. Pure C#, no ATAS types.
///
/// Score (0-7), all from what is on the chart -- no forward testing, no discretion:
///   Volume      0-2  relative volume of the pivot bar (>= 1.5x = 1, >= 2.0x = 2)
///   Confluence  0-2  key levels / value area inside or near the zone (1 level = 1, 2+ = 2)
///   Stacking    0-2  other volume pivots in the same area (1 = 1, 2+ = 2); updates as new pivots form
///   CVD         0-1  BigBeluga-style CVD since the pivot shows the zone being defended; updates live
/// A = 5+, B = 3-4, C = 0-2 (thresholds adjustable).
/// </summary>
public sealed class PivotGrader
{
    private readonly GraderSettings _s;
    private readonly SimpleMovingAverage _volSma;
    private readonly AtrCalculator _atr;
    private readonly KeyLevelTracker _keys;
    private readonly ValueAreaTracker _va;

    private readonly List<Bar> _bars = new();
    private readonly List<decimal> _delta = new();
    private readonly List<decimal?> _smaAt = new();
    private readonly List<decimal?> _atrAt = new();
    private readonly List<PivotZone> _zones = new();
    private readonly List<PivotZone> _live = new();
    private int _nextId = 1;

    public PivotGrader(GraderSettings s)
    {
        _s = s;
        _volSma = new SimpleMovingAverage(Math.Max(1, s.VolAvgLen));
        _atr = new AtrCalculator(Math.Max(1, s.AtrLen));
        _keys = new KeyLevelTracker(s.Levels);
        _va = new ValueAreaTracker(s.Levels.ValueAreaPct, s.TickSize);
    }

    public GraderSettings Settings => _s;
    public int BarCount => _bars.Count;
    public decimal? CurrentAtr => _atrAt.Count > 0 ? _atrAt[^1] : null;
    /// <summary>Every zone ever formed (capped to the most recent 600), oldest first.</summary>
    public IReadOnlyList<PivotZone> Zones => _zones;

    /// <summary>Non-developing key levels + value area, as the grader sees them right now.</summary>
    public List<KeyLevel> GradingLevels()
    {
        var list = new List<KeyLevel>(40);
        _keys.AppendLevels(list, includeDeveloping: false);
        if (_s.Levels.ValueArea) _va.AppendLevels(list);
        return list;
    }

    /// <summary>Feed one closed bar. Returns zones that formed on this bar.</summary>
    public IReadOnlyList<PivotZone> OnBarClose(Bar bar)
    {
        var i = _bars.Count;
        _bars.Add(bar);
        var d = _s.CvdSource == CvdSource.RealDelta ? bar.Delta : bar.Close >= bar.Open ? bar.Volume : -bar.Volume;
        _delta.Add(d);
        _volSma.Observe(bar.Volume);
        _smaAt.Add(_volSma.HasValue ? _volSma.Current : null);
        _atr.Observe(bar.High, bar.Low, bar.Close);
        _atrAt.Add(_atr.HasValue ? _atr.Current : null);

        _keys.Update(bar);
        _va.Update(bar, _keys.DayRolled);

        // 1. Existing zones: CVD, state, lifetime
        foreach (var z in _live)
        {
            z.Cvd += d;
            z.CvdPath.Add(z.Cvd);
            Step(z, i, bar);
            if (z.IsLive && i - z.ConfirmedBarIndex > _s.ZoneLifetimeBars)
            {
                z.State = ZoneState.Expired;
                z.EndBar = i;
            }
        }
        _live.RemoveAll(z => !z.IsLive);

        // 2. New pivots
        var created = new List<PivotZone>(2);
        if (TryCreate(i, ZoneSide.Resistance) is { } r) created.Add(r);
        if (TryCreate(i, ZoneSide.Support) is { } s) created.Add(s);

        // 3. Grades (CVD and stacking move, so live zones are re-graded every bar)
        foreach (var z in _live) Regrade(z);

        if (_zones.Count > 600) _zones.RemoveRange(0, _zones.Count - 600);
        return created;
    }

    private void Step(PivotZone z, int i, Bar bar)
    {
        if (z.Side == ZoneSide.Resistance)
        {
            if (z.State != ZoneState.Broken)
            {
                if (bar.High >= z.Bottom && bar.Close < z.Bottom && i > z.ConfirmedBarIndex)
                {
                    z.HoldCount++;
                    z.State = ZoneState.Held;
                }
                z.ClosesBeyond = bar.Close > z.Top ? z.ClosesBeyond + 1 : 0;
                if (z.ClosesBeyond >= _s.BreakConfirmCloses) { z.State = ZoneState.Broken; z.BreakBar = i; }
            }
            else if (bar.Close < z.Bottom)
            {
                z.State = ZoneState.Invalidated;
                z.EndBar = i;
            }
            else if (i > z.BreakBar && bar.Low <= z.Top && bar.Close > z.Top)
            {
                z.FlipRetestCount++;
            }
        }
        else
        {
            if (z.State != ZoneState.Broken)
            {
                if (bar.Low <= z.Top && bar.Close > z.Top && i > z.ConfirmedBarIndex)
                {
                    z.HoldCount++;
                    z.State = ZoneState.Held;
                }
                z.ClosesBeyond = bar.Close < z.Bottom ? z.ClosesBeyond + 1 : 0;
                if (z.ClosesBeyond >= _s.BreakConfirmCloses) { z.State = ZoneState.Broken; z.BreakBar = i; }
            }
            else if (bar.Close > z.Top)
            {
                z.State = ZoneState.Invalidated;
                z.EndBar = i;
            }
            else if (i > z.BreakBar && bar.High >= z.Bottom && bar.Close < z.Bottom)
            {
                z.FlipRetestCount++;
            }
        }
    }

    private PivotZone? TryCreate(int i, ZoneSide side)
    {
        var len = side == ZoneSide.Resistance ? _s.ResLen : _s.SupLen;
        var p = i - len;
        if (p - len < 0) return null;
        if (!IsPivot(p, len, side == ZoneSide.Resistance)) return null;

        var rvol = RelVolume(p);
        if (!(rvol > _s.VolMult)) return null;
        if (_atrAt[p] is not { } atrP) return null;

        var pb = _bars[p];
        var h = atrP * (decimal)_s.ZoneAtrMult;
        decimal top, bot;
        if (side == ZoneSide.Resistance)
        {
            bot = Tick(Math.Max(pb.Open, pb.Close));
            top = Tick(Math.Max(pb.Open, pb.Close) + h);
        }
        else
        {
            top = Tick(Math.Min(pb.Open, pb.Close));
            bot = Tick(Math.Min(pb.Open, pb.Close) - h);
        }

        // Confluence: levels known at confirmation, inside the zone or within the tolerance.
        var atrNow = _atrAt[i] ?? atrP;
        var tol = atrNow * (decimal)_s.ConfluenceTolAtr;
        var names = new List<string>();
        foreach (var lv in GradingLevels())
            if (lv.Price >= bot - tol && lv.Price <= top + tol && !names.Contains(lv.Name))
                names.Add(lv.Name);

        var z = new PivotZone
        {
            Id = _nextId++,
            Side = side,
            PivotBarIndex = p,
            ConfirmedBarIndex = i,
            PivotTimeEt = pb.TimeEt,
            Top = top,
            Bottom = bot,
            RelVolume = rvol,
            PivotVolume = pb.Volume,
            Confluences = names,
        };

        // BigBeluga CVD: summed from the pivot bar through the confirmation bar, then every bar after.
        for (var k = p; k <= i; k++)
        {
            z.Cvd += _delta[k];
            z.CvdPath.Add(z.Cvd);
        }

        // Stacking: other pivots in the same area, within the lookback. Both zones get credit.
        var stackTol = atrNow * (decimal)_s.StackTolAtr;
        for (var k = _zones.Count - 1; k >= 0; k--)
        {
            var o = _zones[k];
            if (i - o.ConfirmedBarIndex > _s.StackLookbackBars) break;
            var gap = Math.Max(0m, Math.Max(o.Bottom - top, bot - o.Top));
            if (gap <= stackTol)
            {
                z.StackCount++;
                o.StackCount++;
                if (!o.IsLive) Regrade(o);
            }
        }

        _zones.Add(z);
        _live.Add(z);
        return z;
    }

    private void Regrade(PivotZone z)
    {
        z.VolumeScore = z.RelVolume >= _s.VeryStrongVolume ? 2 : z.RelVolume >= _s.StrongVolume ? 1 : 0;
        z.ConfluenceScore = Math.Min(2, z.Confluences.Count);
        z.StackScore = Math.Min(2, z.StackCount);
        z.CvdScore = z.CvdDefended ? 1 : 0;
        z.Grade = z.Score >= _s.GradeAMin ? 'A' : z.Score >= _s.GradeBMin ? 'B' : 'C';
    }

    /// <summary>Swing high/low with len bars each side: strictly beyond every bar on the left, at least
    /// equal to every bar on the right.</summary>
    private bool IsPivot(int p, int len, bool high)
    {
        var c = _bars[p];
        for (var j = p - len; j <= p + len; j++)
        {
            if (j == p) continue;
            var b = _bars[j];
            var left = j < p;
            if (high ? (left ? b.High >= c.High : b.High > c.High) : (left ? b.Low <= c.Low : b.Low < c.Low))
                return false;
        }
        return true;
    }

    private double RelVolume(int p)
    {
        if (_s.VolumeTest == VolumeTest.Cluster3Bar)
        {
            if (p - 2 < 0 || _smaAt[p - 2] is not { } b || b <= 0) return 0;
            return (double)((_bars[p - 1].Volume + _bars[p].Volume + _bars[p + 1].Volume) / (3m * b));
        }
        if (_smaAt[p] is not { } sma || sma <= 0) return 0;
        return (double)(_bars[p].Volume / sma);
    }

    private decimal Tick(decimal p) => Math.Round(p / _s.TickSize, MidpointRounding.ToEven) * _s.TickSize;
}
