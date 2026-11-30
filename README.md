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


## F5 — Fair Price Theory (MNQ M1, simplified rebuild)

Source: `NinjaTrader/Strategies/F5FairPriceTheoryStrategy.cs`.
**Rewritten from scratch**, with only MNQ M1 closed-bar signals,
session-open fair-price reference, displacement / confirmed BOS,
two independent setup switches, fixed/ATR stops and managed 1.5R
target. No custom CSV, trade-accounting locks, multi-series
dependencies, trailing exits or partial exits.

**Default confirmation = Either** displacement OR structure break.
Continuation: first 30 minutes at least 5 points away from fair.
Reversion: after minute 10 following a 10-point extension; no
target-room restriction. Asia, London, NY AM and NY PM are enabled
by default with editable EASTERN clock windows. Fixed risk = $100,
stop = 25 MNQ points, max 10 contracts, 12/day, 6/session.

Read `docs/F5_FAIR_PRICE_THEORY.md` for exact rules, session
windows, standard Strategy Analyzer trade export, limitations and
tests. **F5 has not been compiled or backtested in NinjaTrader.**
The >=3 trades/day and PF>=1.00 after-cost thresholds are unverified.
F1–F4 standalone source files remain unchanged.


## F6 — NQ/MNQ Super Scalper (MNQ M1 OHLCV research port)

Source: `NinjaTrader/Strategies/F6NQMNQSuperScalper.cs`.
Rules and test instructions: `docs/F6_NQ_MNQ_SUPER_SCALPER.md`.

An independent NinjaTrader interpretation of Crispigino's open-source
[TradingView NQ/MNQ Super Scalper](https://www.tradingview.com/script/6ve1ax1D-NQ-MNQ-Super-Scalper-BACKTEST/)
with six entry paths: MAIN, BOS, OB, RE, TRAP and Opening Drive.
Uses standard MNQ 1-minute OHLCV and automatic same-instrument
5/15/60/240-minute series, eight-factor approximate confidence scoring,
session-aware structural ATR stops and targets, planned fixed-dollar risk,
and one open position maximum. No footprint, external TICK/VIX/ES/QQQ feeds,
volume-profile reconstruction or original pyramiding.

**Not a signal-equivalent port of the original 3,292-line Pine script.**
Original author performance (2,934 trades/year, PF 1.23) does not transfer
to F6. **Uncompiled, unbacktested, and not suitable for live funded accounts
until validated.** Minimum holdout gates: >=3 trades/eligible trading day and
PF>=1.00 after commissions and slippage. F1–F5 are unchanged.


## F7 — ATR Band Mean Reversion (MNQ M5)

Source: `NinjaTrader/Strategies/F7ATRBandMeanReversion.cs`.
Mechanical specification / defaults / backtest warnings:
`docs/F7_ATR_BAND_MEAN_REVERSION.md`.

Standalone, configurable OHLCV strategy:
**Long** resting limit at prior M5 close − 3.1 × prior ATR(14),
repriced on each completed M5 bar; 1.5 ATR stop and 2.0 ATR
target relative to actual fill. **Short** is an independent
shooting-star pattern (upper wick ≥2× body, lower wick ≤10%
of upper wick), market entry following the signal and a timed
exit after 1 M5 candle. It is **not** a mirrored upper ATR
band. Optional prior bearish RTH day filter and 3×ATR
emergency short stop.

Original historical **no-stop shorts are blocked in realtime**
unless the emergency stop is enabled. The 09:30–09:35 ET
opening bar cannot produce an entry. Default entries are
RTH only, with a 15:55 exit buffer. Fixed-dollar planned
long risk, editable sizing, entry caps and order diagnostics
are available. Prior F1–F6 source files have not been changed.

**F7 has not been NinjaTrader-compiled or backtested.**
Minimum acceptance: average ≥3 trades per eligible day and
net PF ≥1.00 after commissions/slippage, measured on the same
untouched holdout. Source article PF numbers are not F7 results.


## F8 — EMA Pullback & Fade (simple MNQ M1 rebuild)

Source: `NinjaTrader/Strategies/F8EMAPullbackFade.cs`.
Full implementation notes: `docs/F8_EMA_PULLBACK_FADE.md`.

**Rewritten from scratch** after the previous multi-series F8 produced
only one or two trades and no useful Output diagnostics. It now uses
**one MNQ M1 data series** and builds each completed M3 candle directly
from three consecutive RTH M1 candles. All managed orders are
submitted on this single series; there is no secondary NinjaTrader
data series, custom order-state machinery or extra data feed.

Original signals remain:

- **Pullback M1:** EMA20 above EMA100 + close crosses **above** EMA20
  → long; opposite trend/cross → short. Stop 4× Wilder ATR14,
  target 6× ATR14.
- **Fade M3:** EMA8 above EMA21 + close crosses **below** EMA8
  → long; opposite trend/cross → short. Stop 2.5× Wilder ATR14,
  target 3.75× ATR14.

Both independently enabled, based on completed RTH candles only
(09:30–16:00 Eastern). No overlapping positions within this
strategy instance. Entries use next-bar market orders, fill-relative
stop/target offsets, fixed-dollar risk sizing, and a 15:58 ET
time-flatten request plus native session-close handling.

Defaults reflect the most recently tested settings: **$1,000 planned
risk per model**, **30-minute maximum holding time**, max **10 MNQ**
contracts. All configurable. Maximum hold 0 disables that extra
exit. The source emits concise `[F8_INIT]`, `[F8_RTH]`,
`[F8_ENTRY]` and `[F8_SKIP]` lines for diagnosis.

**Not NinjaTrader-compiled or backtested**. No verified ≥3
completed trades/day or PF≥1.00 after costs. Recompile and
re-add/reset the saved Strategy Analyzer template; use realistic
commissions/slippage and Sim101 before evaluation/funded deployment.
F1–F7 source files are unchanged.


## F9 — Donchian Breakout (MNQ M1)

Source: `NinjaTrader/Strategies/F9DonchianBreakout.cs`.
Specification and testing: `docs/F9_DONCHIAN_BREAKOUT.md`.

Independent, minimal NinjaTrader strategy. On a **completed M1 candle**:

- **Long** if close > highest HIGH of previous **8** bars.
- **Short** if close < lowest LOW of previous **8** bars.
- Built-in **Wilder ATR(14)**: stop **2.5×ATR**, target
  **3.75×ATR**, applied as fill-relative managed bracket orders.
- Signals from **03:00 to 16:00 ET**, with latest entry signal
  **15:56** and timed market flatten **15:58**; native session
  closing exit remains enabled.
- **Fixed dollar risk $200**, max **10 MNQ** contracts, one
  position at a time, no extra series or custom order machinery.
  All parameters editable in Strategy Analyzer.

**Reference (user-supplied; unverified for F9):** net PF **1.121**,
**22.15 trades/day**, realized R:R **1.45:1**, $1.50
round-trip commission per MNQ, 1 tick slippage each side. NinjaTrader
Strategy Analyzer must separately apply commission and slippage;
the $2.50/contract sizing reserve is not an actual fee.

**Not compiled or backtested in NinjaTrader.** F1–F8 source files
were not modified. Verify real frequency, after-cost PF, session
boundaries, and sim execution before any funded account use.
