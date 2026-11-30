# F5 — Fair Price Theory (CLEAN REBUILD)

Source: `NinjaTrader/Strategies/F5FairPriceTheoryStrategy.cs`

**Status:** Independently rewritten research code; **NOT compiled in
NinjaTrader 8, backtested, or validated for unattended VPS or prop
evaluation use**. Neither the historical 3 trades/day minimum nor
net-after-cost PF >=1.00 has been verified.

Reference ideas:
- https://www.youtube.com/watch?v=3L8xdh3oPm4
- https://www.chartfanatics.com/strategies/fair-pricing-theory-strategy
- https://fxreplay.com/strategies/jj-simons-fair-value-theory-nq-strategy

This script is a simplified, objective **approximation** of
session-opening fair-price continuation and reversion concepts. The
5-point/10-point thresholds and displacement definition are research
choices. This is NOT claimed to reproduce the creator's exact rules.

## How to run

1. NinjaTrader -> Tools -> Options -> General -> timezone:
   **Eastern Time / America-New_York**.
2. Use **MNQ 1-minute** data with the
   **CME US Index Futures ETH** trading-hours template.
3. Replace the previous F5 source with the new
   `F5FairPriceTheoryStrategy.cs`; ensure only ONE F5 class exists.
4. In NinjaScript Editor press **F5** to compile.
5. In Strategy Analyzer run a ONE-WEEK sanity backtest before
   attempting a full year. Choose realistic commissions and
   non-zero slippage. Then verify full-history and OOS results.
6. Export trades through the built-in **Strategy Analyzer ->
   Trades -> Export CSV**. This version deliberately does NOT
   write additional CSV files or depend on trade-accounting locks.
7. Sim101 test before any evaluation, funded account or VPS.

## Simplified sessions (all ON by default)

| Session | ET window | Fair price |
|---|---|---|
| Asia | 20:00–23:00 | First available minute bar OPEN after 20:00 ET |
| London | 03:00–06:00 | First available minute bar OPEN after 03:00 ET |
| NY AM | 09:30–11:30 | First available minute bar OPEN after 09:30 ET |
| NY PM | 14:00–16:00 | First available minute bar OPEN after 14:00 ET |

All session windows can be edited via start/end **Eastern clock**
HHmmss inputs. Times are treated as bar END timestamps, so the
09:30–09:31 minute (labeled 09:31) initializes the NY fair price.

Unlike the previous implementation, London uses a **configured ET
window**, not automatic London-local conversion. The user may need
to adjust London ET hours during the weeks when UK and US DST
switch on different dates. Overlapping and midnight-crossing
session windows are NOT intended. If a first M1 bar is missing,
F5 uses the first bar available *inside* the configured window
as its reference (rather than disabling that entire session);
this is a data-quality approximation.

Every session starts a NEW, frozen fair price and entry counter.
At session end a market exit is REQUESTED; a close-based market
order may fill at the NEXT bar. Exact session-end flatness is
not guaranteed. Native NinjaTrader exit-on-session-close remains on.

## Mechanical entries

F5 processes ONLY **completed M1 candles**.

Two confirmation models are available:

- **Displacement**: current candle closes >=1 MNQ tick above
  prior M1 HIGH for longs (below prior M1 LOW for shorts).
  Candle body is directional and >=50% of its total range
  (editable MinBodyFraction). The previous candle need not
  be opposite-colored.
- **Break of Structure (BOS)**: a completed candle CLOSES
  at least 1 tick through the most recently **confirmed**
  pivot high/low, after the previous close was still on
  the opposite side. Pivot strength defaults to two M1
  candles on each side. A pivot is usable only AFTER all
  right-side candles close, and the NEXT bar begins.
  No future bars are read for prior entries.

Default confirmation is **Either** (Displacement OR BOS).
Other inputs: DisplacementOnly, StructureBreakOnly, Both.
Confirmed swing lookback defaults to 90 M1 candles.

### Continuation — separately enabled (ON)

For the first 30 eligible minutes of each session (editable),
if completed M1 close is at least **5 MNQ points ABOVE fair
price**, an eligible bullish displacement/BOS initiates LONG.
At least 5 points BELOW fair price plus bearish confirmation
initiates SHORT. Direction is determined from price versus
fair price; **no first-candle directional bias** is required.

### Reversion — separately enabled (ON)

From minute 10 onward (editable), a completed bar HIGH that
ever travels at least **10 points ABOVE fair price** arms
SHORT-reversion signals. A completed bar LOW at least 10
points BELOW fair price arms LONG reversions.

A bearish displacement/BOS that closes ABOVE fair price
initiates a SHORT back toward fair price. A bullish
displacement/BOS that closes BELOW fair price initiates
a LONG back toward fair price.

The full 1.5R target need **not** fit before the fair price
(the move may continue past the reference). There is NO
three-loss lock, no target-room gate, and no session-bar
diagnostic or trade-performance accounting dependency.
When both continuation and reversion would qualify on
the same candle, continuation has priority.

## Risk and execution defaults

| Setting | Default |
|---|---|
| Fixed stop | 25 MNQ points |
| ATR stop option | OFF; if ON ATR(14) x 1.5 |
| Reward:risk | 1.5R |
| Fixed planned-dollar risk | $100/trade |
| Max MNQ contracts | 10 |
| Max submitted entries/day | 12 |
| Max submitted entries/session | 6 |
| Positions at once | 1 |
| Trailing/partial exits | None |

Order size = floor(FixedRiskDollars /
((stop points × MNQ point value) + CostReservePerContract)),
limited by MaxContracts. Unaffordable signals are skipped.
The initial price stop and target use the **signal candle
CLOSE** and are sent as managed NinjaTrader orders.
Market entry executes later (often next M1 bar): adverse
entry slippage/gaps/fees can create realized cash loss
above budget. This code does NOT impose firm DLL or
a separate net-liquidation guard.

To reduce duplicate submissions, after an order submission
F5 skips the next M1 bar and requires Position.Flat to
submit another order. Native NinjaTrader
StopCancelClose handles rejected orders; connection loss
stops the strategy. F5 does NOT coordinate positions with
other strategy instances on the same real account.

## Export and future account rotation

The only strategy output is one concise `[F5_ENTRY]` line
per submitted entry, including signal timestamp, session,
direction, quantity, fair price, stop/target and planned risk.
This can be parsed by a future centralized account manager,
but it is **not** a dependable account-rotation protocol and
is not itself an order router.

The previous custom CSV export and its accounting machinery
were removed intentionally to simplify and isolate execution.
Use Strategy Analyzer's native trade CSV to export completed
entry/exit timestamps, quantities, realized performance,
and available commissions, MAE and MFE columns.

**Initial risk isn't separately included in the native trade
CSV** by this F5 version; use the configured stop inputs
and `[F5_ENTRY]` signal log to reconstruct planned initial
risk if needed. A richer machine-readable export can be
added later only after the strategy reliably trades.

## Acceptance gates — NOT MET OR VERIFIED YET

- Average >=3 trades per eligible trading day (including
  zero-trade days) on an untouched historical holdout.
- PF >=1.00 **net of commissions and slippage** on the same
  holdout, using representative MNQ costs and at least
  two ticks of adverse entry/exit slippage where supported.
- Validate setup frequency and PF **separately** for
  continuation/reversion, then both enabled.
- Validate weekends, holidays, UK/US DST difference,
  session boundaries, real stop fills, restart, rejected
  orders, and actual account contract limits in Sim101.

Default thresholds were deliberately relaxed to improve
testable signal opportunity; this does NOT establish
profitability, frequency or positive prop-evaluation ROI.
