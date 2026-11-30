// F3LiquiditySweepReversal.cs
// F3: MNQ 1-minute liquidity sweep and reversal after confirmed swing.
// Only OHLC is used for signals; no tick data or indicators.
// NinjaTrader application timezone MUST be Eastern (New York).
// London hours use Windows "GMT Standard Time" with historical UK DST.
// Research/backtest only; NOT compiled or validated in NinjaTrader 8.

using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;

namespace NinjaTrader.NinjaScript.Strategies
{
    public class F3LiquiditySweepReversal : Strategy
    {
        private sealed class Sweep
        {
            public int Direction;
            public int SwingBar;
            public int SweepBar;
            public double Level;
            public double SweepHigh;
            public double SweepLow;
            public double Extreme;
            public string SessionKey;
        }

        private TimeZoneInfo f3Eastern, f3London;
        private bool f3TimeZonesReady;
        private string f3BlockedSession = "";
        private string f3CurrentSession = "";
        private DateTime f3TradeDate = DateTime.MinValue;
        private int f3TradesToday;
        private int f3LastExitBar = -1;
        private int f3HighSwingBar = -1, f3LowSwingBar = -1;
        private int f3UsedHighSwing = -1, f3UsedLowSwing = -1;
        private double f3HighSwing = double.NaN, f3LowSwing = double.NaN;
        private Sweep f3Pending;
        private bool f3EntryPending, f3OrderFault;
        private string f3EntrySession = "";
        private int f3PlannedDirection, f3PlannedQuantity;
        private double f3PlannedEntry, f3PlannedStop;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "F3LiquiditySweepReversal";
                Description = "Confirmed swing 1m liquidity sweep, reclaim and 1-3 bar reversal confirmation.";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.UniqueEntries;
                BarsRequiredToTrade = 7;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 60;
                IsInstantiatedOnEachOptimizationIteration = true;
                StartBehavior = StartBehavior.WaitUntilFlat;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                ConnectionLossHandling = ConnectionLossHandling.StopStrategy;
                DisconnectDelaySeconds = 10;
                NumberRestartAttempts = 0;
                PrintTo = PrintTo.OutputTab1;

                F3TargetRR = 1.5;
                F3SwingStrength = 3;
                F3SwingLookbackBars = 90;
                F3FixedRiskDollars = 100.0;
                F3MaxContracts = 20;
                F3CostReservePerContract = 0.0;
                F3MaxTradesPerDay = 10;
                F3MaxAdverseEntrySlippageTicks = 4;
                F3MNQOnlyWhenLive = true;
            }
            else if (State == State.DataLoaded)
            {
                try
                {
                    f3Eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
                    f3London = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
                    f3TimeZonesReady = true;
                }
                catch (Exception error)
                {
                    f3TimeZonesReady = false; // Fail closed if DST conversion unavailable.
                    Print("[F3] FATAL: Windows timezone configuration not available: " + error.Message);
                }
            }
            else if (State == State.Realtime)
            {
                // A live start in the middle of a session cannot recreate
                // earlier fills. Block only that session, not the next one.
                if (CurrentBars[0] >= 0)
                {
                    string key; int code;
                    if (F3SessionForBar(Time[0].AddMinutes(-1), out key, out code))
                        f3BlockedSession = key;
                }
                Print("[F3] START account=" + (Account == null ? "?" : Account.Name)
                    + " blockedSession=" + f3BlockedSession);
            }
        }

        // Returned key encodes the session and its OWN local calendar date.
        // Converting from America/New_York to London handles the 2-3 week
        // spring/autumn US/UK DST mismatch without hard-coded UTC offsets.
        private bool F3SessionForBar(DateTime nyBarStart, out string key, out int code)
        {
            key = "";
            code = 0;
            if (!f3TimeZonesReady) return false;

            DateTime ny = DateTime.SpecifyKind(nyBarStart, DateTimeKind.Unspecified);
            DateTime london = TimeZoneInfo.ConvertTime(ny, f3Eastern, f3London);
            TimeSpan londonClock = london.TimeOfDay;
            if (londonClock >= TimeSpan.FromHours(8)
                && londonClock < TimeSpan.FromHours(11))
            {
                key = "L" + london.ToString("yyyyMMdd");
                code = 1;
                return true;
            }

            TimeSpan nyClock = ny.TimeOfDay;
            if (nyClock >= new TimeSpan(9, 30, 0)
                && nyClock < new TimeSpan(15, 30, 0))
            {
                key = "N" + ny.ToString("yyyyMMdd");
                code = 2;
                return true;
            }
            return false;
        }

        private void F3ResetTradingDate(DateTime date)
        {
            f3TradeDate = date;
            f3TradesToday = 0;
            // No silent reset of order errors or unresolved entry orders.
        }

        private void F3ResetSession(string key)
        {
            f3CurrentSession = key;
            f3Pending = null;
            f3HighSwingBar = -1;
            f3LowSwingBar = -1;
            f3UsedHighSwing = -1;
            f3UsedLowSwing = -1;
            f3HighSwing = double.NaN;
            f3LowSwing = double.NaN;
        }

        private void F3ConfirmSwings()
        {
            int n = F3SwingStrength;
            if (CurrentBar < 2 * n || string.IsNullOrEmpty(f3CurrentSession))
                return;

            // Candidate n bars ago; n earlier and n later bars must
            // ALL be within the SAME London/NY session.
            for (int k = 0; k <= 2 * n; k++)
            {
                // Incomplete historical minute intervals cannot confirm pivots.
                if (k > 0 && Time[k - 1] - Time[k] != TimeSpan.FromMinutes(1))
                    return;
                string key; int code;
                if (!F3SessionForBar(Time[k].AddMinutes(-1), out key, out code)
                    || key != f3CurrentSession)
                    return;
            }

            bool pivotHigh = true, pivotLow = true;
            for (int offset = 1; offset <= n; offset++)
            {
                // Older on the left, newer on the right. Strict on older
                // side, >=/<= on newer side prevents duplicate equal pivots.
                if (High[n] <= High[n + offset] || High[n] < High[n - offset])
                    pivotHigh = false;
                if (Low[n] >= Low[n + offset] || Low[n] > Low[n - offset])
                    pivotLow = false;
            }
            if (pivotHigh && pivotLow) return; // Ambiguous outside pivot.

            if (pivotHigh)
            {
                f3HighSwing = High[n];
                f3HighSwingBar = CurrentBar - n;
                f3UsedHighSwing = -1;
            }
            if (pivotLow)
            {
                f3LowSwing = Low[n];
                f3LowSwingBar = CurrentBar - n;
                f3UsedLowSwing = -1;
            }
        }

        private void F3FindSweep()
        {
            int chosenDirection = 0, pivotBar = -1;
            double pivot = 0;

            // Newest eligible confirmed swing is chosen, and only one
            // independent swing level may generate a completed trade.
            bool longEligible = f3LowSwingBar >= 0
                && CurrentBar - f3LowSwingBar <= F3SwingLookbackBars
                && f3UsedLowSwing != f3LowSwingBar
                && Low[0] <= f3LowSwing - 2 * TickSize + 1e-9
                && Close[0] >= f3LowSwing + TickSize - 1e-9
                && Close[0] > Open[0];
            bool shortEligible = f3HighSwingBar >= 0
                && CurrentBar - f3HighSwingBar <= F3SwingLookbackBars
                && f3UsedHighSwing != f3HighSwingBar
                && High[0] >= f3HighSwing + 2 * TickSize - 1e-9
                && Close[0] <= f3HighSwing - TickSize + 1e-9
                && Close[0] < Open[0];

            if (longEligible && (!shortEligible ||
                f3LowSwingBar >= f3HighSwingBar))
            {
                chosenDirection = 1;
                pivot = f3LowSwing;
                pivotBar = f3LowSwingBar;
            }
            else if (shortEligible)
            {
                chosenDirection = -1;
                pivot = f3HighSwing;
                pivotBar = f3HighSwingBar;
            }
            if (chosenDirection == 0) return;

            f3Pending = new Sweep
            {
                Direction = chosenDirection,
                SwingBar = pivotBar,
                Level = pivot,
                SweepBar = CurrentBar,
                SweepHigh = High[0],
                SweepLow = Low[0],
                Extreme = chosenDirection == 1 ? Low[0] : High[0],
                SessionKey = f3CurrentSession
            };

            if (State == State.Realtime)
                Print("[F3] SWEEP " + (chosenDirection == 1 ? "LONG" : "SHORT")
                    + " swing=" + pivot + " candle=" + Time[0].ToString("HH:mm"));
        }

        private void F3CheckConfirmation()
        {
            if (f3Pending == null) return;
            Sweep s = f3Pending;
            int elapsed = CurrentBar - s.SweepBar;
            if (elapsed > 3 || s.SessionKey != f3CurrentSession)
            {
                f3Pending = null;
                return;
            }
            if (elapsed < 1) return;
            if (Time[0] - Time[1] != TimeSpan.FromMinutes(1))
            {
                f3Pending = null; // Do not stretch a 3-minute expiry over data gaps.
                return;
            }

            // Invalidated by closing outside the swept level again.
            if ((s.Direction == 1 && Close[0] < s.Level)
                || (s.Direction == -1 && Close[0] > s.Level))
            {
                f3Pending = null;
                return;
            }

            s.Extreme = s.Direction == 1
                ? Math.Min(s.Extreme, Low[0])
                : Math.Max(s.Extreme, High[0]);

            bool reversal = s.Direction == 1
                ? Close[0] > Open[0] && Close[0] >= s.SweepHigh + TickSize - 1e-9
                : Close[0] < Open[0] && Close[0] <= s.SweepLow - TickSize + 1e-9;
            if (!reversal) return;

            f3Pending = null;
            F3Submit(s);
        }

        private void F3Submit(Sweep sweep)
        {
            int direction = sweep.Direction;
            double signalClose = Close[0];
            double stop = Instrument.MasterInstrument.RoundToTickSize(
                sweep.Extreme - direction * TickSize);
            double distance = direction == 1
                ? signalClose - stop : stop - signalClose;
            if (distance < TickSize - 1e-9) return;

            double target = Instrument.MasterInstrument.RoundToTickSize(
                signalClose + direction * F3TargetRR * distance);
            if (direction == 1 ? target <= signalClose : target >= signalClose)
                return;

            double contractRisk = distance
                * Instrument.MasterInstrument.PointValue + F3CostReservePerContract;
            if (contractRisk <= 0 || double.IsNaN(contractRisk)
                || double.IsInfinity(contractRisk)) return;

            int qty = (int)Math.Floor(Math.Min(
                (double)F3MaxContracts, F3FixedRiskDollars / contractRisk));
            if (qty < 1) return;

            f3PlannedEntry = signalClose;
            f3PlannedStop = stop;
            f3PlannedDirection = direction;
            f3PlannedQuantity = qty;
            f3EntryPending = true;
            f3EntrySession = sweep.SessionKey;
            f3TradesToday++;
            if (direction == 1) f3UsedLowSwing = sweep.SwingBar;
            else f3UsedHighSwing = sweep.SwingBar;

            string signalName = direction == 1 ? "F3Long" : "F3Short";
            SetStopLoss(signalName, CalculationMode.Price, stop, false);
            SetProfitTarget(signalName, CalculationMode.Price, target);

            if (State == State.Realtime)
                Print("[F3] SUBMIT " + signalName + " qty=" + qty
                    + " stop=" + stop + " target=" + target);
            if (direction == 1) EnterLong(0, qty, signalName);
            else EnterShort(0, qty, signalName);
        }

        private void F3ProcessM1()
        {
            if (CurrentBar < 2 * F3SwingStrength || TickSize <= 0
                || BarsPeriod.BarsPeriodType != BarsPeriodType.Minute
                || BarsPeriod.Value != 1 || !f3TimeZonesReady)
                return;

            DateTime time = Time[0];
            if (time.Date != f3TradeDate)
                F3ResetTradingDate(time.Date);

            string key; int code;
            DateTime barStart = time.AddMinutes(-1);
            bool inSession = F3SessionForBar(barStart, out key, out code);

            // End of session: flatten any position owned by this module.
            // London close is 11:00 UK; NY close is 15:30 ET.
            bool sessionLastBar = false;
            if (inSession)
            {
                DateTime eastern = DateTime.SpecifyKind(time, DateTimeKind.Unspecified);
                DateTime uk = TimeZoneInfo.ConvertTime(eastern, f3Eastern, f3London);
                sessionLastBar = code == 1
                    ? uk.TimeOfDay >= TimeSpan.FromHours(11)
                    : eastern.TimeOfDay >= new TimeSpan(15, 30, 0);
            }
            if ((!inSession || sessionLastBar)
                && !string.IsNullOrEmpty(f3EntrySession)
                && Position.MarketPosition != MarketPosition.Flat)
            {
                if (Position.MarketPosition == MarketPosition.Long)
                    ExitLong(0, Position.Quantity, "F3SessionExit", "F3Long");
                else
                    ExitShort(0, Position.Quantity, "F3SessionExit", "F3Short");
            }
            if (!inSession || sessionLastBar)
            {
                f3Pending = null;
                return;
            }

            if (key != f3CurrentSession)
                F3ResetSession(key);

            bool safe = !f3OrderFault && !f3EntryPending
                && f3TradesToday < F3MaxTradesPerDay
                && Position.MarketPosition == MarketPosition.Flat
                && CurrentBar > f3LastExitBar;
            if (State == State.Realtime)
                safe = safe && key != f3BlockedSession
                    && (!F3MNQOnlyWhenLive ||
                        Instrument.MasterInstrument.Name == "MNQ")
                    && Account != null && PositionAccount != null
                    && PositionAccount.MarketPosition == MarketPosition.Flat;

            // Confirm pivots AFTER evaluating this candle's signal. A pivot
            // confirmed at this close is first tradeable next candle.
            if (safe)
            {
                if (f3Pending != null) F3CheckConfirmation();
                else F3FindSweep();
            }
            F3ConfirmSwings();
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress == 0) F3ProcessM1();
        }

        protected override void OnExecutionUpdate(
            Execution execution, string executionId, double price,
            int quantity, MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution == null || execution.Order == null
                || execution.Order.OrderState != OrderState.Filled) return;

            Order order = execution.Order;
            if (order.Name == "F3Long" || order.Name == "F3Short")
            {
                f3EntryPending = false;
                double fill = order.AverageFillPrice;
                double distance = f3PlannedDirection == 1
                    ? fill - f3PlannedStop : f3PlannedStop - fill;
                if (State == State.Realtime)
                {
                    double adverse = f3PlannedDirection == 1
                        ? (fill - f3PlannedEntry) / TickSize
                        : (f3PlannedEntry - fill) / TickSize;
                    double actualCashRisk = Math.Abs(distance)
                        * Instrument.MasterInstrument.PointValue * f3PlannedQuantity
                        + F3CostReservePerContract * f3PlannedQuantity;
                    if (distance < TickSize - 1e-9
                        || adverse > F3MaxAdverseEntrySlippageTicks
                        || actualCashRisk > F3FixedRiskDollars + 0.01)
                    {
                        f3OrderFault = true;
                        Print("[F3] EMERGENCY: adverse fill / cash risk beyond budget.");
                        if (marketPosition == MarketPosition.Long)
                            ExitLong(0, Position.Quantity, "F3Emergency", "F3Long");
                        else if (marketPosition == MarketPosition.Short)
                            ExitShort(0, Position.Quantity, "F3Emergency", "F3Short");
                        return;
                    }
                }
                if (distance >= TickSize - 1e-9)
                {
                    double target = Instrument.MasterInstrument.RoundToTickSize(
                        fill + f3PlannedDirection * F3TargetRR * distance);
                    SetProfitTarget(order.Name, CalculationMode.Price, target);
                }
            }
            else if (marketPosition == MarketPosition.Flat
                && (order.OrderAction == OrderAction.Sell
                    || order.OrderAction == OrderAction.BuyToCover))
            {
                f3LastExitBar = CurrentBars[0];
                f3EntrySession = "";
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
                f3OrderFault = true;
                f3EntryPending = false;
                Print("[F3] ORDER ERROR " + order.Name + " " + error + " " + comment);
            }
            else if ((order.Name == "F3Long" || order.Name == "F3Short")
                && orderState == OrderState.Cancelled)
            {
                f3OrderFault = true;
                f3EntryPending = false;
                Print("[F3] ENTRY CANCELLED: reconcile account orders.");
            }
        }

        [NinjaScriptProperty]
        [Range(0.1, 20.0)]
        [Display(Name = "Target reward-to-risk (R)", GroupName = "F3 Risk", Order = 1)]
        public double F3TargetRR { get; set; }

        [NinjaScriptProperty]
        [Range(1, 15)]
        [Display(Name = "Pivot strength (bars each side)", GroupName = "F3 Setup", Order = 1)]
        public int F3SwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(10, 1000)]
        [Display(Name = "Swing lookback (M1 bars)", GroupName = "F3 Setup", Order = 2)]
        public int F3SwingLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Range(1.0, 1000000.0)]
        [Display(Name = "Fixed risk dollars", GroupName = "F3 Risk", Order = 2)]
        public double F3FixedRiskDollars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Maximum contracts", GroupName = "F3 Risk", Order = 3)]
        public int F3MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 1000.0)]
        [Display(Name = "Cost reserve per contract ($)", GroupName = "F3 Risk", Order = 4)]
        public double F3CostReservePerContract { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "Maximum trades per day", GroupName = "F3 Risk", Order = 5)]
        public int F3MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Maximum adverse entry slippage (ticks)", GroupName = "F3 Safety", Order = 1)]
        public int F3MaxAdverseEntrySlippageTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "MNQ only for realtime", GroupName = "F3 Safety", Order = 2)]
        public bool F3MNQOnlyWhenLive { get; set; }
    }
}
