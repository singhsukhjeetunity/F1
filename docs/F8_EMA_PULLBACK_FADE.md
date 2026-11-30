# F8 — EMA Pullback & Fade (REBUILT)

Source: `NinjaTrader/Strategies/F8EMAPullbackFade.cs`

**Research only. Not NT8-compiled, not backtested, not validated on Sim101, and no verified profit factor or daily trade count.** The user observed only two trades with the earlier F8 implementation; that observation has not been independently reproduced, and this rebuild does **not guarantee** ≥3 trades per day or PF ≥1.00 after costs.

The original entry signals, primary instrument, and ATR stops/targets are preserved. The default risk budget, holding-time exit and RTH gap treatment have changed **explicitly** to address plausible causes of low executed-trade frequency.

## Quick setup

1. NinjaTrader 8 application timezone: **Eastern / America-New_York**. The source interprets bar-close timestamps as ET, does not convert them internally.
2. Replace only `F8EMAPullbackFade.cs` under `Documents/NinjaTrader 8/bin/Custom/Strategies/`; do not leave an earlier duplicate F8 class anywhere in Custom. F1–F7 files remain unchanged.
3. Compile with **NinjaScript Editor → F5**. Resolve compilation errors before enabling.
4. Strategy Analyzer: **MNQ primary M1**; the script automatically adds **same-instrument M3**. Prefer CME US Index Futures **RTH template**. The strategy also filters its own indicator updates to 09:30–16:00 ET even if ETH bars exist.
5. Test a week first, then a year or longer, then untouched holdout with **realistic commissions and nonzero slippage**. Use Strategy Analyzer's Trades CSV and Output window.

If upgrading an existing F8 Strategy Analyzer or chart template, **verify every input**; NinjaTrader may retain old saved settings instead of adopting new default values.

## Mechanically unchanged entry rules

All rules use **completed candle closing prices**, never an unfinished candle or a future value. A market entry is submitted once a valid completed candle is available, with NinjaTrader's next-available-primary-bar fill semantics.

| Feature | Model 1 — EMA Pullback | Model 2 — EMA Fade |
| --- | --- | --- |
| Source data | MNQ 1-minute | MNQ 3-minute |
| Fast EMA | 20 | 8 |
| Slow EMA | 100 | 21 |
| ATR | Wilder(14) | Wilder(14) |
| Long | Fast > Slow AND prior close ≤ prior fast EMA AND new close > new fast EMA | Fast > Slow AND prior close ≥ prior fast EMA AND new close < new fast EMA |
| Short | Fast < Slow AND prior close ≥ prior fast EMA AND new close < new fast EMA | Fast < Slow AND prior close ≤ prior fast EMA AND new close > new fast EMA |
| Stop-loss | 4.0 × signal-bar ATR | 2.5 × signal-bar ATR |
| Take-profit | 6.0 × signal-bar ATR | 3.75 × signal-bar ATR |
| Enabled | Yes | Yes |

The M3 model observes real, completed M3 bars. Its market entry is **explicitly routed to the M1 first Bars object** with `EnterLong(0,...)` / `EnterShort(0,...)`. All ATR brackets are set as **fill-relative tick distances**, using `SetStopLoss` and `SetProfitTarget` before submission. The tick distances are frozen for that entry.

This is **not** a reversal-on-opposite-signal system. There is at most one submitted/open position across both models in one strategy instance. A valid signal while occupied is **counted as a blocked raw signal**, not queued for a stale later fill.

## What changed, and why

| Input | Before | Rebuilt default | Why |
| --- | --- | --- | --- |
| Pullback planned risk | $100 | **$200** | One-contract affordability for 4×ATR stops |
| Fade planned risk | $100 | **$200** | One-contract affordability for 2.5×ATR stops |
| Max hold per model | No time exit | **30 minutes** | Frees shared position when wide brackets hold too long |
| Overnight-gap impact on ATR | Included | **Excluded** | RTH-only volatility uses first RTH candle's own high–low, not prior day's closing gap |
| Per-model daily diagnostics | Minimal | **Enabled** | Separates actual signals from risk, position, and time skips |

**The $200 default doubles planned per-trade risk versus prior F8.** It does *not* override fixed-dollar risk or force one MNQ contract when unaffordable. For original risk, set each `*RiskDollars = 100`. For original stop/target-only exits, set each `*MaxHoldMinutes = 0`. For original overnight-gap treatment, set `ExcludeOvernightGapFromATR = false`. Set **all three** to recover the earlier parameters without using the earlier code.

The extra **30-minute maximum hold** is a materially different exit model and can change profit factor and win rate. It does not guarantee that extra signals will occur. A max-hold market exit is requested after 30 completed primary one-minute bars following entry and ordinarily fills on the next primary bar; not precisely at a real-time second.

## RTH-only EMA / ATR calculations

- **Both models have independent** EMA and ATR states. No ETH close, high or low is fed into either model.
- EMA starts from the first eligible RTH close in loaded history, then updates with `2/(period+1)`. It waits at least the full configured slow EMA period before signaling.
- ATR seeds at the arithmetic mean of the first `ATRPeriod` eligible RTH true ranges, then uses Wilder: `ATR_new=(ATR_old*(N-1)+TR)/N`.
- In each model, true range usually uses the prior **eligible RTH close**. At the first RTH bar of a new ET date, the default `ExcludeOvernightGapFromATR=true` takes `high-low` only.
- Carry RTH state from one RTH session to the next by default. `ResetRTHIndicatorsEachDay=true` is available, but independently resets indicators each date and will delay new signals until that day's warmup completes.
- Earliest eligible M1 bar closes at 09:31 ET and first M3 bar closes at 09:33 ET. Indicator warmup may postpone actual signals substantially on a short loaded history.
- The strategy doesn't create synthetic higher-timeframe values or access `Close[-1]` / future data.

## Shared safety and session handling

- **RTH:** 09:30–16:00 ET only; other bars are ignored for signals and RTH indicator calculations.
- Default latest signal close: M1 15:56 ET; M3 15:51 ET.
- At 15:58 ET on the primary M1 series, request exit for the open position. `IsExitOnSessionCloseStrategy=true` is also enabled with 60-second lead. RTH templates with early-close calendars should be used; no guarantee of an exit at an exact second from OHLCV OnBarClose alone.
- Fixed-dollar sizing: `floor(RiskDollars / (stopTicks * TickSize * MNQPointValue + PerContractCostReserve))`, capped by `MaxContracts=10`. Actual fill gap/slippage may exceed planned stop risk.
- Optional daily submission cap defaults to 0 (unlimited). No fabricated minimum quantity. No independent daily-loss or account drawdown guard.
- An order rejection or unexpected entry cancellation latches a fault and stops new submissions until inspection/restart.
- Stops and targets are managed NinjaTrader bracket orders associated with entry-specific names. All four signals are distinct. Multiple F8 instances on the **same account** are **not** coordinated by this strategy; the one-position lock applies within this instance only.

## New diagnostics — the key to diagnosing two trades

With `PrintDailySummary=true`, the NinjaScript Output window prints a line per ET trading day, for example:

`[F8_DAY] 2026-11-30 ... PB raw=12 ordered=4 filled=4 risk=3 occupied=5 ... | FD raw=8 ordered=2 filled=2 risk=1 occupied=5 ...`

These example counts are illustrative, **not backtest results**.

- `raw`: completed-bar EMA-cross signals satisfying model trend and indicator readiness, regardless of whether already holding a position.
- `ordered`: entry market submissions.
- `filled`: entry orders with at least one execution; partial fills of one order count once.
- `risk`: valid raw signals skipped because the full stop risk of **one MNQ contract** exceeded the model's dollar budget.
- `occupied`: valid raw signals blocked by another open position, pending entry, or pending flatten.
- `time`: signal after the last-entry cutoff or during the flatten window.
- `cooldown`: daily-cap or after-exit cooldown.
- `fault`: order-rejection/cancellation latch blocks.
- `maxHoldExit`: requests to close after model-specific maximum holding time.
- `lastOneContractRisk`: modeled stop + reserve per contract of most recent entry candidate (only where the risk calculation was reached).

For more granular logs enable `PrintEachSignal`; `PrintRiskSkips` is ON by default. Counters diagnose why an entry was prevented; the **actual** complete-trade count and P&L must still be taken from NinjaTrader Analyzer Trades/Performance, not these order counters.

## Recommended comparison to determine whether rebuild helps

Run **three tests on the same MNQ M1 history and transaction costs**:

A. **Earlier-equivalent parameters**: $100 risk, `MaxHoldMinutes=0`, `ExcludeOvernightGapFromATR=false`.

B. **Rebuilt defaults**: $200 risk, `MaxHoldMinutes=30`, `ExcludeOvernightGapFromATR=true`.

C. **Attribution**: use $200 and gap exclusion, but `MaxHoldMinutes=0` to isolate whether opportunity count or holding time limits fills.

Then run each model separately and both together. Compare `[F8_DAY]` raw/ordered/risk/occupied by date and actual trades, PF net of costs, average hold and drawdown. The target gates remain **≥3 completed trades per eligible day (including zero-trade days)** and **PF ≥1.00 after commissions/slippage on the SAME untouched OOS holdout**. Do **not** optimize parameters on that holdout.

**All gates remain unverified.** Sim101 and compile testing are mandatory before any funded evaluation/VPS use.
