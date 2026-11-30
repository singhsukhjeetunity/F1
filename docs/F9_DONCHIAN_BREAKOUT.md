# F9 — Donchian Breakout (MNQ M1)

Source: `NinjaTrader/Strategies/F9DonchianBreakout.cs`.

**Status:** Standalone NinjaTrader 8 research code. **Not compiled in
NinjaTrader, backtested, or validated for live trading.** F1–F8 are
preserved unchanged.

## Trading rules

- **Instrument:** MNQ only; run on MNQ **1-minute** bars.
- **Trading window:** 03:00–16:00 **Eastern Time** (New York), using
  NinjaTrader's application time zone set to Eastern. The first
  eligible bar is an M1 candle *ending after* 03:00 ET.
- **Long:** Completed M1 candle closes **strictly above** the maximum
  HIGH of the **preceding 8 fully completed M1 candles**, excluding
  the signal candle. Equal is **not** a breakout.
- **Short:** Completed M1 candle closes **strictly below** the minimum
  LOW of those preceding 8 candles.
- **ATR:** NinjaTrader built-in `ATR(14)`, using Wilder smoothing.
  Its value on the **completed signal bar** determines stops/targets;
  it is not updated for an open position.
- **Stop:** 2.5 × signal-bar ATR, rounded to an MNQ tick, relative
  to actual entry fill.
- **Target:** 3.75 × signal-bar ATR, rounded to an MNQ tick, relative
  to actual entry fill. Nominal reward/risk = 1.5:1 before
  tick rounding and costs.
- **Execution:** `Calculate.OnBarClose`, then
  `EnterLong` or `EnterShort` market order on the primary M1
  series. Strategy Analyzer normally models fill at the following
  M1 bar open. No future data; lookback explicitly indexes 1..8.
- **Position limit:** Only enter while `Position.Flat`, no pyramiding.
  OnBarClose with a single primary series; a one-bar submission guard
  prevents repeat submission on the same bar.
- **Sizing:** Fixed-dollar budget (default $200). Quantities
  round **down**, with a maximum of 10 MNQ contracts by default.
  One-contract signals that exceed the risk budget are skipped.
- **Flatten:** After the M1 bar **ending at 15:58 ET**, request a
  market exit; Strategy Analyzer ordinarily fills it at the next
  M1 bar open. Native `IsExitOnSessionCloseStrategy` also enabled,
  60-second buffer. Entries stop at 15:56 ET by default. No
  guaranteed exit at an exact second in OHLCV-only mode.

The time windows and all numerical parameters are editable in
the strategy settings. For futures sessions that end earlier on
holidays, use a suitable trading-hours template; the native
session-close exit applies to the selected session definition.
The fixed 15:58 exit is for normal days.

**Important:** Use a data template with bars from 03:00 ET
(**CME US Index Futures ETH**, not an RTH-only template starting
at 09:30). This strategy *limits entries* to 03:00–16:00 ET,
but its built-in ATR consumes the chart's available OHLCV bars,
including overnight candles if loaded.

## Default inputs

| Setting | Value |
| --- | ---: |
| Longs / Shorts | Both enabled |
| Donchian highest-high / lowest-low lookback | 8 prior bars |
| Wilder ATR period | 14 |
| Stop multiple | 2.5 |
| Target multiple | 3.75 |
| Risk dollars/trade | $200 |
| Maximum MNQ contracts | 10 |
| Cost reserve per contract for sizing | $2.50 |
| Entry window | 03:00 to last signal 15:56 ET |
| Session end | 16:00 ET |
| Time flatten | 15:58 ET |
| Entry diagnostics | On |

Sizing formula:

`stopTicks = round(StopATRMultiplier × ATR / 0.25)`

`quantity = floor(RiskDollars / (stopTicks × $0.50 + $2.50))`,
then cap at `MaxContracts`.

The $2.50 reserve corresponds approximately to the **reference**
$1.50 round-trip commission plus **two MNQ ticks** of slippage
($1.00 per contract), but it is only used to decide contract
quantity. It **does not deduct actual trading costs** or
enforce a total realized-loss cap. Gap losses and realized
slippage may exceed the planned risk budget.

## Reference backtest — user supplied, NOT independently verified

| Metric | Reference |
| --- | ---: |
| Net profit factor | 1.121 |
| Average trades/day | 22.15 |
| Realized average reward:risk | 1.45:1 |
| Round-trip commission per MNQ | $1.50 |
| Slippage | One tick each side |

These values **are not F9 results** and cannot establish that
this NinjaTrader implementation reproduces that strategy's trade
distribution. Signal, entry, stop, target, trading session, contract
sizing and historical fill details must be aligned before comparing.
One-position-only trading can reject otherwise valid simultaneous
signals.

## Test procedure

1. NinjaTrader → Tools → Options → General → set time zone to
   **Eastern**.
2. Place the F9 source in
   `Documents/NinjaTrader 8/bin/Custom/Strategies/`.
3. Compile with NinjaScript Editor **F5**. If compilation fails,
   collect the first full error and line; do not run live.
4. Strategy Analyzer → choose **Donchian Breakout**,
   **MNQ M1**, and a trading-hours template with 03:00 ET data.
   Load a small sanity period first, then representative history.
5. Enable the broker's MNQ commission template with **$1.50
   round trip** if that is your actual cost and set **Slippage=1
   tick per side** in Analyzer. The sizing reserve does not
   replace these simulation settings.
6. Review the Strategy Analyzer Trades report and the optional
   `[F9_ENTRY]` lines in NinjaScript Output. Verify breakout
   prices against completed candles; confirm bracket offsets,
   real session boundaries, and position exclusivity.
7. Run an untouched out-of-sample backtest before treating PF
   or frequency as predictive. Sim101 execution/reconnect/rejection
   tests are mandatory before any evaluation/funded account.

Acceptance requirements remain **at least 3 completed trades
per eligible trading day**, including zero-trade days, and
**net profit factor ≥1.00 after commissions and slippage on the same
holdout**. The user's preferred 20+ unique setups/day is a
stronger research goal, not a verified characteristic of F9.
No historical performance validation has been performed.
