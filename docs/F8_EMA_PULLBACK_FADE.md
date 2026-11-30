# F8 — EMA Pullback & Fade (MNQ M1 + M3)

Source: `NinjaTrader/Strategies/F8EMAPullbackFade.cs`

**Status: research implementation only. No NinjaTrader 8 compilation,
Strategy Analyzer backtest, market replay, Sim101 validation, or
live-account approval has been performed.** No actual strategy
profitability, trade frequency or prop-firm rule compliance is claimed.

F1–F7 source files are preserved without modification.

## Setup

1. Set **NinjaTrader 8 → Tools → Options → General → Time zone →
   Eastern Time (New York)**. This strategy uses end-stamped ET
   `Time[0]` clock values, not UTC conversion.
2. Copy `F8EMAPullbackFade.cs` into
   `Documents/NinjaTrader 8/bin/Custom/Strategies/`.
3. Compile in NinjaScript Editor (F5). Verify **zero errors**.
4. Strategy Analyzer: **MNQ 1-minute PRIMARY series**. The strategy
   automatically adds an MNQ **3-minute SECONDARY series**.
   Prefer `CME US Index Futures RTH` or the provider's equivalent
   RTH 09:30–16:00 ET template. Load at least several full days.
   RTH-only indicator updates are ALSO enforced by source even if
   overnight market data is loaded.
5. Run first a one-week structural smoke test, then a commission-
   and slippage-inclusive full backtest, then untouched out-of-sample
   testing. Export trades from native Strategy Analyzer.
6. In Sim101 test live order submission, long/short stop/target
   protection, session-end exits, a reconnect, and rejection handling
   before any evaluation, funded account or unattended VPS use.

## Indicators and RTH-only definition

Every strategy instance has two **independent** indicator states:

| Model | Bar series | EMA fast | EMA slow | Wilder ATR |
| --- | --- | --- | --- | --- |
| EMA Pullback | MNQ 1 minute, `BarsInProgress=0` | 20 | 100 | 14 |
| EMA Fade | MNQ 3 minute, `BarsInProgress=1` | 8 | 21 | 14 |

- **No ETH bar** updates either model's EMA or ATR.
- `09:31` closes the first 09:30–09:31 RTH M1 candle;
  `09:33` closes the first 09:30–09:33 RTH M3 candle.
- Every EMA starts at its **first eligible RTH close**, then
  `EMA_now = EMA_prev + 2/(period+1) × (close - EMA_prev)`.
  The model waits for at least its slow EMA period of RTH bars,
  its fast period, and ATR period before enabling signals.
- True range = maximum of `high-low`, `abs(high-lastEligibleRTHClose)`,
  and `abs(low-lastEligibleRTHClose)`. First eligible RTH bar in the
  loaded series uses `high-low`.
- Wilder ATR: seed using the average of its first **14 eligible RTH
  true ranges** (editable), then update
  `ATR_now = (ATR_prev × (period−1) + TR_now)/period`.
- **Default: carry indicator state across RTH sessions** but do not
  insert any overnight candles. The first RTH bar may incorporate
  the **overnight gap** relative to the preceding RTH close, as with
  a normal RTH-only bar series.
- An optional `ResetRTHIndicatorsEachDay=true` reinitializes EMAs
  and ATR from that session's first eligible bar. This changes
  warmup/trade frequency substantially (M3 EMA21 must warm up again).
- No chart indicator objects, external symbols, footprint, custom
  data, tick replay, or look-ahead functions are required.

## Model 1 — EMA Pullback (M1)

Evaluate **on the close of each completed M1 RTH bar**, once
EMAs and ATR are warmed:

**LONG** if both:
1. `EMA20_now > EMA100_now`
2. `priorM1Close <= priorEMA20` AND
   `currentM1Close > currentEMA20`

**SHORT** if both:
1. `EMA20_now < EMA100_now`
2. `priorM1Close >= priorEMA20` AND
   `currentM1Close < currentEMA20`

On signal, submit a **M1 market entry**. With `Calculate.OnBarClose`
and standard historical processing, its fill is usually modeled
at the **next M1 bar open**.

- Stop-loss = **4.0 × signal-bar Wilder ATR(14)**.
- Take-profit = **6.0 × signal-bar Wilder ATR(14)**.
- Both distances are tick-rounded at submission and applied relative
  to the **actual filled entry price** using managed NT stop/target
  brackets. They do not trail after the entry.

All inputs and model enablement are independent from Model 2.

## Model 2 — EMA Fade (M3)

Evaluate **on the close of each completed M3 RTH bar**, once
EMAs and ATR are warmed:

**LONG** if both:
1. `EMA8_now > EMA21_now`
2. `priorM3Close >= priorEMA8` AND
   `currentM3Close < currentEMA8`

**SHORT** if both:
1. `EMA8_now < EMA21_now`
2. `priorM3Close <= priorEMA8` AND
   `currentM3Close > currentEMA8`

On signal, submit a **market entry routed through M1
(`EnterLong/EnterShort(0,...)`)** so that the next available M1
bar can fill the trade after the completed M3 signal. This is
intentional. NinjaTrader's multi-series guide recommends routing
managed Set()-bracket orders through the first Bars context of the
same instrument. The M3 bar is NEVER traded while still forming.

- Stop-loss = **2.5 × M3 signal-bar Wilder ATR(14)**.
- Take-profit = **3.75 × M3 signal-bar Wilder ATR(14)**.
- Both distances are tick-rounded and fill-relative. No trailing.

These are **fade entries in an EMA-confirmed trend**. They are not
EMA8/EMA21 crossovers or a reversal of the entire M3 trend.

## Shared account-wide order arbitration

Each model calculates its signal independently, including while the
other model is holding a trade. However, **only one total MNQ position
may be active across both models**, NOT one position per model
simultaneously.

- An entry is allowed only if `Position.Flat`, no entry pending,
  no exit pending, and the order-fault latch is clear.
- The successful order submission immediately sets a shared pending
  flag; market fills clear it. This avoids dual entries awaiting fills.
- When M1 and M3 signals share the same close timestamp, NinjaTrader's
  historical primary-first processing lets the **M1 Pullback signal
  take priority** if it qualifies; the M3 Fade is ignored if an entry
  has already been submitted.
- No pyramiding, overlapping positions, reverse-on-signal, or copier/
  rotation logic. Both models use distinct entry signal names in NT8
  executions: `F8PBLong`, `F8PBShort`, `F8FDLong`, `F8FDShort`.
- Entry rejections or unexpected cancellations latch an order fault
  and halt new submissions. Native
  `RealtimeErrorHandling.StopCancelClose` and
  `ConnectionLossHandling.StopStrategy` are enabled.

## Risk sizing and timing defaults

| Parameter | Pullback | Fade |
| --- | ---: | ---: |
| Enabled | Yes | Yes |
| Fast EMA | 20 | 8 |
| Slow EMA | 100 | 21 |
| ATR period | 14 | 14 |
| Stop (ATR multiple) | 4.0 | 2.5 |
| Target (ATR multiple) | 6.0 | 3.75 |
| Nominal target/stop ratio | 1.5 | 1.5 |
| Planned risk | $100 | $100 |
| Latest eligible SIGNAL close ET | 15:56 | 15:51 |

Common default settings:

| Setting | Default |
| --- | --- |
| Instrument | MNQ |
| Primary / added series | M1 / M3 |
| RTH filter (bar close ET) | after 09:30 through 16:00 |
| Flatten request at M1 bar close | 15:58 ET |
| Built-in session close handler | Enabled, 60s before session end |
| Maximum contracts | 10 |
| Position sizing | Fixed dollar, round down to full contract |
| Dollar cost reserve per contract | $1.24 |
| Max entries per ET day | 0 (unlimited) |
| Minimum ATR filter | 0 (disabled apart from >0 sanity floor) |
| Bars-after-exit cooldown | 0 |
| RTH indicator reset each day | Off (carry history) |

Formula for model-specific quantity:

`floor(ModelRiskDollars / (stopTicks × 0.25 × $2 + reserve))`,

subject to `MaxContracts`. One MNQ index point = $2/contract;
tick size = 0.25 and tick value = $0.50.

Signals which cannot afford a single contract are **skipped**;
contracts are never rounded up. The reserve does not actually
charge commission. **Configure commissions in Strategy Analyzer**.
Fill gaps, stop slippage and commissions can create actual realized
losses larger than the planned budget.

### Session-close operational note

The strategy requests liquidation at the **15:58 ET completed M1
bar** (usually fills on the next M1 bar), and native
`IsExitOnSessionCloseStrategy=true` is a separate fallback.
A standard OHLCV backtest or OnBarClose execution **cannot guarantee
a fill at a particular second**. The 15:56/15:51 last-signal
cutoffs leave an entry/exit buffer before the 16:00 RTH close.

For early-close holidays, use an appropriate RTH Trading Hours
template; native session-close handling will follow that template.
The fixed 15:58 fallback is for normal full RTH sessions and cannot
identify early-close calendars by itself.

## Verification / acceptance

At minimum inspect:
- M1 vs M3 bar-time alignment around 09:30, 15:58 and 16:00 ET;
  same-timestamp signal priority; holiday/half-day sessions.
- Exact RTH EMA / ATR values versus an independently reconstructed
  reference (including first loaded bar and overnight-gap rule).
- Cross rules where prior close == prior EMA, and no signals until
  slow EMA and ATR warmup.
- All 4 combinations of enabling/disabling two models.
- No overlapping positions, pending entries or duplicate orders.
- Fill-relative stop/target with nonzero slippage, rejected orders,
  reconnection, restart and partial fills.
- Trade count, win/loss, gross and net profit factor, max intraday
  drawdown, and after-cost performance **separately per model
  and in combination**.
- Cross-check max permitted MNQ contracts on the selected prop firm.

This implementation has not been compiled or profit-tested. Neither
model has an established expectancy, passing rate or payout ROI.
