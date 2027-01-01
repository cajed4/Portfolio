using System.Diagnostics;
using System.Globalization;
using VolumePivotGrades.Core;

// Dependency-free test runner:  dotnet run            -> unit tests
//                               dotnet run -- <csv>   -> unit tests + grade summary over a 1-min CSV
var failures = 0;
var passed = 0;
void Check(bool cond, string name)
{
    if (cond) { passed++; return; }
    failures++;
    Console.WriteLine($"  FAIL: {name}");
}

GraderSettings Small(KeyLevelSettings? lv = null) => new()
{
    ResLen = 2, SupLen = 2, VolAvgLen = 2, AtrLen = 2, StackLookbackBars = 500, ZoneLifetimeBars = 500,
    Levels = lv ?? new KeyLevelSettings(),
};

// A swing high to ~110 with a high-volume pivot candle (body top 105).
IEnumerable<(decimal o, decimal h, decimal l, decimal c, decimal v, decimal d)> Peak(decimal peakDelta) => new[]
{
    (100m, 102m, 99.5m, 101.5m, 10m, 0m),
    (101.5m, 104m, 101m, 103.5m, 10m, 0m),
    (103.5m, 110m, 103m, 105m, 40m, peakDelta),
    (105m, 106m, 102m, 102.5m, 10m, -5m),
    (102.5m, 103m, 100m, 100.5m, 10m, -5m),
};
(decimal, decimal, decimal, decimal, decimal, decimal) Flat() => (100m, 100.5m, 99.5m, 100m, 10m, 0m);

List<Bar> Build(DateTime start, IEnumerable<(decimal o, decimal h, decimal l, decimal c, decimal v, decimal d)> rows) =>
    rows.Select((r, k) => new Bar(start.AddMinutes(k), r.o, r.h, r.l, r.c, r.v, r.d)).ToList();

var t0 = new DateTime(2026, 10, 4, 23, 50, 0);

Console.WriteLine("Zone placement + BigBeluga CVD");
{
    var rows = new List<(decimal, decimal, decimal, decimal, decimal, decimal)>();
    for (var k = 0; k < 6; k++) rows.Add(Flat());
    rows.AddRange(Peak(-20));
    for (var k = 0; k < 3; k++) rows.Add(Flat());
    var g = new PivotGrader(Small());
    foreach (var b in Build(t0, rows)) g.OnBarClose(b);
    var z = g.Zones.SingleOrDefault(z => z.Side == ZoneSide.Resistance);
    Check(z is not null, "one resistance zone placed");
    Check(z?.PivotBarIndex == 8 && z.ConfirmedBarIndex == 10, "pivot at the 110 bar, confirmed 2 bars later");
    Check(z?.Bottom == 105m && z.Top > 105m, "zone = body top 105 up by 1 ATR");
    Check(Math.Abs((z?.RelVolume ?? 0) - 1.6) < 1e-9, "pivot bar volume 40 vs SMA(10,40)=25 -> 1.6x");
    // CVD: pivot bar -20, then -5, -5 through confirmation, then 0s
    Check(z?.Cvd == -30m && z.CvdPath.Count == 3 + 3, $"CVD summed from pivot bar onward (got {z?.Cvd}, {z?.CvdPath.Count} pts)");
    Check(z?.CvdScore == 1, "negative CVD at resistance = defended (+1)");
    Check(z?.VolumeScore == 1, "1.6x volume = +1");
}

Console.WriteLine("Stacking + confluence -> grade");
{
    var rows = new List<(decimal, decimal, decimal, decimal, decimal, decimal)>();
    for (var k = 0; k < 10; k++) rows.Add(Flat());
    rows.Add((105.5m, 105.6m, 99.5m, 100m, 10m, 0m));      // 00:00 bar -> True Day Open = 105.5
    for (var k = 0; k < 6; k++) rows.Add(Flat());
    rows.AddRange(Peak(-20));
    for (var k = 0; k < 10; k++) rows.Add(Flat());
    rows.AddRange(Peak(-20));
    for (var k = 0; k < 3; k++) rows.Add(Flat());

    var lv = new KeyLevelSettings { ValueArea = false };
    var g = new PivotGrader(Small(lv));
    foreach (var b in Build(t0, rows)) g.OnBarClose(b);
    var res = g.Zones.Where(z => z.Side == ZoneSide.Resistance).ToList();
    Check(res.Count == 2, $"two resistance pivots at the same level (got {res.Count})");
    Check(res.All(z => z.StackCount == 1), "both get stacking credit (old one upgraded when the new one forms)");
    Check(res.All(z => z.Confluences.Contains("True Day Open")), "True Day Open 105.5 sits inside both zones");
    Check(res.All(z => z.Score == 4 && z.Grade == 'B'), $"score = vol 1 + confluence 1 + stack 1 + CVD 1 = 4 -> B (got {string.Join(",", res.Select(z => z.Score))})");
}

Console.WriteLine("Break, flip retest, invalidation");
{
    var rows = new List<(decimal, decimal, decimal, decimal, decimal, decimal)>();
    for (var k = 0; k < 6; k++) rows.Add(Flat());
    rows.AddRange(Peak(-20));
    var g = new PivotGrader(Small());
    foreach (var b in Build(t0, rows)) g.OnBarClose(b);
    var z = g.Zones.Single(z => z.Side == ZoneSide.Resistance);
    var t = t0.AddMinutes(rows.Count);
    g.OnBarClose(new Bar(t, 100.5m, 104m, 100m, 103m, 10, 0));          // probe toward zone, no touch
    g.OnBarClose(new Bar(t.AddMinutes(1), 103m, 105.5m, 102m, 104m, 10, 0)); // into zone, close below -> held
    Check(z.State == ZoneState.Held && z.HoldCount == 1, "wick into zone, close back below = Held");
    g.OnBarClose(new Bar(t.AddMinutes(2), 104m, 120m, 104m, 119m, 10, 5)); // close above top -> broken
    Check(z.State == ZoneState.Broken, "close above the top = Broken (flipped)");
    g.OnBarClose(new Bar(t.AddMinutes(3), 119m, 119.5m, z.Top - 0.25m, z.Top + 1m, 10, 0));
    Check(z.FlipRetestCount == 1, "dip into the top, close back above = flip retest");
    g.OnBarClose(new Bar(t.AddMinutes(4), z.Top, z.Top, 100m, 101m, 10, 0));
    Check(z.State == ZoneState.Invalidated && !z.IsLive, "closed back through the whole zone = Invalidated (chopped both ways)");
}

Console.WriteLine("Key levels: sessions, opens, prior day, 4H");
{
    var tr = new KeyLevelTracker(new KeyLevelSettings());
    var start = new DateTime(2026, 10, 4, 12, 0, 0); // starts mid-day so Monday is a fully seen day
    decimal asiaHigh = 0, londonHigh = 0, nyLow = decimal.MaxValue, day1High = 0;
    decimal? open2000 = null, londonOpen = null, tdo = null;
    for (var m = 0; m < 60 * 60; m += 30) // 30-min bars
    {
        var t = start.AddMinutes(m);
        var px = 1000m + (m % 997) / 10m;
        var bar = new Bar(t, px, px + 1, px - 1, px, 100, 0);
        var td = KeyLevelTracker.TradingDayOf(t);
        if (td == new DateTime(2026, 10, 6))
        {
            var tod = t.TimeOfDay;
            if (tod >= new TimeSpan(20, 0, 0) || tod < new TimeSpan(2, 0, 0)) asiaHigh = Math.Max(asiaHigh, px + 1);
            if (tod >= new TimeSpan(2, 0, 0) && tod < new TimeSpan(8, 0, 0)) londonHigh = Math.Max(londonHigh, px + 1);
            if (tod == new TimeSpan(20, 0, 0)) open2000 = px;
            if (tod == new TimeSpan(2, 0, 0)) londonOpen = px;
            if (tod == TimeSpan.Zero) tdo = px;
        }
        if (td == new DateTime(2026, 10, 5))
        {
            day1High = Math.Max(day1High, px + 1);
            var tod = t.TimeOfDay;
            if (tod >= new TimeSpan(8, 0, 0) && tod < new TimeSpan(16, 0, 0)) nyLow = Math.Min(nyLow, px - 1);
        }
        tr.Update(bar);
        if (t == new DateTime(2026, 10, 6, 9, 0, 0)) break; // stop inside Tuesday's NY session
    }
    var lv = new List<KeyLevel>();
    tr.AppendLevels(lv, includeDeveloping: true);
    decimal? P(string n) => lv.Where(k => k.Name == n).Select(k => (decimal?)k.Price).FirstOrDefault();
    Check(P("Asia High") == asiaHigh, $"Asia (20:00-02:00) high of the completed session (got {P("Asia High")} vs {asiaHigh})");
    Check(P("London High") == londonHigh, "London (02:00-08:00) high of the completed session");
    Check(P("London Open") == londonOpen, "London open = 02:00 open");
    Check(P("NY Low") == nyLow, "NY (08:00-16:00) low = Monday's completed session");
    Check(P("NY High (dev)") is not null, "Tuesday's NY session developing high is reported as developing");
    Check(P("20:00 Open") == open2000, "20:00 open belongs to the trading day that started at 18:00");
    Check(P("True Day Open") == tdo, "True Day Open = midnight open");
    Check(P("PDH") == day1High, "prior day high");
    Check(P("4H Mid") == (P("4H High") + P("4H Low")) / 2, "4H mid = halfway between prior 4H high and low");
    Check(!lv.Any(k => k.Name == "PWH"), "no prior-week level from a partial week");
    var grading = new List<KeyLevel>();
    tr.AppendLevels(grading, includeDeveloping: false);
    Check(!grading.Any(k => k.Developing), "grading never uses developing highs/lows");
}

Console.WriteLine("Key level history (segments for drawing)");
{
    var h = new KeyLevelHistory(new KeyLevelSettings { ValueArea = false });
    var start = new DateTime(2026, 10, 4, 12, 0, 0);
    for (var m = 0; m < 60 * 60; m += 30)
    {
        var t = start.AddMinutes(m);
        var px = 1000m + (m % 997) / 10m;
        h.OnBarClose(new Bar(t, px, px + 1, px - 1, px, 100, 0), includeDeveloping: true);
    }
    var pdh = h.Segments.Where(s => s.Name == "PDH").ToList();
    Check(pdh.Count >= 1 && pdh[^1].EndBar is null, "current PDH segment is open-ended");
    Check(h.Segments.Count(s => s.Name == "NY High (dev)" && s.EndBar is null) <= 1, "developing high is one segment that follows price");
    var asiaOpens = h.Segments.Where(s => s.Name == "Asia Open").ToList();
    Check(asiaOpens.Count >= 2 && asiaOpens[^2].EndBar is not null, "previous day's Asia open kept as its own closed segment");
}

Console.WriteLine("Value area from footprint");
{
    var va = new ValueAreaTracker(70, 0.25m);
    va.Update(new Bar(t0, 101, 103, 100, 102, 85, 0, new List<PriceLevel> { new(100, 10, 0), new(101, 50, 0), new(102, 20, 0), new(103, 5, 0) }), false);
    var d = va.Developing;
    Check(d is { Poc: 101m, Vah: 102m, Val: 101m }, $"POC 101 / VAH 102 / VAL 101 (got {d})");
}

Console.WriteLine($"\n{passed} passed, {failures} failed");

// ---------------------------------------------------------------------------------------
// Optional: grade summary over a CSV (1-minute bars)
foreach (var path in args)
{
    var hasDelta = File.ReadLines(path).First().Contains(';');
    var g = new PivotGrader(new GraderSettings
    {
        CvdSource = hasDelta ? CvdSource.RealDelta : CvdSource.CandleDirection,
    });
    var sw = Stopwatch.StartNew();
    var n = 0;
    foreach (var bar in ReadCsv(path)) { g.OnBarClose(bar); n++; }
    Console.WriteLine($"\n[{Path.GetFileName(path)}] {n:N0} bars in {sw.ElapsedMilliseconds:N0} ms, CVD source {(hasDelta ? "real delta" : "candle direction")}");
    var zs = g.Zones;
    foreach (var grp in zs.GroupBy(z => z.Grade).OrderBy(x => x.Key))
        Console.WriteLine($"  grade {grp.Key}: {grp.Count()} zones (of last {zs.Count})");
}

return failures == 0 ? 0 : 1;

static IEnumerable<Bar> ReadCsv(string path)
{
    TimeZoneInfo et;
    try { et = TimeZoneInfo.FindSystemTimeZoneById("America/New_York"); }
    catch { et = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
    using var r = new StreamReader(path);
    var header = r.ReadLine() ?? "";
    var atas = header.Contains(';');
    var ci = CultureInfo.InvariantCulture;
    string? line;
    while ((line = r.ReadLine()) is not null)
    {
        var f = line.Split(atas ? ';' : ',');
        if (f.Length < 6) continue;
        var t = DateTime.Parse(f[0], ci);
        if (atas) t = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(t, DateTimeKind.Utc), et);
        yield return new Bar(t, decimal.Parse(f[1], ci), decimal.Parse(f[2], ci), decimal.Parse(f[3], ci),
            decimal.Parse(f[4], ci), decimal.Parse(f[5], NumberStyles.Float, ci), atas && f.Length > 7 ? decimal.Parse(f[7], ci) : 0m);
    }
}
