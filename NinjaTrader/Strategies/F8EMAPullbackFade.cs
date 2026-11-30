// F8EMAPullbackFade.cs
// CLEAN REBUILD: one MNQ 1-minute data series, with completed M3 candles
// assembled from consecutive RTH M1 candles. No extra AddDataSeries,
// no custom order/event state machine, no external data, no lookahead.
// Apply to MNQ 1-minute data; set NinjaTrader time zone to EASTERN.
// Research only: compile and verify in NinjaTrader 8 + Sim101 before live use.

using System;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;

namespace NinjaTrader.NinjaScript.Strategies
{
    public class F8EMAPullbackFade : Strategy
    {
        // EMA seeded at first completed RTH close; Wilder ATR initialized
        // with mean of first N RTH true ranges. ETH bars are never supplied.
        private class Ema
        {
            private readonly int period;
            private readonly double alpha;
            private int seen;
            public double Value { get; private set; }
            public bool Ready { get { return seen >= period; } }

            public Ema(int n) { period = n; alpha = 2.0 / (n + 1.0); }
            public void Add(double close)
            {
                Value = seen == 0 ? close : Value + alpha * (close - Value);
                seen++;
            }
        }

        private class WilderAtr
        {
            private readonly int period;
            private int seen;
            private double seed;
            public double Value { get; private set; }
            public bool Ready { get { return seen >= period; } }

            public WilderAtr(int n) { period = n; }
            public void Add(double tr)
            {
                if (seen < period)
                {
                    seed += tr;
                    seen++;
                    if (seen == period) Value = seed / period;
                }
                else Value = (Value * (period - 1) + tr) / period;
            }
        }

        private class Model
        {
            public readonly Ema Fast;
            public readonly Ema Slow;
            public readonly WilderAtr Atr;
            private bool hasPrevious;
            private double previousClose;
            private DateTime previousDate;

            public bool CrossAbove { get; private set; }
            public bool CrossBelow { get; private set; }
            public bool Ready { get { return Fast.Ready && Slow.Ready && Atr.Ready; } }

            public Model(int fast, int slow, int atr)
            {
                Fast = new Ema(fast);
                Slow = new Ema(slow);
                Atr = new WilderAtr(atr);
            }

            public void Add(DateTime date, double high, double low, double close,
                bool includeOvernightGap)
            {
                // First RTH candle of the day: high-low only by default.
                // Subsequent TR uses previous completed candle close.
                double tr = high - low;
                if (hasPrevious && (date.Date == previousDate || includeOvernightGap))
                    tr = Math.Max(tr, Math.Max(Math.Abs(high - previousClose),
                                                Math.Abs(low - previousClose)));

                double oldFast = Fast.Value;
                double oldClose = previousClose;
                bool oldReady = Fast.Ready;

                Fast.Add(close);
                Slow.Add(close);
                Atr.Add(tr);
                CrossAbove = oldReady && oldClose <= oldFast && close > Fast.Value;
                CrossBelow = oldReady && oldClose >= oldFast && close < Fast.Value;
                previousClose = close;
                previousDate = date.Date;
                hasPrevious = true;
            }
        }

        private Model pullback;
        private Model fade;
        private DateTime currentRthDay = DateTime.MinValue;
        private int fadeBucket = -1, fadeBarCount;
        private double fadeHigh, fadeLow, fadeClose;

        private int entriesToday, lastEntryBar = -1000000;
        private int lastExitRequestBar = -1000000;
        private int activeModel, activeOrderBar = -1000000;
        private string activeSignal = "";
        private bool printedFirstRthBar;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "F8 EMA Pullback & Fade";
                Description = "Simple RTH-only EMA20/100 M1 pullback + EMA8/21 M3 fade, built entirely from one MNQ M1 feed.";
                Calculate = Calculate.OnBarClose;
                BarsRequiredToTrade = 0;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.AllEntries;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 60;
                StartBehavior = StartBehavior.WaitUntilFlat;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                ConnectionLossHandling = ConnectionLossHandling.StopStrategy;
                NumberRestartAttempts = 0;
                IsInstantiatedOnEachOptimizationIteration = true;

                EnablePullback = true;
                PullbackFastPeriod = 20;
                PullbackSlowPeriod = 100;
                PullbackATRPeriod = 14;
                PullbackStopATR = 4.0;
                PullbackTargetATR = 6.0;
                PullbackRiskDollars = 1000.0;
                PullbackMaxHoldMinutes = 30;

                EnableFade = true;
                FadeFastPeriod = 8;
                FadeSlowPeriod = 21;
                FadeATRPeriod = 14;
                FadeStopATR = 2.5;
                FadeTargetATR = 3.75;
                FadeRiskDollars = 1000.0;
                FadeMaxHoldMinutes = 30;

                RTHStart = 93000;
                RTHEnd = 160000;
                LastPullbackSignal = 155600;
                LastFadeSignal = 155100;
                FlattenAt = 155800;
                IncludeOvernightGapInATR = false;

                MaxContracts = 10;
                PerContractCostReserve = 1.24;
                MaxEntriesPerDay = 0; // 0 = no additional cap
                PrintDiagnostics = true;
            }
            else if (State == State.DataLoaded)
            {
                pullback = new Model(PullbackFastPeriod, PullbackSlowPeriod,
                    PullbackATRPeriod);
                fade = new Model(FadeFastPeriod, FadeSlowPeriod, FadeATRPeriod);
                if (PrintDiagnostics)
                    Print("[F8_INIT] Single-series rebuild loaded. "
                        + "Use MNQ M1, Eastern time, RTH 09:30-16:00.");
            }
        }

        private bool IsRth(int time)
        {
            return time > RTHStart && time <= RTHEnd
                && Time[0].DayOfWeek != DayOfWeek.Saturday
                && Time[0].DayOfWeek != DayOfWeek.Sunday;
        }

        private int MinuteOfDay(int hhmmss)
        {
            return hhmmss / 10000 * 60 + (hhmmss / 100) % 100;
        }

        private int ToTicks(double points)
        {
            return Math.Max(1, (int)Math.Round(points / TickSize,
                MidpointRounding.AwayFromZero));
        }

        private void ExitIfNeeded(int time)
        {
            if (Position.MarketPosition == MarketPosition.Flat) return;

            int maxHold = activeModel == 1
                ? PullbackMaxHoldMinutes : FadeMaxHoldMinutes;
            bool timeExpired = maxHold > 0
                && CurrentBar - activeOrderBar >= maxHold + 1;
            bool sessionEnding = time >= FlattenAt;
            if (!timeExpired && !sessionEnding) return;

            // A market exit from a completed M1 candle normally fills on
            // the next available M1 open; not at that same close.
            if (CurrentBar - lastExitRequestBar <= 1) return;
            lastExitRequestBar = CurrentBar;
            if (Position.MarketPosition == MarketPosition.Long)
                ExitLong("F8TimeExit", activeSignal);
            else if (Position.MarketPosition == MarketPosition.Short)
                ExitShort("F8TimeExit", activeSignal);
        }

        private void TryEntry(bool isFade, int direction, double signalAtr, int time)
        {
            if (direction == 0) return;
            if (time >= FlattenAt
                || time > (isFade ? LastFadeSignal : LastPullbackSignal))
                return;
            if (Position.MarketPosition != MarketPosition.Flat
                || CurrentBar - lastEntryBar <= 1)
                return;
            if (MaxEntriesPerDay > 0 && entriesToday >= MaxEntriesPerDay)
                return;

            double stopMultiplier = isFade ? FadeStopATR : PullbackStopATR;
            double targetMultiplier = isFade ? FadeTargetATR : PullbackTargetATR;
            double budget = isFade ? FadeRiskDollars : PullbackRiskDollars;
            int stopTicks = ToTicks(signalAtr * stopMultiplier);
            int targetTicks = ToTicks(signalAtr * targetMultiplier);

            double oneContractRisk = stopTicks * TickSize
                * Instrument.MasterInstrument.PointValue
                + PerContractCostReserve;
            int quantity = (int)Math.Min((double)MaxContracts,
                Math.Floor(budget / oneContractRisk));
            if (quantity < 1)
            {
                if (PrintDiagnostics)
                    Print("[F8_SKIP] " + Time[0].ToString("yyyy-MM-dd HH:mm")
                        + " " + (isFade ? "FADE" : "PULLBACK")
                        + " one MNQ requires $" + oneContractRisk.ToString("F2")
                        + " vs risk budget $" + budget.ToString("F2"));
                return;
            }

            string signal = isFade
                ? (direction > 0 ? "F8FadeLong" : "F8FadeShort")
                : (direction > 0 ? "F8PullbackLong" : "F8PullbackShort");

            SetStopLoss(signal, CalculationMode.Ticks, stopTicks, false);
            SetProfitTarget(signal, CalculationMode.Ticks, targetTicks);

            // Everything, including completed M3 signals, sends orders on
            // the one primary M1 series. No BarsInProgress synchronization.
            lastEntryBar = CurrentBar;
            activeOrderBar = CurrentBar;
            activeModel = isFade ? 2 : 1;
            activeSignal = signal;
            entriesToday++;

            if (PrintDiagnostics)
                Print("[F8_ENTRY] " + Time[0].ToString("yyyy-MM-dd HH:mm")
                    + " " + (isFade ? "FADE" : "PULLBACK")
                    + " " + (direction > 0 ? "LONG" : "SHORT")
                    + " qty=" + quantity + " ATR=" + signalAtr.ToString("F2")
                    + " stopTicks=" + stopTicks + " targetTicks=" + targetTicks);

            if (direction > 0)
                EnterLong(quantity, signal);
            else
                EnterShort(quantity, signal);
        }

        private void CheckPullback(int time)
        {
            if (!EnablePullback || !pullback.Ready || pullback.Atr.Value <= 0)
                return;
            int direction = 0;
            if (pullback.Fast.Value > pullback.Slow.Value && pullback.CrossAbove)
                direction = 1;
            else if (pullback.Fast.Value < pullback.Slow.Value && pullback.CrossBelow)
                direction = -1;
            TryEntry(false, direction, pullback.Atr.Value, time);
        }

        private void CheckFade(int time)
        {
            if (!EnableFade || !fade.Ready || fade.Atr.Value <= 0)
                return;
            int direction = 0;
            if (fade.Fast.Value > fade.Slow.Value && fade.CrossBelow)
                direction = 1;
            else if (fade.Fast.Value < fade.Slow.Value && fade.CrossAbove)
                direction = -1;
            TryEntry(true, direction, fade.Atr.Value, time);
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0
                || BarsPeriod.BarsPeriodType != BarsPeriodType.Minute
                || BarsPeriod.Value != 1
                || Instrument.MasterInstrument.Name != "MNQ"
                || TickSize <= 0)
                return;

            int time = ToTime(Time[0]);
            if (!IsRth(time)) return;  // NO ETH indicator input or entry

            if (Time[0].Date != currentRthDay)
            {
                currentRthDay = Time[0].Date;
                fadeBucket = -1;
                fadeBarCount = 0;
                entriesToday = 0;
            }

            if (!printedFirstRthBar)
            {
                printedFirstRthBar = true;
                if (PrintDiagnostics)
                    Print("[F8_RTH] First eligible completed M1 bar "
                        + Time[0].ToString("yyyy-MM-dd HH:mm"));
            }

            // Completed M1 signal model.
            pullback.Add(Time[0], High[0], Low[0], Close[0],
                IncludeOvernightGapInATR);

            // Completed M3 signal model, assembled causally from 3 real
            // consecutive M1 candles in the same ET RTH session.
            int elapsed = MinuteOfDay(time) - MinuteOfDay(RTHStart);
            if (elapsed > 0)
            {
                int bucket = (elapsed - 1) / 3;
                if (bucket != fadeBucket)
                {
                    fadeBucket = bucket;
                    fadeBarCount = 1;
                    fadeHigh = High[0];
                    fadeLow = Low[0];
                }
                else
                {
                    fadeBarCount++;
                    fadeHigh = Math.Max(fadeHigh, High[0]);
                    fadeLow = Math.Min(fadeLow, Low[0]);
                }
                fadeClose = Close[0];

                if (elapsed % 3 == 0 && fadeBarCount == 3)
                {
                    fade.Add(Time[0], fadeHigh, fadeLow, fadeClose,
                        IncludeOvernightGapInATR);
                }
            }

            ExitIfNeeded(time);
            if (time >= FlattenAt || Position.MarketPosition != MarketPosition.Flat)
                return;

            // M1 has priority when both models qualify on the same close.
            CheckPullback(time);
            if (elapsed > 0 && elapsed % 3 == 0 && fadeBarCount == 3)
                CheckFade(time);
        }

        [NinjaScriptProperty]
        [Display(Name="Enable EMA Pullback M1", GroupName="01 Pullback", Order=1)]
        public bool EnablePullback { get; set; }
        [NinjaScriptProperty]
        [Range(2,500)]
        [Display(Name="Fast EMA", GroupName="01 Pullback", Order=2)]
        public int PullbackFastPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(2,500)]
        [Display(Name="Slow EMA", GroupName="01 Pullback", Order=3)]
        public int PullbackSlowPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(2,200)]
        [Display(Name="ATR period", GroupName="01 Pullback", Order=4)]
        public int PullbackATRPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30)]
        [Display(Name="Stop × ATR", GroupName="01 Pullback", Order=5)]
        public double PullbackStopATR { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30)]
        [Display(Name="Target × ATR", GroupName="01 Pullback", Order=6)]
        public double PullbackTargetATR { get; set; }
        [NinjaScriptProperty]
        [Range(1,1000000)]
        [Display(Name="Fixed risk dollars", GroupName="01 Pullback", Order=7)]
        public double PullbackRiskDollars { get; set; }
        [NinjaScriptProperty]
        [Range(0,390)]
        [Display(Name="Max hold minutes (0=off)", GroupName="01 Pullback", Order=8)]
        public int PullbackMaxHoldMinutes { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Enable EMA Fade M3", GroupName="02 Fade", Order=1)]
        public bool EnableFade { get; set; }
        [NinjaScriptProperty]
        [Range(2,500)]
        [Display(Name="Fast EMA", GroupName="02 Fade", Order=2)]
        public int FadeFastPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(2,500)]
        [Display(Name="Slow EMA", GroupName="02 Fade", Order=3)]
        public int FadeSlowPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(2,200)]
        [Display(Name="ATR period", GroupName="02 Fade", Order=4)]
        public int FadeATRPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30)]
        [Display(Name="Stop × ATR", GroupName="02 Fade", Order=5)]
        public double FadeStopATR { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30)]
        [Display(Name="Target × ATR", GroupName="02 Fade", Order=6)]
        public double FadeTargetATR { get; set; }
        [NinjaScriptProperty]
        [Range(1,1000000)]
        [Display(Name="Fixed risk dollars", GroupName="02 Fade", Order=7)]
        public double FadeRiskDollars { get; set; }
        [NinjaScriptProperty]
        [Range(0,390)]
        [Display(Name="Max hold minutes (0=off)", GroupName="02 Fade", Order=8)]
        public int FadeMaxHoldMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="RTH start ET HHmmss", GroupName="03 Session", Order=1)]
        public int RTHStart { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="RTH end ET HHmmss", GroupName="03 Session", Order=2)]
        public int RTHEnd { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="Last M1 entry signal ET", GroupName="03 Session", Order=3)]
        public int LastPullbackSignal { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="Last M3 entry signal ET", GroupName="03 Session", Order=4)]
        public int LastFadeSignal { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="Flatten at ET M1 close", GroupName="03 Session", Order=5)]
        public int FlattenAt { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Include overnight gap in RTH ATR", GroupName="03 Session", Order=6)]
        public bool IncludeOvernightGapInATR { get; set; }

        [NinjaScriptProperty]
        [Range(1,100)]
        [Display(Name="Max MNQ contracts", GroupName="04 Risk", Order=1)]
        public int MaxContracts { get; set; }
        [NinjaScriptProperty]
        [Range(0,1000)]
        [Display(Name="Cost reserve per MNQ contract", GroupName="04 Risk", Order=2)]
        public double PerContractCostReserve { get; set; }
        [NinjaScriptProperty]
        [Range(0,500)]
        [Display(Name="Max submissions per ET day (0=off)", GroupName="04 Risk", Order=3)]
        public int MaxEntriesPerDay { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Print entry and risk skip lines", GroupName="05 Diagnostics", Order=1)]
        public bool PrintDiagnostics { get; set; }
    }
}
