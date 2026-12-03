# Futures Prop ROI — NinjaTrader 8

**Trading strategy:** `NinjaTrader/Strategies/MNQFourModelPortfolio.cs`
(UNCHANGED). The four deterministic MNQ M1 models are independent of
the prop account manager.

## Futures Prop Manager — INSIDE NinjaTrader

Open from **Control Center → New → Futures Prop Manager** after the
one-time GUI installation. One native NinjaTrader window contains
five tabs:

- **Accounts** — register simulated eval/funded accounts, view
  P&L/drawdown/risk/progress, pause/resume, close flat accounts.
- **Rotation** — test a synthetic signal, view its single-account
  assignment and prior reservations.
- **Risk** — configure normal/recovery minimums, firm-size caps,
  risk percentages, 1-trade/day defaults and reserves.
- **Simulation** — Monte Carlo scenarios and normalized signal CSV
  replays **within NinjaTrader**.
- **Settings** — simulator status and read-only connected account
  names (NOT broker reconciliation).

The engine remembers accounts, deduplicates signals, and starts
disarmed after a restart. A global stop blocks **new simulator
decisions only**, not broker orders.

### Install on your Windows VPS — no command prompt

1. In GitHub, open [the latest successful build](https://github.com/singhsukhjeetunity/F1/actions/workflows/prop-rotation.yml).
2. Under **Artifacts**, download `PropRotation_NT8_Source_Install`.
3. Extract the downloaded ZIP. In `AddOns`, select all **ten**
   source `.cs` files and copy them into:
   `Documents\NinjaTrader 8\bin\Custom\AddOns\`.
4. In NinjaTrader, open **New → NinjaScript Editor** and press **F5**
   to compile.
5. Open **Control Center → New → Futures Prop Manager**.

Read the package's `READ_ME_FIRST.txt` and
[NT8 installation guide](PropRotation/NinjaTrader/NT8_INSTALL.txt).

**Important:** The ZIP is a *source installer*, not an official
NinjaScript Tools → Import archive. The AddOn is not yet compiled
against actual NinjaTrader binaries; run the F5 check on your VPS.
A separate external Windows application is **not required**.

### Safety and release status

**SIMULATION ONLY.** There is no live signal adapter, broker routing,
protective OCO transmission, automated payouts, or broker emergency
flatten. Your Four-Model trading strategy remains unchanged and
continues to execute independently when enabled: the manager does
not intercept it. **Do not trade evaluation/funded accounts through
this prototype.**

[Architecture, rule engine and tests](PropRotation/README.md) ·
[Original Four-Model rules](docs/MNQ_FOUR_MODEL_PORTFOLIO.md)

Developer-only CI uses the same shared engine to build and test
synthetic simulations on Windows. Day-to-day users need only NT8.
