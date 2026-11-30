# Jesse Rogers 1-Minute FVG Scalper — independent research implementation

Video: https://www.youtube.com/watch?v=8v-Z5oyKVG0
Title: "The 1 Minute Scalping Strategy (That Actually Works)" (October 5, 2025).
Independent NinjaTrader 8 NinjaScript; no original/proprietary indicator is used.

Main source interpretation: https://lilys.ai/fr/notes/trading-strategy-20260202/1-minute-scalping-strategy
The linked source is an external summary of the exact video. All implementation
details that the source does not specify are identified below.

## Rules transcribed into code

1. Chart: NQ/MNQ **standard-price 1-minute bars**. NinjaTrader must use Eastern
   time. The 09:30–09:35 first five-minute candle is reconstructed from the
   five 1-minute bar closes marked **09:31–09:35 ET**.
2. Mark the opening five-minute bar's high and low; no trade before 09:35.
3. Confirm breakout using a **three-candle 1-minute fair value gap**:
   - Bullish FVG: third candle low > first candle high.
   - Bearish FVG: third candle high < first candle low.
   - At least one candle in the three-bar formation must CLOSE strictly
     beyond the corresponding opening-range high or low.
   - All three candles must occur after 09:35 ET, so the full range is known.
4. The first qualified FVG establishes the NY session direction. Look for
   future gaps on that side only.
5. Wait for a subsequent candle to **trade into the FVG** (overlap the zone).
   Wait for a bullish (long) or bearish (short) body to engulf the **first
   opposite-color retest candle's body**. No same-bar hindsight.
6. Entry: a market entry requested after the engulfing 1-minute candle closes.
   NinjaTrader historical fills normally occur on the following bar.
7. Stop: one tick beyond the deepest high/low reached during the retest
   sequence, including the engulf candle.
8. Profit target: planned entry +/- **TargetRR × stop distance**.
   TargetRR is a **NinjaScriptProperty** exposed in Strategy Analyzer:
   **default 3.0; range 0.1–20.0**. Test 1.0, 1.5, 2.0, 3.0, etc.
9. Size from fixed planned dollar risk:
   floor(FixedRiskDollars / (stopDistancePoints × instrumentPointValue
   + CostReservePerContract)), capped by MaxContracts. If even one
   contract exceeds the budget, skip the signal.
10. After a completed trade, require a **fresh subsequent FVG**. No
    overlapping positions, and maximum 5 entries per day by default.

## Deterministic choices NOT explicitly specified by the video

- **MaxTradesPerSession = 5** is a configurable cap, NOT a promise of 3–5
  signals per day. The video itself reports **17 trades in one month**, or
  fewer than one per typical market session.
- **LastEntryTime = 15:30 ET** and **FlattenTime = 15:55 ET** are research
  defaults, not source rules. Change the entry cutoff if testing a narrower
  opening-session window.
- **MinGapTicks = 1** quantifies a nonzero 3-candle wick gap.
- The first accepted gap sets the day's directional bias. The source calls
  the breakout a day-direction confirmation but doesn't spell out whether a
  later reversal may reset that bias.
- The retest is a price-range overlap with the gap. The retest candle must
  be opposite-color so the following candle can body-engulf it. Engulfing
  requires current candle body to cover the earlier retest body and close
  beyond it (strictly beyond at the close). This is a precise mechanization
  of the visual pattern, not a guaranteed exact match to discretionary charts.
- If several bars retest the FVG, the earliest opposite-color retest candle
  anchors the engulf signal, but the deepest subsequent price extreme
  defines the stop.
- One FVG is consumed after any attempted entry; a new FVG is required for
  another trade.
- No strategy drawings are used; the previous F1 indicator is separate.

## NinjaTrader setup / backtest

1. Copy only `NinjaTrader/Strategies/JesseRogersFvgScalper.cs` to
   `Documents/NinjaTrader 8/bin/Custom/Strategies/`. Do not duplicate
   the C# class or clone the full repo under NinjaTrader's Custom folder.
2. In NinjaScript Editor press **F5**. This source has NOT been compiled on
   the user's NinjaTrader installation.
3. Open Control Center → New → Strategy Analyzer; choose
   `JesseRogersFvgScalper`, **MNQ, 1-minute price bars**, a trading-hours
   template covering 09:30–16:00 ET.
4. Set `Target reward-to-risk (R)` to the desired tested value (3.0
   reproduces the video's *planned* target multiple).
5. Set risk dollars, contract limit and commission/slippage assumptions.
   The user can change these inputs between Strategy Analyzer tests.
6. Export the Trades grid to CSV and record average trades per trading day,
   win rate, payoff, commissions, max adverse excursion, and profit factor.
7. Compare a few specific setups manually, including session/contract
   rollover, early close, data gaps, overlapping positions and FVG repeats.
8. Run out-of-sample and high-resolution order fills where data permits.
   A 1-minute scalp is particularly sensitive to spread/slippage.

## Safeguards and material limitations

- NinjaTrader manages stop/target OCO orders. `StopCancelClose`,
  `StopStrategy` on connection loss, `WaitUntilFlat`, no auto restart,
  and no mid-session realtime reentry are configured.
- **No extra live-enable flag**, minimum-equity setting or session PnL
  limiter was added. NinjaTrader's native Enabled checkbox controls orders.
- Planned stops and targets use the signal candle close, not the **actual
  next-bar fill**, so realized R multiple and realized loss can differ.
- A static one-minute historical fill series cannot resolve same-minute
  bid/ask sequencing perfectly. Costs and high-resolution fill checks matter.
- The source video and author backtests are **not independent evidence**
  of positive expected ROI. Its reported trading frequency does not meet
  F1's 3–5-per-day requirement without independent verification.
- Not compiled or simulation-tested in NinjaTrader yet. DO NOT deploy to
  Lucid or copy accounts until those tests and firm-rule checks are done.
