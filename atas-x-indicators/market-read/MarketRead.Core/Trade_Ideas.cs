// Market Read — trade idea boxes. An idea is born when the Acceptance vs Denial engine reaches a verdict at an
// A or B zone. Whether its box fills depends on the regime (the spec's table). Every idea shows its backing as
// yes/no evidence, never a score. Ideas never switch off after losses; a missed idea is not re-offered.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MarketRead.Core
{
    public class Evidence_Item
    {
        public string Name;
        public bool Is_Present;
        public string Detail = "";
    }

    public class Trade_Idea
    {
        public int Id;
        public Level_Case From_Case;
        public Level_Zone Zone;
        public int Direction;                    // +1 long, -1 short
        public string Kind = "";                 // acceptance, denial, absorption, exhaustion
        public Market_Regime Regime;
        public Volatility_Tag Volatility;
        public Bias Bias;
        public string Bias_Agreement = "";
        public Price_Location Location;
        public Session_Phase Phase;
        public DateTime Created_Et;
        public int Created_Bar;

        // box state
        public bool Is_Filled;                   // the regime allows it and the behaviour is there
        public string Regime_Note = "";          // why it's filled or outline-only
        public string Size_Tag = "";             // full size, normal size, chop size down ...
        public bool Is_Counter_Trend_Unproven;
        public List<Evidence_Item> Evidence = new List<Evidence_Item>();
        public decimal Box_Low, Box_High;

        // entry and outcome (same mechanics as Acceptance vs Denial)
        public decimal Verdict_Close;
        public decimal Invalidation;
        public string State = "waiting";         // waiting, live, missed, failed-before-entry, resolved
        public int Pullback_Bars_Waited;
        public int Entry_Bar = -1;
        public decimal Entry_Price;
        public decimal Risk_Points;
        public decimal Max_Favorable_R;
        public bool Reached_1R, Reached_2R, Reached_3R, Invalidated;
        public int Bars_Tracked;
        public int Resolved_Bar = -1;
        public DateTime Resolved_Et;

        // reference target (a reference only: the trader sets the real target)
        public decimal Reference_Target;
        public string Reference_Target_Label = "";
        public decimal Reference_R;

        public string Side_Text => Direction > 0 ? "LONG" : "SHORT";
        public bool Is_Open => State == "waiting" || State == "live";
        public string Evidence_Text => string.Join("  ", Evidence.Select(item => (item.Is_Present ? "✓ " : "✗ ") + item.Name));
        public decimal Stop_Points => Risk_Points > 0 ? Risk_Points : Math.Abs(Verdict_Close - Invalidation);
    }

    public class Idea_Tracker
    {
        private readonly Market_Read_Settings _settings;
        private readonly List<Trade_Idea> _ideas = new List<Trade_Idea>();
        private readonly List<Trade_Idea> _finished_for_log = new List<Trade_Idea>();
        private readonly Dictionary<(string zone_key, int direction), DateTime> _blocked_until = new Dictionary<(string, int), DateTime>();
        private int _next_id = 1;

        public Idea_Tracker(Market_Read_Settings settings) { _settings = settings; }

        public IReadOnlyList<Trade_Idea> Ideas => _ideas;
        public Trade_Idea Last_Missed { get; private set; }

        public List<Trade_Idea> Take_Finished_For_Log()
        {
            var finished = _finished_for_log.ToList();
            _finished_for_log.Clear();
            return finished;
        }

        private decimal Tick_Size => _settings.Tick_Size > 0 ? _settings.Tick_Size : 0.25m;

        // =====================================================================
        #region New ideas

        public Trade_Idea Create_Idea(Level_Case level_case, Input_Bar bar, DateTime bar_time_et, Regime_Read regime, Direction_Read direction,
                                      Location_Read location, List<Level_Zone> zones, List<Volume_Node> nodes, Points_Of_Interest_Tracker points,
                                      decimal five_minute_atr, Market_Data_Foundation foundation)
        {
            int trade_direction = level_case.Trade_Direction;
            if (trade_direction == 0) return null;
            decimal atr = Math.Max(Tick_Size * 4, five_minute_atr);
            decimal invalidation_buffer = Math.Max(Tick_Size, _settings.Invalidation_Buffer_Atr * atr);
            decimal box_half_height = Math.Max(Tick_Size * 2, Math.Max((level_case.Zone.High - level_case.Zone.Low) / 2m, 0.15m * atr));

            var idea = new Trade_Idea
            {
                Id = _next_id++,
                From_Case = level_case,
                Zone = level_case.Zone,
                Direction = trade_direction,
                Kind = level_case.Verdict_Text,
                Regime = regime.Regime,
                Volatility = regime.Volatility,
                Bias = direction.Bias,
                Bias_Agreement = direction.Agreement_Text,
                Location = location.Location,
                Phase = Market_Clock.Phase_Of(bar_time_et),
                Created_Et = bar_time_et,
                Created_Bar = level_case.Open_Bar,
                Verdict_Close = bar.Close,
                Box_Low = level_case.Level_Price - box_half_height,
                Box_High = level_case.Level_Price + box_half_height,
                Is_Counter_Trend_Unproven = direction.Is_Counter_Trend_Unproven(trade_direction),
            };
            // invalidation: back through the level for an acceptance, beyond the probe extreme for a denial
            idea.Invalidation = level_case.Verdict == "accept"
                ? level_case.Level_Price - trade_direction * invalidation_buffer
                : level_case.Probe_Extreme - trade_direction * invalidation_buffer;

            Apply_Regime_Rules(idea, level_case, regime, direction, location, atr, foundation);
            Set_Reference_Target(idea, zones, nodes, points, atr);
            Build_Evidence(idea, level_case, regime, direction, location);

            // a missed idea isn't offered again in a weaker form
            if (_blocked_until.TryGetValue((level_case.Zone_Key, trade_direction), out var blocked_until) && bar_time_et < blocked_until)
            {
                idea.Is_Filled = false;
                idea.Regime_Note = $"same idea was missed: not re-offered until {blocked_until:HH:mm}";
            }

            if (!_settings.Enter_On_First_Pullback) Start_Entry(idea, bar.Chart_Bar_Index, bar.Close);
            _ideas.Add(idea);
            if (_ideas.Count > 5000) _ideas.RemoveAt(0);
            return idea;
        }

        private static bool Near(decimal price, decimal reference, decimal tolerance) => reference > 0 && Math.Abs(price - reference) <= tolerance;

        /// <summary>The spec's table: where boxes form in each regime, which direction, what confirmation, and the size tag.</summary>
        private void Apply_Regime_Rules(Trade_Idea idea, Level_Case level_case, Regime_Read regime, Direction_Read direction, Location_Read location,
                                        decimal atr, Market_Data_Foundation foundation)
        {
            int bias_sign = direction.Bias == Bias.Long ? 1 : direction.Bias == Bias.Short ? -1 : 0;
            bool with_bias = bias_sign != 0 && idea.Direction == bias_sign;
            bool is_fade = level_case.Verdict == "deny";
            bool has_absorption_or_exhaustion = level_case.Behavior == "absorption" || level_case.Behavior == "exhaustion";
            bool big_trade_absorption = level_case.Behavior == "absorption" || (is_fade && level_case.Push_Big_Volume > 0);
            var zone = level_case.Zone;
            decimal edge_tolerance = Math.Max(_settings.Edge_Test_Atr * atr, location.Edge_Tolerance);
            bool at_hour_edge = Near(zone.Price, regime.Window_High, edge_tolerance * 2) || Near(zone.Price, regime.Window_Low, edge_tolerance * 2);
            bool at_value_edge = Near(zone.Price, location.Vah, edge_tolerance * 2) || Near(zone.Price, location.Val, edge_tolerance * 2);
            var session = foundation.Session_Profile;
            bool at_outer_extreme = at_hour_edge || (session != null && (Near(zone.Price, session.High, 0.5m * atr) || Near(zone.Price, session.Low, 0.5m * atr)));

            switch (regime.Regime)
            {
                case Market_Regime.Trend:
                    idea.Size_Tag = "full size";
                    idea.Is_Filled = with_bias && (zone.Has_Intraday_Value_Member || zone.Tier == Zone_Tier.A);
                    idea.Regime_Note = idea.Is_Filled ? "trend: pullback with the bias" : !with_bias ? "trend: against the bias (outline only)" : "trend: not a pullback zone";
                    break;
                case Market_Regime.Range:
                    idea.Size_Tag = "normal size";
                    idea.Is_Filled = is_fade && (at_hour_edge || at_value_edge);
                    idea.Regime_Note = idea.Is_Filled ? "range: fade at the edge" : !is_fade ? "range: breakouts aren't range trades" : "range: middle of the range";
                    break;
                case Market_Regime.Chop:
                    idea.Size_Tag = "chop, size down";
                    idea.Is_Filled = zone.Tier == Zone_Tier.A && at_outer_extreme && zone.Has_Weekly_Or_Prior_Day_Member && is_fade && big_trade_absorption;
                    idea.Regime_Note = idea.Is_Filled ? "chop: fade at an outer A zone with absorption" : "chop: only outer A zones (weekly / PD) with denial + absorption";
                    break;
                case Market_Regime.Unclear:
                    idea.Size_Tag = "unclear, size down";
                    idea.Is_Filled = zone.Tier == Zone_Tier.A && with_bias && is_fade && big_trade_absorption;
                    idea.Regime_Note = idea.Is_Filled ? "unclear: A zone, with the bias, absorption" : "unclear: only A zones with the bias, denial + absorption";
                    break;
                default:   // Forming
                    idea.Size_Tag = "wait for the read";
                    idea.Is_Filled = zone.Tier == Zone_Tier.A && has_absorption_or_exhaustion;
                    idea.Regime_Note = idea.Is_Filled ? $"forming, but {level_case.Behavior} at an A zone" : "forming: outline only";
                    break;
            }
            // premarket: filled only with the bias
            if (idea.Phase == Session_Phase.Premarket && idea.Is_Filled && !with_bias)
            {
                idea.Is_Filled = false;
                idea.Regime_Note = "premarket: against the bias (outline only)";
            }
        }

        private void Set_Reference_Target(Trade_Idea idea, List<Level_Zone> zones, List<Volume_Node> nodes, Points_Of_Interest_Tracker points, decimal atr)
        {
            decimal start_price = idea.Verdict_Close;
            decimal minimum_distance = Math.Max(0.5m * atr, idea.Stop_Points * 0.5m);
            var candidates = new List<(decimal price, string label)>();
            foreach (var zone in zones.Where(z => z.Is_Tradeable && z.Key != idea.Zone.Key)) candidates.Add((zone.Price, $"{zone.Tier_Text} {zone.Label}"));
            foreach (var node in nodes.Where(n => n.Kind == Node_Kind.Hvn)) candidates.Add((idea.Direction > 0 ? node.Low : node.High, node.Label));
            foreach (var point in points.Active_Points.Where(p => p.Kind == Poi_Kind.Naked_Poc || p.Kind == Poi_Kind.Poor_High || p.Kind == Poi_Kind.Poor_Low))
                candidates.Add((point.Middle, point.Kind_Text + " " + point.Source));
            var target = candidates.Where(c => idea.Direction * (c.price - start_price) >= minimum_distance)
                                   .OrderBy(c => Math.Abs(c.price - start_price)).FirstOrDefault();
            if (target.label == null) return;
            idea.Reference_Target = target.price;
            idea.Reference_Target_Label = target.label;
            decimal risk = Math.Abs(start_price - idea.Invalidation);
            idea.Reference_R = risk > 0 ? Math.Abs(target.price - start_price) / risk : 0;
        }

        private void Build_Evidence(Trade_Idea idea, Level_Case level_case, Regime_Read regime, Direction_Read direction, Location_Read location)
        {
            bool zone_has_point = level_case.Zone.Members.Any(member => member.Group == "POI");
            bool good_location = location.Location != Price_Location.In_Value && location.Location != Price_Location.Unknown;
            idea.Evidence.Add(new Evidence_Item { Name = "location", Is_Present = good_location || zone_has_point,
                Detail = good_location ? location.Tag_Text.ToLowerInvariant() : zone_has_point ? "at a logged point of interest" : "in value: rotation likely" });
            idea.Evidence.Add(new Evidence_Item { Name = "level", Is_Present = level_case.Zone.Is_Tradeable,
                Detail = $"{level_case.Zone.Tier_Text} zone ({level_case.Zone.Score}): {level_case.Zone.Label}" });
            idea.Evidence.Add(new Evidence_Item { Name = "behavior", Is_Present = level_case.Verdict == "accept" || level_case.Verdict == "deny",
                Detail = level_case.Verdict_Text + (level_case.Push_Big_Volume > 0 ? $", {level_case.Push_Big_Volume:0} big contracts into it" : "") });
            int bias_sign = direction.Bias == Bias.Long ? 1 : direction.Bias == Bias.Short ? -1 : 0;
            bool auction_agrees = idea.Is_Filled && (bias_sign == 0 || bias_sign == idea.Direction) && !idea.Is_Counter_Trend_Unproven;
            idea.Evidence.Add(new Evidence_Item { Name = "auction", Is_Present = auction_agrees,
                Detail = $"{regime.Regime_Text.ToLowerInvariant()}, bias {direction.Bias_Text.ToLowerInvariant()}" + (idea.Is_Counter_Trend_Unproven ? ", counter-trend unproven" : "") });
            idea.Evidence.Add(new Evidence_Item { Name = "room", Is_Present = idea.Reference_R >= _settings.Minimum_Room_R,
                Detail = idea.Reference_Target > 0 ? $"{idea.Reference_Target_Label} {Market_Data_Foundation.Price_Text(idea.Reference_Target)} ≈ {idea.Reference_R:0.0}R" : "no reference level ahead" });
        }

        #endregion

        // =====================================================================
        #region Entries and outcomes (same rules as Acceptance vs Denial)

        private static void Start_Entry(Trade_Idea idea, int bar_index, decimal entry_price)
        {
            idea.State = "live";
            idea.Entry_Bar = bar_index;
            idea.Entry_Price = entry_price;
            idea.Risk_Points = Math.Abs(entry_price - idea.Invalidation);
        }

        public void Update_With_Bar(Input_Bar bar, DateTime bar_time_et)
        {
            foreach (var idea in _ideas.Where(i => i.Is_Open).ToList())
            {
                int dir = idea.Direction;
                if (idea.State == "waiting")
                {
                    if (bar.Chart_Bar_Index <= idea.From_Case.Verdict_Bar) continue;
                    idea.Pullback_Bars_Waited++;
                    bool hit_invalidation = dir == 1 ? bar.Low <= idea.Invalidation : bar.High >= idea.Invalidation;
                    bool pulled_back = dir == 1 ? bar.Low < idea.Verdict_Close : bar.High > idea.Verdict_Close;
                    bool holding = dir == 1 ? bar.Close > bar.Open || bar.Delta > 0 : bar.Close < bar.Open || bar.Delta < 0;
                    if (hit_invalidation) Finish(idea, "failed-before-entry", bar, bar_time_et);
                    else if (pulled_back && holding)
                    {
                        if (idea.From_Case.Verdict == "accept")
                        {
                            decimal buffer = Math.Abs(idea.From_Case.Level_Price - idea.Invalidation);
                            decimal beyond_pullback = (dir == 1 ? bar.Low : bar.High) - dir * buffer;
                            idea.Invalidation = dir == 1 ? Math.Min(idea.Invalidation, beyond_pullback) : Math.Max(idea.Invalidation, beyond_pullback);
                        }
                        Start_Entry(idea, bar.Chart_Bar_Index, bar.Close);
                    }
                    else if (idea.Pullback_Bars_Waited >= _settings.Pullback_Wait_Bars)
                    {
                        Finish(idea, "missed", bar, bar_time_et);
                        if (idea.Is_Filled)
                        {
                            Last_Missed = idea;
                            _blocked_until[(idea.Zone.Key, idea.Direction)] = bar_time_et.AddMinutes(_settings.Missed_Idea_Block_Minutes);
                        }
                    }
                    continue;
                }

                if (bar.Chart_Bar_Index <= idea.Entry_Bar) continue;
                idea.Bars_Tracked++;
                bool invalidated = dir == 1 ? bar.Low <= idea.Invalidation : bar.High >= idea.Invalidation;
                if (invalidated) { idea.Invalidated = true; Finish(idea, "resolved", bar, bar_time_et); continue; }   // a bar that hits both counts as invalidated first
                if (idea.Risk_Points > 0)
                {
                    decimal favorable_points = dir == 1 ? bar.High - idea.Entry_Price : idea.Entry_Price - bar.Low;
                    idea.Max_Favorable_R = Math.Max(idea.Max_Favorable_R, favorable_points / idea.Risk_Points);
                    if (idea.Max_Favorable_R >= 1) idea.Reached_1R = true;
                    if (idea.Max_Favorable_R >= 2) idea.Reached_2R = true;
                    if (idea.Max_Favorable_R >= 3) idea.Reached_3R = true;
                }
                if (idea.Bars_Tracked >= _settings.Outcome_Track_Bars) Finish(idea, "resolved", bar, bar_time_et);
            }
        }

        private void Finish(Trade_Idea idea, string state, Input_Bar bar, DateTime bar_time_et)
        {
            idea.State = state;
            idea.Resolved_Bar = bar.Chart_Bar_Index;
            idea.Resolved_Et = bar_time_et;
            _finished_for_log.Add(idea);
        }

        #endregion

        // =====================================================================
        #region Queries for the panel

        public Trade_Idea Current_Idea() =>
            _ideas.LastOrDefault(i => i.State == "live" && i.Is_Filled) ?? _ideas.LastOrDefault(i => i.State == "waiting" && i.Is_Filled)
            ?? _ideas.LastOrDefault(i => i.Is_Open);

        public string Missed_Text(DateTime now_et)
        {
            var missed = Last_Missed;
            if (missed == null || (now_et - missed.Resolved_Et).TotalMinutes > _settings.Missed_Idea_Block_Minutes) return "";
            return $"Missed: {missed.Side_Text.ToLowerInvariant()} {missed.Kind} at {missed.Zone.Label} ({missed.Created_Et:HH:mm}). Not re-offered.";
        }

        public static string Results_Text(IEnumerable<Trade_Idea> ideas)
        {
            var finished = ideas.Where(i => i.State == "resolved" && i.Is_Filled).ToList();
            if (finished.Count == 0) return "";
            string Rate(List<Trade_Idea> group) => group.Count == 0 ? "–" : $"{100.0 * group.Count(i => i.Reached_1R) / group.Count:0}% ({group.Count})";
            return $"Filled ideas reaching 1R on loaded history: {Rate(finished)} · trend {Rate(finished.Where(i => i.Regime == Market_Regime.Trend).ToList())}"
                 + $" · range {Rate(finished.Where(i => i.Regime == Market_Regime.Range).ToList())} · chop {Rate(finished.Where(i => i.Regime == Market_Regime.Chop).ToList())}";
        }

        #endregion
    }
}
