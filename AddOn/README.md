# AddOn — NinjaTrader 8

**Paste all nine `.cs` files** directly into:

`Documents\NinjaTrader 8\bin\Custom\AddOns\`

Copy the files themselves, **not** an extra nested `AddOn` folder. If upgrading from an older package, remove duplicate old `PropRotation_*.cs` definitions (including obsolete `PropRotation_Sim*.cs`) from `bin\Custom` first.

Then open **NinjaTrader → New → NinjaScript Editor → F5**. If there are no compilation errors, open **Control Center → New → Futures Prop Manager**.

The manager has **Accounts, Rotation, Settings** tabs. You can select multiple listed NinjaTrader accounts for tracking. This build reads account data and audits signals but **does not route live orders**, place stop/target orders or flatten broker positions. The STOP control does not stop independent strategies.
