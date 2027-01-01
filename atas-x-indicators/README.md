# ATAS X Indicators

Custom C# indicators for the ATAS X trading platform, built for Nasdaq-100 futures (NQ/MNQ). They read order flow (the buying and selling volume at each price) and draw directly on the chart. They are display tools: none of them places, changes, or cancels an order.

| Indicator | What it does |
|---|---|
| [Volume Pivot Zones](./volume-pivot-zones) | Draws support and resistance zones from high-volume swing points and alerts on breakouts and retests. Platform-free core with 18 unit tests. |
| [Volume Pivot Zones (Graded)](./volume-pivot-zones-graded) | Grades high-volume support and resistance zones A, B, or C by volume, nearby key levels, stacking, and order flow. Platform-free core with 30 checks. |
| [Volume + Delta Profile](./volume-delta-profile) | Draws total volume and buying-minus-selling back to back at every price, for any session or time block. |
| [Market Read](./market-read) | Reads the market top-down: regime, direction, location against value, and the levels that matter. Platform-free core with 124 checks. |
| [Footprint Tracker](./footprint-tracker) | Marks swing highs and lows where a push was absorbed or ran out, then follows whether the price holds. |
| [Risk Calculator](./risk-calculator) | Sizes a trade from draggable entry, stop, and target lines and a dollar risk. |
| [Trade Ladder](./trade-ladder) | Interactive position sizer: point at a stop price and read the largest size that fits the risk limit. |

Every option in each indicator's settings window can be changed. Risk Calculator can also show or hide the account's P&L.

## Tech

C#, .NET 10, ATAS X indicator API, xUnit

ATAS's own libraries are not included; each project references them from a local ATAS X install.

## Disclaimer

For education and analysis. Nothing here is trading advice.
