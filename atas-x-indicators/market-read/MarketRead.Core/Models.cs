// Market Read — piece 1 (data foundation): the plain data types everything else is built from.
// No ATAS types live here, so the whole foundation can be tested off the platform.

using System;
using System.Collections.Generic;

namespace MarketRead.Core
{
    /// <summary>Asia 18:00–02:00, London 02:00–07:30, Premarket 07:30–09:30, New York 09:30–18:00 (all ET).
    /// Each phase keeps its own baselines, so a quiet Asia is only ever compared with other Asias.</summary>
    public enum Session_Phase { Asia, London, Premarket, New_York }

    public enum Profile_Kind { Weekly, Prior_Week, Prior_Day, Session, One_Hour, Fifteen_Minute, Five_Minute }

    public enum Level_Kind { Profile_Value, Open, Extreme, Range_Midpoint, Gamma_Wall, Gamma_Flip, Manual }

    public enum Volatility_Tag { Unknown, Quiet, Normal, Expanded }

    /// <summary>One price row of a footprint bar.</summary>
    public class Price_Level_Volume
    {
        public decimal Price;
        public decimal Volume;
        public decimal Bid;   // volume that traded at the bid (sellers hitting)
        public decimal Ask;   // volume that traded at the ask (buyers lifting)
    }

    /// <summary>One aggressive print that cleared the big-trade size for its session.</summary>
    public class Big_Trade_Print
    {
        public DateTime Time_Utc;
        public decimal Volume;
        public int Direction;   // +1 buy, -1 sell
        public decimal Price;
    }

    /// <summary>One closed chart bar as the wrapper hands it over (normally a 1-minute footprint bar).</summary>
    public class Input_Bar
    {
        public int Chart_Bar_Index;
        public DateTime Time_Utc;       // bar open time
        public DateTime End_Time_Utc;   // next bar's open time (or open + bar length)
        public decimal Open, High, Low, Close, Volume, Delta;
        public List<Price_Level_Volume> Price_Levels = new List<Price_Level_Volume>();
        public List<Big_Trade_Print> Big_Trades = new List<Big_Trade_Print>();
    }

    /// <summary>A run of 3+ diagonal imbalances in a row on one side of a footprint bar.</summary>
    public class Stacked_Imbalance
    {
        public int Direction;          // +1 buying imbalance stack, -1 selling
        public decimal Low_Price, High_Price;
        public int Rows;
        public DateTime Time_Utc;
    }

    /// <summary>A closed 5-minute bar plus everything the regime and direction reads need at its close.</summary>
    public class Five_Minute_Bar
    {
        public DateTime Start_Et;
        public DateTime Globex_Day;     // trading date (the Globex day that started 18:00 the evening before)
        public Session_Phase Phase;
        public int Slot_Index;          // 5-minute slot counted from 18:00 ET (0 = 18:00–18:05)

        public decimal Open, High, Low, Close, Volume, Delta;
        public readonly SortedDictionary<decimal, Price_Level_Volume> Price_Levels = new SortedDictionary<decimal, Price_Level_Volume>();

        // order flow
        public decimal Big_Buy_Volume, Big_Sell_Volume;
        public int Big_Buy_Count, Big_Sell_Count;
        public int Stacked_Buy_Imbalances, Stacked_Sell_Imbalances;

        // volatility and participation, each against the same 5-minute slot of the last N sessions
        public decimal Atr;
        public decimal Same_Time_Median_Atr;     // 0 until enough sessions are loaded
        public decimal Atr_Ratio;                // Atr / median, 0 when unknown
        public Volatility_Tag Volatility = Volatility_Tag.Unknown;
        public decimal Same_Time_Median_Volume;
        public decimal Relative_Volume;          // Volume / median, 0 when unknown

        // auction state at the close of this bar
        public decimal Session_Cvd_At_Close;
        public decimal Hour_Cvd_At_Close;
        public decimal Session_Poc_At_Close, Session_Vah_At_Close, Session_Val_At_Close;
        public decimal Developing_Hour_Poc_At_Close;
        public decimal Efficiency_60_Minutes = -1;  // -1 when fewer bars than needed are in the window
        public int Bars_In_60_Minute_Window;
    }

    /// <summary>A level the read can use. Lineup weights and tiers are piece 4; this only says what the level is.</summary>
    public class Market_Level
    {
        public string Name;
        public string Group;            // Weekly, Prior week, Prior day, Session, 1H, 15m, 5m, Open, Extreme, 4H, Gamma, Key
        public Level_Kind Kind;
        public Profile_Kind? Profile;   // set for POC / VAH / VAL levels
        public decimal Price;
        public bool Is_Gamma_Wall;
        public string Gamma_Source = "";   // NDX, QQQ, manual
        public override string ToString() => $"{Name} {Price}";
    }
}
