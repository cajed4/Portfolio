using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Drawing;
using System.Globalization;
using ATAS.Indicators;
using OFT.Attributes;
using OFT.Rendering;
using OFT.Rendering.Context;
using OFT.Rendering.Control;
using OFT.Rendering.Tools;

namespace CustomIndicators;

public enum Risk_Panel_Corner
{
    TopLeft, TopRight, BottomLeft, BottomRight,
    [Display(Name = "Where I dragged it")] Dragged,
}

public enum Position_Sizing_Mode
{
    [Display(Name = "Risk $ (contracts from stop distance)")] RiskDollars,
    [Display(Name = "Quantity (fixed contracts)")] Quantity,
}

// Risk Calculator for ATAS X.
// Draggable entry / stop / target lines plus a small panel:
//   - RISK $ mode: you set the $ you want to risk, it works out the contracts from the stop distance.
//   - QTY mode: you set the contracts, it shows the $ risk.
//   - TP $: optional $ profit goal that places the target line for you (Off = drag it yourself).
//   - Account row: selected account, Day P&L (realized + open) and the live position, read only.
// Calculator only. It never places, changes or cancels orders; trades go through Chart Trader.
[DisplayName("Risk Calculator")]
[Category("Custom")]
public class RiskCalculatorIndicator : Indicator
{
    // Bumped with every change. build_and_install.ps1 reads this to name the saved copy (RiskCalculator.v2.dll, ...).
    public const string Build_Version = "v3";

    private enum Trade_Line { None, Entry, Stop, Target }

    private enum Panel_Button
    {
        Risk_Dollars_Mode, Quantity_Mode, Flip_Direction, Reset_Lines,
        Minus_Size, Plus_Size, Minus_Take_Profit, Plus_Take_Profit,
    }

    private enum Scrollable_Field { None, Size, Take_Profit }

    // ---- Colors and fonts ----
    private static readonly Color entry_line_color = Color.FromArgb(255, 200, 200, 210);
    private static readonly Color target_line_color = Color.FromArgb(255, 58, 190, 118);
    private static readonly Color stop_line_color = Color.FromArgb(255, 225, 80, 80);
    private static readonly Color target_zone_fill_color = Color.FromArgb(32, 58, 190, 118);
    private static readonly Color stop_zone_fill_color = Color.FromArgb(32, 225, 80, 80);
    private static readonly Color panel_background_color = Color.FromArgb(225, 14, 14, 20);
    private static readonly Color panel_border_color = Color.FromArgb(255, 70, 70, 85);
    private static readonly Color button_background_color = Color.FromArgb(255, 45, 45, 58);
    private static readonly Color button_hover_color = Color.FromArgb(255, 70, 70, 95);
    private static readonly Color button_selected_color = Color.FromArgb(255, 60, 110, 170);
    private static readonly Color value_box_color = Color.FromArgb(255, 28, 28, 36);
    private static readonly Color dim_text_color = Color.FromArgb(255, 150, 150, 160);
    private static readonly Color caution_color = Color.FromArgb(255, 235, 175, 60);

    private static readonly RenderFont panel_font = new("Arial", 9);
    private static readonly RenderFont panel_font_bold = new("Arial", 10);
    private static readonly RenderFont panel_font_large = new("Arial", 13);

    private const int line_grab_distance_in_pixels = 6;
    private const int panel_width_in_pixels = 300;
    private const int panel_row_height_in_pixels = 18;
    private const int panel_edge_margin_in_pixels = 10;
    private const int price_label_width_in_pixels = 230;

    // $ per 1.00 point move for one contract. Checked in order, so micros come before their minis.
    private static readonly (string symbol_root, decimal dollars_per_point)[] known_dollars_per_point =
    {
        ("MNQ", 2m), ("MES", 5m), ("MYM", 0.5m), ("M2K", 5m), ("MGC", 10m), ("MCL", 100m),
        ("NQ", 20m), ("ES", 50m), ("YM", 5m), ("RTY", 50m), ("GC", 100m), ("CL", 1000m),
    };

    // ---- Interaction state ----
    private Trade_Line _line_being_dragged = Trade_Line.None;
    private Trade_Line _line_under_mouse = Trade_Line.None;
    private bool _panel_is_being_dragged;
    private Point _panel_drag_start_mouse = Point.Empty;
    private Point _panel_drag_start_offset = Point.Empty;

    // The visible price chart area. Same source Bias Forecast uses for its panels
    // (ChartArea doesn't line up with what's on screen, which pushed the other corners off the chart).
    private Rectangle Chart_Region => Container.Region;

    // ---- Panel size ----
    private const int minimum_panel_size_percent = 60;
    private const int maximum_panel_size_percent = 200;
    private bool _panel_is_being_resized;
    private Point _resize_start_mouse = Point.Empty;
    private int _resize_start_percent = 100;
    private int _resize_start_width = 300;
    private Rectangle _resize_grip_area = Rectangle.Empty;

    private float Panel_Scale => Math.Clamp(PanelSizePercent, minimum_panel_size_percent, maximum_panel_size_percent) / 100f;

    // Scales a panel measurement (designed at 100%) to the current panel size.
    private int S(int pixels_at_full_size) => (int)Math.Round(pixels_at_full_size * Panel_Scale);

    private int Scaled_Panel_Width => S(panel_width_in_pixels);

    // Panel fonts follow the panel size. Rebuilt only when the size changes.
    private RenderFont scaled_font = panel_font;
    private RenderFont scaled_font_bold = panel_font_bold;
    private RenderFont scaled_font_large = panel_font_large;
    private float _fonts_built_for_scale = 1f;

    private void Rebuild_Panel_Fonts_If_Size_Changed()
    {
        var panel_scale = Panel_Scale;
        if (Math.Abs(panel_scale - _fonts_built_for_scale) < 0.001f) return;
        scaled_font = new RenderFont("Arial", 9f * panel_scale);
        scaled_font_bold = new RenderFont("Arial", 10f * panel_scale);
        scaled_font_large = new RenderFont("Arial", 13f * panel_scale);
        _fonts_built_for_scale = panel_scale;
    }
    private Point _last_mouse_location = Point.Empty;
    private Rectangle _panel_area = Rectangle.Empty;
    private readonly Dictionary<Panel_Button, Rectangle> _panel_button_areas = new();
    private readonly Dictionary<Scrollable_Field, Rectangle> _scrollable_field_areas = new();

    public RiskCalculatorIndicator() : base(true)
    {
        DenyToChangePanel = true;
        EnableCustomDrawing = true;
        DataSeries[0].IsHidden = true;
        SubscribeToDrawingEvents(DrawingLayouts.Final | DrawingLayouts.LatestBar);
    }

    // =====================================================================================
    // Settings
    // =====================================================================================
    [Display(Name = "Sizing mode", GroupName = "1. Sizing", Order = 10,
        Description = "Risk $: set the dollars to risk and it works out contracts from the stop. " +
                      "Quantity: set contracts and it shows the dollars. Also switchable on the panel.")]
    public Position_Sizing_Mode SizingMode { get; set; } = Position_Sizing_Mode.RiskDollars;

    private decimal _risk_dollars_goal = 200m;
    [Display(Name = "Risk $ per trade", GroupName = "1. Sizing", Order = 20,
        Description = "Used in Risk $ mode. Change it on the panel with - / + or the mouse wheel.")]
    public decimal RiskDollarsGoal { get => _risk_dollars_goal; set => _risk_dollars_goal = Math.Max(0m, value); }

    private decimal _risk_dollars_step = 25m;
    [Display(Name = "Risk $ step", GroupName = "1. Sizing", Order = 30)]
    public decimal RiskDollarsStep { get => _risk_dollars_step; set => _risk_dollars_step = Math.Max(1m, value); }

    private int _contracts = 4;
    [Display(Name = "Contracts", GroupName = "1. Sizing", Order = 40,
        Description = "Used in Quantity mode. Change it on the panel with - / + or the mouse wheel.")]
    [Range(1, 1000)]
    public int Contracts { get => _contracts; set => _contracts = Math.Max(1, value); }

    private int _max_contracts = 20;
    [Display(Name = "Max contracts", GroupName = "1. Sizing", Order = 50,
        Description = "Neither mode ever goes above this.")]
    [Range(1, 1000)]
    public int MaxContracts { get => _max_contracts; set => _max_contracts = Math.Max(1, value); }

    private decimal _dollars_per_point_override;
    [Display(Name = "$ per point (0 = auto)", GroupName = "1. Sizing", Order = 60,
        Description = "Dollar value of a 1.00 point move for one contract. 0 picks it from the symbol " +
                      "(MNQ 2, MES 5, NQ 20, ES 50, MGC 10, GC 100, MYM 0.5, YM 5, M2K 5, RTY 50, MCL 100, CL 1000).")]
    public decimal DollarsPerPointOverride { get => _dollars_per_point_override; set => _dollars_per_point_override = Math.Max(0m, value); }

    private decimal _take_profit_dollars;
    [Display(Name = "TP $ (0 = Off)", GroupName = "2. Take profit", Order = 10,
        Description = "When above 0, the target line is placed so the trade makes this many dollars at the " +
                      "current size, and it can't be dragged. 0 = Off: drag the target yourself.")]
    public decimal TakeProfitDollars { get => _take_profit_dollars; set => _take_profit_dollars = Math.Max(0m, value); }

    private decimal _take_profit_step = 25m;
    [Display(Name = "TP $ step", GroupName = "2. Take profit", Order = 20)]
    public decimal TakeProfitStep { get => _take_profit_step; set => _take_profit_step = Math.Max(1m, value); }

    private decimal _normal_risk_dollars = 200m;
    [Display(Name = "Normal risk per trade ($)", GroupName = "3. Risk limits", Order = 10,
        Description = "Risk at or under this shows green.")]
    public decimal NormalRiskDollars { get => _normal_risk_dollars; set => _normal_risk_dollars = Math.Max(0m, value); }

    private decimal _max_risk_dollars = 300m;
    [Display(Name = "Max risk per trade ($)", GroupName = "3. Risk limits", Order = 20,
        Description = "Risk between normal and max shows amber. Above max shows red.")]
    public decimal MaxRiskDollars { get => _max_risk_dollars; set => _max_risk_dollars = Math.Max(0m, value); }

    private int _default_stop_ticks = 40;
    [Display(Name = "Reset: stop distance (ticks)", GroupName = "4. Lines", Order = 10,
        Description = "Where the stop goes when you press Reset. 40 ticks = 10 points on NQ/MNQ/ES/MES.")]
    [Range(1, 100000)]
    public int DefaultStopTicks { get => _default_stop_ticks; set => _default_stop_ticks = Math.Max(1, value); }

    private int _default_target_ticks = 80;
    [Display(Name = "Reset: target distance (ticks)", GroupName = "4. Lines", Order = 20,
        Description = "Where the target goes when you press Reset (ignored while TP $ is on).")]
    [Range(1, 100000)]
    public int DefaultTargetTicks { get => _default_target_ticks; set => _default_target_ticks = Math.Max(1, value); }

    [Display(Name = "Dragging entry moves stop and target too", GroupName = "4. Lines", Order = 30,
        Description = "On: drag the entry line to slide the whole trade (like TradingView). " +
                      "Off: the entry line moves by itself.")]
    public bool EntryDragMovesWholeTrade { get; set; } = true;

    [Display(Name = "Follow live position", GroupName = "4. Lines", Order = 40,
        Description = "While you're in a position, the entry line locks to your average fill, the side matches " +
                      "your position, and the $ math uses your real size. Stop and target stay draggable.")]
    public bool FollowLivePosition { get; set; } = true;

    [Display(Name = "Show account and Day P&L", GroupName = "5. Panel", Order = 10)]
    public bool ShowAccountRow { get; set; } = true;

    [Display(Name = "Panel corner", GroupName = "5. Panel", Order = 20,
        Description = "Pick a corner, or drag the panel by its background anywhere on the chart " +
                      "(this switches to 'Where I dragged it'). Pick a corner again to snap it back.")]
    public Risk_Panel_Corner PanelCorner { get; set; } = Risk_Panel_Corner.TopLeft;

    private int _panel_size_percent = 100;
    [Display(Name = "Panel size (%)", GroupName = "5. Panel", Order = 30,
        Description = "60-200%. You can also drag the grip in the panel's bottom-right corner.")]
    [Range(60, 200)]
    public int PanelSizePercent
    {
        get => _panel_size_percent;
        set => _panel_size_percent = Math.Clamp(value, minimum_panel_size_percent, maximum_panel_size_percent);
    }

    // Where the dragged panel sits, measured from the chart's top-left. Saved with the template.
    [Browsable(false)] public int PanelOffsetX { get; set; } = 10;
    [Browsable(false)] public int PanelOffsetY { get; set; } = 10;

    // Line prices are saved with the chart template so they survive a reload. Not shown in settings.
    [Browsable(false)] public decimal SavedEntryPrice { get; set; }
    [Browsable(false)] public decimal SavedStopPrice { get; set; }
    [Browsable(false)] public decimal SavedTargetPrice { get; set; }

    // =====================================================================================
    // Calculation (nothing per bar; everything happens on render and on mouse input)
    // =====================================================================================
    protected override void OnCalculate(int bar, decimal value) { }

    private decimal Tick_Size => InstrumentInfo?.TickSize ?? 0m;

    private decimal Last_Price => CurrentBar > 0 ? GetCandle(CurrentBar - 1).Close : 0m;

    private string Symbol_Name => (InstrumentInfo?.Instrument ?? string.Empty).Trim().ToUpperInvariant();

    private decimal Dollars_Per_Point
    {
        get
        {
            if (_dollars_per_point_override > 0m) return _dollars_per_point_override;
            foreach (var (symbol_root, dollars_per_point) in known_dollars_per_point)
                if (Symbol_Name.StartsWith(symbol_root, StringComparison.Ordinal)) return dollars_per_point;
            return 0m;
        }
    }

    // The stop decides the side, so the side still makes sense while TP $ is moving the target.
    private bool Is_Long_Trade => SavedStopPrice != SavedEntryPrice
        ? SavedStopPrice < SavedEntryPrice
        : SavedTargetPrice > SavedEntryPrice;

    private bool Lines_Are_On_Correct_Sides => Is_Long_Trade
        ? SavedStopPrice < SavedEntryPrice && SavedTargetPrice > SavedEntryPrice
        : SavedStopPrice > SavedEntryPrice && SavedTargetPrice < SavedEntryPrice;

    private bool Take_Profit_Dollars_Is_On => _take_profit_dollars > 0m;

    // ---- Live account (read only) ----
    private decimal Live_Position_Volume => TradingManager?.Position?.Volume ?? 0m;

    private bool Is_Following_Live_Position => FollowLivePosition && Live_Position_Volume != 0m
                                               && (TradingManager?.Position?.AveragePrice ?? 0m) > 0m;

    private decimal Risk_Dollars_Per_Contract => Math.Abs(SavedEntryPrice - SavedStopPrice) * Dollars_Per_Point;

    // The size every $ number on the panel and lines uses.
    private int Contracts_Used_For_Math
    {
        get
        {
            if (Is_Following_Live_Position) return (int)Math.Abs(Live_Position_Volume);
            if (SizingMode == Position_Sizing_Mode.Quantity) return Math.Min(_contracts, _max_contracts);
            return Contracts_That_Fit_Risk_Dollars;
        }
    }

    private int Contracts_That_Fit_Risk_Dollars
    {
        get
        {
            var risk_dollars_per_contract = Risk_Dollars_Per_Contract;
            if (risk_dollars_per_contract <= 0m) return 0;
            var contracts_that_fit = (int)Math.Floor(_risk_dollars_goal / risk_dollars_per_contract);
            return Math.Max(0, Math.Min(contracts_that_fit, _max_contracts));
        }
    }

    private decimal Round_To_Tick(decimal price)
    {
        var tick_size = Tick_Size;
        return tick_size <= 0m ? price : Math.Round(price / tick_size, MidpointRounding.AwayFromZero) * tick_size;
    }

    private void Reset_Lines_Around_Last_Price(bool make_it_long)
    {
        var tick_size = Tick_Size;
        var entry_price = Round_To_Tick(Last_Price);
        if (tick_size <= 0m || entry_price <= 0m) return;

        var direction_sign = make_it_long ? 1m : -1m;
        SavedEntryPrice = entry_price;
        SavedStopPrice = entry_price - direction_sign * _default_stop_ticks * tick_size;
        SavedTargetPrice = entry_price + direction_sign * _default_target_ticks * tick_size;
    }

    private void Flip_Trade_Direction()
    {
        // Mirror stop and target around the entry so the distances stay the same.
        var stop_distance = SavedStopPrice - SavedEntryPrice;
        var target_distance = SavedTargetPrice - SavedEntryPrice;
        SavedStopPrice = SavedEntryPrice - stop_distance;
        SavedTargetPrice = SavedEntryPrice - target_distance;
    }

    // While in a position: entry = average fill, and the side matches the position.
    private void Sync_Lines_To_Live_Position()
    {
        if (!Is_Following_Live_Position) return;

        var live_average_price = Round_To_Tick(TradingManager.Position.AveragePrice);
        var position_is_long = Live_Position_Volume > 0m;
        if (position_is_long != Is_Long_Trade) Flip_Trade_Direction();

        var price_shift = live_average_price - SavedEntryPrice;
        SavedEntryPrice = live_average_price;
        SavedStopPrice += price_shift;
        SavedTargetPrice += price_shift;
    }

    // TP $ on: put the target where the trade makes at least that many dollars at the current size.
    private void Place_Target_From_Take_Profit_Dollars()
    {
        if (!Take_Profit_Dollars_Is_On) return;

        var contracts = Contracts_Used_For_Math;
        var dollars_per_point = Dollars_Per_Point;
        var tick_size = Tick_Size;
        if (contracts <= 0 || dollars_per_point <= 0m || tick_size <= 0m) return;

        var points_needed = _take_profit_dollars / (dollars_per_point * contracts);
        var ticks_needed = Math.Max(1m, Math.Ceiling(points_needed / tick_size));
        SavedTargetPrice = SavedEntryPrice + (Is_Long_Trade ? 1m : -1m) * ticks_needed * tick_size;
    }

    // =====================================================================================
    // Price <-> pixel
    // =====================================================================================
    private int Price_To_Y(decimal price) => ChartInfo.PriceChartContainer.GetYByPrice(price, false);

    // Uses two known prices to get the scale, so it only needs GetYByPrice.
    private decimal Y_To_Price(int y)
    {
        var tick_size = Tick_Size;
        var reference_price = SavedEntryPrice > 0m ? SavedEntryPrice : Last_Price;
        var reference_y = Price_To_Y(reference_price);
        var y_one_hundred_ticks_higher = Price_To_Y(reference_price + 100m * tick_size);
        var pixels_for_one_hundred_ticks = reference_y - y_one_hundred_ticks_higher;
        if (pixels_for_one_hundred_ticks == 0) return reference_price;

        var price_per_pixel = 100m * tick_size / pixels_for_one_hundred_ticks;
        return reference_price + (reference_y - y) * price_per_pixel;
    }

    // =====================================================================================
    // Drawing
    // =====================================================================================
    protected override void OnRender(RenderContext context, DrawingLayouts layout)
    {
        if (ChartInfo == null || CurrentBar <= 1 || Tick_Size <= 0m) return;

        if (SavedEntryPrice <= 0m || SavedStopPrice <= 0m || SavedTargetPrice <= 0m)
            Reset_Lines_Around_Last_Price(make_it_long: true);
        if (SavedEntryPrice <= 0m) return;

        Sync_Lines_To_Live_Position();
        Place_Target_From_Take_Profit_Dollars();

        Draw_Trade_Zones(context);
        Draw_One_Trade_Line(context, Trade_Line.Target, SavedTargetPrice, target_line_color, Take_Profit_Dollars_Is_On ? "TP $" : "TP");
        Draw_One_Trade_Line(context, Trade_Line.Stop, SavedStopPrice, stop_line_color, "SL");
        Draw_One_Trade_Line(context, Trade_Line.Entry, SavedEntryPrice, entry_line_color, Is_Following_Live_Position ? "FILL" : "ENTRY");
        Draw_Panel(context);
    }

    private void Draw_Trade_Zones(RenderContext context)
    {
        var zone_width = (int)(Chart_Region.Width * 0.4);
        var zone_left = Chart_Region.Right - zone_width;
        var entry_y = Price_To_Y(SavedEntryPrice);

        Fill_Vertical_Band(context, target_zone_fill_color, zone_left, zone_width, entry_y, Price_To_Y(SavedTargetPrice));
        Fill_Vertical_Band(context, stop_zone_fill_color, zone_left, zone_width, entry_y, Price_To_Y(SavedStopPrice));
    }

    private void Fill_Vertical_Band(RenderContext context, Color fill_color, int left, int width, int first_y, int second_y)
    {
        var top_y = Math.Max(Chart_Region.Top, Math.Min(first_y, second_y));
        var bottom_y = Math.Min(Chart_Region.Bottom, Math.Max(first_y, second_y));
        if (bottom_y <= top_y) return;
        context.FillRectangle(fill_color, new Rectangle(left, top_y, width, bottom_y - top_y));
    }

    private void Draw_One_Trade_Line(RenderContext context, Trade_Line which_line, decimal line_price, Color line_color, string line_name)
    {
        var line_y = Price_To_Y(line_price);
        var label_text = $"{line_name}  {Format_Price(line_price)}{Distance_And_Dollars_Text(which_line, line_price)}";
        var label_x = Chart_Region.Right - price_label_width_in_pixels - 4;

        // Off screen: pin a small tag to the top or bottom edge so you know where it went.
        if (line_y < Chart_Region.Top || line_y > Chart_Region.Bottom)
        {
            var arrow_text = line_y < Chart_Region.Top ? "▲ " : "▼ ";
            var pinned_y = line_y < Chart_Region.Top ? Chart_Region.Top + 2 : Chart_Region.Bottom - 18;
            context.FillRectangle(Color.FromArgb(200, 20, 20, 26), new Rectangle(label_x, pinned_y, price_label_width_in_pixels, 16));
            context.DrawString(arrow_text + label_text, panel_font, line_color, label_x + 4, pinned_y + 1);
            return;
        }

        var line_is_active = _line_being_dragged == which_line || _line_under_mouse == which_line;
        var line_pen = new RenderPen(line_color, line_is_active ? 3 : 1);
        context.DrawLine(line_pen, Chart_Region.Left, line_y, Chart_Region.Right, line_y);

        var label_box = new Rectangle(label_x, line_y - 8, price_label_width_in_pixels, 16);
        context.FillRectangle(Color.FromArgb(230, 20, 20, 26), label_box);
        context.DrawRectangle(new RenderPen(line_color), label_box);
        context.DrawString(label_text, panel_font, line_color, label_x + 4, line_y - 7);
    }

    private string Distance_And_Dollars_Text(Trade_Line which_line, decimal line_price)
    {
        var contracts = Contracts_Used_For_Math;
        if (which_line == Trade_Line.Entry) return $"   x{contracts}";

        var distance_in_points = Math.Abs(line_price - SavedEntryPrice);
        var distance_in_ticks = distance_in_points / Tick_Size;
        var dollars_for_position = distance_in_points * Dollars_Per_Point * contracts;
        var sign_text = which_line == Trade_Line.Target ? "+" : "−";
        var dollars_text = Dollars_Per_Point > 0m ? $"   {sign_text}{Format_Dollars(dollars_for_position)}" : string.Empty;
        return $"   {distance_in_ticks:0}t{dollars_text}";
    }

    private void Draw_Panel(RenderContext context)
    {
        Rebuild_Panel_Fonts_If_Size_Changed();
        var tick_size = Tick_Size;
        var dollars_per_point = Dollars_Per_Point;
        var contracts = Contracts_Used_For_Math;

        var risk_points = Math.Abs(SavedEntryPrice - SavedStopPrice);
        var reward_points = Math.Abs(SavedTargetPrice - SavedEntryPrice);
        var risk_ticks = risk_points / tick_size;
        var reward_ticks = reward_points / tick_size;
        var risk_dollars_per_contract = risk_points * dollars_per_point;
        var reward_dollars_per_contract = reward_points * dollars_per_point;
        var total_risk_dollars = risk_dollars_per_contract * contracts;
        var total_reward_dollars = reward_dollars_per_contract * contracts;
        var reward_to_risk_ratio = risk_points > 0m ? reward_points / risk_points : 0m;

        var show_account_rows = ShowAccountRow && TradingManager != null;
        var number_of_rows = 10 + (show_account_rows ? 4 : 0);
        var panel_height = number_of_rows * S(panel_row_height_in_pixels) + S(22);
        _panel_area = Panel_Rectangle(panel_height);
        _panel_button_areas.Clear();
        _scrollable_field_areas.Clear();

        context.FillRectangle(panel_background_color, _panel_area);
        context.DrawRectangle(new RenderPen(panel_border_color), _panel_area);
        Draw_Resize_Grip(context);

        var left_x = _panel_area.X + S(8);
        var right_edge_x = _panel_area.Right - S(8);
        var row_y = _panel_area.Y + S(5);
        var price_column_x = left_x + S(52);
        var ticks_column_x = left_x + S(122);
        var dollars_column_x = left_x + S(214);

        // ---- Title ----
        var direction_text = Lines_Are_On_Correct_Sides ? (Is_Long_Trade ? "LONG" : "SHORT") : "CHECK LINES";
        var direction_color = Lines_Are_On_Correct_Sides ? (Is_Long_Trade ? target_line_color : stop_line_color) : caution_color;
        context.DrawString("Risk Calculator", scaled_font_bold, Color.White, left_x, row_y);
        context.DrawString(direction_text, scaled_font_bold, direction_color, left_x + S(110), row_y);
        var symbol_text = dollars_per_point > 0m ? $"{Symbol_Name}  ${dollars_per_point:0.##}/pt" : Symbol_Name;
        context.DrawString(symbol_text, scaled_font, dim_text_color, left_x + S(190), row_y + S(1));
        row_y += S(panel_row_height_in_pixels) + S(2);

        // ---- Account, Day P&L, live position (read only) ----
        if (show_account_rows)
        {
            var portfolio = TradingManager.Portfolio;
            var position = TradingManager.Position;

            var account_text = portfolio?.AccountID ?? "No account selected";
            if (account_text.Length > 40) account_text = account_text.Substring(0, 39) + "…";
            context.DrawString(account_text, scaled_font, dim_text_color, left_x, row_y);
            row_y += S(panel_row_height_in_pixels);

            var realized_pnl = portfolio?.ClosedPnL ?? 0m;
            var open_pnl = portfolio?.OpenPnL ?? 0m;
            var day_pnl = realized_pnl + open_pnl;
            context.DrawString("DAY P&L", scaled_font, dim_text_color, left_x, row_y + S(3));
            context.DrawString(Format_Signed_Dollars(day_pnl), scaled_font_large, Pnl_Color(day_pnl), left_x + S(58), row_y);
            row_y += S(panel_row_height_in_pixels) + S(2);
            context.DrawString($"Realized {Format_Signed_Dollars(realized_pnl)}  ·  Open {Format_Signed_Dollars(open_pnl)}",
                scaled_font, dim_text_color, left_x, row_y);
            row_y += S(panel_row_height_in_pixels);

            var live_volume = position?.Volume ?? 0m;
            if (live_volume == 0m)
            {
                context.DrawString("Flat", scaled_font, dim_text_color, left_x, row_y);
            }
            else
            {
                var live_side_text = live_volume > 0m ? "LONG" : "SHORT";
                var live_side_color = live_volume > 0m ? target_line_color : stop_line_color;
                context.DrawString($"{live_side_text} {Math.Abs(live_volume):0} @ {Format_Price(position.AveragePrice)}",
                    scaled_font_bold, live_side_color, left_x, row_y);
                context.DrawString($"open {Format_Signed_Dollars(position.UnrealizedPnL)}", scaled_font,
                    Pnl_Color(position.UnrealizedPnL), left_x + S(175), row_y + S(1));
            }
            row_y += S(panel_row_height_in_pixels) + S(2);
            Draw_Separator(context, row_y - S(3));
        }

        // ---- Mode toggle + Flip / Reset ----
        var risk_dollars_mode_is_on = SizingMode == Position_Sizing_Mode.RiskDollars;
        Draw_Button(context, Panel_Button.Risk_Dollars_Mode, "RISK $", left_x, row_y, S(56), is_selected: risk_dollars_mode_is_on);
        Draw_Button(context, Panel_Button.Quantity_Mode, "QTY", left_x + S(60), row_y, S(44), is_selected: !risk_dollars_mode_is_on);
        Draw_Button(context, Panel_Button.Flip_Direction, "Flip", right_edge_x - S(110), row_y, S(50));
        Draw_Button(context, Panel_Button.Reset_Lines, "Reset", right_edge_x - S(56), row_y, S(56));
        row_y += S(panel_row_height_in_pixels) + S(4);

        // ---- Size row: Risk $ or Contracts ----
        if (risk_dollars_mode_is_on)
        {
            context.DrawString("Risk $", scaled_font, dim_text_color, left_x, row_y + S(2));
            Draw_Stepper(context, Scrollable_Field.Size, Panel_Button.Minus_Size, Panel_Button.Plus_Size,
                Format_Whole_Dollars(_risk_dollars_goal), left_x + S(62), row_y);
            var size_result_text = Is_Following_Live_Position
                ? $"live: {contracts} ct"
                : $"= {contracts} contract{(contracts == 1 ? "" : "s")}";
            context.DrawString(size_result_text, scaled_font_bold, contracts > 0 ? Color.White : caution_color, left_x + S(200), row_y + S(2));
        }
        else
        {
            context.DrawString("Contracts", scaled_font, dim_text_color, left_x, row_y + S(2));
            Draw_Stepper(context, Scrollable_Field.Size, Panel_Button.Minus_Size, Panel_Button.Plus_Size,
                Math.Min(_contracts, _max_contracts).ToString(CultureInfo.InvariantCulture), left_x + S(62), row_y);
            if (Is_Following_Live_Position)
                context.DrawString($"live: {contracts} ct", scaled_font_bold, Color.White, left_x + S(200), row_y + S(2));
        }
        row_y += S(panel_row_height_in_pixels) + S(4);

        // ---- TP $ row ----
        context.DrawString("TP $", scaled_font, dim_text_color, left_x, row_y + S(2));
        Draw_Stepper(context, Scrollable_Field.Take_Profit, Panel_Button.Minus_Take_Profit, Panel_Button.Plus_Take_Profit,
            Take_Profit_Dollars_Is_On ? Format_Whole_Dollars(_take_profit_dollars) : "Off", left_x + S(62), row_y);
        context.DrawString(Take_Profit_Dollars_Is_On ? "target locked" : "drag target", scaled_font, dim_text_color, left_x + S(200), row_y + S(2));
        row_y += S(panel_row_height_in_pixels) + S(6);
        Draw_Separator(context, row_y - S(3));

        // ---- Entry / Target / Stop ----
        context.DrawString(Is_Following_Live_Position ? "Fill" : "Entry", scaled_font, dim_text_color, left_x, row_y);
        context.DrawString(Format_Price(SavedEntryPrice), scaled_font, entry_line_color, price_column_x, row_y);
        context.DrawString($"x{contracts}", scaled_font, entry_line_color, ticks_column_x, row_y);
        row_y += S(panel_row_height_in_pixels);

        context.DrawString("Target", scaled_font, dim_text_color, left_x, row_y);
        context.DrawString(Format_Price(SavedTargetPrice), scaled_font, target_line_color, price_column_x, row_y);
        context.DrawString($"+{reward_ticks:0}t  {reward_points:0.##}pt", scaled_font, target_line_color, ticks_column_x, row_y);
        if (dollars_per_point > 0m)
            context.DrawString("+" + Format_Dollars(total_reward_dollars), scaled_font_bold, target_line_color, dollars_column_x, row_y);
        row_y += S(panel_row_height_in_pixels);

        context.DrawString("Stop", scaled_font, dim_text_color, left_x, row_y);
        context.DrawString(Format_Price(SavedStopPrice), scaled_font, stop_line_color, price_column_x, row_y);
        context.DrawString($"−{risk_ticks:0}t  {risk_points:0.##}pt", scaled_font, stop_line_color, ticks_column_x, row_y);
        if (dollars_per_point > 0m)
            context.DrawString("−" + Format_Dollars(total_risk_dollars), scaled_font_bold, stop_line_color, dollars_column_x, row_y);
        row_y += S(panel_row_height_in_pixels);

        // ---- R:R and per-contract numbers ----
        context.DrawString($"R:R  1 : {reward_to_risk_ratio:0.00}", scaled_font_bold, Color.White, left_x, row_y);
        if (dollars_per_point > 0m)
            context.DrawString($"1 ct: −{Format_Dollars(risk_dollars_per_contract)} / +{Format_Dollars(reward_dollars_per_contract)}",
                scaled_font, dim_text_color, left_x + S(110), row_y + S(1));
        row_y += S(panel_row_height_in_pixels);

        // ---- Risk vs your limits ----
        if (dollars_per_point <= 0m)
        {
            context.DrawString("Unknown symbol: set \"$ per point\" in settings", scaled_font, caution_color, left_x, row_y);
            return;
        }
        if (!Lines_Are_On_Correct_Sides)
        {
            context.DrawString("Stop and target must be on opposite sides of entry", scaled_font, caution_color, left_x, row_y);
            return;
        }
        if (contracts == 0)
        {
            context.DrawString($"Stop too wide for 1 contract at {Format_Whole_Dollars(_risk_dollars_goal)}", scaled_font_bold, caution_color, left_x, row_y);
            return;
        }

        var risk_color = total_risk_dollars <= _normal_risk_dollars ? target_line_color
            : total_risk_dollars <= _max_risk_dollars ? caution_color
            : stop_line_color;
        var risk_label = total_risk_dollars <= _normal_risk_dollars ? "OK"
            : total_risk_dollars <= _max_risk_dollars ? "ABOVE"
            : "OVER MAX";
        context.DrawString($"Risk {Format_Dollars(total_risk_dollars)}  {risk_label}", scaled_font_bold, risk_color, left_x, row_y);
        context.DrawString($"limits {Format_Whole_Dollars(_normal_risk_dollars)} / {Format_Whole_Dollars(_max_risk_dollars)}",
            scaled_font, dim_text_color, left_x + S(175), row_y + S(1));
    }

    private Rectangle Panel_Rectangle(int panel_height)
    {
        var chart_region = Chart_Region;
        int panel_x, panel_y;

        if (PanelCorner == Risk_Panel_Corner.Dragged)
        {
            panel_x = chart_region.Left + PanelOffsetX;
            panel_y = chart_region.Top + PanelOffsetY;
        }
        else
        {
            var is_left = PanelCorner is Risk_Panel_Corner.TopLeft or Risk_Panel_Corner.BottomLeft;
            var is_top = PanelCorner is Risk_Panel_Corner.TopLeft or Risk_Panel_Corner.TopRight;
            panel_x = is_left ? chart_region.Left + panel_edge_margin_in_pixels
                : chart_region.Right - Scaled_Panel_Width - panel_edge_margin_in_pixels;
            panel_y = is_top ? chart_region.Top + panel_edge_margin_in_pixels
                : chart_region.Bottom - panel_height - panel_edge_margin_in_pixels;
        }

        // Never let it leave the visible chart (small window, resized chart, old saved position).
        panel_x = Math.Max(chart_region.Left, Math.Min(panel_x, chart_region.Right - Scaled_Panel_Width));
        panel_y = Math.Max(chart_region.Top, Math.Min(panel_y, chart_region.Bottom - panel_height));
        return new Rectangle(panel_x, panel_y, Scaled_Panel_Width, panel_height);
    }

    // Three short diagonal strokes in the bottom-right corner, like a window resize grip.
    private void Draw_Resize_Grip(RenderContext context)
    {
        var grip_size = Math.Max(10, S(14));
        _resize_grip_area = new Rectangle(_panel_area.Right - grip_size, _panel_area.Bottom - grip_size, grip_size, grip_size);

        var grip_is_active = _panel_is_being_resized || _resize_grip_area.Contains(_last_mouse_location);
        var grip_pen = new RenderPen(grip_is_active ? Color.White : dim_text_color);
        var right_x = _panel_area.Right - 3;
        var bottom_y = _panel_area.Bottom - 3;
        foreach (var stroke_length in new[] { grip_size - 4, (grip_size - 4) * 2 / 3, (grip_size - 4) / 3 })
            context.DrawLine(grip_pen, right_x - stroke_length, bottom_y, right_x, bottom_y - stroke_length);
    }

    private void Draw_Separator(RenderContext context, int y)
    {
        context.DrawLine(new RenderPen(panel_border_color), _panel_area.X + S(6), y, _panel_area.Right - S(6), y);
    }

    // [-] value [+], like the screenshot. The value box also takes the mouse wheel.
    private void Draw_Stepper(RenderContext context, Scrollable_Field which_field, Panel_Button minus_button,
        Panel_Button plus_button, string value_text, int x, int y)
    {
        var button_width = S(22);
        var value_box_width = S(70);

        Draw_Button(context, minus_button, "−", x, y, button_width);

        var value_box = new Rectangle(x + button_width + S(2), y, value_box_width, S(panel_row_height_in_pixels));
        _scrollable_field_areas[which_field] = value_box;
        context.FillRectangle(value_box_color, value_box);
        context.DrawRectangle(new RenderPen(panel_border_color), value_box);
        var approximate_text_width = value_text.Length * S(7);
        context.DrawString(value_text, scaled_font_bold, Color.White,
            value_box.X + Math.Max(S(2), (value_box_width - approximate_text_width) / 2), y + S(2));

        Draw_Button(context, plus_button, "+", value_box.Right + S(2), y, button_width);
    }

    private void Draw_Button(RenderContext context, Panel_Button which_button, string button_text, int x, int y, int width,
        bool is_selected = false)
    {
        var button_area = new Rectangle(x, y, width, S(panel_row_height_in_pixels));
        _panel_button_areas[which_button] = button_area;

        var mouse_is_over_button = button_area.Contains(_last_mouse_location);
        var fill_color = is_selected ? button_selected_color : mouse_is_over_button ? button_hover_color : button_background_color;
        context.FillRectangle(fill_color, button_area);
        context.DrawRectangle(new RenderPen(panel_border_color), button_area);

        var approximate_text_width = button_text.Length * S(6);
        context.DrawString(button_text, scaled_font_bold, is_selected || mouse_is_over_button ? Color.White : Color.Gainsboro,
            x + Math.Max(S(2), (width - approximate_text_width) / 2), y + S(2));
    }

    private string Format_Price(decimal price)
    {
        var tick_text = Tick_Size.ToString(CultureInfo.InvariantCulture);
        var decimal_point_index = tick_text.IndexOf('.');
        var decimals_in_tick = decimal_point_index < 0 ? 0 : tick_text.TrimEnd('0').Length - decimal_point_index - 1;
        return price.ToString("N" + Math.Max(0, decimals_in_tick), CultureInfo.InvariantCulture);
    }

    private static string Format_Dollars(decimal dollars) => "$" + dollars.ToString("N2", CultureInfo.InvariantCulture);

    private static string Format_Whole_Dollars(decimal dollars) => "$" + dollars.ToString("N0", CultureInfo.InvariantCulture);

    private static string Format_Signed_Dollars(decimal dollars) =>
        (dollars < 0m ? "−" : dollars > 0m ? "+" : "") + Format_Dollars(Math.Abs(dollars));

    private Color Pnl_Color(decimal pnl) => pnl > 0m ? target_line_color : pnl < 0m ? stop_line_color : Color.White;

    // =====================================================================================
    // Mouse
    // =====================================================================================
    private Trade_Line Find_Line_Under_Mouse(int mouse_y)
    {
        if (ChartInfo == null || SavedEntryPrice <= 0m) return Trade_Line.None;

        // Checked target, stop, entry: if lines overlap, you grab stop/target before entry.
        // Locked lines (TP $ target, live-position entry) can't be grabbed.
        var closest_line = Trade_Line.None;
        var closest_distance = line_grab_distance_in_pixels + 1;
        foreach (var (which_line, line_price) in new[]
                 {
                     (Trade_Line.Target, SavedTargetPrice), (Trade_Line.Stop, SavedStopPrice), (Trade_Line.Entry, SavedEntryPrice),
                 })
        {
            if (which_line == Trade_Line.Target && Take_Profit_Dollars_Is_On) continue;
            if (which_line == Trade_Line.Entry && Is_Following_Live_Position) continue;

            var distance_to_line = Math.Abs(Price_To_Y(line_price) - mouse_y);
            if (distance_to_line < closest_distance)
            {
                closest_distance = distance_to_line;
                closest_line = which_line;
            }
        }
        return closest_line;
    }

    public override bool ProcessMouseDown(RenderControlMouseEventArgs e)
    {
        if (e.Button != RenderControlMouseButtons.Left) return false;
        var mouse_location = e.Location;

        if (_resize_grip_area.Contains(mouse_location))
        {
            _panel_is_being_resized = true;
            _resize_start_mouse = mouse_location;
            _resize_start_percent = PanelSizePercent;
            _resize_start_width = Math.Max(1, _panel_area.Width);
            return true;
        }

        if (_panel_area.Contains(mouse_location))
        {
            if (Handle_Panel_Click(mouse_location)) return true;

            // Not on a button: start moving the panel (same as Bias Forecast's sizing panel).
            var chart_region = Chart_Region;
            PanelOffsetX = _panel_area.X - chart_region.Left;
            PanelOffsetY = _panel_area.Y - chart_region.Top;
            PanelCorner = Risk_Panel_Corner.Dragged;
            _panel_is_being_dragged = true;
            _panel_drag_start_mouse = mouse_location;
            _panel_drag_start_offset = new Point(PanelOffsetX, PanelOffsetY);
            return true;
        }

        if (!Chart_Region.Contains(mouse_location)) return false;
        var line_to_drag = Find_Line_Under_Mouse(mouse_location.Y);
        if (line_to_drag == Trade_Line.None) return false;

        _line_being_dragged = line_to_drag;
        return true;
    }

    public override bool ProcessMouseMove(RenderControlMouseEventArgs e)
    {
        _last_mouse_location = e.Location;

        if (_panel_is_being_resized)
        {
            // Drag right/down to grow, left/up to shrink. Uses whichever direction moved more.
            var horizontal_change = e.Location.X - _resize_start_mouse.X;
            var vertical_change = e.Location.Y - _resize_start_mouse.Y;
            var size_change = Math.Abs(horizontal_change) >= Math.Abs(vertical_change) ? horizontal_change : vertical_change;
            var new_width = Math.Max(1, _resize_start_width + size_change);
            PanelSizePercent = (int)Math.Round(_resize_start_percent * (double)new_width / _resize_start_width);
            Redraw_Now();
            return true;
        }

        if (_panel_is_being_dragged)
        {
            PanelOffsetX = Math.Max(0, _panel_drag_start_offset.X + e.Location.X - _panel_drag_start_mouse.X);
            PanelOffsetY = Math.Max(0, _panel_drag_start_offset.Y + e.Location.Y - _panel_drag_start_mouse.Y);
            Redraw_Now();
            return true;
        }

        if (_line_being_dragged == Trade_Line.None)
        {
            _line_under_mouse = _panel_area.Contains(e.Location) || !Chart_Region.Contains(e.Location)
                ? Trade_Line.None
                : Find_Line_Under_Mouse(e.Location.Y);
            return false;
        }

        var new_price = Round_To_Tick(Y_To_Price(e.Location.Y));
        if (new_price <= 0m) return true;

        switch (_line_being_dragged)
        {
            case Trade_Line.Entry when EntryDragMovesWholeTrade:
                var price_shift = new_price - SavedEntryPrice;
                SavedEntryPrice = new_price;
                SavedStopPrice += price_shift;
                SavedTargetPrice += price_shift;
                break;
            case Trade_Line.Entry:
                SavedEntryPrice = new_price;
                break;
            case Trade_Line.Stop:
                SavedStopPrice = new_price;
                break;
            case Trade_Line.Target:
                SavedTargetPrice = new_price;
                break;
        }
        Redraw_Now();
        return true;
    }

    // Same pattern as Bias Forecast: ask ATAS to repaint right away so dragging and buttons feel instant.
    private void Redraw_Now()
    {
        try { RedrawChart(); } catch { }
    }

    public override bool ProcessMouseUp(RenderControlMouseEventArgs e)
    {
        if (_panel_is_being_resized)
        {
            _panel_is_being_resized = false;
            Redraw_Now();
            return true;
        }
        if (_panel_is_being_dragged)
        {
            _panel_is_being_dragged = false;
            Redraw_Now();
            return true;
        }
        if (_line_being_dragged == Trade_Line.None) return false;
        _line_being_dragged = Trade_Line.None;
        Redraw_Now();
        return true;
    }

    // Swallow clicks on the panel so they don't also select bars or start a chart drag.
    public override bool ProcessMouseClick(RenderControlMouseEventArgs e) => _panel_area.Contains(e.Location);

    public override bool ProcessMouseDoubleClick(RenderControlMouseEventArgs e) => _panel_area.Contains(e.Location);

    // Wheel over the Risk $ / Contracts box or the TP $ box steps that value. Anywhere else: normal chart zoom.
    public override bool ProcessMouseWheel(int delta)
    {
        var step_direction = delta > 0 ? 1 : delta < 0 ? -1 : 0;
        if (step_direction == 0) return false;

        if (_scrollable_field_areas.TryGetValue(Scrollable_Field.Size, out var size_box) && size_box.Contains(_last_mouse_location))
        {
            Step_Size(step_direction);
            Redraw_Now();
            return true;
        }
        if (_scrollable_field_areas.TryGetValue(Scrollable_Field.Take_Profit, out var take_profit_box) && take_profit_box.Contains(_last_mouse_location))
        {
            Step_Take_Profit(step_direction);
            Redraw_Now();
            return true;
        }
        return false;
    }

    public override StdCursor GetCursor(RenderControlMouseEventArgs e)
    {
        if (_line_being_dragged != Trade_Line.None || _panel_is_being_dragged || _panel_is_being_resized) return StdCursor.Hand;
        if (_panel_area.Contains(e.Location)) return StdCursor.Hand;
        if (!Chart_Region.Contains(e.Location)) return StdCursor.NULL;
        return Find_Line_Under_Mouse(e.Location.Y) != Trade_Line.None ? StdCursor.Hand : StdCursor.NULL;
    }

    private void Step_Size(int step_direction)
    {
        if (SizingMode == Position_Sizing_Mode.RiskDollars)
            RiskDollarsGoal = Math.Max(_risk_dollars_step, _risk_dollars_goal + step_direction * _risk_dollars_step);
        else
            Contracts = Math.Max(1, Math.Min(Math.Min(_contracts, _max_contracts) + step_direction, _max_contracts));
    }

    private void Step_Take_Profit(int step_direction)
    {
        // Stepping down from the first step turns TP $ Off.
        TakeProfitDollars = Math.Max(0m, _take_profit_dollars + step_direction * _take_profit_step);
    }

    // Returns true when the click landed on a button (and was handled), false for the panel background.
    private bool Handle_Panel_Click(Point mouse_location)
    {
        foreach (var (which_button, button_area) in _panel_button_areas)
        {
            if (!button_area.Contains(mouse_location)) continue;

            switch (which_button)
            {
                case Panel_Button.Risk_Dollars_Mode:
                    SizingMode = Position_Sizing_Mode.RiskDollars;
                    break;
                case Panel_Button.Quantity_Mode:
                    SizingMode = Position_Sizing_Mode.Quantity;
                    break;
                case Panel_Button.Minus_Size:
                    Step_Size(-1);
                    break;
                case Panel_Button.Plus_Size:
                    Step_Size(+1);
                    break;
                case Panel_Button.Minus_Take_Profit:
                    Step_Take_Profit(-1);
                    break;
                case Panel_Button.Plus_Take_Profit:
                    Step_Take_Profit(+1);
                    break;
                case Panel_Button.Flip_Direction:
                    if (!Is_Following_Live_Position) Flip_Trade_Direction();
                    break;
                case Panel_Button.Reset_Lines:
                    if (Is_Following_Live_Position)
                    {
                        // Keep the fill, just put stop and target back at the default distances.
                        var tick_size = Tick_Size;
                        var direction_sign = Is_Long_Trade ? 1m : -1m;
                        SavedStopPrice = SavedEntryPrice - direction_sign * _default_stop_ticks * tick_size;
                        SavedTargetPrice = SavedEntryPrice + direction_sign * _default_target_ticks * tick_size;
                    }
                    else
                    {
                        Reset_Lines_Around_Last_Price(make_it_long: Is_Long_Trade);
                    }
                    break;
            }
            Redraw_Now();
            return true;
        }
        return false;
    }
}
