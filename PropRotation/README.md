# Futures Prop Account Rotation & Dynamic Risk Manager

**Status:** Research / simulation-first foundation. The only existing
trading strategy is `NinjaTrader/Strategies/MNQFourModelPortfolio.cs`,
and it has **not been changed**. No production live routing has been
implemented or enabled.

## Implemented components

| Module | Files | Status |
| --- | --- | --- |
| Account, firm, signal, and risk domain | `Core/Models.cs` | Source committed |
| Risk sizing, firm eligibility, hedging checks | `Core/RulesAndRisk.cs` | Source committed |
| Rotation, one-account reservation, lifecycle | `Core/RotationEngine.cs` | Source committed |
| Atomic disk snapshots, single-process state lease | `Core/Persistence.cs` | Source committed |
| Synthetic trades, payout/fee ROI, scenario runs | `Simulation/Program.cs` | Source committed |
| Deterministic safety checks | `Simulation/SelfTests.cs` | Source committed |
| Risk + trade cap scenario grid | `Simulation/Sweep.cs` | Source committed |
| Windows WPF operator dashboard | `Dashboard/` | Simulation-only |
| NT8 account event observer | `NinjaTrader/PropRotationObserverAddOn.cs` | Read-only, uncompiled |
| Windows GitHub CI | `.github/workflows/prop-rotation.yml` | Build/test trigger |

All engine entry points are **simulator-only** by design. A reload
starts disarmed; a global stop cannot silently reset itself.
No routine calls `Account.CreateOrder`, `Account.Submit`,
`CancelAllOrders` or `Flatten`.

## Run the simulator

Requires .NET 8 SDK on Windows, macOS or Linux. These commands operate
only on synthetic accounts. They do **not connect to NinjaTrader**.

```powershell
dotnet run --project PropRotation/Simulation/PropRotation.Simulation.csproj -- --self-test
dotnet run --project PropRotation/Simulation/PropRotation.Simulation.csproj -- --accounts 5 --days 30 --signals 24 --runs 10 --seed 417
dotnet run --project PropRotation/Simulation/PropRotation.Simulation.csproj -- --accounts 25 --days 30 --signals 24 --runs 10
dotnet run --project PropRotation/Simulation/PropRotation.Simulation.csproj -- --accounts 5 --days 30 --runs 3 --sweep
```

Configurable simulator switches:

```text
--accounts 5                  simultaneous synthetic accounts
--days 30                    trading days (weekdays in demo)
--signals 24                 synthetic signals per day
--runs 10                    Monte Carlo runs
--seed 417                   deterministic PRNG seed
--win-prob 0.46              ASSUMED win probability, not verified
--rr 1.50                    synthetic target / stop distance
--bankroll 10000             initial cash for fees/replacement
--eval-fee 56                synthetic evaluation purchase assumption
--trades-per-account 1       maximum daily account trades
--eval-risk 0.50             fraction of usable drawdown
--funded-risk 0.25           fraction of usable drawdown
--normal-min 200             25K minimum executable normal risk
--recovery-min 100           25K minimum executable recovery risk
--eval-max 500               25K max evaluation risk
--funded-max 400             25K max funded risk
--reserve 50                 25K safety drawdown reserve
--sweep                      compare synthetic risk and queue scenarios
```

**Simulation economics:** purchased eval fees are deducted from
bankroll. Positive payout requests are recorded as 90% net trader
receipts after eligibility checks. ROI = (NET cash payouts minus
evaluation fees) / evaluation fees. The 100% NET ROI requirement is
reported as an acceptance threshold, not guaranteed. Monthly simulated
fees, payouts and net profit, evaluation pass %, funded-to-first-payout
%, evaluation-to-payout %, signal utilization, cycle duration, and
fraction of bankroll-ruin runs are printed.

The Monte Carlo runner uses one synthetic `TradeSignal` with a fixed
R:R and sampled wins/losses per allocated trade. It does **not**
reproduce a market's OHLCV, fill queue, partial fills, intra-trade
drawdown path, slippage distribution, or real strategy correlations.
Risk estimates and simulated payout probabilities are therefore
**experimental**, not forecasts.

The `--sweep` mode evaluates risk percentages, recovery minimum and
daily trade caps. It reports synthetic differences only: do not feed
these parameter selections to live accounts without new independent
real-trade testing.

## Windows simulation dashboard

```powershell
dotnet run --project PropRotation/Dashboard/PropRotation.Dashboard.csproj
```

The WPF window operates **in its own simulation-only process** with an
exclusive local state file at
`%LOCALAPPDATA%\PropRotation\operator-state.xml`.
It supports manually registering a simulated account, activating or
pausing it, confirming simulated account availability, opening a new
trading day, closing a flat account, explicitly arming simulation,
and engaging or resetting the **global routing kill**.

The table displays firm, account size, stage/status, equity, remaining
drawdown, indicative maximum budget, goal progress, daily trade count,
projected priority and connection freshness. **Actual executable risk
and queue cannot be shown until a concrete signal stop distance and
broker-account contract limit are known**; they intentionally show
`Need signal stop` / `Unpriced` rather than invented values.

The kill switch currently **stops new routing decisions only**.
It is NOT wired to broker liquidation or working-order cancellation.
Never represent it as a tested emergency flatten.

## Risk and rotation contract

Every accepted strategy signal MUST include:

- Globally unique signal ID and immutable strategy ID.
- Instrument/hedging group, side, UTC timestamp and firm trading-day key.
- Original stop and take-profit distances in points.
- Tick size, point value, round-trip commission and expected per-side
  slippage ticks.
- Explicit positive session/news permission for the specific signal.

The manager never changes strategy direction, stop or target distance.
An account receiving a signal gets one contract quantity chosen from
**whole-contract executable risk**, capped by its own firm limit:

`usable = max(0, min(balance,equity) - drawdownFloor - safetyReserve - committedRisk)`

`budget = min(stageMaxRisk, stageRiskFraction × usable)`

`perContractRisk = ceil(signalStopPoints / tickSize) × tickSize × pointValue + commissionRT + 2 × expectedSideSlippageTicks × tickSize × pointValue`

`contracts = min(confirmedBrokerLimit, firmScalingLimit, floor(budget / perContractRisk))`

Risk includes a near-objective reduction only when other profit/day/
consistency prerequisites are satisfied. **Actual executable cash
risk**, not the unrounded budget, determines the tier:

- Normal: executable risk ≥ normal minimum.
- Recovery: recovery minimum ≤ executable risk < normal minimum.
- Parked: executable risk < recovery minimum.

Within normal accounts: funded near payout → eval near pass →
healthy funded → healthy eval. Recovery always comes last. Ranking
within tier uses a **heuristic** synthetic expected outcome and an
aging counter; it is **not an empirically calibrated marginal
payout EV optimizer** while the final strategy and probabilities are
unselected.

Routing persists a one-signal/one-account reservation before any
execution. Repeated signal IDs, accounts with pending orders/positions,
negative drawdown capacity, stale balance state, unconfirmed trading
rules and opposite exposure are all denied. The **one trade/day**
default conservatively consumes its slot at reservation time.
A confirmed *zero-fill* synthetic cancellation clears risk but does
not re-use the day's slot.

## LucidFlex 25K profile (checked December 3, 2026)

Official references:

- [Evaluation rules](https://support.lucidtrading.com/en/articles/12945790-lucidflex-evaluation-account)
- [40% / optional 50% consistency](https://support.lucidtrading.com/en/articles/12945805-lucidflex-consistency-percentage)
- [End-of-day drawdown](https://support.lucidtrading.com/en/articles/12945815-lucidflex-drawdown)
- [Funded scaling](https://support.lucidtrading.com/en/articles/12945808-lucidflex-scaling-plan)
- [Payouts](https://support.lucidtrading.com/en/articles/12945796-lucidflex-payouts)
- [Firm account limits](https://support.lucidtrading.com/en/articles/11404617-maximum-number-of-accounts)
- [Automated trading / restrictions](https://support.lucidtrading.com/en/articles/11404728-other-trading-activities)
- [Prohibited hedging](https://support.lucidtrading.com/en/articles/11404734-prohibited-hedging)

Model baseline: 25K, 1,250 evaluation target, 1,000 EOD max
drawdown, 40% evaluation consistency, 20 micros in evaluation;
funded 10 micros initially, 20 micros after 1,000 *completed EOD*
profit; 5 qualifying profitable days with ≥100 net per day;
minimum payout 500; up to 50% of cycle profit and no more than
1,000 per request; 90% trader split. Firm account capacity:
10 combined evaluation/funded, max 5 funded.

**Account-specific checkout choices must be recorded before trading**:
the optional daily loss limit and optional 50% consistency add-on
require separate verified profiles/settings. The core defaults to
40% but can represent 50% by a separately versioned profile.
Never infer that the trader purchased an add-on.

Further risk bands for 50K and 150K are **experimental parameter
tables**, not approved firm production profiles. The simulator may
generate **SYNTHETIC-2** and **SYNTHETIC-3** firms to stress-test
25-account capacity. Those are explicitly fictional, never live
firm approvals.

## Restart safety and persistence

The engine stores full state as a durable **atomic XML snapshot**
with an exclusive process lease, a temporary file and a backup
on replacement. Invalid/corrupt state fails startup rather than
initializing a blank book. Signal IDs and reservations persist.
Every new process starts **disarmed**, regardless of saved settings.
A production broker adapter would additionally require actual order,
fill, position and floor reconciliation before any routing.

This first implementation is deliberately **not SQLite** and does
not yet have an append-only, per-event audit journal. Both can be
added without changing decision logic using the `IEngineStore`
interface. Snapshots are a validated architectural pattern, not
proof of crash/fill atomicity with the actual broker.

## Live integration work still BLOCKED

The current broker-facing `PropRotationObserverAddOn.cs` is a
read-only NinjaTrader AddOn prototype. It subscribes to account
updates and outputs diagnostics. It does not maintain authoritative
multi-account health, intercept a strategy signal before submission,
manage protective OCO orders, submit, cancel or flatten positions,
or reconcile unknown orders. The WPF dashboard is a **separate
simulator application**, not yet an embedded NinjaTrader window.

Before production routing, add and verify:

1. **Signal publication:** an immutable signal-only adapter,
   externally or via a publication-only integration. The existing
   Four-Model Portfolio currently submits orders directly and is
   intentionally preserved.
2. **Tradovate/NinjaTrader broker reconciliation:** live events,
   initial account snapshots, position/order ownership, duplicate
   executions, amendments, broker clock synchronization and stale
   quote/firm-rule flags.
3. **Entry plus bracket execution:** partial fill sizing,
   protective server-side stop/OCO target, rejection/disconnect
   recovery and no unprotected position windows.
4. **Emergency stop:** actual broker-side cancel/flatten attempts,
   verification, handling unavailable connections and operator reset.
5. **Firm eligibility feeds:** actual dashboard pass/payout statuses,
   intraday/EOD drawdown floors, checkout options, daily net P&L,
   market hours, news calendar, and documented automation permissions
   for each firm/account.
6. **NT8 and VPS qualification:** compile on real NinjaTrader,
   Sim101, deliberate fault injection, Windows restart tests, multi-
   account dry runs, and shadow-simulation/live decision comparison.
7. **Authorized deployment:** separate explicit approval; NEVER
   infer permission from the existence of code or dashboard controls.

No automatically purchased evaluations or automatically submitted
payout requests are implemented. Synthetic scenario replacements and
payout accounting are simulation actions only.

## Engineering caveats

- XML serialization adds overhead in the initial implementation.
  Large Monte Carlo runs should be profiled before scaling.
- Broker execution and safety **cannot** be qualified via the
  synthetic adapter. Actual commissions, funding rules and fees
  can change; review official terms before activation.
- Accounts selected by the rotation manager have *one shared
  simulated exposure category* per signal. Confirm the canonical
  hedging groups and firm-specific inter-account restrictions before
  use; cross-account hedging rules extend beyond identical symbols.
- The 100% NET ROI objective remains an experimental business goal.
  No strategy edge or payout rate was validated in this build.
