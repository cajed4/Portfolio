# ATAS X Indicators

Custom C# indicators for the ATAS X trading platform, built for Nasdaq-100 futures (NQ/MNQ). They read order flow (the buying and selling volume at each price) and draw directly on the chart. They are display tools: none of them places, changes, or cancels an order.

| Indicator | What it does |
|---|---|
| [Volume Pivot Zones](./volume-pivot-zones) | Draws support and resistance zones from high-volume swing points and alerts on breakouts and retests. Platform-free core with 18 unit tests. |
| [Market Read](./market-read) | Reads the market top-down: regime, direction, location against value, and the levels that matter. Platform-free core with 124 checks. |
| [Footprint Tracker](./footprint-tracker) | Marks swing highs and lows where a push was absorbed or ran out, then follows whether the price holds. |
| [Absorption Zones](./absorption-zones) | Boxes absorption and exhaustion on the 1-minute footprint and labels the key levels they sit on. |
| [Range Forecast](./range-forecast) | Estimates how far price may travel in the next 60 minutes, without calling a direction. |
| [Risk Calculator](./risk-calculator) | Sizes a trade from draggable entry, stop, and target lines and a dollar risk. |
| [Trade Ladder](./trade-ladder) | Interactive position sizer: point at a stop price and read the largest size that fits the risk limit. |

## Tech

C#, .NET 10, ATAS X indicator API, xUnit

ATAS's own libraries are not included; each project references them from a local ATAS X install.

## Disclaimer

For education and analysis. Nothing here is trading advice.
