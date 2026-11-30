// F4QCTrendStrategy.cs
// MNQ M3 Chandelier-style trend flip, an independent QC Trend approximation.
// Uses completed OHLCV bars only. NOT the proprietary Smart Trail formula.
// Research ONLY: not NinjaTrader-compiled or Sim101 validated.
// Set NinjaTrader application timezone to Eastern / New York.

using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;

namespace NinjaTrader.NinjaScript.Strategies
{
    public class F4QCTrendStrategy : Strategy
    {
        private const string LongName = "F4Long";
        private const string ShortName = "F4Short";
        private ATR trailAtr, stopAtr;
        private MAX highest;
        private MIN lowest;
        private int trend; // +1 bull, -1 bear, 0 uninitialized
        private double ratchet = double.NaN;
        private DateTime nyDate = DateTime.MinValue;
        private DateTime startupBlockedDate = DateTime.MinValue;
        private int tradesToday, lastExitBar = -1;
        private int reversalDirection, reversalBar = -1;
        private DateTime reversalDate = DateTime.MinValue;
        private bool entryPending, exitPending, orderFault, liveInstrumentAllowed;
        private int plannedDirection, plannedQuantity;
        private double plannedEntry, initialStop, activeStop, averageEntry, initialRisk;
        private string activeSignal = "";

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "F4QCTrendStrategy";
                Description = "M3 non-repainting Chandelier ATR trend flip with configurable risk and reward-to-risk.";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.UniqueEntries;
                BarsRequiredToTrade = 21;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 60;
                IsInstantiatedOnEachOptimizationIteration = true;
                StartBehavior = StartBehavior.WaitUntilFlat;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                ConnectionLossHandling = ConnectionLossHandling.StopStrategy;
                DisconnectDelaySeconds = 10;
                NumberRestartAttempts = 0;
                PrintTo = PrintTo.OutputTab1;

                TrailLookback = 10;
                TrailATRPeriod = 10;
                TrailATRMultiplier = 2.0;
                StopATRPeriod = 14;
                StopATRMultiplier = 1.5;
                TargetRR = 1.0;
                FixedRiskDollars = 100;
                MaxContracts = 20;
                CostReservePerContract = 0;
                MaxTradesPerDay = 10;
                LastEntryTime = 153000;
                FlattenTime = 155500;
                ReverseOnFlip = true;
                EnableATRTrail = false;
                ExitTrailATRMultiplier = 1.5;
                EnableBreakeven = false;
                BreakevenAtR = 1.0;
                BreakevenPlusTicks = 0;
                MaxAdverseEntrySlippageTicks = 4;
                MNQOnlyWhenLive = true;
            }
            else if (State == State.DataLoaded)
            {
                trailAtr = ATR(TrailATRPeriod); // Native Wilder smoothing.
                stopAtr = ATR(StopATRPeriod);
                highest = MAX(High, TrailLookback);
                lowest = MIN(Low, TrailLookback);
            }
            else if (State == State.Realtime)
            {
                liveInstrumentAllowed = !MNQOnlyWhenLive ||
                    Instrument.MasterInstrument.Name == "MNQ";
                if (CurrentBar >= 0)
                {
                    int t = ToTime(Time[0]);
                    if (t >= 93000 && t < 160000)
                        startupBlockedDate = Time[0].Date;
                }
                Print("[F4] REALTIME START account=" +
                    (Account == null ? "?" : Account.Name) +
                    " allowed=" + liveInstrumentAllowed +
                    " blockedDate=" + startupBlockedDate.ToString("yyyy-MM-dd"));
            }
        }

        private double Round(double price)
        {
            return Instrument.MasterInstrument.RoundToTickSize(price);
        }

        private int CalculateFlip()
        {
            double atr = trailAtr[0];
            if (atr <= 0 || double.IsNaN(atr) || double.IsInfinity(atr))
                return 0;

            // Both candidate levels are based on the JUST-CLOSED M3 bar.
            double longCandidate = Round(highest[0] - TrailATRMultiplier * atr);
            double shortCandidate = Round(lowest[0] + TrailATRMultiplier * atr);
            if (trend == 0)
            {
                // Initial regime is not an entry signal.
                trend = Close[0] >= (highest[0] + lowest[0]) * 0.5 ? 1 : -1;
                ratchet = trend == 1
                    ? Round(Math.Min(longCandidate, Close[0] - TickSize))
                    : Round(Math.Max(shortCandidate, Close[0] + TickSize));
                return 0;
            }

            // IMPORTANT: close crosses the PREVIOUS established trail;
            // the current candle's ATR/highs/lows cannot retroactively
            // move the level used to generate today's flip.
            double previous = ratchet;
            if (trend == 1 && Close[0] <= previous - TickSize + 1e-9)
            {
                trend = -1;
                ratchet = Round(Math.Max(shortCandidate, Close[0] + TickSize));
                return -1;
            }
            if (trend == -1 && Close[0] >= previous + TickSize - 1e-9)
            {
                trend = 1;
                ratchet = Round(Math.Min(longCandidate, Close[0] - TickSize));
                return 1;
            }

            ratchet = trend == 1
                ? Math.Max(previous, longCandidate)
                : Math.Min(previous, shortCandidate);
            return 0;
        }

        private void ClearReversal()
        {
            reversalDirection = 0;
            reversalBar = -1;
            reversalDate = DateTime.MinValue;
        }

        private bool InEntryHours(int hhmmss)
        {
            return hhmmss >= 93300 && hhmmss <= LastEntryTime;
        }

        private bool CanEnter()
        {
            if (orderFault || entryPending || exitPending ||
                Position.MarketPosition != MarketPosition.Flat ||
                tradesToday >= MaxTradesPerDay || CurrentBar <= lastExitBar)
                return false;
            if (State != State.Realtime) return true;
            return liveInstrumentAllowed && Time[0].Date != startupBlockedDate
                && Account != null && PositionAccount != null
                && PositionAccount.MarketPosition == MarketPosition.Flat;
        }

        private void ExitCurrent(string reason)
        {
            if (exitPending || Position.MarketPosition == MarketPosition.Flat)
                return;
            exitPending = true;
            if (Position.MarketPosition == MarketPosition.Long)
                ExitLong(reason, LongName);
            else if (Position.MarketPosition == MarketPosition.Short)
                ExitShort(reason, ShortName);
        }

        private bool Submit(int direction)
        {
            if (direction == 0 || !CanEnter() ||
                !InEntryHours(ToTime(Time[0]))) return false;

            double atr = stopAtr[0], entry = Close[0];
            if (atr <= 0 || double.IsNaN(atr) || double.IsInfinity(atr))
                return false;

            double stop = Round(entry - direction * StopATRMultiplier * atr);
            double points = direction == 1 ? entry - stop : stop - entry;
            if (points < TickSize - 1e-9) return false;

            double target = Round(entry + direction * TargetRR * points);
            if (direction == 1 ? target <= entry : target >= entry)
                return false;

            double unitRisk = points * Instrument.MasterInstrument.PointValue
                + CostReservePerContract;
            if (unitRisk <= 0 || double.IsNaN(unitRisk) ||
                double.IsInfinity(unitRisk)) return false;

            int qty = (int)Math.Floor(Math.Min(
                (double)MaxContracts, FixedRiskDollars / unitRisk));
            if (qty < 1)
            {
                if (State == State.Realtime)
                    Print("[F4] SKIP: planned risk/contract " + unitRisk
                        + " exceeds $" + FixedRiskDollars + " budget");
                return false;
            }

            string signal = direction == 1 ? LongName : ShortName;
            plannedEntry = entry;
            initialStop = stop;
            activeStop = stop;
            averageEntry = 0;
            initialRisk = 0;
            plannedDirection = direction;
            plannedQuantity = qty;
            activeSignal = signal;

            SetStopLoss(signal, CalculationMode.Price, stop, false);
            SetProfitTarget(signal, CalculationMode.Price, target);
            entryPending = true;
            tradesToday++;
            if (State == State.Realtime)
                Print("[F4] SUBMIT " + signal + " qty=" + qty
                    + " signal=" + entry + " stop=" + stop
                    + " target=" + target + " trendTrail=" + ratchet);

            if (direction == 1) EnterLong(qty, signal);
            else EnterShort(qty, signal);
            return true;
        }

        private void OptionalStopAdjustments()
        {
            if (entryPending || exitPending ||
                Position.MarketPosition == MarketPosition.Flat ||
                initialRisk < TickSize - 1e-9 || averageEntry <= 0 ||
                string.IsNullOrEmpty(activeSignal))
                return;
            int direction = Position.MarketPosition == MarketPosition.Long ? 1 : -1;
            if (direction != plannedDirection) return;

            double candidate = activeStop;
            if (EnableATRTrail && stopAtr[0] > 0)
            {
                double next = Round(Close[0]
                    - direction * ExitTrailATRMultiplier * stopAtr[0]);
                candidate = direction == 1
                    ? Math.Max(candidate, next) : Math.Min(candidate, next);
            }

            if (EnableBreakeven)
            {
                bool reached = direction == 1
                    ? Close[0] >= averageEntry + BreakevenAtR * initialRisk
                    : Close[0] <= averageEntry - BreakevenAtR * initialRisk;
                if (reached)
                {
                    double breakeven = Round(averageEntry
                        + direction * BreakevenPlusTicks * TickSize);
                    candidate = direction == 1
                        ? Math.Max(candidate, breakeven)
                        : Math.Min(candidate, breakeven);
                }
            }

            bool improves = direction == 1
                ? candidate >= activeStop + TickSize - 1e-9
                : candidate <= activeStop - TickSize + 1e-9;
            bool isValid = direction == 1
                ? candidate <= Close[0] - TickSize + 1e-9
                : candidate >= Close[0] + TickSize - 1e-9;
            if (improves && isValid)
            {
                activeStop = candidate;
                SetStopLoss(activeSignal, CalculationMode.Price, candidate, false);
                if (State == State.Realtime)
                    Print("[F4] STOP TRAIL " + activeSignal + " " + candidate);
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0 ||
                BarsPeriod.BarsPeriodType != BarsPeriodType.Minute ||
                BarsPeriod.Value != 3 || TickSize <= 0) return;
            int needed = Math.Max(Math.Max(TrailLookback, TrailATRPeriod),
                                  StopATRPeriod) + 1;
            if (CurrentBar < needed) return;

            if (nyDate != Time[0].Date)
            {
                nyDate = Time[0].Date;
                tradesToday = 0;
                // Preserve trailing regime across ETH session / calendar date.
                // Do NOT reset in-flight order flags or latched order errors.
            }

            int clock = ToTime(Time[0]);
            int flip = CalculateFlip();
            if (clock >= FlattenTime && clock <= 160000)
            {
                ClearReversal();
                ExitCurrent("F4TimeExit");
                return;
            }

            if (flip != 0)
            {
                if (Position.MarketPosition != MarketPosition.Flat)
                {
                    if (ReverseOnFlip && InEntryHours(clock))
                    {
                        reversalDirection = flip;
                        reversalBar = CurrentBar;
                        reversalDate = Time[0].Date;
                    }
                    else ClearReversal();
                    ExitCurrent("F4FlipExit");
                }
                else if (!entryPending && !exitPending)
                {
                    ClearReversal();
                    Submit(flip);
                }
            }
            else if (reversalDirection != 0)
            {
                if (reversalDate != Time[0].Date ||
                    CurrentBar - reversalBar > 2 ||
                    reversalDirection != trend ||
                    !InEntryHours(clock))
                    ClearReversal();
                else if (CanEnter())
                {
                    int nextDirection = reversalDirection;
                    ClearReversal();
                    // Exit-first reversal may use a later confirmed close;
                    // stop is recomputed from that bar's ATR, not future bars.
                    Submit(nextDirection);
                }
            }

            if (Position.MarketPosition != MarketPosition.Flat)
                OptionalStopAdjustments();
        }

        protected override void OnExecutionUpdate(
            Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution == null || execution.Order == null ||
                execution.Order.OrderState != OrderState.Filled) return;
            Order order = execution.Order;

            if (order.Name == LongName || order.Name == ShortName)
            {
                entryPending = false;
                averageEntry = order.AverageFillPrice;
                initialRisk = plannedDirection == 1
                    ? averageEntry - initialStop : initialStop - averageEntry;

                if (State == State.Realtime)
                {
                    double adverseTicks = plannedDirection == 1
                        ? (averageEntry - plannedEntry) / TickSize
                        : (plannedEntry - averageEntry) / TickSize;
                    double filledRisk = Math.Abs(initialRisk)
                        * Instrument.MasterInstrument.PointValue * plannedQuantity
                        + plannedQuantity * CostReservePerContract;
                    if (initialRisk < TickSize - 1e-9 ||
                        adverseTicks > MaxAdverseEntrySlippageTicks ||
                        filledRisk > FixedRiskDollars + 0.01)
                    {
                        orderFault = true;
                        Print("[F4] EMERGENCY: excessive entry slippage/risk "
                            + filledRisk + " ticks=" + adverseTicks);
                        if (marketPosition == MarketPosition.Long)
                            ExitLong("F4RiskExit", LongName);
                        else if (marketPosition == MarketPosition.Short)
                            ExitShort("F4RiskExit", ShortName);
                        return;
                    }
                }

                if (initialRisk >= TickSize - 1e-9)
                {
                    double target = Round(averageEntry
                        + plannedDirection * TargetRR * initialRisk);
                    SetProfitTarget(order.Name, CalculationMode.Price, target);
                }
                if (State == State.Realtime)
                    Print("[F4] FILL " + order.Name
                        + " avgEntry=" + averageEntry + " qty=" + order.Filled);
            }
            else if (marketPosition == MarketPosition.Flat &&
                (order.OrderAction == OrderAction.Sell ||
                 order.OrderAction == OrderAction.BuyToCover))
            {
                lastExitBar = CurrentBar;
                exitPending = false;
                activeSignal = "";
                averageEntry = 0;
                initialRisk = 0;
                if (State == State.Realtime)
                    Print("[F4] FLAT after " + order.Name + " at " + price);
            }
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
                exitPending = false;
                ClearReversal();
                Print("[F4] ORDER FAULT " + order.Name + " " + error
                    + " " + orderState + " " + comment);
            }
            else if ((order.Name == LongName || order.Name == ShortName)
                && orderState == OrderState.Cancelled)
            {
                orderFault = true;
                entryPending = false;
                ClearReversal();
                Print("[F4] ENTRY CANCELLED: inspect account/orders.");
            }
        }

        [NinjaScriptProperty]
        [Range(2, 200)]
        [Display(Name = "Highest/lowest lookback", GroupName = "Trend trail", Order = 1)]
        public int TrailLookback { get; set; }

        [NinjaScriptProperty]
        [Range(2, 200)]
        [Display(Name = "Wilder ATR period", GroupName = "Trend trail", Order = 2)]
        public int TrailATRPeriod { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 20.0)]
        [Display(Name = "ATR trail multiplier", GroupName = "Trend trail", Order = 3)]
        public double TrailATRMultiplier { get; set; }

        [NinjaScriptProperty]
        [Range(2, 200)]
        [Display(Name = "Initial stop ATR period", GroupName = "Risk", Order = 1)]
        public int StopATRPeriod { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 20.0)]
        [Display(Name = "Initial stop ATR multiplier", GroupName = "Risk", Order = 2)]
        public double StopATRMultiplier { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 20.0)]
        [Display(Name = "Target reward-to-risk (R)", GroupName = "Risk", Order = 3)]
        public double TargetRR { get; set; }

        [NinjaScriptProperty]
        [Range(1.0, 1000000.0)]
        [Display(Name = "Fixed risk dollars per trade", GroupName = "Risk", Order = 4)]
        public double FixedRiskDollars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Max contracts", GroupName = "Risk", Order = 5)]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 1000.0)]
        [Display(Name = "Cost reserve per contract ($)", GroupName = "Risk", Order = 6)]
        public double CostReservePerContract { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Maximum entries per day", GroupName = "Risk", Order = 7)]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Exit and reverse after opposite flip", GroupName = "Risk", Order = 8)]
        public bool ReverseOnFlip { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Enable ATR trailing stop", GroupName = "Optional exits", Order = 1)]
        public bool EnableATRTrail { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 20.0)]
        [Display(Name = "ATR trailing multiplier", GroupName = "Optional exits", Order = 2)]
        public double ExitTrailATRMultiplier { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Enable breakeven stop", GroupName = "Optional exits", Order = 3)]
        public bool EnableBreakeven { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 20.0)]
        [Display(Name = "Breakeven activation (R)", GroupName = "Optional exits", Order = 4)]
        public double BreakevenAtR { get; set; }

        [NinjaScriptProperty]
        [Range(0, 20)]
        [Display(Name = "Breakeven stop offset ticks", GroupName = "Optional exits", Order = 5)]
        public int BreakevenPlusTicks { get; set; }

        [NinjaScriptProperty]
        [Range(93300, 155900)]
        [Display(Name = "Last entry ET HHmmss", GroupName = "Session", Order = 1)]
        public int LastEntryTime { get; set; }

        [NinjaScriptProperty]
        [Range(153000, 160000)]
        [Display(Name = "Flatten ET HHmmss", GroupName = "Session", Order = 2)]
        public int FlattenTime { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Max adverse entry slippage ticks", GroupName = "Safety", Order = 1)]
        public int MaxAdverseEntrySlippageTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "MNQ only for realtime orders", GroupName = "Safety", Order = 2)]
        public bool MNQOnlyWhenLive { get; set; }
    }
}
