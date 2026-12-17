## Milestone: read-only NT8 account discovery and bulk setup (2026-12-16)

**External account observation:** Add Accounts now labels each NT8-listed
non-SIM account as data unavailable, flat, open position, working order or
unknown order. The summary counts observed external accounts and those with
position/order exposure. These labels come only from the connected NinjaTrader
account snapshot; they do not identify a prop firm, verify its rules, confirm
protective brackets, register an account or permit external execution. Accounts
appear automatically after their NT8 connection is added; there is no separate
F1 credential form or provider API integration in this phase.

**Operator path:** Log in to your trading connections inside NinjaTrader. Open **F1 Manager → Add Accounts**. The account directory discovers NinjaTrader-listed accounts without separate eval credentials or an API picker. Select **Connection** (or All connections), choose a firm, saved plan and Evaluation/Funded stage, select any number of untracked accounts, and press **Add Selected (Disabled)**.

- Connections only identify the account source. Each tracked account stores its own broker account key, firm/plan profile ID and stage in the existing durable engine state; firm rules do not come from connection names.
- Grouped connection headings and a connection filter make accounts from two or more logins manageable. Unlisted persisted accounts remain visible as disconnected, not deleted.
- Account registration always sets **Paused**, disables manual routing, clears broker reconciliation, sets micro capacity to zero and **never approves a SIM executor or transmits a prop order**. Start Trading remains blocked for real/eval providers. Previously tracked account profile/stage/activation are not overwritten by bulk onboarding.
- When provider data cannot authenticate prop-firm drawdown, evaluation passing, payout completion or withdrawals, status stays unverified. Broker cash/equity is shown only when the snapshot is readable.
- Same account display name on separate connections remains separate; renaming a non-SIM connection is not presumed to be the same provider account without explicit evidence. Persisted identity survives ordinary reconnect/restart if the NT8 connection/account key remains unchanged.
- Test fixtures cover two accounts on one connection and two accounts on another, bulk stage selection, disabled-by-default registration, duplicate discovery prevention, no external orders, and state-store reopen. This test suite uses NT8 API shims and **is not live broker acceptance**.

**VPS check:** Connect two NinjaTrader logins, open **Add Accounts**, choose each connection in the filter, select its accounts, assign firm/plan/stage, and click **Add Selected (Disabled)**. Restart NinjaTrader and confirm all accounts remain tracked/Paused with no new orders in Control Center → Orders.

## TradeHopper-inspired F1 interface (2026-12-16)

The entire manager presentation has been reorganized, not merely augmented with a new tab. A dark left navigation rail and compact operations header replace the previous large horizontal tabs. Primary destinations are **Dashboard, Accounts, Add Accounts, Strategies, Trades & Activity, Performance, Risk & Sizing, Firm Templates**.

Dashboard now includes F1's read-only verified local-SIM daily cash P&L, account/health/milestone cards, an account-rotation table, strategy/risk summary and recent-trade table. It never invents open P&L, claims broker-confirmed prop-firm milestones, or changes signal routing. The header retains the operator's Start, Stop and emergency SIM flatten controls.

Design reference: only TradeHopper's publicly illustrated marketing interface; this is NOT a pixel-exact reproduction of any authenticated product. Account lists, firm-template editing, account retirement, ROI views and safety log remain functional, even when they are not part of the public TradeHopper illustration.

**Acceptance:** Compile in native NinjaTrader 8, open every navigation destination, verify Dashboard data refreshes, Accounts and Add Accounts column layouts/selection persist, test at 1060px and 1440px widths, and run feed-interruption/open-position safety checks before further SIM use. CI WPF stubs are not a native runtime acceptance test.

# AddOn — NinjaTrader 8

Copy **all `.cs` files** from `AddOn` into:

`Documents\NinjaTrader 8\bin\Custom\AddOns\`

Copy the files themselves, not the folder. Remove old duplicate
`PropRotation_*.cs` sources first. Compile in **NinjaScript Editor → F5**.

## Quick setup — local SIM rotation

1. Open **New → F1 Manager → Add Accounts**.
2. Choose a **Firm**, a **Saved template**, and **Evaluation/Funded**.
3. Choose **Connection** (or All connections), search the scrollable directory
   or click **Select untracked (view)**, and use **Ctrl/Shift** to select
   accounts. Click **Add Selected (Disabled)**. New accounts remain paused
   and cannot submit orders.
4. Use the **Accounts** tab to review and, only after broker-flat verification,
   explicitly resume eligible LOCAL SIM accounts. Open **Strategies**
   and choose **MNQ Four-Model (1-minute)**.
   The manager displays the active contract automatically, using
   NinjaTrader's `GetNextExpiry` rollover calendar.
5. Click the large **Start Trading** button at the top. That single
   action safely checks and arms eligible LOCAL SIM accounts and
   starts a chartless MNQ one-minute ETH BarsRequest feed. **No
   manual expiry, chart or standalone strategy is required.**
   Only fresh completed real-time candles generate signals.

**Stop Trading** stops new entries. **Emergency Flatten SIM**
requests closure of manager-held positions and brackets. Old
technical Arm/Disarm controls are no longer exposed in the main
interface. After a deliberate STOP, Start Trading handles safe
rearming but still refuses unknown positions or open orders.

**Old Uncertain reservations:** if old trades are blocking a new
day, Start Trading prompts once to perform strict, connected local
SIM flat/zero-working-order recovery. It is NOT historical trade
reconstruction: NT8 does not expose prior-session executions via
the AddOn. Historical trades are marked `RecoveredFlat`, their
trade-level P&L remains **unverified**, and no completed trades or
payouts are credited. Existing account cash is synced from NT8.
If any account is not safely verified flat, the operation refuses
to start; never delete the saved state file to bypass this check.

Keep the old `MNQFourModelSignalOnly` chart publisher DISABLED when
using managed mode. The manager blocks external chart signals while
its own source is active. Existing trades continue to have their
stop/target orders managed after **STOP NEW ENTRIES**. See the watchdog
section for current restart and hard-stop behavior.

New registrations keep their chosen saved template. Reuse the same
template for any number of accounts within the firm template's limits.
No copying rules for every account, command prompt, or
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
official provider documentation, but funded drawdown, scaling, DLL,
payout and automation permissions are not verified. They cannot route
by default. A user may explicitly consent to run one on a connected
LOCAL NinjaTrader SIM account only (flat account, matching starting
cash, conservative 10-MNQ-micro cap). Reference-mode trades are never
proof of actual firm permissions or payable profit. No real or prop
broker execution is enabled.

### Scalable Add Accounts directory

**Add Accounts** is a dedicated searchable NinjaTrader account directory,
separate from the managed **Accounts** tab. It displays every broker-listed
account plus any currently tracked account temporarily missing from NT8:
**NT8 Account**, **Added?** (YES / NO / REMOVED), **F1 Status**
(Active / Paused / Passed / Failed / Payout Ready), **Stage**,
**Firm / Template**, **Connection**, **Provider**, **Cash**, **Equity**,
**Positions**, **Orders**, and **Details / Next step**. Statuses are color-coded.
Summary counts distinguish added, not added and previously removed accounts.

The table has a **fixed-height vertical scrollbar**, horizontal scrolling,
row virtualization, and preserved scroll/selection across routine five-second
broker refreshes. Use **Connection**, **Search** and **Not added only** to
reduce large lists. **Select untracked (view)** selects only visible accounts
that have not been registered. **Add Selected (Disabled)** registers them as
paused, without approving a SIM executor. A PASSED/FAILED account is not
reopened as an evaluation. New registrations use the chosen firm template
and stage; existing accounts retain their saved settings.
No entry, exit, order, risk or strategy logic changes.

**Native NT8 acceptance:** create many Sim### accounts, scroll the directory
using the mouse wheel and scrollbar, filter for a name, verify YES/NO/REMOVED,
bulk-select and add, verify managed accounts appear on Accounts, then confirm
the position/order and connection fields update without losing scroll position.

To pause an account, select its row and click **Pause**.
To restore an eligible local SIM, click **Resume Selected**.
To archive one or multiple accounts, select rows in the **Accounts** grid
(**Ctrl+click** or **Shift+click** for several), then choose **Remove Selected**.
A PASSED, FAILED, PAYOUT READY, or safely flat ACTIVE account can be archived
**without manually pausing it**. F1 checks all selected accounts and asks for
**one confirmation**; if any account has an open position, working order,
unresolved trade reservation, reserved risk, or unavailable broker snapshot,
**none** are removed. Resolve the named problem before retrying and never
cancel live protective orders just to remove an account. This hides the
accounts from active F1 rotation but preserves their account and trade
history, pass/payout and ROI statistics; NinjaTrader broker accounts remain.

The **Rotation** tab shows signals, assignments and completed trade
status. **Settings → Advanced** contains less frequently needed risk
limits and custom tracking-only templates.

The primary controls are **Start Trading**, **Stop Trading**, and
**Emergency Flatten SIM**. The latter is a safety operation, not a
normal daily stop. No manual arming or disarming is needed during
routine SIM use.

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
Eastern to match the original strategy. The manager uses NinjaTrader's
own rollover calendar to select the current expiry and can restart
the feed at rollover while no trades are open. If contract metadata
is missing it stops rather than guessing.

## Risk by account size

Settings → Advanced → **Risk profile account size** shows 25K, 50K,
100K and 150K bands (and any existing/custom sizes). Select one to
load its own parameters, edit, and click **Save risk profile**.
Editing 50K never overwrites 25K. Older saved state files gain missing
standard risk bands without losing customized values. The live/prop
order block is unchanged.

## Cleaner screens

Tabs: **Accounts / Strategy / Activity / Risk / Templates**. Plain
non-numbered WPF tabs avoid NinjaTrader's unwanted tab-header suffixes.
Every tab uses an independent vertical and horizontal ScrollViewer.
Activity has compact readable trade/signal columns; audit data remains
stored unchanged. **Risk** shows the selected plan size as $25K/$50K/etc,
with one-size-at-a-time limits. Advanced settings are collapsed. Custom
firm entry and diagnostics live on **Templates**, also collapsed.

**MNQ discovery fix:** the previous bare \`Instrument.GetInstrument("MNQ")\`
lookup can fail on a real NT8 AddOn. The new host probes installed
quarterly contracts (e.g. \`MNQ 12-26\` and \`MNQ DEC26\`) to obtain the
master instrument, then calls \`GetNextExpiry\` and validates the chosen
active contract. If no valid installed contract is found, Start Trading
refuses orders instead of guessing.

## Updating and testing firm templates

On **Templates**, choose any built-in or saved template. Edit its loss,
evaluation target, contracts, consistency, account limits, or advanced
payout/scaling rules. **Save Edited Copy** creates a separate persistent
tracking-only profile; the original and existing account assignments
remain unchanged. To use it for a new SIM, go to **Accounts**, select
the saved edited template, select the paused never-traded SIM account,
then click **Apply Template** (broker-flat and matching cash required).

For a built-in reference plan such as **Lucid Flex 50K**, a new local
Sim103 initially stays Paused/Tracking-only. Select its row and click
**Resume Selected**. A specific **LOCAL SIM TEST** confirmation allows
reference-assumption simulation with a conservative **10-MNQ-micro cap**
provided its connected NinjaTrader Simulator account is flat and its
cash matches the plan size. This never marks a prop firm's real rules,
payouts or automation policy as verified. Unverified reference accounts
do **not** credit official payout milestones or funded withdrawable
balances. Real and prop broker execution stays blocked.

Selected tab labels use an owned high-contrast WPF header template so
the NinjaTrader skin cannot make the selected title invisible.

## Royal-purple interface and rule reviews (December 2026)

The native manager uses a **royal-purple** theme with per-account health
indicators: **green** means the local SIM is connected, rule-reviewed
and ready; **amber** means a restriction applies (paused, scaling tier,
daily trade cap, stale or incomplete rule review); **red** means broker
state is invalid, the account failed, or the required broker adapter
is not available. Hover over the dot or read **Reason**.

**Templates → Verify rules • operator checklist** lets you open the
official documentation, record its version/date and review notes, and
check eight categories covering drawdown/DLL, consistency, contracts,
news, payouts, automation and the account provider. The review is
versioned, bound to the specific saved template, and expires after
30 days. It is **manual operator evidence**, NOT automatic provider
certification. Editing and saving a template copy clears earlier
verification; the original and existing account assignments remain
unchanged.

Once current evidence exists, a consented **LOCAL SIM reference** can
use the template's defined contract tiers rather than the conservative
10-micro fallback. Funded sizing changes only at completed trading-day
boundaries, not intraday. The published 2026 LucidFlex 50K example is
20 → 30 → 40 MNQ at $0 / $1,000 / $2,000 funded profits. Plans with
more tiers use the editable `profit:micros` entries under Templates
(e.g. `0:20,1000:30,2000:40`).

**Evaluation/prop brokerage execution remains disabled**. The generic
NinjaTrader Account interface does not itself establish authoritative
firm risk-floor, provider order permissions, daily lockouts or full
cross-account restrictions. Those need a validated broker/provider
adapter, provider-specific risk snapshots, connected account testing
and execution/OCO reconciliation before any external broker account can
be enabled. No manual review checkbox may bypass this safeguard.

Official Lucid reference articles:
- Evaluation: https://support.lucidtrading.com/en/articles/12945790-lucidflex-evaluation-account
- Funded scaling: https://support.lucidtrading.com/en/articles/12945808-lucidflex-scaling-plan
- Funded payouts: https://support.lucidtrading.com/en/articles/12945796-lucidflex-payouts
- Drawdown: https://support.lucidtrading.com/en/articles/12945815-lucidflex-drawdown

### Local SIM balance baseline

New, never-traded local SIM accounts no longer need cash equal to the selected firm template's nominal size. On first reconciliation F1 Manager uses the actual NinjaTrader cash balance as the SIM P&L baseline. Template max-loss settings remain in force and historical traded accounts are not automatically rebased. Broker connection and order exposure safeguards remain in place.

### Account setup without verification

F1 Manager no longer asks to review URLs, verify a firm, or consent to test reference assumptions. Register a local NinjaTrader SIM account with a saved template, then approve it (or allow automatic approval when connected and flat). The manager uses saved template settings for SIM limits, trade progression and risk. This does **not** enable real/prop order routing, which remains unimplemented. Broker connectivity, exposure, protective orders and drawdown checks still apply.

### Status colors and responsive layout

Green means an armed LOCAL SIM account can accept a new trade. Orange means active trading is managing a position/order or another operational alert exists. Red means no new trade can be routed (for example, stopped, disconnected, paused, daily cap reached, or risk limit breached). A valid funded scaling cap is not compared with the evaluation cap for display purposes. The header uses the same colors and accounts/activity grids use proportional widths with no horizontal scrollbar. The manager still enforces actual funded contract caps at order sizing.

### Manager-wide account capacity

F1 Manager has **no global account-count cap**. The legacy `MaxAccountsAcrossFirms` field is retained only for compatibility with saved account-state XML; its previous value (25) is ignored. Per-firm evaluation/funded caps specified in individual firm templates still apply separately. Each live account must eventually use an execution adapter capable of routing to that provider; current integration supports local NinjaTrader SIM orders only.

### Signal-feed diagnostics

In F1 Manager → Strategy, Feed shows bars checked and qualified signal counts. FEED READY means historical data loaded; MNQ M1 LIVE (no setup) means bars are arriving but the unchanged model conditions did not qualify. QUALIFIED means a model produced a signal; Activity contains routing outcomes. NO LIVE MNQ M1 BAR UPDATES after 150 seconds indicates missing real-time bar updates (which may be normal while the market is closed). The host now uses the NinjaTrader application's configured display time zone when checking bar freshness while retaining Eastern trading-session boundaries. No historical replay or synthetic trades are created. Check Tools → Settings → General → Time Zone and the MNQ data subscription if feed updates are missing.

## F1 Manager watchdog (LOCAL SIM only)

**Start Trading once** persists an auto-run request in the existing account-state XML, so the AddOn can resume after NinjaTrader relaunch, a temporary MNQ BarsRequest fault, or a routine session close. It **never** grants real/prop execution; this remains the NinjaTrader LOCAL Simulator adapter only. The AddOn timer continues even when the F1 Manager window is closed, while NinjaTrader itself is running.

- Every 2 seconds the existing execution timer reconciles local SIM orders and polls the watchdog. It only retries arming/reloading when no in-memory trade sessions remain, the emergency stop is clear, and the time is within the same Eastern signal cutoff (before 15:56 ET, weekdays).
- Temporary feed faults or stale MNQ bars are restarted using a bounded retry/backoff. Market closure or missing data cannot generate synthetic signals.
- One disconnected **previously reconciled flat** SIM with no manager orders or reservations may be isolated and reintroduced only after a fresh broker snapshot. The other approved and reconciled LOCAL SIM accounts remain eligible. Uncertain exposure cannot be isolated.
- Scheduled **15:58 ET** flatten remains. Only entries with confirmed protective brackets use a routine close path; once execution and OCO terminal states settle, the manager can resume next session. If a protected routine close remains unverified across the day boundary, the watchdog may mark it **RecoveredFlat / P&L unverified** only after the same strict existing recovery checks (fresh connected flat snapshot, no working orders, historical entry fill evidence). Unknown historical P&L is never counted as an earned evaluation, payout or completed trade.
- Missing protection, uncertain fills, unknown broker exposure, failed flatten, manual **Stop Trading**, and **Emergency Flatten** leave the global hard-stop latch engaged. Auto-run intent is cleared by hard stops and will **not** override that latch. Review the exposure and intentionally press Start again only after it is resolved.
- **Unexpected crash during an open trade:** on a same-day restart, the manager can **re-adopt existing LOCAL SIM orders without placing any new orders**, but ONLY if the original filled entry, exact persisted broker stop/target IDs, OCO group, stop/target prices, full position quantity, original pre-entry cash and fresh account snapshot all agree. It then keeps supervising the original brackets and settles verified flat cash P&L. A disconnected SIM waits for a fresh snapshot; mismatches or foreign orders hard-stop and require operator review. Previously opened trades without the new durable identifiers/cash record cannot be automatically adopted.
- **Normal NinjaTrader shutdown with an active SIM trade** still requests flatten and engages the hard stop. Do not intentionally close NinjaTrader with an open position expecting an unattended restart. A crash with a partial entry, missing protection, active foreign orders or uncertain fills is never assumed safe and will not re-submit stops or exits blindly.

### Configurable columns and persistent sorting (both account tabs)

Both **Accounts** and **Add Accounts** support independent display preferences:
- **Left-click any column header** to sort the *whole account list* by that parameter. Click it again to reverse ascending/descending. The chosen header and direction survive automatic five-second broker refreshes and reopening NinjaTrader. Cash, equity, P&L, remaining drawdown, winning days, position/order counts and progress sort numerically, not alphabetically.
- **Right-click a header → Columns…** to show/hide fields. Drag headers to reorder; drag edges to resize; choose **Reset to Default** in the header menu or chooser to restore that tab's default layout. At least one column always stays visible. Add Accounts remains vertically and horizontally scrollable.
- Available optional managed fields include **Equity (NT8), Realized P/L, Unrealized P/L, Firm, Size, Eval progress and Connection**.

Settings live *outside trading state* at
`%LOCALAPPDATA%\\NinjaTrader 8\\FuturesPropManager\\`:
`accounts-grid-layout.xml`, `accounts-grid-sort.xml`,
`add-accounts-grid-layout.xml` and `add-accounts-grid-sort.xml`.
Missing/invalid files fall back safely to a default display and do not
affect orders, risk, accounts or broker state. Existing v1 layout files remain
readable, and Add Accounts retains pixel column widths for wide directories.

**Apply Template** is now **only in Add Accounts**, beside the Firm and
Saved template pickers. Select **exactly one existing PAUSED account** in
the Add Accounts directory and choose its new firm template; the engine
still requires broker-flat LOCAL SIM verification and no previous trades.
For other states, pause the account under Accounts first. Never apply
a new template to a trading, passed, funded-payout-ready, failed or
open-position account.

**Native NT8 check:** replace updated AddOn sources from `main`, press F5
and reopen F1 Manager. Verify each tab's independent Columns chooser,
saved column order/visibility/width, numeric header sorts and persisted
sort directions after broker refresh and after restart. Test changing a
template only on a previously paused, never-traded flat SIM account.
Windows CI smoke tests use API stubs; native NinjaTrader validation remains
pending.

### Account Progress & simulator diagnostics

- **Accounts grid calculations (LOCAL SIM only):** **DD left** = max($0, min(current NinjaTrader cash, net liquidation) minus the SIM template's current trailing drawdown floor). The field shows **—** when account telemetry is disconnected, stale, unreconciled or has unknown orders. This is **estimated remaining cushion under the saved SIM template**, NOT firm-confirmed available loss allowance; daily limits and any firm-specific restrictions can be tighter. **Win days left** is displayed only for funded SIM accounts: max(0, configured payout qualifying-day requirement minus completed payout-cycle qualifying days). The current trading day is not credited until session finalization. Both columns are read-only, update as the AddOn refreshes, and do not change execution or strategy rules.
- **Progress is independent of the colored account-readiness dot.** Progress shows **PASSED** (green), **FAILED** (red), or **IN PROGRESS** (grey). Funded SIM payout milestones show **PAYOUT READY**. A green pass is an internal SIM milestone, **not actual prop-firm confirmation**.
- A Lucid Flex evaluation is paused immediately after a **fully settled/verified local SIM trade** meets its own template's profit target, minimum **completed** trading days and largest-winning-day consistency fraction. **A balance over the target is not a pass by itself.** Cancelled/unfilled entry reservations do not earn trading days. The **Resume Selected** button cannot reactivate passed/failed/payout-ready accounts.
- The readiness dot is for **routing**, not lifecycle: green = eligible for a new signal, slate grey = normal **one-trade-per-day cap**, blue = completed milestone, red = genuine blocker. The top status should say **DAILY ROUTING COMPLETE** (neutral), not red **WATCHDOG RECOVERY**, when every otherwise eligible account has used its slot.
- **Auto-recovery/watchdog** is the existing always-on 2-second session/connection/feed supervisor. A status of **MONITORING / local SIM armed** is *healthy*, not evidence of a crash.
- Activity now displays **verified SIM winning and losing cash P&L** for **newly settled trades**, along with zero-P&L trades. Earlier completed reservations did not persist per-trade cash deltas and are labeled **Historical P&L not stored**. Recovered-flat trades remain **P&L unknown**. Never infer a win rate or profitability from account balances alone.
- Before relying on the new display, compile with F5 and check a known winning and known losing **LOCAL SIM** exit. The existing 10-account VPS rotation must still be acceptance-tested in native NT8. No strategy entry/stop/target model was changed.

### Transient protected-trade feed recovery (SIM ONLY)

- Reproduced failure in the API-stub harness: **Sim102** with one completed entry and exactly two accepted OCO orders, followed by a NinjaTrader **price-feed outage**. The old broker snapshot path treated missing prices as unknown orders and latched GLOBAL STOP; the watchdog also skipped feed restart while any account held a position.
- Updated policy: a **previously verified, fully filled and protected** local SIM trade with a temporary **order/data connection loss** stops **new entries**, leaves both original broker OCO orders unchanged, and retries the read-only MNQ market-data feed even while a trade remains open. It cannot claim successful recovery from a disconnected/stale snapshot.
- On reconnection F1 requires a **fresh complete provider snapshot** and the **same position, quantity, instrument, stop/target IDs, working states and OCO group** before continuing monitoring. New entries do not rearm until all pending protected sessions have completed their verified flat broker settlement. No stop/target replacements are ever auto-submitted.
- **Broken protective OCO (LOCAL SIM only):** If a stop or target is unexpectedly cancelled/rejected after a previously protected, completely filled trade, F1 immediately blocks new entries and checks a fresh connected NinjaTrader broker inventory. **Only** when that inventory proves exactly the original Sim### account, MNQ contract, direction, full quantity and no foreign/unknown working orders does F1 request **one** emergency `Account.Flatten` for that instrument. The surviving original OCO is cancelled as part of the account-level flatten; F1 never invents a replacement stop or target. The hard-stop latch remains engaged after successful close until operator review. The same check also runs each 2-second reconciliation, even if the order-state callback was missed.
- Changed or unrecognized broker order IDs, unexpected quantities/instruments, foreign working orders, incomplete fills and broker outages remain **hard safety stops** with an actionable reason. **When the broker is disconnected, F1 cannot guarantee liquidation or an intact stop**: it sends no speculative orders and requires operator inspection of NinjaTrader Positions/Orders. After reconnection, a fully verifiable original position may be flattened once; an unverifiable or rejected flatten requires manual liquidation. The original stop reason persists in the banner.
- Deterministic tests: `TestSim102ProtectedFeedInterruption`, `TestSim102BrokenOcoAfterReconnect`, `TestUnexpectedStopLossWhileConnected`, `TestBrokenOcoDisconnectedCannotSubmit`, `TestUnsafeOcoInventoryNeverBlindlyFlattens`, `TestOpenSessionCrashAdoption` and `TestScheduledFlattenRollover`. API-stub tests **cannot** verify real broker transport, actual cancellation behavior or VPS uptime; run native NinjaTrader SIM acceptance before unattended use.
- Action refusals now appear in a compact inline explanation with a **NEXT** resolution step. High-risk actions (flatten, recovery, archive) retain explicit confirmation. This removes repetitive modal popup friction without bypassing approval.

### F1 lifecycle hardening: SIM accounting, payouts, replay and account reuse

**All functions remain LOCAL SIM only; there is NO live prop-firm payment
or execution adapter.** F1 can observe NinjaTrader broker `CashValue`
and priced order executions, but those feeds do NOT authenticate a payout
receipt, provider cash transfer, commission schedule or actual funded status.

- **Any unexpected cash debit OR credit on a broker-flat evaluation or funded
  Sim###** with no unresolved manager order now triggers **CASH REVIEW** and
  pauses that account. It cannot count toward a trading win, evaluation
  pass, payout eligibility, strategy PF or qualified day. On Accounts use
  **Reconcile Withdrawal** only for a qualifying, provider-documented
  funded payout; use **Reconcile Adjustment** for a separately documented
  non-trading cash transfer, fee, reset or credit. Both require a new flat
  connected broker snapshot and a deliberate operator confirmation.
  Neither action changes actual broker cash. A review does NOT constitute
  external payment verification.
- **External cash movement while a trade is OPEN** is checked at settlement
  against durable, priced entry/exit executions and a bounded commission
  allowance. If the broker cash delta disagrees materially with those
  executions, F1 marks that trade **P&L UNVERIFIED**, hard-stops entries
  and requires manual broker review; it NEVER attributes the unexplained
  cash to an earned signal, strategy PF or evaluation pass. Older pre-change
  sessions missing priced fill evidence also fail closed.
- **Payout review no longer pretends the broker cash already moved.**
  The actual balance/equity remains authoritative until NinjaTrader
  reports a withdrawal. Matching an earlier internal SIM payout to a
  new observed cash decrease is idempotent. Funded cycle profit, qualifying
  days and contract scaling reset, while the current/highest conservative
  drawdown floor is preserved across daily rollover. A flat account at
  or below that floor stays in **POST-PAYOUT RISK REVIEW**; Accounts →
  **Review Payout Risk** can only clear the LOCAL SIM lock after fresh
  broker equity is strictly ABOVE the UNCHANGED floor. It cannot waive
  or rewrite a real firm's payout/drawdown conditions.
- **Evaluations and funded accounts are distinct identities.** In Accounts
  select one passed evaluation → **Promote Passed → Funded SIM**, choose a
  DIFFERENT fresh, flat Sim### account and confirm. The old evaluation
  remains PASSED and the new funded record starts PAUSED until separately
  reviewed/approved. The funded record references its originating eval
  so ROI eval→payout conversion is counted once. No real funded account
  is created or activated by this local SIM operation.
- **One-trade-per-broker-account-per-day** survives removing and re-adding
  an account row: old reservation history still consumes that broker's
  day slot. An archived identity with outstanding cash or post-payout
  risk review cannot be silently registered anew. A change in NinjaTrader's
  DATA CONNECTION display name also cannot create a new LOCAL Sim###
  identity: F1 resolves only a unique simulator account name, or fails
  closed if identical simulator names make the identity ambiguous.
- **Audit scalability:** old day signal IDs are pruned only on an
  explicitly verified SIM trading-day rollover, retaining same-day
  dedupe across upgrades and restarts. The XML serializer is cached per
  thread, and regression tests exercise 250 accounts, 2,000 completed trades
  and 4,000 prior-day signal IDs. Completed reservations and payout/audit evidence stay
  durable for ROI; the state format is still a full-snapshot XML store,
  **not** a mature event-sourced database. Large multi-year histories
  need ongoing latency, storage and crash-recovery measurements; no
  arbitrary data is dropped to improve test performance.

**Native acceptance:** Test a deposit, a debit/fee, a genuine reviewed payout,
cash movement during a protected trade, EOD after payout, removal/re-add
on the same broker day, old-identity vs funded-identity transition,
broker disconnect, and restart. Check that no unknown trade is credited
and no unsafe account resumes automatically. Synthetic .NET and
API-stub Windows CI are NOT native NT8 or provider acceptance.


### ROI Tracker / performance (automatic, no manual entries)

The redesigned **ROI Tracker** tab recalculates from F1's saved accounts, verified SIM executions and the payout-review ledger. It contains 16 compact KPIs: **total evaluations**, **evaluations passed**, **payout count**, **net payout cash recorded**, **assumed evaluation spend**, **model net ROI**, **model net dollars**, **number of prop firms**, **pass rate**, **payout rate**, **evaluation→payout rate**, **funded accounts**, **verified strategy net profit factor**, **total completed trades**, **verified win rate**, and **verified wins/losses**. It explicitly shows the equation **pass rate × payout rate = eval→payout rate**.

- **Pass rate** = distinct passed evaluation accounts ÷ tracked evaluation accounts. A funded account originally registered as an evaluation remains counted. A directly added funded account is NOT invented as an evaluation.
- **Payout rate** = distinct passed evaluation accounts (including their separately linked funded SIM records) with at least one internally recorded reviewed payout ÷ distinct passed evaluations. Repeated payouts from the same account increase payout count/cash, but not the conversion numerator.
- **Eval→payout rate** = distinct paid evaluation accounts ÷ total evaluations. No denominators = **—**, not an invented zero percentage.
- **Strategy net PF** = gross positive verified closed trade P&L ÷ absolute gross negative verified closed trade P&L. **Win rate** = verified profitable trades ÷ all verified closed trades (including breakevens). Profit factor is **—** until a verified loss exists. Old completed trades without stored P&L remain in the **total trades** count but are excluded from PF and win rate.
- **Evaluation spend** is a SIM estimate: one configured fee per registered evaluation (captured on registration for new accounts; current default used for undated legacy evaluations). Real fees, resets, activation costs and actual deposits are unavailable automatically.
- **Payouts recorded** are SIM-only, manually reviewed internal payout events and are **NOT actual money received**. Account balance increases and eligibility never count as a cash payout. A future real prop-firm/payment adapter would be required for verified real payouts.
- **Monthly table:** last 12 calendar months in Eastern time: evaluations, passes, recorded payouts, estimated fees, payout net cash, modeled net cash, verified trade count, verified win rate and net PF. New registration/pass/trade-close/reviewed-payout event timestamps are stored automatically in the main state file. Older records with no recorded date still contribute to lifetime totals, but are explicitly disclosed as undated rather than invented in a month. New ledger fields remain backward-compatible with previous XML.

**Verify in NT8:** open ROI Tracker, record SIM account registration, pass an evaluation, record a reviewed SIM payout, and complete positive and negative protected trades. Confirm totals, rate multiplication, month/date assignments and no double-counted payouts. Review old undated history warning. No strategy, risk, order or live-routing behavior was changed.

### Diagnosing an unexpected STOP while a SIM position is still open

- **HARD STOP** is different from routine **watchdog waiting** or a normal daily trade cap. The Accounts-tab banner now shows the **FIRST broker/order/connection cause** of a latched global stop, with its UTC time on hover. The first cause is saved to account-state XML and survives NT8 restart; later order callbacks cannot overwrite it.
- If NinjaTrader is still open and the Accounts grid reports **one position and two working orders**, this is a real active SIM trade being supervised, **not evidence of a prior restart**. The Start button intentionally refuses to arm another position while stopped with active exposure; its warning now displays the actual saved stop reason instead of suggesting the restart happened.
- Never interpret STOPPED as confirmation that a position is flat or the OCO bracket has been cancelled. Inspect **NinjaTrader Control Center → Positions / Orders** first. Leave genuine protective orders intact; if the broker shows unknown exposure or lost protection, keep the manager stopped and resolve it before rearming.
- The old build's generic **STOPPED — Press Start Trading** banner never saved the original reason, so it cannot retrospectively prove the reason for an earlier stop. On the updated build, inspect the new banner and **Strategy → Feed / Watchdog / Broker**, and keep its timestamp/reason for incident analysis.
- No entry, stop price, target price, trade rotation, or emergency flatten policy has been relaxed to suppress genuine safety stops.

### When normal NinjaTrader shutdown leaves an old SIM reservation

Normal NinjaTrader **Close** requests an account Flatten and latches hard STOP when a managed SIM position is still open. If NT8 exits before the order/execution callbacks settle, **Start Trading** reports an old unresolved reservation. This is **not** proof that the position is flat and must never be bypassed by deleting account-state XML.

**Safe manual recovery (including the same trading day):**

1. Check NinjaTrader **Positions** and **Orders** for EVERY affected LOCAL SIM account. If there is a position or any working/unknown order, **do not approve recovery**; resolve actual broker exposure first.
2. When all affected LOCAL SIM accounts are connected, verified flat, and have zero working/unknown orders, click **Start Trading** and approve the **F1 Manager — broker-flat recovery review** dialog. The engine repeats the broker snapshot checks for every account and rejects unsafe/incomplete evidence.
3. A recovered same-day account stays **Paused**, keeps its consumed one-trade-per-day slot, and is labeled **Flat recovered · P&L unverified**. Historical trade P&L, passes, payouts, and completed days are **not fabricated**. Other healthy active SIM accounts may resume once the operator clears STOP through Start.
4. The watchdog NEVER invokes this same-day review. Existing unverified P&L blocks automatic pass/payout eligibility until the account's financial history is separately reconciled or the SIM test account is replaced. Never use manual recovery to infer a closed broker order.

### Install and verify

1. Close NinjaTrader 8; back up the existing `Documents\\NinjaTrader 8\\bin\\Custom\\AddOns` F1 files and the manager account-state XML under the NinjaTrader LocalAppData FuturesPropManager folder.
2. Download `main` as ZIP; copy all updated `AddOn/*.cs` files into NinjaTrader 8's AddOns directory. Replace older F1 files; do not create duplicates.
3. Open NinjaTrader 8 > New > NinjaScript Editor > F5. Resolve any errors before enabling any accounts, then restart NinjaTrader.
4. With two locally simulated accounts connected and flat, select **Start Trading** in **F1 Manager**. Observe **Strategy > Feed / Watchdog / Broker** and the colored status under Start.
5. Test a data interruption and reconnection while flat, then a manual Stop. The transient fault should recover; manual Stop must stay stopped. Verify that existing protective orders and the daily trade cap remain intact.
6. Run crash-recovery SIM acceptance: with one fully filled MNQ position and an accepted stop/target OCO, force-close NT8 (do not press Stop), reconnect and restart; verify it adopts the original two orders without placing a duplicate. Let stop or target close; verify cash settlement once, one trade/day unchanged, and no further orders until rearmed.\n7. Repeat with disconnected broker, missing stop, changed OCO, partial fill, foreign working order, late broker fill, and normal shutdown. Invalid scenarios must hard-stop or wait for data; never submit duplicate protection.\n8. Check complete 15:58 ET flatten and next eligible session in SIM before relying on unattended operation. Never use these source files to route real/prop orders without a separately verified broker adapter.

Local NinjaTrader compilation/runtime behavior remains a separate acceptance requirement from the API-shim continuous-integration tests.

**Name migration:** the UI is now **F1 Manager**. Existing C# namespaces, account-state XML path (`FuturesPropManager`) and NinjaScript type names are intentionally unchanged so an update does not orphan saved profiles/settings.\n
