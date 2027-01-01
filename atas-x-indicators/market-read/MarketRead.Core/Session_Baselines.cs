// Market Read — piece 1: the adaptive baselines. Every session phase is compared with its own history,
// never with New York, so a thin Asia isn't read as chop just because it trades less.
//   - Same-slot medians: each 5-minute slot's ATR and volume against that slot over the last N Globex days.
//   - Phase percentiles: 60-minute efficiency per phase, for the Chop / Trend cutoffs.
//   - Trade-size histograms: the 99th percentile of trade sizes per phase, for the big-trade size.

using System;
using System.Collections.Generic;
using System.Linq;

namespace MarketRead.Core
{
    public static class Stats
    {
        public static decimal Median(List<decimal> values)
        {
            if (values == null || values.Count == 0) return 0;
            var sorted = values.OrderBy(v => v).ToList();
            int middle = sorted.Count / 2;
            return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2m;
        }

        /// <summary>Linear-interpolated percentile (0..100), same as numpy's default.</summary>
        public static decimal Percentile(List<decimal> values, decimal percentile)
        {
            if (values == null || values.Count == 0) return 0;
            var sorted = values.OrderBy(v => v).ToList();
            if (sorted.Count == 1) return sorted[0];
            decimal position = (sorted.Count - 1) * percentile / 100m;
            int lower_index = (int)Math.Floor(position);
            int upper_index = Math.Min(sorted.Count - 1, lower_index + 1);
            decimal fraction = position - lower_index;
            return sorted[lower_index] + (sorted[upper_index] - sorted[lower_index]) * fraction;
        }
    }

    /// <summary>ATR and volume of every 5-minute slot, per Globex day.</summary>
    public class Same_Slot_Baseline
    {
        private readonly Dictionary<int, SortedDictionary<DateTime, (decimal atr, decimal volume)>> _values_by_slot
            = new Dictionary<int, SortedDictionary<DateTime, (decimal, decimal)>>();
        private readonly int _sessions_to_keep;

        public Same_Slot_Baseline(int sessions_to_keep) { _sessions_to_keep = Math.Max(1, sessions_to_keep); }

        public void Record(int slot_index, DateTime globex_day, decimal atr, decimal volume)
        {
            if (!_values_by_slot.TryGetValue(slot_index, out var by_day))
                _values_by_slot[slot_index] = by_day = new SortedDictionary<DateTime, (decimal, decimal)>();
            by_day[globex_day] = (atr, volume);
            // keep one extra day so "the N days before today" is always available
            while (by_day.Count > _sessions_to_keep + 1) by_day.Remove(by_day.Keys.First());
        }

        /// <summary>Medians of this slot over the last N Globex days strictly before this one.</summary>
        public (decimal median_atr, decimal median_volume, int sessions_used) Medians_Before(int slot_index, DateTime globex_day)
        {
            if (!_values_by_slot.TryGetValue(slot_index, out var by_day)) return (0, 0, 0);
            var earlier_days = by_day.Where(entry => entry.Key < globex_day).Reverse().Take(_sessions_to_keep).ToList();
            if (earlier_days.Count == 0) return (0, 0, 0);
            return (Stats.Median(earlier_days.Select(entry => entry.Value.atr).ToList()),
                    Stats.Median(earlier_days.Select(entry => entry.Value.volume).ToList()),
                    earlier_days.Count);
        }

        public void Clear() => _values_by_slot.Clear();
    }

    /// <summary>Samples of one measure per (Globex day, phase), for "this phase's own Nth percentile".</summary>
    public class Phase_Percentile_Baseline
    {
        private readonly Dictionary<Session_Phase, SortedDictionary<DateTime, List<decimal>>> _samples_by_phase
            = new Dictionary<Session_Phase, SortedDictionary<DateTime, List<decimal>>>();
        private readonly int _sessions_to_keep;

        public Phase_Percentile_Baseline(int sessions_to_keep) { _sessions_to_keep = Math.Max(1, sessions_to_keep); }

        public void Record(Session_Phase phase, DateTime globex_day, decimal value)
        {
            if (!_samples_by_phase.TryGetValue(phase, out var by_day))
                _samples_by_phase[phase] = by_day = new SortedDictionary<DateTime, List<decimal>>();
            if (!by_day.TryGetValue(globex_day, out var samples)) by_day[globex_day] = samples = new List<decimal>();
            samples.Add(value);
            while (by_day.Count > _sessions_to_keep + 1) by_day.Remove(by_day.Keys.First());
        }

        public int Sessions_Before(Session_Phase phase, DateTime globex_day) =>
            _samples_by_phase.TryGetValue(phase, out var by_day) ? Math.Min(_sessions_to_keep, by_day.Keys.Count(day => day < globex_day)) : 0;

        /// <summary>Percentile over the last N completed sessions of this phase; null until N sessions exist.</summary>
        public decimal? Percentile_Before(Session_Phase phase, DateTime globex_day, decimal percentile)
        {
            if (!_samples_by_phase.TryGetValue(phase, out var by_day)) return null;
            var earlier_days = by_day.Where(entry => entry.Key < globex_day).Reverse().Take(_sessions_to_keep).ToList();
            if (earlier_days.Count < _sessions_to_keep) return null;
            return Stats.Percentile(earlier_days.SelectMany(entry => entry.Value).ToList(), percentile);
        }

        public void Clear() => _samples_by_phase.Clear();
    }

    /// <summary>Trade-size counts per (Globex day, phase). Kept as a histogram because a day has hundreds of
    /// thousands of trades. The big-trade size for a day only ever uses earlier days, so it never looks ahead.</summary>
    public class Trade_Size_Baseline
    {
        private readonly object _lock = new object();
        private readonly Dictionary<(DateTime day, Session_Phase phase), Dictionary<int, long>> _size_counts
            = new Dictionary<(DateTime, Session_Phase), Dictionary<int, long>>();
        private readonly Dictionary<(DateTime day, Session_Phase phase), (int size, int sessions_used)> _threshold_cache
            = new Dictionary<(DateTime, Session_Phase), (int, int)>();
        private Market_Read_Settings _settings;

        public Trade_Size_Baseline(Market_Read_Settings settings) { _settings = settings ?? new Market_Read_Settings(); }

        public void Use_Settings(Market_Read_Settings settings)
        {
            lock (_lock) { _settings = settings ?? _settings; _threshold_cache.Clear(); }
        }

        public bool Has_Any_Trades { get { lock (_lock) return _size_counts.Count > 0; } }

        private static int Size_Bucket(decimal trade_size) => Math.Max(1, (int)Math.Round(trade_size));

        public void Add_Trade(DateTime globex_day, Session_Phase phase, decimal trade_size)
        {
            lock (_lock)
            {
                var key = (globex_day, phase);
                if (!_size_counts.TryGetValue(key, out var counts)) _size_counts[key] = counts = new Dictionary<int, long>();
                int bucket = Size_Bucket(trade_size);
                counts.TryGetValue(bucket, out var existing_count);
                counts[bucket] = existing_count + 1;
                Invalidate_Later_Days(globex_day);
            }
        }

        /// <summary>A live trade that kept growing: move it from its old size bucket to the new one.</summary>
        public void Resize_Trade(DateTime globex_day, Session_Phase phase, decimal old_size, decimal new_size)
        {
            lock (_lock)
            {
                if (!_size_counts.TryGetValue((globex_day, phase), out var counts)) { Add_Trade(globex_day, phase, new_size); return; }
                int old_bucket = Size_Bucket(old_size), new_bucket = Size_Bucket(new_size);
                if (old_bucket == new_bucket) return;
                if (counts.TryGetValue(old_bucket, out var old_count) && old_count > 0) counts[old_bucket] = old_count - 1;
                counts.TryGetValue(new_bucket, out var new_count);
                counts[new_bucket] = new_count + 1;
                Invalidate_Later_Days(globex_day);
            }
        }

        private void Invalidate_Later_Days(DateTime globex_day)
        {
            if (_threshold_cache.Count == 0) return;
            foreach (var key in _threshold_cache.Keys.Where(k => k.day > globex_day).ToList()) _threshold_cache.Remove(key);
        }

        public void Clear()
        {
            lock (_lock) { _size_counts.Clear(); _threshold_cache.Clear(); }
        }

        public int Fallback_Size(Session_Phase phase) =>
            phase == Session_Phase.Asia ? _settings.Big_Trade_Fallback_Asia
            : phase == Session_Phase.London ? _settings.Big_Trade_Fallback_London
            : phase == Session_Phase.Premarket ? _settings.Big_Trade_Fallback_Premarket
            : _settings.Big_Trade_Fallback_New_York;

        /// <summary>Big-trade size for this phase on this day: the percentile of the last N earlier sessions of the
        /// same phase, or the fixed fallback until N sessions are loaded. Returns how many sessions were used.</summary>
        public (int size, int sessions_used, bool is_adaptive) Big_Trade_Size_For(DateTime globex_day, Session_Phase phase)
        {
            lock (_lock)
            {
                var key = (globex_day, phase);
                if (!_threshold_cache.TryGetValue(key, out var cached))
                {
                    var earlier_days = _size_counts.Keys.Where(k => k.phase == phase && k.day < globex_day)
                                                        .Select(k => k.day).Distinct().OrderByDescending(day => day)
                                                        .Take(_settings.Baseline_Sessions).ToList();
                    int size = 0;
                    if (earlier_days.Count >= _settings.Baseline_Sessions)
                    {
                        var merged_counts = new SortedDictionary<int, long>();
                        foreach (var day in earlier_days)
                            foreach (var count in _size_counts[(day, phase)])
                            {
                                merged_counts.TryGetValue(count.Key, out var existing_count);
                                merged_counts[count.Key] = existing_count + count.Value;
                            }
                        size = Histogram_Percentile(merged_counts, _settings.Big_Trade_Percentile);
                    }
                    cached = (size, earlier_days.Count);
                    _threshold_cache[key] = cached;
                }
                bool is_adaptive = cached.size > 0;
                int final_size = is_adaptive ? Math.Max(_settings.Big_Trade_Minimum_Size, cached.size) : Fallback_Size(phase);
                return (final_size, cached.sessions_used, is_adaptive);
            }
        }

        /// <summary>Smallest size at or above which the given share of trades fall (nearest-rank percentile).</summary>
        public static int Histogram_Percentile(SortedDictionary<int, long> counts_by_size, decimal percentile)
        {
            long total_trades = counts_by_size.Values.Sum();
            if (total_trades == 0) return 0;
            long rank_needed = Math.Max(1, (long)Math.Ceiling(total_trades * percentile / 100m));
            long running_count = 0;
            foreach (var entry in counts_by_size)
            {
                running_count += entry.Value;
                if (running_count >= rank_needed) return entry.Key;
            }
            return counts_by_size.Keys.Last();
        }
    }
}
