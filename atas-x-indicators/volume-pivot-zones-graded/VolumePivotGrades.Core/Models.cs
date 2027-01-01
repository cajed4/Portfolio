namespace VolumePivotGrades.Core;

/// <summary>Volume traded at one price inside a bar. Delta = volume at ask minus volume at bid.</summary>
public readonly record struct PriceLevel(decimal Price, decimal Volume, decimal Delta);

/// <summary>One CLOSED bar. TimeEt = bar open time in US Eastern. Levels = footprint (null if unavailable).</summary>
public sealed record Bar(
    DateTime TimeEt,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    decimal Volume,
    decimal Delta,
    IReadOnlyList<PriceLevel>? Levels = null);

/// <summary>PivotBarOnly = BigBeluga (pivot bar volume &gt; mult x SMA).
/// Cluster3Bar = pivot bar + neighbours vs. the average before them.</summary>
public enum VolumeTest { PivotBarOnly, Cluster3Bar }

/// <summary>RealDelta = ATAS aggressive buy minus sell volume per bar. CandleDirection = BigBeluga's
/// proxy (whole bar volume counted as + on an up close, - on a down close).</summary>
public enum CvdSource { RealDelta, CandleDirection }

public enum ZoneSide { Resistance, Support }

public enum ZoneState
{
    /// <summary>Not touched since it formed.</summary>
    Fresh,
    /// <summary>Price came into the zone and closed back out on the original side at least once.</summary>
    Held,
    /// <summary>Closed through the far side; now acting from the other side (BigBeluga's flipped zone).</summary>
    Broken,
    /// <summary>Broke, then closed back through the whole zone the other way -- chopped both ways. Ended.</summary>
    Invalidated,
    /// <summary>Older than the zone lifetime. Ended.</summary>
    Expired,
}

public enum KeyLevelGroup { Asia, London, NewYork, Daily, Weekly, Monthly, Prev4H, TimeOpen, ValueArea }

/// <summary>A key level. Developing = still forming (current session/day high or low) -- drawn by a
/// levels indicator but never used for grading, because a pivot would trivially sit on the high it made.</summary>
public readonly record struct KeyLevel(string Name, decimal Price, KeyLevelGroup Group, bool Developing = false);

public sealed class PivotZone
{
    public required int Id { get; init; }
    public required ZoneSide Side { get; init; }
    public required int PivotBarIndex { get; init; }
    public required int ConfirmedBarIndex { get; init; }
    public required DateTime PivotTimeEt { get; init; }
    public required decimal Top { get; init; }
    public required decimal Bottom { get; init; }
    public required double RelVolume { get; init; }
    public required decimal PivotVolume { get; init; }
    public required IReadOnlyList<string> Confluences { get; init; }

    public decimal Height => Top - Bottom;

    /// <summary>BigBeluga-style CVD: running delta summed from the pivot bar onward.</summary>
    public decimal Cvd { get; set; }
    /// <summary>The CVD value at every bar from the pivot bar onward (drawn as the line inside the box).</summary>
    public List<decimal> CvdPath { get; } = new();

    public ZoneState State { get; set; } = ZoneState.Fresh;
    public bool IsLive => State is ZoneState.Fresh or ZoneState.Held or ZoneState.Broken;
    public int HoldCount { get; set; }
    public int FlipRetestCount { get; set; }
    public int BreakBar { get; set; } = -1;
    public int ClosesBeyond { get; set; }
    public int? EndBar { get; set; }

    /// <summary>How many other volume pivots formed in the same area (either before or after this one).</summary>
    public int StackCount { get; set; }

    // Grade
    public int VolumeScore { get; set; }
    public int ConfluenceScore { get; set; }
    public int StackScore { get; set; }
    public int CvdScore { get; set; }
    public int Score => VolumeScore + ConfluenceScore + StackScore + CvdScore;
    public char Grade { get; set; } = 'C';

    /// <summary>True if the CVD says the zone is being defended: sellers in control since a resistance
    /// pivot (CVD &lt; 0), buyers since a support pivot (CVD &gt; 0).</summary>
    public bool CvdDefended => Side == ZoneSide.Resistance ? Cvd < 0 : Cvd > 0;
}
