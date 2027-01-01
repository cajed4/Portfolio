namespace VolumePivotGrades.Core;

/// <summary>Which key levels exist and when the sessions run. Shared by the pivot grader (for
/// confluence) and the stand-alone key levels indicator. All times US Eastern.</summary>
public sealed class KeyLevelSettings
{
    public bool Asia { get; init; } = true;
    public TimeSpan AsiaStart { get; init; } = new(20, 0, 0);
    public TimeSpan AsiaEnd { get; init; } = new(2, 0, 0);

    public bool London { get; init; } = true;
    public TimeSpan LondonStart { get; init; } = new(2, 0, 0);
    public TimeSpan LondonEnd { get; init; } = new(8, 0, 0);

    public bool NewYork { get; init; } = true;
    public TimeSpan NewYorkStart { get; init; } = new(8, 0, 0);
    public TimeSpan NewYorkEnd { get; init; } = new(16, 0, 0);

    /// <summary>Daily open (18:00 CME open) + prior day high/low.</summary>
    public bool Daily { get; init; } = true;
    public bool Weekly { get; init; } = true;
    public bool Monthly { get; init; } = true;
    /// <summary>Prior completed 4-hour block high / mid / low (blocks aligned to the 18:00 open).</summary>
    public bool Prev4H { get; init; } = true;

    public bool TrueDayOpen { get; init; } = true;   // 00:00
    public bool Open0800 { get; init; } = true;
    public bool Open1000 { get; init; } = true;
    public bool Open1400 { get; init; } = true;
    public bool Open2000 { get; init; } = true;

    /// <summary>Developing + prior-day POC / VAH / VAL from the real footprint.</summary>
    public bool ValueArea { get; init; } = true;
    public double ValueAreaPct { get; init; } = 70.0;
}

/// <summary>Prior-period High/Low + current-period Open. Only trusted for periods seen from their first bar.</summary>
internal sealed class PeriodHlo
{
    private long? _key;
    private bool _currentFull;
    private decimal _h, _l, _o;

    public decimal? PrevHigh { get; private set; }
    public decimal? PrevLow { get; private set; }
    public decimal? Open => _currentFull ? _o : null;
    public decimal? CurHigh => _currentFull ? _h : null;
    public decimal? CurLow => _currentFull ? _l : null;
    public bool Rolled { get; private set; }

    public void Update(long key, Bar bar)
    {
        Rolled = false;
        if (_key != key)
        {
            if (_key is not null)
            {
                PrevHigh = _currentFull ? _h : null;
                PrevLow = _currentFull ? _l : null;
                Rolled = true;
            }
            _currentFull = _key is not null;
            _key = key;
            _h = bar.High; _l = bar.Low; _o = bar.Open;
            return;
        }
        _h = Math.Max(_h, bar.High);
        _l = Math.Min(_l, bar.Low);
    }
}

/// <summary>One trading session (may wrap past midnight). Open = current/most recent instance's open;
/// High/Low = last COMPLETED instance; developing high/low of the running instance kept separately.</summary>
internal sealed class SessionTracker
{
    private readonly TimeSpan _start, _end;
    private DateTime? _curKey;
    private bool _curFull;
    /// <summary>A session instance is only trusted if a bar outside the session was seen before it began
    /// (otherwise the chart started mid-session and its high/low/open are partial).</summary>
    private bool _seenOutside;
    private decimal _o, _h, _l;

    public SessionTracker(TimeSpan start, TimeSpan end) { _start = start; _end = end; }

    public decimal? Open { get; private set; }
    public decimal? LastHigh { get; private set; }
    public decimal? LastLow { get; private set; }
    public decimal? DevHigh { get; private set; }
    public decimal? DevLow { get; private set; }

    public bool Contains(TimeSpan tod) =>
        _start <= _end ? tod >= _start && tod < _end : tod >= _start || tod < _end;

    public void Update(Bar bar)
    {
        var tod = bar.TimeEt.TimeOfDay;
        var inside = Contains(tod);
        if (inside)
        {
            var date = _start <= _end || tod >= _start ? bar.TimeEt.Date : bar.TimeEt.Date.AddDays(-1);
            var key = date + _start;
            if (_curKey != key)
            {
                Complete();
                _curKey = key;
                _curFull = _seenOutside;
                _o = bar.Open; _h = bar.High; _l = bar.Low;
            }
            else
            {
                _h = Math.Max(_h, bar.High);
                _l = Math.Min(_l, bar.Low);
            }
            if (_curFull) { Open = _o; DevHigh = _h; DevLow = _l; }
        }
        else
        {
            _seenOutside = true;
            Complete();
        }
    }

    private void Complete()
    {
        if (_curKey is null) return;
        if (_curFull) { LastHigh = _h; LastLow = _l; }
        _curKey = null;
        DevHigh = null; DevLow = null;
    }
}

/// <summary>Tracks every key level on the user's list, bar by bar. CME trading day starts 18:00 ET.</summary>
public sealed class KeyLevelTracker
{
    private readonly KeyLevelSettings _s;
    private readonly SessionTracker _asia, _london, _ny;
    private readonly PeriodHlo _day = new(), _week = new(), _month = new(), _h4 = new();
    private readonly (string Name, TimeSpan T, bool On)[] _opens;
    private readonly decimal?[] _openVals;

    public KeyLevelTracker(KeyLevelSettings s)
    {
        _s = s;
        _asia = new SessionTracker(s.AsiaStart, s.AsiaEnd);
        _london = new SessionTracker(s.LondonStart, s.LondonEnd);
        _ny = new SessionTracker(s.NewYorkStart, s.NewYorkEnd);
        _opens = new[]
        {
            ("True Day Open", TimeSpan.Zero, s.TrueDayOpen),
            ("08:00 Open", new TimeSpan(8, 0, 0), s.Open0800),
            ("10:00 Open", new TimeSpan(10, 0, 0), s.Open1000),
            ("14:00 Open", new TimeSpan(14, 0, 0), s.Open1400),
            ("20:00 Open", new TimeSpan(20, 0, 0), s.Open2000),
        };
        _openVals = new decimal?[_opens.Length];
    }

    public static DateTime TradingDayOf(DateTime timeEt) => timeEt.AddHours(6).Date;
    public bool DayRolled => _day.Rolled;

    public void Update(Bar bar)
    {
        var td = TradingDayOf(bar.TimeEt);
        var dayNum = (long)(td - DateTime.MinValue).TotalDays;
        _day.Update(dayNum, bar);
        var monday = td.AddDays(-(((int)td.DayOfWeek + 6) % 7));
        _week.Update((long)(monday - DateTime.MinValue).TotalDays, bar);
        _month.Update(td.Year * 12L + td.Month, bar);
        _h4.Update(dayNum * 6 + (long)(bar.TimeEt.AddHours(6).TimeOfDay.TotalHours / 4), bar);

        _asia.Update(bar);
        _london.Update(bar);
        _ny.Update(bar);

        if (_day.Rolled) Array.Clear(_openVals);
        var tod = bar.TimeEt.TimeOfDay;
        var afterMidnight = bar.TimeEt.Date == td;
        for (var k = 0; k < _opens.Length; k++)
        {
            if (_openVals[k] is not null) continue;
            var t = _opens[k].T;
            // Times from 18:00 to midnight belong to the evening that starts the trading day.
            var eveningTime = t >= new TimeSpan(18, 0, 0);
            if (eveningTime ? !afterMidnight && tod >= t : afterMidnight && tod >= t)
                _openVals[k] = bar.Open;
        }
    }

    public void AppendLevels(List<KeyLevel> into, bool includeDeveloping)
    {
        void Add(bool on, decimal? p, string n, KeyLevelGroup g, bool dev = false)
        {
            if (on && p is { } v && (includeDeveloping || !dev)) into.Add(new KeyLevel(n, v, g, dev));
        }

        void Session(SessionTracker t, bool on, string n, KeyLevelGroup g)
        {
            Add(on, t.Open, n + " Open", g);
            Add(on, t.LastHigh, n + " High", g);
            Add(on, t.LastLow, n + " Low", g);
            Add(on, t.DevHigh, n + " High (dev)", g, true);
            Add(on, t.DevLow, n + " Low (dev)", g, true);
        }

        Session(_asia, _s.Asia, "Asia", KeyLevelGroup.Asia);
        Session(_london, _s.London, "London", KeyLevelGroup.London);
        Session(_ny, _s.NewYork, "NY", KeyLevelGroup.NewYork);

        Add(_s.Daily, _day.Open, "Daily Open", KeyLevelGroup.Daily);
        Add(_s.Daily, _day.PrevHigh, "PDH", KeyLevelGroup.Daily);
        Add(_s.Daily, _day.PrevLow, "PDL", KeyLevelGroup.Daily);
        Add(_s.Daily, _day.CurHigh, "Day High (dev)", KeyLevelGroup.Daily, true);
        Add(_s.Daily, _day.CurLow, "Day Low (dev)", KeyLevelGroup.Daily, true);
        Add(_s.Weekly, _week.Open, "Weekly Open", KeyLevelGroup.Weekly);
        Add(_s.Weekly, _week.PrevHigh, "PWH", KeyLevelGroup.Weekly);
        Add(_s.Weekly, _week.PrevLow, "PWL", KeyLevelGroup.Weekly);
        Add(_s.Monthly, _month.Open, "Monthly Open", KeyLevelGroup.Monthly);
        Add(_s.Monthly, _month.PrevHigh, "PMH", KeyLevelGroup.Monthly);
        Add(_s.Monthly, _month.PrevLow, "PML", KeyLevelGroup.Monthly);
        Add(_s.Prev4H, _h4.PrevHigh, "4H High", KeyLevelGroup.Prev4H);
        Add(_s.Prev4H, _h4.PrevHigh is { } hh && _h4.PrevLow is { } ll ? (hh + ll) / 2 : null, "4H Mid", KeyLevelGroup.Prev4H);
        Add(_s.Prev4H, _h4.PrevLow, "4H Low", KeyLevelGroup.Prev4H);

        for (var k = 0; k < _opens.Length; k++)
            Add(_opens[k].On, _openVals[k], _opens[k].Name, KeyLevelGroup.TimeOpen);
    }
}
