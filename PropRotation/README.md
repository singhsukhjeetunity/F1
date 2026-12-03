# Futures Prop Manager — native NinjaTrader AddOn

**Primary interface:** `PropRotation/NinjaTrader/PropRotationManagerAddOn.cs`.
Launches one in-process tabbed `NTWindow` via NinjaTrader
**Control Center → New → Futures Prop Manager**.

The external WPF dashboard has been removed from `main`.
Developer-only .NET 8 CLI tests remain in `Simulation/`; these
are NOT necessary for day-to-day operation.

## Modules

| Module | Responsibility |
| --- | --- |
| `Core/Models.cs` | Firm profiles, account lifecycle, signals, settings |
| `Core/RulesAndRisk.cs` | Firm checks, conservative risk sizing, queues |
| `Core/RotationEngine.cs` | Priority, deduplication, atomic reservations, lifecycle |
| `Core/Persistence.cs` | Restart-safe atomic XML state and exclusive process lease |
| `Core/Ports.cs` | Signal, broker health and disabled execution abstractions |
| `Simulation/Program.cs` | Synthetic Monte Carlo sharing the SAME engine |
| `Simulation/CsvReplay.cs` | Historical normalized signal CSV replay |
| `Simulation/Sweep.cs` | Developer-only scenario sensitivity search |
| `NinjaTrader/PropRotationManagerAddOn.cs` | Native five-tab NinjaTrader UI |

No regular user command prompt, hosted server, separate desktop app,
webpage, custom trading strategy, or credentials are required to run
the **simulation** tabs.

## Current behavior

The AddOn runs *inside the NinjaTrader 8 process* and owns one
`RotationEngine` with local state at
`%LOCALAPPDATA%\NinjaTrader 8\FuturesPropManager\account-state.xml`.
Closing the window does not destroy account state. Restart always
requires new simulated confirmation and explicit arm; an engaged
global kill persists.

Accounts tab: register SIM accounts (paused by default), explicitly
confirm SIM, resume/pause, close flat accounts, see positions/fees,
drawdown, projected priority and executable risk based on the stop
entered in Rotation.

Rotation tab: supply a synthetic MNQ entry with adjustable stop,
direction and gross R result; the shared engine chooses one
eligible account, persists a reservation and settles the simulated
trade. Duplicate signal IDs remain blocked. No broker calls exist.

Risk tab: edit evaluation/funded drawdown fractions, daily trade
cap, 25K normal/recovery risk, stage maximums and safety reserve;
all bounded by hard firm and sizing checks.

Simulation tab: run Monte Carlo for 1–25 synthetic accounts over
up to 60 simulated trading days with configurable signal frequency,
win probability, R:R and fees. Run normalized signal CSV replay
through a standard Windows file picker; this is not a generic
NinjaTrader closed-trades export parser. Simulation results are not
measured market edge, prop payouts or guaranteed ROI.

Settings tab: precise simulation and production limitations, local
state path, and read-only NT8 account *names*. No account balances,
drawdown or prop status are taken from NT8 yet.

Global STOP blocks NEW simulated routes only; cannot cancel/flatten
broker orders. Do not confuse it with a production risk kill switch.

## Install (GUI only)

The workflow `.github/workflows/prop-rotation.yml` builds a single
downloadable GitHub Actions artifact:
`PropRotation_NT8_Source_Install`.
The ZIP contains the 10 needed standalone C# files under
`AddOns/`. Extract, copy those files into
`Documents\NinjaTrader 8\bin\Custom\AddOns\`, press **F5**
in NinjaScript Editor, open the native menu item. See
`NinjaTrader/NT8_INSTALL.txt`.

This is NOT an official NT8 exported NinjaScript archive; do not
use NinjaTrader's AddOn Import wizard on it. This install procedure
still requires **actual NinjaTrader compilation** on the VPS.

CI checks: shared core net48, synthetic logic net48, native
WPF AddOn typecheck against **NT8 API stubs only**, deterministic
fail-closed tests, sample 5/25-account scenarios and normalized
CSV replay. Stubs are **NOT** actual NinjaTrader assemblies.
Passing CI does NOT prove NT8 runtime or Tradovate compatibility.

## Live deployment still BLOCKED

The existing Four-Model strategy `MNQFourModelPortfolio.cs` has not
been changed. It directly submits managed orders; it does not yet
publish neutral signal events or wait for manager account selection.

A live integration requires:
1. Strategy-neutral signal adapter with complete setup stream and
   frozen stop/target, without strategy execution changes.
2. NT8 API compile and Sim101 qualification.
3. Authoritative Tradovate order/fill/position and firm's drawdown,
   day and payout state reconciliation.
4. Broker-side bracket/OCO protection, partial fill management,
   unknown outcome idempotency, disconnection recovery.
5. Cross-firm antihedging enforcement and firm-specific 25K/50K/150K
   account restrictions verified before profile enablement.
6. A production emergency stop with real broker cancel/flatten
   attempts and verified confirmations.
7. Explicit authorization to enable live order routing.

Everything remains intentionally **simulation-only** until those gates.

## LucidFlex 25K starting profile

Profile dates and account-specific checkout choices must be
revalidated before any production use. Baseline: $1,250 evaluation
target, $1,000 end-of-day trailing max loss, 40% evaluation
consistency (50% optional configuration), five qualifying funded
profitable days, $500 minimum payout, $1,000 capped payout, 90%
trader split, funded EOD scaling 10→20 MNQ micros after threshold,
10 combined accounts / up to 5 funded.

Verified source references at design time:
- https://support.lucidtrading.com/en/articles/12945790-lucidflex-evaluation-account
- https://support.lucidtrading.com/en/articles/12945808-lucidflex-scaling-plan
- https://support.lucidtrading.com/en/articles/12945796-lucidflex-payouts

Risk bands for 25K/50K/150K remain editable research defaults.
More firms require review and compatibility checks. Synthetic
"SYNTHETIC-" provider profiles are fictional tests, not live approvals.

The 100% NET ROI benchmark is an aspiration, not a verified
forecast; strategy expectancy and account turnover remain unknown.
