namespace VolumePivotGrades.Core;

/// <summary>One drawn stretch of a key level: the price it held from StartBar to EndBar (null = still current).</summary>
public sealed class LevelSegment
{
    public required string Name { get; init; }
    public required KeyLevelGroup Group { get; init; }
    public required bool Developing { get; init; }
    public required int StartBar { get; init; }
    public decimal Price { get; set; }
    public int? EndBar { get; set; }
}

/// <summary>Turns the bar-by-bar key levels into line segments for drawing: a level that changes (new day,
/// new session...) ends its old segment and starts a new one, so past days keep their own levels on the
/// chart. A developing high/low keeps one segment whose price follows the running extreme.</summary>
public sealed class KeyLevelHistory
{
    private readonly KeyLevelTracker _tracker;
    private readonly Dictionary<string, LevelSegment> _current = new();
    private readonly List<LevelSegment> _all = new();
    private readonly int _maxSegments;
    private int _bars;

    public KeyLevelHistory(KeyLevelSettings settings, int maxSegments = 4000)
    {
        _tracker = new KeyLevelTracker(settings);
        _maxSegments = maxSegments;
    }

    public IReadOnlyList<LevelSegment> Segments => _all;
    public IEnumerable<LevelSegment> Current => _current.Values;

    public void OnBarClose(Bar bar, bool includeDeveloping)
    {
        var i = _bars++;
        _tracker.Update(bar);
        var levels = new List<KeyLevel>(40);
        _tracker.AppendLevels(levels, includeDeveloping);

        var seen = new HashSet<string>();
        foreach (var lv in levels)
        {
            seen.Add(lv.Name);
            if (_current.TryGetValue(lv.Name, out var seg))
            {
                if (seg.Price == lv.Price) { seg.EndBar = null; continue; }
                if (lv.Developing) { seg.Price = lv.Price; continue; }
                seg.EndBar = i - 1;
            }
            var ns = new LevelSegment { Name = lv.Name, Group = lv.Group, Developing = lv.Developing, StartBar = i, Price = lv.Price };
            _current[lv.Name] = ns;
            _all.Add(ns);
        }

        foreach (var name in _current.Keys.Where(n => !seen.Contains(n)).ToList())
        {
            _current[name].EndBar = i - 1;
            _current.Remove(name);
        }

        if (_all.Count > _maxSegments)
            _all.RemoveRange(0, _all.Count - _maxSegments);
    }
}
