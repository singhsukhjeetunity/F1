# F1 — NinjaTrader Futures Prop ROI

## Minimal installation

| Folder | Copy C# files to |
| --- | --- |
| [Strategy](Strategy/) | `Documents\NinjaTrader 8\bin\Custom\Strategies\` |
| [AddOn](AddOn/) | `Documents\NinjaTrader 8\bin\Custom\AddOns\` |

Each folder has **one short README**. The GitHub Actions artifact
`PropRotation_NT8_Source_Install` includes the same two folders.

After copying, open **NinjaTrader → New → NinjaScript Editor → F5**,
then **Control Center → New → Futures Prop Manager**.

## What it does

- Three tabs: **Accounts / Rotation / Settings**.
- Select, approve and rotate across multiple **local NinjaTrader SIM**
  accounts using the separate signal-only Four-Model strategy.
- Dynamic risk sizing, one trade per account/day, one account per signal.
- Market entry on the chosen local SIM account; fill-triggered OCO
  stop and target orders; protective order and settlement tracking.
- Restart disarm, signal dedupe, unknown-order halt, local SIM
  stop/flatten controls.
- Core tests and offline simulations remain developer-only in
  `PropRotation/`—do not copy that folder into NinjaTrader.
- The original Four-Model order-submitting strategy is unchanged,
  independent and NOT managed by the rotation engine.

**SIM ONLY.** Execution requires account name beginning `Sim`,
NinjaTrader **Account.Provider == Provider.Simulator**, explicit approval
and explicit arming. This is a local paper-trading test implementation,
not a Tradovate/prop-firm execution product. NT8 real-environment F5
and end-to-end simulated fills are **still to be verified on the VPS**;
Windows CI tests use API stubs. Disconnect live providers during tests.
No verified strategy PF or ROI is claimed.
