// F9DonchianBreakout.cs
// Simple MNQ 1-minute Donchian breakout. Research only.
// Use a CME index-futures ETH data template with Eastern Time in NT8.
// Signals use completed bars; market entries fill on the next bar.
// No secondary data series, custom indicators, or order event machinery.

using System;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;

namespace NinjaTrader.NinjaScript.Strategies
{
    public class F9DonchianBreakout : Strategy
    {
        private ATR atr;
        private int lastEntryBar = -1;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "Donchian Breakout";
                Description = "F9: MNQ M1 closes outside previous N-bar Donchian extremes, with Wilder ATR stop/target and fixed-dollar sizing.";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.AllEntries;
                BarsRequiredToTrade = 20;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 60;
                StartBehavior = StartBehavior.WaitUntilFlat;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                ConnectionLossHandling = ConnectionLossHandling.StopStrategy;
                NumberRestartAttempts = 0;
                IsInstantiatedOnEachOptimizationIteration = true;

                EnableLongs = true;
                EnableShorts = true;
                DonchianLookback = 8;
                ATRPeriod = 14;
                StopATRMultiplier = 2.5;
                TargetATRMultiplier = 3.75;

                RiskDollars = 200.0;
                MaxContracts = 10;
                CostReservePerContract = 2.50;
                EntryStartET = 30000;
                SessionEndET = 160000;
                LastEntryET = 155600;
                FlattenET = 155800;
                PrintEntries = true;
            }
            else if (State == State.DataLoaded)
            {
                atr = ATR(ATRPeriod); // NinjaTrader's ATR uses Wilder smoothing.
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0
                || BarsPeriod.BarsPeriodType != BarsPeriodType.Minute
                || BarsPeriod.Value != 1
                || Instrument.MasterInstrument.Name != "MNQ"
                || TickSize <= 0)
                return;

            if (CurrentBar < Math.Max(DonchianLookback + 1, ATRPeriod + 1))
                return;

            int clock = ToTime(Time[0]); // NinjaTrader time zone must be ET.

            // Market exit on the completed 15:58 bar ordinarily fills
            // at 15:59. Native session-close exit is a secondary fallback.
            if (clock >= FlattenET && clock <= SessionEndET)
            {
                if (Position.MarketPosition == MarketPosition.Long)
                    ExitLong("F9TimeExit", "F9Long");
                else if (Position.MarketPosition == MarketPosition.Short)
                    ExitShort("F9TimeExit", "F9Short");
                return;
            }

            if (clock <= EntryStartET
                || clock > LastEntryET
                || clock >= SessionEndET
                || Position.MarketPosition != MarketPosition.Flat
                || CurrentBar == lastEntryBar)
                return;

            // Only the PRIOR eight completed M1 highs/lows. The signal
            // candle's high/low is deliberately excluded (no lookahead).
            double priorHigh = High[1];
            double priorLow = Low[1];
            for (int i = 2; i <= DonchianLookback; i++)
            {
                if (High[i] > priorHigh) priorHigh = High[i];
                if (Low[i] < priorLow) priorLow = Low[i];
            }

            bool goLong = EnableLongs && Close[0] > priorHigh;
            bool goShort = EnableShorts && Close[0] < priorLow;
            if (!goLong && !goShort) return;

            double signalATR = atr[0];
            if (double.IsNaN(signalATR) || double.IsInfinity(signalATR)
                || signalATR <= 0) return;

            int stopTicks = Math.Max(1, (int)Math.Round(
                StopATRMultiplier * signalATR / TickSize,
                MidpointRounding.AwayFromZero));
            int targetTicks = Math.Max(1, (int)Math.Round(
                TargetATRMultiplier * signalATR / TickSize,
                MidpointRounding.AwayFromZero));

            double riskPerContract = stopTicks * TickSize
                * Instrument.MasterInstrument.PointValue
                + CostReservePerContract;
            int quantity = (int)Math.Min((double)MaxContracts,
                Math.Floor(RiskDollars / riskPerContract));
            if (quantity < 1) return; // Never exceed planned cash risk.

            string signal = goLong ? "F9Long" : "F9Short";
            SetStopLoss(signal, CalculationMode.Ticks, stopTicks, false);
            SetProfitTarget(signal, CalculationMode.Ticks, targetTicks);

            lastEntryBar = CurrentBar;
            if (PrintEntries)
                Print("[F9_ENTRY] " + Time[0].ToString("yyyy-MM-dd HH:mm")
                    + " side=" + (goLong ? "LONG" : "SHORT")
                    + " qty=" + quantity
                    + " close=" + Close[0].ToString("F2")
                    + " priorHigh=" + priorHigh.ToString("F2")
                    + " priorLow=" + priorLow.ToString("F2")
                    + " ATR=" + signalATR.ToString("F2")
                    + " stopTicks=" + stopTicks
                    + " targetTicks=" + targetTicks);

            if (goLong) EnterLong(quantity, signal);
            else EnterShort(quantity, signal);
        }

        [NinjaScriptProperty]
        [Display(Name = "Enable longs", GroupName = "01 Breakout", Order = 1)]
        public bool EnableLongs { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Enable shorts", GroupName = "01 Breakout", Order = 2)]
        public bool EnableShorts { get; set; }

        [NinjaScriptProperty]
        [Range(1, 500)]
        [Display(Name = "Donchian previous bars", GroupName = "01 Breakout", Order = 3)]
        public int DonchianLookback { get; set; }

        [NinjaScriptProperty]
        [Range(1, 200)]
        [Display(Name = "Wilder ATR period", GroupName = "02 ATR / Risk", Order = 1)]
        public int ATRPeriod { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 30.0)]
        [Display(Name = "Stop x ATR", GroupName = "02 ATR / Risk", Order = 2)]
        public double StopATRMultiplier { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 30.0)]
        [Display(Name = "Target x ATR", GroupName = "02 ATR / Risk", Order = 3)]
        public double TargetATRMultiplier { get; set; }

        [NinjaScriptProperty]
        [Range(1.0, 1000000.0)]
        [Display(Name = "Planned risk dollars", GroupName = "02 ATR / Risk", Order = 4)]
        public double RiskDollars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Max MNQ contracts", GroupName = "02 ATR / Risk", Order = 5)]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 1000.0)]
        [Display(Name = "Sizing cost reserve per contract USD", GroupName = "02 ATR / Risk", Order = 6)]
        public double CostReservePerContract { get; set; }

        [NinjaScriptProperty]
        [Range(0, 235959)]
        [Display(Name = "Entry starts ET HHmmss", GroupName = "03 Session", Order = 1)]
        public int EntryStartET { get; set; }

        [NinjaScriptProperty]
        [Range(0, 235959)]
        [Display(Name = "Session ends ET HHmmss", GroupName = "03 Session", Order = 2)]
        public int SessionEndET { get; set; }

        [NinjaScriptProperty]
        [Range(0, 235959)]
        [Display(Name = "Last entry ET HHmmss", GroupName = "03 Session", Order = 3)]
        public int LastEntryET { get; set; }

        [NinjaScriptProperty]
        [Range(0, 235959)]
        [Display(Name = "Flatten ET HHmmss", GroupName = "03 Session", Order = 4)]
        public int FlattenET { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Print entry signals", GroupName = "04 Diagnostics", Order = 1)]
        public bool PrintEntries { get; set; }
    }
}
