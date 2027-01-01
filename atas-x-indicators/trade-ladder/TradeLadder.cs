// Trade Ladder (v2, size only) - ATAS X indicator. Display only: places, moves and cancels NO orders.
//
// Tells you the most contracts you can take for where your stop is, without going over your max risk:
//     contracts = floor( max risk / (stop distance in points x $ per point) ), capped at max contracts
//
// How to use it:
//   - Hover:        move the mouse to where your stop would go. The size updates live.
//   - Click:        a clean click (no drag) locks the stop there. Chart panning still works.
//   - Drag:         grab the locked stop line to move it.
//   - Double-click: on the locked line to unlock it (back to hover mode).
//   - In a trade:   size uses your real average fill; the lock clears when you go flat.
//
// Performance: nothing per bar, no history loops, no timers/LINQ/disk/network.
// The label text is rebuilt only when the stop price, the price tick, the position or a setting changes.

using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Drawing;
using System.Globalization;
using ATAS.DataFeedsCore;
using ATAS.Indicators;
using OFT.Rendering;
using OFT.Rendering.Context;
using OFT.Rendering.Control;
using OFT.Rendering.Tools;

namespace CustomIndicators;

public enum Trade_Ladder_Panel_Corner { TopLeft, TopRight, BottomLeft, BottomRight, [Display(Name = "Where I dragged it")] Dragged }

[DisplayName("Trade Ladder")]
[Category("Custom")]
public class TradeLadder : Indicator
{
    public const string Build_Version = "v2.3";

    // ---- Colors / pens (created once) ----
    private static readonly Color long_color = Color.FromArgb(255, 70, 200, 120);
    private static readonly Color short_color = Color.FromArgb(255, 230, 85, 85);
    private static readonly Color stop_color = Color.FromArgb(255, 255, 140, 40);
    private static readonly Color hover_stop_color = Color.FromArgb(255, 170, 110, 60);
    private static readonly Color amber_color = Color.FromArgb(255, 240, 180, 60);
    private static readonly Color red_color = Color.FromArgb(255, 235, 70, 70);
    private static readonly Color text_color = Color.FromArgb(255, 235, 235, 240);
    private static readonly Color muted_text_color = Color.FromArgb(255, 150, 150, 160);
    private static readonly Color panel_background_color = Color.FromArgb(230, 16, 17, 22);
    private static readonly Color panel_border_color = Color.FromArgb(255, 70, 70, 85);

    private static readonly RenderPen locked_stop_pen = new(stop_color, 2);
    private static readonly RenderPen locked_stop_active_pen = new(stop_color, 4);
    private static readonly RenderPen hover_stop_pen = new(hover_stop_color, 1);
    private static readonly RenderPen panel_border_pen = new(panel_border_color, 1);

    private RenderFont big_font = new("Arial", 22);
    private RenderFont small_font = new("Arial", 11);
    private RenderFont label_font = new("Arial", 10);
    private int _fonts_built_for_size = 22;

    private const int line_grab_distance_in_pixels = 6;

    private static readonly (string symbol_root, decimal dollars_per_point)[] known_dollars_per_point =
    {
        ("MNQ", 2m), ("MES", 5m), ("MYM", 0.5m), ("M2K", 5m), ("MGC", 10m), ("MCL", 100m),
        ("NQ", 20m), ("ES", 50m), ("YM", 5m), ("RTY", 50m), ("GC", 100m), ("CL", 1000m),
    };

    // =====================================================================================
    // Settings
    // =====================================================================================
    private decimal _max_risk_per_trade = 250m;
    [Display(Name = "Max risk per trade ($)", GroupName = "1. Sizing", Order = 10)]
    public decimal MaxRiskPerTrade { get => _max_risk_per_trade; set { _max_risk_per_trade = Math.Max(1m, value); Mark_Dirty(); } }

    private int _max_contracts = 10;
    [Display(Name = "Max contracts", GroupName = "1. Sizing", Order = 20)]
    [Range(1, 1000)]
    public int MaxContracts { get => _max_contracts; set { _max_contracts = Math.Max(1, value); Mark_Dirty(); } }

    private decimal _point_value_override;
    [Display(Name = "Point value $ per point (0 = auto)", GroupName = "1. Sizing", Order = 30,
        Description = "0 reads it from the chart's symbol: MNQ 2, NQ 20, MES 5, ES 50, MGC 10, GC 100.")]
    public decimal PointValueOverride { get => _point_value_override; set { _point_value_override = Math.Max(0m, value); Mark_Dirty(); } }

    private decimal _commission_per_contract;
    [Display(Name = "Commission per contract, round trip ($)", GroupName = "1. Sizing", Order = 40,
        Description = "0 = off. Above 0 it counts toward the risk, so the size can drop by one near the edges.")]
    public decimal CommissionPerContract { get => _commission_per_contract; set { _commission_per_contract = Math.Max(0m, value); Mark_Dirty(); } }

    private Trade_Ladder_Panel_Corner _panel_corner = Trade_Ladder_Panel_Corner.TopRight;
    [Display(Name = "Panel corner", GroupName = "2. Display", Order = 10,
        Description = "Pick a corner, or drag the panel anywhere (switches to 'Where I dragged it'). Pick a corner to snap it back.")]
    public Trade_Ladder_Panel_Corner PanelCorner { get => _panel_corner; set { _panel_corner = value; Mark_Dirty(); } }

    private int _size_font = 22;
    [Display(Name = "Size number font size", GroupName = "2. Display", Order = 20)]
    [Range(12, 48)]
    public int SizeFontSize { get => _size_font; set { _size_font = Math.Clamp(value, 12, 48); Mark_Dirty(); } }

    // =====================================================================================
    // State
    // =====================================================================================
    private decimal _locked_stop_price;          // 0 = not locked (hover mode)
    private decimal _hover_stop_price;           // 0 = mouse not over the chart
    private bool _dragging_locked_stop;
    private bool _mouse_over_locked_stop;

    private decimal _position_signed_volume;
    private decimal _position_average_price;
    private decimal _reference_price_used;       // price the cached text was built from
    private volatile bool _cache_is_dirty = true;

    // Cached text (rebuilt only in Rebuild_Cache)
    private string _cached_big_text = string.Empty;
    private Color _cached_big_color = text_color;
    private string _cached_detail_text = string.Empty;
    private string _cached_hint_text = string.Empty;
    private string _cached_line_label = string.Empty;
    private decimal _cached_stop_price;
    private bool _cached_stop_is_locked;

    private Rectangle _panel_area = Rectangle.Empty;

    // Dragged panel position, measured from the chart's top-left. Saved with the chart template.
    [Browsable(false)] public int PanelOffsetX { get; set; } = 10;
    [Browsable(false)] public int PanelOffsetY { get; set; } = 10;
    private bool _dragging_panel;

    // Line on/off button. Off = no stop line, no hover, no click-to-lock. A locked stop is kept and comes back when turned on.
    [Browsable(false)] public bool LineEnabled { get; set; } = true;
    private Rectangle _line_button_area = Rectangle.Empty;
    private static readonly Color button_color = Color.FromArgb(255, 45, 45, 58);
    private static readonly Color button_on_color = Color.FromArgb(255, 50, 120, 80);
    private Point _panel_drag_start_mouse = Point.Empty;
    private Point _panel_drag_start_offset = Point.Empty;

    public TradeLadder() : base(true)
    {
        DenyToChangePanel = true;
        EnableCustomDrawing = true;
        DataSeries[0].IsHidden = true;
        SubscribeToDrawingEvents(DrawingLayouts.Final);
    }

    private void Mark_Dirty() => _cache_is_dirty = true;

    // Per-bar: returns at once. On the live bar only, one compare so the size follows price
    // at most once per full tick (the stop distance changes as price moves while you're flat).
    protected override void OnCalculate(int bar, decimal value)
    {
        if (bar != CurrentBar - 1 || _position_signed_volume != 0m) return;
        if (!LineEnabled || (_locked_stop_price <= 0m && _hover_stop_price <= 0m)) return;
        var rounded_price = Round_To_Tick(GetCandle(bar).Close);
        if (rounded_price == _reference_price_used) return;
        _cache_is_dirty = true;
        Redraw_Now();
    }

    protected override void OnPositionChanged(Position position) { _cache_is_dirty = true; Redraw_Now(); }

    protected override void OnNewMyTrade(MyTrade my_trade) { _cache_is_dirty = true; Redraw_Now(); }

    // =====================================================================================
    // Instrument helpers
    // =====================================================================================
    private decimal Tick_Size => InstrumentInfo?.TickSize ?? 0m;

    private string Symbol_Name => (InstrumentInfo?.Instrument ?? string.Empty).Trim().ToUpperInvariant();

    private string Symbol_Root
    {
        get
        {
            foreach (var (symbol_root, _) in known_dollars_per_point)
                if (Symbol_Name.StartsWith(symbol_root, StringComparison.Ordinal)) return symbol_root;
            return Symbol_Name.Length > 6 ? Symbol_Name.Substring(0, 6) : Symbol_Name;
        }
    }

    private decimal Point_Value
    {
        get
        {
            if (_point_value_override > 0m) return _point_value_override;
            foreach (var (symbol_root, dollars_per_point) in known_dollars_per_point)
                if (Symbol_Name.StartsWith(symbol_root, StringComparison.Ordinal)) return dollars_per_point;
            return 0m;
        }
    }

    private decimal Last_Price => CurrentBar > 0 ? GetCandle(CurrentBar - 1).Close : 0m;

    private decimal Round_To_Tick(decimal price)
    {
        var tick_size = Tick_Size;
        return tick_size <= 0m ? price : Math.Round(price / tick_size, MidpointRounding.AwayFromZero) * tick_size;
    }

    // =====================================================================================
    // Position (read on render; only marks dirty when something changed)
    // =====================================================================================
    private void Read_Live_Position()
    {
        var position = TradingManager?.Position;
        var signed_volume = position?.Volume ?? 0m;
        var average_price = position?.AveragePrice ?? 0m;
        if (signed_volume == _position_signed_volume && average_price == _position_average_price) return;

        var went_flat = _position_signed_volume != 0m && signed_volume == 0m;
        if (went_flat) _locked_stop_price = 0m;          // next trade starts clean

        _position_signed_volume = signed_volume;
        _position_average_price = average_price;
        _cache_is_dirty = true;
    }

    // =====================================================================================
    // The only place strings are built
    // =====================================================================================
    private void Rebuild_Cache()
    {
        _cache_is_dirty = false;

        if (_size_font != _fonts_built_for_size)
        {
            big_font = new RenderFont("Arial", _size_font);
            small_font = new RenderFont("Arial", Math.Max(9, (int)Math.Round(_size_font * 0.5)));
            label_font = new RenderFont("Arial", Math.Max(8, (int)Math.Round(_size_font * 0.45)));
            _fonts_built_for_size = _size_font;
        }

        var point_value = Point_Value;
        var in_trade = _position_signed_volume != 0m && _position_average_price > 0m;
        var stop_is_locked = _locked_stop_price > 0m;
        var stop_price = stop_is_locked ? _locked_stop_price : _hover_stop_price;
        var reference_price = in_trade ? _position_average_price : Round_To_Tick(Last_Price);
        _reference_price_used = reference_price;
        _cached_stop_price = stop_price;
        _cached_stop_is_locked = stop_is_locked;
        _cached_line_label = string.Empty;

        if (!LineEnabled)
        {
            _cached_stop_price = 0m;
            _cached_hint_text = "Line off";
            Set_Big("— " + Symbol_Root, muted_text_color, "Turn the line on to size a stop");
            return;
        }

        _cached_hint_text = stop_is_locked
            ? "Locked · drag line to move · double-click it to unlock"
            : "Hover your stop · click to lock";

        if (point_value <= 0m)
        {
            Set_Big("Set point value", amber_color, "Unknown symbol: set it in settings");
            return;
        }
        if (stop_price <= 0m || reference_price <= 0m)
        {
            Set_Big("— " + Symbol_Root, muted_text_color,
                $"Max risk {Format_Dollars(_max_risk_per_trade)} · cap {_max_contracts}");
            return;
        }

        var is_long = in_trade ? _position_signed_volume > 0m : stop_price < reference_price;
        var signed_stop_points = (reference_price - stop_price) * (is_long ? 1m : -1m);   // positive = stop below a long
        var stop_points = Round_To_Tick(Math.Abs(reference_price - stop_price));
        var side_text = is_long ? "LONG" : "SHORT";

        if (in_trade)
        {
            var contracts_in = (int)Math.Abs(_position_signed_volume);
            var max_size = Max_Contracts_For(stop_points, out _, out _);
            if (signed_stop_points <= 0m)
            {
                var locked_dollars = -signed_stop_points * point_value * contracts_in - _commission_per_contract * contracts_in;
                Set_Big($"In {contracts_in} · +{Format_Dollars(Math.Max(0m, locked_dollars))} locked", long_color,
                    $"{side_text} @ {Format_Price(reference_price)} · stop {Format_Price(stop_price)}");
            }
            else
            {
                var loss_dollars = stop_points * point_value * contracts_in + _commission_per_contract * contracts_in;
                var over = loss_dollars > _max_risk_per_trade;
                var detail = $"{side_text} @ {Format_Price(reference_price)} · stop {Format_Points(stop_points)} pts · −{Format_Dollars(loss_dollars)}";
                if (contracts_in != max_size) detail += $" · max for this stop: {max_size}";
                Set_Big($"In {contracts_in} {Symbol_Root}", over ? red_color : text_color, detail);
            }
            _cached_line_label = $"STOP {Format_Price(stop_price)} · {Format_Points(stop_points)} pts";
            return;
        }

        if (stop_points <= Tick_Size)
        {
            Set_Big("Move stop", amber_color, "Stop is on top of price");
            return;
        }

        var contracts = Max_Contracts_For(stop_points, out var capped, out var max_loss);
        var side_color = is_long ? long_color : short_color;
        if (contracts <= 0)
        {
            Set_Big("0 · too wide", red_color,
                $"{side_text} · stop {Format_Points(stop_points)} pts · over {Format_Dollars(_max_risk_per_trade)} even at 1");
        }
        else
        {
            Set_Big(capped ? $"{contracts} {Symbol_Root} (capped)" : $"{contracts} {Symbol_Root}", side_color,
                $"{side_text} · stop {Format_Points(stop_points)} pts · max loss −{Format_Dollars(max_loss)}");
        }
        _cached_line_label = contracts > 0
            ? $"STOP {Format_Price(stop_price)} · {contracts} {Symbol_Root} · {Format_Points(stop_points)} pts · −{Format_Dollars(max_loss)}"
            : $"STOP {Format_Price(stop_price)} · too wide · {Format_Points(stop_points)} pts";
    }

    private void Set_Big(string big_text, Color big_color, string detail_text)
    {
        _cached_big_text = big_text;
        _cached_big_color = big_color;
        _cached_detail_text = detail_text;
    }

    // contracts = floor(max risk / (stop pts x $/pt + commission)), capped.
    private int Max_Contracts_For(decimal stop_points, out bool capped, out decimal max_loss)
    {
        capped = false;
        max_loss = 0m;
        var risk_per_contract = stop_points * Point_Value + _commission_per_contract;
        if (risk_per_contract <= 0m) return 0;
        var contracts_raw = (int)Math.Floor(_max_risk_per_trade / risk_per_contract);
        capped = contracts_raw > _max_contracts;
        var contracts = Math.Max(0, Math.Min(contracts_raw, _max_contracts));
        max_loss = contracts * risk_per_contract;
        return contracts;
    }

    // =====================================================================================
    // Drawing
    // =====================================================================================
    private Rectangle Chart_Region => Container.Region;

    private int Price_To_Y(decimal price) => ChartInfo.PriceChartContainer.GetYByPrice(price, false);

    private decimal Y_To_Price(int y)
    {
        var tick_size = Tick_Size;
        var reference_price = Last_Price;
        var reference_y = Price_To_Y(reference_price);
        var pixels_for_one_hundred_ticks = reference_y - Price_To_Y(reference_price + 100m * tick_size);
        if (pixels_for_one_hundred_ticks == 0) return reference_price;
        return reference_price + (reference_y - y) * (100m * tick_size / pixels_for_one_hundred_ticks);
    }

    protected override void OnRender(RenderContext context, DrawingLayouts layout)
    {
        if (ChartInfo == null || CurrentBar <= 1 || Tick_Size <= 0m) return;

        Read_Live_Position();
        if (_cache_is_dirty) Rebuild_Cache();

        var region = Chart_Region;

        // Stop line (locked = solid orange, hover = thin) with its label at the right edge
        if (_cached_stop_price > 0m)
        {
            var y = Price_To_Y(_cached_stop_price);
            if (y >= region.Top && y <= region.Bottom)
            {
                var pen = _cached_stop_is_locked
                    ? (_dragging_locked_stop || _mouse_over_locked_stop ? locked_stop_active_pen : locked_stop_pen)
                    : hover_stop_pen;
                context.DrawLine(pen, region.Left, y, region.Right, y);
                if (_cached_line_label.Length > 0)
                {
                    var size = context.MeasureString(_cached_line_label, label_font);
                    var box = new Rectangle(region.Right - size.Width - 70, y - size.Height - 3, size.Width + 8, size.Height + 2);
                    context.FillRectangle(panel_background_color, box);
                    context.DrawString(_cached_line_label, label_font, _cached_stop_is_locked ? stop_color : hover_stop_color, box.X + 4, box.Y + 1);
                }
            }
        }

        // Panel: big size number + one detail line + one hint line
        const int padding = 8, gap = 2;
        var big_size = context.MeasureString(_cached_big_text, big_font);
        var detail_size = context.MeasureString(_cached_detail_text, small_font);
        var hint_size = context.MeasureString(_cached_hint_text, label_font);
        var button_text = LineEnabled ? "Line ON" : "Line OFF";
        var button_size = context.MeasureString(button_text, label_font);
        var hint_row_width = hint_size.Width + 10 + button_size.Width + 12;
        var width = Math.Max(big_size.Width, Math.Max(detail_size.Width, hint_row_width)) + padding * 2;
        var height = big_size.Height + detail_size.Height + hint_size.Height + gap * 2 + padding * 2;

        int x, top;
        if (_panel_corner == Trade_Ladder_Panel_Corner.Dragged)
        {
            x = region.Left + PanelOffsetX;
            top = region.Top + PanelOffsetY;
        }
        else
        {
            var is_left = _panel_corner is Trade_Ladder_Panel_Corner.TopLeft or Trade_Ladder_Panel_Corner.BottomLeft;
            var is_top = _panel_corner is Trade_Ladder_Panel_Corner.TopLeft or Trade_Ladder_Panel_Corner.TopRight;
            x = is_left ? region.Left + 10 : region.Right - width - 80;
            top = is_top ? region.Top + 10 : region.Bottom - height - 10;
        }
        // Never let it leave the visible chart (resized window, old saved position).
        x = Math.Max(region.Left, Math.Min(x, region.Right - width));
        top = Math.Max(region.Top, Math.Min(top, region.Bottom - height));
        _panel_area = new Rectangle(x, top, width, height);

        context.FillRectangle(panel_background_color, _panel_area);
        context.DrawRectangle(panel_border_pen, _panel_area);
        var text_y = _panel_area.Y + padding;
        context.DrawString(_cached_big_text, big_font, _cached_big_color, _panel_area.X + padding, text_y);
        text_y += big_size.Height + gap;
        context.DrawString(_cached_detail_text, small_font, text_color, _panel_area.X + padding, text_y);
        text_y += detail_size.Height + gap;
        context.DrawString(_cached_hint_text, label_font, muted_text_color, _panel_area.X + padding, text_y);
        _line_button_area = new Rectangle(_panel_area.Right - padding - button_size.Width - 12, text_y - 2, button_size.Width + 12, button_size.Height + 3);
        context.FillRectangle(LineEnabled ? button_on_color : button_color, _line_button_area);
        context.DrawRectangle(panel_border_pen, _line_button_area);
        context.DrawString(button_text, label_font, text_color, _line_button_area.X + 6, _line_button_area.Y + 1);
    }

    // =====================================================================================
    // Mouse: hover previews, clean click locks, drag moves the lock, double-click unlocks
    // =====================================================================================
    private bool Mouse_Is_On_Locked_Stop(int mouse_y) =>
        _locked_stop_price > 0m && Math.Abs(Price_To_Y(_locked_stop_price) - mouse_y) <= line_grab_distance_in_pixels;

    public override bool ProcessMouseDown(RenderControlMouseEventArgs e)
    {
        if (e.Button != RenderControlMouseButtons.Left || ChartInfo == null) return false;
        if (_line_button_area.Contains(e.Location))
        {
            LineEnabled = !LineEnabled;
            _hover_stop_price = 0m;
            _dragging_locked_stop = false;
            _cache_is_dirty = true;
            Redraw_Now();
            return true;
        }
        if (_panel_area.Contains(e.Location))
        {
            // Start moving the panel from wherever it is now.
            var region = Chart_Region;
            PanelOffsetX = _panel_area.X - region.Left;
            PanelOffsetY = _panel_area.Y - region.Top;
            _panel_corner = Trade_Ladder_Panel_Corner.Dragged;
            _dragging_panel = true;
            _panel_drag_start_mouse = e.Location;
            _panel_drag_start_offset = new Point(PanelOffsetX, PanelOffsetY);
            return true;
        }
        if (!Chart_Region.Contains(e.Location) || !LineEnabled) return false;
        if (!Mouse_Is_On_Locked_Stop(e.Location.Y)) return false;   // let ATAS pan/select as normal
        _dragging_locked_stop = true;
        return true;
    }

    public override bool ProcessMouseMove(RenderControlMouseEventArgs e)
    {
        if (ChartInfo == null) return false;

        if (_dragging_panel)
        {
            PanelOffsetX = Math.Max(0, _panel_drag_start_offset.X + e.Location.X - _panel_drag_start_mouse.X);
            PanelOffsetY = Math.Max(0, _panel_drag_start_offset.Y + e.Location.Y - _panel_drag_start_mouse.Y);
            Redraw_Now();
            return true;
        }

        if (!LineEnabled) return false;
        var inside_chart = Chart_Region.Contains(e.Location) && !_panel_area.Contains(e.Location);

        if (_dragging_locked_stop)
        {
            var dragged_price = Round_To_Tick(Y_To_Price(e.Location.Y));
            if (dragged_price > 0m && dragged_price != _locked_stop_price)
            {
                _locked_stop_price = dragged_price;
                _cache_is_dirty = true;
                Redraw_Now();
            }
            return true;
        }

        var over_line = inside_chart && Mouse_Is_On_Locked_Stop(e.Location.Y);
        if (over_line != _mouse_over_locked_stop) { _mouse_over_locked_stop = over_line; Redraw_Now(); }

        // Hover preview only matters while nothing is locked. Redraw only when the hovered tick changes.
        if (_locked_stop_price > 0m) return false;
        var hover_price = inside_chart ? Round_To_Tick(Y_To_Price(e.Location.Y)) : 0m;
        if (hover_price != _hover_stop_price)
        {
            _hover_stop_price = hover_price;
            _cache_is_dirty = true;
            Redraw_Now();
        }
        return false;
    }

    public override bool ProcessMouseUp(RenderControlMouseEventArgs e)
    {
        if (_dragging_panel)
        {
            _dragging_panel = false;
            Redraw_Now();
            return true;
        }
        if (!_dragging_locked_stop) return false;
        _dragging_locked_stop = false;
        Redraw_Now();
        return true;
    }

    // A clean click (no drag) on the chart locks the hovered stop. Ignored while a stop is already locked.
    public override bool ProcessMouseClick(RenderControlMouseEventArgs e)
    {
        if (ChartInfo == null || e.Button != RenderControlMouseButtons.Left) return false;
        if (_panel_area.Contains(e.Location)) return true;
        if (!LineEnabled || !Chart_Region.Contains(e.Location) || _locked_stop_price > 0m) return false;

        var click_price = Round_To_Tick(Y_To_Price(e.Location.Y));
        if (click_price <= 0m) return false;
        _locked_stop_price = click_price;
        _hover_stop_price = 0m;
        _cache_is_dirty = true;
        Redraw_Now();
        return false;   // don't swallow the click from ATAS
    }

    public override bool ProcessMouseDoubleClick(RenderControlMouseEventArgs e)
    {
        if (ChartInfo == null || _panel_area.Contains(e.Location)) return _panel_area.Contains(e.Location);
        if (!LineEnabled || !Mouse_Is_On_Locked_Stop(e.Location.Y)) return false;
        _locked_stop_price = 0m;
        _hover_stop_price = Round_To_Tick(Y_To_Price(e.Location.Y));
        _cache_is_dirty = true;
        Redraw_Now();
        return true;
    }

    public override StdCursor GetCursor(RenderControlMouseEventArgs e)
    {
        if (_dragging_locked_stop || _dragging_panel || _panel_area.Contains(e.Location)) return StdCursor.Hand;
        if (ChartInfo != null && LineEnabled && Chart_Region.Contains(e.Location) && Mouse_Is_On_Locked_Stop(e.Location.Y)) return StdCursor.Hand;
        return StdCursor.NULL;
    }

    private void Redraw_Now()
    {
        try { RedrawChart(); } catch { }
    }

    // =====================================================================================
    // Formatting (only called from Rebuild_Cache)
    // =====================================================================================
    private string Format_Price(decimal price)
    {
        var tick_text = Tick_Size.ToString(CultureInfo.InvariantCulture);
        var decimal_point_index = tick_text.IndexOf('.');
        var decimals_in_tick = decimal_point_index < 0 ? 0 : tick_text.TrimEnd('0').Length - decimal_point_index - 1;
        return price.ToString("N" + Math.Max(0, decimals_in_tick), CultureInfo.InvariantCulture);
    }

    private static string Format_Points(decimal points) => points.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Format_Dollars(decimal dollars) =>
        "$" + (dollars == Math.Round(dollars) ? dollars.ToString("N0", CultureInfo.InvariantCulture) : dollars.ToString("N2", CultureInfo.InvariantCulture));
}
