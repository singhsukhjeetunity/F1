# Normalized signal CSV format for historical replay

This importer is **not** a generic NinjaTrader Trades CSV importer.
It requires one row per **unique strategy signal opportunity** with a
known gross outcome in R units, including signals not executed by the
original strategy due to prior position/account limits. Filtering a
closed-trades-only export can severely misstate account rotation's
signal utilization and payout probability.

## Exact header

```csv
signal_id,utc_timestamp,trading_day,instrument,exposure_group,direction,stop_points,target_points,point_value,tick_size,commission_rt,slippage_ticks_side,realized_r
```

| Field | Required meaning |
| --- | --- |
| `signal_id` | Unique stable ID for the setup, never reused |
| `utc_timestamp` | UTC ISO timestamp, e.g. `2026-06-01T13:00:00Z` |
| `trading_day` | The firm's actual trading-day key, ISO `yyyy-MM-dd` |
| `instrument` | Contract symbol, e.g. `MNQ` |
| `exposure_group` | Canonical correlated group, `NQ` for MNQ/NQ |
| `direction` | Exactly `LONG` or `SHORT` |
| `stop_points` | Original strategy stop distance in index points |
| `target_points` | Original strategy target distance in index points |
| `point_value` | Monetary value of 1 index point/contract; MNQ = $2 |
| `tick_size` | Price increment; MNQ = 0.25 index points |
| `commission_rt` | Round-trip commission per contract in USD |
| `slippage_ticks_side` | Expected adverse slippage per side in ticks |
| `realized_r` | GROSS outcome in initial stop-risk units, before sim costs |

A gross `realized_r=1.5` means a 1.5R winner and
`realized_r=-1` means a 1R loss. Negative R beyond -1 and
partial winners are supported. If source R already includes costs,
remove source costs before import to avoid double-charging.

The importer sorts rows by UTC timestamp and ID, validates duplicate
signal IDs, then routes each signal using the same management engine
as the synthetic Monte Carlo runner.

## Run

```powershell
dotnet run --project PropRotation/Simulation/PropRotation.Simulation.csproj -- --accounts 5 --csv PropRotation/Simulation/sample_signals.csv
```

The supplied CSV is **synthetic demonstration data**, not MNQ strategy
evidence. It intentionally contains a mix of winning and losing
signals on several trading days.

For real source exports:
1. Export all mechanical signal events, including ones skipped because
   the original strategy was already in a trade.
2. Preserve signal times, exit outcomes and stop distances causally.
3. Canonicalize each firm's trading day using its actual market-hour
   rules, not necessarily the UTC calendar date.
4. Use the correct instrument roll, contract multiplier, and costs.
5. Reconcile the normalized signal count against the source strategy.
6. Verify the 4-model signal stream can be generated without changing
   its order execution: current Four-Model Portfolio only publishes
   actual managed orders, not a neutral all-setup feed.

**Limitations:** Historical CSV replay settles trades immediately
after signal allocation and does not reconstruct overlapping trade
durations. It is appropriate for early rotation/ROI experiments but
cannot prove real-time one-position, cross-firm antihedging, queue
latency or stop protection. That needs timestamped entry, partial fill,
exit and price-path data in a later replay engine.

The importer does not send orders to NinjaTrader or Tradovate. Outcomes
are synthetic/account-modelled, not guaranteed realized profits.
