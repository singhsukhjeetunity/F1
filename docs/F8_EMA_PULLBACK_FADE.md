# F8 — EMA Pullback & Fade (simple single-series rebuild)

**Source:** `NinjaTrader/Strategies/F8EMAPullbackFade.cs`

**Status:** rewritten from scratch in NinjaScript source. **Not compiled in
NinjaTrader, not backtested, and not confirmed to meet trade-frequency or
profit-factor targets.** F1–F7 remain unchanged.

## Why this replaces the earlier F8

The previous F8 produced only one or two Strategy Analyzer trades over the
selected dates, even after the user raised risk to $1,000 per model. Its
NinjaScript Output windows were also empty. The cause has **not been proven**.

This new version removes the entire multi-series/entry-state architecture:

- **One** NinjaTrader data series: MNQ **1-minute**.
- The M3 model is computed from **three consecutive completed M1 RTH candles**
  at 09:33, 09:36, ..., 15:57, 16:00 ET. Missing M1 bars do not
  generate a completed M3 candle.
- No `AddDataSeries`, additional indicator series, execution callbacks,
  order listeners, CSV writer, optimizer or rotation component.
- No custom pending-order state flag. A single `Position.Flat` check
  plus one-bar duplicate-submission guard prevents overlapping entry
  signals within this strategy instance.
- Each EMA/Wilder ATR consumes **RTH bars only**, even when the underlying
  M1 data feed contains ETH bars.
- Limited diagnostic messages to confirm that the strategy actually
  initialized, recognized RTH candles, placed orders or rejected
  unaffordable signals.

## Installation and first test

1. NinjaTrader 8 → **Tools → Options → General → Time zone: Eastern**.
2. Replace the previous source file at
   `Documents/NinjaTrader 8/bin/Custom/Strategies/F8EMAPullbackFade.cs`.
   Do not leave a second copy of the old F8 class.
3. NinjaScript Editor → **F5 compile**. Confirm zero errors.
4. Strategy Analyzer: **MNQ DEC26**, **1-minute** primary.
   Set the preferred RTH Trading Hours template (or full feed with
   correctly timestamped RTH bars). The source filters 09:30–16:00 ET.
5. **Re-add the F8 strategy or reset its saved template** to avoid
   stale serialized options from prior F8 versions. Check both risk
   budgets, model enablement, and cutoff times in Analyzer.
6. Run one month as a smoke test before trying January–November.
   Inspect Output 1 for **`[F8_INIT]`** and **`[F8_RTH]`**,
   followed by **`[F8_ENTRY]`** or **`[F8_SKIP]`**.
7. Enable a realistic commission template and **nonzero** slippage.
   Export Analyzer's Trades CSV. Then test 1 year+ and a separate
   untouched out-of-sample period. Run Sim101 before any live/VPS use.

If Output still shows no `[F8_INIT]` after the test with
`PrintDiagnostics=true`, verify the loaded strategy and NinjaScript
Output selection. If `[F8_INIT]` appears without `[F8_RTH]`, verify
instrument, interval, timestamp time zone and that RTH bars exist in
the actual Strategy Analyzer loaded series.

## Exact entry rules (unchanged)

| Input / condition | Pullback | Fade |
| --- | --- | --- |
| Source timeframe | MNQ M1 | MNQ M3, aggregated from M1 |
| Fast EMA | 20 | 8 |
| Slow EMA | 100 | 21 |
| ATR | Wilder 14 | Wilder 14 |
| Long trend | Fast > Slow | Fast > Slow |
| Long entry cross | Prior close ≤ prior fast EMA; latest close > latest fast EMA | Prior close ≥ prior fast EMA; latest close < latest fast EMA |
| Short trend | Fast < Slow | Fast < Slow |
| Short entry cross | Prior close ≥ prior fast EMA; latest close < latest fast EMA | Prior close ≤ prior fast EMA; latest close > latest fast EMA |
| Stop distance | 4 × signal ATR | 2.5 × signal ATR |
| Target distance | 6 × signal ATR | 3.75 × signal ATR |
| Default risk budget | $1,000 | $1,000 |
| Default maximum hold | 30 minutes | 30 minutes |

A signal is considered at the **completed candle close**. The strategy
sends a market entry with `EnterLong` / `EnterShort` on the primary
MNQ M1 bar. Standard historical OnBarClose processing normally fills
on the **following M1 bar open**, never before confirmation. The
signal's ATR is frozen as a tick-rounded stop/target distance **from
the actual entry fill**.

Only one total strategy position can be open across both models;
when M1 and completed M3 signals occur on the same bar, **M1 wins**.
Ignored signals are not queued to fill later.

## RTH-only calculations and volatility

- The source tests the ET bar-close timestamp: **after 09:30 through
  16:00** inclusive. At normal one-minute bar-end conventions, the
  first accepted M1 bar is 09:31, and the first completed M3 bar is
  09:33.
- EMAs use their first eligible close as a seed, then
  `EMA = EMA_previous + 2/(length+1) × (close−EMA_previous)`.
- Wilder ATR uses an initial SMA of `N` completed RTH true ranges,
  then `ATR = (ATR_previous×(N−1)+currentTR)/N`.
- At the first accepted candle of each ET date, the ATR defaults to
  **high−low** (no overnight gap). All later candles in the day use
  true range against the previous eligible close. You can enable
  `IncludeOvernightGapInATR` if you want first-bar gap inclusion.
- EMA/ATR carry across trading days (no daily reset). A model cannot
  signal until its slow EMA and ATR have warmed using eligible candles.
- No future candles, no tick series, no external feeds, no look-ahead.

## Execution / controls

- RTH signal window: 09:30–16:00 ET. Default latest M1 signal 15:56,
  latest M3 signal 15:51.
- Default flatten request at **15:58 ET**; native NinjaTrader session
  close handling remains enabled with a 60-second cutoff.
- Per-model risk sizing:
  `quantity = floor(modelRiskDollars /
  (stopTicks × tickSize × MNQ pointValue + reserve))`, capped by
  `MaxContracts=10`. A signal is **skipped**, not forced to one
  contract, if unaffordable.
- The dollar reserve (default $1.24 per contract) is a sizing
  allowance, not actual commission. Configure commissions in Analyzer.
- The optional maximum-hold exit (default 30 minutes for each model)
  may increase turnover but changes the exit model from the original
  stop/target-only specification. Set both `*MaxHoldMinutes=0`
  to disable time exits and retain only stops/targets + session close.
- `MaxEntriesPerDay=0` disables an additional cap.
- There is no prop-firm daily loss limit, account-wide coordination,
  manual adjustment of risk budget, forced fills, pyramiding or copier.

**Caution:** The latest $1,000 budgets are reproduced as *defaults*
because they were the user's last tested settings. They are much
larger than the original $100 per-model budget; evaluate drawdown
and prop-firm compatibility before any funded use. Actual losses
can exceed planned risk due to gaps, commissions or slippage.

## What would establish success?

After compiling, check:

1. Whether the strategy generates many more than two completed trades
   on the **same actual MNQ history**, and whether both entry models
   generate fills.
2. Whether entry frequency is **≥3 completed trades per eligible trading
   day**, including zero-trade days.
3. Whether net profit factor is **≥1.00 after realistic commissions
   and slippage**, on the same untouched holdout period.

Neither frequency nor profitability has been verified. A source-level
rewrite is not evidence of a profitable strategy.
