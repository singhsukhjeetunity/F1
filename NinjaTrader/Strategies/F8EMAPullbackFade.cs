// F8EMAPullbackFade.cs
// Independent MNQ EMA pullback (M1) and EMA fade (M3) signals.
// ONE shared live position maximum; all orders routed to MNQ M1 series.
// Both models calculate EMA and Wilder ATR from completed RTH bars ONLY,
// regardless of whether the chosen bar template contains overnight bars.
// Strict OnBarClose / next-primary-bar market order. RESEARCH ONLY.
// Has not been NinjaTrader compiled, backtested, or approved for live use.
// NinjaTrader application time zone MUST be Eastern (New York).
using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;

namespace NinjaTrader.NinjaScript.Strategies
{
    public class F8EMAPullbackFade : Strategy
    {
        private const string PullbackLong = "F8PBLong";
        private const string PullbackShort = "F8PBShort";
        private const string FadeLong = "F8FDLong";
        private const string FadeShort = "F8FDShort";

        // EMA is SMA seeded, then EMA(k = 2/(period+1)).
        // Wilder ATR is SMA seeded, then (ATR*(n-1)+TR)/n.
        // Both ignore every non-RTH bar instead of using built-in
        // indicators on an ETH data series (which would pollute signals).
        private sealed class FilteredEMA
        {
            private readonly int period;
            private readonly double alpha;
            private int samples;
            private double seedSum;
            public double Value { get; private set; }
            public bool Ready { get { return samples >= period; } }
            public FilteredEMA(int n)
            {
                period = n;
                alpha = 2.0 / (n + 1.0);
                Reset();
            }
            public void Reset()
            {
                samples = 0;
                seedSum = 0;
                Value = double.NaN;
            }
            public void Update(double close)
            {
                if (samples < period)
                {
                    seedSum += close;
                    samples++;
                    if (samples == period)
                        Value = seedSum / period;
                }
                else
                    Value = alpha * close + (1.0 - alpha) * Value;
            }
        }

        private sealed class FilteredWilderATR
        {
            private readonly int period;
            private int samples;
            private double seedSum;
            public double Value { get; private set; }
            public bool Ready { get { return samples >= period; } }
            public FilteredWilderATR(int n)
            {
                period = n;
                Reset();
            }
            public void Reset()
            {
                samples = 0;
                seedSum = 0;
                Value = double.NaN;
            }
            public void Update(double trueRange)
            {
                if (samples < period)
                {
                    seedSum += trueRange;
                    samples++;
                    if (samples == period)
                        Value = seedSum / period;
                }
                else
                    Value = (Value * (period - 1.0) + trueRange) / period;
            }
        }

        private sealed class RthModel
        {
            public readonly FilteredEMA Fast;
            public readonly FilteredEMA Slow;
            public readonly FilteredWilderATR Atr;
            private DateTime lastDate = DateTime.MinValue;
            private bool hasPrevClose;
            private double prevClose;

            public double CurrentClose { get; private set; }
            public double CurrentFast { get { return Fast.Value; } }
            public double CurrentSlow { get { return Slow.Value; } }
            public double CurrentAtr { get { return Atr.Value; } }
            public bool Ready { get; private set; }
            public bool CrossAboveFast { get; private set; }
            public bool CrossBelowFast { get; private set; }

            public RthModel(int fastPeriod, int slowPeriod, int atrPeriod)
            {
                Fast = new FilteredEMA(fastPeriod);
                Slow = new FilteredEMA(slowPeriod);
                Atr = new FilteredWilderATR(atrPeriod);
            }

            public void Update(DateTime barDate, double high, double low,
                double close, bool resetAtOpen)
            {
                bool changedDate = barDate != lastDate;
                if (changedDate)
                {
                    lastDate = barDate;
                    if (resetAtOpen)
                    {
                        Fast.Reset();
                        Slow.Reset();
                        Atr.Reset();
                        hasPrevClose = false;
                    }
                }

                double oldFast = Fast.Value;
                bool oldFastReady = Fast.Ready;
                double oldClose = prevClose;

                double tr = high - low;
                if (hasPrevClose)
                    tr = Math.Max(tr, Math.Max(Math.Abs(high - prevClose),
                                               Math.Abs(low - prevClose)));

                Fast.Update(close);
                Slow.Update(close);
                Atr.Update(tr);
                Ready = Fast.Ready && Slow.Ready && Atr.Ready;
                CrossAboveFast = oldFastReady && Fast.Ready
                    && oldClose <= oldFast && close > Fast.Value;
                CrossBelowFast = oldFastReady && Fast.Ready
                    && oldClose >= oldFast && close < Fast.Value;

                CurrentClose = close;
                prevClose = close;
                hasPrevClose = true;
            }
        }

        private RthModel pullback;
        private RthModel fade;
        private bool entryPending, exitPending, orderFault;
        private string activeSignal = "";
        private string pendingSignal = "";
        private DateTime etDate = DateTime.MinValue;
        private int entriesToday;
        private int lastEntryBar = -1;
        private int lastExitBar = -1000000;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "F8 EMA Pullback & Fade";
                Description = "Standalone MNQ M1 EMA20/100 pullback + M3 EMA8/21 fade. RTH-filtered EMA/Wilder ATR, one global position, fixed-dollar bracket sizing.";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.AllEntries;
                BarsRequiredToTrade = 0; // allow RTH indicator seeding from earliest loaded bar
                IsInstantiatedOnEachOptimizationIteration = true;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 60;
                StartBehavior = StartBehavior.WaitUntilFlat;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                ConnectionLossHandling = ConnectionLossHandling.StopStrategy;
                NumberRestartAttempts = 0;

                EnablePullback = true;
                PullbackFastPeriod = 20;
                PullbackSlowPeriod = 100;
                PullbackATRPeriod = 14;
                PullbackStopATR = 4.0;
                PullbackTargetATR = 6.0;
                PullbackRiskDollars = 100.0;

                EnableFade = true;
                FadeFastPeriod = 8;
                FadeSlowPeriod = 21;
                FadeATRPeriod = 14;
                FadeStopATR = 2.5;
                FadeTargetATR = 3.75;
                FadeRiskDollars = 100.0;

                ResetRTHIndicatorsEachDay = false;
                RTHStart = 93000;
                RTHEnd = 160000;
                LastPullbackSignal = 155600;
                LastFadeSignal = 155100;
                FlattenAt = 155800;

                MaxContracts = 10;
                PerContractCostReserve = 1.24;
                MaxEntriesPerDay = 0; // unlimited; optional only
                BarsAfterExit = 0;
                MinATRPoints = 0.0;
                PrintDiagnostics = true;
            }
            else if (State == State.Configure)
            {
                // Apply to MNQ M1 as the primary instrument/timeframe.
                // Use the same instrument's M3 bars only for its signal model.
                AddDataSeries(BarsPeriodType.Minute, 3);
            }
            else if (State == State.DataLoaded)
            {
                pullback = new RthModel(PullbackFastPeriod,
                    PullbackSlowPeriod, PullbackATRPeriod);
                fade = new RthModel(FadeFastPeriod,
                    FadeSlowPeriod, FadeATRPeriod);
            }
        }

        private bool IsCorrectInstrumentAndSeries()
        {
            return Instrument != null &&
                Instrument.MasterInstrument.Name == "MNQ" &&
                BarsArray != null && BarsArray.Length == 2 &&
                BarsArray[0].BarsPeriod.BarsPeriodType == BarsPeriodType.Minute &&
                BarsArray[0].BarsPeriod.Value == 1 &&
                BarsArray[1].BarsPeriod.BarsPeriodType == BarsPeriodType.Minute &&
                BarsArray[1].BarsPeriod.Value == 3 &&
                TickSize > 0;
        }

        private bool InRTH(DateTime barEnd)
        {
            if (barEnd.DayOfWeek == DayOfWeek.Saturday
                || barEnd.DayOfWeek == DayOfWeek.Sunday)
                return false;
            int clock = ToTime(barEnd);
            // End-stamped bar 09:31 / 09:33 is first RTH M1 / M3 bar.
            // Last end-stamped RTH candle is 16:00.
            return clock > RTHStart && clock <= RTHEnd;
        }

        private void UpdateDailyCount(DateTime etBarEnd)
        {
            if (etBarEnd.Date == etDate) return;
            etDate = etBarEnd.Date;
            entriesToday = 0;
        }

        private bool EligibleToEnter(int clock, bool isFade)
        {
            if (clock >= FlattenAt) return false;
            int cutoff = isFade ? LastFadeSignal : LastPullbackSignal;
            if (clock > cutoff || clock <= RTHStart) return false;
            if (orderFault || entryPending || exitPending
                || Position.MarketPosition != MarketPosition.Flat)
                return false;
            if (MaxEntriesPerDay > 0 && entriesToday >= MaxEntriesPerDay)
                return false;
            if (CurrentBars[0] <= lastEntryBar) return false;
            if (BarsAfterExit > 0 &&
                CurrentBars[0] - lastExitBar <= BarsAfterExit)
                return false;
            return true;
        }

        private int StopOrTargetTicks(double points)
        {
            return Math.Max(1,
                (int)Math.Round(points / TickSize,
                    MidpointRounding.AwayFromZero));
        }

        private void Submit(bool isFade, int direction,
            double atr, DateTime signalTime)
        {
            double risk = isFade ? FadeRiskDollars : PullbackRiskDollars;
            double stopMult = isFade ? FadeStopATR : PullbackStopATR;
            double targetMult = isFade ? FadeTargetATR : PullbackTargetATR;
            int stopTicks = StopOrTargetTicks(atr * stopMult);
            int targetTicks = StopOrTargetTicks(atr * targetMult);

            // Cost reserve is a sizing allowance, not an actual fee.
            double perContract = stopTicks * TickSize
                * Instrument.MasterInstrument.PointValue
                + PerContractCostReserve;
            if (perContract <= 0) return;
            int quantity = (int)Math.Min((double)MaxContracts,
                Math.Floor(risk / perContract));
            if (quantity <= 0)
            {
                if (PrintDiagnostics)
                    Print("[F8_SKIP_RISK] " + signalTime.ToString("yyyy-MM-dd HH:mm")
                        + " model=" + (isFade ? "Fade" : "Pullback")
                        + " one contract needs $" + perContract.ToString("F2")
                        + " while budget=$" + risk.ToString("F2"));
                return;
            }

            string signal = isFade
                ? (direction == 1 ? FadeLong : FadeShort)
                : (direction == 1 ? PullbackLong : PullbackShort);

            // Stop/TP calculated from the model's just-closed bar's ATR,
            // but bound to the eventual actual market fill by NT8.
            SetStopLoss(signal, CalculationMode.Ticks, stopTicks, false);
            SetProfitTarget(signal, CalculationMode.Ticks, targetTicks);

            // One shared position lock; use M1 for *both* models' orders.
            // Managed Set() brackets on multiple bars series of the same
            // instrument should be routed through the first series.
            entryPending = true;
            pendingSignal = signal;
            lastEntryBar = CurrentBars[0];
            entriesToday++;

            if (PrintDiagnostics)
                Print("[F8_SIGNAL] " + signalTime.ToString("yyyy-MM-dd HH:mm")
                    + " model=" + (isFade ? "Fade M3" : "Pullback M1")
                    + " direction=" + (direction == 1 ? "LONG" : "SHORT")
                    + " qty=" + quantity
                    + " ATR=" + atr.ToString("F4")
                    + " stopTicks=" + stopTicks
                    + " targetTicks=" + targetTicks
                    + " plannedRisk=$" + (quantity * perContract).ToString("F2"));
            if (direction == 1)
                EnterLong(0, quantity, signal);
            else
                EnterShort(0, quantity, signal);
        }

        private void FlattenAtRTHClose(int clock)
        {
            if (clock < FlattenAt) return;
            if (Position.MarketPosition == MarketPosition.Flat || exitPending)
                return;

            // Run on primary M1 ONLY. A close-based exit submitted on the
            // 15:58 bar typically fills at the 15:59 M1 bar OPEN.
            // Native session-close handling remains an additional layer.
            exitPending = true;
            string source = activeSignal;
            if (Position.MarketPosition == MarketPosition.Long)
                ExitLong(0, Position.Quantity, "F8RTHFlat", source);
            else if (Position.MarketPosition == MarketPosition.Short)
                ExitShort(0, Position.Quantity, "F8RTHFlat", source);
            if (PrintDiagnostics)
                Print("[F8_RTH_FLATTEN] " + Time[0].ToString("yyyy-MM-dd HH:mm")
                    + " position=" + Position.MarketPosition
                    + " qty=" + Position.Quantity);
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0 && BarsInProgress != 1) return;
            if (!IsCorrectInstrumentAndSeries()) return;

            DateTime barEnd = Times[BarsInProgress][0];
            if (!InRTH(barEnd))
                return;  // explicitly exclude ALL ETH indicator updates

            double close = Closes[BarsInProgress][0];
            double high = Highs[BarsInProgress][0];
            double low = Lows[BarsInProgress][0];
            int clock = ToTime(barEnd);

            if (BarsInProgress == 0)
            {
                UpdateDailyCount(barEnd);
                pullback.Update(barEnd.Date, high, low, close,
                    ResetRTHIndicatorsEachDay);
                FlattenAtRTHClose(clock);

                if (!EnablePullback || !pullback.Ready
                    || pullback.CurrentAtr < Math.Max(MinATRPoints, TickSize)
                    || !EligibleToEnter(clock, false))
                    return;

                // Previous completed CLOSE was on/below its previous
                // EMA20, current completed CLOSE is above current EMA20.
                bool longSignal = pullback.CurrentFast > pullback.CurrentSlow
                    && pullback.CrossAboveFast;
                bool shortSignal = pullback.CurrentFast < pullback.CurrentSlow
                    && pullback.CrossBelowFast;

                if (longSignal)
                    Submit(false, 1, pullback.CurrentAtr, barEnd);
                else if (shortSignal)
                    Submit(false, -1, pullback.CurrentAtr, barEnd);
            }
            else
            {
                fade.Update(barEnd.Date, high, low, close,
                    ResetRTHIndicatorsEachDay);

                if (!EnableFade || !fade.Ready
                    || fade.CurrentAtr < Math.Max(MinATRPoints, TickSize)
                    || !EligibleToEnter(clock, true))
                    return;

                // Fade LONG only in EMA8>EMA21 uptrend, on close crossing
                // BELOW EMA8; reverse for short in downtrend.
                bool longSignal = fade.CurrentFast > fade.CurrentSlow
                    && fade.CrossBelowFast;
                bool shortSignal = fade.CurrentFast < fade.CurrentSlow
                    && fade.CrossAboveFast;

                if (longSignal)
                    Submit(true, 1, fade.CurrentAtr, barEnd);
                else if (shortSignal)
                    Submit(true, -1, fade.CurrentAtr, barEnd);
            }
        }

        protected override void OnExecutionUpdate(
            Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution == null || execution.Order == null)
                return;

            string name = execution.Order.Name;
            bool isEntry = name == PullbackLong || name == PullbackShort
                || name == FadeLong || name == FadeShort;
            if (isEntry && (execution.Order.OrderAction == OrderAction.Buy
                || execution.Order.OrderAction == OrderAction.SellShort))
            {
                // Callback may arrive before EnterLong/EnterShort returns.
                activeSignal = name;
                entryPending = false;
                pendingSignal = "";
                if (PrintDiagnostics)
                    Print("[F8_FILL] " + time.ToString("yyyy-MM-dd HH:mm:ss")
                        + " signal=" + name + " qty=" + quantity
                        + " price=" + price);
            }
            if (marketPosition == MarketPosition.Flat && !isEntry)
            {
                lastExitBar = CurrentBars[0];
                activeSignal = "";
                pendingSignal = "";
                entryPending = false;
                exitPending = false;
                if (PrintDiagnostics)
                    Print("[F8_FLAT] " + time.ToString("yyyy-MM-dd HH:mm:ss")
                        + " exit=" + name + " price=" + price);
            }
        }

        protected override void OnOrderUpdate(
            Order order, double limitPrice, double stopPrice, int quantity,
            int filled, double averageFillPrice, OrderState orderState,
            DateTime time, ErrorCode error, string comment)
        {
            if (order == null) return;
            if (orderState == OrderState.Rejected
                || error != ErrorCode.NoError)
            {
                orderFault = true;
                entryPending = false;
                exitPending = false;
                Print("[F8_ORDER_FAULT] " + time.ToString("yyyy-MM-dd HH:mm:ss")
                    + " name=" + order.Name
                    + " state=" + orderState + " error=" + error
                    + " comment=" + comment
                    + ". New entries halted until restart.");
            }

            // A submitted entry cancelled without filling should not leave
            // a stale pending flag. Stop trading for safety.
            if (orderState == OrderState.Cancelled && filled == 0 &&
                (order.Name == PullbackLong || order.Name == PullbackShort
                 || order.Name == FadeLong || order.Name == FadeShort))
            {
                orderFault = true;
                entryPending = false;
                Print("[F8_ORDER_FAULT] Entry cancelled: " + order.Name
                    + ". Check account and orders before restarting.");
            }
        }

        [NinjaScriptProperty]
        [Display(Name="Enable EMA Pullback M1", GroupName="01 Pullback", Order=1)]
        public bool EnablePullback { get; set; }
        [NinjaScriptProperty]
        [Range(2,500)]
        [Display(Name="Pullback fast EMA period", GroupName="01 Pullback", Order=2)]
        public int PullbackFastPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(2,500)]
        [Display(Name="Pullback slow EMA period", GroupName="01 Pullback", Order=3)]
        public int PullbackSlowPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(2,200)]
        [Display(Name="Pullback Wilder ATR period", GroupName="01 Pullback", Order=4)]
        public int PullbackATRPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30.0)]
        [Display(Name="Pullback stop x ATR", GroupName="01 Pullback", Order=5)]
        public double PullbackStopATR { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30.0)]
        [Display(Name="Pullback target x ATR", GroupName="01 Pullback", Order=6)]
        public double PullbackTargetATR { get; set; }
        [NinjaScriptProperty]
        [Range(1.0,1000000.0)]
        [Display(Name="Pullback planned dollar risk", GroupName="01 Pullback", Order=7)]
        public double PullbackRiskDollars { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Enable EMA Fade M3", GroupName="02 Fade", Order=1)]
        public bool EnableFade { get; set; }
        [NinjaScriptProperty]
        [Range(2,500)]
        [Display(Name="Fade fast EMA period", GroupName="02 Fade", Order=2)]
        public int FadeFastPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(2,500)]
        [Display(Name="Fade slow EMA period", GroupName="02 Fade", Order=3)]
        public int FadeSlowPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(2,200)]
        [Display(Name="Fade Wilder ATR period", GroupName="02 Fade", Order=4)]
        public int FadeATRPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30.0)]
        [Display(Name="Fade stop x ATR", GroupName="02 Fade", Order=5)]
        public double FadeStopATR { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30.0)]
        [Display(Name="Fade target x ATR", GroupName="02 Fade", Order=6)]
        public double FadeTargetATR { get; set; }
        [NinjaScriptProperty]
        [Range(1.0,1000000.0)]
        [Display(Name="Fade planned dollar risk", GroupName="02 Fade", Order=7)]
        public double FadeRiskDollars { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Reset RTH EMA/ATR each day (OFF=carry)", GroupName="03 Session", Order=1)]
        public bool ResetRTHIndicatorsEachDay { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="RTH start ET HHmmss (exclusive bar close)", GroupName="03 Session", Order=2)]
        public int RTHStart { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="RTH end ET HHmmss (inclusive bar close)", GroupName="03 Session", Order=3)]
        public int RTHEnd { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="Last Pullback signal ET HHmmss", GroupName="03 Session", Order=4)]
        public int LastPullbackSignal { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="Last Fade signal ET HHmmss", GroupName="03 Session", Order=5)]
        public int LastFadeSignal { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="Flatten ET HHmmss (M1 bar close)", GroupName="03 Session", Order=6)]
        public int FlattenAt { get; set; }

        [NinjaScriptProperty]
        [Range(1,100)]
        [Display(Name="Maximum MNQ contracts", GroupName="04 Risk", Order=1)]
        public int MaxContracts { get; set; }
        [NinjaScriptProperty]
        [Range(0.0,1000.0)]
        [Display(Name="Cost reserve / contract USD", GroupName="04 Risk", Order=2)]
        public double PerContractCostReserve { get; set; }
        [NinjaScriptProperty]
        [Range(0,1000)]
        [Display(Name="Daily entry cap (0=none)", GroupName="04 Risk", Order=3)]
        public int MaxEntriesPerDay { get; set; }
        [NinjaScriptProperty]
        [Range(0,60)]
        [Display(Name="Bars after exit (M1)", GroupName="04 Risk", Order=4)]
        public int BarsAfterExit { get; set; }
        [NinjaScriptProperty]
        [Range(0.0,1000.0)]
        [Display(Name="Minimum ATR points (0=none)", GroupName="04 Risk", Order=5)]
        public double MinATRPoints { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Print entry, skip, fill diagnostics", GroupName="05 Diagnostics", Order=1)]
        public bool PrintDiagnostics { get; set; }
    }
}
