namespace VolumePivotZones.Core;

/// <summary>One closed bar's OHLCV + ATAS Delta, with Time already converted to US Eastern
/// (the platform wrapper owns the UTC-&gt;ET conversion; this engine stays timezone-agnostic).</summary>
public readonly record struct Bar(
    DateTime TimeEt,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    decimal Volume,
    decimal Delta);

public enum ZoneKind { Resistance, Support }

public enum ZoneState { Fresh, Retested, Broken }

public enum BreakoutDirection { Up, Down }

/// <summary>A volume-pivot zone: a price band formed at a confirmed pivot bar whose volume
/// cleared the vol_mult x SMA(volume, vol_ma) threshold (same mechanic as the
/// reference config, pivot_len=65/vol_ma=90/vol_mult=1.2 -- see the Python version). Geometry
/// is the Python version's: Resistance = [bodyTop, bodyTop + ATR], Support = [bodyBot - ATR, bodyBot],
/// ATR = Wilder RMA(100) at the pivot bar, edges rounded to the tick.</summary>
public sealed class Zone
{
    public required ZoneKind Kind { get; init; }
    public required int PivotBarIndex { get; init; }
    public required DateTime PivotTimeEt { get; init; }
    public required decimal Top { get; init; }
    public required decimal Bottom { get; init; }

    /// <summary>PivotVolume / SMA(volume, vol_ma) at the pivot bar -- how many multiples of
    /// the rolling average the pivot's volume was. Must exceed vol_mult to have qualified.</summary>
    public required double VolumeRatio { get; init; }

    /// <summary>The pivot bar's own raw Volume at formation (BigBeluga's "Vol: ..." box label).</summary>
    public required decimal PivotVolume { get; init; }

    public ZoneState State { get; set; } = ZoneState.Fresh;
    public int RetestCount { get; set; }
    public int LastSeenBarIndex { get; set; }

    /// <summary>Set once, the bar index where this zone broke -- distinct from
    /// LastSeenBarIndex (which several other events also touch) so flip-retest detection
    /// can unambiguously exclude the break bar itself and the bar right after it.</summary>
    public int? BrokenAtBarIndex { get; set; }

    /// <summary>How many times price has come back and retested this zone AFTER it broke
    /// (BigBeluga's "Flipped Retest" diamonds) -- the old resistance now acting as support,
    /// or vice versa.</summary>
    public int FlipRetestCount { get; set; }

    /// <summary>How many times price has approached this zone from outside, while it's
    /// STILL ACTIVE (not broken), and been rejected at the near edge without penetrating
    /// through -- BigBeluga's "Hold Retest" circles.</summary>
    public int HoldRejectionCount { get; set; }

    /// <summary>Running sum of bar Delta since this zone formed (0 at formation, the
    /// pivot bar itself contributes nothing). Keeps accumulating even after the zone
    /// breaks, until it's evicted -- mirrors BigBeluga's per-box cumResDelta/cumSupDelta,
    /// which is informational only here; it does not (yet) gate the breakout alert.</summary>
    public decimal CvdSinceFormation { get; set; }
}

/// <summary>A pivot-breakout event: a bar closed fully through a zone. CvdAgrees and
/// InSessionWindow are carried separately so the caller can still draw/record the event
/// while only actually alerting when ShouldAlert is true -- the zone still draws
/// but the alert stays silent for a disagreeing or off-session breakout.</summary>
public sealed record BreakoutSignal(
    int BarIndex,
    DateTime TimeEt,
    BreakoutDirection Direction,
    Zone Zone,
    decimal ClosePrice,
    bool CvdAgrees,
    bool InSessionWindow)
{
    public bool ShouldAlert => CvdAgrees && InSessionWindow;
}

/// <summary>A flip-retest event: price came back and retested an already-broken zone from
/// its new, flipped role (old resistance now acting as support, or vice versa) -- BigBeluga's
/// "Flipped Retest" diamonds. No CVD condition, matching BigBeluga's own flip-retest logic.</summary>
public sealed record FlipRetestSignal(
    int BarIndex,
    DateTime TimeEt,
    Zone Zone,
    decimal Price,
    bool InSessionWindow)
{
    public bool ShouldAlert => InSessionWindow;
}

/// <summary>A hold-rejection event: price approached a STILL-ACTIVE zone from outside,
/// dipped into its near edge, and pulled back out without penetrating through -- BigBeluga's
/// "Hold Retest" circles. No CVD condition, matching BigBeluga's own logic for this signal.
/// Ported from BigBeluga's simple Hold Retest mechanic.</summary>
public sealed record HoldRejectionSignal(
    int BarIndex,
    DateTime TimeEt,
    Zone Zone,
    decimal Price,
    bool InSessionWindow)
{
    public bool ShouldAlert => InSessionWindow;
}
