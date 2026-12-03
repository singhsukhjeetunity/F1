# Futures Prop ROI — NinjaTrader 8

The repository contains one trading strategy,
`NinjaTrader/Strategies/MNQFourModelPortfolio.cs`, and the
**Futures Prop Manager** AddOn under `PropRotation/`.

## The intended user interface

NinjaTrader **Control Center → New → Futures Prop Manager**

Exactly **three tabs**:

- **Accounts:** discover accounts already listed in NinjaTrader,
  select one or several, assign reviewed firm/size profile and stage,
  register as PAUSED, pause/resume tracking, archive a flat account
  from the local registry.
- **Rotation:** read-only reservations and routing audit; the actual
  strategy signal and broker execution adapter are NOT connected yet.
- **Settings:** configurable experimental risk fractions, thresholds,
  stage caps, daily trade limit and stop status.

No separate desktop dashboard, webpage or command prompt for normal
manager use. The simulation code remains in `PropRotation/Simulation/`
for engineering regression testing only. **No Simulation tab**.

## One-time installation (GUI-only)

1. Open the latest **successful**
   [GitHub Actions run](https://github.com/singhsukhjeetunity/F1/actions/workflows/prop-rotation.yml).
2. Download artifact `PropRotation_NT8_Source_Install`.
3. Extract it; copy the **six** `.cs` files in its `AddOns`
   directory into `Documents\NinjaTrader 8\bin\Custom\AddOns\`.
4. In NinjaTrader select **New → NinjaScript Editor**, then F5.
5. If there are zero errors, select
   **Control Center → New → Futures Prop Manager**.

If previously installed the 10-file edition, remove its four
`PropRotation_Sim*.cs`/other old simulation C# files as specified in
the installer guide. Avoid duplicate C# class definitions.

See [detailed install and account steps](PropRotation/NinjaTrader/NT8_INSTALL.txt).

## Adding/removing an account — no code changes

To add a prop account, first configure/connect its supported provider in
NinjaTrader **Control Center → Connections → configure**. Ensure it
appears in Control Center's **Accounts** tab. In the manager's
**Accounts** tab, select one or several accounts, choose the firm and
evaluation/funded status, then click **Track selected NT accounts**.
All new mappings start paused and unreconciled.

To remove an account from rotation, **Pause** it and click
**Remove from manager**. That archives the local mapping without
removing the brokerage account or its audit history. Disconnect
unneeded connections under NinjaTrader Connections; broker-owned
accounts may require provider action to disappear from NinjaTrader.

You do **not** add or delete strategy source files or GitHub branches
as accounts change. The deleted original F1 Opening Candle strategy is
not in this repository's current branch.

## Safety / actual readiness

This is currently an **account registration and configuration
prototype**. It does NOT execute orders, read authoritative prop-firm
equity/drawdown, route actual strategy signals, protect broker
positions, or cancel/flatten broker orders. The Four-Model trading
strategy is unchanged and still submits its own trades independently.
**STOP NEW ROUTING does not stop that strategy.**

GitHub CI validates shared-core and WPF/NT8-shim compilation only.
Real NinjaTrader 8 installation/compile, Sim101 integration and
firm/provider validation remain mandatory before any live operation.
The 100% net ROI goal is unverified.
