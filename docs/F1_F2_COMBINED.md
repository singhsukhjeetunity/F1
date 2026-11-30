# F1 + F2 Combined Strategy (NinjaTrader 8)

File: `NinjaTrader/Strategies/F1F2CombinedStrategy.cs`.
Class: `F1F2CombinedStrategy`.

**Purpose:** Run the independent F1 5-minute opening-breakout rules and
F2 M2 volume-profile-rejection/MSS rules from **one strategy instance on
one MNQ account**. Both signals are enabled by default.

## Input series and order routing

| Series index | Data | Used by |
|---|---|---|
| 0 | **MNQ 2-minute** (primary / Strategy Analyzer input) | F2 MSS/rejection; all managed order submissions |
| 1 | **MNQ 5-minute** (automatically added) | F1 opening range, approximate VWAP, and F1 breakout signal |
| 2 | **MNQ 1-tick** (automatically added) | F2 accurate price-by-price traded-volume profiles |

Run with a full **CME US Index Futures ETH** template and
**NinjaTrader Eastern Time**. The strategy automatically adds the other
two price series; do NOT attach three copies of the strategy.
Tick data are required for F2; missing profiles are not approximated
from M2 volume.

NinjaTrader officially recommends routing same-instrument managed
orders through the *first Bars context* when using SetStopLoss /
SetProfitTarget; F1 orders are therefore submitted against BIP 0 even
though the signal is calculated from BIP 1. See:
https://static.ninjatrader.com/support/helpGuides/nt8/multi_time_frame__instruments.htm

## Preserved signal rules

**F1 Opening 5-Min Breakout:** first 09:30–09:35 ET 5m range;
five-minute close beyond opening high/low with session approximate
VWAP confirmation; stop at signal-bar low/high; target 0.5R.
Maximum 2 F1 submissions/day, second only opposite direction.
F1 standalone implementation is renamed **F1opening_5min_breakout**.
The standalone F1 signal logic was not changed.

**F2 Volume Profile Rejection:** true 1-tick volume-at-price for
previous completed RTH, completed overnight and confirmed swing-leg
POC/VAH/VAL; a 2-tick M2 sweep, 1-tick rejection close, frozen 2/2
pivot structure level, MSS close within eight M2 bars; stop 1 tick beyond
rejection-through-MSS extreme; editable 2R default target.
Maximum 5 F2 submissions/day. See F2_VOLUME_PROFILE_REJECTION.md.

Both engines retain separate rolling session state, filters, risk
dollars, contract limits, cutoff times, and target settings.
Optimization inputs are grouped under **Combined**, **F1 Opening
Breakout**, **F1 Safety**, **F2 Volume Profile**, **F2 Safety** and
**F2 Session**.

## Shared execution and collision policy

- **One strategy position at a time**. A pending entry or active
  position from either engine blocks new entries from both.
- If both strategies trigger on the same timestamp, the order of
  NinjaTrader BarsInProgress callbacks decides which gets priority.
  **M2 primary (F2) is processed before 5m secondary (F1)** when
  timestamps tie. No signals are backfilled after the active trade exits.
- A strategy's trade counter only increments for its own accepted
  submissions. F1 retains max 2/day, F2 retains max 5/day.
  Consequently maximum possible combined submissions are **7/day**,
  but opportunity collisions can reduce the total.
- Stop and target orders retain separate F1 and F2 entry signal names.
  Strategy-level order rejections or an entry cancellation fail closed.
- No additional custom session DLL/equity guard or live-enable toggle.
  NinjaTrader's Enabled checkbox and instrument/account rules apply.
- **Do not run standalone F1, standalone F2 and combined on the same
  account simultaneously.** The internal collision guard does not
  coordinate separate strategy instances.

## Important difference from running standalones

The F1 entry decision still happens on a **closed 5-minute candle**,
but its order is routed through the combined strategy's 2-minute
primary series. Thus **historical fill timestamps/prices can differ**
from the F1-only 5-minute Strategy Analyzer backtest. Tick-series
historical ordering can also influence F2 profile availability.
Do NOT expect simply adding standalone net-profits or trade counts
to reproduce combined performance.

The combined strategy implements the existing signal rules, but
the shared execution behavior is a **new algorithm** and requires
its own backtest and simulation validation.

## Install and test

1. Pull `main`. In NinjaTrader Custom/Strategies, remove
   **NQSessionBreakoutStrategy.cs** if installed; add
   **F1opening_5min_breakout.cs**. The old class name no longer exists,
   so reselect the renamed standalone F1 strategy in any saved setups.
2. Keep `F2VolumeProfileRejectionStrategy.cs`.
   Add `F1F2CombinedStrategy.cs` in the same Strategies folder.
   Leave `NQSessionBreakout.cs` in Indicators unchanged.
3. Compile (NinjaScript Editor **F5**). These repository changes
   have not been compiled on the user's NinjaTrader installation.
4. Strategy Analyzer: **F1F2CombinedStrategy, MNQ, 2 Minute,
   CME US Index Futures ETH**, enough tick history for complete F2
   profiles, and realistic commissions/slippage.
5. Compare three backtests: only F1 enabled, only F2 enabled,
   then both enabled. **Signal logic** should correspond, but fills
   may differ due to BIP 0 routing. Verify per-trade source and
   collision behavior.
6. Validate all entry/exit/stop/target callbacks, 09:35 ET range,
   09:30 overnight profile rollover, account-flat state,
   rejection handling, holiday sessions and restarts in **Sim101**.
7. Keep all automated scripts disabled on paid accounts until
   results are verified. The original standalone F1 release remains
   separate and may carry an older class name.

**Status:** GitHub source only; not compiled or forward-tested.
