# AddOn — NinjaTrader 8

Copy the **12 `.cs` files** into:

`Documents\NinjaTrader 8\bin\Custom\AddOns\`

Copy the files themselves, not the folder. Remove old duplicate
`PropRotation_*.cs` sources first. Compile in **NinjaScript Editor → F5**.

## Quick setup — local SIM rotation

1. Open **New → Futures Prop Manager → Accounts**.
2. Choose a **Firm**, a readable **Saved template**, and **Evaluation/Funded**.
3. Click **Select all local SIM accounts**, then
   **Add selected accounts / approve eligible SIMs**.
4. Open **Rotation**, choose **MNQ Four-Model (1-minute)**,
   and enter the exact active MNQ contract (e.g. `MNQ 03-27`).
5. Click **START OPERATION**. This starts a manager-owned MNQ 1-minute
   ETH BarsRequest feed and arms eligible LOCAL SIM accounts. **No
   chart or separate strategy needs to be opened.** The feed uses
   historic candles only for indicator warm-up; only newly completed
   realtime candles can trigger SIM rotation.

Keep the old `MNQFourModelSignalOnly` chart publisher DISABLED when
using managed mode. The manager blocks external chart signals while
its own source is active. Existing trades continue to have their
stop/target orders managed after **STOP NEW ENTRIES**. A restart does
**not** auto-start or auto-arm.

New registrations keep their chosen saved template. Reuse the same
template for any number of accounts within the manager's configured
capacity. No copying rules for every account, command prompt, or
source-code editing. **Arming remains an explicit safety step.**

The catalog includes **Lucid** (Flex and Pro), **Apex** (EOD and
Intraday), **Tradeify** (Growth and Select), **Topstep** (Combine),
**MyFundedFutures** (Rapid, Builder and Pro), and **TradeDay** (Quick
Pay and Fast Pass). Available sizes and important options appear in the
Saved template dropdown. Each selection shows the evaluation target,
max loss, drawdown type, consistency and contract limit. The catalog
is built into the AddOn; only selected profiles are saved to the
high-frequency account state file.

**Important:** Non-Lucid preset plans are currently
**[TRACK ONLY]**. They include reference evaluation figures from
official provider documentation, but funded drawdown, dynamic scaling,
DLL variants, purchased-plan rules, payouts and automation permissions
are not fully verified by the execution engine. They **cannot receive
orders**. The existing LucidFlex 25K SIM profiles remain the only
built-in SIM-eligible family. No real or prop-account broker execution
is enabled.

To pause an account, select its row and click **Pause selected**.
To restore an eligible local SIM, click **Approve / resume selected SIM**.
To archive a flat account, use **Remove selected**. This keeps its audit
history; the broker account remains in NinjaTrader.

The **Rotation** tab shows signals, assignments and completed trade
status. **Settings → Advanced** contains less frequently needed risk
limits and custom tracking-only templates.

**STOP NEW SIM ROUTES** blocks new entries; **STOP + FLATTEN LOCAL
SIM** additionally requests liquidation of managed local SIM positions.
After a stop, click **Reset STOP (disarmed)**, then arm explicitly.

Windows CI uses API shims, not actual NinjaTrader binaries. All
user-side NinjaScript compilation and Sim101 order/fill testing must
still occur on your VPS. Keep real and prop brokerage connections
disconnected during SIM tests.

## Chartless source validation

The AddOn's `PropRotation_HeadlessSignalHost.cs` is a **new**
managed implementation of Four-Model indicator arithmetic over
`BarsRequest` 1-minute ETH candles. NinjaTrader does not allow
`BarsRequest` to feed ordinary strategy indicators. **Before relying
on it, compare signal timestamps/directions and stop/target points
with the existing `MNQFourModelSignalOnly` on the same MNQ contract
in the user's installed NT8.** Windows mock CI is not a parity test.
Until proven, use LOCAL SIM only. NinjaTrader's time zone must be
Eastern to match the original strategy. Explicitly select the
correct active contract again at expiry rollover; auto-roll is
intentionally disabled to prevent contract mistakes.
