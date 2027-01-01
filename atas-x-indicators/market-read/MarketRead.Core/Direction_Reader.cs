// Market Read — direction: a bias (Long, Short or Neutral) plus the one price event that would flip it.
// Four checks each vote long, short or neutral. There is no confidence grade: the panel shows which checks agree.

using System;
using System.Collections.Generic;
using System.Linq;

namespace MarketRead.Core
{
    public enum Bias { Neutral, Long, Short }

    public class Direction_Check
    {
        public string Name;
        public int Vote;          // +1 long, -1 short, 0 neutral
        public string Reason = "";
    }

    public class Direction_Read
    {
        public Bias Bias = Bias.Neutral;
        public List<Direction_Check> Checks = new List<Direction_Check>();
        public int Agreeing_Checks;
        public string Agreement_Text = "";
        public string Flip_Text = "";
        public decimal Flip_Price;

        // prior-move context (the check that would have caught Nov 5)
        public int Prior_Trend_Direction;               // +1 / -1 after a big directional day, 0 otherwise
        public bool Reversal_Unproven;                  // still "prior trend, reversal unproven"
        public List<string> Reversal_Evidence_Missing = new List<string>();
        public List<string> Reversal_Evidence_Seen = new List<string>();

        public string Bias_Text => Bias.ToString().ToUpperInvariant();
        public string Prior_Move_Text => Prior_Trend_Direction == 0 ? ""
            : Reversal_Unproven ? $"prior trend {(Prior_Trend_Direction > 0 ? "up" : "down")}, reversal unproven (missing: {string.Join(", ", Reversal_Evidence_Missing)})"
            : $"prior {(Prior_Trend_Direction > 0 ? "up" : "down")} trend: reversal evidence seen ({string.Join(", ", Reversal_Evidence_Seen)})";

        /// <summary>True when a trade in this direction fights a prior trend that hasn't been shown to reverse.</summary>
        public bool Is_Counter_Trend_Unproven(int trade_direction) => Reversal_Unproven && Prior_Trend_Direction != 0 && trade_direction == -Prior_Trend_Direction;
    }

    public class Direction_Reader
    {
        private readonly Market_Read_Settings _settings;
        private readonly List<decimal> _earlier_day_ranges = new List<decimal>();
        private DateTime _ranges_recorded_for = DateTime.MinValue;

        public Direction_Reader(Market_Read_Settings settings) { _settings = settings; }

        public Direction_Read Last_Read { get; private set; } = new Direction_Read();

        public Direction_Read Update(Market_Data_Foundation foundation, Five_Minute_Bar last_bar, Acceptance_Denial_Engine engine, Points_Of_Interest_Tracker points)
        {
            var read = new Direction_Read();
            var session = foundation.Session_Profile;
            var prior_day = foundation.Prior_Day_Profile;
            var weekly = foundation.Weekly_Profile;
            decimal price = last_bar.Close;
            decimal atr = Math.Max(_settings.Tick_Size * 4, last_bar.Atr);
            int session_bars = foundation.Five_Minute_Bars.Count(b => b.Globex_Day == foundation.Current_Globex_Day);
            bool session_value_ready = session != null && session.Has_Bars && session_bars >= _settings.Session_Value_Minimum_Bars;

            // keep the prior days' ranges, to know whether yesterday was a big day
            if (prior_day != null && prior_day.Has_Bars && _ranges_recorded_for != foundation.Current_Globex_Day)
            {
                _ranges_recorded_for = foundation.Current_Globex_Day;
                _earlier_day_ranges.Add(prior_day.High - prior_day.Low);
                if (_earlier_day_ranges.Count > 11) _earlier_day_ranges.RemoveAt(0);
            }

            // 1) value migration: session value vs the prior day's, and the 1H value areas stepping
            var value_check = new Direction_Check { Name = "value" };
            int day_vote = 0;
            if (session_value_ready && prior_day != null && prior_day.Has_Bars)
            {
                if (session.Val > prior_day.Val && session.Vah > prior_day.Vah && session.Poc > prior_day.Poc) day_vote = 1;
                else if (session.Val < prior_day.Val && session.Vah < prior_day.Vah && session.Poc < prior_day.Poc) day_vote = -1;
            }
            var hours = foundation.Completed_Hour_Profiles.Where(h => h.Has_Bars).ToList();
            int hour_vote = 0;
            if (hours.Count >= 3)
            {
                var last_three = hours.Skip(hours.Count - 3).ToList();
                if (last_three[2].Poc > last_three[1].Poc && last_three[1].Poc > last_three[0].Poc) hour_vote = 1;
                else if (last_three[2].Poc < last_three[1].Poc && last_three[1].Poc < last_three[0].Poc) hour_vote = -1;
            }
            value_check.Vote = day_vote != 0 && hour_vote != 0 && day_vote != hour_vote ? 0 : day_vote != 0 ? day_vote : hour_vote;
            value_check.Reason = (day_vote > 0 ? "value higher than yesterday" : day_vote < 0 ? "value lower than yesterday" : "value overlapping yesterday")
                               + (hour_vote > 0 ? ", 1H value stepping up" : hour_vote < 0 ? ", 1H value stepping down" : "");
            read.Checks.Add(value_check);

            // 2) position against the slower profiles
            var position_check = new Direction_Check { Name = "position" };
            int position_score = 0;
            if (weekly != null && weekly.Has_Bars)
            {
                position_score += price > weekly.Poc ? 1 : -1;
                if (price > weekly.Vah) position_score++;
                if (price < weekly.Val) position_score--;
            }
            if (prior_day != null && prior_day.Has_Bars) position_score += price > prior_day.Poc ? 1 : -1;
            position_check.Vote = position_score >= 2 ? 1 : position_score <= -2 ? -1 : 0;
            position_check.Reason = $"{(weekly != null && weekly.Has_Bars && price > weekly.Poc ? "above" : "below")} weekly POC, {(prior_day != null && price > prior_day.Poc ? "above" : "below")} PD POC";
            read.Checks.Add(position_check);

            // 3) session CVD: its slope over the hour, and whether it confirms new session highs / lows
            var cvd_check = new Direction_Check { Name = "CVD" };
            var window_bars = foundation.Bars_In_Window(last_bar, 60);
            decimal absolute_delta_total = window_bars.Sum(b => Math.Abs(b.Delta));
            if (absolute_delta_total > 0)
            {
                decimal cvd_change = window_bars.Last().Session_Cvd_At_Close - (window_bars.First().Session_Cvd_At_Close - window_bars.First().Delta);
                int slope = Math.Abs(cvd_change) >= 0.2m * absolute_delta_total ? Math.Sign(cvd_change) : 0;
                int divergence = Cvd_Divergence(foundation, last_bar);
                cvd_check.Vote = divergence != 0 && divergence != slope ? 0 : slope;
                cvd_check.Reason = (slope > 0 ? "CVD rising" : slope < 0 ? "CVD falling" : "CVD flat")
                                 + (divergence < 0 ? ", bearish divergence at the high" : divergence > 0 ? ", bullish divergence at the low" : "");
            }
            else cvd_check.Reason = "no delta";
            read.Checks.Add(cvd_check);

            // 4) prior-move context: after a big directional day the read stays with that trend until reversal is proven
            var prior_move_check = new Direction_Check { Name = "prior move" };
            if (prior_day != null && prior_day.Has_Bars && _earlier_day_ranges.Count >= 2)
            {
                decimal prior_range = prior_day.High - prior_day.Low;
                decimal median_earlier_range = Stats.Median(_earlier_day_ranges.Take(_earlier_day_ranges.Count - 1).ToList());
                decimal close_location = prior_range > 0 ? (prior_day.Close - prior_day.Low) / prior_range : 0.5m;
                bool big_day = median_earlier_range > 0 && prior_range >= _settings.Big_Day_Range_Multiple * median_earlier_range;
                int prior_direction = big_day && close_location >= 1 - _settings.Big_Day_Close_Location && prior_day.Close > prior_day.Open ? 1
                                    : big_day && close_location <= _settings.Big_Day_Close_Location && prior_day.Close < prior_day.Open ? -1 : 0;
                read.Prior_Trend_Direction = prior_direction;
                if (prior_direction != 0)
                {
                    Check_Reversal_Evidence(read, prior_direction, foundation, session_value_ready, engine, points, atr);
                    read.Reversal_Unproven = read.Reversal_Evidence_Seen.Count < 2;
                    prior_move_check.Vote = read.Reversal_Unproven ? prior_direction : read.Reversal_Evidence_Seen.Count == 3 ? -prior_direction : 0;
                    prior_move_check.Reason = read.Prior_Move_Text;
                }
                else prior_move_check.Reason = "no big directional day before this one";
            }
            else prior_move_check.Reason = "not enough days loaded";
            read.Checks.Add(prior_move_check);

            // bias = the side with at least 2 votes and more votes than the other side
            int long_votes = read.Checks.Count(c => c.Vote > 0), short_votes = read.Checks.Count(c => c.Vote < 0);
            read.Bias = long_votes >= 2 && long_votes > short_votes ? Bias.Long : short_votes >= 2 && short_votes > long_votes ? Bias.Short : Bias.Neutral;
            int bias_sign = read.Bias == Bias.Long ? 1 : read.Bias == Bias.Short ? -1 : 0;
            var agreeing = bias_sign == 0 ? new List<Direction_Check>() : read.Checks.Where(c => c.Vote == bias_sign).ToList();
            read.Agreeing_Checks = agreeing.Count;
            read.Agreement_Text = bias_sign == 0 ? $"{long_votes} long / {short_votes} short" : $"{agreeing.Count} of 4 agree: {string.Join(", ", agreeing.Select(c => c.Name))}";

            Set_Flip_Level(read, foundation, price, session_value_ready);
            Last_Read = read;
            return read;
        }

        /// <summary>+1 bullish divergence (new session low without new CVD low), -1 bearish (new high without new CVD high).</summary>
        private static int Cvd_Divergence(Market_Data_Foundation foundation, Five_Minute_Bar last_bar)
        {
            var today = foundation.Five_Minute_Bars.Where(b => b.Globex_Day == last_bar.Globex_Day).ToList();
            if (today.Count < 6) return 0;
            var recent = today.Skip(today.Count - 3).ToList();
            var earlier = today.Take(today.Count - 3).ToList();
            bool new_high = recent.Max(b => b.High) > earlier.Max(b => b.High);
            bool new_low = recent.Min(b => b.Low) < earlier.Min(b => b.Low);
            decimal recent_cvd_high = recent.Max(b => b.Session_Cvd_At_Close), earlier_cvd_high = earlier.Max(b => b.Session_Cvd_At_Close);
            decimal recent_cvd_low = recent.Min(b => b.Session_Cvd_At_Close), earlier_cvd_low = earlier.Min(b => b.Session_Cvd_At_Close);
            if (new_high && recent_cvd_high < earlier_cvd_high) return -1;
            if (new_low && recent_cvd_low > earlier_cvd_low) return 1;
            return 0;
        }

        private void Check_Reversal_Evidence(Direction_Read read, int prior_direction, Market_Data_Foundation foundation, bool session_value_ready,
                                             Acceptance_Denial_Engine engine, Points_Of_Interest_Tracker points, decimal atr)
        {
            var session = foundation.Session_Profile;
            var prior_day = foundation.Prior_Day_Profile;

            // a) responsive activity at the extreme: a denial or absorption of the old trend's push, or old-trend aggression with no follow-through
            bool responsive = engine.Finished_Cases_Today.Any(c => c.Verdict == "deny" && c.Push_Direction == prior_direction)
                           || points.Active_Points.Any(p => (p.Kind == Poi_Kind.High_Delta_Zone || p.Kind == Poi_Kind.Stacked_Imbalance)
                                                            && p.Direction == prior_direction && p.Note == "no follow-through"
                                                            && Market_Clock.Globex_Day_Of(p.Created_Et) == foundation.Current_Globex_Day);
            if (prior_direction < 0 && session != null && session.Has_Bars && !new Points_Of_Interest_Tracker(_settings).Is_Poor_Extreme(session, at_high: false)
                && foundation.Last_Close - session.Low >= atr * 2) responsive = true;   // a clean low with excess, left behind
            if (prior_direction > 0 && session != null && session.Has_Bars && !new Points_Of_Interest_Tracker(_settings).Is_Poor_Extreme(session, at_high: true)
                && session.High - foundation.Last_Close >= atr * 2) responsive = true;
            (responsive ? read.Reversal_Evidence_Seen : read.Reversal_Evidence_Missing).Add("responsive activity at the extreme");

            // b) value stops building in the old direction
            bool value_stopped = session_value_ready && prior_day != null
                && (prior_direction < 0 ? session.Val >= prior_day.Val : session.Vah <= prior_day.Vah);
            (value_stopped ? read.Reversal_Evidence_Seen : read.Reversal_Evidence_Missing).Add(prior_direction < 0 ? "value not building lower" : "value not building higher");

            // c) acceptance back through the prior day's POC or value edge
            bool accepted_back = engine.Finished_Cases_Today.Any(c => c.Verdict == "accept" && c.Push_Direction == -prior_direction
                && c.Zone != null && c.Zone.Members.Any(m => m.Group == "Prior day"));
            if (!accepted_back && prior_day != null)
            {
                var today = foundation.Five_Minute_Bars.Where(b => b.Globex_Day == foundation.Current_Globex_Day).ToList();
                int closes_beyond = 0;
                foreach (var bar in today)
                {
                    bool beyond = prior_direction < 0 ? bar.Close > prior_day.Poc : bar.Close < prior_day.Poc;
                    closes_beyond = beyond ? closes_beyond + 1 : 0;
                    if (closes_beyond >= 2) { accepted_back = true; break; }
                }
            }
            (accepted_back ? read.Reversal_Evidence_Seen : read.Reversal_Evidence_Missing).Add(prior_direction < 0 ? "acceptance back above PD POC" : "acceptance back below PD POC");
        }

        private static void Set_Flip_Level(Direction_Read read, Market_Data_Foundation foundation, decimal price, bool session_value_ready)
        {
            var prior_day = foundation.Prior_Day_Profile;
            var session = foundation.Session_Profile;
            string P(decimal value) => Market_Data_Foundation.Price_Text(value);
            if (read.Bias == Bias.Short)
            {
                var candidates = new List<(string name, decimal level)>();
                if (prior_day != null) candidates.Add(("PD POC", prior_day.Poc));
                if (session_value_ready) candidates.Add(("session VAH", session.Vah));
                var above = candidates.Where(c => c.level > price).OrderBy(c => c.level).FirstOrDefault();
                if (above.name == null && candidates.Count > 0) above = candidates.OrderByDescending(c => c.level).First();
                if (above.name != null) { read.Flip_Price = above.level; read.Flip_Text = $"Flips long on: acceptance above {above.name} {P(above.level)}"; }
            }
            else if (read.Bias == Bias.Long)
            {
                var candidates = new List<(string name, decimal level)>();
                if (prior_day != null) candidates.Add(("PD POC", prior_day.Poc));
                if (session_value_ready) candidates.Add(("session VAL", session.Val));
                var below = candidates.Where(c => c.level < price).OrderByDescending(c => c.level).FirstOrDefault();
                if (below.name == null && candidates.Count > 0) below = candidates.OrderBy(c => c.level).First();
                if (below.name != null) { read.Flip_Price = below.level; read.Flip_Text = $"Flips short on: acceptance below {below.name} {P(below.level)}"; }
            }
            else if (session_value_ready)
                read.Flip_Text = $"Long on acceptance above VAH {P(session.Vah)} · short on acceptance below VAL {P(session.Val)}";
            else if (prior_day != null)
                read.Flip_Text = $"Long on acceptance above PD VAH {P(prior_day.Vah)} · short on acceptance below PD VAL {P(prior_day.Val)}";
        }
    }
}
