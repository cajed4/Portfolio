// Market Read — piece 1: footprint reads that don't depend on any level (stacked imbalances).

using System;
using System.Collections.Generic;
using System.Linq;

namespace MarketRead.Core
{
    public static class Footprint_Tools
    {
        /// <summary>Diagonal imbalances, the standard footprint way:
        ///   buying imbalance at a price  = ask volume there  ≥ ratio × bid volume one tick below
        ///   selling imbalance at a price = bid volume there  ≥ ratio × ask volume one tick above
        /// A stack is that many (or more) imbalances on the same side at consecutive ticks.</summary>
        public static List<Stacked_Imbalance> Find_Stacked_Imbalances(IEnumerable<Price_Level_Volume> price_levels, decimal tick_size,
                                                                      decimal imbalance_ratio, decimal minimum_volume, int rows_needed, DateTime bar_time_utc)
        {
            var stacks = new List<Stacked_Imbalance>();
            if (price_levels == null || tick_size <= 0) return stacks;
            var level_by_price = new Dictionary<decimal, Price_Level_Volume>();
            foreach (var level in price_levels) level_by_price[level.Price] = level;
            if (level_by_price.Count < rows_needed) return stacks;
            var prices = level_by_price.Keys.OrderBy(p => p).ToList();

            bool Is_Buying_Imbalance(decimal price)
            {
                var here = level_by_price[price];
                level_by_price.TryGetValue(price - tick_size, out var one_tick_below);
                decimal bid_below = one_tick_below?.Bid ?? 0;
                return here.Ask >= minimum_volume && here.Ask >= imbalance_ratio * bid_below;
            }
            bool Is_Selling_Imbalance(decimal price)
            {
                var here = level_by_price[price];
                level_by_price.TryGetValue(price + tick_size, out var one_tick_above);
                decimal ask_above = one_tick_above?.Ask ?? 0;
                return here.Bid >= minimum_volume && here.Bid >= imbalance_ratio * ask_above;
            }

            void Collect(Func<decimal, bool> is_imbalance, int direction)
            {
                int run_length = 0;
                decimal run_start_price = 0, previous_price = 0;
                void Close_Run()
                {
                    if (run_length >= rows_needed)
                        stacks.Add(new Stacked_Imbalance { Direction = direction, Low_Price = run_start_price, High_Price = previous_price, Rows = run_length, Time_Utc = bar_time_utc });
                    run_length = 0;
                }
                foreach (var price in prices)
                {
                    bool continues_run = run_length > 0 && price - previous_price == tick_size;
                    if (is_imbalance(price))
                    {
                        if (!continues_run) { Close_Run(); run_start_price = price; }
                        run_length++;
                    }
                    else Close_Run();
                    previous_price = price;
                }
                Close_Run();
            }

            Collect(Is_Buying_Imbalance, 1);
            Collect(Is_Selling_Imbalance, -1);
            return stacks;
        }
    }
}
