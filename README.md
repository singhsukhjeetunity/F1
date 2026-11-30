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
The original F1 opening-candle strategy remains unchanged. F2 is
uncompiled research code and requires NinjaTrader
tick history and simulation validation before live use.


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


**F3 remains research-only and has not yet been compiled or replay-tested in NinjaTrader.** All three strategies are standalone; the former combined strategy scripts and documentation have been removed. Validate in Strategy Analyzer and Sim101 before paid-account execution.


## F4 — QC Trend (experimental, independent)

Source: `NinjaTrader/Strategies/F4QCTrendStrategy.cs`

Independent **MNQ 3-minute** strategy, using only standard
OHLCV data and built-in NinjaTrader ATR/MAX/MIN. A closed M3
bar triggers a trend flip when it crosses the **previously established**
Chandelier-style, one-way ATR trend trail. This approximates, but does
**not reproduce**, the proprietary Smart Trail formula.

Defaults: 10-bar high/low, Wilder ATR(10), trail multiplier 2.0,
initial stop 1.5 × Wilder ATR(14), editable **TargetRR = 1.0R**,
fixed risk **$100/trade**, 20-contract maximum, 10-entry daily cap,
New York 09:30–15:30 entries and 15:55 flatten signal.
Opposite flips exit first and optionally enter the reverse when flat.
Optional ATR trailing stop and breakeven start **disabled**.

Complete rules, deviations and backtest acceptance criteria:
`docs/F4_QC_TREND.md`.

**The >=3 trades/day and >=1.00 after-cost profit factor requirements
are validation gates, NOT verified results.** New F4 source has not
been NinjaTrader-compiled or tested; F1, F2, F3 are unmodified.


## F5 — Fair Price Theory (MNQ M1, research)

Independent source: `NinjaTrader/Strategies/F5FairPriceTheoryStrategy.cs`

F5 anchors **fair price to the first minute's OPEN** in each enabled
Asian, London, New York AM or New York PM window (default NY AM+PM).
It separately trades **initial continuation away** from fair price
during the first 10 minutes and **later reversion toward** fair
price after a 25-point excursion. Entry confirmation combines
closed-candle **displacement and confirmed 2-left/2-right BOS**
(default BOTH on the same candle), with selectable looser models.
No look-ahead and no proprietary inputs.

Default stop **25 MNQ points**, target **1.5R**, risk **$100/trade**,
12 entries/day and 4 per session. ATR-multiple and ATR-tier stop
modes are configurable. No trailing stop or partial exit.
Consecutive losing reversion trades are capped at 3 per session.
Distinct entry IDs, Output signal events and optional run-isolated
CSV trade exports include timestamps, execution P&L,
commissions, MAE/MFE and initial risk.

Rules/export/validation: `docs/F5_FAIR_PRICE_THEORY.md`.

**Research only.** F5 has not been NinjaTrader-compiled or
backtested; minimum 3 trades/day and >=1.00 after-cost profit
factor remain unverified OUT-OF-SAMPLE acceptance gates.
All four existing F1–F4 source files are preserved unchanged.


**F5 frequency diagnostics:** Because the default BOTH confirmation and fair-price target-room gates can severely reduce M1 signals, `EnableFrequencyDiagnostics` is now ON by default. Inspect `[F5_DIAG]` lines in NinjaScript Output 1 to identify missing session opening bars, rejected confirmations, target-room skips, risk skips or latched order/CSV faults. See `docs/F5_FAIR_PRICE_THEORY.md`. No F5 trading rules were changed.
