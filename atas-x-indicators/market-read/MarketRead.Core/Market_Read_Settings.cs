// Market Read — piece 1 settings. Every number here is a starting value from the spec, to calibrate in replay.

namespace MarketRead.Core
{
    public class Market_Read_Settings
    {
        // ---- instrument and time
        public decimal Tick_Size = 0.25m;
        public int Fallback_Utc_Offset_Hours = -5;   // used only if the Eastern time zone can't be found

        // ---- profiles
        public int Value_Area_Percent = 70;
        public int Hourly_Profiles_To_Keep = 3;          // completed 1H profiles, plus the developing one
        public int Fifteen_Minute_Profiles_To_Keep = 4;
        public int Five_Minute_Profiles_To_Keep = 3;

        // ---- 5-minute bars
        public int Atr_Length = 14;                      // Wilder ATR on closed 5-minute bars
        public int Five_Minute_Bars_To_Keep = 600;       // about two Globex days
        public int Regime_Window_Minutes = 60;
        public int Regime_Window_Bars_Needed = 12;       // fewer than this in the window = not enough data

        // ---- adaptive baselines (each session phase compared with itself)
        public int Baseline_Sessions = 10;               // the last N Globex days for same-slot medians and percentiles
        public int Same_Time_Median_Minimum_Sessions = 5;   // same-slot ATR / volume medians start once this many exist
        public decimal Quiet_Atr_Ratio = 0.7m;
        public decimal Expanded_Atr_Ratio = 1.5m;

        // ---- big trades: 99th percentile of trade sizes per phase over the last N sessions, fixed sizes until then
        public decimal Big_Trade_Percentile = 99m;
        public int Big_Trade_Fallback_Asia = 15;
        public int Big_Trade_Fallback_London = 30;
        public int Big_Trade_Fallback_Premarket = 30;
        public int Big_Trade_Fallback_New_York = 50;
        public int Big_Trade_Minimum_Size = 2;           // the adaptive size never drops below this

        // ---- efficiency cutoffs: Chop below the phase's 30th percentile, Trend above its 70th, fixed until N sessions
        public decimal Chop_Efficiency_Percentile = 30m;
        public decimal Trend_Efficiency_Percentile = 70m;
        public decimal Chop_Efficiency_Fallback = 0.20m;
        public decimal Trend_Efficiency_Fallback = 0.45m;

        // ---- stacked imbalances (diagonal: ask at a price vs bid one tick below, and the reverse)
        public decimal Imbalance_Ratio = 3.0m;           // 300%
        public decimal Imbalance_Minimum_Volume = 5m;    // the winning side needs at least this many contracts
        public int Stacked_Rows_Needed = 3;

        // ---- key level windows (ET)
        public bool Use_Asia_Range = true;               // Asia high / low from 18:00 to 02:00
        public int Open_Capture_Window_Minutes = 30;     // an open is the first bar at or after its time, within this window

        // ---- piece 2: HVN / LVN zones (from the session, prior-day and weekly profiles)
        public bool Nodes_From_Session = true;
        public bool Nodes_From_Prior_Day = true;
        public bool Nodes_From_Weekly = true;
        public int Node_Smoothing_Ticks = 8;             // volume is averaged over ± this many ticks before nodes are found
        public decimal Hvn_Volume_Multiple = 1.5m;       // HVN peak ≥ 1.5× the profile's average row volume
        public decimal Lvn_Volume_Multiple = 0.5m;       // LVN trough < 0.5× the average, between two HVNs
        public int Node_Minimum_Ticks = 4;               // thinner zones are ignored
        public decimal Hvn_Span_Floor_Of_Peak = 0.75m;   // an HVN spans the rows still at ≥ 75% of its peak volume

        // ---- piece 2: location against value
        public decimal Value_Edge_Tolerance_Atr = 0.25m;   // "at the edge" = within this × 5m ATR of VAH / VAL
        public int Session_Value_Minimum_Bars = 12;        // until the session has this many 5m bars, location uses prior-day value

        // ---- piece 2: points of interest
        public bool Track_Poor_Extremes = true;
        public bool Poor_Extremes_From_1H = true;
        public int Poor_Extreme_Tolerance_Ticks = 2;     // tops / bottoms within this many ticks count as "the same price"
        public int Poor_Extreme_Touches_Needed = 2;      // that many separate bars at the extreme = flat top / bottom
        public decimal Poor_Extreme_Row_Volume_Multiple = 0.5m;  // or: the extreme row holds ≥ this × average row volume (no tail)
        public int Poi_Clear_Ticks = 2;                  // poor extremes clear when price trades this far through

        public bool Track_Single_Prints = true;
        public int Single_Print_Minimum_Ticks = 12;      // 3 points on NQ

        public bool Track_Naked_Pocs = true;
        public bool Naked_Pocs_From_1H = true;

        public bool Track_High_Delta_Zones = true;
        public bool Track_Stacked_Imbalance_Zones = true;
        public decimal High_Delta_Percentile = 95m;      // 5m |delta| at or above this phase's percentile (last N sessions)
        public decimal High_Delta_Fallback_Multiple = 2.5m;   // until then: ≥ 2.5× the median |delta| of recent 5m bars in the phase
        public int Follow_Through_Bars = 3;              // 5m bars to judge whether price followed the delta
        public decimal Follow_Through_Atr = 0.5m;        // followed through = moved this × ATR beyond the zone in the delta's direction

        public bool Track_Big_Trade_Clusters = true;
        public int Big_Trade_Cluster_Prints = 3;
        public int Big_Trade_Cluster_Width_Ticks = 8;
        public int Big_Trade_Cluster_Window_Minutes = 15;
        public int Acceptance_Closes_To_Clear = 2;       // consecutive 5m closes beyond a zone = accepted through it

        public int Poi_Keep_Days = 10;                   // active points older than this are retired
        public int Poi_Shown_Per_Side = 3;               // nearest points drawn above and below price

        // ---- level map: lineups and tiers
        public decimal Zone_Width_Atr = 0.35m;           // levels within 0.35× the 5m ATR merge into one zone
        public int Tier_A_Score = 8;
        public int Tier_B_Score = 5;

        // ---- regime
        public decimal Trend_Overlap_Below = 0.30m;      // 1H value overlap under 30% (and stepping) = trend
        public decimal Balance_Overlap_Above = 0.60m;    // over 60% = range or chop
        public decimal Poc_Cross_Buffer_Atr = 0.10m;     // a POC cross only counts once price clears it by this × ATR
        public decimal Edge_Test_Atr = 0.25m;            // an edge "test" = within this × ATR of the 60-min high / low
        public int Regime_Rows_Needed = 4;               // of 7 (scaled down when some rows can't be measured)
        public int Regime_Hold_Closes = 3;               // a new regime must hold this many 5m closes
        public int Forming_Minutes_After_Open = 30;      // after the Asia 20:00, London 02:00 and NY 09:30 opens

        // ---- direction
        public decimal Big_Day_Range_Multiple = 1.2m;    // prior day range ≥ 1.2× the median of earlier days = big day
        public decimal Big_Day_Close_Location = 0.25m;   // ... closing in its top / bottom 25% = directional

        // ---- Acceptance vs Denial engine (same defaults as the standalone indicator)
        public int Accept_Score_Needed = 40;
        public int Deny_Score_Needed = 40;
        public int Accept_Closes_Needed = 2;
        public int Verdict_Window_Bars = 8;
        public int Case_Cooldown_Bars = 3;
        public int Touch_Tolerance_Ticks = 2;
        public int Weight_Time = 25, Weight_Volume = 15, Weight_Big_Trades = 20, Weight_Delta = 15, Weight_Cvd = 10, Weight_Retest = 10, Weight_Gamma = 5;
        public decimal Absorption_Max_Extension_Atr = 0.25m;   // absorption: heavy aggression but price extends no more than this past the level
        public decimal Exhaustion_Volume_Fade = 0.6m;          // exhaustion: the last push trades ≤ 60% of the case's earlier average volume

        // ---- idea boxes and entries
        public bool Enter_On_First_Pullback = true;      // false = enter on the verdict bar's close
        public int Pullback_Wait_Bars = 6;
        public decimal Invalidation_Buffer_Atr = 0.15m;
        public int Outcome_Track_Bars = 120;
        public decimal Minimum_Room_R = 2m;              // "room" = a reference level at least this many R away
        public bool Show_Reference_Target = true;
        public decimal Point_Value_Dollars = 2m;         // 1 MNQ
        public int Missed_Idea_Block_Minutes = 30;       // after a missed idea, the same zone + side isn't re-offered for this long

        // ---- manual levels (0 = off)
        public decimal Manual_Call_Wall, Manual_Put_Wall, Manual_Gamma_Flip;
        public decimal Extra_Level_1, Extra_Level_2;
    }
}
