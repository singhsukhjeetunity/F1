// F6NQMNQSuperScalper.cs
// Standalone OHLCV port of the PUBLIC CONCEPTS in Crispigino's
// "NQ/MNQ Super Scalper [BACKTEST]" (TradingView 6ve1ax1D).
// NOT a bar-for-bar port: the original uses request.footprint(), TICK,
// VIX, SPY/QQQ/ES, volume profile, and many additional dynamic vetoes.
// Its published historical performance DOES NOT carry over to this file.
// Research-only. Run on MNQ M1, Eastern application time zone.
// All signals use completed bars; all HTF series use their last closed bar.

using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;

namespace NinjaTrader.NinjaScript.Strategies
{
    public class F6NQMNQSuperScalper : Strategy
    {
        private ATR atr10, atr14, atr20;
        private EMA ema9, ema21, ema100;
        private RSI rsi;
        private ADX adx;
        private SMA avgVolume;
        private EMA h5Fast, h5Slow, h15Fast, h15Slow;
        private EMA h60Fast, h60Slow, h240Fast, h240Slow;
        private DateTime today = DateTime.MinValue;
        private int entriesToday, lastSubmissionBar = -100, lastBosBar = -100;
        private bool entryPending, orderFault;
        private double vwapPV, vwapVolume;
        private double orbHigh = double.NaN, orbLow = double.NaN;
        private bool orbLocked, orbUp, orbDown;
        private double previousSessionHigh = double.NaN, previousSessionLow = double.NaN;

        private sealed class Candidate
        {
            public int Direction;
            public string Path;
            public double ExtraStop = double.NaN;
            public int Score;
            public Candidate(int direction, string path, int score)
            { Direction = direction; Path = path; Score = score; }
        }

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "F6NQMNQSuperScalper";
                Description = "Independent MNQ M1 6-path OHLCV-only interpretation of Crispigino's Super Scalper. NOT an exact Pine footprint port.";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.AllEntries;
                BarsRequiredToTrade = 130;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 60;
                StartBehavior = StartBehavior.WaitUntilFlat;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                ConnectionLossHandling = ConnectionLossHandling.StopStrategy;
                NumberRestartAttempts = 0;
                IsInstantiatedOnEachOptimizationIteration = true;

                EnableLong = true;
                EnableShort = true;
                EnableETH = true;
                EnableMain = true;
                EnableBOS = true;
                EnableOB = true;
                EnableRE = true;
                EnableTRAP = true;
                EnableOD = true;
                RequireHTFAlignment = true;
                UseH4Veto = false;
                MinATRPoints = 5.0;
                MinimumRelativeVolume = 1.2;
                MinimumADXMain = 25;
                MinimumConfidence = 2;
                MainConfidence = 5;
                BOSLookback = 10;
                BOSCooldownBars = 10;
                SweepLookback = 20;
                OBLookback = 20;
                MinimumOBDisplacementATR = 1.5;
                ORBMinutes = 6;
                MinimumTargetPoints = 5.0;
                BaseTargetATR = 1.25;
                StructuralLookback = 10;
                MinimumStopATR = 1.0;
                MaximumStopATR = 3.0;
                FixedRiskDollars = 100.0;
                MaxContracts = 10;
                CostReservePerContract = 1.24;
                MaxEntriesPerDay = 30;
                CooldownBars = 1;
                PrintEntries = true;
            }
            else if (State == State.Configure)
            {
                // Standard OHLCV from the SAME instrument; no external market data.
                AddDataSeries(BarsPeriodType.Minute, 5);
                AddDataSeries(BarsPeriodType.Minute, 15);
                AddDataSeries(BarsPeriodType.Minute, 60);
                AddDataSeries(BarsPeriodType.Minute, 240);
            }
            else if (State == State.DataLoaded)
            {
                atr10 = ATR(10);
                atr14 = ATR(14);
                atr20 = ATR(20);
                ema9 = EMA(9);
                ema21 = EMA(21);
                ema100 = EMA(100);
                rsi = RSI(14, 3);
                adx = ADX(14);
                avgVolume = SMA(Volume, 20);
                h5Fast = EMA(Closes[1], 9);
                h5Slow = EMA(Closes[1], 21);
                h15Fast = EMA(Closes[2], 9);
                h15Slow = EMA(Closes[2], 21);
                h60Fast = EMA(Closes[3], 9);
                h60Slow = EMA(Closes[3], 21);
                h240Fast = EMA(Closes[4], 9);
                h240Slow = EMA(Closes[4], 21);
            }
        }

        private double Clamp(double x, double lo, double hi)
        { return Math.Max(lo, Math.Min(hi, x)); }

        private int Clock()
        { return ToTime(Time[0]); } // NT application must be set to Eastern Time.

        // Matches the broad CT session classifications used in the Pine.
        private int Session(int clock)
        {
            if (clock >= 93000 && clock < 103000) return 1; // NY open
            if (clock >= 103000 && clock < 120000) return 2;
            if (clock >= 120000 && clock < 140000) return 3; // lunch
            if (clock >= 140000 && clock < 160000) return 4;
            if (clock >= 160000 && clock < 170000) return 5;
            if (clock >= 170000 || clock < 20000) return 6; // Asia
            if (clock >= 20000 && clock < 50000) return 7; // London
            return 8;                                      // pre-market
        }

        private double SelectedATR(int session)
        {
            return session == 1 || session == 2 || session == 5
                ? atr10[0] : session >= 6 ? atr20[0] : atr14[0];
        }

        private void UpdateVWAP()
        {
            if (Bars.IsFirstBarOfSession)
            {
                vwapPV = 0;
                vwapVolume = 0;
            }
            if (Volume[0] > 0)
            {
                vwapPV += (High[0] + Low[0] + Close[0]) / 3.0 * Volume[0];
                vwapVolume += Volume[0];
            }
        }

        private void UpdateORB(int clock)
        {
            if (today != Time[0].Date)
            {
                today = Time[0].Date;
                entriesToday = 0;
                orbHigh = double.NaN;
                orbLow = double.NaN;
                orbLocked = false;
                orbUp = false;
                orbDown = false;
                previousSessionHigh = double.NaN;
                previousSessionLow = double.NaN;
            }

            // 09:31 bar is the 09:30-09:31 opening candle for end-stamped M1.
            int end = 93000 + ORBMinutes * 100; // ORBMinutes constrained to 1..20
            if (clock > 93000 && clock <= end)
            {
                orbHigh = double.IsNaN(orbHigh) ? High[0] : Math.Max(orbHigh, High[0]);
                orbLow = double.IsNaN(orbLow) ? Low[0] : Math.Min(orbLow, Low[0]);
            }
            if (clock > end && !double.IsNaN(orbHigh)) orbLocked = true;
            if (orbLocked)
            {
                if (Close[0] > orbHigh + TickSize) orbUp = true;
                if (Close[0] < orbLow - TickSize) orbDown = true;
            }
            if (clock >= 50000 && clock < 93000)
            {
                previousSessionHigh = double.IsNaN(previousSessionHigh)
                    ? High[0] : Math.Max(previousSessionHigh, High[0]);
                previousSessionLow = double.IsNaN(previousSessionLow)
                    ? Low[0] : Math.Min(previousSessionLow, Low[0]);
            }
        }

        private bool AlignedHTF(int direction)
        {
            if (!RequireHTFAlignment) return true;
            if (CurrentBars[1] < 22 || CurrentBars[2] < 22
                || CurrentBars[3] < 22) return false;
            int agrees = 0;
            if ((h5Fast[0] - h5Slow[0]) * direction > 0) agrees++;
            if ((h15Fast[0] - h15Slow[0]) * direction > 0) agrees++;
            if ((h60Fast[0] - h60Slow[0]) * direction > 0) agrees++;
            if (agrees < 2) return false;
            if (UseH4Veto)
            {
                if (CurrentBars[4] < 22) return false;
                double difference = (h240Fast[0] - h240Slow[0]) * direction;
                if (difference < 0 &&
                    Math.Abs(difference) > 0.005 * Close[0]) return false;
            }
            return true;
        }

        private double EfficiencyRatio(int length)
        {
            double path = 0;
            for (int i = 0; i < length; i++)
                path += Math.Abs(Close[i] - Close[i + 1]);
            return path > TickSize * 0.01
                ? Math.Abs(Close[0] - Close[length]) / path : 0;
        }

        // Rescaled-range estimate based on completed price differences.
        // Used as a confidence feature, NOT a strict entry veto.
        private double Hurst(int length)
        {
            double mean = (Close[0] - Close[length]) / length;
            double sum = 0, sumSq = 0, cum = 0, hi = 0, lo = 0;
            for (int i = length - 1; i >= 0; i--)
            {
                double v = Close[i] - Close[i + 1] - mean;
                sumSq += v * v;
                cum += v;
                hi = Math.Max(hi, cum);
                lo = Math.Min(lo, cum);
                sum += v;
            }
            double sd = Math.Sqrt(sumSq / length);
            return sd > 0 && hi > lo
                ? Clamp(Math.Log((hi - lo) / sd) / Math.Log(length), 0, 1)
                : 0.5;
        }

        // Simplified OLS ADF(0) with intercept on lagged closes.
        // Intentionally excludes the source's window-specific ADF weighting.
        private double ADFStatistic(int length)
        {
            double sx = 0, sy = 0, sxx = 0, sxy = 0;
            for (int i = 0; i < length; i++)
            {
                double x = Close[i + 1], y = Close[i] - Close[i + 1];
                sx += x; sy += y; sxx += x * x; sxy += x * y;
            }
            double d = length * sxx - sx * sx;
            if (Math.Abs(d) < 1e-8) return 0;
            double slope = (length * sxy - sx * sy) / d;
            double intercept = (sy - slope * sx) / length;
            double sse = 0;
            for (int i = 0; i < length; i++)
            {
                double residual = Close[i] - Close[i + 1]
                    - intercept - slope * Close[i + 1];
                sse += residual * residual;
            }
            double se = Math.Sqrt(Math.Max(0, sse / (length - 2)
                * length / d));
            return se > 1e-12 ? slope / se : 0;
        }

        // The TradingView original calls request.footprint(). This signed
        // candle-volume proxy is NOT bid/ask aggressor delta.
        private double FlowProxy(int length)
        {
            double total = 0;
            for (int i = 0; i < length; i++)
            {
                double range = Math.Max(TickSize, High[i] - Low[i]);
                total += Volume[i] * Clamp((Close[i] - Open[i]) / range, -1, 1);
            }
            return total;
        }

        private int Score(int direction, double atr, double relVolume,
            double vwap, double er, double hurst, double adf, double flow)
        {
            int score = 0;
            // Eight interpretable factors approximating the Pine confidence engine.
            if (direction == 1
                ? Close[0] > MAX(High, 5)[1] || (Low[0] > Low[1] && High[0] > High[1])
                : Close[0] < MIN(Low, 5)[1] || (Low[0] < Low[1] && High[0] < High[1])) score++;
            if (direction == 1
                ? ema9[0] > ema9[1] && rsi[0] > rsi[1]
                : ema9[0] < ema9[1] && rsi[0] < rsi[1]) score++;
            if (direction * flow > 0) score++;
            if (relVolume >= MinimumRelativeVolume) score++;
            if (er >= 0.25 && direction * (Close[0] - Close[10]) > 0) score++;
            if (hurst >= 0.53) score++;
            if (adf > -2.86) score++;
            if (AlignedHTF(direction)) score++;
            return score;
        }

        private bool TrendAligned(int direction, double atr)
        {
            double buffer = atr * 0.15;
            return direction == 1
                ? Close[0] > ema100[0] + buffer && ema100[0] > ema100[5]
                : Close[0] < ema100[0] - buffer && ema100[0] < ema100[5];
        }

        private Candidate SelectCandidate(
            double atr, double relativeVolume, double vwap,
            int longScore, int shortScore, int session, int clock)
        {
            bool bull = Close[0] > Open[0], bear = Close[0] < Open[0];
            bool trendLong = TrendAligned(1, atr) && AlignedHTF(1);
            bool trendShort = TrendAligned(-1, atr) && AlignedHTF(-1);
            double previousHigh5 = MAX(High, 5)[1];
            double previousLow5 = MIN(Low, 5)[1];
            double previousHigh10 = MAX(High, BOSLookback)[1];
            double previousLow10 = MIN(Low, BOSLookback)[1];
            double previousSweepHigh = MAX(High, SweepLookback)[1];
            double previousSweepLow = MIN(Low, SweepLookback)[1];

            bool orbBuy = orbLocked && orbUp && Low[0] <= orbHigh + atr * 0.35
                && Close[0] > orbHigh && bull;
            bool orbSell = orbLocked && orbDown && High[0] >= orbLow - atr * 0.35
                && Close[0] < orbLow && bear;
            bool rejectLow = orbLocked && !orbDown && Low[0] < orbLow
                && Close[0] > orbLow && bull;
            bool rejectHigh = orbLocked && !orbUp && High[0] > orbHigh
                && Close[0] < orbHigh && bear;
            bool oteBuy = Low[0] < ema21[0] && Close[0] > ema21[0] && bull;
            bool oteSell = High[0] > ema21[0] && Close[0] < ema21[0] && bear;

            // Priority 1 MAIN: two-bar structural breakout and ORB/rotation/OTE.
            if (EnableMain && adx[0] >= MinimumADXMain
                && relativeVolume >= MinimumRelativeVolume)
            {
                if (EnableLong && trendLong && bull
                    && ema9[0] > ema21[0] && ema21[0] > ema100[0]
                    && Close[0] > vwap && rsi[0] > 50 && rsi[0] > rsi[1]
                    && Close[0] > previousHigh5 && Close[1] > MAX(High, 5)[2]
                    && (orbBuy || rejectLow || oteBuy)
                    && longScore >= MainConfidence)
                    return new Candidate(1, "MAIN", longScore);

                if (EnableShort && trendShort && bear
                    && ema9[0] < ema21[0] && ema21[0] < ema100[0]
                    && Close[0] < vwap && rsi[0] < 50 && rsi[0] < rsi[1]
                    && Close[0] < previousLow5 && Close[1] < MIN(Low, 5)[2]
                    && (orbSell || rejectHigh || oteSell)
                    && shortScore >= MainConfidence)
                    return new Candidate(-1, "MAIN", shortScore);
            }

            // Priority 2 BOS: 10-bar structural break + cooldown, similar
            // to the source's BOS engine, without footprint/macro vetoes.
            bool bosLong = EnableBOS && bull && Close[0] > previousHigh10 + atr * 0.08
                && relativeVolume >= MinimumRelativeVolume;
            bool bosShort = EnableBOS && bear && Close[0] < previousLow10 - atr * 0.08
                && relativeVolume >= MinimumRelativeVolume;
            bool bosReady = CurrentBar - lastBosBar > BOSCooldownBars;
            if (bosReady && (bosLong || bosShort)) lastBosBar = CurrentBar;
            if (bosReady && bosLong && EnableLong && trendLong
                && longScore >= MinimumConfidence)
                return new Candidate(1, "BOS", longScore);
            if (bosReady && bosShort && EnableShort && trendShort
                && shortScore >= MinimumConfidence + 1)
                return new Candidate(-1, "BOS", shortScore);

            // Priority 3 OB: strong displacement away from a recent
            // opposite-colour candle; SL anchors at its opposite wick.
            if (EnableOB && relativeVolume >= MinimumRelativeVolume
                && Math.Abs(Close[0] - Open[0]) >= MinimumOBDisplacementATR * atr)
            {
                for (int i = 1; i <= OBLookback; i++)
                {
                    if (bull && EnableLong && trendLong
                        && Close[i] < Open[i] && longScore >= MinimumConfidence)
                    {
                        Candidate c = new Candidate(1, "OB", longScore);
                        c.ExtraStop = Low[i] - atr * 0.25;
                        return c;
                    }
                    if (bear && EnableShort && trendShort
                        && Close[i] > Open[i] && shortScore >= MinimumConfidence + 1)
                    {
                        Candidate c = new Candidate(-1, "OB", shortScore);
                        c.ExtraStop = High[i] + atr * 0.25;
                        return c;
                    }
                }
            }

            // Priority 4 RE: pullback-and-reclaim of EMA21 in an existing trend.
            if (EnableRE && EnableLong && trendLong && bull
                && Low[0] <= ema21[0] && Close[0] > ema21[0]
                && Close[1] <= ema21[1] + atr * 0.30
                && longScore >= MinimumConfidence)
                return new Candidate(1, "RE", longScore);
            if (EnableRE && EnableShort && trendShort && bear
                && High[0] >= ema21[0] && Close[0] < ema21[0]
                && Close[1] >= ema21[1] - atr * 0.30
                && shortScore >= MinimumConfidence + 1)
                return new Candidate(-1, "RE", shortScore);

            // Priority 5 TRAP: sweep outside a completed 20-bar range and
            // close back inside with a prominent rejection wick.
            double body = Math.Max(TickSize, Math.Abs(Close[0] - Open[0]));
            if (EnableTRAP && relativeVolume >= MinimumRelativeVolume)
            {
                if (EnableLong && trendLong && Low[0] < previousSweepLow
                    && Close[0] > previousSweepLow
                    && Math.Min(Open[0], Close[0]) - Low[0] > body * 1.2
                    && longScore >= MinimumConfidence)
                {
                    Candidate c = new Candidate(1, "TRAP", longScore);
                    c.ExtraStop = Low[0] - 0.3 * atr;
                    return c;
                }
                if (EnableShort && trendShort && High[0] > previousSweepHigh
                    && Close[0] < previousSweepHigh
                    && High[0] - Math.Max(Open[0], Close[0]) > body * 1.2
                    && shortScore >= MinimumConfidence + 1)
                {
                    Candidate c = new Candidate(-1, "TRAP", shortScore);
                    c.ExtraStop = High[0] + 0.3 * atr;
                    return c;
                }
            }

            // Priority 6 OD: strong directional volume spike in the
            // original RTH-open / 08:30 ET / 10:00 ET news windows.
            bool odWindow = (clock > 93000 && clock <= 93600)
                || (clock > 82800 && clock <= 83300)
                || (clock > 100000 && clock <= 100600);
            double candleRange = Math.Max(TickSize, High[0] - Low[0]);
            if (EnableOD && odWindow && relativeVolume >= 2.0
                && Math.Abs(Close[0] - Open[0]) / candleRange >= 0.50)
            {
                if (EnableLong && bull && longScore >= MinimumConfidence)
                {
                    Candidate c = new Candidate(1, "OD", longScore);
                    c.ExtraStop = Low[0] - 0.4 * atr;
                    return c;
                }
                if (EnableShort && bear && shortScore >= MinimumConfidence)
                {
                    Candidate c = new Candidate(-1, "OD", shortScore);
                    c.ExtraStop = High[0] + 0.4 * atr;
                    return c;
                }
            }
            return null;
        }

        private double PathTargetMultiplier(string path)
        {
            if (path == "BOS") return 1.10;
            if (path == "RE") return 1.05;
            if (path == "TRAP") return 0.85;
            if (path == "OD") return 1.20;
            if (path == "OB") return 1.00;
            return 1.15;
        }

        private void EnterCandidate(Candidate c, double atr, int session,
            double efficiency)
        {
            double entry = Close[0];
            double support = MIN(Low, StructuralLookback)[1];
            double resistance = MAX(High, StructuralLookback)[1];
            double structural = !double.IsNaN(c.ExtraStop)
                ? c.ExtraStop
                : c.Direction == 1 ? Math.Min(Low[0], support) - 0.15 * atr
                : Math.Max(High[0], resistance) + 0.15 * atr;

            double rawDistance = c.Direction == 1
                ? entry - structural : structural - entry;
            double stopPoints = Clamp(rawDistance,
                Math.Max(TickSize, MinimumStopATR * atr),
                Math.Max(MinimumStopATR * atr, MaximumStopATR * atr));
            double stop = Instrument.MasterInstrument.RoundToTickSize(
                entry - c.Direction * stopPoints);
            stopPoints = c.Direction == 1 ? entry - stop : stop - entry;
            if (stopPoints < TickSize) return;

            double perContractRisk = stopPoints *
                Instrument.MasterInstrument.PointValue + CostReservePerContract;
            int qty = (int)Math.Floor(Math.Min((double)MaxContracts,
                FixedRiskDollars / perContractRisk));
            if (qty < 1) return;

            double sessionFactor = session == 1 ? 1.1 : session == 3 ? 0.85
                : session == 6 ? 0.9 : 1.0;
            double regimeFactor = efficiency > 0.3 ? 1.15 : 0.85;
            double targetDistance = Math.Max(MinimumTargetPoints,
                atr * BaseTargetATR * PathTargetMultiplier(c.Path)
                * sessionFactor * regimeFactor);
            double target = Instrument.MasterInstrument.RoundToTickSize(
                entry + c.Direction * targetDistance);
            if (c.Direction == 1 ? target <= entry : target >= entry) return;

            string name = "F6_" + c.Path + (c.Direction == 1 ? "_L" : "_S");
            SetStopLoss(name, CalculationMode.Price, stop, false);
            SetProfitTarget(name, CalculationMode.Price, target);
            entryPending = true;
            lastSubmissionBar = CurrentBar;
            entriesToday++;
            if (PrintEntries)
                Print("[F6_ENTRY] " + Time[0].ToString("yyyy-MM-dd HH:mm")
                    + " path=" + c.Path + " side=" + c.Direction
                    + " score=" + c.Score + " qty=" + qty
                    + " signalClose=" + entry + " stop=" + stop
                    + " target=" + target + " plannedRisk="
                    + (qty * perContractRisk).ToString("F2"));
            if (c.Direction == 1) EnterLong(qty, name);
            else EnterShort(qty, name);
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0) return;
            if (BarsPeriod.BarsPeriodType != BarsPeriodType.Minute
                || BarsPeriod.Value != 1 || TickSize <= 0
                || Instrument.MasterInstrument.Name != "MNQ") return;
            if (CurrentBar < Math.Max(130, Math.Max(BOSLookback,
                    Math.Max(SweepLookback, OBLookback)) + 3)) return;

            int clock = Clock();
            UpdateORB(clock);
            UpdateVWAP();
            if (orderFault || entryPending ||
                Position.MarketPosition != MarketPosition.Flat
                || CurrentBar <= lastSubmissionBar + CooldownBars
                || entriesToday >= MaxEntriesPerDay)
                return;

            int session = Session(clock);
            // Original ETH toggle: allow only roughly 08:00-17:00 ET if disabled.
            if (!EnableETH && (clock < 80000 || clock >= 170000)) return;

            double atr = SelectedATR(session);
            if (double.IsNaN(atr) || atr < MinATRPoints) return;
            double volMean = avgVolume[0];
            double relativeVolume = volMean > 0 ? Volume[0] / volMean : 1;
            double vwap = vwapVolume > 0 ? vwapPV / vwapVolume : Close[0];
            double efficiency = EfficiencyRatio(10);
            double hurst = Hurst(32);
            double adfStat = ADFStatistic(session <= 2 || session == 5 ? 30
                : session >= 6 ? 80 : 50);
            double signedFlow = FlowProxy(10);
            int longScore = Score(1, atr, relativeVolume, vwap,
                efficiency, hurst, adfStat, signedFlow);
            int shortScore = Score(-1, atr, relativeVolume, vwap,
                efficiency, hurst, adfStat, signedFlow);
            Candidate selected = SelectCandidate(atr, relativeVolume, vwap,
                longScore, shortScore, session, clock);
            if (selected != null) EnterCandidate(selected, atr, session, efficiency);
        }

        protected override void OnExecutionUpdate(Execution execution,
            string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution == null || execution.Order == null ||
                execution.Order.OrderState != OrderState.Filled) return;
            if (execution.Order.Name.StartsWith("F6_")
                && (execution.Order.OrderAction == OrderAction.Buy ||
                    execution.Order.OrderAction == OrderAction.SellShort))
                entryPending = false;
        }

        protected override void OnOrderUpdate(Order order, double limitPrice,
            double stopPrice, int quantity, int filled, double averageFillPrice,
            OrderState orderState, DateTime time, ErrorCode error, string comment)
        {
            if (order == null) return;
            if (orderState == OrderState.Rejected || error != ErrorCode.NoError)
            {
                orderFault = true;
                entryPending = false;
                Print("[F6_ORDER_FAULT] " + time.ToString("yyyy-MM-dd HH:mm:ss")
                    + " " + order.Name + " " + orderState + " " + error
                    + " " + comment + ". Entry disabled until restart.");
            }
            if (order.Name.StartsWith("F6_") &&
                (order.OrderAction == OrderAction.Buy ||
                 order.OrderAction == OrderAction.SellShort) &&
                orderState == OrderState.Cancelled)
            {
                entryPending = false;
                orderFault = true;
                Print("[F6_ORDER_FAULT] Entry cancelled; inspect account/orders.");
            }
        }

        [NinjaScriptProperty]
        [Display(Name="Enable long trades", GroupName="01 Paths", Order=1)]
        public bool EnableLong { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Enable short trades", GroupName="01 Paths", Order=2)]
        public bool EnableShort { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Enable ETH entries", GroupName="01 Paths", Order=3)]
        public bool EnableETH { get; set; }
        [NinjaScriptProperty]
        [Display(Name="MAIN", GroupName="01 Paths", Order=4)]
        public bool EnableMain { get; set; }
        [NinjaScriptProperty]
        [Display(Name="BOS", GroupName="01 Paths", Order=5)]
        public bool EnableBOS { get; set; }
        [NinjaScriptProperty]
        [Display(Name="OB", GroupName="01 Paths", Order=6)]
        public bool EnableOB { get; set; }
        [NinjaScriptProperty]
        [Display(Name="RE", GroupName="01 Paths", Order=7)]
        public bool EnableRE { get; set; }
        [NinjaScriptProperty]
        [Display(Name="TRAP", GroupName="01 Paths", Order=8)]
        public bool EnableTRAP { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Opening Drive", GroupName="01 Paths", Order=9)]
        public bool EnableOD { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Require 2 of 5/15/60m EMA alignments", GroupName="02 Filters", Order=1)]
        public bool RequireHTFAlignment { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Use 240m strong-opposition veto", GroupName="02 Filters", Order=2)]
        public bool UseH4Veto { get; set; }
        [NinjaScriptProperty]
        [Range(0.0,1000.0)]
        [Display(Name="Minimum ATR points", GroupName="02 Filters", Order=3)]
        public double MinATRPoints { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,10.0)]
        [Display(Name="Minimum relative volume", GroupName="02 Filters", Order=4)]
        public double MinimumRelativeVolume { get; set; }
        [NinjaScriptProperty]
        [Range(0.0,100.0)]
        [Display(Name="Minimum ADX for MAIN", GroupName="02 Filters", Order=5)]
        public double MinimumADXMain { get; set; }
        [NinjaScriptProperty]
        [Range(0,8)]
        [Display(Name="Min confidence other paths", GroupName="02 Filters", Order=6)]
        public int MinimumConfidence { get; set; }
        [NinjaScriptProperty]
        [Range(0,8)]
        [Display(Name="Min MAIN confidence", GroupName="02 Filters", Order=7)]
        public int MainConfidence { get; set; }
        [NinjaScriptProperty]
        [Range(2,100)]
        [Display(Name="BOS lookback bars", GroupName="02 Filters", Order=8)]
        public int BOSLookback { get; set; }
        [NinjaScriptProperty]
        [Range(0,100)]
        [Display(Name="BOS cooldown bars", GroupName="02 Filters", Order=9)]
        public int BOSCooldownBars { get; set; }
        [NinjaScriptProperty]
        [Range(2,150)]
        [Display(Name="Sweep lookback bars", GroupName="02 Filters", Order=10)]
        public int SweepLookback { get; set; }
        [NinjaScriptProperty]
        [Range(1,100)]
        [Display(Name="OB lookback bars", GroupName="02 Filters", Order=11)]
        public int OBLookback { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,10.0)]
        [Display(Name="OB minimum displacement ATR", GroupName="02 Filters", Order=12)]
        public double MinimumOBDisplacementATR { get; set; }
        [NinjaScriptProperty]
        [Range(1,20)]
        [Display(Name="ORB minutes", GroupName="02 Filters", Order=13)]
        public int ORBMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(0.25,100.0)]
        [Display(Name="Minimum target points", GroupName="03 Risk", Order=1)]
        public double MinimumTargetPoints { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,20.0)]
        [Display(Name="Base target ATR", GroupName="03 Risk", Order=2)]
        public double BaseTargetATR { get; set; }
        [NinjaScriptProperty]
        [Range(2,100)]
        [Display(Name="Structural stop lookback", GroupName="03 Risk", Order=3)]
        public int StructuralLookback { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,10.0)]
        [Display(Name="Minimum stop ATR", GroupName="03 Risk", Order=4)]
        public double MinimumStopATR { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,10.0)]
        [Display(Name="Maximum stop ATR", GroupName="03 Risk", Order=5)]
        public double MaximumStopATR { get; set; }
        [NinjaScriptProperty]
        [Range(1.0,1000000.0)]
        [Display(Name="Fixed-dollar planned risk", GroupName="03 Risk", Order=6)]
        public double FixedRiskDollars { get; set; }
        [NinjaScriptProperty]
        [Range(1,100)]
        [Display(Name="Max MNQ contracts", GroupName="03 Risk", Order=7)]
        public int MaxContracts { get; set; }
        [NinjaScriptProperty]
        [Range(0,1000)]
        [Display(Name="Cost reserve per contract USD", GroupName="03 Risk", Order=8)]
        public double CostReservePerContract { get; set; }
        [NinjaScriptProperty]
        [Range(1,200)]
        [Display(Name="Maximum entries per ET date", GroupName="03 Risk", Order=9)]
        public int MaxEntriesPerDay { get; set; }
        [NinjaScriptProperty]
        [Range(0,60)]
        [Display(Name="Minimum flat bars between entries", GroupName="03 Risk", Order=10)]
        public int CooldownBars { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Print entry diagnostics", GroupName="04 Diagnostic", Order=1)]
        public bool PrintEntries { get; set; }
    }
}
