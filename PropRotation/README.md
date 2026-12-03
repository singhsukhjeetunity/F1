# Futures Prop Manager — native NinjaTrader AddOn

## Primary operator interface

**Control Center → New → Futures Prop Manager**

Only three native tabs: **Accounts / Rotation / Settings**.
The external WPF desktop app has been removed. Historical/Monte Carlo
simulator files are retained as **developer-only regression tools**,
not packaged for the daily-use AddOn.

## Components

| File | Purpose |
|---|---|
| `Core/Models.cs` | Account, firm, signal and state models |
| `Core/RulesAndRisk.cs` | Firm eligibility, dollar risk and queue classification |
| `Core/RotationEngine.cs` | Priority, atomic reservation, lifecycle and de-duplication |
| `Core/Persistence.cs` | Fail-closed XML persistence and process lock |
| `Core/Ports.cs` | Disabled broker execution / signal interfaces |
| `NinjaTrader/PropRotationManagerAddOn.cs` | Native three-tab account manager |
| `Simulation/` | Offline engineering simulation, CSV replay and safety tests |
| `.github/workflows/prop-rotation.yml` | CI, shim typecheck and 6-file GUI installer |

Only **six C# sources** (five Core files and the AddOn) are in
the user installation artifact; no simulator C# is installed by the
new procedure. No normal-use command prompt is required.

## Account registration and removal

**Adding:** First create/connect a supported broker/Tradovate prop
connection from NinjaTrader Control Center → Connections. Under
Control Center → Accounts, confirm that your intended accounts
appear. Open Futures Prop Manager → Accounts. Select one or more
accounts with Ctrl/Shift, choose a reviewed firm profile and stage,
click **Track selected NT accounts**. The AddOn uses
connection name + account name as the mapping key to avoid silent
duplicates between providers. All new registrations are **PAUSED**,
have zero authorized contracts, and have **UNVERIFIED** broker
balances/drawdown because no live reconciliation adapter exists.

**Removing:** Pause a mapped account, confirm no positions/orders/
reservations, then click **Remove from manager**. It is archived in
local state (audit history retained) and no longer participates in
account selection. The broker account remains under NinjaTrader's
Control Center. Disconnect a shared broker connection only if
other accounts do not need it; hiding a provider-owned live account
from NinjaTrader may require provider assistance.

Re-adding an archived account creates a new paused local mapping
while preserving the previous record. One nonclosed mapping per
connection/account key is enforced.

## Configuration and state

Risk fractions, daily trade count and 25K risk bands can be changed
through **Settings** without editing source code. The current
LucidFlex 25K research profile is the only built-in reviewed firm
profile. Adding 50K/150K or other firms as production trading profiles
requires verified rules and a safe profile-editing interface;
experimental 50K/150K risk bands alone do not authorize routing.

State: `%LOCALAPPDATA%\NinjaTrader 8\FuturesPropManager\account-state.xml`.
State is locked against two concurrent writers; broker confirmation
expires on restart and no live routing is armed.

## What works and what is blocked

Built/tested with developer GitHub Windows CI: shared .NET Framework
4.8 core, account management and rotation simulations, duplicate
reservation protection, per-account risk classification, synthetic
5- and 25-account smoke runs, and WPF GUI C# syntax against **NT8 API
shims**. The AddOn still needs compilation against actual NT8
assemblies on the VPS and a full Sim101 integration test.

**No live routing has been implemented.** The manager does not
subscribe to real Four-Model signals; does not manage Tradovate
positions, partial fills, stop/target OCO orders, prop account
firm status, withdrawals or emergency broker flattening. Its STOP
switch only stops its own future routing, NOT unrelated NinjaTrader
strategies. Broker account names are visible read-only.

The current Four-Model trading strategy has been preserved unchanged.
A production signal-adapter and broker gateway must be verified in
NT8 and Sim101 before the manager can control any real account.
100% net ROI remains a business target, not a tested claim.

[GUI installation and exact operating steps](NinjaTrader/NT8_INSTALL.txt) ·
[Normalized signal data for engineering testing](Simulation/CSV_FORMAT.md)
