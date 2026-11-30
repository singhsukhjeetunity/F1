# F2 + F3 Combined Strategy (NinjaTrader 8)

**Status: research code; NOT NinjaTrader-compiled or forward-tested.**

File: \`NinjaTrader/Strategies/F2F3CombinedStrategy.cs\`
Strategy Analyzer name: \`F2F3CombinedStrategy\`

The file contains BOTH independent signal engines but only **one
strategy-managed account position**. Neither standalone strategy is
modified by this combined version.

## Data-series architecture

| BIP | Series | Purpose |
|---|---|---|
| **0** | MNQ **1-minute** (primary, user-selected) | F3 OHLC sweeps, swing confirmation, session management; all same-instrument order submissions |
| **1** | MNQ **2-minute** (added automatically) | F2 VAH/VAL/POC rejections and 2m confirmed swing MSS |
| **2** | MNQ **1-tick** (added automatically) | F2 actual executed volume at each tick price |

Select **MNQ, 1 Minute, CME US Index Futures ETH** in Strategy Analyzer.
The full electronic session MUST be available for the F2 overnight
profile and the London 08:00–11:00 local-time F3 session. NinjaTrader
application timezone MUST be **Eastern/New York**. Do not independently
add the M2 or tick series to the chart: this strategy adds them.

Orders from both engines are submitted to the **first Bars context
(BIP 0)** to comply with NinjaTrader's same-instrument SetStopLoss /
SetProfitTarget guidance; signals are still based on their respective
M1/M2 close. Actual historical order fills can differ from running
either system standalone. See:
https://ninjatrader.com/support/helpguides/nt8/setstoploss.htm

## Signal engine rules

**F2 (Volume Profile Rejection)** retains the approved M2 entry rules:
- Previous completed regular session, completed overnight and
  confirmed swing-leg tick volume profiles; POC, VAH, VAL.
- Sweep level by >=2 ticks, close >=1 tick back inside with
  directional body.
- Next 8 M2 bars: confirmed market structure shift beyond last
  frozen 2/2 pivot by >=1 tick.
- Stop 1 tick beyond rejection-to-MSS extreme.
- Editable **F2 TargetRR** default **2.0R**.
- Own max five submissions/day, fixed-dollar sizing, contract cap.

**F3 (Liquidity Sweep Reversal)** retains the standalone M1 rules:
- Confirmed swing strength default **3-left/3-right**, lookback
  default **90 M1 bars**, both editable.
- Sweep latest confirmed pivot >=2 ticks, directional candle closes
  >=1 tick back inside.
- Next 3 M1 bars: directional reversal-body close past sweep bar
  high/low; invalidated by close outside swing level again.
- Stop 1 tick beyond sweep-to-confirmation extreme.
- Editable **F3 TargetRR** default **1.5R**.
- London 08:00–11:00 (UK local) + NY 09:30–15:30 (NY local),
  correctly accounting for US/UK DST changes.
- Own maximum 10 submissions/day, fixed-dollar sizing, contract cap.

For the exact standalone rules and research assumptions see:
\`docs/F2_VOLUME_PROFILE_REJECTION.md\` and
\`docs/F3_LIQUIDITY_SWEEP_REVERSAL.md\`.

## Shared position and risk controls

- Independent module switches \`EnableF2\`, \`EnableF3\` (both true
  by default).
- Independent F2/F3 dollar-risk budgets, contract caps, and targets.
  These are **per-trade**, not a shared daily cash loss limit.
- \`CombinedMaxTradesPerDay\` default **10** is a GLOBAL limit across
  both modules. F2 retains its own max 5 and F3 its own max 10.
- A pending market entry, active position, or latched order error
  blocks both engines from submitting any further entry.
- If an F3 and F2 confirmation close on exactly the same timestamp,
  **M1 BIP 0 processes first** historically. Whichever first accepts
  the order reserves the shared position; the other signal is skipped.
- No deferred replay of a missed setup after the earlier order exits.
- Position owner is tracked by distinct F2/F3 entry signal names;
  only the owning module requests time-based exits.
- Stop, profit target and emergency exit order references remain
  scoped to their respective entry signal.
- No custom account DLL/equity floor or extra live-arm toggle.
  Live order rejects and cancellations latch a shared stop-entry
  fault; native NinjaTrader connection/error handling remains enabled.
- **Do not simultaneously enable standalone F2, standalone F3, and
  F2F3CombinedStrategy on the same real account.** The shared position
  gate does not coordinate other strategy instances or copy-trading
  software.

## Expected testing differences

This is a **combined execution algorithm**, NOT the arithmetic
sum of two independent backtests. A profitable 2R F2 trade may
displace a 1.5R F3 trade or vice versa. The average weighted payoff,
trade frequency, funded account drawdown, payout probability, and
ultimately prop-firm expected net ROI must be measured directly.

One strategy's historical tick data and 2-minute series may also
cause different fills versus an isolated M2 Strategy Analyzer test.
A secondary tick series does **not by itself guarantee intrabar
order fill precision**. Verify stop/target sequencing in higher
resolution/playback where the source data supports it.

## How to test

1. Pull new \`main\`, leave existing F1, F2 and F1+F2 files alone.
2. Add the new \`F3LiquiditySweepReversal.cs\` and
   \`F2F3CombinedStrategy.cs\` to NinjaTrader Custom/Strategies.
3. NinjaScript Editor **F5** compile. Resolve errors before any live use.
4. Backtest F3-only with **MNQ 1 Minute** and full ETH.
5. Backtest F2+F3 with **MNQ 1 Minute**, with F2 disabled and F3
   enabled, then F3 disabled and F2 enabled, and finally both
   enabled. Compare **signal timestamps**, not just realized fills.
6. Verify historical tick VAP and overnight profile coverage.
7. Manually audit swing confirmation latency, London/NY session
   conversion, MSS expiry, shared max-ten cap, collision events,
   stops, partial fills, disconnects and account position sync.
8. Run **Sim101** before any evaluation/funded account use.

**5–10 trades/day is an F3 research objective, not an established
observed frequency for F3 or the combination.**
