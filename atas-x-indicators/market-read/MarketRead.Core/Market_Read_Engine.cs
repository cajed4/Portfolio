// Market Read — the engine the ATAS wrapper talks to. Reads the auction top-down:
//   1) data foundation      profiles, levels, 5m bars, CVD, volatility, relative volume, adaptive baselines, gamma
//   2) location             HVN / LVN zones, where price is against value, points of interest kept until dealt with
//   3) regime               Trend / Range / Chop / Unclear / Forming
//   4) direction            bias + which checks agree + what would flip it
//   5) level map + ideas    A / B lineups, the Acceptance vs Denial engine, idea boxes with yes/no evidence
// It never places orders and never scores a trade.

using System;
using System.Collections.Generic;
using System.Linq;

namespace MarketRead.Core
{
    public class Regime_History_Entry
    {
        public int Chart_Bar_Index;      // the chart bar that closed the 5-minute bar
        public DateTime Start_Et;
        public Market_Regime Regime;
    }

    public class Market_Read_Engine
    {
        public readonly Market_Data_Foundation Foundation;
        public readonly Points_Of_Interest_Tracker Points_Of_Interest;
        public readonly Acceptance_Denial_Engine Acceptance_Denial;
        public readonly Regime_Reader Regime_Reader;
        public readonly Direction_Reader Direction_Reader;
        public readonly Idea_Tracker Ideas;
        public Market_Read_Settings Settings => Foundation.Settings;

        private List<Volume_Node> _session_nodes = new List<Volume_Node>();
        private List<Volume_Node> _prior_day_nodes = new List<Volume_Node>();
        private List<Volume_Node> _weekly_nodes = new List<Volume_Node>();
        public List<Volume_Node> Nodes { get; private set; } = new List<Volume_Node>();
        public List<Level_Zone> Zones { get; private set; } = new List<Level_Zone>();
        public Regime_Read Regime => Regime_Reader.Last_Read;
        public Direction_Read Direction => Direction_Reader.Last_Read;
        public readonly List<Regime_History_Entry> Regime_History = new List<Regime_History_Entry>();

        private decimal _previous_close;
        private DateTime _now_utc_override = DateTime.MinValue;

        public Market_Read_Engine(Market_Read_Settings settings, Trade_Size_Baseline existing_trade_sizes = null, Gexbot_Feed existing_gamma_feed = null)
        {
            Foundation = new Market_Data_Foundation(settings, existing_trade_sizes, existing_gamma_feed);
            Points_Of_Interest = new Points_Of_Interest_Tracker(Foundation.Settings);
            Acceptance_Denial = new Acceptance_Denial_Engine(Foundation.Settings);
            Regime_Reader = new Regime_Reader(Foundation.Settings);
            Direction_Reader = new Direction_Reader(Foundation.Settings);
            Ideas = new Idea_Tracker(Foundation.Settings);
        }

        /// <summary>For tests and replays: the clock gamma freshness is judged against.</summary>
        public void Use_Fixed_Now(DateTime now_utc) => _now_utc_override = now_utc;
        private DateTime Now_Utc => _now_utc_override != DateTime.MinValue ? _now_utc_override : DateTime.UtcNow;

        public decimal Five_Minute_Atr => Math.Max(Settings.Tick_Size * 4, Foundation.Last_Five_Minute_Bar?.Atr ?? Settings.Tick_Size * 16);

        public Closed_Bar_Result Add_Closed_Bar(Input_Bar bar)
        {
            var result = Foundation.Add_Closed_Bar(bar);
            DateTime bar_time_et = result.Bar_Time_Et;
            Points_Of_Interest.On_Closed_Bar(bar, result, Foundation);

            // ---- location: nodes move slowly (prior day / weekly when a day ends, the session every 5 minutes)
            if (result.Started_New_Globex_Day)
            {
                _prior_day_nodes = Settings.Nodes_From_Prior_Day ? Value_Nodes.Find_Nodes(Foundation.Prior_Day_Profile, Settings) : new List<Volume_Node>();
                _session_nodes = new List<Volume_Node>();
            }
            if (result.Closed_Five_Minute_Bar != null)
            {
                if (Settings.Nodes_From_Session) _session_nodes = Value_Nodes.Find_Nodes(Foundation.Session_Profile, Settings);
                if (Settings.Nodes_From_Weekly && (result.Closed_Five_Minute_Bar.Start_Et.Minute == 55 || _weekly_nodes.Count == 0))
                    _weekly_nodes = Value_Nodes.Find_Nodes(Weekly_Profile_For_Nodes(), Settings);
                Nodes = Value_Nodes.Merge_By_Slowest(_weekly_nodes, _prior_day_nodes, _session_nodes);
            }

            // ---- level map (levels + logged points) and the Acceptance vs Denial engine on its A / B zones
            // 5m value is fine entry context inside a box, not a level of its own
            var levels = Foundation.Build_Levels(Now_Utc).Where(level => level.Group != "5m").ToList();
            levels.AddRange(Level_Map.Point_Levels(Points_Of_Interest.Active_Points));
            Zones = Level_Map.Build_Zones(levels, Five_Minute_Atr, Settings);
            decimal gamma_flip = Foundation.Effective_Gamma_Flip(Now_Utc);
            var finished_cases = Acceptance_Denial.Process_Bar(bar, bar_time_et, _previous_close, Zones, Five_Minute_Atr, gamma_flip);

            // ---- regime and direction on every closed 5-minute bar
            if (result.Closed_Five_Minute_Bar != null)
            {
                var (call_wall, put_wall) = Nearest_Walls();
                Regime_Reader.Update(Foundation, result.Closed_Five_Minute_Bar, gamma_flip, Acceptance_Denial, Zones, call_wall, put_wall);
                Direction_Reader.Update(Foundation, result.Closed_Five_Minute_Bar, Acceptance_Denial, Points_Of_Interest);
                Regime_History.Add(new Regime_History_Entry { Chart_Bar_Index = bar.Chart_Bar_Index, Start_Et = result.Closed_Five_Minute_Bar.Start_Et, Regime = Regime.Regime });
                if (Regime_History.Count > 2000) Regime_History.RemoveAt(0);
            }

            // ---- ideas: existing ones track their entry / outcome, verdicts on this bar become new ones
            Ideas.Update_With_Bar(bar, bar_time_et);
            foreach (var level_case in finished_cases.Where(c => c.Verdict == "accept" || c.Verdict == "deny"))
            {
                var location_at_verdict = Location_Reader.Read(bar.Close, Foundation, Nodes);
                Ideas.Create_Idea(level_case, bar, bar_time_et, Regime, Direction, location_at_verdict, Zones, Nodes, Points_Of_Interest, Five_Minute_Atr, Foundation);
            }

            _previous_close = bar.Close;
            return result;
        }

        private (decimal call_wall, decimal put_wall) Nearest_Walls()
        {
            decimal price = Foundation.Last_Close;
            var walls = Zones.SelectMany(z => z.Members).Where(m => m.Is_Gamma_Wall).ToList();
            decimal call_wall = walls.Where(m => m.Name.Contains("call") && m.Price > price).Select(m => m.Price).DefaultIfEmpty(0).Min();
            decimal put_wall = walls.Where(m => m.Name.Contains("put") && m.Price < price).Select(m => m.Price).DefaultIfEmpty(0).Max();
            return (call_wall, put_wall);
        }

        /// <summary>Early in the week the developing weekly profile is too thin: use last week's on Monday.</summary>
        private Volume_Profile Weekly_Profile_For_Nodes()
        {
            var weekly = Foundation.Weekly_Profile;
            bool week_is_young = weekly == null || !weekly.Has_Bars || Foundation.Current_Globex_Day.DayOfWeek == DayOfWeek.Monday;
            return week_is_young && Foundation.Prior_Week_Profile != null ? Foundation.Prior_Week_Profile : weekly;
        }

        public Location_Read Current_Location() => Location_Reader.Read(Foundation.Last_Close, Foundation, Nodes);

        public Level_Zone Nearest_Zone(int side, Zone_Tier minimum_tier = Zone_Tier.B)
        {
            decimal price = Foundation.Last_Close;
            var candidates = Zones.Where(z => z.Tier >= minimum_tier && side * (z.Price - price) > 0);
            return side > 0 ? candidates.OrderBy(z => z.Price).FirstOrDefault() : candidates.OrderByDescending(z => z.Price).FirstOrDefault();
        }

        /// <summary>"What the next valid setup needs", for after a miss or when there's no idea.</summary>
        public string Next_Setup_Text()
        {
            string P(decimal value) => Market_Data_Foundation.Price_Text(value);
            var above = Nearest_Zone(1);
            var below = Nearest_Zone(-1);
            var parts = new List<string>();
            if (above != null) parts.Add($"denial or acceptance at {above.Tier_Text} {above.Label} {P(above.Price)} above");
            if (below != null) parts.Add($"at {below.Tier_Text} {below.Label} {P(below.Price)} below");
            return parts.Count == 0 ? "" : "Next: " + string.Join(" · ", parts);
        }
    }
}
