# F6 — NQ/MNQ Super Scalper (MNQ M1, OHLCV research port)

Source: `NinjaTrader/Strategies/F6NQMNQSuperScalper.cs`.

Reference: https://www.tradingview.com/script/6ve1ax1D-NQ-MNQ-Super-Scalper-BACKTEST/

Reference author: Crispigino. An open-source Pine v6 mirror was inspected at
https://github.com/venkatalokeshanne/trading_strategies_indicators/blob/main/TradingView/strategies/6ve1ax1D-NQ-MNQ-Super-Scalper-BACKTEST.pine
(source file contains ~3,292 lines). This file is an **original NinjaScript
interpretation** of published entry families, not a line-by-line translation.

## Status

**RESEARCH ONLY.** Not compiled in NT8, not backtested, not forward-tested.
The TradingView author's reported 2,934 trades/1-year, 63.7% win rate and PF
1.23 were obtained under different execution/data assumptions. They are
**NOT results for F6**.

The original Pine relies on TradingView `request.footprint()`, bid/ask
aggressor data, TICK, VIX, SPY, QQQ, ES, a volume profile, Hurst/ADF
calculations, dynamic directional vetoes, and intricate per-session exits.
These are materially different from the OHLCV substitutes in this port.
Original Pine pyramids up to 20 entries; F6 allows only one open position.
The Pine file's final backtest explicitly sets both pattern smart exits to
false; F6 therefore uses its own fixed stop/target only.

Do **NOT** present the original backtest metrics as verified F6 results.

## Install / minimal workflow

1. NinjaTrader 8 -> **Tools -> Options -> General -> Time zone: Eastern**.
2. Copy only `F6NQMNQSuperScalper.cs` to
   `Documents/NinjaTrader 8/bin/Custom/Strategies`; leave F1-F5 files alone.
3. NinjaScript Editor -> **F5 compile** (must confirm zero compile errors).
4. Strategy Analyzer -> **MNQ 1-minute**, CME US Index Futures **ETH**
   trading-hours template. Load at least 5 trading days because the
   HTF M60 data need warmup. For performance assessment, use a year+.
5. Begin with **one-week smoke test**, then full backtest and separate
   untouched holdout. Enable Strategy Analyzer **commissions**, and use
   **2 ticks slippage** as the first stress test (try additional slippage).
6. Export Trades -> CSV via built-in Strategy Analyzer export.
7. Forward-test in Sim101 before any VPS or prop-firm account. Re-check
   actual contract limits and order behavior on your selected firm.

## Entry logic, explicit differences

6 priority-ordered paths: **MAIN > BOS > OB > RE > TRAP > OD**.
At most one submission per M1 bar, one position at a time; no pyramiding.
All entries use completed 1-minute candles, market entries on the next
available bar in Analyzer. Both longs/shorts and 24/5 session entries are
enabled by default.

- MAIN: EMA9/EMA21/EMA100 + VWAP + ADX/RSI alignment, consecutive structure
  breaks, and ORB rejection/retest or EMA21 reclaim. Requires stronger score.
- BOS: directional 10-bar high/low break with ATR margin, volume threshold,
  slow-EMA trend and at least 10-bar cooldown.
- OB: ATR-sized displacement away from an earlier opposite-colour candle
  within 20 bars; stop is anchored near that candle.
- RE: touch and recapture EMA21 in the prevailing slow-EMA/HTF trend.
- TRAP: 20-bar range sweep, close inside, prominent wick, with-trend filter.
- OD: strong candle / volume spike in 08:28–08:33, 09:30–09:36, and
  10:00–10:06 Eastern time windows.

Eight-factor score includes local structure, momentum, signed candle-volume
proxy (NOT real footprint delta), relative volume, 10-bar efficiency ratio,
R/S Hurst approximation, OLS ADF(0) proxy and last-completed HTF trend.
The HTF filter requires 2 of the 5/15/60-minute EMA9/EMA21 directions;
the 4-hour strong opposite-trend veto is optional OFF. All secondary series
use the same MNQ instrument: no external symbol feeds or tick data.

The original Pine's specialized session boosts, portfolio/market internals,
volume profile S/R targets, dynamic macro veto system, precise footprint
imbalance, and smart exit pattern scores are NOT replicated. The more
compact rules have purposely exposed threshold inputs so each path's
frequency can be measured without hiding filters.

## Risk defaults

| Input | Default |
| --- | ---: |
| Fixed planned risk | $100 per entry |
| Max MNQ contracts | 10 |
| Per-contract dollar reserve (fees, not actual commission) | $1.24 |
| Min target | 5 MNQ points |
| Target | 1.25 ATR base × path/session/regime adjustment |
| Stop | structural price, clamped to 1–3 ATR |
| Max daily entries | 30 |
| Min between submissions | 1 M1 bar |
| Concurrent positions | 1 (no pyramiding) |
| Pattern early exits | disabled |

Order quantity is floor(budget / (initial stop points × $2 per MNQ
point + reserve)), capped at 10. Stops and targets are set using the
completed **signal bar close**, not the eventual market fill; next-bar
gaps, transaction costs and order slippage can exceed the intended cash
risk. The reserve is for position-sizing arithmetic; **it does not apply
commission** in NinjaTrader (set actual commissions in Analyzer).

Orders rejecting or cancelling latch an order fault and prohibit new
submissions until restart. Native `StopCancelClose` and session-close
actions are configured, but crash/reconnect and partial-fill behavior is
not validated. This does NOT implement a prop-firm DLL or rotation manager.

## Acceptance gates (both required on same untouched after-cost holdout)

- Mean **>= 3 actual trades per eligible trading day**, counting zero-trade
  days; count executions/trades as NinjaTrader reports, not entry signals.
- **PF >= 1.00 AFTER commissions and realistic entry/exit slippage**.

Run each path separately and all paths combined. Track zero-trade days,
long/short, ATR and volatility buckets, per-session frequency, historical
vs OOS PF, mean trade outcome, drawdown, and adverse cost sensitivity.
Only keep F6 for fleet rotation if it passes both hard gates and is
implementable under the current prop-firm rules.

If F6 produces near-zero trades, first check: MNQ M1 / ETH template,
>5 days history for HTF warmup, sufficient bars in secondary series,
min ATR=5 points, relative volume=1.2, and the configured planned risk
being large enough to afford at least one contract. Do not simply loosen
filters to hit a target without holding out an untouched test period.
