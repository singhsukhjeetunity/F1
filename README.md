# F1 — MNQ Four-Model Portfolio & Futures Prop Manager

## What exists

- **MNQ Four-Model Portfolio:** original M1 automated strategy
  `NinjaTrader/Strategies/MNQFourModelPortfolio.cs` — **unchanged**.
- **Futures Prop Manager:** NinjaTrader-native three-tab AddOn.
  Accounts, Rotation, Settings. No external user dashboard.
- **Read-only account telemetry:** account names, NT8-reported cash,
  equity, realized/unrealized P&L, position/order counts and feed
  status. **Not** the firm's verified trailing drawdown threshold.
- **Neutral MNQ Four-Model Signal Publisher (NO ORDERS):**
  a separate NinjaScript strategy that publishes M1 model signals
  for the manager audit without sending orders or altering the
  original Four-Model strategy.
- **Shared engine:** configurable per-account firm/risk profiles,
  account priority, duplicate-signal protection, persistent account
  records, execution-state safeguards, synthetic simulation and tests.
- **Firm profiles:** 25K LucidFlex 40/50% consistency + DLL
  on/off combinations. Preliminary 50K and 150K templates remain
  UNVERIFIED; other firms can be registered in Settings as
  UNVERIFIED templates for tracking only.

## GUI-only installation on Windows VPS

1. Open the [latest successful CI run](https://github.com/singhsukhjeetunity/F1/actions/workflows/prop-rotation.yml)
   and download **PropRotation_NT8_Source_Install** under Artifacts.
2. Extract. Copy all **nine** `.cs` files in `AddOns/` to
   `Documents\NinjaTrader 8\bin\Custom\AddOns\`.
3. Copy `Strategies/MNQFourModelSignalOnly.cs` to
   `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
4. NinjaTrader → Control Center → New → NinjaScript Editor → F5.
5. After verifying zero errors, Control Center → New →
   **Futures Prop Manager**.

Read [full installation and account instructions](PropRotation/NinjaTrader/NT8_INSTALL.txt).
The installer is source files, not NinjaScript's packaged Import ZIP.
Actual NinjaTrader compilation has **not** yet been independently
verified. Windows CI uses NinjaTrader API shims.

## Add / remove accounts without editing F1 source

Add a supported broker connection in NinjaTrader **Connections**.
Select one or several account names under **Futures Prop Manager →
Accounts**, choose the appropriate firm/size/stage, and track them.
New registrations are **PAUSED**, cannot trade, and do not infer
firm permission from account names.

To remove, pause it, verify the broker has no positions or working
orders, click **Remove from manager**. Audit history is archived.
To stop seeing a provider account in NinjaTrader, disconnect its
connection if unused by others or consult the provider.

## Release boundary

**Not production-ready for prop trading.** No broker order submission,
protective bracket/OCO transmission, strategy-to-live routing or
broker-side emergency flattening is enabled in this build. The
Four-Model order-submitting strategy runs independently and is not
stopped by the manager STOP control.

The neutral publisher only audits live M1 setup signals; its
signal parity with the original order-submitting strategy must be
validated on actual NT8 data. A live adapter still requires
authoritative firm drawdown and checkout settings, account
reconciliation, broker-side execution protection, partial-fill/
disconnect recovery, NT8 compilation and Sim101 tests before
production deployment. No strategy profit factor or 100% ROI
outcome has been demonstrated by this project.

See [technical architecture](PropRotation/README.md).
