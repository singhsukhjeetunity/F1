# MNQ Four-Model Portfolio — baseline specification

Source: `NinjaTrader/Strategies/MNQFourModelPortfolio.cs`.
Standalone NinjaTrader 8 C# strategy. **Research only: not compiled in NT8,
not backtested, and not validated for funded/live use.**
The Four-Model Portfolio is the only strategy in the current main branch.

## Installation / first parity test

1. NinjaTrader → Tools → Options → General → **Time zone: Eastern**.
2. Copy the source to `Documents/NinjaTrader 8/bin/Custom/Strategies/`;
   open NinjaScript Editor and compile (F5). Report compiler errors before
   running. Do not use a second copy of the same C# class.
3. Strategy Analyzer → **MNQ**, **1 Minute**, **ETH** trading-hours template
   with complete overnight bars. Price-based-on Last.
4. Set **commission $1.50 per MNQ round trip** in the commission template
   and **Slippage=2 ticks per order/side** in Strategy Analyzer. The
   strategy itself does not apply commissions or fill slippage.
5. Use at least 115 continuous M1 bars before analyzing entries; the
   ATR median requires 100 initialized ATR values. Test on the
   **identical dates, contract roll schedule, market data vendor,
   time-zone interpretation, backtest fill resolution and account
   sizing** as the supplied reference to assess reproduction.
6. Save Analyzer Trades CSV and compare model attribution (signal name),
   daily fills including zero-trade eligible dates, net PF, net win
   rate, realized R:R, slippage, commission and drawdown.
7. No optimization until baseline differences are understood and the
   reference is replicated to the extent permitted by M1 OHLCV.
   Out-of-sample testing follows parity checks.

The historical MNQ file identified in the user's Library could not be
materialized as accessible raw bytes here. Reference **date window** and
reference signal arbitration/fill details were also not supplied.
Therefore the reference metrics **cannot yet be reproduced or
independently verified** by this implementation.

## Entry models

Every signal is confirmed only when an MNQ **1-minute** bar closes.
`Calculate.OnBarClose` then submits a market order, which Strategy
Analyzer normally models as a fill at the next M1 candle open.
All EMA, Bollinger and ATR indicators calculate from **all loaded
bars**, including overnight ETH bars, rather than being reset at
midnight or at RTH open.

ATR = native NinjaTrader **Wilder ATR(14)**. Define rolling median
`M_t = median(ATR_t, ATR_{t-1}, ..., ATR_{t-99})`,
using only **current and preceding completed candles**.
`HighRegime = ATR_t > M_t`; `LowRegime = ATR_t <= M_t`.
This includes the current completed signal-bar ATR in the median.

| Priority | Model | Long signal | Short signal | Filter | Stop |
| --- | --- | --- | --- | --- | --- |
| 1 | EMA crossover | EMA12 crosses strictly above EMA20 | EMA12 crosses strictly below EMA20 | Low ATR | 3 × ATR |
| 2 | ROC fade | `ROC_t < -1.5` after `ROC_(t-1) >= -1.5` | `ROC_t > +1.5` after `ROC_(t-1) <= +1.5` | High ATR | 2.5 × ATR |
| 3 | Bollinger breakout | None | Close crosses strictly below lower band | None | 3 × ATR |
| 4 | Impulse continuation | `Close - Open >= ATR` | `Open - Close >= ATR` | Low ATR | 4 × ATR |

**ROC:** `ROC_t = (Close_t - Close_(t-2)) / ATR_t`.
The prior normalized value uses the preceding bar's own
`ATR_(t-1)` and closes `t-1`, `t-3`; it is not
simply the prior raw price difference divided by today's ATR.

**Bollinger:** Native `Bollinger(1.0,20)`, equivalent to a
20-close simple moving average ± one standard deviation.
The short crosses if
`Close_(t-1) >= LowerBand_(t-1)` **and**
`Close_t < LowerBand_t`. A wick penetration without a
confirmed close below the lower band is not a signal.

**Simultaneous signals:** Select the highest-priority enabled model
with a nonzero signal (1 > 2 > 3 > 4). Additional same-direction
signals are **merged** into that single entry; lower-priority
opposite-direction signals are **discarded**, not reversed,
queued, or allowed to open a second position. If the selected
model cannot afford one contract, the bar is skipped rather
than falling through to a lower-priority model. This explicit
choice is one possible deterministic reading of "skip opposing
signals"; it must be matched to the reference's arbitration.

**One position:** No pyramiding. The strategy requires
`Position.Flat` and no pending entry. A short order-state callback
releases the pending flag at fill/cancel/rejection, and on
rejection disables further entries until restart. The lock
covers the single instance, **not other strategies/accounts**.

## Risk and execution

Every model shares the same risk budget by default:
`RiskDollars = $1,000`. Each model has its own configurable
stop-ATR multiplier. Set the final stop distance as:

`StopTicks = ceil(max(2.0 MNQ points, ATR_t × modelStopMultiple) / TickSize)`

The distance is rounded **up** to prevent violating the 2-point
minimum. Targets are:

`TargetTicks = round(StopTicks × 1.5)`

Managed `SetStopLoss` and `SetProfitTarget` are applied as
**tick distances relative to the actual entry fill**. The
stop/target do not trail or change once the trade is active.

`oneContractPlannedRisk = StopTicks × TickSize × MNQPointValue + CostReserve`

`Qty = min(20, floor(RiskDollars / oneContractPlannedRisk))`

No entry when `Qty < 1`. The default
`CostReservePerContract=$3.50` corresponds to the reference
$1.50 round-trip commission plus 4 total ticks of slippage
(2 per side × $0.50 per MNQ tick), but this reserve affects
**quantity only**, not Analyzer P&L. It does not guarantee a
real-world risk cap: gap, stop slippage and commissions may
exceed the budget.

Session: entries from **00:00 to 16:00 ET**, with the first
eligible completed 1-minute candle normally 00:01 ET.
Last default entry signal closes at **15:56 ET**.
At the completed **15:58 ET** M1 candle, request a market
exit of any active position, normally filled on the next
M1 candle. Native session-close exit is enabled as a
secondary backstop; using an ETH template means the
NinjaTrader template's actual day boundary may be later.
Early closes/missing candles can defeat the exact-time
exit: test the holiday calendar explicitly.

All indicators use overnight data; the entry/session
cutoffs do **not** exclude overnight candles from
indicator values.

## Configurable inputs

- Four model enable/disable flags
- EMA fast/slow periods and EMA stop ATR multiple
- ROC close-lookback, threshold and stop ATR multiple
- Bollinger period, standard deviations and stop ATR multiple
- Impulse minimum body / ATR multiple and stop ATR multiple
- ATR period, rolling median period, target-to-stop multiple,
  minimum stop points
- Planned-dollar risk, max contracts, sizing cost reserve
- ET entry start/end, last-entry cutoff, flatten time
- Entry diagnostic logging

Default values are frozen to the user's supplied baseline.
Do not optimize until a like-for-like reference backtest
has been attempted. There is no user-requested max trade
count/day or stop-and-reverse feature.

## User-supplied backtest baseline (NOT portfolio results)

| Metric | Claimed reference |
| --- | ---: |
| Net profit factor | 1.205 |
| Frequency | 21.50 trades/day |
| Realized reward:risk | 1.41 |
| Win rate | 46.03% |
| Total completed trades | 1,032 |
| Fixed risk | $1,000 |
| Commission | $1.50 round trip / MNQ |
| Slippage | 2 ticks per side |

These are unverified reference metrics, not measured NinjaTrader
results. The target is not guaranteed. Performance must be
benchmarked on **the reference's exact data period**, not
inferred from the summary statistics alone.
