# Futures Prop ROI — NinjaTrader 8

## Install files

- [**Strategy/**](Strategy/) — 2 NinjaScript strategies + one short install README.
- [**AddOn/**](AddOn/) — 9 manager files + one short install README.

In the [GitHub Actions builds](https://github.com/singhsukhjeetunity/F1/actions/workflows/prop-rotation.yml), download the latest successful **PropRotation_NT8_Source_Install** artifact. It has the same two folders.

Open each folder's README, copy the `.cs` files to the specified NinjaTrader directory, and compile with **NinjaScript Editor → F5**. No command prompt.

`PropRotation/` contains developer-only automated tests and project files; **do not copy it into NinjaTrader**.

**Safety:** The manager is currently for read-only monitoring, configuration and signal auditing. It has **no live order-routing gateway**. The original Four-Model Portfolio can trade independently and is **not protected by the manager**. Actual NinjaTrader compilation and Sim101/broker validation remain required.
