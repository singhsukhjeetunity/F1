# MNQ Four-Model Portfolio — NinjaTrader 8

Standalone MNQ 1-minute automated strategy combining four independently enabled
mechanical models. **This is the only strategy in the current `main` branch.**

- **Model 1 — EMA Crossover:** EMA(12)/EMA(20) crossover in low ATR regime; stop 3× ATR.
- **Model 2 — ROC Fade:** normalized 2-bar ROC crosses ±1.5 in high ATR regime; stop 2.5× ATR.
- **Model 3 — Bollinger Breakout:** close crosses below lower Bollinger(20, 1σ) band; short only; stop 3× ATR.
- **Model 4 — Impulse Continuation:** body ≥1× ATR in low ATR regime; stop 4× ATR.

All use Wilder ATR(14), including overnight data, and a rolling 100-bar ATR
median (high > median; low ≤ median). Completed bar confirmation, next-bar
market entries, 1.5× stop-distance take profit, 2-point minimum stop,
$1,000 default fixed risk, and a maximum of 20 MNQ contracts.
One portfolio position at a time. Priority: 1 > 2 > 3 > 4.
Same-direction simultaneous signals merge; lower-priority opposing
signals are skipped. Normal entry session: 00:00–16:00 Eastern;
end-of-day flatten request at 15:58 Eastern.

## Files

- Strategy: `NinjaTrader/Strategies/MNQFourModelPortfolio.cs`
- Rules and testing: `docs/MNQ_FOUR_MODEL_PORTFOLIO.md`

## Getting started

1. Set NinjaTrader's time zone to **Eastern**.
2. Copy `MNQFourModelPortfolio.cs` to
   `Documents/NinjaTrader 8/bin/Custom/Strategies/` and compile (F5).
3. Strategy Analyzer → **MNQ M1**, ETH trading-hours template, enable
   **$1.50/MNQ round-trip commissions** and **2 ticks slippage per side**.
4. Verify on the same data dates and fill assumptions as the source
   reference before attempting any optimization. Test in Sim101
   before funded/evaluation deployment.

**User-supplied reference only (not independently reproduced):**
net PF 1.205; 21.50 trades/day; 1,032 trades; win rate 46.03%;
realized R:R 1.41. Strategy not NT8-compiled or backtested here.

The former F1 strategy and its F1-only docs have been removed from the
current branch; their history remains recoverable in Git.
