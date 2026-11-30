# F1 — NASDAQ futures systematic research (NinjaTrader 8)

Fresh research repository for independently implemented **NQ/MNQ** automated strategies. The previous MT5/MQL5 research files have been removed from the current `main` tree; historical commits remain in Git history.

## Contents

- `NinjaTrader/Strategies/F1opening_5min_breakout.cs` — **research-only** executable NinjaScript strategy for Strategy Analyzer, using actual managed orders and positions.
- `docs/BACKTEST.md` — installation and baseline test procedure.
- `docs/SPEC.md` — rules, interpretation assumptions and material limitations.

## Fast start

1. Set **Tools → Options → General → Time zone** to **Eastern Time** in NinjaTrader.
2. Copy the strategy to `Documents/NinjaTrader 8/bin/Custom/Strategies/`.
3. In **New → NinjaScript Editor**, press **F5** to compile. Compilation and runtime execution must be verified on your machine.
4. Open **New → Strategy Analyzer** → **Backtest**, select `F1opening_5min_breakout`, choose an **NQ/MNQ 5-minute** series with 09:30 New York data, and run the baseline test.

**Do not enable this research strategy on a funded or evaluation account yet.** Historical order-fills, session VWAP anchoring, real-time handling, broker rejection/reconnect behavior, slippage, risk limits and shutdown compliance require validation.

The video's reported results are unverified and are **not** performance claims for F1.


## Fixed-dollar risk sizing

`F1opening_5min_breakout` calculates quantity from its 5-minute signal
candle's stop distance and the instrument's point value. Default
`FixedRiskDollars = 100`, `MaxContracts = 20`,
`CostReservePerContract = 0`. It rounds down to the nearest whole contract,
skips trades too large for the risk budget, and preserves the original
standalone strategy implementation. Details: `docs/BACKTEST.md`.

**Important:** This caps only *planned* stop risk, not actual market-executed
losses. It has not been compiled or live-tested in NinjaTrader. Do not deploy
to a prop evaluation until execution, daily loss and firm rule compliance
controls are validated.


## Safety-hardening update (2026-11-24)

The extra live-entry toggle, account-equity floor, and strategy-session
loss-limit guard have all been removed. NinjaTrader's native strategy
Enabled control governs execution. Trade-level planned risk sizing,
stop/target orders, connection/rejection diagnostics, duplicate-entry
and restart safeguards remain. See docs/SAFETY.md.

**Not a deployment-ready or firm-rule-certified strategy.** NinjaTrader
compilation and Sim101 runtime validation are required.


## November 27 live-debug hotfix

Fixed a transient-connection status bug that could block all subsequent live
orders. Added concise realtime-only bar/signal/risk skip diagnostics in Output
1 and key events in Control Center Log. **Does not alter historical trading
signals or add session/account daily-loss settings.** See docs/SAFETY.md.


## MNQ Four-Model Portfolio (independent research strategy)

Source: `NinjaTrader/Strategies/MNQFourModelPortfolio.cs`.
Baseline specification and test procedure: `docs/MNQ_FOUR_MODEL_PORTFOLIO.md`.

MNQ M1 portfolio combining four completed-bar entry models with **one
position maximum across this strategy instance**:

1. **EMA crossover (priority 1):** EMA12/20 cross, low ATR regime;
   3× Wilder ATR stop.
2. **ROC fade (priority 2):** normalized 2-bar ROC crosses below −1.5
   (long) or above +1.5 (short), high ATR regime; 2.5× ATR stop.
3. **Bollinger breakdown (priority 3):** confirmed close crosses below
   lower Bollinger(20,1) band, short only; 3× ATR stop.
4. **Impulse (priority 4):** bullish/bearish candle body ≥1× ATR,
   low ATR regime; 4× ATR stop.

Volatility regime is based on the rolling **100-completed-bar
median of ATR(14)** (high > median, low ≤ median). All loaded ETH
bars feed indicators. Lower-priority opposite-direction signals are
discarded; same-direction signals merge into the highest-priority
single trade. Shared target is 1.5× adjusted stop, with a minimum
2-point stop. Planned cash risk defaults to **$1,000/trade**,
maximum **20 MNQ** contracts. Signal window 00:00–16:00 ET,
last entry 15:56, flatten request 15:58. Fully configurable inputs.

**The supplied reference (PF 1.205; 21.50 trades/day;
1,032 trades; 46.03% WR; realized R:R 1.41) is NOT verified for
this code.** Reference commission $1.50/MNQ round trip and
slippage 2 ticks per side must be set in Strategy Analyzer.
This implementation has **not been NT8 compiled or backtested**;
reference historical dates/data were not provided in executable
form. No optimization was performed. F1 is preserved unchanged.
