// F5FairPriceTheoryStrategy.cs
// CLEAN REBUILD: standalone MNQ M1 fair-price continuation and reversion.
// Only completed OHLCV bars + built-in NinjaTrader ATR. No custom CSV,
// no accounting locks, no extra data series and no trailing/partial exits.
// Research only. Set NinjaTrader Tools > Options > General > Time zone
// to Eastern Time; use CME US Index Futures ETH historical data.

using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;

namespace NinjaTrader.NinjaScript.Strategies
{
    public enum F5SimpleConfirmation
    {
        Either = 0,
        DisplacementOnly = 1,
        StructureBreakOnly = 2,
        Both = 3
    }

    public class F5FairPriceTheoryStrategy : Strategy
    {
        private ATR atr;
        private DateTime date = DateTime.MinValue;
        private DateTime sessionDate = DateTime.MinValue;
        private int activeSession;           // 1 Asia, 2 London, 3 NY AM, 4 NY PM
        private int sessionFirstBar = -1;
        private int sessionEntries, dayEntries, lastOrderBar = -100;
        private double fairPrice;
        private bool extendedAbove, extendedBelow;
        private double confirmedHigh = double.NaN, confirmedLow = double.NaN;
        private int highPivotBar = -1, lowPivotBar = -1;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "F5FairPriceTheoryStrategy";
                Description = "Simple MNQ M1 fair-price continuation and reversion using displacement or confirmed BOS.";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.AllEntries;
                BarsRequiredToTrade = 25;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 60;
                IsInstantiatedOnEachOptimizationIteration = true;
                StartBehavior = StartBehavior.WaitUntilFlat;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                ConnectionLossHandling = ConnectionLossHandling.StopStrategy;
                NumberRestartAttempts = 0;

                EnableAsia = true;
                EnableLondon = true;
                EnableNYAM = true;
                EnableNYPM = true;
                AsiaStart = 200000;
                AsiaEnd = 230000;
                LondonStart = 30000;
                LondonEnd = 60000;
                NYAMStart = 93000;
                NYAMEnd = 113000;
                NYPMStart = 140000;
                NYPMEnd = 160000;

                EnableContinuation = true;
                EnableReversion = true;
                ContinuationMinutes = 30;
                ReversionStartMinutes = 10;
                ContinuationDistancePoints = 5.0;
                ReversionExtensionPoints = 10.0;
                Confirmation = F5SimpleConfirmation.Either;
                SwingStrength = 2;
                SwingLookbackBars = 90;
                MinBodyFraction = 0.50;

                FixedStopPoints = 25.0;
                UseATRStop = false;
                ATRPeriod = 14;
                ATRStopMultiplier = 1.5;
                TargetRR = 1.5;
                FixedRiskDollars = 100.0;
                MaxContracts = 10;
                CostReservePerContract = 0.0;
                MaxTradesPerDay = 12;
                MaxTradesPerSession = 6;
            }
            else if (State == State.DataLoaded)
            {
                atr = ATR(ATRPeriod);
            }
        }

        private bool InWindow(int time, int start, int end)
        {
            // All windows are defined in EASTERN clock time.
            // End-stamped M1 bar 09:31 is the 09:30 opening minute.
            // Crossing-midnight windows are intentionally unsupported.
            return start < end && time > start && time <= end;
        }

        private int GetSession(int time, out int end)
        {
            end = 0;
            if (EnableNYAM && InWindow(time, NYAMStart, NYAMEnd))
            { end = NYAMEnd; return 3; }
            if (EnableNYPM && InWindow(time, NYPMStart, NYPMEnd))
            { end = NYPMEnd; return 4; }
            if (EnableLondon && InWindow(time, LondonStart, LondonEnd))
            { end = LondonEnd; return 2; }
            if (EnableAsia && InWindow(time, AsiaStart, AsiaEnd))
            { end = AsiaEnd; return 1; }
            return 0;
        }

        private void ExitForSessionEnd()
        {
            if (Position.MarketPosition == MarketPosition.Long)
                ExitLong("F5SessionClose", "F5Long");
            else if (Position.MarketPosition == MarketPosition.Short)
                ExitShort("F5SessionClose", "F5Short");
        }

        private void UpdateConfirmedPivots()
        {
            int n = SwingStrength;
            if (CurrentBar < 2 * n) return;

            // A pivot at n bars ago needs n completed bars on the right.
            // Signal evaluation happens BEFORE this method is called, so
            // a newly confirmed pivot can only be traded on the NEXT bar.
            bool high = true, low = true;
            for (int j = 1; j <= n; j++)
            {
                if (High[n] <= High[n + j] || High[n] < High[n - j])
                    high = false;
                if (Low[n] >= Low[n + j] || Low[n] > Low[n - j])
                    low = false;
            }
            if (high && !low)
            {
                confirmedHigh = High[n];
                highPivotBar = CurrentBar - n;
            }
            else if (low && !high)
            {
                confirmedLow = Low[n];
                lowPivotBar = CurrentBar - n;
            }
        }

        private bool IsDisplacement(int direction)
        {
            double range = High[0] - Low[0];
            if (range <= 0) return false;

            double body = Math.Abs(Close[0] - Open[0]);
            if (body < MinBodyFraction * range) return false;

            return direction == 1
                ? Close[0] > Open[0] && Close[0] >= High[1] + TickSize - 1e-9
                : Close[0] < Open[0] && Close[0] <= Low[1] - TickSize + 1e-9;
        }

        private bool IsStructureBreak(int direction)
        {
            if (direction == 1)
                return highPivotBar >= 0
                    && CurrentBar - highPivotBar <= SwingLookbackBars
                    && Close[1] <= confirmedHigh
                    && Close[0] >= confirmedHigh + TickSize - 1e-9;

            return lowPivotBar >= 0
                && CurrentBar - lowPivotBar <= SwingLookbackBars
                && Close[1] >= confirmedLow
                && Close[0] <= confirmedLow - TickSize + 1e-9;
        }

        private bool EntryConfirmed(int direction)
        {
            bool displacement = IsDisplacement(direction);
            bool bos = IsStructureBreak(direction);
            if (Confirmation == F5SimpleConfirmation.Both)
                return displacement && bos;
            if (Confirmation == F5SimpleConfirmation.DisplacementOnly)
                return displacement;
            if (Confirmation == F5SimpleConfirmation.StructureBreakOnly)
                return bos;
            return displacement || bos;
        }

        private void Submit(int direction)
        {
            double distance = UseATRStop
                ? ATRStopMultiplier * atr[0] : FixedStopPoints;
            if (double.IsNaN(distance) || double.IsInfinity(distance)
                || distance < TickSize) return;

            double entryReference = Close[0];
            double stop = Instrument.MasterInstrument.RoundToTickSize(
                entryReference - direction * distance);
            double riskPoints = direction == 1
                ? entryReference - stop : stop - entryReference;
            if (riskPoints < TickSize - 1e-9) return;

            double perContract = riskPoints * Instrument.MasterInstrument.PointValue
                + CostReservePerContract;
            if (perContract <= 0) return;

            int contracts = (int)Math.Floor(Math.Min(
                (double)MaxContracts, FixedRiskDollars / perContract));
            if (contracts < 1) return;

            double target = Instrument.MasterInstrument.RoundToTickSize(
                entryReference + direction * TargetRR * riskPoints);
            if (direction == 1 ? target <= entryReference : target >= entryReference)
                return;

            string name = direction == 1 ? "F5Long" : "F5Short";
            SetStopLoss(name, CalculationMode.Price, stop, false);
            SetProfitTarget(name, CalculationMode.Price, target);

            // Reserve a bar to avoid duplicate submissions while market
            // orders execute. Managed stop and target bracket the fill.
            lastOrderBar = CurrentBar;
            dayEntries++;
            sessionEntries++;
            Print("[F5_ENTRY] " + Time[0].ToString("yyyy-MM-dd HH:mm")
                + " session=" + activeSession
                + " side=" + name + " qty=" + contracts
                + " fair=" + fairPrice + " signal=" + entryReference
                + " stop=" + stop + " target=" + target
                + " plannedRiskDollars=" + riskPoints
                    * Instrument.MasterInstrument.PointValue * contracts);

            if (direction == 1) EnterLong(contracts, name);
            else EnterShort(contracts, name);
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0
                || BarsPeriod.BarsPeriodType != BarsPeriodType.Minute
                || BarsPeriod.Value != 1
                || Instrument.MasterInstrument.Name != "MNQ")
                return;

            int warmup = Math.Max(ATRPeriod + 1, 2 * SwingStrength + 2);
            if (CurrentBar < warmup) return;

            if (date != Time[0].Date)
            {
                date = Time[0].Date;
                dayEntries = 0;
            }

            int clock = ToTime(Time[0]);
            int ending;
            int session = GetSession(clock, out ending);

            if (session == 0)
            {
                activeSession = 0;
                ExitForSessionEnd();
                UpdateConfirmedPivots();
                return;
            }

            if (session != activeSession || sessionDate != Time[0].Date)
            {
                activeSession = session;
                sessionDate = Time[0].Date;
                sessionFirstBar = CurrentBar;
                sessionEntries = 0;
                fairPrice = Open[0]; // first available M1 opening price
                extendedAbove = false;
                extendedBelow = false;
            }

            // Never enter on the session's opening candle or its final bar.
            if (CurrentBar == sessionFirstBar || clock >= ending)
            {
                if (clock >= ending) ExitForSessionEnd();
                UpdateConfirmedPivots();
                return;
            }

            // Record extensions using only bars that have actually closed.
            if (High[0] >= fairPrice + ReversionExtensionPoints)
                extendedAbove = true;
            if (Low[0] <= fairPrice - ReversionExtensionPoints)
                extendedBelow = true;

            int minutes = CurrentBar - sessionFirstBar;
            if (Position.MarketPosition == MarketPosition.Flat
                && CurrentBar > lastOrderBar + 1
                && dayEntries < MaxTradesPerDay
                && sessionEntries < MaxTradesPerSession)
            {
                int direction = 0;

                // Continuation: follow price moving away from opening fair price.
                if (EnableContinuation && minutes <= ContinuationMinutes)
                {
                    if (Close[0] >= fairPrice + ContinuationDistancePoints
                        && EntryConfirmed(1))
                        direction = 1;
                    else if (Close[0] <= fairPrice - ContinuationDistancePoints
                        && EntryConfirmed(-1))
                        direction = -1;
                }

                // Reversion: reversal candle points back toward fair price.
                // Unlike the previous version, the target need NOT fit
                // wholly before fair; it can extend beyond the anchor.
                if (direction == 0 && EnableReversion
                    && minutes >= ReversionStartMinutes)
                {
                    if (extendedBelow && Close[0] < fairPrice
                        && EntryConfirmed(1))
                        direction = 1;
                    else if (extendedAbove && Close[0] > fairPrice
                        && EntryConfirmed(-1))
                        direction = -1;
                }

                if (direction != 0) Submit(direction);
            }

            UpdateConfirmedPivots();
        }

        [NinjaScriptProperty]
        [Display(Name="Enable Asia", GroupName="01 Sessions", Order=1)]
        public bool EnableAsia { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Enable London", GroupName="01 Sessions", Order=2)]
        public bool EnableLondon { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Enable NY AM", GroupName="01 Sessions", Order=3)]
        public bool EnableNYAM { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Enable NY PM", GroupName="01 Sessions", Order=4)]
        public bool EnableNYPM { get; set; }

        [NinjaScriptProperty]
        [Range(0,235900)]
        [Display(Name="Asia start ET HHmmss", GroupName="01 Sessions", Order=5)]
        public int AsiaStart { get; set; }

        [NinjaScriptProperty]
        [Range(0,235900)]
        [Display(Name="Asia end ET HHmmss", GroupName="01 Sessions", Order=6)]
        public int AsiaEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0,235900)]
        [Display(Name="London start ET HHmmss", GroupName="01 Sessions", Order=7)]
        public int LondonStart { get; set; }

        [NinjaScriptProperty]
        [Range(0,235900)]
        [Display(Name="London end ET HHmmss", GroupName="01 Sessions", Order=8)]
        public int LondonEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0,235900)]
        [Display(Name="NY AM start ET HHmmss", GroupName="01 Sessions", Order=9)]
        public int NYAMStart { get; set; }

        [NinjaScriptProperty]
        [Range(0,235900)]
        [Display(Name="NY AM end ET HHmmss", GroupName="01 Sessions", Order=10)]
        public int NYAMEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0,235900)]
        [Display(Name="NY PM start ET HHmmss", GroupName="01 Sessions", Order=11)]
        public int NYPMStart { get; set; }

        [NinjaScriptProperty]
        [Range(0,235900)]
        [Display(Name="NY PM end ET HHmmss", GroupName="01 Sessions", Order=12)]
        public int NYPMEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Enable continuation", GroupName="02 Entries", Order=1)]
        public bool EnableContinuation { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Enable reversion", GroupName="02 Entries", Order=2)]
        public bool EnableReversion { get; set; }

        [NinjaScriptProperty]
        [Range(1,180)]
        [Display(Name="Continuation minutes", GroupName="02 Entries", Order=3)]
        public int ContinuationMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(1,180)]
        [Display(Name="Start reversion after minute", GroupName="02 Entries", Order=4)]
        public int ReversionStartMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(0.0,500.0)]
        [Display(Name="Continuation departure points", GroupName="02 Entries", Order=5)]
        public double ContinuationDistancePoints { get; set; }

        [NinjaScriptProperty]
        [Range(0.25,500.0)]
        [Display(Name="Reversion extension points", GroupName="02 Entries", Order=6)]
        public double ReversionExtensionPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Confirmation method", GroupName="02 Entries", Order=7)]
        public F5SimpleConfirmation Confirmation { get; set; }

        [NinjaScriptProperty]
        [Range(1,10)]
        [Display(Name="Confirmed pivot strength", GroupName="02 Entries", Order=8)]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(10,1000)]
        [Display(Name="Pivot lookback bars", GroupName="02 Entries", Order=9)]
        public int SwingLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Range(0.0,1.0)]
        [Display(Name="Minimum displacement body fraction", GroupName="02 Entries", Order=10)]
        public double MinBodyFraction { get; set; }

        [NinjaScriptProperty]
        [Range(0.25,1000.0)]
        [Display(Name="Fixed stop MNQ points", GroupName="03 Risk", Order=1)]
        public double FixedStopPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Use ATR-based stop instead", GroupName="03 Risk", Order=2)]
        public bool UseATRStop { get; set; }

        [NinjaScriptProperty]
        [Range(2,200)]
        [Display(Name="ATR stop period", GroupName="03 Risk", Order=3)]
        public int ATRPeriod { get; set; }

        [NinjaScriptProperty]
        [Range(0.1,20.0)]
        [Display(Name="ATR stop multiplier", GroupName="03 Risk", Order=4)]
        public double ATRStopMultiplier { get; set; }

        [NinjaScriptProperty]
        [Range(0.1,20.0)]
        [Display(Name="Target reward to risk", GroupName="03 Risk", Order=5)]
        public double TargetRR { get; set; }

        [NinjaScriptProperty]
        [Range(1.0,1000000.0)]
        [Display(Name="Fixed risk dollars", GroupName="03 Risk", Order=6)]
        public double FixedRiskDollars { get; set; }

        [NinjaScriptProperty]
        [Range(1,100)]
        [Display(Name="Max MNQ contracts", GroupName="03 Risk", Order=7)]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Range(0.0,1000.0)]
        [Display(Name="Cost reserve per contract", GroupName="03 Risk", Order=8)]
        public double CostReservePerContract { get; set; }

        [NinjaScriptProperty]
        [Range(1,100)]
        [Display(Name="Max submissions per ET day", GroupName="03 Risk", Order=9)]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Range(1,100)]
        [Display(Name="Max submissions per session", GroupName="03 Risk", Order=10)]
        public int MaxTradesPerSession { get; set; }
    }
}
