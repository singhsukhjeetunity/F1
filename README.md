# F1 — NinjaTrader Futures Prop ROI

## Install

| Folder | Copy C# files to |
| --- | --- |
| [Strategy](Strategy/) | `Documents\NinjaTrader 8\bin\Custom\Strategies\` |
| [AddOn](AddOn/) | `Documents\NinjaTrader 8\bin\Custom\AddOns\` |

Download the newest successful
[GitHub Actions install artifact](https://github.com/singhsukhjeetunity/F1/actions/workflows/prop-rotation.yml),
or download this repository as a ZIP. Copy the files and press
**NinjaScript Editor → F5** once. Each folder has a short README.
Developer-only CI and research files live in `PropRotation/`.

## Simplified daily manager workflow

**New → Futures Prop Manager → Accounts**

Choose **Firm → Saved template → Stage**, select accounts
(or click **Select all local SIM accounts**), then click
**Add selected accounts / approve eligible SIMs**.

On **Strategy**, choose **MNQ Four-Model**. Click **Start Trading**
on the top bar. The manager selects the active MNQ expiry using
NinjaTrader's rollover calendar and starts its own ETH one-minute
feed, signal engine, risk/rotation and local SIM execution. No chart,
expiry entry or separate arming is required. Leave the old chart
signal-only publisher disabled.

**Stop Trading** stops new entries; any existing protective orders
remain under SIM execution monitoring. **Emergency Flatten SIM**
requests liquidation and cancellation of managed SIM brackets.

If a prior-day trade is still **Uncertain**, Start Trading offers a
one-time verified-flat recovery. This requires fresh, connected LOCAL
SIM accounts with zero positions and working orders. Recovered old
trades remain marked **RecoveredFlat / P&L unverified** and do not
increase verified trades, payout figures or winning-day statistics.
It never silently marks a historical trade as completed.

The manager has five short tabs: **Accounts**, **Strategy**,
**Activity**, **Risk**, and **Templates**. Each tab scrolls vertically and
horizontally. They use fixed WPF tab headers without NinjaTrader's appended
numbers. Advanced risk and custom-template options remain collapsed. Stored
templates are reusable across multiple registered accounts. Six
popular firm families are preloaded: Lucid, Apex, Tradeify, Topstep,
MyFundedFutures and TradeDay, across their relevant programs, sizes
and purchase options. The user's existing account mappings and
previous firm choices are preserved on upgrade.

**Safety:** Only eligible LOCAL NinjaTrader Sim accounts with a
verified simulator provider can be approved. The additional firm
catalog is reference/tracking-only until its account-specific
restrictions, platform routing, payout and scaling rules are verified.
This AddOn **cannot place orders on real or prop accounts**.
The original `MNQFourModelPortfolio` trades independently and must
remain disabled on the SIM accounts being used to test rotation.
The chartless Four-Model feed is a new independent indicator implementation;
its signal parity with the old chart publisher remains to be verified
on actual NinjaTrader before relying on it. The source passes Windows
CI using API shims; confirm compilation
against your own NT8 installation before running unattended.

## Risk profiles

Settings → Advanced lets you select account sizes (25K, 50K, 100K,
150K, plus any registered custom size) and edit each size's normal,
recovery, evaluation, funded and reserve risk values independently.
Existing saved bands are preserved; missing standard sizes are
non-destructively added. This is SIM research, not permission to
exceed a firm's rules.

## Interface revision

**Accounts:** add, pause or resume SIMs. **Strategy:** view automatic
MNQ contract and source state. **Activity:** trades and signals.
**Risk:** choose a size such as $25K/$50K; adjust its risk limits.
**Templates:** view or create tracking-only firm profiles, with rarely
needed diagnostics collapsed. Buttons have rounded corners and a fixed
size. No chart or manually entered expiry is needed. The automatic
contract lookup probes installed MNQ quarterly instruments in numeric
(\`MNQ 12-26\`) or month-name (\`MNQ DEC26\`) format before consulting
NinjaTrader's official rollover calendar. If the MNQ instrument is
unavailable, entries remain blocked.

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
