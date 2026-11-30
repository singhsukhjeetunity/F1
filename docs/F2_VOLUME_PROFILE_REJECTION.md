# F2 — Volume Profile Rejection (MNQ M2)

Independent NinjaTrader 8 research strategy for an MNQ two-minute chart.
Reference methodology: https://www.youtube.com/watch?v=z3Qn3fBoe2I

Status: SOURCE IMPLEMENTED; NOT COMPILED OR VALIDATED IN NINJATRADER.
Do not enable on a real evaluation/funded account yet.

## Data requirements

- Primary: MNQ standard-price 2-minute bars.
- Secondary: same-instrument 1-tick data, automatically added by the strategy.
- Trading-hours template: full CME US Index Futures ETH (includes 18:00
  overnight and 09:30-16:00 regular session). An RTH-only chart omits
  the overnight prices needed for the overnight profile.
- Platform timezone: America/New_York (Eastern Time).
- Historical last-trade tick price and traded contract size are needed.
  **No M2 candle-volume interpolation, typical-price approximation or
  fabricated price-level distribution is used.**
- Without enough tick data the strategy skips incomplete profiles. It
  cannot perform meaningful profile backtests on minute-only history.

## Tick-volume profiles

Every volume-at-price (VAP) bucket holds actual contracts traded at a
specific tick-price index; POC, VAL and VAH are recalculated from buckets.

- POC = the tick price with maximum volume (tie: lower price).
- Value area = **70% of traded volume**. Starting at POC, grow a
  contiguous region by including the adjacent tick on the side with
  more volume. Tied adjacent ticks expand downward first.
- VAH = upper edge; VAL = lower edge.

All profiles are frozen after completion and only eligible once their
data and any necessary pivot confirmations have occurred.

### Three profile sources

1. **Previous completed RTH session:** 09:30-16:00 ET.
   Qualifies only when first data were seen by 09:35 and last data
   were seen at/after 15:55. Most recent prior qualifying day, no
   older than seven calendar days. Never use the current session's
   incomplete RTH profile as an entry level.
2. **Completed overnight session:** 18:00 ET previous calendar day
   through 09:30 ET current day (Sunday evening for Monday morning).
   Qualifies when data start by 18:05 and run through at least 09:25.
   Usable only during its target day after its 09:30 completion.
3. **Most recent completed confirmed RTH swing leg:** 2-left/2-right
   M2 pivot high and pivot low, in alternating directions, with at
   least five bars between pivots. Combine the actual tick VAP
   buckets of every 2-minute bar between the pivot endpoints.
   Missing tick bucket: invalidate that leg. This profile is
   published at the confirmation close of the ending pivot and can
   only be used for a *later* rejection bar.

For the pivot rules, High[2] must be strictly above two earlier highs
and at least as high as the next two completed highs; pivot lows are
the inverse. A bar qualifying simultaneously as high and low pivot
is discarded. No unconfirmed swing extrema or right-side future
candles are used in the trade signal.

## Rejection requirements

Combine profile VAH, VAL and POC prices within four ticks into a
single tradeable cluster, using its median price threshold. A level
that has already produced a rejection cannot trigger another in the
same direction until price has closed at least eight ticks away on
the favorable side and a new rejection candle appears.

**Long rejection candle (M2):**
- Bullish body, Close > Open.
- Low trades at least 2 ticks BELOW a completed profile level.
- Close is at least 1 tick ABOVE that level.
- A confirmed 2/2 pivot high exists above the rejection close.
- Freeze that prior confirmed swing HIGH for the MSS test.

**Short rejection candle (M2):**
- Bearish body, Close < Open.
- High trades at least 2 ticks ABOVE a completed profile level.
- Close is at least 1 tick BELOW the level.
- A confirmed 2/2 pivot low exists below the rejection close.
- Freeze that prior confirmed swing LOW for MSS.

No entry is submitted on the rejection candle. Only one setup may be
pending at once. If several levels reject simultaneously, choose the
level closest to the candle close.

## Market structure shift and exits

- Within the NEXT **eight completed M2 bars** after rejection:
  - Long: close at least one tick ABOVE frozen prior confirmed swing high.
  - Short: close at least one tick BELOW frozen prior confirmed swing low.
- If eight bars pass without confirmation, the setup expires.
- Entry: managed MARKET order submitted after the confirming M2 close.
  Backtesting normally fills on the following bar/tick, not at the
  signal close.
- Long stop: 1 tick below MIN(low from rejection through MSS bar).
- Short stop: 1 tick above MAX(high from rejection through MSS bar).
- Profit target: user-adjustable TargetRR, DEFAULT **2.0R**. Initial
  managed target is priced from the MSS close and then adjusted after
  complete fill to the filled-price stop distance where possible.
- Size: floor(FixedRiskDollars / (stop distance in points × instrument
  point value + CostReservePerContract)), capped by MaxContracts.
  If 1 contract exceeds budget, skip rather than forcing a trade.
- The planned risk budget does not guarantee the realized stop-loss
  amount: gaps/slippage can change actual fills.

## Trading windows and safety

- Both directions; no overlapping positions. A new position requires
  the previous one fully closed and a fresh rejection/MSS sequence.
- Maximum five submitted entries/day, user-adjustable 1-5; **3-5 trades
  per day is a research target, not promised frequency**.
- 09:30-15:30 ET entry window; default 15:55 ET time-based flatten.
  Native ExitOnSessionClose remains enabled.
- No extra EnableLiveOrders button, custom minimum-account-equity floor,
  or internal DLL setting. Broker/prop restrictions remain external.
- Live MNQ-only restriction on by default, StopCancelClose on order
  failure, StopStrategy after connection loss, zero automatic restarts.
- Disable entries if the strategy is enabled mid-session, an order is
  pending/rejected, or the actual account position is non-flat.
- Live entry fills with adverse slippage >4 ticks or risk above the
  planned budget trigger an emergency flatten request and latch a fault.
  Emergency exits can still fail during connectivity problems.

## Relationship to reference method

The linked reference material uses value-area traps, POC failure/reclaim,
profile shape and low-volume-node movement. The approved **level sweep
+ confirmed M2 pivot MSS + fixed-R exits** is an *algorithmic adaptation*,
not a verbatim copy of all discretionary video examples. The 70% VA,
2/2 pivot, 8-bar MSS, 4-tick cluster, 8-tick rearm, and session cutoffs
are mechanical implementation decisions.

## Install / validate

1. Remove the obsolete F2MultiWindowFvgStrategy.cs file from your local
   NinjaTrader Custom/Strategies folder if it was installed before.
   Leave NQSessionBreakoutStrategy.cs and the existing indicator alone.
2. Copy NinjaTrader/Strategies/F2VolumeProfileRejectionStrategy.cs to
   Documents/NinjaTrader 8/bin/Custom/Strategies/ and compile (F5).
3. In Strategy Analyzer, choose F2VolumeProfileRejectionStrategy,
   **MNQ**, **2 Minute**, and **CME US Index Futures ETH** trading hours.
4. Ensure sufficient historical tick data exist covering prior RTH,
   overnight and several RTH swing legs.
5. Set Target reward-to-risk (R) to 1.0, 1.5, 2.0, 2.5, 3.0, etc.
   Set account-appropriate Maximum contracts and Fixed risk dollars.
   Include commissions, realistic slippage, and contract rollover.
6. Cross-check frozen POC/VAH/VAL levels on identical tick data against
   NinjaTrader Order Flow Volume Profile, taking into account session
   boundaries and value-area tie-break choices.
7. Replay several individual sessions. Inspect rejection and MSS timing,
   out-of-sample trades/day, stop/target accuracy, simultaneous orders,
   partial fills, holidays and restart handling.
8. Pass NinjaTrader compilation + Sim101 tests before considering an
   automated paid evaluation. This source is not deployment-approved.

**Important:** A secondary 1-tick series accurately supplies volume at
price; it does not make Strategy Analyzer fills automatically tick-precise.
Verify fills separately in Playback/high-resolution testing.
