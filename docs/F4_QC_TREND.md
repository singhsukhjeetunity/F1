# F4 QC Trend — independent MNQ M3 research strategy

Status: SOURCE IMPLEMENTATION ONLY. The code has not been compiled inside
NinjaTrader 8, tested in Strategy Analyzer or validated in Sim101. Never
deploy on a paid prop evaluation without validation.

References:
- https://www.youtube.com/watch?v=_3UhyFT-jWg
- https://quantcrawler.com/guides/qc-trend

## What is replicated versus approximated

The documented QC Trend concept is a confirmed trend flip of a
proprietary "Smart Trail" with optional configurable exits. The
exact proprietary formula and the source video's complete parameter
set are not established by the public materials.

F4 uses an **independent Chandelier-style ATR trail approximation**.
It is NOT a port of Smart Trail. Identical entries, results, bar colors,
performance, or frequency must not be assumed. The source's read-only
confluence indicators are deliberately **not** part of entry criteria.

The starting ATR lengths/multipliers, initial regime classification,
fixed ATR stop, session window, flip-reversal timing and default target
are research decisions approved for this F4 adaptation.

## Platform / data

- Instrument: **MNQ**, standard OHLCV data, **3-minute** bars.
- No secondary tick series, volume-at-price estimates, footprint
  delta, proprietary libraries, or custom indicator folder.
- Standard built-in NinjaTrader indicators: ATR, MAX and MIN.
- NinjaTrader Tools -> Options -> General -> Time zone:
  **Eastern Time**. Choose trading-hours data with enough M3 history
  to warm the ATR/trail before the 09:30 NY cash open.
- Process only COMPLETED M3 bars (Calculate.OnBarClose).
- The strategy uses the MNQ master instrument's TickSize and PointValue.

## Reproducible trailing trend calculation

At each completed bar t, after indicator warmup:

- ATR(t) = NinjaTrader's Wilder-smoothed ATR with period 10.
- HH(t) = MAX(High,10) including just-closed bar t.
- LL(t) = MIN(Low,10) including just-closed bar t.
- Bullish candidate: HH(t) - 2.0 x ATR(t).
- Bearish candidate: LL(t) + 2.0 x ATR(t).

The initial regime is inferred from whether the first warmed bar's
close is above/below the midpoint of its 10-bar HH/LL, and **does not
generate a trade**.

When bullish:
- Confirm a **bearish flip** only if completed close(t) is at least
  one tick BELOW the **previous bar's established bullish trail**.
- Otherwise ratchet the bullish trail upward:
  max(previous bullish trail, current bullish candidate).

When bearish:
- Confirm a **bullish flip** only if completed close(t) is at least
  one tick ABOVE the **previous bar's established bearish trail**.
- Otherwise ratchet the bearish trail downward:
  min(previous bearish trail, current bearish candidate).

On a flip, initialize the new trail from the opposite candidate,
clamped at least one tick to the expected side of the closing price.
All trail values are rounded to the instrument tick size.

**Look-ahead rule:** only bar t and older values enter the calculation.
Flip detection compares bar t's close against a trail already known
at t-1. The new trail at t cannot retroactively create a t signal.

## Entry/exit rules

**Long**: confirmed bullish flip while flat and inside NY entry hours.
Submit market buy AFTER the confirming bar close, with normal
historical fill on the next available bar.

**Short**: confirmed bearish flip while flat and inside NY entry hours.
Submit market sell short AFTER the confirming bar close.

**Existing position + opposite flip:**
- Submit a market exit for the held position.
- If ReverseOnFlip is enabled (default true), queue the new direction.
- **Do NOT overlap positions.** After the exit fills and the strategy
  is confirmed flat, the reverse may be entered at a subsequent
  eligible completed M3 close, only if it is the same NY day, at
  most 2 M3 bars after the flip, and the trend direction remains valid.
- The queued reversal's ATR stop is recomputed from the later entry
  signal close. Thus the combination is **exit-then-reenter**, not an
  instantaneous/atomic market reversal. Turning ReverseOnFlip off
  means exit on flip, but no automatic opposite entry while held.
- Other valid flips when already flat can enter directly; no
  multi-trade stacking.

**Session defaults:** Entries from the completed 09:30–09:33 bar
through the completed 15:27–15:30 bar, Eastern Time (configured
LastEntryTime = 153000). At the first completed M3 bar at/after
15:55 and no later than 16:00, send a time-flatten market exit.
Actual order execution occurs later and **flat by 15:55 is not guaranteed**.
Native NinjaTrader exit-on-session-close remains enabled.

## Risk and target

Initial stop distance: **1.5 x Wilder ATR(14)** from the confirmed
entry signal close (editable StopATRPeriod / StopATRMultiplier).
Long stop below signal close, short stop above; round to MNQ tick.

- TargetRR default **1.0R**, editable 0.1–20.0.
- Initial target = signal close +/- TargetRR x planned stop points.
- After a completed entry fill, attempt a target update using
  actual filled-price-to-original-stop distance.
- Fixed planned risk budget: FixedRiskDollars default **$100**.
- Quantity = floor(FixedRiskDollars /
  (stopDistancePoints x instrumentPointValue
  + CostReservePerContract)), capped by MaxContracts (default 20).
  If 1 contract exceeds budget, skip instead of forcing a trade.
- Maximum **10 submitted entries/day** by default.
  Entries are counted on **submission**, not only fills.
- Optional ATR trailing exit is OFF by default; if enabled, ratchet
  stop toward close by ExitTrailATRMultiplier x ATR(14), default 1.5.
- Optional breakeven is OFF by default; if enabled, move stop toward
  filled entry + BreakevenPlusTicks after a bar closes with at least
  BreakevenAtR x original fill-to-stop risk profit (defaults 1R, 0 ticks).
- Dynamic stop modifications never loosen the stop and only request
  levels on the valid side of the just-closed candle.

An initial stop based on the signal close does NOT guarantee
that actual filled risk equals FixedRiskDollars after gaps, spreads
or slippage. A realtime adverse fill exceeding configured slippage
or planned-dollar-risk limits triggers an emergency exit request,
which still depends on market/broker connectivity.

## Runtime controls

- Native NinjaTrader Enabled governs execution, no second live toggle.
- Realtime MNQ-only restriction on by default.
- WaitUntilFlat, StopCancelClose, StopStrategy on connection loss,
  zero automatic restart attempts.
- Reject/cancel faults latch until a deliberate manual restart.
- Suppresses live entries if enabled in the middle of the current
  NY session, and checks the actual account's MNQ position is flat.
- Does NOT impose a custom session DLL, NLV floor, or prop-trailing
  drawdown calculation. Broker/prop controls remain independent.
- Do not enable F4 alongside another standalone strategy in the
  same MNQ account without external cross-strategy coordination.

## User-defined acceptance gates: REQUIRE BACKTEST EVIDENCE

F4 is NOT declared successful at implementation.

1. Run a reasonably long MNQ 3-minute dataset covering different
   market conditions, with realistic round-trip MNQ commission,
   exchange costs, and >=2 ticks adverse slippage per fill.
2. Keep a chronological 70% in-sample / 30% out-of-sample holdout.
   Select parameters only on the training segment; confirm both
   minimums on untouched holdout.
3. Minimum frequency: **>=3 trades per eligible trading day**,
   INCLUDING zero-trade days, computed across the relevant
   09:30–15:30 ET schedule.
4. Minimum profit factor **>=1.00 AFTER fees and slippage** on OOS.
   Profit factor 1.00 is approximately break-even and does not
   imply positive prop-firm ROI after evaluation/replacement fees.
5. Record total trades, profit factor, net profit, max and percentile
   drawdown, daily risk concentration, monthly stability, and
   actual trades/day after skips caused by contract risk caps.
6. Check the exact trend-trail flip and reversal timestamps on sample
   days; verify no signal uses future bars or an incomplete bar.
7. Verify historical fill settings. **OHLCV-only M3 bars do not
   determine intrabar order sequence when both stop and target
   could be hit inside the same bar.** Do not claim guaranteed
   stop-first fills without appropriate high-resolution data.
   Compare Strategy Analyzer settings, then Sim101/playback.

Only then consider whether the strategy meets >=3/day and >=1.00
net-of-cost profit factor. The results quoted by the video do not
validate this independently coded ATR approximation.
