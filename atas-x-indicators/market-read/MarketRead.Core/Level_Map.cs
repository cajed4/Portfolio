// Market Read — level map: levels from different profiles that line up at the same price make a stronger zone.
// Zones are scored by adding the lineup weights (each source counted once) and tiered A / B / thin.

using System;
using System.Collections.Generic;
using System.Linq;

namespace MarketRead.Core
{
    public enum Zone_Tier { Thin, B, A }

    public class Level_Zone
    {
        public string Key = "";
        public decimal Price;              // weighted middle of the members
        public decimal Low, High;          // members' price span
        public List<Market_Level> Members = new List<Market_Level>();
        public int Score;
        public Zone_Tier Tier;
        public bool Has_Gamma_Wall;
        public bool Has_Weekly_Or_Prior_Day_Member;
        public bool Has_Intraday_Value_Member;   // 1H / 15m value or a session POC (trend pullback zones)

        public string Tier_Text => Tier == Zone_Tier.A ? "A" : Tier == Zone_Tier.B ? "B" : "";
        public string Label => string.Join(" + ", Members.OrderByDescending(Level_Map.Weight_Of).Select(member => member.Name).Distinct().Take(4))
                               + (Members.Count > 4 ? $" +{Members.Count - 4}" : "");
        public bool Is_Tradeable => Tier != Zone_Tier.Thin;
    }

    public static class Level_Map
    {
        /// <summary>Lineup weights from the spec: weekly 5, prior day 4, session / 1H / opens / session and prior-day
        /// extremes / gamma walls 3, 15m / 4H mid / gamma flip 2, 5m 1. Logged points of interest count 2.</summary>
        public static int Weight_Of(Market_Level level)
        {
            switch (level.Group)
            {
                case "Weekly":
                case "Prior week": return 5;
                case "Prior day": return 4;
                case "Session":
                case "1H":
                case "Open":
                case "Key": return 3;
                case "Extreme": return level.Name.StartsWith("Week") || level.Name.StartsWith("Prior week") ? 5 : 3;
                case "15m":
                case "4H": return 2;
                case "5m": return 1;
                case "Gamma": return level.Is_Gamma_Wall ? 3 : 2;
                case "POI": return 2;
                default: return 1;
            }
        }

        /// <summary>Each source counts once in a lineup: session POC + session VAL a tick apart is one source, and
        /// three 15m profiles lining up are still one 15m source (a lineup is across profile types).</summary>
        private static string Lineup_Source_Of(Market_Level level) =>
            level.Group == "Gamma" ? "Gamma " + level.Gamma_Source + (level.Is_Gamma_Wall ? " wall" : " flip")
            : level.Group == "Extreme" ? (level.Name.StartsWith("Week") ? "Weekly" : level.Name.StartsWith("Prior week") ? "Prior week" : level.Name.StartsWith("PD") ? "Prior day" : level.Name)
            : level.Group;   // 1H / 15m / 5m: each timeframe counts once, however many of its profiles line up

        public static List<Level_Zone> Build_Zones(List<Market_Level> levels, decimal five_minute_atr, Market_Read_Settings settings)
        {
            var zones = new List<Level_Zone>();
            decimal zone_width = Math.Max(settings.Tick_Size, settings.Zone_Width_Atr * five_minute_atr);
            Level_Zone current_zone = null;
            decimal zone_start_price = 0;
            foreach (var level in levels.Where(l => l.Price > 0).OrderBy(l => l.Price))
            {
                if (current_zone == null || level.Price - zone_start_price > zone_width)
                {
                    current_zone = new Level_Zone();
                    zones.Add(current_zone);
                    zone_start_price = level.Price;
                }
                current_zone.Members.Add(level);
            }

            foreach (var zone in zones)
            {
                decimal total_weight = zone.Members.Sum(member => (decimal)Weight_Of(member));
                zone.Price = Math.Round(zone.Members.Sum(member => member.Price * Weight_Of(member)) / total_weight / settings.Tick_Size) * settings.Tick_Size;
                zone.Low = zone.Members.Min(member => member.Price);
                zone.High = zone.Members.Max(member => member.Price);
                zone.Key = string.Join("|", zone.Members.Select(member => member.Name).OrderBy(name => name));
                zone.Score = zone.Members.GroupBy(Lineup_Source_Of).Sum(source => source.Max(Weight_Of));
                zone.Has_Gamma_Wall = zone.Members.Any(member => member.Is_Gamma_Wall);
                zone.Has_Weekly_Or_Prior_Day_Member = zone.Members.Any(member => Weight_Of(member) >= 4);
                zone.Has_Intraday_Value_Member = zone.Members.Any(member => member.Group == "1H" || member.Group == "15m" || member.Name == "Session POC");

                zone.Tier = zone.Score >= settings.Tier_A_Score ? Zone_Tier.A : zone.Score >= settings.Tier_B_Score ? Zone_Tier.B : Zone_Tier.Thin;
                // any call / put wall is at least B on its own; an NDX wall and a QQQ wall together make A
                if (zone.Has_Gamma_Wall && zone.Tier == Zone_Tier.Thin) zone.Tier = Zone_Tier.B;
                var wall_sources = zone.Members.Where(member => member.Is_Gamma_Wall).Select(member => member.Gamma_Source).Distinct().ToList();
                if (wall_sources.Contains("NDX") && wall_sources.Contains("QQQ")) zone.Tier = Zone_Tier.A;
            }
            return zones;
        }

        /// <summary>Logged line-type points of interest (naked POCs, poor highs / lows) join the level map.</summary>
        public static List<Market_Level> Point_Levels(IEnumerable<Point_Of_Interest> points)
        {
            var levels = new List<Market_Level>();
            foreach (var point in points)
            {
                if (point.Kind != Poi_Kind.Naked_Poc && point.Kind != Poi_Kind.Poor_High && point.Kind != Poi_Kind.Poor_Low) continue;
                levels.Add(new Market_Level { Name = $"{point.Kind_Text} {point.Source}", Group = "POI", Kind = Level_Kind.Extreme, Price = point.Middle });
            }
            return levels;
        }
    }
}
