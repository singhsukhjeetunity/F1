# F3 — Liquidity Sweep Reversal (Turtle Soup)

**Status: research source only. Not compiled in NinjaTrader 8 and not validated in Sim101.**

Research reference: https://youtu.be/PLqPAcR9HhM
The linked video's original rules could not be independently transcribed.
The following is the **approved, fully mechanical adaptation**, not a
claim that its signals or reported performance match the video.

## Instrument and data

- MNQ, **1-minute standard OHLC** primary bars.
- No volume profile, tick-series dependency, RSI, VWAP or other indicator.
- NinjaTrader application/chart timezone **America/New_York / Eastern Time**.
- Include full electronic-session data covering London morning and NY RTH.
- For the standalone script, use a **MNQ, 1-minute** Strategy Analyzer series.

## Windows (daylight-saving-aware)

- **London: 08:00–11:00 Europe/London**, including the UK's DST changes.
- **New York: 09:30–15:30 America/New_York**, including US DST changes.
- Signals outside these windows are ignored.
- The implementation converts Eastern timestamps to London local time
  using the historical Windows timezone rules ("GMT Standard Time"
  and "Eastern Standard Time"). It does not use one hardcoded GMT offset.
- Only fully closed candles are used. NinjaTrader minute bars carry
  their **end** timestamps; e.g. a 09:30–09:31 candle is labeled 09:31.
- A signal, its swing pivot, and its confirmation must occur entirely
  within the **same** London or NY session. A position is requested flat
  after the last session minute closes (market exit may fill after that
  close). Do not carry London entry logic into NY.

## Eligible swings (no look-ahead)

- Editable \`F3SwingStrength\` (default 3): choose a pivot high whose
  high is strictly greater than the preceding **3** highs and at least
  as high as the following **3** completed highs; invert for pivot lows.
- The swing becomes **confirmed only after all 3 right-hand bars close**.
  It is eligible for a sweep starting **the following** M1 candle,
  never retrospectively on the pivot bar or its confirmation bar.
- Editable \`F3SwingLookbackBars\` (default 90): reject a pivot older
  than 90 completed one-minute bars.
- Use only the latest eligible confirmed swing high and swing low.
  An outside bar qualifying as both pivot high and pivot low is skipped.
- A pivot level can produce **at most one submitted trade**; a newly
  confirmed pivot of the same direction allows fresh setups.
- Missing one-minute candles invalidate pivot confirmation.

## Long entry

1. A completed M1 candle trades at least **2 ticks below** the most
   recent confirmed eligible swing LOW.
2. That candle has a **bullish real body**, close > open.
3. The candle closes at least **1 tick above** the swept swing level.
   Record the sweep bar high and low.
4. Within the NEXT **3 consecutive completed M1 candles**, a
   **bullish-body candle closes at least 1 tick above** the sweep
   candle HIGH. If this does not occur, expire the setup.
5. Before confirmation, a close strictly **below** the swept level
   invalidates the setup. A missing M1 bar also invalidates it.
6. Submit a managed market buy **after confirmation candle closes**;
   in historical tests this normally fills at the next available
   bar, never retroactively on the confirming close.

## Short entry

Exact inverse:
- Sweep >=2 ticks ABOVE most recent confirmed eligible swing HIGH.
- Sweep bar has bearish body and closes >=1 tick BELOW the level.
- Within next 3 consecutive M1 candles, bearish-body candle closes
  >=1 tick BELOW the sweep bar LOW.
- A close strictly ABOVE the swept level invalidates before entry.
- Enter short after confirmation close.

## Exits and risk

- Long stop: **1 tick below lowest low** from sweep bar through
  confirmation bar, inclusive.
- Short stop: **1 tick above highest high** over that interval.
- Editable \`F3TargetRR\` **default 1.5R**.
- Target calculated from planned signal-close entry and stop; after
  complete fill, attempts to update target using **actual fill-to-stop**
  distance. Price gaps and market mechanics may change realized R.
- Fixed planned dollar-risk sizing:
  \`floor(F3FixedRiskDollars / (stopPoints × MNQ dollar-per-point
  + F3CostReservePerContract))\`; capped by \`F3MaxContracts\`.
  Skip entries when 1 contract would exceed risk budget.
- Max **10 submitted entries per NY calendar day** by default; a cap,
  not a prediction that 5–10 signals will occur.
- At most one open position at a time; no setup may reenter
  before prior position is closed.
- Managed stop/target, native NinjaTrader Enabled switch,
  StopCancelClose on order issues, StopStrategy on connection loss,
  no auto-restart, realtime MNQ-only setting, account-flat check.
  Entries from a partially observed live-started session are blocked.

## Limitations and validation

- Uses **only OHLC** for F3; signal rules use closed candles.
- A submitted market order's **realized stop risk** may exceed planned
  fixed-dollar risk due to slippage, fills or commissions.
- F3 is a short-term scalp: costs, gaps and next-bar fill assumptions
  can materially change win rate.
- London/NY clocks and DST must be cross-checked in NinjaTrader for
  both US/UK DST mismatch weeks.
- Test in Strategy Analyzer with MNQ M1, full ETH coverage, realistic
  fees/slippage; inspect pivot eligibility and 3-bar expiry on sample
  sessions; forward test in **Sim101** before paid prop execution.
- 5–10 entries/day is only a **research frequency objective**.
