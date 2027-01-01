// Market Read — the Acceptance vs Denial engine, moved inside Market Read as its entry engine.
// Same scoring as the standalone indicator (time, volume, big trades, delta, CVD, retest, gamma), run on the
// A and B zones of the level map. Added here: absorption and exhaustion, the two behaviours of the core setup.
//   absorption = heavy aggression into the level (big prints / strong delta) while price fails to extend past it
//   exhaustion = the last push into the level trades on fading volume and fading delta, then turns back

using System;
using System.Collections.Generic;
using System.Linq;

namespace MarketRead.Core
{
    public class Zone_Memory
    {
        public int Times_Denied;
        public int Times_Accepted;
        public int Last_Accepted_Direction;
    }

    public class Level_Case
    {
        public Level_Zone Zone;
        public string Zone_Key = "", Zone_Label = "";
        public decimal Level_Price;
        public Zone_Tier Tier;
        public int Times_Denied_Before;
        public int Push_Direction;              // +1 pushing up into / through the level, -1 pushing down
        public int Open_Bar;                    // chart bar index
        public DateTime Open_Time_Et;
        public int Bars_In_Case;
        public decimal Probe_Extreme;
        public bool Probed_Beyond, Has_Closed_Beyond_Once;
        public int Consecutive_Closes_Beyond, Consecutive_Closes_Back;
        public decimal Delta_Sum, Absolute_Delta_Sum, Push_Delta_Sum;
        public decimal Volume_Beyond, Volume_Total;
        public decimal Push_Big_Volume, Opposing_Big_Volume;
        public decimal Cvd_Factor, Retest_Factor;
        public decimal F_Time, F_Volume, F_Big, F_Delta, F_Cvd, F_Retest, F_Gamma;
        public decimal Score;
        public string Verdict = "";             // "", accept, deny, none
        public string Behavior = "";            // absorption, exhaustion or "" (plain acceptance / denial)
        public int Verdict_Bar = -1;
        public DateTime Verdict_Time_Et;
        public decimal Verdict_Close;
        public Session_Phase Phase;

        // per-bar history inside the case, for exhaustion
        public readonly List<(decimal volume, decimal push_delta, bool new_extreme)> Case_Bars = new List<(decimal, decimal, bool)>();
        public bool Exhaustion_Seen;

        public int Trade_Direction => Verdict == "accept" ? Push_Direction : Verdict == "deny" ? -Push_Direction : 0;
        public string Verdict_Text => Behavior != "" ? Behavior : Verdict == "accept" ? "acceptance" : Verdict == "deny" ? "denial" : "no verdict";
    }

    public class Acceptance_Denial_Engine
    {
        private readonly Market_Read_Settings _settings;
        private readonly Dictionary<string, Zone_Memory> _zone_memory = new Dictionary<string, Zone_Memory>();
        private readonly Dictionary<string, int> _last_case_finish_bar = new Dictionary<string, int>();
        private readonly List<Level_Case> _open_cases = new List<Level_Case>();
        private readonly List<decimal> _recent_absolute_delta = new List<decimal>();
        private DateTime _memory_day = DateTime.MinValue;

        public Acceptance_Denial_Engine(Market_Read_Settings settings) { _settings = settings; }

        public IReadOnlyList<Level_Case> Open_Cases => _open_cases;
        public readonly List<Level_Case> Finished_Cases_Today = new List<Level_Case>();

        public Zone_Memory Memory_For(string zone_key)
        {
            if (!_zone_memory.TryGetValue(zone_key, out var memory)) _zone_memory[zone_key] = memory = new Zone_Memory();
            return memory;
        }

        private decimal Tick_Size => _settings.Tick_Size > 0 ? _settings.Tick_Size : 0.25m;

        /// <summary>Runs one closed chart bar against the tradeable zones. Returns the cases that reached a verdict on this bar.</summary>
        public List<Level_Case> Process_Bar(Input_Bar bar, DateTime bar_time_et, decimal previous_close, List<Level_Zone> zones,
                                            decimal five_minute_atr, decimal gamma_flip)
        {
            var finished_cases = new List<Level_Case>();
            DateTime globex_day = Market_Clock.Globex_Day_Of(bar_time_et);
            if (globex_day != _memory_day)
            {
                // zone memory and open cases are per session, like the standalone indicator
                _memory_day = globex_day;
                _zone_memory.Clear();
                _open_cases.Clear();
                Finished_Cases_Today.Clear();
            }
            decimal atr = Math.Max(Tick_Size * 4, five_minute_atr);
            decimal touch_tolerance = _settings.Touch_Tolerance_Ticks * Tick_Size;

            // 1) update open cases
            foreach (var level_case in _open_cases.ToList())
            {
                Update_Case(level_case, bar, bar_time_et, touch_tolerance, atr, gamma_flip);
                if (level_case.Verdict != "") { _open_cases.Remove(level_case); Finish_Case(level_case, bar, bar_time_et); finished_cases.Add(level_case); }
            }

            // 2) open new cases at tradeable zones the bar touched, coming from one side
            foreach (var zone in zones.Where(z => z.Is_Tradeable))
            {
                if (_open_cases.Any(c => c.Zone_Key == zone.Key)) continue;
                if (_last_case_finish_bar.TryGetValue(zone.Key, out var finished_at) && bar.Chart_Bar_Index - finished_at < _settings.Case_Cooldown_Bars) continue;
                bool bar_touches = bar.High >= zone.Price - touch_tolerance && bar.Low <= zone.Price + touch_tolerance;
                if (!bar_touches || previous_close <= 0) continue;
                int push_direction = previous_close > zone.Price + touch_tolerance ? -1 : previous_close < zone.Price - touch_tolerance ? 1 : 0;
                if (push_direction == 0) continue;

                var memory = Memory_For(zone.Key);
                var new_case = new Level_Case
                {
                    Zone = zone, Zone_Key = zone.Key, Zone_Label = zone.Label, Level_Price = zone.Price, Tier = zone.Tier,
                    Times_Denied_Before = memory.Times_Denied, Push_Direction = push_direction,
                    Open_Bar = bar.Chart_Bar_Index, Open_Time_Et = bar_time_et, Phase = Market_Clock.Phase_Of(bar_time_et),
                    Probe_Extreme = push_direction == 1 ? bar.High : bar.Low,
                };
                _open_cases.Add(new_case);
                Update_Case(new_case, bar, bar_time_et, touch_tolerance, atr, gamma_flip);
                if (new_case.Verdict != "") { _open_cases.Remove(new_case); Finish_Case(new_case, bar, bar_time_et); finished_cases.Add(new_case); }
            }

            _recent_absolute_delta.Add(Math.Abs(bar.Delta));
            if (_recent_absolute_delta.Count > 120) _recent_absolute_delta.RemoveAt(0);
            return finished_cases;
        }

        private void Update_Case(Level_Case level_case, Input_Bar bar, DateTime bar_time_et, decimal touch_tolerance, decimal atr, decimal gamma_flip)
        {
            int push = level_case.Push_Direction;
            decimal level = level_case.Level_Price;
            level_case.Bars_In_Case++;

            // probe extreme, and CVD confirm / divergence on new extremes
            decimal bar_extreme = push == 1 ? bar.High : bar.Low;
            bool made_new_extreme = push == 1 ? bar_extreme > level_case.Probe_Extreme : bar_extreme < level_case.Probe_Extreme;
            if (made_new_extreme || level_case.Bars_In_Case == 1)
            {
                level_case.Probe_Extreme = push == 1 ? Math.Max(level_case.Probe_Extreme, bar_extreme) : Math.Min(level_case.Probe_Extreme, bar_extreme);
                level_case.Cvd_Factor = bar.Delta * push > 0 ? 1m : -1m;
            }
            if (push * (level_case.Probe_Extreme - level) > 0) level_case.Probed_Beyond = true;

            // closes beyond / back
            decimal close_distance_beyond = push * (bar.Close - level);
            if (close_distance_beyond > touch_tolerance) { level_case.Consecutive_Closes_Beyond++; level_case.Consecutive_Closes_Back = 0; level_case.Has_Closed_Beyond_Once = true; }
            else if (close_distance_beyond < -touch_tolerance) { level_case.Consecutive_Closes_Back++; level_case.Consecutive_Closes_Beyond = 0; }

            // retest: after a close beyond, price comes back to the level
            if (level_case.Has_Closed_Beyond_Once && level_case.Bars_In_Case > 1)
            {
                bool came_back_to_level = push == 1 ? bar.Low <= level + touch_tolerance : bar.High >= level - touch_tolerance;
                if (came_back_to_level) level_case.Retest_Factor = close_distance_beyond > 0 ? 1m : -1m;
            }

            // delta and volume beyond the level
            level_case.Delta_Sum += bar.Delta;
            level_case.Absolute_Delta_Sum += Math.Abs(bar.Delta);
            level_case.Push_Delta_Sum += push * bar.Delta;
            if (bar.Price_Levels != null && bar.Price_Levels.Count > 0)
                foreach (var price_level in bar.Price_Levels)
                {
                    level_case.Volume_Total += price_level.Volume;
                    if (push * (price_level.Price - level) > 0) level_case.Volume_Beyond += price_level.Volume;
                }
            else
            {
                level_case.Volume_Total += bar.Volume;
                if (push * (bar.Close - level) > 0) level_case.Volume_Beyond += bar.Volume;
            }

            // big trades at or beyond the level
            if (bar.Big_Trades != null)
                foreach (var print in bar.Big_Trades)
                {
                    bool near_or_beyond = push * (print.Price - level) >= -touch_tolerance - atr * 0.25m;
                    if (!near_or_beyond) continue;
                    if (print.Direction == push) level_case.Push_Big_Volume += print.Volume;
                    else if (print.Direction == -push) level_case.Opposing_Big_Volume += print.Volume;
                }

            Score_Case(level_case, bar, gamma_flip);

            // exhaustion evidence: a new extreme made on fading volume and fading push delta
            decimal push_delta = push * bar.Delta;
            if (made_new_extreme && level_case.Case_Bars.Count >= 2)
            {
                decimal earlier_average_volume = level_case.Case_Bars.Average(b => b.volume);
                decimal earlier_best_push_delta = level_case.Case_Bars.Max(b => b.push_delta);
                if (bar.Volume <= _settings.Exhaustion_Volume_Fade * earlier_average_volume && push_delta <= 0.5m * Math.Max(0, earlier_best_push_delta))
                    level_case.Exhaustion_Seen = true;
            }
            level_case.Case_Bars.Add((bar.Volume, push_delta, made_new_extreme));

            // verdicts
            bool closed_on_origin_side = push * (bar.Close - level) < -touch_tolerance;
            decimal typical_absolute_delta = _recent_absolute_delta.Count >= 20 ? Stats.Median(_recent_absolute_delta) : 0;
            bool heavy_aggression = level_case.Push_Big_Volume > 0
                || (typical_absolute_delta > 0 && level_case.Push_Delta_Sum >= 1.5m * typical_absolute_delta * level_case.Bars_In_Case && level_case.Push_Delta_Sum > 0);
            bool failed_to_extend = push * (level_case.Probe_Extreme - level) <= _settings.Absorption_Max_Extension_Atr * atr;

            if (heavy_aggression && failed_to_extend && closed_on_origin_side)
                Set_Verdict(level_case, "deny", "absorption", bar, bar_time_et);
            else if (level_case.Exhaustion_Seen && closed_on_origin_side)
                Set_Verdict(level_case, "deny", "exhaustion", bar, bar_time_et);
            else if (level_case.Score >= _settings.Accept_Score_Needed && level_case.Consecutive_Closes_Beyond >= _settings.Accept_Closes_Needed)
                Set_Verdict(level_case, "accept", "", bar, bar_time_et);
            else if (level_case.Score <= -_settings.Deny_Score_Needed && closed_on_origin_side)
                Set_Verdict(level_case, "deny", "", bar, bar_time_et);
            else if (level_case.Bars_In_Case >= _settings.Verdict_Window_Bars || Math.Abs(bar.Close - level) > atr * 3m)
                Set_Verdict(level_case, "none", "", bar, bar_time_et);
        }

        private void Score_Case(Level_Case level_case, Input_Bar bar, decimal gamma_flip)
        {
            int push = level_case.Push_Direction;
            static decimal Clamp(decimal value, decimal low, decimal high) => value < low ? low : value > high ? high : value;

            level_case.F_Time = level_case.Consecutive_Closes_Beyond > 0 ? Clamp((decimal)level_case.Consecutive_Closes_Beyond / Math.Max(1, _settings.Accept_Closes_Needed), 0, 1)
                              : level_case.Consecutive_Closes_Back > 0 ? -Clamp(level_case.Consecutive_Closes_Back / 2m, 0, 1) : 0;

            level_case.F_Volume = level_case.Probed_Beyond && level_case.Volume_Total > 0
                ? Clamp((level_case.Volume_Beyond / level_case.Volume_Total - 0.35m) / 0.35m, -1, 1) : 0;

            bool closing_beyond = push * (bar.Close - level_case.Level_Price) > 0;
            level_case.F_Big = level_case.Push_Big_Volume > 0 ? (closing_beyond ? 1m : -1m) : 0;
            if (level_case.Opposing_Big_Volume > level_case.Push_Big_Volume) level_case.F_Big = Math.Min(level_case.F_Big, -0.6m);

            decimal normalized_delta = level_case.Absolute_Delta_Sum > 0 ? push * level_case.Delta_Sum / level_case.Absolute_Delta_Sum : 0;
            level_case.F_Delta = closing_beyond ? normalized_delta : -Math.Abs(normalized_delta);
            level_case.F_Cvd = level_case.Cvd_Factor;
            level_case.F_Retest = level_case.Retest_Factor;

            if (gamma_flip > 0)
            {
                bool positive_gamma = bar.Close > gamma_flip;
                level_case.F_Gamma = positive_gamma ? (level_case.Zone != null && level_case.Zone.Has_Gamma_Wall ? -1m : -0.5m) : 0.5m;
            }
            else level_case.F_Gamma = 0;

            decimal score = _settings.Weight_Time * level_case.F_Time + _settings.Weight_Volume * level_case.F_Volume
                          + _settings.Weight_Big_Trades * level_case.F_Big + _settings.Weight_Delta * level_case.F_Delta
                          + _settings.Weight_Cvd * level_case.F_Cvd + _settings.Weight_Retest * level_case.F_Retest
                          + _settings.Weight_Gamma * level_case.F_Gamma;
            decimal total_weight = _settings.Weight_Time + _settings.Weight_Volume + _settings.Weight_Big_Trades + _settings.Weight_Delta
                                 + _settings.Weight_Cvd + _settings.Weight_Retest + _settings.Weight_Gamma;
            if (total_weight > 0) score = score * 100m / total_weight;
            if (score < 0) score *= 1m + (level_case.Tier == Zone_Tier.A ? 0.15m : 0m) + 0.10m * Math.Min(level_case.Times_Denied_Before, 3);
            level_case.Score = Clamp(score, -100, 100);
        }

        private static void Set_Verdict(Level_Case level_case, string verdict, string behavior, Input_Bar bar, DateTime bar_time_et)
        {
            level_case.Verdict = verdict;
            level_case.Behavior = behavior;
            level_case.Verdict_Bar = bar.Chart_Bar_Index;
            level_case.Verdict_Time_Et = bar_time_et;
            level_case.Verdict_Close = bar.Close;
        }

        private void Finish_Case(Level_Case level_case, Input_Bar bar, DateTime bar_time_et)
        {
            _last_case_finish_bar[level_case.Zone_Key] = bar.Chart_Bar_Index;
            var memory = Memory_For(level_case.Zone_Key);
            if (level_case.Verdict == "accept") { memory.Times_Accepted++; memory.Last_Accepted_Direction = level_case.Push_Direction; }
            else if (level_case.Verdict == "deny") memory.Times_Denied++;
            Finished_Cases_Today.Add(level_case);
            if (Finished_Cases_Today.Count > 500) Finished_Cases_Today.RemoveAt(0);
        }
    }
}
