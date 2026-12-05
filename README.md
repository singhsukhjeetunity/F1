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

On **Rotation**, choose **MNQ Four-Model**, select the current MNQ
expiry, and click **START OPERATION**. The manager hosts its own
ETH one-minute data feed, strategy signals, risk/rotation and local
SIM execution. No chart is required. The old signal-only chart
publisher must remain disabled while the manager is running.
**STOP NEW ENTRIES** stops the hosted signal engine and prevents
new orders while existing protective orders remain managed.

The manager has only three tabs: **Accounts**, **Rotation** and
**Settings** (advanced settings collapsed by default). Stored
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
