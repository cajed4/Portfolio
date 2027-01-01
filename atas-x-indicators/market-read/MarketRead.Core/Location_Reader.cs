// Market Read — piece 2: where is price against value? Location is evidence, not a ban:
// the tag tells the trader which concept applies here, it never blocks an idea on its own.

using System;
using System.Collections.Generic;
using System.Linq;

namespace MarketRead.Core
{
    public enum Price_Location { Unknown, In_Value, At_Value_High, At_Value_Low, At_Lvn, Out_Of_Value_Above, Out_Of_Value_Below }

    public class Location_Read
    {
        public Price_Location Location = Price_Location.Unknown;
        public string Value_Reference = "";   // "session value" or "prior-day value" (early in the session)
        public decimal Poc, Vah, Val, Edge_Tolerance;
        public bool Is_Outside_Value_Area;    // true for out of value, even when also at an LVN
        public Volume_Node Lvn_Price_Is_In;
        public Volume_Node Nearest_Hvn_Above, Nearest_Hvn_Below;
        public Volume_Node Nearest_Lvn_Above, Nearest_Lvn_Below;

        public string Tag_Text =>
            Location == Price_Location.In_Value ? "IN VALUE"
            : Location == Price_Location.At_Value_High ? "AT VALUE EDGE (VAH)"
            : Location == Price_Location.At_Value_Low ? "AT VALUE EDGE (VAL)"
            : Location == Price_Location.At_Lvn ? "AT AN LVN"
            : Location == Price_Location.Out_Of_Value_Above ? "OUT OF VALUE ABOVE"
            : Location == Price_Location.Out_Of_Value_Below ? "OUT OF VALUE BELOW"
            : "LOCATION FORMING";

        public string Look_For_Text = "";
    }

    public static class Location_Reader
    {
        private static string P(decimal price) => Market_Data_Foundation.Price_Text(price);

        public static Location_Read Read(decimal price, Market_Data_Foundation foundation, List<Volume_Node> nodes)
        {
            var read = new Location_Read();
            var settings = foundation.Settings;

            // early in the session the developing value area is too small to mean much: use yesterday's
            int session_bars = foundation.Five_Minute_Bars.Count(bar => bar.Globex_Day == foundation.Current_Globex_Day);
            Volume_Profile value_profile = foundation.Session_Profile;
            read.Value_Reference = "session value";
            if ((value_profile == null || !value_profile.Has_Bars || session_bars < settings.Session_Value_Minimum_Bars)
                && foundation.Prior_Day_Profile != null && foundation.Prior_Day_Profile.Has_Bars)
            {
                value_profile = foundation.Prior_Day_Profile;
                read.Value_Reference = "prior-day value";
            }
            if (value_profile == null || !value_profile.Has_Bars || price <= 0) return read;

            read.Poc = value_profile.Poc;
            read.Vah = value_profile.Vah;
            read.Val = value_profile.Val;
            decimal atr = foundation.Last_Five_Minute_Bar?.Atr ?? 0;
            // scales with ATR, but never so wide that the whole value area counts as "the edge"
            decimal value_area_width = Math.Max(0, read.Vah - read.Val);
            read.Edge_Tolerance = Math.Max(settings.Tick_Size * 2, Math.Min(settings.Value_Edge_Tolerance_Atr * atr, 0.2m * value_area_width));

            nodes = nodes ?? new List<Volume_Node>();
            read.Lvn_Price_Is_In = nodes.FirstOrDefault(node => node.Kind == Node_Kind.Lvn && node.Contains(price));
            read.Nearest_Hvn_Above = nodes.Where(node => node.Kind == Node_Kind.Hvn && node.Low > price).OrderBy(node => node.Low).FirstOrDefault();
            read.Nearest_Hvn_Below = nodes.Where(node => node.Kind == Node_Kind.Hvn && node.High < price).OrderByDescending(node => node.High).FirstOrDefault();
            read.Nearest_Lvn_Above = nodes.Where(node => node.Kind == Node_Kind.Lvn && node.Low > price).OrderBy(node => node.Low).FirstOrDefault();
            read.Nearest_Lvn_Below = nodes.Where(node => node.Kind == Node_Kind.Lvn && node.High < price).OrderByDescending(node => node.High).FirstOrDefault();

            bool at_value_high = Math.Abs(price - read.Vah) <= read.Edge_Tolerance;
            bool at_value_low = Math.Abs(price - read.Val) <= read.Edge_Tolerance;
            read.Is_Outside_Value_Area = price > read.Vah + read.Edge_Tolerance || price < read.Val - read.Edge_Tolerance;

            // the value edge is the decision point, so it wins; then the LVN; then in / out of value
            read.Location = at_value_high ? Price_Location.At_Value_High
                          : at_value_low ? Price_Location.At_Value_Low
                          : read.Lvn_Price_Is_In != null ? Price_Location.At_Lvn
                          : price > read.Vah ? Price_Location.Out_Of_Value_Above
                          : price < read.Val ? Price_Location.Out_Of_Value_Below
                          : Price_Location.In_Value;

            read.Look_For_Text = Build_Look_For_Text(read, price);
            return read;
        }

        private static string Build_Look_For_Text(Location_Read read, decimal price)
        {
            string hvn_above = read.Nearest_Hvn_Above != null ? $"HVN {P(read.Nearest_Hvn_Above.Peak_Price)}" : "the next level up";
            string hvn_below = read.Nearest_Hvn_Below != null ? $"HVN {P(read.Nearest_Hvn_Below.Peak_Price)}" : "the next level down";
            switch (read.Location)
            {
                case Price_Location.In_Value:
                    return $"Rotation likely: price tends to slow down inside value (POC {P(read.Poc)}). Ideas here need extra backing.";
                case Price_Location.At_Value_High:
                    return $"Decision point. Denial → back into value toward POC {P(read.Poc)}. Acceptance → continuation up toward {hvn_above}.";
                case Price_Location.At_Value_Low:
                    return $"Decision point. Denial → back into value toward POC {P(read.Poc)}. Acceptance → continuation down toward {hvn_below}.";
                case Price_Location.At_Lvn:
                    var lvn = read.Lvn_Price_Is_In;
                    return $"Thin volume {P(lvn.Low)}–{P(lvn.High)}: expect a rejection at its edge or a fast move to {(price >= lvn.Middle ? hvn_above : hvn_below)}. No reference in the middle of it.";
                case Price_Location.Out_Of_Value_Above:
                    string hold_level_above = read.Nearest_Lvn_Below != null && read.Nearest_Lvn_Below.Low > read.Vah ? $"LVN {P(read.Nearest_Lvn_Below.High)}" : $"VAH {P(read.Vah)}";
                    return $"Back into value needs denial / absorption / exhaustion (targets VAH {P(read.Vah)}, then POC {P(read.Poc)}). "
                         + $"Continuation needs acceptance and a pullback holding {hold_level_above} (target {hvn_above}).";
                case Price_Location.Out_Of_Value_Below:
                    string hold_level_below = read.Nearest_Lvn_Above != null && read.Nearest_Lvn_Above.High < read.Val ? $"LVN {P(read.Nearest_Lvn_Above.Low)}" : $"VAL {P(read.Val)}";
                    return $"Back into value needs denial / absorption / exhaustion (targets VAL {P(read.Val)}, then POC {P(read.Poc)}). "
                         + $"Continuation needs acceptance and a pullback holding {hold_level_below} (target {hvn_below}).";
                default:
                    return "";
            }
        }
    }
}
