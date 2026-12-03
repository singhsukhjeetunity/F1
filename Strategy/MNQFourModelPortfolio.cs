// MNQFourModelPortfolio.cs
// Four independent MNQ M1 entry models, one shared strategy position.
// Research implementation; NOT NinjaTrader-compiled or backtested.
// Application time zone: Eastern (New York); use ETH 1-minute history.

using System;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;

namespace NinjaTrader.NinjaScript.Strategies
{
    public class MNQFourModelPortfolio : Strategy
    {
        private ATR atr;
        private EMA emaFast, emaSlow;
        private Bollinger bands;
        private double[] medianBuffer;
        private bool entryPending, orderFault;
        private int lastSubmittedBar = -1;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "MNQ Four-Model Portfolio";
                Description = "MNQ M1 EMA crossover, normalized ROC fade, Bollinger short breakout and impulse continuation, one shared position.";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.AllEntries;
                BarsRequiredToTrade = 0; // Explicit complete lookback guard below.
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 60;
                StartBehavior = StartBehavior.WaitUntilFlat;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                ConnectionLossHandling = ConnectionLossHandling.StopStrategy;
                NumberRestartAttempts = 0;
                IsInstantiatedOnEachOptimizationIteration = true;

                EnableEMACrossover = true;
                EMAFastPeriod = 12;
                EMASlowPeriod = 20;
                EMAStopATR = 3.0;

                EnableROCFade = true;
                ROCLookback = 2;
                ROCThreshold = 1.5;
                ROCStopATR = 2.5;

                EnableBollingerBreakout = true;
                BollingerPeriod = 20;
                BollingerStdDev = 1.0;
                BollingerStopATR = 3.0;

                EnableImpulseContinuation = true;
                ImpulseBodyATR = 1.0;
                ImpulseStopATR = 4.0;

                ATRPeriod = 14;
                ATRMedianLookback = 100;
                TakeProfitMultiple = 1.5;
                MinimumStopPoints = 2.0;
                RiskDollars = 1000.0;
                MaxMNQContracts = 20;
                CostReservePerContract = 3.50;

                EntryStartET = 0;
                SessionEndET = 160000;
                LastEntryET = 155600;
                FlattenET = 155800;
                PrintEntries = false;
            }
            else if (State == State.DataLoaded)
            {
                atr = ATR(ATRPeriod); // NinjaTrader uses Wilder ATR.
                emaFast = EMA(EMAFastPeriod);
                emaSlow = EMA(EMASlowPeriod);
                bands = Bollinger(BollingerStdDev, BollingerPeriod);
                medianBuffer = new double[ATRMedianLookback];
            }
        }

        private double CurrentATRMedian()
        {
            // Includes current COMPLETED ATR and previous N-1 ATR values.
            for (int i = 0; i < medianBuffer.Length; i++)
                medianBuffer[i] = atr[i];

            Array.Sort(medianBuffer);
            int n = medianBuffer.Length;
            return n % 2 == 1 ? medianBuffer[n / 2]
                : (medianBuffer[n / 2 - 1] + medianBuffer[n / 2]) / 2.0;
        }

        private void RequestSessionFlatten()
        {
            if (Position.MarketPosition == MarketPosition.Long)
                ExitLong("PortfolioSessionFlat");
            else if (Position.MarketPosition == MarketPosition.Short)
                ExitShort("PortfolioSessionFlat");
        }

        private int GetWarmupBarCount()
        {
            int indicatorWarmup = Math.Max(EMAFastPeriod,
                Math.Max(EMASlowPeriod, BollingerPeriod));
            int rocWarmup = ROCLookback + 1;
            return Math.Max(indicatorWarmup,
                Math.Max(rocWarmup, ATRPeriod + ATRMedianLookback));
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0
                || BarsPeriod.BarsPeriodType != BarsPeriodType.Minute
                || BarsPeriod.Value != 1
                || Instrument.MasterInstrument.Name != "MNQ"
                || TickSize <= 0)
                return;

            int clock = ToTime(Time[0]); // Set NT8 application time zone to ET.

            // This session closes at 16:00 ET, even when the underlying
            // ETH data series continues past 16:00.
            if (clock >= FlattenET && clock < 170000)
            {
                if (Position.MarketPosition != MarketPosition.Flat)
                    RequestSessionFlatten();
                return;
            }

            // Entries are limited by time; INDICATORS are not.
            // Every available overnight bar updates EMA, ATR and Bands.
            if (clock <= EntryStartET || clock > LastEntryET
                || clock >= SessionEndET
                || CurrentBar < GetWarmupBarCount()
                || Position.MarketPosition != MarketPosition.Flat
                || entryPending || orderFault || CurrentBar == lastSubmittedBar)
                return;

            double currentATR = atr[0];
            double previousATR = atr[1];
            if (double.IsNaN(currentATR) || currentATR <= 0
                || double.IsNaN(previousATR) || previousATR <= 0)
                return;

            double median = CurrentATRMedian();
            bool highRegime = currentATR > median;
            bool lowRegime = currentATR <= median;

            // Model 1: EMA12 / EMA20 cross, LOW volatility only.
            int signal1 = 0;
            if (EnableEMACrossover && lowRegime)
            {
                if (emaFast[0] > emaSlow[0] && emaFast[1] <= emaSlow[1])
                    signal1 = 1;
                else if (emaFast[0] < emaSlow[0] && emaFast[1] >= emaSlow[1])
                    signal1 = -1;
            }

            // Model 2: normalized 2-bar ROC crosses extreme, HIGH regime.
            int signal2 = 0;
            if (EnableROCFade && highRegime)
            {
                double rocNow = (Close[0] - Close[ROCLookback]) / currentATR;
                double rocPrev = (Close[1] - Close[ROCLookback + 1]) / previousATR;
                if (rocPrev >= -ROCThreshold && rocNow < -ROCThreshold)
                    signal2 = 1;
                else if (rocPrev <= ROCThreshold && rocNow > ROCThreshold)
                    signal2 = -1;
            }

            // Model 3: SHORT only, close crosses below lower Bollinger band.
            int signal3 = 0;
            if (EnableBollingerBreakout
                && Close[1] >= bands.Lower[1]
                && Close[0] < bands.Lower[0])
                signal3 = -1;

            // Model 4: one large directional body, LOW regime.
            int signal4 = 0;
            if (EnableImpulseContinuation && lowRegime)
            {
                double body = Close[0] - Open[0];
                if (body >= ImpulseBodyATR * currentATR)
                    signal4 = 1;
                else if (-body >= ImpulseBodyATR * currentATR)
                    signal4 = -1;
            }

            // Fixed priority: 1 > 2 > 3 > 4.
            // Same-direction signals merge into ONE order. Opposing
            // lower-priority signals are ignored, never reversed/queued.
            int direction = 0, model = 0;
            if (signal1 != 0) { direction = signal1; model = 1; }
            else if (signal2 != 0) { direction = signal2; model = 2; }
            else if (signal3 != 0) { direction = signal3; model = 3; }
            else if (signal4 != 0) { direction = signal4; model = 4; }
            if (model == 0) return;

            double stopMultiplier = model == 1 ? EMAStopATR
                : model == 2 ? ROCStopATR
                : model == 3 ? BollingerStopATR : ImpulseStopATR;

            // Always at least MinimumStopPoints after tick rounding.
            int stopTicks = Math.Max(1, (int)Math.Ceiling(
                Math.Max(MinimumStopPoints, currentATR * stopMultiplier)
                / TickSize - 1e-10));
            int targetTicks = Math.Max(1, (int)Math.Round(
                stopTicks * TakeProfitMultiple,
                MidpointRounding.AwayFromZero));

            // $2 per MNQ point, $0.50/tick; read actual instrument point
            // value to keep sizing correct for the selected contract.
            double oneContractRisk = stopTicks * TickSize
                * Instrument.MasterInstrument.PointValue
                + CostReservePerContract;
            if (oneContractRisk <= 0) return;
            int quantity = (int)Math.Min((double)MaxMNQContracts,
                Math.Floor(RiskDollars / oneContractRisk));
            if (quantity < 1) return; // Do not force unaffordable trades.

            string signal = "P" + model + (direction == 1 ? "L" : "S");
            SetStopLoss(signal, CalculationMode.Ticks, stopTicks, false);
            SetProfitTarget(signal, CalculationMode.Ticks, targetTicks);

            // Set the single entry lock before submitting the order.
            entryPending = true;
            lastSubmittedBar = CurrentBar;
            if (PrintEntries)
                Print("[PORTFOLIO_ENTRY] " + Time[0].ToString("yyyy-MM-dd HH:mm")
                    + " M" + model + " " + (direction == 1 ? "LONG" : "SHORT")
                    + " qty=" + quantity + " ATR=" + currentATR.ToString("F2")
                    + " median=" + median.ToString("F2")
                    + " stopTicks=" + stopTicks + " targetTicks=" + targetTicks);

            if (direction == 1) EnterLong(quantity, signal);
            else EnterShort(quantity, signal);
        }

        protected override void OnOrderUpdate(
            Order order, double limitPrice, double stopPrice, int quantity,
            int filled, double averageFillPrice, OrderState orderState,
            DateTime time, ErrorCode error, string comment)
        {
            if (order == null) return;
            if (orderState == OrderState.Rejected || error != ErrorCode.NoError)
            {
                orderFault = true;
                entryPending = false;
                Print("[PORTFOLIO_ORDER_ERROR] " + time + " " + order.Name
                    + " " + orderState + " " + error + " " + comment);
            }

            if (order.Name.Length == 3 && order.Name[0] == 'P'
                && (order.OrderAction == OrderAction.Buy
                    || order.OrderAction == OrderAction.SellShort)
                && (orderState == OrderState.Filled
                    || orderState == OrderState.Cancelled
                    || orderState == OrderState.Rejected))
            {
                entryPending = false;
                if (orderState == OrderState.Cancelled)
                {
                    orderFault = true; // Investigate failed entry.
                    Print("[PORTFOLIO_ORDER_ERROR] Entry cancelled: " + order.Name);
                }
            }
        }

        [NinjaScriptProperty]
        [Display(Name="Enable EMA Crossover", GroupName="01 Model 1", Order=1)]
        public bool EnableEMACrossover { get; set; }
        [NinjaScriptProperty]
        [Range(1,500)]
        [Display(Name="Fast EMA", GroupName="01 Model 1", Order=2)]
        public int EMAFastPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(1,500)]
        [Display(Name="Slow EMA", GroupName="01 Model 1", Order=3)]
        public int EMASlowPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30.0)]
        [Display(Name="Stop x ATR", GroupName="01 Model 1", Order=4)]
        public double EMAStopATR { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Enable ROC Fade", GroupName="02 Model 2", Order=1)]
        public bool EnableROCFade { get; set; }
        [NinjaScriptProperty]
        [Range(1,100)]
        [Display(Name="ROC close lookback", GroupName="02 Model 2", Order=2)]
        public int ROCLookback { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30.0)]
        [Display(Name="Absolute ROC threshold", GroupName="02 Model 2", Order=3)]
        public double ROCThreshold { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30.0)]
        [Display(Name="Stop x ATR", GroupName="02 Model 2", Order=4)]
        public double ROCStopATR { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Enable Bollinger Breakout Short", GroupName="03 Model 3", Order=1)]
        public bool EnableBollingerBreakout { get; set; }
        [NinjaScriptProperty]
        [Range(2,500)]
        [Display(Name="Bollinger length", GroupName="03 Model 3", Order=2)]
        public int BollingerPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,10.0)]
        [Display(Name="Bollinger standard deviations", GroupName="03 Model 3", Order=3)]
        public double BollingerStdDev { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30.0)]
        [Display(Name="Stop x ATR", GroupName="03 Model 3", Order=4)]
        public double BollingerStopATR { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Enable Impulse Continuation", GroupName="04 Model 4", Order=1)]
        public bool EnableImpulseContinuation { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,20.0)]
        [Display(Name="Body minimum x ATR", GroupName="04 Model 4", Order=2)]
        public double ImpulseBodyATR { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30.0)]
        [Display(Name="Stop x ATR", GroupName="04 Model 4", Order=3)]
        public double ImpulseStopATR { get; set; }

        [NinjaScriptProperty]
        [Range(1,200)]
        [Display(Name="Wilder ATR period", GroupName="05 Common", Order=1)]
        public int ATRPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(3,500)]
        [Display(Name="Rolling ATR median bars", GroupName="05 Common", Order=2)]
        public int ATRMedianLookback { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,20.0)]
        [Display(Name="Target / stop distance", GroupName="05 Common", Order=3)]
        public double TakeProfitMultiple { get; set; }
        [NinjaScriptProperty]
        [Range(0.25,100.0)]
        [Display(Name="Minimum stop points", GroupName="05 Common", Order=4)]
        public double MinimumStopPoints { get; set; }
        [NinjaScriptProperty]
        [Range(1,1000000)]
        [Display(Name="Planned risk dollars", GroupName="05 Common", Order=5)]
        public double RiskDollars { get; set; }
        [NinjaScriptProperty]
        [Range(1,100)]
        [Display(Name="Maximum MNQ contracts", GroupName="05 Common", Order=6)]
        public int MaxMNQContracts { get; set; }
        [NinjaScriptProperty]
        [Range(0,1000)]
        [Display(Name="Reserve / contract USD (sizing only)", GroupName="05 Common", Order=7)]
        public double CostReservePerContract { get; set; }

        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="Entry start ET HHmmss", GroupName="06 Session", Order=1)]
        public int EntryStartET { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="Session end ET HHmmss", GroupName="06 Session", Order=2)]
        public int SessionEndET { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="Last entry ET HHmmss", GroupName="06 Session", Order=3)]
        public int LastEntryET { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="Flatten ET HHmmss", GroupName="06 Session", Order=4)]
        public int FlattenET { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Print entry diagnostics", GroupName="07 Diagnostics", Order=1)]
        public bool PrintEntries { get; set; }
    }
}
