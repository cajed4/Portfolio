// Market Read — piece 2: high and low volume nodes. Reference zones only (not supply and demand).
// An HVN is where the auction spent time and agreed on price; an LVN is thin volume price moved through quickly.

using System;
using System.Collections.Generic;
using System.Linq;

namespace MarketRead.Core
{
    public enum Node_Kind { Hvn, Lvn }

    public class Volume_Node
    {
        public Node_Kind Kind;
        public Profile_Kind Profile;
        public decimal Low, High;
        public decimal Peak_Price;            // highest-volume row of an HVN, thinnest row of an LVN
        public decimal Strength;              // smoothed volume at the peak ÷ average row volume
        public decimal Middle => (Low + High) / 2m;
        public bool Contains(decimal price) => price >= Low && price <= High;

        public string Profile_Label =>
            Profile == Profile_Kind.Weekly ? "Weekly" : Profile == Profile_Kind.Prior_Week ? "Prior week" : Profile == Profile_Kind.Prior_Day ? "PD" : Profile == Profile_Kind.Session ? "Session" : Profile.ToString();
        public string Label => $"{(Kind == Node_Kind.Hvn ? "HVN" : "LVN")} {Profile_Label}";
    }

    public static class Value_Nodes
    {
        /// <summary>Finds HVN and LVN zones in one profile.
        ///  1) lay the volume out on every tick from low to high (zeros where nothing traded)
        ///  2) smooth it over ± N ticks so single-tick noise doesn't make fake nodes
        ///  3) HVN = a peak ≥ 1.5× the average, separated from its neighbour by a clear dip, spanning the rows near its peak
        ///  4) LVN = the valley between two HVNs where volume is under 0.5× the average, or under half the HVNs around it</summary>
        public static List<Volume_Node> Find_Nodes(Volume_Profile profile, Market_Read_Settings settings)
        {
            var nodes = new List<Volume_Node>();
            if (profile == null || !profile.Has_Bars || profile.Price_Row_Count < 10) return nodes;
            decimal tick_size = settings.Tick_Size > 0 ? settings.Tick_Size : 0.25m;

            decimal lowest_price = Math.Round(profile.Volume_By_Price.Keys.Min() / tick_size) * tick_size;
            decimal highest_price = Math.Round(profile.Volume_By_Price.Keys.Max() / tick_size) * tick_size;
            int row_count = (int)Math.Round((highest_price - lowest_price) / tick_size) + 1;
            if (row_count < 10 || row_count > 200_000) return nodes;

            var raw_volume = new decimal[row_count];
            foreach (var row in profile.Volume_By_Price)
            {
                int row_index = (int)Math.Round((row.Key - lowest_price) / tick_size);
                if (row_index >= 0 && row_index < row_count) raw_volume[row_index] += row.Value;
            }

            // moving average over ± N ticks (prefix sums keep it fast on big weekly profiles).
            // A wide weekly profile gets a wider window, so it finds the big structure and not every small bump.
            int half_window = Math.Max(Math.Max(0, settings.Node_Smoothing_Ticks), row_count / 100);
            var prefix_sum = new decimal[row_count + 1];
            for (int k = 0; k < row_count; k++) prefix_sum[k + 1] = prefix_sum[k] + raw_volume[k];
            var smoothed_volume = new decimal[row_count];
            for (int k = 0; k < row_count; k++)
            {
                int window_start = Math.Max(0, k - half_window), window_end = Math.Min(row_count - 1, k + half_window);
                smoothed_volume[k] = (prefix_sum[window_end + 1] - prefix_sum[window_start]) / (window_end - window_start + 1);
            }
            decimal average_row_volume = prefix_sum[row_count] / row_count;
            if (average_row_volume <= 0) return nodes;

            decimal Price_At(int row_index) => lowest_price + row_index * tick_size;

            // 1) candidate peaks: local maxima that clear the HVN multiple
            var peak_indexes = new List<int>();
            for (int k = 0; k < row_count; k++)
            {
                bool is_local_max = (k == 0 || smoothed_volume[k] >= smoothed_volume[k - 1]) && (k == row_count - 1 || smoothed_volume[k] > smoothed_volume[k + 1]);
                if (is_local_max && smoothed_volume[k] >= settings.Hvn_Volume_Multiple * average_row_volume) peak_indexes.Add(k);
            }

            // 2) two peaks only count as separate HVNs if volume dips clearly between them (below 70% of the smaller one)
            var separate_peaks = new List<int>();
            foreach (int peak in peak_indexes)
            {
                if (separate_peaks.Count == 0) { separate_peaks.Add(peak); continue; }
                int previous_peak = separate_peaks[separate_peaks.Count - 1];
                decimal valley_volume = decimal.MaxValue;
                for (int k = previous_peak; k <= peak; k++) valley_volume = Math.Min(valley_volume, smoothed_volume[k]);
                decimal smaller_peak_volume = Math.Min(smoothed_volume[previous_peak], smoothed_volume[peak]);
                if (valley_volume <= 0.7m * smaller_peak_volume) separate_peaks.Add(peak);
                else if (smoothed_volume[peak] > smoothed_volume[previous_peak]) separate_peaks[separate_peaks.Count - 1] = peak;
            }

            // 3) each HVN spans the rows around its peak that stay at or above both the average and 75% of the peak (a setting)
            var hvn_spans = new List<(int start, int end, int peak)>();
            foreach (int peak in separate_peaks)
            {
                decimal floor_volume = Math.Max(average_row_volume, settings.Hvn_Span_Floor_Of_Peak * smoothed_volume[peak]);
                int span_start = peak, span_end = peak;
                while (span_start > 0 && smoothed_volume[span_start - 1] >= floor_volume) span_start--;
                while (span_end < row_count - 1 && smoothed_volume[span_end + 1] >= floor_volume) span_end++;
                if (hvn_spans.Count > 0 && span_start <= hvn_spans[hvn_spans.Count - 1].end) span_start = hvn_spans[hvn_spans.Count - 1].end + 1;
                if (span_end - span_start + 1 < settings.Node_Minimum_Ticks) continue;
                hvn_spans.Add((span_start, span_end, peak));
                nodes.Add(new Volume_Node
                {
                    Kind = Node_Kind.Hvn, Profile = profile.Kind,
                    Low = Price_At(span_start), High = Price_At(span_end), Peak_Price = Price_At(peak),
                    Strength = smoothed_volume[peak] / average_row_volume,
                });
            }

            // 4) LVNs: the thin valley between two HVNs
            for (int h = 0; h + 1 < hvn_spans.Count; h++)
            {
                int gap_start = hvn_spans[h].end + 1, gap_end = hvn_spans[h + 1].start - 1;
                if (gap_end < gap_start) continue;
                int valley_index = gap_start;
                for (int k = gap_start; k <= gap_end; k++) if (smoothed_volume[k] < smoothed_volume[valley_index]) valley_index = k;
                decimal smaller_peak_volume = Math.Min(smoothed_volume[hvn_spans[h].peak], smoothed_volume[hvn_spans[h + 1].peak]);
                // thin = under the LVN multiple of the profile's average, or under half of the HVNs on either side
                bool is_thin_valley = smoothed_volume[valley_index] < settings.Lvn_Volume_Multiple * average_row_volume
                                   || smoothed_volume[valley_index] <= 0.5m * smaller_peak_volume;
                if (!is_thin_valley) continue;
                decimal thin_limit = smoothed_volume[valley_index] + 0.25m * (smaller_peak_volume - smoothed_volume[valley_index]);
                int thin_start = valley_index, thin_end = valley_index;
                while (thin_start > gap_start && smoothed_volume[thin_start - 1] < thin_limit) thin_start--;
                while (thin_end < gap_end && smoothed_volume[thin_end + 1] < thin_limit) thin_end++;
                if (thin_end - thin_start + 1 < settings.Node_Minimum_Ticks) continue;
                nodes.Add(new Volume_Node
                {
                    Kind = Node_Kind.Lvn, Profile = profile.Kind,
                    Low = Price_At(thin_start), High = Price_At(thin_end), Peak_Price = Price_At(valley_index),
                    Strength = smoothed_volume[valley_index] / average_row_volume,
                });
            }
            return nodes.OrderBy(node => node.Low).ToList();
        }

        /// <summary>Nodes from several profiles, slowest first. A faster profile's node that mostly sits inside a slower
        /// profile's node of the same kind (half its width or more) is dropped, so the slower profile wins.</summary>
        public static List<Volume_Node> Merge_By_Slowest(params List<Volume_Node>[] nodes_slowest_first)
        {
            var kept_nodes = new List<Volume_Node>();
            foreach (var node_list in nodes_slowest_first)
            {
                if (node_list == null) continue;
                foreach (var node in node_list)
                {
                    decimal node_width = Math.Max(0.0001m, node.High - node.Low);
                    bool overlaps_slower_node = kept_nodes.Any(kept => kept.Kind == node.Kind && kept.Profile != node.Profile
                        && Math.Min(kept.High, node.High) - Math.Max(kept.Low, node.Low) >= 0.5m * node_width);
                    if (!overlaps_slower_node) kept_nodes.Add(node);
                }
            }
            return kept_nodes.OrderBy(node => node.Low).ToList();
        }
    }
}
