# F5 — Fair Price Theory (MNQ M1)

**Source implementation status:** Independent NinjaTrader 8 research code.
**Not** compiled in NinjaTrader, Strategy Analyzer-tested, Sim101-tested,
or approved for VPS/evaluation/funded deployment.

Reference methodology:
- https://www.youtube.com/watch?v=3L8xdh3oPm4
- https://www.chartfanatics.com/strategies/fair-pricing-theory-strategy
- https://fxreplay.com/strategies/jj-simons-fair-value-theory-nq-strategy

These sources motivate fair price from session opens, early
continuation away from fair price, later mean reversion toward it,
and discretionary displacement / break-of-structure entries. This F5
uses the **approved mechanical definitions** instead of implying
that those sources disclosed every programmable threshold. The
developer did not copy any proprietary implementation.

## Instrument and series

- Primary: **MNQ standard 1-minute OHLCV**.
- No market depth, tick series, volume-at-price or third-party indicators.
- Native NinjaTrader ATR(14) is the only calculated indicator input.
- Require a trading-hours template covering all chosen sessions,
  e.g., the full CME US Index Futures ETH template.
- Set NinjaTrader application timezone to **Eastern/New York**.
  The code treats Time[0] and all historical executions as ET.
- Signals are evaluated only after a 1-minute candle closes.
  Historical market order fills normally occur on a later candle;
  the signal-close price is not assumed to be the fill price.
- MNQ is hard-restricted for the signal engine, including backtests.
- If the session's FIRST minute of data is missing, that session
  remains blocked instead of inferring a fair price mid-session.

## Sessions, individually editable

| Session | Default window | Clock | Enabled |
|---|---|---|---|
| Asia | 20:00–21:30 | Eastern Time | No |
| London | 08:00–09:30 | UK / Europe-London local time | No |
| NY AM | 09:30–11:00 | Eastern Time | Yes |
| NY PM | 14:00–15:00 | Eastern Time | Yes |

Use independent EnableAsia, EnableLondon, EnableNYAM, EnableNYPM
switches and matching start/end time inputs (HHmmss, whole-minute
boundaries). Session windows crossing midnight are supported. London
is converted to ET using historical Windows timezone rules:
"GMT Standard Time" and "Eastern Standard Time"; this accounts
for the weeks when US and UK daylight saving transitions do not
match. When user settings create overlapping sessions, priority is
**NY AM, NY PM, London, Asia**, and only one fair-price anchor is active.

At the close of the FIRST complete session M1 bar, freeze its
**OPEN** as the fair-price anchor for that entire session. Trades
are not permitted on the first bar itself. First bar Close > Open
sets bullish initial momentum bias; Close < Open sets bearish bias;
a doji sets zero bias and disables continuation for that session.
A new session has an independent fair price, entry cap, and
reversion-loss streak.

**Important:** Bar timestamps are end labels. The 09:30–09:31
candle is used to establish the 09:30 fair price and continuation
trades may only start from the following candle.

## Closed-candle displacement confirmation

A displacement candle requires a STRICTLY larger real body than
the preceding candle's real body.

**Bullish displacement**:
- Current M1 candle bullish, preceding M1 candle bearish.
- Current M1 close >= previous M1 high + 1 MNQ tick.
- Current candle's lower wick / full range <= 0.20 (editable
  DisplacementMaxWickFraction).
- Zero-range candles are never displacement.

**Bearish displacement**: exact inverse, with a bearish current
candle, bullish preceding candle, close <= previous M1 low - 1
tick, and upper wick / full range <= 0.20.

## Confirmed break of structure (BOS)

- Use latest confirmed M1 pivot high/low, with
  `SwingStrength=2` bars left and 2 bars right by default
  (editable, range 1–10).
- Pivot high exceeds both earlier highs STRICTLY and is >= the
  two subsequent completed highs; invert for lows.
- A pivot is first usable from the bar **AFTER** its final
  right-hand bar closes; code evaluates signals BEFORE
  processing any pivot confirmed on that candle.
- An outside bar that qualifies as both pivot directions is
  rejected as ambiguous. Gaps within the pivot confirmation
  window invalidate the pivot.
- A level is eligible only for `SwingLookbackBars` (default 90)
  after its pivot candle. It may originate from a previous
  session, but it must already be confirmed.
- Bullish BOS: previous M1 close <= eligible confirmed pivot
  high, current M1 close >= pivot high + 1 tick.
- Bearish BOS: previous M1 close >= eligible confirmed pivot
  low, current M1 close <= pivot low - 1 tick.
- A mere wick touch is never BOS.

**Entry model options**, independently configurable for
ContinuationConfirmation and ReversionConfirmation:

1. Both — displacement AND BOS on SAME completed candle (default).
2. Either — displacement OR BOS.
3. DisplacementOnly — just the displacement candle.
4. BosOnly — just the confirmed swing break.

No higher-timeframe discretionary bias or look-ahead projection.

## Continuation engine

EnableContinuation = true by default.

- Eligible ONLY from the SECOND bar through minute 10 of the
  active session: `1 <= minutes since open < ContinuationMinutes`,
  default `ContinuationMinutes=10`.
- Direction follows the FIRST completed session candle body.
  Doji first bar -> no continuation in that session.
- Require a completed M1 close at least
  `MomentumATRMultiple * ATR(14)` away from fair price
  **in the same direction** (default multiple 0.5).
- Require the selected continuation entry-confirmation mode.
- Submit market entry after that completed confirmation bar,
  only if the strategy/account is flat and risk gates permit.

0.5 ATR departure and first-bar directional bias are mechanical
research assumptions, not guaranteed details of the videos.

## Reversion engine

EnableReversion = true by default.

- Only after the first 10 session minutes (i.e. no overlap
  with the continuation eligibility window).
- Track actual OHLC extremes since the session opened:
  a HIGH >= fair price + `ReversionExtensionPoints` (default
  25 MNQ points) arms a later **short** toward fair price;
  a LOW <= fair price - 25 points arms a later **long**.
- A reversion signal close must remain on the corresponding
  extreme side of fair price; no crossing it first.
- The selected ReversionConfirmation must pass for the
  proposed counter-move, with the SAME closed candle.
- Default `RequireTargetRoomToFair=true`: the remaining
  distance between the planned entry close and fair price
  must allow the full current TargetRR profit target.
  The program SKIPS an insufficient-room setup; it never
  silently reduces R:R.
- After **three consecutive LOSING completed reversion
  positions** within the same session, no more reversion
  entries that session. A non-loss resets the streak.
  Continuation has no comparable streak filter.
- The reversion streak is based on actual trade gross execution
  economics less recorded `Trade.Commission`; NinjaTrader
  performance trades may be available on the following bar.
  The next entry is blocked while that accounting is pending,
  so the streak cannot be bypassed due to reporting latency.
- Partial fill components can create several NinjaTrader
  Trade objects. All are aggregated by the unique F5 entry
  signal, and the streak increments at most ONCE per
  fully closed reversion position.

The extension value, target-room test and confirmation thresholds
are approved programmable interpretations of a discretionary setup.

## Risk management

- Default stop mode: FixedPoints = **25 MNQ index points**.
- Default target: **1.5R** (editable `TargetRR`).
- Other stop modes:
  - ATRMultiple: `ATR(14) x ATRStopMultiplier`, default 1.5.
  - ATRTiers: ATR < 7 -> 16.5 points;
    7 <= ATR <= 20 -> 25 points;
    ATR > 20 -> 50 points.
  - ATR periods, multipliers, thresholds and tier stop
    lengths are editable.
- Stops are rounded to MNQ tick size. Initial stop is
  the signal close +/- stop distance; target is the signal
  close +/- TargetRR x actual rounded stop distance.
- Fixed-dollar risk default **$100**; max contracts default
  **20**. `floor(FixedRiskDollars /
  (stopPoints x instrument point value + CostReservePerContract))`.
  Zero affordable contracts -> SKIP, not forced size.
- No trailing stop, no scaling, no partial profit taking.
  Only stop-loss, fixed target, session-end market exit,
  and realtime emergency-risk exit.
- Only one active/pending strategy position; global default
  **12 submitted entries per ET calendar date** and
  **4 submitted entries per session**.
- Submissions reserve trade slots even if subsequently
  canceled/rejected. A trade with entry fill slippage
  that breaches the allowed adverse ticks or cash budget
  triggers an emergency exit request.
- Market/stop slippage and future fills may cause realized
  loss to exceed the pre-trade risk budget. Managed stop/target
  orders do not guarantee exact fill or time.

## Exit time behavior

At the LAST completed 1-minute candle of the active configured
session, request a market close if a position is still open.
If a position remains when no session is eligible, request an
exit as a safety fallback. Note that an OnBarClose market
order normally fills AFTER the signaling candle close; an
account may not be flat at the exact closing timestamp.

NinjaTrader's native ExitOnSessionClose setting is enabled
as another boundary guard, but its trading-hours template may
not align with these four custom fair-pricing windows.

## Per-trade CSV exports and rotation integration

By default, `EnableTradeCsv=true` writes a unique CSV for
EACH strategy-run instance at:

`Documents/NinjaTrader 8/F5_TradeExports/F5_trades_<run-id>.csv`

The path uses NinjaTrader's actual UserDataDir, so it follows
the user's installed data folder even if not in Documents.
Each separate historical Analyzer run, optimization iteration
or live instance can create its own CSV; multi-run exports
MUST be reconciled for date range and duplicate orders.

The export uses NinjaTrader `SystemPerformance.AllTrades`,
with `IncludeTradeHistoryInBacktest=true`. It waits until
complete `Trade` records are available (often after an
execution callback), and flushes again on State.Terminated.

A CSV row is written for each NinjaTrader completed **Trade**
record. On partial fills/exits, a position may generate
multiple records with the SAME unique signal ID. Group the
SignalId and RunId to recover a single logical position.

**Fields:**
RunId, Strategy, SignalId, SessionKey, Session, Setup,
EntryModel, Direction, EntryTimeET, ExitTimeET, EntryTimeUTC,
ExitTimeUTC, Quantity, EntryPrice, ExitPrice, FairPrice,
InitialStop, InitialRiskPoints, InitialRiskDollars, TargetRR,
PlannedTarget, GrossPnL, Commission, NetPnL, RealizedR,
MAEPoints, MFEPoints, MAECurrency, MFECurrency,
NinjaTraderProfitCurrency, ExitReason.

Gross = direction * (exit price - entry price) * trade quantity
* instrument point value. `NetPnL=GrossPnL-abs(Trade.Commission)`.
`RealizedR=NetPnL/initial actual fill-to-fixed-stop dollar risk`.
The native `NinjaTraderProfitCurrency` is exported separately
to audit any broker/platform commission calculation differences.
If commissions aren't configured, Commission may be **zero**
and NetPnL is NOT an after-cost benchmark.

**MAE/MFE** are NinjaTrader's own trade-history values.
For historical M1 bars they rely on bar OHLC ranges, and
cannot resolve true intrabar execution sequencing;
realtime values may reflect separate bid/ask updates.

Every accepted entry also emits a standardized Output message:
`[F5_SIGNAL] state=SUBMITTED id=... session=...
setup=Continuation|Reversion model=... dir=... timeET=...
fair=... close=... stop=... target=... qty=... risk=...`

Entry-fills and flat events carry the same unique SignalId;
Output lines and CSV are suitable for parsing by a FUTURE
centralized rotation manager. F5 **does not itself rotate,
copy, allocate or manage other funded/evaluation accounts**.

CSV errors and unmatched NinjaTrader trade records latch a
fail-closed entry fault by default. Disabling CSV recording
removes file writing but **does not disable trade-history
accounting or the 3-loss reversion rule**.

## Minimum performance validation gates

Neither reported creator returns nor these mechanical rules
establish measured F5 performance.

1. In Strategy Analyzer run MNQ 1-minute across representative
   years, with the full ETH template and sufficient data.
2. Use realistic MNQ fees/commission and >=2 ticks of adverse
   fill slippage. Verify commission actually appears in CSV.
3. Hold the final 30% of history out of parameter tuning;
   only tune on the preceding 70% (chronological).
4. **Trade frequency >=3 per eligible trading day**, counting
   zero-entry trading days, on the unaltered out-of-sample
   period. Calculate separately for continuation, reversion
   and their combination.
5. **Net profit factor >=1.00 after all trading costs**
   on the same OOS period. Profit factor 1.00 is roughly
   breakeven before evaluation account fees.
6. Audit a sample of first session open, first M1 bias,
   UK/US DST mismatch weeks, displacement wick/body tests,
   2+2 pivot confirmation timing, BOS close, session
   exits, 3-loss streak, undercapitalized skips, and
   trade CSV vs Strategy Analyzer P&L.
7. Forward-test in Sim101 on a Windows NinjaTrader 8
   installation before considering unattended VPS or
   paid prop account use. Test disconnects, rejected
   stops, manual positions and connection recovery.

**No backtest evidence has been produced by this repository change.**


## Frequency-diagnostic build (two trades/year investigation)

The approved entry and exit filters are **unchanged**. The strategy
now offers `EnableFrequencyDiagnostics` (default ON). At each
enabled session end it prints **one** `[F5_DIAG]` line in
NinjaScript Output 1, e.g.:

`session=NYAM_... anchorValid=True observedBars=... gateReadyBars=...
gateBlockedBars=... contBars=... contDeparture=... contConfirm=...
revBars=... revArmed=... revConfirm=... revRoomSkipped=...
riskSkipped=... submissions=... STATE orderFault=... csvFault=...
entryPending=... exitPending=... accountingPending=...`

Interpretation:
- `anchorValid=False`: first M1 session bar was missing.
  Verify the exact session window, NinjaTrader timezone and
  CME ETH historical data.
- `contDeparture` much larger than `contConfirm`: strict
  same-candle BOTH displacement + BOS is eliminating setups.
- `revArmed` much larger than `revConfirm`: same problem
  for countertrend reversion entries.
- `revConfirm` positive, `revRoomSkipped` positive:
  target must fit between the M1 close and fair price.
  With 25-point stop and 1.5R, this needs at least **37.5
  points** of remaining distance.
- `riskSkipped` positive: `FixedRiskDollars` cannot cover
  one MNQ contract at the configured stop and cost reserve.
- `gateBlockedBars` high with `orderFault=True`,
  `csvFault=True`, `entryPending=True`, or
  `accountingPending=True`: order/accounting gates are
  suppressing subsequent entries. Check earlier Output
  lines with `ORDER ERROR`, `FATAL CSV`, `CSV unmatched`
  or `CANCELLED ENTRY` before changing signal logic.

Suggested A/B verification after an unchanged baseline:
1. Keep session, instrument, fixed risk and cost settings identical.
   Record count and a sample of diagnostic lines.
2. Change only ContinuationConfirmation and
   ReversionConfirmation from BOTH to **Either**. Run the
   SAME date period and compare entries, gross/net PF.
3. As a separate test, set RequireTargetRoomToFair=false
   and compare. Do not combine all parameter changes at once.
4. Only then consider enabling Asia or London; those are
   **disabled by default**, and require full historical
   electronic trading hours data.
5. Neither increasing frequency nor loosening filters
   proves a positive after-cost profit factor or prop ROI.

The new diagnostics only count bars evaluated while entry
gates are active. They do **not** count every candidate in
a time window when the strategy is already holding a trade.
Output lines are performance diagnostics, not a substitute
for inspecting order and fill records.
