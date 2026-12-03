# AddOn — NinjaTrader 8

Copy the **11 `.cs` files** in this folder into:

`Documents\NinjaTrader 8\bin\Custom\AddOns\`

Copy the files, **not** the containing folder. Remove older duplicate
`PropRotation_*.cs` sources first; never copy developer files from
`PropRotation/`. Compile with **NinjaScript Editor → F5**.

## LOCAL SIM rotation test

1. In NinjaTrader **Control Center → Accounts**, create **local** SIM
   accounts (Sim101, Sim102, …). Reset each cash balance to the
   selected virtual firm size (e.g. $25,000). Use dedicated flat accounts.
2. Connect **Simulated Data Feed** for market data. Local accounts
   must have NinjaTrader's **Simulator account provider**, regardless
   of the data feed's reported connection mode. Disconnect real brokers.
3. **New → Futures Prop Manager → Accounts**: select the SIM accounts;
   choose their firm/size and stage; click **Track selected NT accounts**.
4. Select each registered account and click **Approve selected LOCAL SIM**.
5. Click **ARM LOCAL SIM ROUTING**. This does not survive a restart.
6. Enable the separate **MNQ Four-Model Signal Publisher (NO ORDERS)**
   on an **MNQ 1-minute ETH** chart with NinjaTrader timezone **Eastern**.
7. Watch **Rotation** for signal assignments, **Accounts** for balances,
   and NinjaTrader's **Orders/Executions/Positions** tabs for actual
   simulated orders and OCO stop/target pairs.

**STOP NEW SIM ROUTES** halts new entries but retains open brackets.
**STOP + FLATTEN LOCAL SIM** requests broker-side SIM liquidation.
Verify the actual SIM order/position state after either operation.

Never enable the original order-submitting portfolio concurrently on
these dedicated SIM accounts. The manager does not control that strategy.

**Status:** Windows CI uses NinjaTrader API shims, not your installed
NT8 binaries. F5 compilation and real NinjaTrader Sim101 testing on your
VPS have not yet been verified. This build has NO live/prop execution.
A disconnected feed, uncertain order/fill or restart blocks new routing.
