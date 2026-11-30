// F2MultiWindowFvgStrategy.cs
// Independent research strategy: recurring half-hour opening ranges and
// 1-minute fair-value-gap breakout confirmation on NQ/MNQ.
// Requires a STANDARD 1-minute price series and NinjaTrader time zone = ET.
// No chart drawings; no dependency on the existing F1 strategy or indicator.
//
// Historical entries occur on the bar FOLLOWING the closing breakout signal.
// Stops and targets are based on the signal close, not the actual fill.
// Research/simulation only until NinjaTrader compilation and forward-testing.

using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;

namespace NinjaTrader.NinjaScript.Strategies
{
    public class F2MultiWindowFvgStrategy : Strategy
    {
        private const int StartMinuteET = 9 * 60 + 30;
        private const int EndMinuteET = 15 * 60 + 30;
        private const int WindowMinutes = 30;
        private const int RangeMinutes = 5;

        private DateTime sessionDate = DateTime.MinValue;
        private DateTime windowStart = DateTime.MinValue;
        private DateTime realtimeBlockedWindow = DateTime.MinValue;

        private int openingBars;
        private bool openingInvalid;
        private bool openingReady;
        private double openingHigh;
        private double openingLow;

        private bool tradedInWindow;
        private int tradesToday;
        private bool entryPending;
        private bool orderFault;
        private int lastExitBar = -1;
        private bool liveInstrumentAllowed;

        private bool InWindow(DateTime barStart)
        {
            int minute = barStart.Hour * 60 + barStart.Minute;
            return minute >= StartMinuteET && minute < EndMinuteET;
        }

        private DateTime GetWindowStart(DateTime barStart)
        {
            int minute = barStart.Hour * 60 + barStart.Minute;
            int index = (minute - StartMinuteET) / WindowMinutes;
            return barStart.Date.AddMinutes(StartMinuteET + index * WindowMinutes);
        }

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "F2MultiWindowFvgStrategy";
                Description = "12 independent 30-minute ET windows; first 5-minute range, 1-minute FVG breakout; configurable R target.";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.UniqueEntries;
                BarsRequiredToTrade = 3;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 60;
                IsInstantiatedOnEachOptimizationIteration = true;

                StartBehavior = StartBehavior.WaitUntilFlat;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                ConnectionLossHandling = ConnectionLossHandling.StopStrategy;
                DisconnectDelaySeconds = 10;
                NumberRestartAttempts = 0;
                PrintTo = PrintTo.OutputTab1;

                TargetRR = 2.0;
                FixedRiskDollars = 100.0;
                MaxContracts = 20;
                CostReservePerContract = 0.0;
                MinGapTicks = 1;
                StopBufferTicks = 1;
                MaxTradesPerDay = 5;
                FlattenTime = 155500;
                MNQOnlyWhenLive = true;
            }
            else if (State == State.Realtime)
            {
                liveInstrumentAllowed = !MNQOnlyWhenLive
                    || Instrument.MasterInstrument.Name == "MNQ";

                // Any window partially observed in historical processing is
                // ineligible for new live orders. The NEXT full window is allowed.
                // One-minute NinjaTrader bars carry their END timestamp.
                if (CurrentBar >= 0)
                {
                    DateTime lastBarStart = Time[0].AddMinutes(-1);
                    if (InWindow(lastBarStart))
                        realtimeBlockedWindow = GetWindowStart(lastBarStart);
                }
                Print("[F2] REALTIME START account="
                    + (Account == null ? "unknown" : Account.Name)
                    + " symbol=" + Instrument.FullName
                    + " allowed=" + liveInstrumentAllowed
                    + " currentWindowBlocked=" + realtimeBlockedWindow
                    + " targetRR=" + TargetRR);
            }
        }

        private void ResetSession(DateTime date)
        {
            sessionDate = date;
            tradesToday = 0;
            lastExitBar = -1;
            windowStart = DateTime.MinValue;
            // Do NOT clear entryPending or orderFault when the calendar rolls:
            // pending orders/faults require the platform or operator to resolve.
        }

        private void ResetWindow(DateTime start)
        {
            windowStart = start;
            openingBars = 0;
            openingInvalid = false;
            openingReady = false;
            openingHigh = 0;
            openingLow = 0;
            tradedInWindow = false;
        }

        private void AccumulateWindowRange(int offset)
        {
            // Must observe all five exact 1-minute bars (no gaps):
            // 09:30–09:31 through 09:34–09:35, and analogously per window.
            if (openingInvalid || offset != openingBars)
            {
                openingInvalid = true;
                return;
            }

            if (openingBars == 0)
            {
                openingHigh = High[0];
                openingLow = Low[0];
            }
            else
            {
                openingHigh = Math.Max(openingHigh, High[0]);
                openingLow = Math.Min(openingLow, Low[0]);
            }

            openingBars++;
            if (openingBars == RangeMinutes)
            {
                openingReady = true;
                if (State == State.Realtime)
                    Print("[F2] WINDOW " + windowStart.ToString("HH:mm")
                        + " high=" + openingHigh + " low=" + openingLow);
            }
        }

        private void TryFvgBreakout()
        {
            if (CurrentBar < 2)
                return;

            // Every candle of the three-candle FVG must occur AFTER the
            // first 5 minutes of THIS window, with no missing 1-minute bars.
            DateTime firstStart = Time[2].AddMinutes(-1);
            if (firstStart < windowStart.AddMinutes(RangeMinutes)
                || Time[0] - Time[1] != TimeSpan.FromMinutes(1)
                || Time[1] - Time[2] != TimeSpan.FromMinutes(1))
                return;

            // Conventional 3-candle wick imbalance. Third candle must
            // CLOSE beyond the window's first-5-minute high/low.
            bool bullish = Low[0] - High[2] >= MinGapTicks * TickSize - 1e-9
                && Close[0] > openingHigh;
            bool bearish = Low[2] - High[0] >= MinGapTicks * TickSize - 1e-9
                && Close[0] < openingLow;

            if (!bullish && !bearish)
                return;

            int direction = bullish ? 1 : -1;
            double signalClose = Close[0];

            // "Breakout candle" means the THIRD, confirming FVG candle.
            double stop = direction == 1
                ? Instrument.MasterInstrument.RoundToTickSize(
                    Low[0] - StopBufferTicks * TickSize)
                : Instrument.MasterInstrument.RoundToTickSize(
                    High[0] + StopBufferTicks * TickSize);

            double plannedStopDistance = direction == 1
                ? signalClose - stop : stop - signalClose;
            if (plannedStopDistance < TickSize - 1e-9)
                return;

            double target = Instrument.MasterInstrument.RoundToTickSize(
                signalClose + direction * TargetRR * plannedStopDistance);
            if ((direction == 1 && target <= signalClose)
                || (direction == -1 && target >= signalClose))
                return;

            // MNQ is $2/point, NQ $20/point; use instrument metadata.
            double plannedRiskPerContract = plannedStopDistance
                * Instrument.MasterInstrument.PointValue
                + CostReservePerContract;
            if (double.IsNaN(plannedRiskPerContract)
                || double.IsInfinity(plannedRiskPerContract)
                || plannedRiskPerContract <= 0)
                return;

            int quantity = (int)Math.Floor(Math.Min(
                (double)MaxContracts,
                FixedRiskDollars / plannedRiskPerContract));
            if (quantity < 1)
            {
                if (State == State.Realtime)
                    Print("[F2] SKIP: single-contract stop risk exceeds budget. "
                        + "window=" + windowStart.ToString("HH:mm")
                        + " riskPerContract=" + plannedRiskPerContract
                        + " budget=" + FixedRiskDollars);
                return;
            }

            string signal = direction == 1 ? "F2Long" : "F2Short";
            SetStopLoss(signal, CalculationMode.Price, stop, false);
            SetProfitTarget(signal, CalculationMode.Price, target);

            // Reserve the one opportunity per window before submission.
            tradedInWindow = true;
            tradesToday++;
            entryPending = true;

            if (State == State.Realtime)
                Print("[F2] SUBMIT " + signal
                    + " window=" + windowStart.ToString("HH:mm")
                    + " qty=" + quantity
                    + " plannedEntry=" + signalClose
                    + " stop=" + stop + " target=" + target
                    + " plannedR=" + plannedStopDistance * Instrument.MasterInstrument.PointValue * quantity);

            if (direction == 1)
                EnterLong(quantity, signal);
            else
                EnterShort(quantity, signal);
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0
                || BarsPeriod.BarsPeriodType != BarsPeriodType.Minute
                || BarsPeriod.Value != 1)
                return;

            // A standard NT 1-minute bar labeled 09:31 covers 09:30–09:31.
            DateTime barStart = Time[0].AddMinutes(-1);
            if (barStart.Date != sessionDate)
                ResetSession(barStart.Date);

            int closeClock = ToTime(Time[0]);
            if (closeClock >= FlattenTime)
            {
                if (Position.MarketPosition == MarketPosition.Long)
                    ExitLong("F2TimeExit", "F2Long");
                else if (Position.MarketPosition == MarketPosition.Short)
                    ExitShort("F2TimeExit", "F2Short");
                return;
            }

            if (!InWindow(barStart))
                return;

            DateTime thisWindow = GetWindowStart(barStart);
            if (thisWindow != windowStart)
                ResetWindow(thisWindow);

            int offset = (int)(barStart - windowStart).TotalMinutes;
            if (offset < RangeMinutes)
            {
                AccumulateWindowRange(offset);
                return;
            }

            if (!openingReady || openingInvalid || tradedInWindow
                || tradesToday >= MaxTradesPerDay
                || entryPending || Position.MarketPosition != MarketPosition.Flat
                || CurrentBar <= lastExitBar)
                return;

            if (State == State.Realtime)
            {
                if (!liveInstrumentAllowed || orderFault
                    || thisWindow == realtimeBlockedWindow
                    || PositionAccount == null
                    || PositionAccount.MarketPosition != MarketPosition.Flat)
                    return;
            }

            TryFvgBreakout();
        }

        protected override void OnExecutionUpdate(
            Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution == null || execution.Order == null
                || execution.Order.OrderState != OrderState.Filled)
                return;

            Order order = execution.Order;
            if ((order.Name == "F2Long" || order.Name == "F2Short")
                && (order.OrderAction == OrderAction.Buy
                    || order.OrderAction == OrderAction.SellShort))
            {
                entryPending = false;
                if (State == State.Realtime)
                    Print("[F2] ENTRY FILLED " + order.Name
                        + " fillPrice=" + price + " qty=" + quantity);
            }
            else if (marketPosition == MarketPosition.Flat
                && (order.OrderAction == OrderAction.Sell
                    || order.OrderAction == OrderAction.BuyToCover))
            {
                lastExitBar = CurrentBar;
                if (State == State.Realtime)
                    Print("[F2] FLAT exit=" + order.Name + " price=" + price);
            }
        }

        protected override void OnOrderUpdate(
            Order order, double limitPrice, double stopPrice, int quantity,
            int filled, double averageFillPrice, OrderState orderState,
            DateTime time, ErrorCode error, string comment)
        {
            if (order == null || State != State.Realtime)
                return;

            if (orderState == OrderState.Rejected || error != ErrorCode.NoError)
            {
                orderFault = true;
                Print("[F2] ORDER FAULT name=" + order.Name
                    + " state=" + orderState + " error=" + error
                    + " details=" + comment);
            }
            else if ((order.Name == "F2Long" || order.Name == "F2Short")
                && orderState == OrderState.Cancelled)
            {
                orderFault = true;
                Print("[F2] ENTRY CANCELLED: inspect account and orders.");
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
        [Range(0.0, 1000.0)]
        [Display(Name = "Risk reserve per contract ($)", GroupName = "Parameters", Order = 4)]
        public double CostReservePerContract { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Minimum FVG size (ticks)", GroupName = "Parameters", Order = 5)]
        public int MinGapTicks { get; set; }

        [NinjaScriptProperty]
        [Range(1, 20)]
        [Display(Name = "Stop buffer (ticks)", GroupName = "Parameters", Order = 6)]
        public int StopBufferTicks { get; set; }

        [NinjaScriptProperty]
        [Range(1, 12)]
        [Display(Name = "Maximum trades per day", GroupName = "Parameters", Order = 7)]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Range(153000, 160000)]
        [Display(Name = "Flatten signal time (ET HHmmss)", GroupName = "Session", Order = 8)]
        public int FlattenTime { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "MNQ only for realtime orders", GroupName = "Safety", Order = 9)]
        public bool MNQOnlyWhenLive { get; set; }
    }
}
