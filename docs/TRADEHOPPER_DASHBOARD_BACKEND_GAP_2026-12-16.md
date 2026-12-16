# F1 / TradeHopper dashboard & backend gap assessment — 2026-12-16

## Scope and authority
This review compares publicly described TradeHopper controls with F1 source on main. Public marketing claims are not independently validated broker behavior. **F1 remains LOCAL SIM only.** No live/evaluation/prop order adapter is implemented or enabled.

## Implemented on main
- A read-only **Dashboard** as the default first tab. Four compact status panels: managed account inventory, account reconciliation/review blockers, execution state and unresolved reservations, and pass/payout milestones.
- Dashboard navigation links retain the full Accounts, Add Accounts, Strategy, Activity, ROI Tracker, Risk and Templates tabs. Top-level Start/Stop/Emergency Flatten SIM remain visible.
- Existing rotation priorities, dynamic risk/contract sizing, one trade per account per day, account health grid, firm templates, ROI, watchdog and broker safety paths unchanged.

## Existing backend mechanisms confirmed in source (not newly implemented)
- Durable reservations and duplicate-signal/day controls: RotationEngine.
- Fail-closed order lifecycle, fill-ID deduplication and coverage tracking: ExecutionSafety.
- Native LOCAL SIM order/position/OCO inspection and strict adoption: SimBrokerExecutor.
- Transient feed outage handling while already-protected positions remain monitored: PropRotationWatchdog.
- Unknown/manual/foreign order exclusion and strict bracket matching: SimBrokerExecutor.
- Reviewed cash adjustments and payout-related risk floor preservation: RotationEngine and ROI ledger.
- Passed/failed/account retirement, removal and re-add restrictions: RotationEngine and manager UI.
- These safeguards are not evidence of live prop compatibility; read AddOn/README.md and run native NT8 SIM acceptance.

## Not implemented / intentionally outside this change
1. **Live or prop-firm routing:** There is no validated live broker execution adapter, provider permissions, OCO ownership and payout API. No simulated adapter should silently be treated as an eval adapter.
2. **Automatic provider-authenticated payout and pass status:** NinjaTrader balances cannot certify firm policy or transfer receipts. Remain manual review and fail-closed.
3. **Cloud-hosted independent broker execution:** Requires new infrastructure, credentials, uptime services, persistence and a separate trust boundary, inconsistent with current NT8-only deployment. Not necessary for current SIM milestone.
4. **Blind automatic bracket replacement or liquidation after a disconnect:** Unsafe without authoritative broker inventory; F1 intentionally avoids speculative writes.
5. **Exact authenticated TradeHopper UI replication:** Only public imagery is available. The new overview is a functional F1-specific interpretation, not an authenticated UI clone.
6. **End-to-end verified runtime:** GitHub edit cannot establish NT8 native compilation, real broker transport, VPS restart behavior, actual OCO protection or multi-day SIM stability.

## Pending acceptance (block prop-eval deployment)
- Compile NinjaScript in NT8; ensure no UI sizing/scrolling regression on the dashboard.
- SIM with 10 accounts over multiple sessions: one trade/account/day, priority allocation, pass/pause and payout adjustment.
- Interrupt feed during live protected SIM exposure; verify original OCO, no duplicated order and deterministic rearm.
- Crash NT8 with an open protected SIM trade, reconnect, reconcile original broker position/orders; verify no false flat and no duplicate entry.
- Late partial fill, broken/missing bracket, foreign/manual order, stale/disconnected snapshot, unexpected cash credit/debit, withdrawal near drawdown floor.
- Scheduled cutoff and next-day reset; inspect first hard-stop reason.
- Verify account archive/re-add and persistence through process restart.

**Release gate:** Do not switch to evaluation/prop accounts until a separately reviewed execution adapter exists, deterministic automated tests pass, and native NT8 SIM acceptance evidence is retained.
