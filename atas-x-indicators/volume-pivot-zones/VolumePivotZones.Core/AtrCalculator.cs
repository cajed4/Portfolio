namespace VolumePivotZones.Core;

/// <summary>Wilder/RMA Average True Range -- the exact formula the Python version uses (its rma()):
/// no value until <c>length</c> bars exist, the first value is the plain mean of the first
/// <c>length</c> true ranges, then ATR = prev + (TR - prev) / length. The very first bar has no
/// prior close, so (like the Python version, which uses the bar's own close there) its TR is just
/// High-Low. Pivots whose bar has no ATR yet never qualify -- same as the Python version's
/// <c>~np.isnan(atr)</c> guard.</summary>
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

    /// <summary>Current ATR; 0 until <see cref="HasValue"/> is true.</summary>
    public decimal Current { get; private set; }

    public void Observe(decimal high, decimal low, decimal close)
    {
        var pc = _prevClose ?? close;
        var tr = Math.Max(high - low, Math.Max(Math.Abs(high - pc), Math.Abs(low - pc)));
        _prevClose = close;
        _count++;

        if (_count < _length)
        {
            _seedSum += tr;
            return;
        }

        if (_count == _length)
        {
            _seedSum += tr;
            Current = _seedSum / _length;
            return;
        }

        Current += (tr - Current) / _length;
    }
}
