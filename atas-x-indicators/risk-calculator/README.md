# Risk Calculator

An ATAS X indicator for sizing a futures trade on the chart, with draggable entry, stop, and target lines and a small control panel.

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

## Build

Needs ATAS X on Windows and the .NET 10 SDK.

```bash
dotnet build -c Release -p:ATAS_BASE="C:\Program Files\ATAS X"
```

Copy the built DLL into `%APPDATA%\ATAS X\Indicators`, restart ATAS X, and add the indicator to a chart. Keep it visible and unlocked, because ATAS doesn't send mouse input to hidden or locked indicators.

## Tech

C#, .NET 10, ATAS X indicator and rendering API
