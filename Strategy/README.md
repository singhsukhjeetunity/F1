# Strategy — NinjaTrader 8

**Paste the two `.cs` files** directly into:

`Documents\NinjaTrader 8\bin\Custom\Strategies\`

- **MNQFourModelPortfolio.cs** — original Four-Model strategy; **submits orders** independently of the manager.
- **MNQFourModelSignalOnly.cs** — observes four-model signals; **does not place orders**. Use on a SIM/Playback MNQ M1 chart for signal-audit testing.

Then open **NinjaTrader → New → NinjaScript Editor → F5** to compile.

**Important:** Do not enable the order-submitting portfolio on a prop account assuming the manager controls or protects it. Live rotation and broker execution are not yet connected. The signal-only strategy requires the AddOn files to compile.
