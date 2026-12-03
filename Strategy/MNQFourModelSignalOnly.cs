// MNQFourModelSignalOnly.cs
// Separate NinjaTrader strategy SIGNAL PUBLISHER. NEVER sends orders.
// Implements the existing Four-Model Portfolio's completed-bar signal
// arithmetic, no fill-based position gating. Research/Sim101 only.
// IMPORTANT: Disable the original order-submitting Four-Model strategy
// when testing this publisher for manager routing.
// NinjaTrader time zone: Eastern. M1 ETH bars including overnight.
using System;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;
using PropRotation.Core;

namespace NinjaTrader.NinjaScript.Strategies
{
    public class MNQFourModelSignalOnly : Strategy
    {
        private ATR atr;
        private EMA fast;
        private EMA slow;
        private Bollinger bb;
        private double[] medianBuffer;
        private int lastBar = -1;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "MNQ Four-Model Signal Publisher (NO ORDERS)";
                Description = "Signal-only version of Four-Model M1 rules; sends audit events to Futures Prop Manager, NOT trades.";
                Calculate = Calculate.OnBarClose;
                BarsRequiredToTrade = 0;
                IsExitOnSessionCloseStrategy = false;
                StartBehavior = NinjaTrader.NinjaScript.StartBehavior.WaitUntilFlat;

                EnableModel1 = true;
                EnableModel2 = true;
                EnableModel3 = true;
                EnableModel4 = true;
                FastPeriod = 12;
                SlowPeriod = 20;
                RocLookback = 2;
                RocThreshold = 1.5;
                BollingerPeriod = 20;
                BollingerStdDev = 1.0;
                ImpulseBodyATR = 1.0;
                AtrPeriod = 14;
                MedianBars = 100;
                StopM1 = 3.0;
                StopM2 = 2.5;
                StopM3 = 3.0;
                StopM4 = 4.0;
                TargetRR = 1.5;
                MinimumStopPoints = 2.0;
                EntryStartET = 0;
                LastSignalET = 155600;
                SessionEndET = 160000;
                CommissionRT = 1.50;
                SlippageTicksPerSide = 2.0;
            }
            else if (State == State.DataLoaded)
            {
                atr = ATR(AtrPeriod);
                fast = EMA(FastPeriod);
                slow = EMA(SlowPeriod);
                bb = Bollinger(BollingerStdDev, BollingerPeriod);
                medianBuffer = new double[MedianBars];
            }
        }

        private double Median()
        {
            for (int i = 0; i < medianBuffer.Length; i++)
                medianBuffer[i] = atr[i];
            Array.Sort(medianBuffer);
            int n = medianBuffer.Length;
            return n % 2 == 1 ? medianBuffer[n / 2]
                : (medianBuffer[n / 2 - 1] + medianBuffer[n / 2]) / 2.0;
        }

        protected override void OnBarUpdate()
        {
            // Run only on completed *realtime* candles; never replay
            // historical signals as though they were fresh market orders.
            if (State != State.Realtime
                || BarsInProgress != 0
                || BarsPeriod.BarsPeriodType != BarsPeriodType.Minute
                || BarsPeriod.Value != 1
                || Instrument.MasterInstrument.Name != "MNQ"
                || TickSize <= 0 || CurrentBar == lastBar
                || CurrentBar < Math.Max(Math.Max(FastPeriod, SlowPeriod),
                    Math.Max(BollingerPeriod, AtrPeriod + MedianBars)))
                return;
            int clock = ToTime(Time[0]);
            if (clock <= EntryStartET || clock > LastSignalET
                || clock >= SessionEndET)
                return;

            double current = atr[0], previous = atr[1];
            if (Double.IsNaN(current) || Double.IsInfinity(current)
                || Double.IsNaN(previous) || Double.IsInfinity(previous)
                || current <= 0 || previous <= 0)
                return;
            double median = Median();
            bool high = current > median, low = current <= median;

            int m1 = 0, m2 = 0, m3 = 0, m4 = 0;
            if (EnableModel1 && low)
            {
                if (fast[0] > slow[0] && fast[1] <= slow[1]) m1 = 1;
                else if (fast[0] < slow[0] && fast[1] >= slow[1]) m1 = -1;
            }
            if (EnableModel2 && high)
            {
                double roc0 = (Close[0] - Close[RocLookback]) / current;
                double roc1 = (Close[1] - Close[RocLookback + 1]) / previous;
                if (roc1 >= -RocThreshold && roc0 < -RocThreshold) m2 = 1;
                else if (roc1 <= RocThreshold && roc0 > RocThreshold) m2 = -1;
            }
            if (EnableModel3 && Close[1] >= bb.Lower[1]
                && Close[0] < bb.Lower[0]) m3 = -1;
            if (EnableModel4 && low)
            {
                double body = Close[0] - Open[0];
                if (body >= ImpulseBodyATR * current) m4 = 1;
                else if (-body >= ImpulseBodyATR * current) m4 = -1;
            }

            int direction = 0, model = 0;
            if (m1 != 0) { model = 1; direction = m1; }
            else if (m2 != 0) { model = 2; direction = m2; }
            else if (m3 != 0) { model = 3; direction = m3; }
            else if (m4 != 0) { model = 4; direction = m4; }
            if (model == 0) return;

            double multiplier = model == 1 ? StopM1
                : model == 2 ? StopM2 : model == 3 ? StopM3 : StopM4;
            int stopTicks = Math.Max(1, (int)Math.Ceiling(
                Math.Max(MinimumStopPoints, current * multiplier) / TickSize - 1e-10));
            int targetTicks = Math.Max(1, (int)Math.Round(
                stopTicks * TargetRR, MidpointRounding.AwayFromZero));
            string id = "4M|" + Instrument.FullName + "|" +
                Time[0].Ticks + "|M" + model + "|" + (direction == 1 ? "L" : "S");
            var signal = new TradeSignal
            {
                Id = id,
                StrategyId = "MNQ-FourModel-M" + model,
                Instrument = Instrument.FullName,
                ExposureGroup = "NQ",
                TradingDay = Time[0].ToString("yyyy-MM-dd"),
                Direction = direction == 1 ? TradeSide.Long : TradeSide.Short,
                CreatedUtc = DateTime.UtcNow,
                StopPoints = (decimal)(stopTicks * TickSize),
                TargetPoints = (decimal)(targetTicks * TickSize),
                TickSize = (decimal)TickSize,
                PointValue = (decimal)Instrument.MasterInstrument.PointValue,
                RoundTripCommissionPerContract = (decimal)CommissionRT,
                ExpectedSlippageTicksPerSide = (decimal)SlippageTicksPerSide,
                // News/calendar permissions are NOT inferred from OHLCV.
                SessionAndNewsVerified = false
            };
            // No EnterLong, EnterShort, CreateOrder, Submit or bracket calls.
            lastBar = CurrentBar;
            SignalBus.Publish(signal);
        }

        [NinjaScriptProperty] [Display(Name="Enable EMA cross", GroupName="1 Models", Order=1)]
        public bool EnableModel1 { get; set; }
        [NinjaScriptProperty] [Display(Name="Enable ROC fade", GroupName="1 Models", Order=2)]
        public bool EnableModel2 { get; set; }
        [NinjaScriptProperty] [Display(Name="Enable Bollinger short", GroupName="1 Models", Order=3)]
        public bool EnableModel3 { get; set; }
        [NinjaScriptProperty] [Display(Name="Enable impulse", GroupName="1 Models", Order=4)]
        public bool EnableModel4 { get; set; }

        [NinjaScriptProperty] [Range(1,500)]
        [Display(Name="Fast EMA period", GroupName="2 Indicators", Order=1)]
        public int FastPeriod { get; set; }
        [NinjaScriptProperty] [Range(1,500)]
        [Display(Name="Slow EMA period", GroupName="2 Indicators", Order=2)]
        public int SlowPeriod { get; set; }
        [NinjaScriptProperty] [Range(1,100)]
        [Display(Name="ROC lookback", GroupName="2 Indicators", Order=3)]
        public int RocLookback { get; set; }
        [NinjaScriptProperty] [Range(0.1,20)]
        [Display(Name="ROC threshold", GroupName="2 Indicators", Order=4)]
        public double RocThreshold { get; set; }
        [NinjaScriptProperty] [Range(2,500)]
        [Display(Name="Bollinger period", GroupName="2 Indicators", Order=5)]
        public int BollingerPeriod { get; set; }
        [NinjaScriptProperty] [Range(0.1,10)]
        [Display(Name="Bollinger sigma", GroupName="2 Indicators", Order=6)]
        public double BollingerStdDev { get; set; }
        [NinjaScriptProperty] [Range(0.1,20)]
        [Display(Name="Impulse body x ATR", GroupName="2 Indicators", Order=7)]
        public double ImpulseBodyATR { get; set; }
        [NinjaScriptProperty] [Range(1,200)]
        [Display(Name="Wilder ATR period", GroupName="2 Indicators", Order=8)]
        public int AtrPeriod { get; set; }
        [NinjaScriptProperty] [Range(3,500)]
        [Display(Name="ATR median bars", GroupName="2 Indicators", Order=9)]
        public int MedianBars { get; set; }

        [NinjaScriptProperty] [Range(0.1,30)]
        [Display(Name="M1 stop x ATR", GroupName="3 Risk", Order=1)]
        public double StopM1 { get; set; }
        [NinjaScriptProperty] [Range(0.1,30)]
        [Display(Name="M2 stop x ATR", GroupName="3 Risk", Order=2)]
        public double StopM2 { get; set; }
        [NinjaScriptProperty] [Range(0.1,30)]
        [Display(Name="M3 stop x ATR", GroupName="3 Risk", Order=3)]
        public double StopM3 { get; set; }
        [NinjaScriptProperty] [Range(0.1,30)]
        [Display(Name="M4 stop x ATR", GroupName="3 Risk", Order=4)]
        public double StopM4 { get; set; }
        [NinjaScriptProperty] [Range(0.1,20)]
        [Display(Name="Target / stop", GroupName="3 Risk", Order=5)]
        public double TargetRR { get; set; }
        [NinjaScriptProperty] [Range(0.25,100)]
        [Display(Name="Min stop points", GroupName="3 Risk", Order=6)]
        public double MinimumStopPoints { get; set; }

        [NinjaScriptProperty] [Range(0,235959)]
        [Display(Name="Entry start ET", GroupName="4 Hours", Order=1)]
        public int EntryStartET { get; set; }
        [NinjaScriptProperty] [Range(0,235959)]
        [Display(Name="Last signal ET", GroupName="4 Hours", Order=2)]
        public int LastSignalET { get; set; }
        [NinjaScriptProperty] [Range(0,235959)]
        [Display(Name="Session end ET", GroupName="4 Hours", Order=3)]
        public int SessionEndET { get; set; }
        [NinjaScriptProperty] [Range(0,100)]
        [Display(Name="Commission round-trip", GroupName="5 Costs", Order=1)]
        public double CommissionRT { get; set; }
        [NinjaScriptProperty] [Range(0,100)]
        [Display(Name="Slippage ticks/side", GroupName="5 Costs", Order=2)]
        public double SlippageTicksPerSide { get; set; }
    }
}
