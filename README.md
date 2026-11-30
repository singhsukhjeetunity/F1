# F1 — NASDAQ futures systematic research (NinjaTrader 8)

Fresh research repository for independently implemented **NQ/MNQ** automated strategies. The previous MT5/MQL5 research files have been removed from the current `main` tree; historical commits remain in Git history.

## Contents

- `NinjaTrader/Indicators/NQSessionBreakout.cs` — original working chart indicator from the prior conversation, unchanged.
- `NinjaTrader/Strategies/F1opening_5min_breakout.cs` — **research-only** executable NinjaScript strategy for Strategy Analyzer; this uses actual strategy positions and managed orders rather than the indicator's virtual position tracking.
- `docs/BACKTEST.md` — installation and baseline test procedure.
- `docs/SPEC.md` — rules, interpretation assumptions and material limitations.

## Fast start

1. Set **Tools → Options → General → Time zone** to **Eastern Time** in NinjaTrader.
2. Copy the indicator to `Documents/NinjaTrader 8/bin/Custom/Indicators/`.
3. Copy the strategy to `Documents/NinjaTrader 8/bin/Custom/Strategies/`.
4. In **New → NinjaScript Editor**, press **F5** to compile. The supplied indicator previously compiled on the user's machine; the newly authored strategy has **not** been compiled or executed on that machine.
5. Open **New → Strategy Analyzer** → **Backtest**, select `F1opening_5min_breakout`, choose an **NQ/MNQ 5-minute** series with 09:30 New York data, and run the baseline test.

**Do not enable this research strategy on a funded or evaluation account yet.** Historical order-fills, session VWAP anchoring, real-time handling, broker rejection/reconnect behavior, slippage, risk limits and shutdown compliance require validation.

The video's reported results are unverified and are **not** performance claims for F1.


## Fixed-dollar risk sizing

`F1opening_5min_breakout` calculates quantity from its 5-minute signal
candle's stop distance and the instrument's point value. Default
`FixedRiskDollars = 100`, `MaxContracts = 20`,
`CostReservePerContract = 0`. It rounds down to the nearest whole contract,
skips trades too large for the risk budget, and preserves the original
strategy/indicator separation. Details: `docs/BACKTEST.md`.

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


## F2 — Volume Profile Rejection (experimental)

Independent **MNQ M2** strategy using actual **1-tick volume-at-price**
inputs to build frozen **VAH, VAL and POC** levels from the previous
completed RTH session, completed overnight session, and latest
confirmed 2/2 swing-leg profile.

A bullish/bearish M2 candle must sweep a profile zone by at least
two ticks and close back across by at least one tick. After a rejection,
a completed M2 candle must confirm a market structure shift through
the last confirmed opposite swing within eight bars. Stops sit one tick
beyond the rejection-to-MSS extreme; `TargetRR` defaults to **2.0R**
and is editable in Strategy Analyzer. Fixed-dollar sizing, a five-trade
daily cap, level rearm, and real-time order safeguards are included.

**Source:** `NinjaTrader/Strategies/F2VolumeProfileRejectionStrategy.cs`

**Rules / backtest setup:** `docs/F2_VOLUME_PROFILE_REJECTION.md`

The previous F2 FVG Scalper/multi-window files have been removed.
The original F1 opening-candle strategy and chart indicator remain
unchanged. F2 is uncompiled research code and requires NinjaTrader
tick history and simulation validation before live use.


## F1 + F2 Combined Strategy

`NinjaTrader/Strategies/F1F2CombinedStrategy.cs` runs **both** opening-breakout (F1, 5-minute) and volume-profile (F2, M2 + tick) signal engines within **one MNQ strategy instance**. Primary data series: **MNQ 2-minute**; adds 5-minute and tick series internally.

Each engine retains its original setup rules and independent sizing parameters. **Shared position/order gate prevents overlapping trades**. `EnableF1` and `EnableF2` are both on by default and configurable. When signals coincide, the earlier accepted entry takes priority. Combined execution and fills are not guaranteed to match simply adding the two standalone backtests.

See `docs/F1_F2_COMBINED.md` for migration, session setup, order-routing differences and validation steps. **Research only—compile and test in Sim101 before live use.**


## F3 — Liquidity Sweep Reversal (MNQ M1)

`NinjaTrader/Strategies/F3LiquiditySweepReversal.cs` is a separate,
**OHLC-only**, 1-minute liquidity-sweep reversal system. It confirms
swing pivots using configurable left/right strength (default 3/3),
then waits for a 2-tick sweep, close back inside, and bullish/bearish
confirmation through the sweep candle's extreme within 3 M1 bars.
Its planned stop is 1 tick outside the sweep-to-confirmation extreme,
and `F3TargetRR` is adjustable (default **1.5R**).
London 08:00–11:00 local and New York 09:30–15:30 local trading windows
use timezone-aware UK/US daylight-saving conversion.

Rules: `docs/F3_LIQUIDITY_SWEEP_REVERSAL.md`.

## Combined F2 + F3 (MNQ M1 + M2 + tick data)

`NinjaTrader/Strategies/F2F3CombinedStrategy.cs` hosts the existing
F2 tick-volume-at-price rejection engine plus F3's OHLC sweep engine.
Use **MNQ 1-minute as the primary series**; the code automatically
adds **2-minute** and **1-tick** series. Separate F2/F3 risk and target
settings are retained. A **shared position/order gate** prevents
overlap; maximum combined entries default to **10 per day**.
F2's default target is 2R; F3's default target is 1.5R.

Setup: `docs/F2_F3_COMBINED.md`.

**F3 and F2+F3 have not been compiled in NinjaTrader or replay tested.**
The original F1, F2 and F1+F2 strategies remain in the repo.
Avoid automated paid-account deployment until compile and Sim101 tests
pass. Trades/day, performance and prop-account ROI must be established
from independent historical and out-of-sample testing.
