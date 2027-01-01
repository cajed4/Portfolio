// Market Read — piece 1 tests. Dependency-free runner:
//   dotnet run                 -> unit tests
//   dotnet run -- <csv file>   -> unit tests + replay a 1-minute CSV through the data foundation
// CSV formats it reads:
//   backtest data     "timestamp ET,open,high,low,close,volume,..."   (ET, bar-close labels: shifted back 1 minute)
//   CsvExporterCVD    "DateTime;Open;High;Low;Close;Volume;Ticks;Delta" (UTC)
//   cvd_accumulated   "ts,open,high,low,close,volume,ticks,delta"       (ET)

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MarketRead.Core;

int failures = 0, passed = 0;
void Check(bool condition, string test_name)
{
    if (condition) { passed++; return; }
    failures++;
    Console.WriteLine($"  FAIL: {test_name}");
}

TimeZoneInfo eastern_zone = null;
foreach (var zone_id in new[] { "America/New_York", "Eastern Standard Time" })
{
    try { eastern_zone = TimeZoneInfo.FindSystemTimeZoneById(zone_id); break; } catch { }
}
DateTime Et_To_Utc(DateTime time_et) => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(time_et, DateTimeKind.Unspecified), eastern_zone);

Input_Bar One_Minute_Bar(DateTime time_et, decimal open, decimal high, decimal low, decimal close, decimal volume, decimal delta = 0, List<Price_Level_Volume> price_levels = null)
{
    var time_utc = Et_To_Utc(time_et);
    return new Input_Bar
    {
        Time_Utc = time_utc, End_Time_Utc = time_utc.AddMinutes(1),
        Open = open, High = high, Low = low, Close = close, Volume = volume, Delta = delta,
        Price_Levels = price_levels ?? new List<Price_Level_Volume>(),
    };
}

// =========================================================================================
Console.WriteLine("Clock");
{
    var sunday_evening = new DateTime(2026, 11, 1, 18, 30, 0);   // Sunday
    Check(Market_Clock.Globex_Day_Of(sunday_evening) == new DateTime(2026, 11, 2), "Sunday 18:30 ET belongs to Monday's Globex day");
    Check(Market_Clock.Week_Of(sunday_evening) == new DateTime(2026, 11, 2), "Sunday 18:30 ET opens the week of Monday Nov 2");
    Check(Market_Clock.Week_Of(new DateTime(2026, 11, 6, 16, 0, 0)) == new DateTime(2026, 11, 2), "Friday afternoon is the same week");
    Check(Market_Clock.Phase_Of(new DateTime(2026, 11, 5, 18, 0, 0)) == Session_Phase.Asia, "18:00 = Asia");
    Check(Market_Clock.Phase_Of(new DateTime(2026, 11, 5, 1, 59, 0)) == Session_Phase.Asia, "01:59 = Asia");
    Check(Market_Clock.Phase_Of(new DateTime(2026, 11, 5, 2, 0, 0)) == Session_Phase.London, "02:00 = London");
    Check(Market_Clock.Phase_Of(new DateTime(2026, 11, 5, 7, 30, 0)) == Session_Phase.Premarket, "07:30 = Premarket");
    Check(Market_Clock.Phase_Of(new DateTime(2026, 11, 5, 9, 30, 0)) == Session_Phase.New_York, "09:30 = New York");
    Check(Market_Clock.Five_Minute_Slot_Of(new DateTime(2026, 11, 5, 18, 0, 0)) == 0, "18:00 is slot 0");
    Check(Market_Clock.Five_Minute_Slot_Of(new DateTime(2026, 11, 5, 19, 7, 0)) == 13, "19:07 is slot 13");
    Check(Market_Clock.Five_Minute_Slot_Of(new DateTime(2026, 11, 6, 9, 30, 0)) == 186, "09:30 is slot 186 (15.5 h in)");
    Check(Market_Clock.Four_Hour_Block_Of(new DateTime(2026, 11, 6, 3, 15, 0)) == new DateTime(2026, 11, 6, 2, 0, 0), "03:15 is in the 02:00 4H block");
    Check(Market_Clock.Four_Hour_Block_Of(new DateTime(2026, 11, 5, 23, 0, 0)) == new DateTime(2026, 11, 5, 22, 0, 0), "23:00 is in the 22:00 4H block");

    var clock = new Market_Clock(-5);
    Check(clock.To_Eastern(new DateTime(2026, 11, 6, 14, 30, 0)) == new DateTime(2026, 11, 6, 9, 30, 0), "14:30 UTC = 09:30 ET after the DST change (EST)");
    Check(clock.To_Eastern(new DateTime(2026, 10, 30, 13, 30, 0)) == new DateTime(2026, 10, 30, 9, 30, 0), "13:30 UTC = 09:30 ET before the DST change (EDT)");
    Check(!clock.Using_Fallback_Offset, "time zone found (no fallback offset)");
}

Console.WriteLine("Value area");
{
    var profile = new Volume_Profile(Profile_Kind.Session, DateTime.MinValue, DateTime.MaxValue, 70, 0.25m);
    // volume at 100.00 .. 101.00: 10, 20, 50, 15, 5  (total 100, VA target 70)
    var rows = new[] { (100.00m, 10m), (100.25m, 20m), (100.50m, 50m), (100.75m, 15m), (101.00m, 5m) };
    profile.Add_Bar(new Input_Bar { Open = 100, High = 101, Low = 100, Close = 100.5m, Volume = 100,
        Price_Levels = rows.Select(r => new Price_Level_Volume { Price = r.Item1, Volume = r.Item2 }).ToList() });
    Check(profile.Poc == 100.50m, "POC = 100.50 (50 contracts)");
    Check(profile.Vah == 100.50m && profile.Val == 100.25m, "VA: 50 + 20 below = 70 → VAL 100.25, VAH 100.50");
    Check(profile.High == 101m && profile.Low == 100m, "profile high / low");

    var no_footprint = new Volume_Profile(Profile_Kind.Session, DateTime.MinValue, DateTime.MaxValue, 70, 0.25m);
    no_footprint.Add_Bar(new Input_Bar { Open = 100, High = 101, Low = 100, Close = 101, Volume = 50 });
    Check(no_footprint.Price_Row_Count == 5, "no footprint: volume spread over the 5 ticks of the range");

    var first = new Volume_Profile(Profile_Kind.One_Hour, DateTime.MinValue, DateTime.MaxValue, 70, 0.25m);
    var second = new Volume_Profile(Profile_Kind.One_Hour, DateTime.MinValue, DateTime.MaxValue, 70, 0.25m);
    first.Add_Bar(new Input_Bar { High = 110, Low = 100, Volume = 41, Price_Levels = Enumerable.Range(0, 41).Select(k => new Price_Level_Volume { Price = 100 + k * 0.25m, Volume = 1 }).ToList() });
    second.Add_Bar(new Input_Bar { High = 115, Low = 105, Volume = 41, Price_Levels = Enumerable.Range(0, 41).Select(k => new Price_Level_Volume { Price = 105 + k * 0.25m, Volume = 1 }).ToList() });
    decimal overlap = Volume_Profile.Value_Area_Overlap(first, second);
    Check(Math.Abs(overlap - 2m / 7m) < 0.001m, $"VA 100–107 vs 105–112 (flat profiles, POC at the first row) overlap 2 of 7 points (got {overlap:0.00})");
}

Console.WriteLine("5-minute bars, opens, CVD");
{
    var foundation = new Market_Data_Foundation(new Market_Read_Settings());
    var start = new DateTime(2026, 11, 4, 18, 0, 0);   // Wednesday 18:00 → Thursday Nov 5 Globex day
    var closed_bars = new List<Five_Minute_Bar>();
    for (int minute = 0; minute < 10; minute++)
    {
        decimal price = 100 + minute;
        var result = foundation.Add_Closed_Bar(One_Minute_Bar(start.AddMinutes(minute), price, price + 2, price - 1, price + 1, 10, delta: 3));
        if (result.Closed_Five_Minute_Bar != null) closed_bars.Add(result.Closed_Five_Minute_Bar);
        if (minute == 0) Check(result.Started_New_Globex_Day && result.Started_New_Week, "first bar starts a Globex day and a week");
    }
    Check(closed_bars.Count == 2, "ten 1-minute bars make two closed 5-minute bars");
    var first_bar = closed_bars[0];
    Check(first_bar.Open == 100 && first_bar.High == 106 && first_bar.Low == 99 && first_bar.Close == 105, "first 5m bar OHLC = 100 / 106 / 99 / 105");
    Check(first_bar.Volume == 50 && first_bar.Delta == 15, "first 5m bar volume 50, delta 15");
    Check(first_bar.Slot_Index == 0 && first_bar.Phase == Session_Phase.Asia, "slot 0, Asia");
    Check(first_bar.Globex_Day == new DateTime(2026, 11, 5), "Globex day = Thursday Nov 5");
    Check(closed_bars[1].Session_Cvd_At_Close == 30, "session CVD at the second close = 10 bars × 3");
    Check(foundation.Opens_Today.TryGetValue("Globex open", out var globex_open) && globex_open == 100, "Globex open = first bar's open");
    Check(first_bar.Bars_In_60_Minute_Window == 1 && first_bar.Efficiency_60_Minutes == -1, "efficiency not computed with 1 bar in the window");

    // run to 20:01 for the Asia open and the hour CVD reset
    for (int minute = 10; minute <= 121; minute++)
        foundation.Add_Closed_Bar(One_Minute_Bar(start.AddMinutes(minute), 110, 111, 109, 110, 10, delta: 1));
    Check(foundation.Opens_Today.ContainsKey("Asia open") && foundation.Opens_Today["Asia open"] == 110, "Asia open captured at 20:00");
    Check(foundation.Hour_Cvd == 2, "hour CVD restarted at 20:00 (two bars of +1)");
    Check(foundation.Session_Cvd == 30 + 112, "session CVD keeps running");
    Check(foundation.Completed_Hour_Profiles.Count == 2, "18:00 and 19:00 hours completed");
    Check(foundation.Developing_Hour_Profile.Start_Et == new DateTime(2026, 11, 4, 20, 0, 0), "20:00 hour developing");
    var last = foundation.Last_Five_Minute_Bar;
    Check(last.Bars_In_60_Minute_Window == 12 && last.Efficiency_60_Minutes >= 0, "60-minute window full → efficiency computed");
    Check(foundation.Has_Completed_Four_Hour_Range == false, "no completed 4H block yet (18:00 block runs to 22:00)");
}

Console.WriteLine("Day roll, prior day, 4H mid, Asia range, levels");
{
    var foundation = new Market_Data_Foundation(new Market_Read_Settings());
    var start = new DateTime(2026, 11, 3, 18, 0, 0);   // Globex day Wed Nov 4
    // full day 18:00 → 16:59: Asia trades 100–110, rest trades 120–130
    for (var time = start; time < start.AddHours(23); time = time.AddMinutes(1))
    {
        bool is_asia = Market_Clock.Phase_Of(time) == Session_Phase.Asia;
        decimal base_price = is_asia ? 105 : 125;
        foundation.Add_Closed_Bar(One_Minute_Bar(time, base_price, base_price + 5, base_price - 5, base_price, 10));
    }
    // next day starts
    foundation.Add_Closed_Bar(One_Minute_Bar(new DateTime(2026, 11, 4, 18, 0, 0), 126, 127, 125, 126, 10));
    Check(foundation.Prior_Day_Profile != null && foundation.Prior_Day_Profile.High == 130 && foundation.Prior_Day_Profile.Low == 100, "prior day high 130 / low 100");
    Check(foundation.Session_Profile.High == 127 && foundation.Session_Profile.Low == 125, "new session started fresh");
    Check(foundation.Opens_Today.Count == 1, "opens reset for the new day (only Globex open so far)");
    Check(foundation.Has_Completed_Four_Hour_Range && foundation.Last_Four_Hour_Start_Et == new DateTime(2026, 11, 4, 14, 0, 0), "last completed 4H block = 14:00");
    Check(foundation.Last_Four_Hour_Midpoint == 125, "4H mid = (130 + 120) / 2 = 125");
    Check(foundation.Globex_Days_Seen == 2, "two Globex days seen");

    // move out of Asia so the Asia range shows as its own levels
    var day_two = new DateTime(2026, 11, 4, 18, 1, 0);
    for (var time = day_two; time < new DateTime(2026, 11, 5, 2, 30, 0); time = time.AddMinutes(1))
        foundation.Add_Closed_Bar(One_Minute_Bar(time, 126, 128, 124, 126, 10));
    var levels = foundation.Build_Levels(DateTime.UtcNow);
    Check(levels.Any(l => l.Name == "Asia high" && l.Price == 128) && levels.Any(l => l.Name == "Asia low" && l.Price == 124), "Asia high 128 / low 124 listed after Asia");
    Check(levels.Any(l => l.Name == "PD high" && l.Price == 130), "PD high listed");
    Check(levels.Any(l => l.Name == "PD POC") && levels.Any(l => l.Name == "Session VAH") && levels.Any(l => l.Name == "Weekly POC"), "PD / session / weekly value listed");
    Check(levels.Count(l => l.Group == "1H") == 9, "three completed 1H profiles × POC / VAH / VAL");
    Check(levels.Any(l => l.Name == "London open" && l.Price == 126), "London open captured at 02:00");
    Check(levels.Any(l => l.Name == "Weekly open"), "weekly open listed");
    Check(levels.All(l => l.Price % 0.25m == 0), "every level on a tick");
}

Console.WriteLine("Same-time baselines (ATR ratio, relative volume)");
{
    var foundation = new Market_Data_Foundation(new Market_Read_Settings { Same_Time_Median_Minimum_Sessions = 5 });
    Five_Minute_Bar last_test_bar = null;
    // 7 weekdays with one 5-minute bar at 20:00–20:04: volume 100 each day, then 300 on the last day
    var day_starts = new List<DateTime>();
    for (var day = new DateTime(2026, 10, 19, 18, 0, 0); day_starts.Count < 7; day = day.AddDays(1))
        if (day.DayOfWeek != DayOfWeek.Friday && day.DayOfWeek != DayOfWeek.Saturday) day_starts.Add(day);
    for (int day_number = 0; day_number < day_starts.Count; day_number++)
    {
        decimal volume_per_minute = day_number == 6 ? 60 : 20;
        for (int minute = 0; minute < 5; minute++)
        {
            var result = foundation.Add_Closed_Bar(One_Minute_Bar(day_starts[day_number].AddHours(2).AddMinutes(minute), 100, 102, 98, 100, volume_per_minute));
            if (result.Closed_Five_Minute_Bar != null) last_test_bar = result.Closed_Five_Minute_Bar;
        }
        if (day_number == 3) Check(last_test_bar.Relative_Volume == 0 && last_test_bar.Volatility == Volatility_Tag.Unknown, "no baseline before 5 earlier sessions");
    }
    Check(last_test_bar.Same_Time_Median_Volume == 100, "same-slot median volume = 100");
    Check(last_test_bar.Relative_Volume == 3, "relative volume = 300 / 100 = 3");
    Check(last_test_bar.Volatility != Volatility_Tag.Unknown, "volatility tag set once the baseline exists");
}

Console.WriteLine("Adaptive big-trade size");
{
    var settings = new Market_Read_Settings { Baseline_Sessions = 10 };
    var baseline = new Trade_Size_Baseline(settings);
    var first_day = new DateTime(2026, 10, 1);
    for (int day_number = 0; day_number < 10; day_number++)
    {
        var day = first_day.AddDays(day_number);
        for (int k = 0; k < 98; k++) baseline.Add_Trade(day, Session_Phase.Asia, 1);
        baseline.Add_Trade(day, Session_Phase.Asia, 12);
        baseline.Add_Trade(day, Session_Phase.Asia, 40);
    }
    var before_ten = baseline.Big_Trade_Size_For(first_day.AddDays(9), Session_Phase.Asia);
    Check(!before_ten.is_adaptive && before_ten.size == 15 && before_ten.sessions_used == 9, "9 earlier sessions → fixed Asia fallback 15");
    var after_ten = baseline.Big_Trade_Size_For(first_day.AddDays(10), Session_Phase.Asia);
    Check(after_ten.is_adaptive && after_ten.size == 12, $"10 sessions → 99th percentile = 12 (got {after_ten.size})");
    var new_york = baseline.Big_Trade_Size_For(first_day.AddDays(10), Session_Phase.New_York);
    Check(!new_york.is_adaptive && new_york.size == 50, "New York has its own history (none yet) → fallback 50");
    baseline.Resize_Trade(first_day.AddDays(9), Session_Phase.Asia, 1, 30);
    Check(baseline.Big_Trade_Size_For(first_day.AddDays(10), Session_Phase.Asia).size == 30, "a live trade that grew from 1 to 30 moves buckets (cache cleared) → 99th becomes 30");

    var counts = new SortedDictionary<int, long> { { 1, 90 }, { 5, 9 }, { 20, 1 } };
    Check(Trade_Size_Baseline.Histogram_Percentile(counts, 99) == 5, "nearest-rank 99th of 90×1, 9×5, 1×20 = 5");
    Check(Trade_Size_Baseline.Histogram_Percentile(counts, 100) == 20, "100th = the biggest trade");
}

Console.WriteLine("Efficiency cutoffs per phase");
{
    var settings = new Market_Read_Settings { Baseline_Sessions = 2 };
    var foundation = new Market_Data_Foundation(settings);
    var (chop_cutoff, trend_cutoff, is_adaptive, sessions_used) = foundation.Efficiency_Cutoffs(Session_Phase.Asia, new DateTime(2026, 11, 5));
    Check(!is_adaptive && chop_cutoff == 0.20m && trend_cutoff == 0.45m && sessions_used == 0, "fixed 0.20 / 0.45 before any history");

    var straight_up = Enumerable.Range(0, 12).Select(k => new Five_Minute_Bar { Open = 100 + k, Close = 101 + k }).ToList();
    Check(Market_Data_Foundation.Efficiency_Of(straight_up) == 1m, "straight line up = efficiency 1");
    var zigzag = Enumerable.Range(0, 12).Select(k => new Five_Minute_Bar { Open = k % 2 == 0 ? 100 : 105, Close = k % 2 == 0 ? 105 : 100 }).ToList();
    Check(Market_Data_Foundation.Efficiency_Of(zigzag) == 0m, "zigzag back to the start = efficiency 0");

    // two Asia sessions of a slow grind give an adaptive cutoff on the third day
    var day_starts = new[] { new DateTime(2026, 11, 2, 18, 0, 0), new DateTime(2026, 11, 3, 18, 0, 0) };
    foreach (var day_start in day_starts)
        for (int minute = 0; minute < 120; minute++)
        {
            decimal price = 100 + (minute % 10 < 7 ? minute : -minute) * 0.25m;
            foundation.Add_Closed_Bar(One_Minute_Bar(day_start.AddMinutes(minute), price, price + 1, price - 1, price + 0.25m, 10));
        }
    var adaptive = foundation.Efficiency_Cutoffs(Session_Phase.Asia, new DateTime(2026, 11, 5));
    Check(adaptive.is_adaptive && adaptive.sessions_used == 2, "adaptive once the phase has its own sessions");
    Check(adaptive.chop_below <= adaptive.trend_above, "30th percentile ≤ 70th percentile");
}

Console.WriteLine("Stacked imbalances");
{
    var levels = new List<Price_Level_Volume>
    {
        new Price_Level_Volume { Price = 100.00m, Bid = 10, Ask = 2 },
        new Price_Level_Volume { Price = 100.25m, Bid = 3, Ask = 40 },   // ask 40 vs bid below 10 → 4x
        new Price_Level_Volume { Price = 100.50m, Bid = 2, Ask = 30 },   // 30 vs 3 → 10x
        new Price_Level_Volume { Price = 100.75m, Bid = 1, Ask = 25 },   // 25 vs 2 → 12x
        new Price_Level_Volume { Price = 101.00m, Bid = 9, Ask = 2 },    // 2 vs 1 → not (below minimum)
    };
    var stacks = Footprint_Tools.Find_Stacked_Imbalances(levels, 0.25m, 3m, 5m, 3, DateTime.MinValue);
    Check(stacks.Count(s => s.Direction == 1) == 1, "one buying stack");
    var buying_stack = stacks.FirstOrDefault(s => s.Direction == 1);
    Check(buying_stack != null && buying_stack.Low_Price == 100.25m && buying_stack.High_Price == 100.75m && buying_stack.Rows == 3, "buying stack 100.25–100.75, 3 rows");
    Check(stacks.Count(s => s.Direction == -1) == 0, "no selling stack (101.00 bid 9 vs ask above 0 is one row only)");

    var foundation = new Market_Data_Foundation(new Market_Read_Settings());
    var result = foundation.Add_Closed_Bar(One_Minute_Bar(new DateTime(2026, 11, 5, 10, 0, 0), 100, 101, 100, 100.75m, 124, 0, levels));
    Check(result.Stacked_Imbalances.Count == 1 && foundation.Recent_Stacked_Imbalances.Count == 1, "foundation finds and remembers the stack");
}

Console.WriteLine("Gamma");
{
    var snapshot = new Gex_Snapshot();
    bool parsed = snapshot.Read_From_Json("{\"zero_gamma\": 610.5, \"major_pos_vol\": 620, \"major_neg_vol\": \"600\", \"spot\": 612.0}", new DateTime(2026, 11, 5, 15, 0, 0));
    Check(parsed && snapshot.Zero_Gamma == 610.5m && snapshot.Call_Wall_Volume == 620 && snapshot.Put_Wall_Volume == 600, "parses numbers and numeric strings");
    Check(Gexbot_Feed.Ratio_To_Chart(snapshot, 25000m) > 40m, "QQQ prices convert to NQ prices by spot ratio");
    var same_price = new Gex_Snapshot { Spot = 25000 };
    Check(Gexbot_Feed.Ratio_To_Chart(same_price, 25010m) == 1m, "NQ_NDX already in chart prices → ratio 1");
    var feed = new Gexbot_Feed();
    Check(feed.Levels_For(DateTime.UtcNow, 25000, DateTime.UtcNow).Count == 0, "no gamma levels while the feed isn't running");

    var foundation = new Market_Data_Foundation(new Market_Read_Settings { Manual_Call_Wall = 25100, Manual_Gamma_Flip = 24950.1m });
    foundation.Add_Closed_Bar(One_Minute_Bar(new DateTime(2026, 11, 5, 10, 0, 0), 25000, 25001, 24999, 25000, 10));
    var levels = foundation.Build_Levels(DateTime.UtcNow);
    Check(levels.Any(l => l.Name == "Manual call wall" && l.Is_Gamma_Wall), "manual call wall is a gamma wall level");
    Check(levels.Any(l => l.Name == "Manual gamma flip" && l.Price == 24950m), "manual flip rounded to tick");
    Check(foundation.Effective_Gamma_Flip(DateTime.UtcNow) == 24950.1m, "effective flip falls back to the manual value");
}


// =========================================================================================
// PIECE 2: HVN / LVN, location, points of interest
Console.WriteLine("HVN / LVN zones");
{
    var settings = new Market_Read_Settings { Node_Smoothing_Ticks = 2, Node_Minimum_Ticks = 4 };
    var profile = new Volume_Profile(Profile_Kind.Session, DateTime.MinValue, DateTime.MaxValue, 70, 0.25m);
    var rows = new List<Price_Level_Volume>();
    for (decimal price = 100; price <= 120; price += 0.25m)
    {
        decimal volume = price < 105 ? 50 : price < 110 ? 2 : price < 115 ? 50 : 10;
        rows.Add(new Price_Level_Volume { Price = price, Volume = volume });
    }
    profile.Add_Bar(new Input_Bar { High = 120, Low = 100, Volume = rows.Sum(r => r.Volume), Price_Levels = rows });
    var nodes = Value_Nodes.Find_Nodes(profile, settings);
    var hvns = nodes.Where(n => n.Kind == Node_Kind.Hvn).ToList();
    var lvns = nodes.Where(n => n.Kind == Node_Kind.Lvn).ToList();
    Check(hvns.Count == 2, $"two HVNs (got {hvns.Count})");
    Check(hvns.Count == 2 && hvns[0].Low == 100 && hvns[0].High >= 104.5m && hvns[1].Low <= 110.25m && hvns[1].High >= 114.5m, "HVNs cover 100–105 and 110–115 (to within the smoothing)");
    Check(lvns.Count == 1 && lvns[0].Low >= 105m && lvns[0].High <= 110m, "one LVN inside the thin 105–110 gap");
    Check(nodes.All(n => n.Low % 0.25m == 0 && n.High % 0.25m == 0), "node edges on ticks");

    var slower = new List<Volume_Node> { new Volume_Node { Kind = Node_Kind.Hvn, Profile = Profile_Kind.Weekly, Low = 101, High = 104 } };
    var merged = Value_Nodes.Merge_By_Slowest(slower, hvns);
    Check(merged.Count(n => n.Kind == Node_Kind.Hvn) == 2 && merged.Any(n => n.Profile == Profile_Kind.Weekly), "overlapping session HVN dropped in favour of the weekly one");
}

Console.WriteLine("Location against value");
{
    var settings = new Market_Read_Settings { Session_Value_Minimum_Bars = 0, Value_Edge_Tolerance_Atr = 0.25m };
    var foundation = new Market_Data_Foundation(settings);
    // a session with value 100–104 (heavy) and light trade up to 110
    var start = new DateTime(2026, 11, 4, 10, 0, 0);
    for (int minute = 0; minute < 60; minute++)
    {
        var levels = new List<Price_Level_Volume>();
        for (decimal price = 98; price <= 110; price += 0.25m)
            levels.Add(new Price_Level_Volume { Price = price, Volume = price >= 100 && price <= 104 ? 40 : 1 });
        foundation.Add_Closed_Bar(One_Minute_Bar(start.AddMinutes(minute), 102, 110, 98, 102, levels.Sum(l => l.Volume), 0, levels));
    }
    var session = foundation.Session_Profile;
    Check(session.Val >= 99.5m && session.Vah <= 104.5m, $"test session value ≈ 100–104 (got {session.Val}–{session.Vah})");
    decimal atr = foundation.Last_Five_Minute_Bar.Atr;
    var no_nodes = new List<Volume_Node>();
    var in_value_read = Location_Reader.Read(102, foundation, no_nodes);
    Check(in_value_read.Location == Price_Location.In_Value, $"102 = in value (got {in_value_read.Location}, VA {in_value_read.Val}–{in_value_read.Vah} POC {in_value_read.Poc}, tol {in_value_read.Edge_Tolerance})");
    Check(Location_Reader.Read(session.Vah, foundation, no_nodes).Location == Price_Location.At_Value_High, "VAH = at the value edge");
    Check(Location_Reader.Read(session.Vah + atr + 3, foundation, no_nodes).Location == Price_Location.Out_Of_Value_Above, "well above VAH = out of value above");
    Check(Location_Reader.Read(session.Val - atr - 3, foundation, no_nodes).Location == Price_Location.Out_Of_Value_Below, "well below VAL = out of value below");
    var lvn = new List<Volume_Node> { new Volume_Node { Kind = Node_Kind.Lvn, Profile = Profile_Kind.Session, Low = 106, High = 108 },
                                      new Volume_Node { Kind = Node_Kind.Hvn, Profile = Profile_Kind.Session, Low = 109, High = 110, Peak_Price = 109.5m } };
    var at_lvn = Location_Reader.Read(107, foundation, lvn);
    Check(at_lvn.Location == Price_Location.At_Lvn && at_lvn.Is_Outside_Value_Area, "inside an LVN above value = at an LVN (and outside value)");
    Check(at_lvn.Look_For_Text.Contains("109.5"), "LVN read points at the next HVN beyond it");
    Check(Location_Reader.Read(102, foundation, no_nodes).Look_For_Text.Contains("Rotation likely"), "in value says rotation likely (evidence, not a ban)");
}

Console.WriteLine("Poor highs / lows");
{
    var settings = new Market_Read_Settings();
    var tracker = new Points_Of_Interest_Tracker(settings);
    var flat_top = new Volume_Profile(Profile_Kind.One_Hour, DateTime.MinValue, DateTime.MaxValue, 70, 0.25m) { Extreme_Tolerance = 0.5m };
    flat_top.Add_Bar(new Input_Bar { Open = 100, High = 110, Low = 99, Close = 109, Volume = 10 });
    flat_top.Add_Bar(new Input_Bar { Open = 109, High = 110, Low = 105, Close = 106, Volume = 10 });   // same top again
    flat_top.Add_Bar(new Input_Bar { Open = 106, High = 107, Low = 95, Close = 96, Volume = 10 });
    Check(flat_top.High_Touch_Count == 2 && tracker.Is_Poor_Extreme(flat_top, at_high: true), "two bars at 110 = poor high");

    var tail = new Volume_Profile(Profile_Kind.One_Hour, DateTime.MinValue, DateTime.MaxValue, 70, 0.25m) { Extreme_Tolerance = 0.5m };
    var tail_levels = new List<Price_Level_Volume>();
    for (decimal price = 100; price <= 110; price += 0.25m) tail_levels.Add(new Price_Level_Volume { Price = price, Volume = price > 108 ? 1 : 50 });
    tail.Add_Bar(new Input_Bar { Open = 100, High = 110, Low = 100, Close = 104, Volume = tail_levels.Sum(l => l.Volume), Price_Levels = tail_levels });
    tail.Add_Bar(new Input_Bar { Open = 104, High = 106, Low = 100.75m, Close = 103, Volume = 10 });
    Check(!tracker.Is_Poor_Extreme(tail, at_high: true), "one spike with a thin tail = excess, not a poor high");
}

Console.WriteLine("Naked POC, poor extremes and single prints from a finished session");
{
    var settings = new Market_Read_Settings { Single_Print_Minimum_Ticks = 8, Poor_Extremes_From_1H = false, Naked_Pocs_From_1H = false };
    var engine = new Market_Read_Engine(settings);
    int chart_bar = 0;
    Input_Bar Next(DateTime time_et, decimal open, decimal high, decimal low, decimal close)
    {
        var bar = One_Minute_Bar(time_et, open, high, low, close, 10);
        bar.Chart_Bar_Index = chart_bar++;
        return bar;
    }
    var day_start = new DateTime(2026, 11, 3, 18, 0, 0);
    engine.Add_Closed_Bar(Next(day_start, 100, 110, 100, 110));                 // one fast leg 100 → 110 (single prints)
    for (int minute = 5; minute < 600; minute++)                              // then hours of trade 109–112 with the same top
        engine.Add_Closed_Bar(Next(day_start.AddMinutes(minute), 110, 112, 109, 111));
    var developing = engine.Points_Of_Interest.Developing_Single_Prints;
    Check(developing.Count == 1 && developing[0].Low == 100 && developing[0].High < 109, "developing single prints 100–108.75 show during the session");

    engine.Add_Closed_Bar(Next(new DateTime(2026, 11, 4, 18, 0, 0), 111, 111.5m, 110.5m, 111));   // next Globex day
    var points = engine.Points_Of_Interest.Active_Points;
    Check(points.Any(p => p.Kind == Poi_Kind.Naked_Poc), "finished session leaves a naked POC");
    Check(points.Any(p => p.Kind == Poi_Kind.Poor_High && p.High == 112), "flat 112 top = poor high");
    var single = points.FirstOrDefault(p => p.Kind == Poi_Kind.Single_Prints);
    Check(single != null && single.Low == 100 && single.High < 109, "single prints 100–108.75 kept after the session ends");
    var events = engine.Points_Of_Interest.Take_Events();
    Check(events.Count(e => e.Event == "created") >= 3, "creation events logged");

    var poc = points.First(p => p.Kind == Poi_Kind.Naked_Poc);
    engine.Add_Closed_Bar(Next(new DateTime(2026, 11, 4, 18, 1, 0), 111, poc.High + 1, poc.Low - 1, 111));
    Check(!poc.Is_Active && poc.Clear_Reason == "touched", "naked POC cleared on first touch");
    var poor_high = engine.Points_Of_Interest.Active_Points.FirstOrDefault(p => p.Kind == Poi_Kind.Poor_High);
    engine.Add_Closed_Bar(Next(new DateTime(2026, 11, 4, 18, 2, 0), 111, 113, 110, 112.5m));
    Check(poor_high != null && !poor_high.Is_Active, "poor high cleared once price trades 2+ ticks through it");
    Check(engine.Points_Of_Interest.Nearest_Below(112, 3).Any(p => p.Kind == Poi_Kind.Single_Prints), "single prints listed as nearest below");
}

Console.WriteLine("High-delta zone and follow-through");
{
    var settings = new Market_Read_Settings();
    var engine = new Market_Read_Engine(settings);
    int chart_bar = 0;
    var start = new DateTime(2026, 11, 5, 10, 0, 0);
    // 30 quiet 5-minute bars (delta ±5 per minute)
    for (int minute = 0; minute < 150; minute++)
    {
        var bar = One_Minute_Bar(start.AddMinutes(minute), 100, 101, 99, 100, 20, delta: minute % 2 == 0 ? 5 : -5);
        bar.Chart_Bar_Index = chart_bar++;
        engine.Add_Closed_Bar(bar);
    }
    // one 5m bar of heavy buying printed at 101.00–101.50, while price closes back at 100
    for (int minute = 150; minute < 155; minute++)
    {
        var levels = new List<Price_Level_Volume>
        {
            new Price_Level_Volume { Price = 100.75m, Bid = 10, Ask = 10, Volume = 20 },
            new Price_Level_Volume { Price = 101.00m, Bid = 5, Ask = 80, Volume = 85 },
            new Price_Level_Volume { Price = 101.25m, Bid = 5, Ask = 120, Volume = 125 },
            new Price_Level_Volume { Price = 101.50m, Bid = 5, Ask = 60, Volume = 65 },
            new Price_Level_Volume { Price = 101.75m, Bid = 10, Ask = 12, Volume = 22 },
        };
        var bar = One_Minute_Bar(start.AddMinutes(minute), 100.75m, 101.75m, 100.75m, 101, 317, delta: 237, price_levels: levels);
        bar.Chart_Bar_Index = chart_bar++;
        engine.Add_Closed_Bar(bar);
    }
    var zone = engine.Points_Of_Interest.Active_Points.FirstOrDefault(p => p.Kind == Poi_Kind.High_Delta_Zone);
    Check(zone != null && zone.Direction == 1, "big buying delta → high delta buy zone");
    Check(zone != null && zone.Low == 101.00m && zone.High == 101.50m, $"zone is where the delta printed: 101.00–101.50 (got {zone?.Price_Text})");
    Check(engine.Points_Of_Interest.Active_Points.Any(p => p.Kind == Poi_Kind.Stacked_Imbalance && p.Direction == 1), "the stacked buy imbalance is its own zone");
    // three 5m bars that go nowhere
    for (int minute = 155; minute < 170; minute++)
    {
        var bar = One_Minute_Bar(start.AddMinutes(minute), 101, 101.5m, 100.5m, 101, 20, delta: 1);
        bar.Chart_Bar_Index = chart_bar++;
        engine.Add_Closed_Bar(bar);
    }
    Check(zone != null && zone.Note == "no follow-through", $"no move after the delta = no follow-through (got '{zone?.Note}')");
    Check(Points_Of_Interest_Tracker.What_To_Watch(zone).Contains("absorbed"), "panel reads it as absorbed");
    // a 5m close below the zone with selling clears it
    for (int minute = 170; minute < 175; minute++)
    {
        var bar = One_Minute_Bar(start.AddMinutes(minute), 100.5m, 100.75m, 99, 99.5m, 20, delta: -10);
        bar.Chart_Bar_Index = chart_bar++;
        engine.Add_Closed_Bar(bar);
    }
    Check(zone != null && !zone.Is_Active && zone.Clear_Reason.Contains("opposite delta"), "closed through with selling = cleared");
}

Console.WriteLine("Big-trade cluster");
{
    var settings = new Market_Read_Settings();
    var engine = new Market_Read_Engine(settings);
    var time_et = new DateTime(2026, 11, 5, 10, 30, 0);
    var bar = One_Minute_Bar(time_et, 100, 101, 99, 100.5m, 300);
    bar.Big_Trades = new List<Big_Trade_Print>
    {
        new Big_Trade_Print { Time_Utc = bar.Time_Utc, Price = 100.00m, Volume = 60, Direction = -1 },
        new Big_Trade_Print { Time_Utc = bar.Time_Utc, Price = 100.25m, Volume = 55, Direction = -1 },
        new Big_Trade_Print { Time_Utc = bar.Time_Utc, Price = 100.00m, Volume = 70, Direction = -1 },
    };
    engine.Add_Closed_Bar(bar);
    var cluster = engine.Points_Of_Interest.Active_Points.FirstOrDefault(p => p.Kind == Poi_Kind.Big_Trade_Cluster);
    Check(cluster != null && cluster.Direction == -1 && cluster.Low == 100 && cluster.High == 100.25m, "three big sells at 100–100.25 = big sells cluster");
    Check(cluster != null && cluster.Label.Contains("3 prints"), "label says how many prints");
}


// =========================================================================================
// PIECES 3–6: level map, Acceptance vs Denial, regime, direction, ideas
Console.WriteLine("Level map lineups and tiers");
{
    var settings = new Market_Read_Settings();
    var levels = new List<Market_Level>
    {
        new Market_Level { Name = "Weekly POC", Group = "Weekly", Price = 100.00m },
        new Market_Level { Name = "PD VAH", Group = "Prior day", Price = 100.50m },
        new Market_Level { Name = "Session POC", Group = "Session", Price = 120.00m },
        new Market_Level { Name = "Session VAL", Group = "Session", Price = 120.25m },
        new Market_Level { Name = "1H 21:00 VAH", Group = "1H", Price = 140.00m },
        new Market_Level { Name = "15m 21:15 POC", Group = "15m", Price = 140.25m },
        new Market_Level { Name = "NDX call wall", Group = "Gamma", Price = 160.00m, Is_Gamma_Wall = true, Gamma_Source = "NDX" },
        new Market_Level { Name = "NDX put wall", Group = "Gamma", Price = 180.00m, Is_Gamma_Wall = true, Gamma_Source = "NDX" },
        new Market_Level { Name = "QQQ put wall", Group = "Gamma", Price = 180.25m, Is_Gamma_Wall = true, Gamma_Source = "QQQ" },
    };
    var zones = Level_Map.Build_Zones(levels, five_minute_atr: 4m, settings);   // zone width 1.4 points
    Level_Zone Zone_At(decimal price) => zones.First(z => z.Low <= price && z.High >= price);
    Check(Zone_At(100).Score == 9 && Zone_At(100).Tier == Zone_Tier.A, "weekly POC + PD VAH = 5 + 4 = 9 → A");
    Check(Zone_At(120).Score == 3 && Zone_At(120).Tier == Zone_Tier.Thin, "session POC + session VAL count once (3) → thin");
    Check(Zone_At(140).Score == 5 && Zone_At(140).Tier == Zone_Tier.B, "1H VAH + 15m POC = 3 + 2 = 5 → B");
    Check(Zone_At(160).Tier == Zone_Tier.B, "a call wall alone is at least B");
    Check(Zone_At(180).Tier == Zone_Tier.A, "NDX + QQQ walls together → A");
}

Console.WriteLine("Acceptance vs Denial: absorption");
{
    var settings = new Market_Read_Settings();
    var engine = new Acceptance_Denial_Engine(settings);
    var zone = new Level_Zone { Key = "Weekly POC|PD VAH", Price = 100m, Low = 100m, High = 100m, Tier = Zone_Tier.A,
                                Members = new List<Market_Level> { new Market_Level { Name = "Weekly POC", Group = "Weekly", Price = 100 } } };
    var zones = new List<Level_Zone> { zone };
    var time_et = new DateTime(2026, 11, 5, 20, 55, 0);
    // quiet bars to set the typical delta
    decimal previous_close = 103;
    for (int k = 0; k < 25; k++)
    {
        var quiet = One_Minute_Bar(time_et.AddMinutes(k - 30), 103, 104, 102, 103, 50, delta: k % 2 == 0 ? 4 : -4);
        quiet.Chart_Bar_Index = k;
        engine.Process_Bar(quiet, time_et.AddMinutes(k - 30), previous_close, zones, 4m, 0);
    }
    // sellers hit the level with a 53-lot and heavy delta, price can't get below 99.75 and closes back above
    var hit = One_Minute_Bar(time_et, 101, 101.25m, 99.75m, 100.75m, 400, delta: -150);
    hit.Chart_Bar_Index = 30;
    hit.Big_Trades = new List<Big_Trade_Print> { new Big_Trade_Print { Time_Utc = hit.Time_Utc, Price = 100m, Volume = 53, Direction = -1 } };
    var finished = engine.Process_Bar(hit, time_et, previous_close: 101.5m, zones, 4m, 0);
    var level_case = finished.FirstOrDefault();
    Check(level_case != null && level_case.Verdict == "deny" && level_case.Behavior == "absorption", $"53-lot + selling delta that can't extend = absorption (got {level_case?.Verdict} {level_case?.Behavior})");
    Check(level_case != null && level_case.Trade_Direction == 1, "absorbed selling at the level = long idea");
    Check(engine.Memory_For(zone.Key).Times_Denied == 1, "zone memory: denied once");
}

Console.WriteLine("Acceptance vs Denial: acceptance");
{
    var settings = new Market_Read_Settings();
    var engine = new Acceptance_Denial_Engine(settings);
    var zone = new Level_Zone { Key = "PD POC", Price = 100m, Low = 100m, High = 100m, Tier = Zone_Tier.B, Members = new List<Market_Level>() };
    var time_et = new DateTime(2026, 11, 5, 10, 0, 0);
    Level_Case accepted = null;
    decimal previous_close = 98;
    for (int k = 0; k < 6 && accepted == null; k++)
    {
        decimal close = 100.5m + k * 0.75m;
        var bar = One_Minute_Bar(time_et.AddMinutes(k), previous_close, close + 0.5m, Math.Min(previous_close, 99.5m), close, 200, delta: 60);
        bar.Chart_Bar_Index = k;
        bar.Price_Levels = new List<Price_Level_Volume> { new Price_Level_Volume { Price = close, Volume = 150, Ask = 120, Bid = 30 }, new Price_Level_Volume { Price = 99.75m, Volume = 50, Ask = 25, Bid = 25 } };
        accepted = engine.Process_Bar(bar, time_et.AddMinutes(k), previous_close, new List<Level_Zone> { zone }, 4m, 0).FirstOrDefault();
        previous_close = close;
    }
    Check(accepted != null && accepted.Verdict == "accept" && accepted.Trade_Direction == 1, $"closes holding above with buying delta = acceptance long (got {accepted?.Verdict})");
}

Console.WriteLine("Regime and direction on a steady trend");
{
    var settings = new Market_Read_Settings { Same_Time_Median_Minimum_Sessions = 50 };
    var engine = new Market_Read_Engine(settings);
    engine.Use_Fixed_Now(new DateTime(2026, 1, 1));
    int chart_bar = 0;
    var start = new DateTime(2026, 11, 4, 10, 30, 0);
    decimal price = 20000;
    for (int minute = 0; minute < 240; minute++)
    {
        decimal open = price;
        price += 0.75m;                                   // a clean grind up
        var bar = One_Minute_Bar(start.AddMinutes(minute), open, price + 0.25m, open - 0.25m, price, 300, delta: 40);
        bar.Chart_Bar_Index = chart_bar++;
        engine.Add_Closed_Bar(bar);
    }
    var regime = engine.Regime;
    Check(regime.Efficiency > 0.9m, $"grind up = efficiency near 1 (got {regime.Efficiency:0.00})");
    Check(regime.Regime == Market_Regime.Trend, $"steady one-way move with CVD agreeing = TREND (got {regime.Regime}; {string.Join(", ", regime.Measures.Select(m => m.Name + ":" + m.Vote_Text))})");
    Check(engine.Regime_History.Count > 0 && engine.Regime_History.Last().Regime == Market_Regime.Trend, "regime history recorded for the strip");
    var cvd_check = engine.Direction.Checks.First(c => c.Name == "CVD");
    Check(cvd_check.Vote == 1, "rising CVD votes long");
}

Console.WriteLine("Regime: Forming after the NY open");
{
    var settings = new Market_Read_Settings();
    var engine = new Market_Read_Engine(settings);
    int chart_bar = 0;
    var start = new DateTime(2026, 11, 5, 8, 0, 0);
    for (int minute = 0; minute < 100; minute++)
    {
        var bar = One_Minute_Bar(start.AddMinutes(minute), 100, 101, 99, 100, 50);
        bar.Chart_Bar_Index = chart_bar++;
        engine.Add_Closed_Bar(bar);
    }
    Check(engine.Regime.Regime == Market_Regime.Forming && engine.Regime.Forming_Reason.Contains("NY open"), $"09:35 = NY open forming (got {engine.Regime.Regime} '{engine.Regime.Forming_Reason}')");
}

Console.WriteLine("Direction: prior big down day, reversal unproven");
{
    var settings = new Market_Read_Settings();
    var engine = new Market_Read_Engine(settings);
    engine.Use_Fixed_Now(new DateTime(2026, 1, 1));
    int chart_bar = 0;
    void Day(DateTime day_start, decimal open, decimal step, int minutes, decimal wiggle)
    {
        decimal price = open;
        for (int minute = 0; minute < minutes; minute++)
        {
            decimal bar_open = price;
            price += step + (minute % 2 == 0 ? wiggle : -wiggle);
            var bar = One_Minute_Bar(day_start.AddMinutes(minute), bar_open, Math.Max(bar_open, price) + 0.5m, Math.Min(bar_open, price) - 0.5m, price, 100, delta: step < 0 ? -10 : 5);
            bar.Chart_Bar_Index = chart_bar++;
            engine.Add_Closed_Bar(bar);
        }
    }
    Day(new DateTime(2026, 11, 1, 18, 0, 0), 21000, 0, 1380, 2m);          // normal day
    Day(new DateTime(2026, 11, 2, 18, 0, 0), 21000, 0, 1380, 2.5m);        // normal day
    Day(new DateTime(2026, 11, 3, 18, 0, 0), 21000, -0.4m, 1380, 1m);      // big sell-off day, closes on its low
    Day(new DateTime(2026, 11, 4, 18, 0, 0), 20450, 0, 240, 3m);           // next evening: chop near the lows
    var direction = engine.Direction;
    Check(direction.Prior_Trend_Direction == -1, $"big down day closing on its low = prior trend down (got {direction.Prior_Trend_Direction})");
    Check(direction.Reversal_Unproven && direction.Prior_Move_Text.Contains("reversal unproven"), $"chop near the lows doesn't prove a reversal ({direction.Prior_Move_Text})");
    Check(direction.Is_Counter_Trend_Unproven(1), "a long here is tagged counter-trend, unproven");
}

Console.WriteLine($"\n{passed} passed, {failures} failed");

// =========================================================================================
// Optional replay of a real 1-minute CSV: prints what the foundation knows at the end of each Globex day.
if (args.Length > 0)
{
    string csv_path = args[0];
    Console.WriteLine($"\nReplay: {csv_path}");
    var engine = new Market_Read_Engine(new Market_Read_Settings { Regime_Rows_Needed = int.TryParse(Environment.GetEnvironmentVariable("MR_ROWS"), out var rows_needed) ? rows_needed : 4 });
    var foundation = engine.Foundation;
    var lines = File.ReadLines(csv_path).ToList();
    string header = lines[0].TrimStart('﻿');
    bool is_atas_export = header.StartsWith("DateTime;");
    bool is_backtest_data = header.StartsWith("timestamp ET");
    char separator = is_atas_export ? ';' : ',';
    var parsed_bars = new List<Input_Bar>();
    foreach (var line in lines.Skip(1))
    {
        var parts = line.Split(separator);
        if (parts.Length < 6) continue;
        if (!DateTime.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp)) continue;
        DateTime time_utc = is_atas_export ? stamp : Et_To_Utc(is_backtest_data ? stamp.AddMinutes(-1) : stamp);
        decimal Number(int index) => decimal.Parse(parts[index], CultureInfo.InvariantCulture);
        parsed_bars.Add(new Input_Bar
        {
            Time_Utc = time_utc, End_Time_Utc = time_utc.AddMinutes(1),
            Open = Number(1), High = Number(2), Low = Number(3), Close = Number(4), Volume = Number(5),
            Delta = !is_backtest_data && parts.Length > 7 ? Number(7) : 0,
        });
    }
    for (int k = 0; k < parsed_bars.Count; k++)
    {
        if (k + 1 < parsed_bars.Count && parsed_bars[k + 1].Time_Utc > parsed_bars[k].Time_Utc)
            parsed_bars[k].End_Time_Utc = parsed_bars[k + 1].Time_Utc < parsed_bars[k].Time_Utc.AddMinutes(1) ? parsed_bars[k].Time_Utc.AddMinutes(1) : parsed_bars[k + 1].Time_Utc;
        parsed_bars[k].Chart_Bar_Index = k;
    }

    string P(decimal price) => Market_Data_Foundation.Price_Text(price);
    void Print_Day_Summary()
    {
        var session = foundation.Session_Profile;
        var last_bar = foundation.Last_Five_Minute_Bar;
        if (session == null || last_bar == null) return;
        var cutoffs = foundation.Efficiency_Cutoffs(last_bar.Phase, last_bar.Globex_Day);
        Console.WriteLine($"  {foundation.Current_Globex_Day:ddd yyyy-MM-dd}  session H {P(session.High)} L {P(session.Low)} POC {P(session.Poc)} VA {P(session.Val)}–{P(session.Vah)}"
                        + $"  · weekly POC {P(foundation.Weekly_Profile.Poc)}  · CVD {P(foundation.Session_Cvd)}"
                        + $"  · last 5m ATR {last_bar.Atr:0.00} ×{last_bar.Atr_Ratio:0.00} {last_bar.Volatility} RV {last_bar.Relative_Volume:0.00}"
                        + $"  · eff cutoffs {cutoffs.chop_below:0.00}/{cutoffs.trend_above:0.00}{(cutoffs.is_adaptive ? "" : " (fixed)")}");
        var location = engine.Current_Location();
        var active_points = engine.Points_Of_Interest.Active_Points;
        var day_regimes = engine.Regime_History.Where(h => Market_Clock.Globex_Day_Of(h.Start_Et) == foundation.Current_Globex_Day).ToList();
        var day_ideas = engine.Ideas.Ideas.Where(i => Market_Clock.Globex_Day_Of(i.Created_Et) == foundation.Current_Globex_Day).ToList();
        Console.WriteLine("      regime: " + string.Join(" ", day_regimes.GroupBy(h => h.Regime).OrderBy(g => g.Key).Select(g => $"{g.Key} {100 * g.Count() / Math.Max(1, day_regimes.Count)}%"))
                        + $"  · bias now {engine.Direction.Bias_Text} ({engine.Direction.Agreement_Text})"
                        + $"  · ideas {day_ideas.Count} ({day_ideas.Count(i => i.Is_Filled)} filled, {day_ideas.Count(i => i.Is_Filled && i.Reached_1R)} reached 1R, {day_ideas.Count(i => i.Is_Filled && i.State == "missed")} missed)");
        Console.WriteLine($"      close {P(foundation.Last_Close)}: {location.Tag_Text} ({location.Value_Reference})  · nodes {engine.Nodes.Count(n => n.Kind == Node_Kind.Hvn)} HVN / {engine.Nodes.Count(n => n.Kind == Node_Kind.Lvn)} LVN"
                        + "  · active POIs: " + string.Join(", ", active_points.GroupBy(p => p.Kind).Select(g => $"{g.Key} {g.Count()}")));
    }
    var candidate_counts = new Dictionary<string, int>();
    var timer = System.Diagnostics.Stopwatch.StartNew();
    foreach (var bar in parsed_bars)
    {
        DateTime bar_time_et = foundation.Clock.To_Eastern(bar.Time_Utc);
        if (Environment.GetEnvironmentVariable("MR_PROBE") == "1" && foundation.Last_Five_Minute_Bar != null && bar_time_et.Minute % 5 == 0)
        {
            var r = engine.Regime;
            string key = r.Candidate + " T" + r.Trend_Votes + " R" + r.Range_Votes + " C" + r.Chop_Votes + "/" + r.Rows_Needed;
            candidate_counts[r.Candidate.ToString()] = candidate_counts.GetValueOrDefault(r.Candidate.ToString()) + 1;
            candidate_counts[key] = candidate_counts.GetValueOrDefault(key) + 1;
        }
        if (foundation.Current_Globex_Day != DateTime.MinValue && Market_Clock.Globex_Day_Of(bar_time_et) != foundation.Current_Globex_Day) Print_Day_Summary();
        engine.Add_Closed_Bar(bar);
    }
    Print_Day_Summary();
    Console.WriteLine($"  replay took {timer.Elapsed.TotalSeconds:0.0}s");
    foreach (var entry in candidate_counts.OrderByDescending(e => e.Value).Take(25)) Console.WriteLine($"    probe {entry.Key}: {entry.Value}");

    Console.WriteLine($"\n  {parsed_bars.Count} bars, {foundation.Globex_Days_Seen} Globex days, {foundation.Five_Minute_Bars.Count} 5m bars kept");
    Console.WriteLine("  " + Idea_Tracker.Results_Text(engine.Ideas.Ideas));
    Console.WriteLine($"  Regime now: {engine.Regime.Regime_Text} · {engine.Regime.Volatility} · " + string.Join(" · ", engine.Regime.Measures.Select(m => m.Value_Text)));
    Console.WriteLine($"  Bias: {engine.Direction.Bias_Text} · {engine.Direction.Agreement_Text} · {engine.Direction.Prior_Move_Text} · {engine.Direction.Flip_Text}");
    foreach (var idea in engine.Ideas.Ideas.Where(i => i.Is_Filled).TakeLast(6))
        Console.WriteLine($"    idea {idea.Created_Et:MM-dd HH:mm} {idea.Side_Text} {idea.Kind} at {idea.Zone.Tier_Text} {idea.Zone.Label} · {idea.Regime} · {idea.State} · max {idea.Max_Favorable_R:0.0}R · {idea.Evidence_Text}");
    var final_location = engine.Current_Location();
    Console.WriteLine($"  Location: {final_location.Tag_Text} — {final_location.Look_For_Text}");
    Console.WriteLine("  Nearest points of interest above:");
    foreach (var point in engine.Points_Of_Interest.Nearest_Above(foundation.Last_Close, 4)) Console.WriteLine($"    {point.Price_Text,20}  {point.Label}  ({point.Created_Et:MM-dd HH:mm})");
    Console.WriteLine("  Nearest points of interest below:");
    foreach (var point in engine.Points_Of_Interest.Nearest_Below(foundation.Last_Close, 4)) Console.WriteLine($"    {point.Price_Text,20}  {point.Label}  ({point.Created_Et:MM-dd HH:mm})");
    Console.WriteLine("  Nodes:");
    foreach (var node in engine.Nodes) Console.WriteLine($"    {P(node.Low),10}–{P(node.High),-10} {node.Label} (×{node.Strength:0.0})");
    Console.WriteLine("  Levels at the end of the file:");
    foreach (var level in foundation.Build_Levels(DateTime.UtcNow).OrderByDescending(l => l.Price))
        Console.WriteLine($"    {P(level.Price),10}  {level.Name}  ({level.Group})");
}

return failures == 0 ? 0 : 1;
