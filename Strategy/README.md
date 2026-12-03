# Strategy — NinjaTrader 8

Copy both `.cs` files into:

`Documents\NinjaTrader 8\bin\Custom\Strategies\`

Compile with **NinjaScript Editor → F5** after installing the AddOn.

- **MNQFourModelPortfolio.cs** — unchanged original strategy.
  Places its **own** orders on the chart's selected account; it is
  **NOT routed or protected** by Futures Prop Manager.
- **MNQFourModelSignalOnly.cs** — four-model signal publisher for the
  new **LOCAL SIM account-rotation test**. Publishes signals but
  **never places orders itself**. The AddOn decides which approved
  SIM account receives the trade and manages its simulated bracket.

For rotation testing, enable only the **signal-only** strategy on
an MNQ 1-minute ETH chart, in **Eastern** time. Do not simultaneously
enable the original trading strategy on these SIM accounts.

The SIM execution adapter still needs a compile and fill test in your
actual NinjaTrader installation; it is not approved for prop accounts.
