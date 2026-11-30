# F7 — ATR Band Mean Reversion (MNQ M5)

**Status:** standalone NinjaTrader 8 NinjaScript **research implementation**.
**NOT COMPILED IN NT8, BACKTESTED, REPLAY-TESTED OR PROP-APPROVED**.
F1–F6 are unchanged.

- Source: `NinjaTrader/Strategies/F7ATRBandMeanReversion.cs`
- Reference rules: https://www.iqcapital.io/success-stories/mnq
- Video: https://www.youtube.com/watch?v=snaP5117MxI

The IQ Capital story distinguishes an ATR-band *long* and a shooting-star
pattern *short*. It explicitly says mirroring the upper ATR band for shorts
did not work. Its 1.527 long PF and 1.413 short PF (four-contract historical
tests) are **the author's source claims**, **not F7 metrics**. The author's
model is a reconstruction of a discretionary trader, not guaranteed to
match the original trader's every fill.

## Setup

1. Configure NinjaTrader 8 **Tools → Options → General → Time zone =
   Eastern Time**. The strategy compares local bar-end `Time[0]`
   timestamps to Eastern-clock HHmmss inputs; it does **not** convert
   timestamps internally.
2. Install `F7ATRBandMeanReversion.cs` into
   `Documents/NinjaTrader 8/bin/Custom/Strategies/`. Keep the other
   F-series scripts in place, without creating a second F7 class.
3. In NinjaScript Editor press **F5 to compile** and resolve all errors
   before running. Compilation cannot be established from GitHub alone.
4. Backtest MNQ **5-minute** OHLCV in Strategy Analyzer, using a history
   and trading-hours template containing 09:30–16:00 Eastern bars.
   Prefer enough preceding M5 bars for a clean ATR warmup. **Enable
   commissions** and stress with nonzero slippage (baseline: 2 ticks).
5. Export Analyzer's built-in **Trades CSV** and measure long/short/
   combined trade count and PF. Test each path alone then both on the
   same dates, and separately on an untouched holdout.
6. Validate in Sim101 first. The source is NOT suitable to deploy on a
   funded/evaluation account without live order, reconnect, partial-fill
   and time-exit validation.

## Long — exact approved ATR-band calculation

With a just-closed M5 bar `i`, capture its **close** `C[i]`
and Wilder `ATR(14)[i]`. During the *following* M5 bar, the resting
buy-limit price is:

`LongLimit[i+1] = roundToMNQTick(C[i] - 3.1 * ATR[i])`.

This is the same as “previous candle close minus 3.1 × previous ATR”
relative to the candle during which the limit works.

- Begin processing the 09:35 end-stamped opening bar to **place the first
  limit for 09:35–09:40**, NOT to enter during 09:30–09:35.
- Maintain a **single** live buy limit; change its level **every completed
  M5 candle** while flat and eligible. If the risk budget cannot fund
  one contract, cancel it. At the session cutoff, cancel it. Never
  pyramid.
- Freeze the signal's ATR-derived stop and target distances when a
  candidate limit is sent/repriced. On actual fill, managed NinjaTrader
  `SetStopLoss` and `SetProfitTarget` use tick offsets from **actual
  fill price**, not the prefill band level:
  - stop = filled entry − `1.5 × signal ATR` (tick rounded);
  - target = filled entry + `2.0 × signal ATR` (tick rounded).
- Stop/target are **not trailed** after entry. The earliest executed
  stop or target closes the trade. Limit fills may occur at improved
  prices; actual fill sequencing, gaps and slippage may differ from
  historical OHLCV assumptions.

**Order lifecycle note:** This uses a `liveUntilCancelled` managed
limit and NinjaTrader's `ChangeOrder` to reprice. Entry/reprice can
race a fill or broker response in real time: protection ticks may
reflect the most recently requested revision. Test this specifically
with Sim101 logs before relying on any planned-dollar risk limit.
NinjaTrader's fill-time order-handling logic and broker behavior
ultimately determine realized execution.

## Short — original one-candle wick-pattern research model

On the completed eligible candle `i`, calculate:

- `body = abs(close - open)`;
- `upper = high - max(open, close)`;
- `lower = min(open, close) - low`.

A short is signaled when all conditions hold:

1. `body >= 1 MNQ tick` (configurable, excludes dojis by default).
2. `upper >= 2.0 * body` (configurable).
3. `lower <= 0.10 * upper` (configurable).
4. Signal is **not** the 09:30–09:35 opening bar.
5. If the optional bearish-previous-day filter is enabled, previous
   **completed RTH** day's aggregated close is below its open.
   This is built from M5 bars; it does not reproduce every possible
   vendor daily candle/session convention.
6. No simultaneous open position; an existing resting long limit must
   be **confirmed cancelled** before the short is submitted. If that
   cancellation is late, skip the short rather than open conflicting
   orders.

Place `EnterShort` on signal candle close, generally filling the
**following M5 candle open**. After **1 completed candle** in the trade
(configurable `ShortHoldingBars`), call `ExitShort` at that candle
close, ordinarily filling the next candle open. With continuous M5
bars this is ~5 minutes of market exposure. Missing bars, discontinuous
sessions, market delays and gap fills may change the actual hold.

**Default historic short exit has NO stop and NO target**, matching the
reference's research reconstruction. Do not mistake the fixed short
contract count for a cash risk cap.

To support safer future live testing, `UseShortEmergencyStop`
adds a protective, fixed tick-distance stop `3 × signal ATR`
(default multiplier is editable), with optional stop-based sizing.
**Realtime no-stop short entries are explicitly blocked**; enable
emergency stops and validate in Sim101 for realtime shorts. Even with
a stop, gaps/slippage can exceed the modeled risk. No live deployment
approval is implied.

## Timing and sequencing

- Session timestamps are *M5 bar-close/end* stamps, Eastern clock:
  - `SessionStartHHmmss=093500` (first long limit sent at 09:35).
  - `LastEntryHHmmss=155500` (exclusive).
  - `FlattenHHmmss=155500` (default safety buffer).
- The short path requires `clock > SessionStartHHmmss` to **skip
  opening candle signals**. Thus the earliest short signal is 09:40.
- Long/short selection is **short-priority** when both qualify:
  first cancel the long resting order and confirm cancellation.
  Otherwise long may continue with its repriced limit. No entries
  outside the session, or while another position/pending short exists.
- Optional time flatten at 15:55 cancels any working limit and requests
  market exits for open trades. OnBarClose exits can execute at the
  following bar open; **exact-time flatness is not guaranteed** by
  M5 OHLCV. Native `IsExitOnSessionCloseStrategy` remains enabled as a
  secondary safeguard, subject to the selected session template.
- `MaxEntriesPerDay = 0` disables the optional daily entry cap.
  It is not a daily-loss limit or prop-firm compliance guard.

## Default configuration

| Input | Default |
| --- | ---: |
| Enable ATR-band long | On |
| Enable wick-pattern short | On in historical research |
| ATR period | 14 |
| Long buy distance | 3.1 × ATR |
| Long stop | 1.5 × ATR |
| Long target | 2.0 × ATR |
| Upper wick / body minimum | 2.0 |
| Lower wick / upper wick maximum | 0.10 |
| Minimum short candle body | 1 tick |
| Short hold time | 1 M5 candle |
| Prior RTH day bearish required | Off |
| Short emergency stop | Off (**historical-only mode**) |
| Emergency short stop | 3.0 × ATR if enabled |
| RTH start / last entry / flatten | 09:35 / 15:55 / 15:55 ET |
| Fixed-dollar long sizing | On |
| Fixed risk amount | $100 planned long risk |
| Fixed long contracts if sizing off | 4 |
| Fixed short contracts (maximum) | 1 |
| Risk-size protected shorts | On (only if stop enabled) |
| Maximum contracts | 10 |
| Per-contract reserve used in sizing | $1.24 |
| Maximum entries per date | 0 (unlimited) |
| Entry cooldown after exit | 0 |

Long sizing: `floor(FixedRiskDollars /
(stopTicks × TickSize × MNQ point value + CostReservePerContract))`,
limited by `MaxContracts`. Insufficient budget → skip. The
reserve changes **quantity only** and is **not a commission charged by
the code**. Configure real commissions separately in Strategy Analyzer.

Short sizing: fixed `min(ShortFixedContracts, MaxContracts)` when no
stop is configured. With emergency stops AND
`ApplyRiskSizingToProtectedShort`, size is further limited by
the same risk budget using the short emergency stop distance.

### Data / fidelity and evaluation gates

- **No footprint, tick-level data, external symbols, or custom profile.**
  Standard MNQ 5-minute OHLCV plus a built-in ATR only.
- The reference short pattern's wick ratios were the article authors'
  objective proxy for the discretionary trader.
- A single M5 candle showing both stop and target touches is
  **intrabar ambiguous**. Standard Strategy Analyzer fills cannot
  establish which was hit first from OHLCV alone. Do not interpret its
  chosen order as a verified market tick path.
- Native NT logs and rejected/cancelled orders must be inspected after
  compile/backtest. Any order rejection latches a fault to halt entries.
- This script is not a central account rotation manager, does not
  synchronize with other strategies/accounts, and does not enforce
  firm-specific DLL, intraday drawdown or position risk limits.

**Acceptance requires BOTH on the SAME untouched holdout:**

1. **At least 3 completed trades per eligible trading day on average**,
   including zero-trade days (evaluate eligible 09:35–16:00 sessions).
2. **Profit factor >= 1.00 net of commissions and realistic slippage.**

Run separately for long-only, short-only and combined to detect
whether one path masks weaknesses in the other. Neither gate is
verified as of F7 creation. The external source's PFs/703-trade
payout story are not validation of the NinjaTrader implementation.
