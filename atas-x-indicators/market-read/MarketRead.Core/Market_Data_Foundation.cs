// Market Read — piece 1: the data foundation.
// Feed it closed chart bars (1-minute footprint) in order. It keeps, at every moment:
//   - the six profiles: weekly (+ prior week), prior day, session, 1H, 15m, 5m
//   - the key levels: opens, session / Asia / prior-day / weekly highs and lows, 4H range midpoint, gamma, manual
//   - closed 5-minute bars carrying ATR, same-time-of-day medians, relative volume, CVD, value and efficiency
//   - the adaptive baselines: same-slot ATR / volume, per-phase efficiency percentiles, per-phase big-trade size
// It never decides a regime, a bias or an entry. Pieces 2–5 read from it.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MarketRead.Core
{
    public class Closed_Bar_Result
    {
        public DateTime Bar_Time_Et;
        public bool Started_New_Globex_Day;
        public bool Started_New_Week;
        public Five_Minute_Bar Closed_Five_Minute_Bar;   // null unless this bar finished a 5-minute bar
        public Volume_Profile Completed_Session_Profile; // set on the first bar of a new Globex day
        public Volume_Profile Completed_Hour_Profile;    // set on the first bar of a new hour
        public List<Stacked_Imbalance> Stacked_Imbalances = new List<Stacked_Imbalance>();
    }

    public class Market_Data_Foundation
    {
        public readonly Market_Read_Settings Settings;
        public readonly Market_Clock Clock;
        public readonly Trade_Size_Baseline Trade_Sizes;   // survives Reset(): it's fed by the trade history, not the bars
        public readonly Gexbot_Feed Gamma_Feed;

        /// <summary>Pass the old trade-size history and gamma feed back in when settings change, so neither has to reload.</summary>
        public Market_Data_Foundation(Market_Read_Settings settings, Trade_Size_Baseline existing_trade_sizes = null, Gexbot_Feed existing_gamma_feed = null)
        {
            Settings = settings ?? new Market_Read_Settings();
            Clock = new Market_Clock(Settings.Fallback_Utc_Offset_Hours);
            Trade_Sizes = existing_trade_sizes ?? new Trade_Size_Baseline(Settings);
            Trade_Sizes.Use_Settings(Settings);
            Gamma_Feed = existing_gamma_feed ?? new Gexbot_Feed();
            _same_slot_baseline = new Same_Slot_Baseline(Settings.Baseline_Sessions);
            _efficiency_baseline = new Phase_Percentile_Baseline(Settings.Baseline_Sessions);
        }

        // =====================================================================
        #region State

        private decimal Tick_Size => Settings.Tick_Size > 0 ? Settings.Tick_Size : 0.25m;

        // week
        public DateTime Current_Week { get; private set; } = DateTime.MinValue;
        public Volume_Profile Weekly_Profile { get; private set; }
        public Volume_Profile Prior_Week_Profile { get; private set; }
        public decimal Weekly_Open { get; private set; }

        // Globex day
        public DateTime Current_Globex_Day { get; private set; } = DateTime.MinValue;
        public Volume_Profile Session_Profile { get; private set; }
        public Volume_Profile Prior_Day_Profile { get; private set; }
        public int Globex_Days_Seen { get; private set; }
        private readonly Dictionary<string, decimal> _opens_today = new Dictionary<string, decimal>();
        public IReadOnlyDictionary<string, decimal> Opens_Today => _opens_today;
        public bool Has_Asia_Range { get; private set; }
        public decimal Asia_High { get; private set; }
        public decimal Asia_Low { get; private set; }

        // intraday profiles: one developing profile each, plus the last N completed ones (newest last)
        public Volume_Profile Developing_Hour_Profile { get; private set; }
        public Volume_Profile Developing_Fifteen_Minute_Profile { get; private set; }
        public Volume_Profile Developing_Five_Minute_Profile { get; private set; }
        private readonly List<Volume_Profile> _completed_hour_profiles = new List<Volume_Profile>();
        private readonly List<Volume_Profile> _completed_fifteen_minute_profiles = new List<Volume_Profile>();
        private readonly List<Volume_Profile> _completed_five_minute_profiles = new List<Volume_Profile>();
        public IReadOnlyList<Volume_Profile> Completed_Hour_Profiles => _completed_hour_profiles;
        public IReadOnlyList<Volume_Profile> Completed_Fifteen_Minute_Profiles => _completed_fifteen_minute_profiles;
        public IReadOnlyList<Volume_Profile> Completed_Five_Minute_Profiles => _completed_five_minute_profiles;

        // 4-hour range
        private DateTime _four_hour_block_start = DateTime.MinValue;
        private decimal _four_hour_high, _four_hour_low;
        private bool _four_hour_has_bars;
        public bool Has_Completed_Four_Hour_Range { get; private set; }
        public decimal Last_Four_Hour_High { get; private set; }
        public decimal Last_Four_Hour_Low { get; private set; }
        public DateTime Last_Four_Hour_Start_Et { get; private set; }
        public decimal Last_Four_Hour_Midpoint => Has_Completed_Four_Hour_Range ? Round_To_Tick((Last_Four_Hour_High + Last_Four_Hour_Low) / 2m) : 0;

        // CVD
        public decimal Session_Cvd { get; private set; }
        public decimal Hour_Cvd { get; private set; }
        private DateTime _cvd_hour = DateTime.MinValue;

        // 5-minute bars
        private Five_Minute_Bar _building_five_minute_bar;
        private DateTime _building_five_minute_end_et;
        private readonly List<Five_Minute_Bar> _five_minute_bars = new List<Five_Minute_Bar>();
        public IReadOnlyList<Five_Minute_Bar> Five_Minute_Bars => _five_minute_bars;
        public Five_Minute_Bar Last_Five_Minute_Bar => _five_minute_bars.Count > 0 ? _five_minute_bars[_five_minute_bars.Count - 1] : null;

        // baselines
        private readonly Same_Slot_Baseline _same_slot_baseline;
        private readonly Phase_Percentile_Baseline _efficiency_baseline;

        // recent order-flow events (for the absorption / exhaustion reads later)
        private readonly List<Stacked_Imbalance> _recent_stacked_imbalances = new List<Stacked_Imbalance>();
        private readonly List<Big_Trade_Print> _recent_big_trades = new List<Big_Trade_Print>();
        public IReadOnlyList<Stacked_Imbalance> Recent_Stacked_Imbalances => _recent_stacked_imbalances;
        public IReadOnlyList<Big_Trade_Print> Recent_Big_Trades => _recent_big_trades;

        // last bar
        public decimal Last_Close { get; private set; }
        public DateTime Last_Bar_Time_Utc { get; private set; }
        public DateTime Last_Bar_Time_Et { get; private set; }
        public Session_Phase Current_Phase { get; private set; }
        public int Input_Bars_Processed { get; private set; }

        #endregion

        /// <summary>Clears everything built from bars (call on a full recalculation). Trade-size history stays.</summary>
        public void Reset()
        {
            Current_Week = DateTime.MinValue;
            Weekly_Profile = Prior_Week_Profile = null;
            Weekly_Open = 0;
            Current_Globex_Day = DateTime.MinValue;
            Session_Profile = Prior_Day_Profile = null;
            Globex_Days_Seen = 0;
            _opens_today.Clear();
            Has_Asia_Range = false;
            Asia_High = Asia_Low = 0;
            Developing_Hour_Profile = Developing_Fifteen_Minute_Profile = Developing_Five_Minute_Profile = null;
            _completed_hour_profiles.Clear();
            _completed_fifteen_minute_profiles.Clear();
            _completed_five_minute_profiles.Clear();
            _four_hour_block_start = DateTime.MinValue;
            _four_hour_has_bars = false;
            Has_Completed_Four_Hour_Range = false;
            Session_Cvd = Hour_Cvd = 0;
            _cvd_hour = DateTime.MinValue;
            _building_five_minute_bar = null;
            _five_minute_bars.Clear();
            _same_slot_baseline.Clear();
            _efficiency_baseline.Clear();
            _recent_stacked_imbalances.Clear();
            _recent_big_trades.Clear();
            Last_Close = 0;
            Input_Bars_Processed = 0;
        }

        // =====================================================================
        #region Feeding bars

        public Closed_Bar_Result Add_Closed_Bar(Input_Bar bar)
        {
            var result = new Closed_Bar_Result();
            DateTime bar_time_et = Clock.To_Eastern(bar.Time_Utc);
            DateTime bar_end_et = Clock.To_Eastern(bar.End_Time_Utc > bar.Time_Utc ? bar.End_Time_Utc : bar.Time_Utc.AddMinutes(1));
            result.Bar_Time_Et = bar_time_et;
            Session_Phase phase = Market_Clock.Phase_Of(bar_time_et);

            // 1) roll the week and the Globex day before this bar is counted
            DateTime week = Market_Clock.Week_Of(bar_time_et);
            if (week != Current_Week)
            {
                if (Weekly_Profile != null && Weekly_Profile.Has_Bars)
                {
                    Weekly_Profile.Is_Completed = true;
                    Weekly_Profile.Kind = Profile_Kind.Prior_Week;
                    Prior_Week_Profile = Weekly_Profile;
                }
                Current_Week = week;
                // the week runs Sunday 18:00 to Friday 17:00 ET
                Weekly_Profile = new Volume_Profile(Profile_Kind.Weekly, week.AddHours(-6), week.AddDays(4).AddHours(17), Settings.Value_Area_Percent, Tick_Size)
                { Value_Area_Refresh_Bars = 15 };
                Weekly_Open = bar.Open;
                result.Started_New_Week = true;
            }

            DateTime globex_day = Market_Clock.Globex_Day_Of(bar_time_et);
            if (globex_day != Current_Globex_Day)
            {
                if (Session_Profile != null && Session_Profile.Has_Bars)
                {
                    Session_Profile.Is_Completed = true;
                    result.Completed_Session_Profile = Session_Profile;
                    Prior_Day_Profile = new Volume_Profile(Profile_Kind.Prior_Day, Session_Profile.Start_Et, Session_Profile.End_Et, Settings.Value_Area_Percent, Tick_Size) { Is_Completed = true };
                    Prior_Day_Profile.Add_Profile(Session_Profile);
                }
                Current_Globex_Day = globex_day;
                Globex_Days_Seen++;
                Session_Profile = new Volume_Profile(Profile_Kind.Session, globex_day.AddHours(-6), globex_day.AddHours(17), Settings.Value_Area_Percent, Tick_Size)
                { Extreme_Tolerance = Settings.Poor_Extreme_Tolerance_Ticks * Tick_Size };
                _opens_today.Clear();
                Has_Asia_Range = false;
                Session_Cvd = 0;
                result.Started_New_Globex_Day = true;
            }

            // 2) roll the intraday profiles and the 4-hour block
            var hour_profile_before_roll = Developing_Hour_Profile;
            Developing_Hour_Profile = Roll_Profile(Developing_Hour_Profile, _completed_hour_profiles, Settings.Hourly_Profiles_To_Keep, Profile_Kind.One_Hour, 60, bar_time_et);
            if (hour_profile_before_roll != null && hour_profile_before_roll != Developing_Hour_Profile && hour_profile_before_roll.Is_Completed)
                result.Completed_Hour_Profile = hour_profile_before_roll;
            Developing_Fifteen_Minute_Profile = Roll_Profile(Developing_Fifteen_Minute_Profile, _completed_fifteen_minute_profiles, Settings.Fifteen_Minute_Profiles_To_Keep, Profile_Kind.Fifteen_Minute, 15, bar_time_et);
            Developing_Five_Minute_Profile = Roll_Profile(Developing_Five_Minute_Profile, _completed_five_minute_profiles, Settings.Five_Minute_Profiles_To_Keep, Profile_Kind.Five_Minute, 5, bar_time_et);
            Roll_Four_Hour_Block(bar_time_et);

            // 3) opens (first bar at or after each time, within the capture window)
            Capture_Opens(bar_time_et, bar.Open);

            // 4) fold the bar into every developing profile and the running extremes
            Weekly_Profile.Add_Bar(bar);
            Session_Profile.Add_Bar(bar);
            Developing_Hour_Profile.Add_Bar(bar);
            Developing_Fifteen_Minute_Profile.Add_Bar(bar);
            Developing_Five_Minute_Profile.Add_Bar(bar);
            if (!_four_hour_has_bars) { _four_hour_high = bar.High; _four_hour_low = bar.Low; _four_hour_has_bars = true; }
            else { _four_hour_high = Math.Max(_four_hour_high, bar.High); _four_hour_low = Math.Min(_four_hour_low, bar.Low); }
            if (Settings.Use_Asia_Range && phase == Session_Phase.Asia)
            {
                if (!Has_Asia_Range) { Asia_High = bar.High; Asia_Low = bar.Low; Has_Asia_Range = true; }
                else { Asia_High = Math.Max(Asia_High, bar.High); Asia_Low = Math.Min(Asia_Low, bar.Low); }
            }

            // 5) CVD, session-anchored and per clock hour
            DateTime cvd_hour = Market_Clock.Floor_To_Minutes(bar_time_et, 60);
            if (cvd_hour != _cvd_hour) { _cvd_hour = cvd_hour; Hour_Cvd = 0; }
            Session_Cvd += bar.Delta;
            Hour_Cvd += bar.Delta;

            // 6) order flow on this footprint bar
            result.Stacked_Imbalances = Footprint_Tools.Find_Stacked_Imbalances(bar.Price_Levels, Tick_Size, Settings.Imbalance_Ratio,
                                                                                Settings.Imbalance_Minimum_Volume, Settings.Stacked_Rows_Needed, bar.Time_Utc);
            Remember_Recent(_recent_stacked_imbalances, result.Stacked_Imbalances, 300);
            Remember_Recent(_recent_big_trades, bar.Big_Trades, 1000);

            // 7) 5-minute bar
            result.Closed_Five_Minute_Bar = Add_To_Five_Minute_Bar(bar, bar_time_et, bar_end_et, globex_day, phase, result.Stacked_Imbalances);

            Last_Close = bar.Close;
            Last_Bar_Time_Utc = bar.Time_Utc;
            Last_Bar_Time_Et = bar_time_et;
            Current_Phase = phase;
            Input_Bars_Processed++;
            return result;
        }

        private Volume_Profile Roll_Profile(Volume_Profile developing_profile, List<Volume_Profile> completed_profiles, int profiles_to_keep,
                                            Profile_Kind kind, int bucket_minutes, DateTime bar_time_et)
        {
            DateTime bucket_start = Market_Clock.Floor_To_Minutes(bar_time_et, bucket_minutes);
            if (developing_profile != null && developing_profile.Start_Et == bucket_start) return developing_profile;
            if (developing_profile != null && developing_profile.Has_Bars)
            {
                developing_profile.Is_Completed = true;
                completed_profiles.Add(developing_profile);
                while (completed_profiles.Count > Math.Max(1, profiles_to_keep)) completed_profiles.RemoveAt(0);
            }
            return new Volume_Profile(kind, bucket_start, bucket_start.AddMinutes(bucket_minutes), Settings.Value_Area_Percent, Tick_Size)
            { Extreme_Tolerance = Settings.Poor_Extreme_Tolerance_Ticks * Tick_Size };
        }

        private void Roll_Four_Hour_Block(DateTime bar_time_et)
        {
            DateTime block_start = Market_Clock.Four_Hour_Block_Of(bar_time_et);
            if (block_start == _four_hour_block_start) return;
            if (_four_hour_has_bars)
            {
                Has_Completed_Four_Hour_Range = true;
                Last_Four_Hour_High = _four_hour_high;
                Last_Four_Hour_Low = _four_hour_low;
                Last_Four_Hour_Start_Et = _four_hour_block_start;
            }
            _four_hour_block_start = block_start;
            _four_hour_has_bars = false;
        }

        private static readonly (string name, int hour, int minute)[] Open_Times =
        {
            ("Globex open", 18, 0), ("Asia open", 20, 0), ("London open", 2, 0),
            ("8:00 open", 8, 0), ("NY open", 9, 30), ("10:00 Reversal Sign", 10, 0),
        };

        private void Capture_Opens(DateTime bar_time_et, decimal bar_open)
        {
            DateTime globex_day_start = Market_Clock.Globex_Day_Of(bar_time_et).AddHours(-6);
            foreach (var (name, hour, minute) in Open_Times)
            {
                if (_opens_today.ContainsKey(name)) continue;
                DateTime open_time = globex_day_start.Date.AddHours(hour).AddMinutes(minute);
                if (open_time < globex_day_start) open_time = open_time.AddDays(1);   // times after midnight belong to the next calendar date
                if (bar_time_et >= open_time && bar_time_et < open_time.AddMinutes(Settings.Open_Capture_Window_Minutes))
                    _opens_today[name] = bar_open;
            }
        }

        private static void Remember_Recent<T>(List<T> recent_items, List<T> new_items, int keep_at_most)
        {
            if (new_items == null || new_items.Count == 0) return;
            recent_items.AddRange(new_items);
            if (recent_items.Count > keep_at_most) recent_items.RemoveRange(0, recent_items.Count - keep_at_most);
        }

        #endregion

        // =====================================================================
        #region 5-minute bars

        private Five_Minute_Bar Add_To_Five_Minute_Bar(Input_Bar bar, DateTime bar_time_et, DateTime bar_end_et, DateTime globex_day,
                                                      Session_Phase phase, List<Stacked_Imbalance> stacked_imbalances)
        {
            Five_Minute_Bar closed_bar = null;
            DateTime bucket_start = Market_Clock.Floor_To_Minutes(bar_time_et, 5);

            // a gap (or a missed bar) means the bar being built is finished even though no bar ended it
            if (_building_five_minute_bar != null && _building_five_minute_bar.Start_Et != bucket_start)
                closed_bar = Close_Five_Minute_Bar();

            if (_building_five_minute_bar == null)
            {
                _building_five_minute_bar = new Five_Minute_Bar
                {
                    Start_Et = bucket_start,
                    Globex_Day = globex_day,
                    Phase = Market_Clock.Phase_Of(bucket_start),
                    Slot_Index = Market_Clock.Five_Minute_Slot_Of(bucket_start),
                    Open = bar.Open,
                    High = bar.High,
                    Low = bar.Low,
                };
                _building_five_minute_end_et = bucket_start.AddMinutes(5);
            }

            var building_bar = _building_five_minute_bar;
            building_bar.High = Math.Max(building_bar.High, bar.High);
            building_bar.Low = Math.Min(building_bar.Low, bar.Low);
            building_bar.Close = bar.Close;
            building_bar.Volume += bar.Volume;
            building_bar.Delta += bar.Delta;
            if (bar.Price_Levels != null)
                foreach (var price_level in bar.Price_Levels)
                {
                    if (!building_bar.Price_Levels.TryGetValue(price_level.Price, out var row))
                        building_bar.Price_Levels[price_level.Price] = row = new Price_Level_Volume { Price = price_level.Price };
                    row.Volume += price_level.Volume;
                    row.Bid += price_level.Bid;
                    row.Ask += price_level.Ask;
                }
            if (bar.Big_Trades != null)
                foreach (var print in bar.Big_Trades)
                {
                    if (print.Direction > 0) { building_bar.Big_Buy_Volume += print.Volume; building_bar.Big_Buy_Count++; }
                    else if (print.Direction < 0) { building_bar.Big_Sell_Volume += print.Volume; building_bar.Big_Sell_Count++; }
                }
            foreach (var stack in stacked_imbalances)
            {
                if (stack.Direction > 0) building_bar.Stacked_Buy_Imbalances++;
                else building_bar.Stacked_Sell_Imbalances++;
            }

            // this chart bar ends the 5-minute bar (on a 1-minute chart: the :04, :09 ... bar)
            // (if a gap already closed one above, the newest closed bar is the one reported)
            if (bar_end_et >= _building_five_minute_end_et) closed_bar = Close_Five_Minute_Bar();
            return closed_bar;
        }

        private Five_Minute_Bar Close_Five_Minute_Bar()
        {
            var bar = _building_five_minute_bar;
            _building_five_minute_bar = null;
            if (bar == null) return null;

            // Wilder ATR across 5-minute bars (continuous across days, same seeding as Acceptance vs Denial)
            var previous_bar = Last_Five_Minute_Bar;
            decimal previous_close = previous_bar?.Close ?? bar.Open;
            decimal true_range = Math.Max(bar.High - bar.Low, Math.Max(Math.Abs(bar.High - previous_close), Math.Abs(bar.Low - previous_close)));
            int atr_length = Math.Max(1, Settings.Atr_Length);
            int bars_so_far = _five_minute_bars.Count;
            bar.Atr = previous_bar == null ? true_range
                    : bars_so_far < atr_length ? (previous_bar.Atr * bars_so_far + true_range) / (bars_so_far + 1)
                    : (previous_bar.Atr * (atr_length - 1) + true_range) / atr_length;
            if (bar.Atr <= 0) bar.Atr = Tick_Size * 4;

            // same-slot medians from the days BEFORE this one, then record this day
            var (median_atr, median_volume, sessions_used) = _same_slot_baseline.Medians_Before(bar.Slot_Index, bar.Globex_Day);
            if (sessions_used >= Settings.Same_Time_Median_Minimum_Sessions)
            {
                bar.Same_Time_Median_Atr = median_atr;
                bar.Same_Time_Median_Volume = median_volume;
                bar.Atr_Ratio = median_atr > 0 ? bar.Atr / median_atr : 0;
                bar.Relative_Volume = median_volume > 0 ? bar.Volume / median_volume : 0;
                bar.Volatility = bar.Atr_Ratio <= 0 ? Volatility_Tag.Unknown
                               : bar.Atr_Ratio < Settings.Quiet_Atr_Ratio ? Volatility_Tag.Quiet
                               : bar.Atr_Ratio > Settings.Expanded_Atr_Ratio ? Volatility_Tag.Expanded
                               : Volatility_Tag.Normal;
            }
            _same_slot_baseline.Record(bar.Slot_Index, bar.Globex_Day, bar.Atr, bar.Volume);

            // auction state at the close
            bar.Session_Cvd_At_Close = Session_Cvd;
            bar.Hour_Cvd_At_Close = Hour_Cvd;
            if (Session_Profile != null && Session_Profile.Has_Bars)
            {
                bar.Session_Poc_At_Close = Session_Profile.Poc;
                bar.Session_Vah_At_Close = Session_Profile.Vah;
                bar.Session_Val_At_Close = Session_Profile.Val;
            }
            if (Developing_Hour_Profile != null && Developing_Hour_Profile.Has_Bars)
                bar.Developing_Hour_Poc_At_Close = Developing_Hour_Profile.Poc;

            _five_minute_bars.Add(bar);
            if (_five_minute_bars.Count > Settings.Five_Minute_Bars_To_Keep)
                _five_minute_bars.RemoveRange(0, _five_minute_bars.Count - Settings.Five_Minute_Bars_To_Keep);

            // 60-minute efficiency (net move ÷ total close-to-close travel), recorded per phase for its own cutoffs
            var window_bars = Bars_In_Window(bar, Settings.Regime_Window_Minutes);
            bar.Bars_In_60_Minute_Window = window_bars.Count;
            if (window_bars.Count >= Settings.Regime_Window_Bars_Needed)
            {
                bar.Efficiency_60_Minutes = Efficiency_Of(window_bars);
                _efficiency_baseline.Record(bar.Phase, bar.Globex_Day, bar.Efficiency_60_Minutes);
            }
            return bar;
        }

        /// <summary>Closed 5-minute bars that started inside the last N minutes ending with this bar (this bar included).</summary>
        public List<Five_Minute_Bar> Bars_In_Window(Five_Minute_Bar last_bar, int window_minutes)
        {
            var window_bars = new List<Five_Minute_Bar>();
            DateTime earliest_start = last_bar.Start_Et.AddMinutes(5 - window_minutes);
            for (int k = _five_minute_bars.Count - 1; k >= 0; k--)
            {
                var candidate = _five_minute_bars[k];
                if (candidate.Start_Et > last_bar.Start_Et) continue;
                if (candidate.Start_Et < earliest_start) break;
                window_bars.Add(candidate);
            }
            window_bars.Reverse();
            return window_bars;
        }

        public static decimal Efficiency_Of(List<Five_Minute_Bar> window_bars)
        {
            if (window_bars == null || window_bars.Count == 0) return 0;
            decimal previous_close = window_bars[0].Open;
            decimal total_travel = 0;
            foreach (var bar in window_bars)
            {
                total_travel += Math.Abs(bar.Close - previous_close);
                previous_close = bar.Close;
            }
            decimal net_move = Math.Abs(window_bars[window_bars.Count - 1].Close - window_bars[0].Open);
            return total_travel > 0 ? net_move / total_travel : 0;
        }

        #endregion

        // =====================================================================
        #region Baselines (what pieces 2+ ask for)

        public (decimal chop_below, decimal trend_above, bool is_adaptive, int sessions_used) Efficiency_Cutoffs(Session_Phase phase, DateTime globex_day)
        {
            int sessions_used = _efficiency_baseline.Sessions_Before(phase, globex_day);
            var chop_cutoff = _efficiency_baseline.Percentile_Before(phase, globex_day, Settings.Chop_Efficiency_Percentile);
            var trend_cutoff = _efficiency_baseline.Percentile_Before(phase, globex_day, Settings.Trend_Efficiency_Percentile);
            if (chop_cutoff.HasValue && trend_cutoff.HasValue) return (chop_cutoff.Value, trend_cutoff.Value, true, sessions_used);
            return (Settings.Chop_Efficiency_Fallback, Settings.Trend_Efficiency_Fallback, false, sessions_used);
        }

        public (int size, int sessions_used, bool is_adaptive) Big_Trade_Size_At(DateTime time_utc)
        {
            DateTime time_et = Clock.To_Eastern(time_utc);
            return Trade_Sizes.Big_Trade_Size_For(Market_Clock.Globex_Day_Of(time_et), Market_Clock.Phase_Of(time_et));
        }

        /// <summary>Wrapper calls this for every trade it sees (history and live), before classifying big ones.</summary>
        public void Record_Trade_Size(DateTime time_utc, decimal trade_size)
        {
            DateTime time_et = Clock.To_Eastern(time_utc);
            Trade_Sizes.Add_Trade(Market_Clock.Globex_Day_Of(time_et), Market_Clock.Phase_Of(time_et), trade_size);
        }

        public void Record_Trade_Resize(DateTime time_utc, decimal old_size, decimal new_size)
        {
            DateTime time_et = Clock.To_Eastern(time_utc);
            Trade_Sizes.Resize_Trade(Market_Clock.Globex_Day_Of(time_et), Market_Clock.Phase_Of(time_et), old_size, new_size);
        }

        #endregion

        // =====================================================================
        #region Level list

        /// <summary>Every level the read can use right now, rounded to tick. Built from completed state only
        /// (the developing 1H / 15m / 5m profiles move every bar, so only the session and week value develop).</summary>
        public List<Market_Level> Build_Levels(DateTime now_utc)
        {
            var levels = new List<Market_Level>();
            void Add(string name, string group, Level_Kind kind, decimal price, Profile_Kind? profile = null)
            {
                if (price > 0) levels.Add(new Market_Level { Name = name, Group = group, Kind = kind, Profile = profile, Price = Round_To_Tick(price) });
            }
            void Add_Value(Volume_Profile profile, string group)
            {
                if (profile == null || !profile.Has_Bars) return;
                string label = profile.Label;
                Add(label + " POC", group, Level_Kind.Profile_Value, profile.Poc, profile.Kind);
                Add(label + " VAH", group, Level_Kind.Profile_Value, profile.Vah, profile.Kind);
                Add(label + " VAL", group, Level_Kind.Profile_Value, profile.Val, profile.Kind);
            }

            // profiles, slowest first
            Add_Value(Weekly_Profile, "Weekly");
            Add_Value(Prior_Week_Profile, "Prior week");
            Add_Value(Prior_Day_Profile, "Prior day");
            Add_Value(Session_Profile, "Session");
            foreach (var profile in _completed_hour_profiles) Add_Value(profile, "1H");
            foreach (var profile in _completed_fifteen_minute_profiles) Add_Value(profile, "15m");
            foreach (var profile in _completed_five_minute_profiles) Add_Value(profile, "5m");

            // opens
            foreach (var open in _opens_today) Add(open.Key, "Open", Level_Kind.Open, open.Value);
            Add("Weekly open", "Open", Level_Kind.Open, Weekly_Open);

            // extremes
            if (Session_Profile != null && Session_Profile.Has_Bars)
            {
                Add("Session high", "Extreme", Level_Kind.Extreme, Session_Profile.High);
                Add("Session low", "Extreme", Level_Kind.Extreme, Session_Profile.Low);
            }
            if (Has_Asia_Range && Current_Phase != Session_Phase.Asia)   // during Asia these are the session high / low
            {
                Add("Asia high", "Extreme", Level_Kind.Extreme, Asia_High);
                Add("Asia low", "Extreme", Level_Kind.Extreme, Asia_Low);
            }
            if (Prior_Day_Profile != null)
            {
                Add("PD high", "Extreme", Level_Kind.Extreme, Prior_Day_Profile.High);
                Add("PD low", "Extreme", Level_Kind.Extreme, Prior_Day_Profile.Low);
            }
            if (Weekly_Profile != null && Weekly_Profile.Has_Bars)
            {
                Add("Week high", "Extreme", Level_Kind.Extreme, Weekly_Profile.High);
                Add("Week low", "Extreme", Level_Kind.Extreme, Weekly_Profile.Low);
            }
            if (Prior_Week_Profile != null)
            {
                Add("Prior week high", "Extreme", Level_Kind.Extreme, Prior_Week_Profile.High);
                Add("Prior week low", "Extreme", Level_Kind.Extreme, Prior_Week_Profile.Low);
            }
            Add("4H mid", "4H", Level_Kind.Range_Midpoint, Last_Four_Hour_Midpoint);

            // gamma (live feed, then manual) and extra key levels
            levels.AddRange(Gamma_Feed.Levels_For(Last_Bar_Time_Utc, Last_Close, now_utc).Select(level => { level.Price = Round_To_Tick(level.Price); return level; }));
            if (Settings.Manual_Call_Wall > 0) levels.Add(new Market_Level { Name = "Manual call wall", Group = "Gamma", Kind = Level_Kind.Gamma_Wall, Price = Round_To_Tick(Settings.Manual_Call_Wall), Is_Gamma_Wall = true, Gamma_Source = "manual" });
            if (Settings.Manual_Put_Wall > 0) levels.Add(new Market_Level { Name = "Manual put wall", Group = "Gamma", Kind = Level_Kind.Gamma_Wall, Price = Round_To_Tick(Settings.Manual_Put_Wall), Is_Gamma_Wall = true, Gamma_Source = "manual" });
            if (Settings.Manual_Gamma_Flip > 0) levels.Add(new Market_Level { Name = "Manual gamma flip", Group = "Gamma", Kind = Level_Kind.Gamma_Flip, Price = Round_To_Tick(Settings.Manual_Gamma_Flip), Gamma_Source = "manual" });
            Add("Key level 1", "Key", Level_Kind.Manual, Settings.Extra_Level_1);
            Add("Key level 2", "Key", Level_Kind.Manual, Settings.Extra_Level_2);
            return levels;
        }

        public decimal Effective_Gamma_Flip(DateTime now_utc) =>
            Gamma_Feed.Effective_Gamma_Flip(Last_Bar_Time_Utc, Last_Close, now_utc, Settings.Manual_Gamma_Flip);

        #endregion

        // =====================================================================
        #region Helpers

        public decimal Round_To_Tick(decimal price) => Math.Round(price / Tick_Size) * Tick_Size;

        public static string Price_Text(decimal price) => price.ToString("0.##", CultureInfo.InvariantCulture);

        #endregion
    }
}
