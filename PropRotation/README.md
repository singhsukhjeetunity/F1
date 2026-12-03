# Futures Prop Manager — Modular NinjaTrader 8 Integration

## Current scope — engineering validation (not live execution)

**Native NinjaTrader Control Center → New → Futures Prop Manager**
contains exactly three tabs: Accounts, Rotation, Settings. No web
service or separate desktop program is needed for user-facing work.

### Implemented

| Area | Code | Status |
| --- | --- | --- |
| Account registration, pause, archive, unique mapping | `Core/RotationEngine.cs` | CI-tested |
| Lucid 25K 40/50% consistency, DLL on/off variants | `Core/Models.cs` | Reference profiles |
| 50K/150K Lucid, custom firms | `Core/Models.cs`, AddOn Settings | Tracking-only; UNVERIFIED |
| Dynamic dollar risk / whole-contract sizing | `Core/RulesAndRisk.cs` | CI-tested simulation |
| One unique signal, one eligible account reservation | `Core/RotationEngine.cs` | CI-tested simulation |
| Cross-account unknown/hedging safety lock | `Core/RulesAndRisk.cs` | CI-tested |
| Persistent state/restart disarm/signal deduplication | `Core/Persistence.cs`, `Core/RotationEngine.cs` | CI-tested |
| Partial fills, OCO coverage, unknown execution ledger | `Core/ExecutionSafety.cs` | CI-tested state model, not broker-connected |
| Neutral in-process signal bus and audit | `Core/SignalBus.cs` | CI-tested |
| Read-only NinjaTrader cash/PnL/positions/orders/feed | `NinjaTrader/ReadOnlyAccountTelemetry.cs` | API-shim compile only |
| No-order M1 Four-Model signal publisher | `NinjaTrader/MNQFourModelSignalOnly.cs` | API-shim compile only |
| Three-tab GUI and account registration | `NinjaTrader/PropRotationManagerAddOn.cs` | API-shim compile only |
| Monte Carlo, normalized historical signals, risk sweeps | `Simulation/` | Developer-only CI, not operator tabs |

### Safety boundaries

- The original `NinjaTrader/Strategies/MNQFourModelPortfolio.cs`
  remains BYTE-FOR-BYTE unchanged.
- The **signal publisher is a separate NinjaScript strategy**. It
  uses the same model conditions and stop formulas but does not
  trade, does not require a broker account and only emits real-time
  completed-bar candidate signals into the manager audit.
- No live order submission, cancellation, flattening, account
  cloning, auto-purchasing or payout requests are enabled.
- NinjaTrader-reported balances and P&L are read-only
  observations; these are NOT the firm's authoritative trailing
  drawdown floor or payout/consistency status.
- The AddOn's global STOP currently stops only the manager's own
  new routing; it does not disable a separately running NT8 strategy.
- Unreconciled or missing account status blocks routing.
- Unverified firm profiles cannot receive allocated signals.

### Install

[One-time GUI-only installation and account workflows](NinjaTrader/NT8_INSTALL.txt).
GitHub Actions publishes `PropRotation_NT8_Source_Install` with
nine AddOn .cs files plus one signal-only Strategy .cs file.
No one needs command prompt for the UI. The files are **source code,
not an importable NinjaScript archive**, and must be compiled
inside the actual NinjaTrader installation via F5.

### LucidFlex baseline — official documentation checked December 3, 2026

- [25K/50K/150K evaluation sizes and MLL](https://support.lucidtrading.com/en/articles/12945790-lucidflex-evaluation-account)
- [Four checkout variants](https://support.lucidtrading.com/en/articles/16226050-lucidflex-customization)
- [Funded scaling tiers, updated end-of-session](https://support.lucidtrading.com/en/articles/12945808-lucidflex-scaling-plan)
- [Payouts](https://support.lucidtrading.com/en/articles/12945796-lucidflex-payouts)
- [10 aggregate account / five funded limits](https://support.lucidtrading.com/en/articles/11404617-maximum-number-of-accounts)
- [Permitted trading times](https://support.lucidtrading.com/en/articles/11404729-allowed-trading-times)

Per-account purchased settings are immutable. No live trading may
infer DLL on/off, 40/50% consistency, firm day/buffer, or funding
status from an account's nominal size or NinjaTrader cash number.
Larger funded accounts have MULTIPLE scaling tiers; existing
two-tier generic model is insufficient, hence unverified templates.

### Remaining prerequisites to call it production-ready

1. Compile the source against the **actual installed NinjaTrader 8**
   SDK, not CI test shims; correct any version-dependent API usage.
2. Qualify a strategy-neutral signal adapter in realtime Sim101,
   comparing timestamps and signals to the trading strategy. No
   double-entry or look-ahead.
3. Implement a real Tradovate/NT8 account execution gateway for
   single-account market entries and server-side stop/target OCO,
   including partial fills, rejected orders and disconnects.
4. Obtain authoritative firm status and actual max-loss floor,
   daily limit, purchase configuration, trading/news restrictions,
   payout status and scaling tiers for every account/firm.
5. Reconcile EVERY account, order and position before resuming,
   and implement broker-side verified emergency cancel/flatten.
6. Complete fault-injection, crash/restart, data-staleness,
   duplicate-execution and cross-account hedging tests.
7. Only after explicit operator authorization: controlled
   Sim101 → evaluation → funded rollout. No guaranteed 100% ROI.

The latest GitHub Windows CI covers the independent .NET Framework
core, signal routing simulation, neutral bus, read-only WPF syntax
with NinjaTrader API *stubs*, historical CSV replay and synthetic
5/25-account stress scenarios. A green CI run does not substitute
for real NT8/Tradovate integration testing.

**This repository cannot currently trade prop accounts through
Futures Prop Manager.** That would be a false production claim.
