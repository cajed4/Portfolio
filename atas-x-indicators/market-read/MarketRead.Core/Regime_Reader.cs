// Market Read — regime: what kind of market is this? Trend, Range or Chop, plus Unclear (the measures split)
// and Forming (not enough data yet). Read on closed 5-minute bars over the last 60 minutes.
// Range and Chop look alike on a chart; what separates them is whether the edges are respected and
// whether price actually travels between them.

using System;
using System.Collections.Generic;
using System.Linq;

namespace MarketRead.Core
{
    public enum Market_Regime { Forming, Unclear, Trend, Range, Chop }

    public class Regime_Measure
    {
        public string Name;
        public string Value_Text;
        public bool Votes_Trend, Votes_Range, Votes_Chop;
        public bool Is_Measured = true;
        public string Vote_Text
        {
            get
            {
                if (!Is_Measured) return "n/a";
                var votes = new List<string>();
                if (Votes_Trend) votes.Add("trend");
                if (Votes_Range) votes.Add("range");
                if (Votes_Chop) votes.Add("chop");
                return votes.Count == 0 ? "none" : string.Join("/", votes);
            }
        }
    }

    public class Regime_Read
    {
        public Market_Regime Regime = Market_Regime.Forming;     // what the panel shows
        public Market_Regime Candidate = Market_Regime.Forming;  // what this bar alone says
        public Market_Regime Confirmed = Market_Regime.Forming;  // the last regime that held for 3 closes
        public int Pending_Closes;                               // closes the candidate has held while different from confirmed
        public int Held_Closes;                                  // closes the shown regime has held
        public string Forming_Reason = "";
        public Volatility_Tag Volatility = Volatility_Tag.Unknown;
        public List<Regime_Measure> Measures = new List<Regime_Measure>();
        public int Trend_Votes, Range_Votes, Chop_Votes, Measured_Rows, Rows_Needed;
        public decimal Efficiency = -1, Value_Overlap = -1;
        public int Poc_Crosses;
        public decimal Window_High, Window_Low;
        public int Upper_Edge_Denials, Lower_Edge_Denials;
        public bool Edges_Pierced_Both_Ways;
        public int Hour_Value_Stepping;                          // +1 stepping up, -1 down, 0 not stepping

        public string Regime_Text => Regime.ToString().ToUpperInvariant();
        public string Disagreement_Text =>
            Regime == Market_Regime.Unclear
                ? string.Join(", ", Measures.Where(m => m.Is_Measured).Select(m => $"{m.Name}: {m.Vote_Text}"))
                : "";
    }

    public class Regime_Reader
    {
        private readonly Market_Read_Settings _settings;
        private Market_Regime _confirmed = Market_Regime.Forming;
        private Market_Regime _pending = Market_Regime.Forming;
        private int _pending_closes, _held_closes;

        public Regime_Reader(Market_Read_Settings settings) { _settings = settings; }

        public Regime_Read Last_Read { get; private set; } = new Regime_Read();

        /// <summary>Call on every closed 5-minute bar.</summary>
        public Regime_Read Update(Market_Data_Foundation foundation, Five_Minute_Bar last_bar, decimal gamma_flip, Acceptance_Denial_Engine engine,
                                  List<Level_Zone> zones, decimal call_wall, decimal put_wall)
        {
            var read = new Regime_Read { Volatility = last_bar.Volatility };
            var window_bars = foundation.Bars_In_Window(last_bar, _settings.Regime_Window_Minutes);
            decimal atr = Math.Max(_settings.Tick_Size * 4, last_bar.Atr);

            // ---- Forming: right after the Asia / London / NY opens, or too few bars in the window
            DateTime bar_close_et = last_bar.Start_Et.AddMinutes(5);
            int minute_of_day = bar_close_et.Hour * 60 + bar_close_et.Minute;
            foreach (var (open_name, open_minute) in new[] { ("Asia open", 20 * 60), ("London open", 2 * 60), ("NY open", 9 * 60 + 30) })
                if (minute_of_day > open_minute && minute_of_day <= open_minute + _settings.Forming_Minutes_After_Open)
                    read.Forming_Reason = $"{open_name} forming";
            if (window_bars.Count < _settings.Regime_Window_Bars_Needed)
                read.Forming_Reason = $"only {window_bars.Count}/{_settings.Regime_Window_Bars_Needed} bars in the last hour";

            Measure_All(read, foundation, last_bar, window_bars, atr, gamma_flip, engine, zones, call_wall, put_wall);
            read.Candidate = read.Forming_Reason != "" ? Market_Regime.Forming : Decide(read);

            // ---- 3-close hold so the label doesn't flicker (Forming applies at once)
            if (read.Candidate == Market_Regime.Forming)
            {
                read.Regime = Market_Regime.Forming;
                _pending = Market_Regime.Forming;
                _pending_closes = 0;
                _confirmed = Market_Regime.Forming;
                _held_closes = 0;
            }
            else if (read.Candidate == _confirmed)
            {
                _held_closes++;
                _pending_closes = 0;
                read.Regime = _confirmed;
            }
            else
            {
                _pending_closes = read.Candidate == _pending ? _pending_closes + 1 : 1;
                _pending = read.Candidate;
                if (_pending_closes >= _settings.Regime_Hold_Closes)
                {
                    _confirmed = read.Candidate;
                    _held_closes = _pending_closes;
                    _pending_closes = 0;
                    read.Regime = _confirmed;
                }
                else read.Regime = Market_Regime.Unclear;   // a new regime is pending: Unclear until it holds
            }
            read.Confirmed = _confirmed;
            read.Pending_Closes = _pending_closes;
            read.Held_Closes = read.Regime == _confirmed ? _held_closes : 0;
            Last_Read = read;
            return read;
        }

        private void Measure_All(Regime_Read read, Market_Data_Foundation foundation, Five_Minute_Bar last_bar, List<Five_Minute_Bar> window_bars,
                                 decimal atr, decimal gamma_flip, Acceptance_Denial_Engine engine, List<Level_Zone> zones, decimal call_wall, decimal put_wall)
        {
            // 1) efficiency against this phase's own cutoffs
            var efficiency_row = new Regime_Measure { Name = "efficiency" };
            if (window_bars.Count >= 2)
            {
                read.Efficiency = Market_Data_Foundation.Efficiency_Of(window_bars);
                var (chop_below, trend_above, _, _) = foundation.Efficiency_Cutoffs(last_bar.Phase, last_bar.Globex_Day);
                efficiency_row.Value_Text = $"Eff {read.Efficiency:0.00}";
                efficiency_row.Votes_Trend = read.Efficiency > trend_above;
                efficiency_row.Votes_Chop = read.Efficiency < chop_below;
                efficiency_row.Votes_Range = !efficiency_row.Votes_Trend && !efficiency_row.Votes_Chop;
            }
            else efficiency_row.Is_Measured = false;
            read.Measures.Add(efficiency_row);

            // 2) overlap of the last 3 completed 1H value areas, and whether they step one way
            var overlap_row = new Regime_Measure { Name = "1H value" };
            var hours = foundation.Completed_Hour_Profiles.Where(h => h.Has_Bars).ToList();
            if (hours.Count >= 3)
            {
                var last_three = hours.Skip(hours.Count - 3).ToList();
                read.Value_Overlap = (Volume_Profile.Value_Area_Overlap(last_three[0], last_three[1]) + Volume_Profile.Value_Area_Overlap(last_three[1], last_three[2])) / 2m;
                bool stepping_up = last_three[1].Poc > last_three[0].Poc && last_three[2].Poc > last_three[1].Poc && last_three[2].Val > last_three[0].Val;
                bool stepping_down = last_three[1].Poc < last_three[0].Poc && last_three[2].Poc < last_three[1].Poc && last_three[2].Vah < last_three[0].Vah;
                read.Hour_Value_Stepping = stepping_up ? 1 : stepping_down ? -1 : 0;
                overlap_row.Value_Text = $"1H value overlap {read.Value_Overlap:P0}" + (stepping_up ? " stepping up" : stepping_down ? " stepping down" : "");
                overlap_row.Votes_Trend = read.Value_Overlap < _settings.Trend_Overlap_Below && read.Hour_Value_Stepping != 0;
                overlap_row.Votes_Range = overlap_row.Votes_Chop = read.Value_Overlap > _settings.Balance_Overlap_Above;
            }
            else overlap_row.Is_Measured = false;
            read.Measures.Add(overlap_row);

            // 3) crosses of the developing 1H POC (a cross needs price to clear the POC by a slice of ATR)
            var cross_row = new Regime_Measure { Name = "POC crosses" };
            int crosses = 0, side = 0;
            decimal buffer = _settings.Poc_Cross_Buffer_Atr * atr;
            foreach (var bar in window_bars)
            {
                if (bar.Developing_Hour_Poc_At_Close <= 0) continue;
                int bar_side = bar.Close > bar.Developing_Hour_Poc_At_Close + buffer ? 1 : bar.Close < bar.Developing_Hour_Poc_At_Close - buffer ? -1 : 0;
                if (bar_side == 0) continue;
                if (side != 0 && bar_side != side) crosses++;
                side = bar_side;
            }
            read.Poc_Crosses = crosses;
            cross_row.Value_Text = $"{crosses} POC crosses";
            cross_row.Votes_Trend = crosses <= 1;
            cross_row.Votes_Range = crosses >= 2 && crosses <= 3;
            cross_row.Votes_Chop = crosses >= 4;
            read.Measures.Add(cross_row);

            // 4) edges: the hour's high and low. Range = both tested 2+ times and denied; Chop = pierced both ways.
            var edge_row = new Regime_Measure { Name = "edges" };
            read.Window_High = window_bars.Max(b => b.High);
            read.Window_Low = window_bars.Min(b => b.Low);
            decimal edge_tolerance = _settings.Edge_Test_Atr * atr;
            int upper_denials = 0, lower_denials = 0, new_highs = 0, new_lows = 0, failed_breaks_up = 0, failed_breaks_down = 0;
            decimal running_high = window_bars[0].High, running_low = window_bars[0].Low;
            for (int k = 0; k < window_bars.Count; k++)
            {
                var bar = window_bars[k];
                if (bar.High >= read.Window_High - edge_tolerance && bar.Close < read.Window_High - edge_tolerance) upper_denials++;
                if (bar.Low <= read.Window_Low + edge_tolerance && bar.Close > read.Window_Low + edge_tolerance) lower_denials++;
                if (k > 0)
                {
                    if (bar.High > running_high) { new_highs++; if (bar.Close < running_high) failed_breaks_up++; }
                    if (bar.Low < running_low) { new_lows++; if (bar.Close > running_low) failed_breaks_down++; }
                }
                running_high = Math.Max(running_high, bar.High);
                running_low = Math.Min(running_low, bar.Low);
            }
            // denials the Acceptance vs Denial engine logged at zones sitting on these edges count too
            foreach (var finished in engine.Finished_Cases_Today.Where(c => c.Verdict == "deny" && c.Verdict_Time_Et >= window_bars[0].Start_Et))
            {
                if (Math.Abs(finished.Level_Price - read.Window_High) <= edge_tolerance * 2 && finished.Push_Direction > 0) upper_denials++;
                if (Math.Abs(finished.Level_Price - read.Window_Low) <= edge_tolerance * 2 && finished.Push_Direction < 0) lower_denials++;
            }
            read.Upper_Edge_Denials = upper_denials;
            read.Lower_Edge_Denials = lower_denials;
            read.Edges_Pierced_Both_Ways = failed_breaks_up >= 1 && failed_breaks_down >= 1;
            bool one_way_progress = (new_highs >= 3 && new_lows <= 1) || (new_lows >= 3 && new_highs <= 1);
            edge_row.Votes_Range = upper_denials >= 2 && lower_denials >= 2;
            edge_row.Votes_Chop = read.Edges_Pierced_Both_Ways && !edge_row.Votes_Range;
            edge_row.Votes_Trend = one_way_progress && !read.Edges_Pierced_Both_Ways;
            edge_row.Value_Text = edge_row.Votes_Range ? $"edges held ({upper_denials} up / {lower_denials} down)"
                                : read.Edges_Pierced_Both_Ways ? "edges pierced both ways"
                                : one_way_progress ? "pushing one way, pullbacks holding" : "edges not tested";
            read.Measures.Add(edge_row);

            // 5) swing size against the width of the hour's range
            var swing_row = new Regime_Measure { Name = "swings" };
            decimal range_width = read.Window_High - read.Window_Low;
            var legs = Swing_Legs(window_bars, 0.5m * atr);
            if (range_width > 0 && legs.Count >= 1)
            {
                decimal average_leg_ratio = legs.Average(leg => Math.Abs(leg)) / range_width;
                decimal up_legs = legs.Where(leg => leg > 0).Sum(), down_legs = -legs.Where(leg => leg < 0).Sum();
                bool one_sided = up_legs >= 2 * down_legs || down_legs >= 2 * up_legs;
                swing_row.Value_Text = $"swings {average_leg_ratio:P0} of range";
                swing_row.Votes_Chop = average_leg_ratio < 0.4m;
                swing_row.Votes_Range = average_leg_ratio >= 0.6m && !one_sided;
                swing_row.Votes_Trend = average_leg_ratio >= 0.5m && one_sided;
            }
            else { swing_row.Value_Text = "no swings"; swing_row.Votes_Chop = true; }
            read.Measures.Add(swing_row);

            // 6) session CVD against price over the hour
            var cvd_row = new Regime_Measure { Name = "CVD" };
            decimal absolute_delta_total = window_bars.Sum(b => Math.Abs(b.Delta));
            if (absolute_delta_total > 0)
            {
                decimal cvd_change = window_bars.Last().Session_Cvd_At_Close - (window_bars.First().Session_Cvd_At_Close - window_bars.First().Delta);
                decimal price_change = window_bars.Last().Close - window_bars.First().Open;
                int sign_flips = 0;
                for (int k = 1; k < window_bars.Count; k++) if (Math.Sign(window_bars[k].Delta) != 0 && Math.Sign(window_bars[k].Delta) != Math.Sign(window_bars[k - 1].Delta)) sign_flips++;
                decimal cvd_strength = Math.Abs(cvd_change) / absolute_delta_total;
                bool slopes_with_price = Math.Sign(cvd_change) == Math.Sign(price_change) && cvd_strength >= 0.25m && Math.Abs(price_change) >= atr;
                cvd_row.Votes_Trend = slopes_with_price;
                cvd_row.Votes_Range = cvd_strength < 0.15m;
                cvd_row.Votes_Chop = !slopes_with_price && sign_flips >= window_bars.Count * 0.6m;
                cvd_row.Value_Text = slopes_with_price ? "CVD slopes with price" : cvd_row.Votes_Range ? "CVD flat" : cvd_row.Votes_Chop ? "CVD flipping" : "CVD mixed";
            }
            else { cvd_row.Is_Measured = false; cvd_row.Value_Text = "no delta"; }
            read.Measures.Add(cvd_row);

            // 7) gamma regime
            var gamma_row = new Regime_Measure { Name = "gamma" };
            if (gamma_flip > 0)
            {
                int flip_crosses = 0, flip_side = 0;
                foreach (var bar in window_bars)
                {
                    int bar_side = bar.Close > gamma_flip ? 1 : -1;
                    if (flip_side != 0 && bar_side != flip_side) flip_crosses++;
                    flip_side = bar_side;
                }
                decimal close = last_bar.Close;
                bool between_walls = (call_wall <= 0 || close < call_wall) && (put_wall <= 0 || close > put_wall);
                gamma_row.Votes_Chop = flip_crosses >= 2 || Math.Abs(close - gamma_flip) < 0.25m * atr;
                gamma_row.Votes_Trend = !gamma_row.Votes_Chop && close < gamma_flip;
                gamma_row.Votes_Range = !gamma_row.Votes_Chop && close > gamma_flip && between_walls;
                gamma_row.Value_Text = gamma_row.Votes_Chop ? "hugging the gamma flip" : close < gamma_flip ? "below the flip (moves amplified)" : "above the flip (moves dampened)";
            }
            else { gamma_row.Is_Measured = false; gamma_row.Value_Text = "no gamma"; }
            read.Measures.Add(gamma_row);

            read.Measured_Rows = read.Measures.Count(m => m.Is_Measured);
            read.Trend_Votes = read.Measures.Count(m => m.Is_Measured && m.Votes_Trend);
            read.Range_Votes = read.Measures.Count(m => m.Is_Measured && m.Votes_Range);
            read.Chop_Votes = read.Measures.Count(m => m.Is_Measured && m.Votes_Chop);
            // "4 of 7", scaled down when rows can't be measured (no delta, no gamma, too few hours)
            read.Rows_Needed = Math.Max(2, (int)Math.Ceiling(_settings.Regime_Rows_Needed * read.Measured_Rows / 7m));
        }

        /// <summary>Net size of each swing leg (zigzag on 5m closes with a reversal threshold).</summary>
        private static List<decimal> Swing_Legs(List<Five_Minute_Bar> bars, decimal reversal_threshold)
        {
            var legs = new List<decimal>();
            if (bars.Count < 2) return legs;
            decimal leg_start = bars[0].Open, extreme = bars[0].Close;
            int direction = 0;
            foreach (var bar in bars)
            {
                decimal price = bar.Close;
                if (direction == 0)
                {
                    if (Math.Abs(price - leg_start) >= reversal_threshold) { direction = Math.Sign(price - leg_start); extreme = price; }
                    continue;
                }
                if (direction * (price - extreme) > 0) extreme = price;
                else if (Math.Abs(price - extreme) >= reversal_threshold)
                {
                    legs.Add(extreme - leg_start);
                    leg_start = extreme;
                    extreme = price;
                    direction = -direction;
                }
            }
            if (direction != 0 && extreme != leg_start) legs.Add(extreme - leg_start);
            return legs;
        }

        private static Market_Regime Decide(Regime_Read read)
        {
            Regime_Measure Row(string name) => read.Measures.First(m => m.Name == name);
            var efficiency = Row("efficiency");
            var value = Row("1H value");
            var cvd = Row("CVD");
            var edges = Row("edges");
            var swings = Row("swings");

            // Trend: efficiency, value stepping and CVD all agree (a row that can't be measured doesn't block it)
            bool trend_core = efficiency.Votes_Trend && (!value.Is_Measured || value.Votes_Trend || read.Hour_Value_Stepping != 0) && (!cvd.Is_Measured || cvd.Votes_Trend);
            if (trend_core && read.Trend_Votes >= read.Rows_Needed) return Market_Regime.Trend;

            // Range: both edges identified and denied, and price rotating between them (edge-to-edge swings or 2–3 POC crosses)
            bool range_core = edges.Votes_Range && (swings.Votes_Range || Row("POC crosses").Votes_Range);
            if (range_core && read.Range_Votes >= read.Rows_Needed) return Market_Regime.Range;

            // Chop: low efficiency and overlapping value that fails the Range test
            bool chop_core = !efficiency.Votes_Trend && (efficiency.Votes_Chop || value.Votes_Chop) && !range_core;
            if (chop_core && read.Chop_Votes >= read.Rows_Needed) return Market_Regime.Chop;

            return Market_Regime.Unclear;
        }
    }
}
