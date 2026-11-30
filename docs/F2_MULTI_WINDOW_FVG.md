# F2 — Multi-Window FVG Strategy

Independent experimental NinjaTrader 8 automated strategy.
Reference methodology: https://youtu.be/8v-Z5oyKVG0

## Schedule and price series

- Instrument: **MNQ** for simulated and intended execution; NQ may be
  used for research/Strategy Analyzer if desired.
- Primary series: **standard 1-minute bars**; set NinjaTrader platform
  timezone to **Eastern Time**. Bars must be end-time-stamped.
- **12 independent 30-minute windows** from **09:30 to 15:30 ET**:
  09:30, 10:00, 10:30, 11:00, 11:30, 12:00, 12:30, 13:00, 13:30,
  14:00, 14:30 and 15:00 ET.
- For each window, calculate the high/low of its **first five one-minute bars**,
  corresponding to that window's opening **five-minute candle**. All five
  minutes must be present; otherwise skip the window.

## Mechanical entry rules

1. After the initial five minutes of the **current** window, examine
   each three consecutive 1-minute bars for a fresh fair-value gap (FVG).
2. **Bullish FVG:** third bar low is at least MinGapTicks above the first
   bar high. The **third bar closes above** this window's opening high.
   **Bearish FVG:** third bar high is at least MinGapTicks below the first
   bar low. The **third bar closes below** the opening low.
3. The third bar is the **breakout/confirmation candle**. Submit market
   entry at its close; in NinjaTrader historical backtests, the market
   order normally fills at the **next minute's bar**.
4. Long stop: confirmation candle **low minus StopBufferTicks** (default 1).
   Short stop: confirmation candle **high plus StopBufferTicks** (default 1).
5. Target: planned entry +/− **TargetRR × stop distance** in the correct
   direction. **TargetRR = 2.0 by default**; user may change it in
   Strategy Analyzer. Other values such as 1.0, 1.5, 2.5 or 3.0 are allowed.
6. Position sizing: floor(FixedRiskDollars /
   (planned stop distance × instrument point value
   + CostReservePerContract)), capped at MaxContracts. A signal with
   insufficient fixed risk for one contract is skipped.
7. **One submitted trade per 30-minute window**; up to
   MaxTradesPerDay (default **5**) per day. A later window may trade only
   when the previous trade has fully closed. No simultaneous positions.
8. A new 30-minute window **resets the opening range** and FVG search.
   There is no directional carryover from prior windows.

## Where this differs from the single-window reference

**The repeating 30-minute windows are a research modification, not a claim
about rules or results in the source video.** The proposed F2 multi-window
version takes a trade after its **FVG breakout confirmation** rather than
waiting for a subsequent retest and engulfing candle. This is an intentional
change from the earlier one-window implementation; it is NOT an exact
reproduction of that video's trade sequence.

Interpretation decisions: a valid FVG needs a three-bar wick imbalance of
at least one tick; all three bars are after the current opening range; the
breakout must be confirmed by the *third* candle's close; no separate candle
color filter; the stop anchors to the third candle's extreme plus tick buffer.
The 15:55 ET strategy flattening time is a research risk default, not a
source-video rule.

## Backtesting

1. On a Windows NinjaTrader machine, copy
   \`NinjaTrader/Strategies/F2MultiWindowFvgStrategy.cs\` into
   \`Documents/NinjaTrader 8/bin/Custom/Strategies/\`. Press **F5**
   in NinjaScript Editor to compile.
2. Open **Strategy Analyzer**; select **F2MultiWindowFvgStrategy**,
   **MNQ 1 Minute** standard price bars, and a trading-hours template
   covering the full 09:30–16:00 ET session.
3. Set **Target reward-to-risk (R)** as desired. Default **2.0**.
4. Set **Fixed risk dollars per trade**, **Maximum contracts**, cost reserve,
   slippage assumptions and commissions. Test 25K/50K limits separately.
5. Verify window counts, opening ranges, FVG breakout signals, one trade per
   window, nonoverlap and stop/target prices on sample days.
6. Export trade reports and measure trades/day, edge after costs, drawdown,
   and multi-window signal dependence. Out-of-sample checks are necessary.

## Safety and interpretation

- Separate from the legacy F1 strategy and indicator, which are untouched.
- Uses NinjaTrader's native Enabled switch and standard managed stop/target
  orders; stops on disconnect/rejection, does not automatically restart.
  No extra account equity floor or strategy daily loss limiter is added.
- A runtime activation partway through a window **blocks that window**; the
  first fully observed new window can trade.
- Orders are based on the confirming signal close, not the next-bar fill:
  realized R:R and realized stop risk may differ, especially on 1m data.
- At most five entries/day by default does **not** imply the market will
  provide 3–5 valid signals/day.
- No independent evidence yet of this version's profitability.
- **Not compiled in NinjaTrader and not forward-tested.** Research only;
  do not use on paid prop accounts until compilation, replay and Sim101
  validation are complete.
