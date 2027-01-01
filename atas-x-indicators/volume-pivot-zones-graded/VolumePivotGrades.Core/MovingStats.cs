namespace VolumePivotGrades.Core;

/// <summary>Rolling SMA, self-inclusive (Pine ta.sma / pandas rolling().mean()); no value until full.</summary>
public sealed class SimpleMovingAverage
{
    private readonly int _length;
    private readonly Queue<decimal> _values = new();
    private decimal _sum;

    public SimpleMovingAverage(int length)
    {
        if (length <= 0) throw new ArgumentOutOfRangeException(nameof(length));
        _length = length;
    }

    public decimal Current { get; private set; }
    public bool HasValue { get; private set; }

    public void Observe(decimal value)
    {
        _values.Enqueue(value);
        _sum += value;
        if (_values.Count > _length) _sum -= _values.Dequeue();
        HasValue = _values.Count >= _length;
        Current = HasValue ? _sum / _length : 0m;
    }
}

/// <summary>Wilder ATR, identical to Pine ta.atr: RMA of true range seeded with the SMA of the
/// first <c>length</c> TRs; the first bar's TR is High-Low.</summary>
public sealed class AtrCalculator
{
    private readonly int _length;
    private decimal? _prevClose;
    private decimal _seedSum;
    private int _count;

    public AtrCalculator(int length)
    {
        if (length <= 0) throw new ArgumentOutOfRangeException(nameof(length));
        _length = length;
    }

    public bool HasValue => _count >= _length;
    public decimal Current { get; private set; }

    public void Observe(decimal high, decimal low, decimal close)
    {
        var tr = _prevClose is { } pc
            ? Math.Max(high - low, Math.Max(Math.Abs(high - pc), Math.Abs(low - pc)))
            : high - low;
        _prevClose = close;
        _count++;
        if (_count < _length) { _seedSum += tr; return; }
        if (_count == _length) { _seedSum += tr; Current = _seedSum / _length; return; }
        Current += (tr - Current) / _length;
    }
}
