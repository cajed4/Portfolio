# Risk Calculator

An ATAS X indicator for sizing a futures trade on the chart, with draggable entry, stop, and target lines and a small control panel.

![A planned long trade with target, entry, and stop lines](./screenshot.png)

![The Risk Calculator panel for the same trade](./screenshot-panel.png)

*A planned trade, not a real one. Risking up to $300 with this stop allows 5 contracts. The account and P&L rows are turned off here.*

## Using it

- **Risk $ mode:** set the dollars to risk, and it works out how many contracts fit at the current stop
- **Quantity mode:** set the contracts, and it shows the dollars at risk
- **Drag the lines:** moving the entry slides the whole trade; the stop and target also move on their own
- **Take-profit goal:** optionally place the target where the trade makes a chosen dollar amount
- **Flip and Reset:** switch between long and short, or bring the lines back to the current price
- **Live position:** once in a trade, it uses the real average fill and size
- **Panel:** shows risk-to-reward, ticks, points, and dollars, with total risk colored by limits you set

The dollar value per point comes from the symbol, and can be set by hand for anything it doesn't know.

Calculator only: it reads the account and position but never places, changes, or cancels orders.

## Settings

Every option in the settings window can be changed, including:

- **Account P&L, shown or hidden:** one switch shows or hides your account name, the day's P&L, and your open position on the panel
- **Sizing:** risk per trade, contracts, the most contracts allowed, and the dollar value per point
- **Risk limits:** the normal and maximum risk that turn the total green, amber, or red
- **Lines and panel:** default stop and target distances, how dragging works, following a live position, and the panel's corner and size

## Build

Needs ATAS X on Windows and the .NET 10 SDK.

```bash
dotnet build -c Release -p:ATAS_BASE="C:\Program Files\ATAS X"
```

Copy the built DLL into `%APPDATA%\ATAS X\Indicators`, restart ATAS X, and add the indicator to a chart. Keep it visible and unlocked, because ATAS doesn't send mouse input to hidden or locked indicators.

## Tech

C#, .NET 10, ATAS X indicator and rendering API
