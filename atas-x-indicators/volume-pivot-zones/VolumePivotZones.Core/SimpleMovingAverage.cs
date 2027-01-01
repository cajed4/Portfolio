namespace VolumePivotZones.Core;

/// <summary>Rolling simple moving average over a fixed bar count, matching pandas'
/// `Series.rolling(length).mean()` exactly: HasValue is false (NaN-equivalent) until the
/// window has `length` samples, and Current is self-inclusive (the just-observed value is
/// part of its own average) -- required for byte-for-byte parity with the Python version's
/// `vol_ok = v > vol_mult * pd.Series(v).rolling(vol_ma).mean().values`.</summary>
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
        if (_values.Count > _length)
            _sum -= _values.Dequeue();

        HasValue = _values.Count >= _length;
        Current = HasValue ? _sum / _length : 0m;
    }
}
