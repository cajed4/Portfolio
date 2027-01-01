namespace VolumePivotGrades.Core;

/// <summary>Developing day POC / VAH / VAL from the real traded volume at each price (ATAS footprint),
/// plus the prior day's final values. Without a footprint, each bar's volume is spread over its range.</summary>
public sealed class ValueAreaTracker
{
    private readonly double _pct;
    private readonly decimal _tick;
    private readonly SortedDictionary<decimal, decimal> _vol = new();
    private (decimal Poc, decimal Vah, decimal Val)? _cache;

    public ValueAreaTracker(double valueAreaPct, decimal tick)
    {
        _pct = valueAreaPct;
        _tick = tick > 0 ? tick : 0.25m;
    }

    public (decimal Poc, decimal Vah, decimal Val)? Prior { get; private set; }

    public void Update(Bar bar, bool dayRolled)
    {
        if (dayRolled)
        {
            Prior = Developing;
            _vol.Clear();
        }
        _cache = null;
        if (bar.Levels is { Count: > 0 } lv)
        {
            foreach (var l in lv) _vol[l.Price] = _vol.GetValueOrDefault(l.Price) + l.Volume;
            return;
        }
        var lo = Math.Floor(bar.Low / _tick) * _tick;
        var n = Math.Max(1, (int)Math.Round((bar.High - lo) / _tick) + 1);
        var per = bar.Volume / n;
        for (var k = 0; k < n; k++) _vol[lo + k * _tick] = _vol.GetValueOrDefault(lo + k * _tick) + per;
    }

    public (decimal Poc, decimal Vah, decimal Val)? Developing
    {
        get
        {
            if (_cache is not null || _vol.Count == 0) return _cache;
            var keys = _vol.Keys.ToArray();
            var vals = _vol.Values.ToArray();
            int n = vals.Length, poc = 0;
            decimal max = -1, total = 0;
            for (var i = 0; i < n; i++)
            {
                total += vals[i];
                if (vals[i] > max) { max = vals[i]; poc = i; }
            }
            var target = total * (decimal)_pct / 100m;
            var acc = vals[poc];
            int lo = poc, hi = poc;
            while (acc < target && (lo > 0 || hi < n - 1))
            {
                var down = lo > 0 ? vals[lo - 1] : -1m;
                var up = hi < n - 1 ? vals[hi + 1] : -1m;
                if (up >= down) { hi++; acc += up; } else { lo--; acc += down; }
            }
            return _cache = (keys[poc], keys[hi], keys[lo]);
        }
    }

    public void AppendLevels(List<KeyLevel> into)
    {
        if (Developing is { } d)
        {
            into.Add(new KeyLevel("POC", d.Poc, KeyLevelGroup.ValueArea));
            into.Add(new KeyLevel("VAH", d.Vah, KeyLevelGroup.ValueArea));
            into.Add(new KeyLevel("VAL", d.Val, KeyLevelGroup.ValueArea));
        }
        if (Prior is { } p)
        {
            into.Add(new KeyLevel("pPOC", p.Poc, KeyLevelGroup.ValueArea));
            into.Add(new KeyLevel("pVAH", p.Vah, KeyLevelGroup.ValueArea));
            into.Add(new KeyLevel("pVAL", p.Val, KeyLevelGroup.ValueArea));
        }
    }
}
