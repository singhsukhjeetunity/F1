// JesseRogersFvgScalper.cs
// Independent NinjaTrader 8 implementation of the 1-minute FVG scalp described
// in Jesse Rogers' "The 1 Minute Scalping Strategy (That Actually Works)"
// https://www.youtube.com/watch?v=8v-Z5oyKVG0
//
// RESEARCH / SIM ONLY UNTIL COMPILED AND FORWARD-TESTED.
// Run on STANDARD 1-minute NQ/MNQ price bars with NinjaTrader timezone = ET.
// Opening 09:30-09:35 candle is reconstructed from five completed 1m bars.
// Not the same class or strategy as F1 NQ Opening Candle; no chart drawings.
//
// Video rules: first 5m high/low; 1m three-candle wick-gap with a close through
// the level; trade its retrace after the retest candle gets body-engulfed;
// stop 1 tick beyond the deepest retest; target 3R (editable via TargetRR).
// Detailed execution/interpretation assumptions: docs/JESSE_ROGERS_FVG.md.

using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;

namespace NinjaTrader.NinjaScript.Strategies
{
    public class JesseRogersFvgScalper : Strategy
    {
        private enum SetupStage { SearchingGap, WaitingRetest, WaitingEngulf }

        private DateTime nyDate = DateTime.MinValue;
        private int openingMinutes;
        private bool openingInvalid;
        private bool openingReady;
        private double rangeHigh, rangeLow;

        private int sessionDirection;  // First qualified FVG establishes direction: +1 / -1.
        private SetupStage stage;
        private int gapDirection;
        private double gapLower, gapUpper;
        private int gapFormedBar;
        private int firstRetestBar;
        private double retestOpen, retestClose, deepestRetest;

        private int tradesToday;
        private int lastExitBar = -1;
        private bool entryPending;
        private bool realtimeStartupBlocked;
        private bool executionFault;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "JesseRogersFvgScalper";
                Description = "First-5-minute range + 1-minute FVG retest/engulf; editable target R:R.";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.UniqueEntries;
                BarsRequiredToTrade = 3;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 60;
                IsInstantiatedOnEachOptimizationIteration = true;

                // Platform-managed rejection/disconnection handling.
                StartBehavior = StartBehavior.WaitUntilFlat;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                ConnectionLossHandling = ConnectionLossHandling.StopStrategy;
                NumberRestartAttempts = 0;

                TargetRR = 3.0;
                FixedRiskDollars = 100.0;
                MaxContracts = 20;
                CostReservePerContract = 0.0;
                MaxTradesPerSession = 5;
                MinGapTicks = 1;
                LastEntryTime = 153000;
                FlattenTime = 155500;
            }
            else if (State == State.Realtime)
            {
                // Don't reenter a partially observed day when enabled after open.
                if (CurrentBar >= 0 && ToTime(Time[0]) >= 93500
                    && ToTime(Time[0]) < 160000)
                    realtimeStartupBlocked = true;
                Print("[JR-FVG] REALTIME START: account="
                    + (Account == null ? "unknown" : Account.Name)
                    + " symbol=" + Instrument.FullName
                    + " midSessionBlocked=" + realtimeStartupBlocked);
            }
        }

        private void ResetDay(DateTime date)
        {
            nyDate = date;
            openingMinutes = 0;
            openingInvalid = false;
            openingReady = false;
            rangeHigh = 0;
            rangeLow = 0;
            sessionDirection = 0;
            stage = SetupStage.SearchingGap;
            gapDirection = 0;
            gapLower = gapUpper = 0;
            gapFormedBar = -1;
            firstRetestBar = -1;
            retestOpen = retestClose = deepestRetest = 0;
            tradesToday = 0;
            lastExitBar = -1;
            entryPending = false;
            // executionFault is NOT reset: any rejected order requires manual inspection.
        }

        private void ReadOpeningMinute(int clock)
        {
            if (clock < 93100 || clock > 93500)
                return;

            // NT standard 1-minute bars are time-stamped at their CLOSE:
            // 09:31, 09:32, 09:33, 09:34, 09:35.
            int expected = 93100 + openingMinutes * 100;
            if (openingInvalid || clock != expected)
            {
                openingInvalid = true; // Missing/incomplete opening minute.
                return;
            }

            if (openingMinutes == 0)
            {
                rangeHigh = High[0];
                rangeLow = Low[0];
            }
            else
            {
                rangeHigh = Math.Max(rangeHigh, High[0]);
                rangeLow = Math.Min(rangeLow, Low[0]);
            }

            openingMinutes++;
            if (clock == 93500 && openingMinutes == 5)
            {
                openingReady = true;
                realtimeStartupBlocked = false;
                if (State == State.Realtime)
                    Print("[JR-FVG] Opening range: high=" + rangeHigh
                        + " low=" + rangeLow);
            }
        }

        private bool OverlapsGap()
        {
            return Low[0] <= gapUpper && High[0] >= gapLower;
        }

        private bool IsOppositeRetestCandle()
        {
            // A candle to be engulfed must have a body opposed to the
            // trade direction (bearish retest for long, bullish for short).
            return gapDirection == 1
                ? Close[0] < Open[0]
                : Close[0] > Open[0];
        }

        private bool EngulfsRetestBody()
        {
            double bodyLow = Math.Min(retestOpen, retestClose);
            double bodyHigh = Math.Max(retestOpen, retestClose);

            if (gapDirection == 1)
                return Close[0] > Open[0]
                    && Open[0] <= bodyLow
                    && Close[0] > bodyHigh;

            return Close[0] < Open[0]
                && Open[0] >= bodyHigh
                && Close[0] < bodyLow;
        }

        private void DetectGap()
        {
            if (CurrentBar < 3 ||
                Time[2].Date != nyDate ||
                ToTime(Time[2]) <= 93500)
                return; // All three FVG candles must finish after opening range.

            bool bullishGap = Low[0] - High[2] >= MinGapTicks * TickSize;
            bool bearishGap = Low[2] - High[0] >= MinGapTicks * TickSize;
            bool longBreak = Close[0] > rangeHigh
                || Close[1] > rangeHigh || Close[2] > rangeHigh;
            bool shortBreak = Close[0] < rangeLow
                || Close[1] < rangeLow || Close[2] < rangeLow;

            int direction = bullishGap && longBreak ? 1
                : bearishGap && shortBreak ? -1 : 0;
            if (direction == 0 ||
                (sessionDirection != 0 && sessionDirection != direction))
                return;

            if (sessionDirection == 0)
                sessionDirection = direction;

            gapDirection = direction;
            gapLower = direction == 1 ? High[2] : High[0];
            gapUpper = direction == 1 ? Low[0] : Low[2];
            gapFormedBar = CurrentBar;
            firstRetestBar = -1;
            stage = SetupStage.WaitingRetest;
        }

        private void SubmitAfterEngulf()
        {
            // The video defines the stop below/above the deepest retest,
            // with a ONE-TICK buffer. Include the engulf candle's extreme.
            double extreme = gapDirection == 1
                ? Math.Min(deepestRetest, Low[0])
                : Math.Max(deepestRetest, High[0]);
            double stop = Instrument.MasterInstrument.RoundToTickSize(
                extreme - gapDirection * TickSize);
            double plannedEntry = Close[0];
            double stopPoints = gapDirection == 1
                ? plannedEntry - stop : stop - plannedEntry;

            stage = SetupStage.SearchingGap; // Never reuse the same FVG.
            if (stopPoints < TickSize)
                return;

            double target = Instrument.MasterInstrument.RoundToTickSize(
                plannedEntry + gapDirection * TargetRR * stopPoints);
            if ((gapDirection == 1 && target <= plannedEntry) ||
                (gapDirection == -1 && target >= plannedEntry))
                return;

            double riskPerContract = stopPoints
                * Instrument.MasterInstrument.PointValue + CostReservePerContract;
            if (double.IsNaN(riskPerContract) ||
                double.IsInfinity(riskPerContract) || riskPerContract <= 0)
                return;
            int quantity = (int)Math.Floor(Math.Min(
                (double)MaxContracts, FixedRiskDollars / riskPerContract));
            if (quantity < 1)
                return; // Never breach risk budget just to place one contract.

            string signalName = gapDirection == 1 ? "JRLong" : "JRShort";
            SetStopLoss(signalName, CalculationMode.Price, stop, false);
            SetProfitTarget(signalName, CalculationMode.Price, target);

            tradesToday++; // Reserve before submission; don't retry rejected orders.
            entryPending = true;
            if (gapDirection == 1)
                EnterLong(quantity, signalName);
            else
                EnterShort(quantity, signalName);
        }

        protected override void OnExecutionUpdate(
            Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution == null || execution.Order == null ||
                execution.Order.OrderState != OrderState.Filled)
                return;

            OrderAction action = execution.Order.OrderAction;
            if ((action == OrderAction.Buy || action == OrderAction.SellShort)
                && (execution.Order.Name == "JRLong" ||
                    execution.Order.Name == "JRShort"))
            {
                entryPending = false;
            }
            else if ((action == OrderAction.Sell ||
                      action == OrderAction.BuyToCover) &&
                     marketPosition == MarketPosition.Flat)
            {
                lastExitBar = CurrentBar;
                stage = SetupStage.SearchingGap;
            }
        }

        protected override void OnOrderUpdate(
            Order order, double limitPrice, double stopPrice, int quantity,
            int filled, double averageFillPrice, OrderState orderState,
            DateTime time, ErrorCode error, string comment)
        {
            if (State != State.Realtime || order == null)
                return;

            if (orderState == OrderState.Rejected || error != ErrorCode.NoError)
            {
                executionFault = true;
                Print("[JR-FVG] ORDER ERROR: " + order.Name + " " + comment);
                // NinjaTrader's StopCancelClose handles platform shutdown.
            }
            else if ((order.Name == "JRLong" || order.Name == "JRShort")
                && orderState == OrderState.Cancelled)
            {
                executionFault = true;
                Print("[JR-FVG] ENTRY CANCELLED: inspect actual account orders.");
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0 ||
                BarsPeriod.BarsPeriodType != BarsPeriodType.Minute ||
                BarsPeriod.Value != 1)
                return;

            if (Time[0].Date != nyDate)
                ResetDay(Time[0].Date);

            int clock = ToTime(Time[0]);
            if (clock >= 93100 && clock <= 93500)
            {
                ReadOpeningMinute(clock);
                return;
            }

            if (!openingReady || clock <= 93500 || CurrentBar < 3)
                return;

            if (clock >= FlattenTime)
            {
                if (Position.MarketPosition == MarketPosition.Long)
                    ExitLong("JRTimeExit", "JRLong");
                else if (Position.MarketPosition == MarketPosition.Short)
                    ExitShort("JRTimeExit", "JRShort");
                return;
            }

            if (clock > LastEntryTime || tradesToday >= MaxTradesPerSession ||
                entryPending || Position.MarketPosition != MarketPosition.Flat ||
                lastExitBar >= CurrentBar)
                return;

            if (State == State.Realtime &&
                (executionFault || realtimeStartupBlocked ||
                 PositionAccount == null ||
                 PositionAccount.MarketPosition != MarketPosition.Flat))
                return;

            if (stage == SetupStage.SearchingGap)
            {
                DetectGap();
                return;
            }

            if (stage == SetupStage.WaitingRetest)
            {
                // Retest must occur on a candle AFTER full FVG confirmation.
                if (CurrentBar > gapFormedBar && OverlapsGap()
                    && IsOppositeRetestCandle())
                {
                    firstRetestBar = CurrentBar;
                    retestOpen = Open[0];
                    retestClose = Close[0];
                    deepestRetest = gapDirection == 1 ? Low[0] : High[0];
                    stage = SetupStage.WaitingEngulf;
                }
                return;
            }

            if (stage == SetupStage.WaitingEngulf &&
                CurrentBar > firstRetestBar)
            {
                // Record the deepest area touched during the pullback;
                // this is known at the close before any entry submission.
                if (OverlapsGap())
                {
                    deepestRetest = gapDirection == 1
                        ? Math.Min(deepestRetest, Low[0])
                        : Math.Max(deepestRetest, High[0]);
                }

                if (EngulfsRetestBody())
                    SubmitAfterEngulf();
            }
        }

        [NinjaScriptProperty]
        [Range(0.1, 20.0)]
        [Display(Name = "Target reward-to-risk (R)", GroupName = "Parameters", Order = 1)]
        public double TargetRR { get; set; }

        [NinjaScriptProperty]
        [Range(1.0, 1000000.0)]
        [Display(Name = "Fixed risk dollars per trade", GroupName = "Parameters", Order = 2)]
        public double FixedRiskDollars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Maximum contracts", GroupName = "Parameters", Order = 3)]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000.0)]
        [Display(Name = "Risk reserve per contract ($)", GroupName = "Parameters", Order = 4)]
        public double CostReservePerContract { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Maximum trades per NY session", GroupName = "Parameters", Order = 5)]
        public int MaxTradesPerSession { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Minimum FVG size (ticks)", GroupName = "Parameters", Order = 6)]
        public int MinGapTicks { get; set; }

        [NinjaScriptProperty]
        [Range(93500, 155900)]
        [Display(Name = "Last entry time (ET HHmmss)", GroupName = "Session", Order = 7)]
        public int LastEntryTime { get; set; }

        [NinjaScriptProperty]
        [Range(93500, 160000)]
        [Display(Name = "Flatten signal time (ET HHmmss)", GroupName = "Session", Order = 8)]
        public int FlattenTime { get; set; }
    }
}
