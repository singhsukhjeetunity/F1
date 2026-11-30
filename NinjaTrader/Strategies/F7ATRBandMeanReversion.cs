// F7ATRBandMeanReversion.cs
// Standalone MNQ 5-minute ATR-band long + one-bar upper-wick short.
// Research replication of the rules documented at:
// https://www.iqcapital.io/success-stories/mnq
// NOT independently backtested or NinjaTrader-compiled.
// NOTE: Short no-stop mode is BACKTEST ONLY; realtime shorts require
// UseShortEmergencyStop=true. All timestamps assume NinjaTrader ET.
using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;

namespace NinjaTrader.NinjaScript.Strategies
{
    public class F7ATRBandMeanReversion : Strategy
    {
        private const string LongSignal = "F7ATRLong";
        private const string ShortSignal = "F7WickShort";

        private ATR atr;
        private Order longOrder;
        private bool shortQueued;
        private int shortQueuedBar = -1;
        private int shortSignalBar = -1;
        private double shortQueuedATR;
        private bool shortEntryPending, faulted, warnedUnprotectedShort;
        private int entriesToday;
        private DateTime countDate = DateTime.MinValue;

        // Previous completed RTH daily candle, reconstructed causally
        // from M5 OHLCV. No daily/security request or future bar use.
        private DateTime rthDate = DateTime.MinValue;
        private bool rthObserved, rthStartedAtOpen, priorRthAvailable, priorRthBearish;
        private double rthDayOpen, rthDayClose;
        private int lastLongExitBar = -1, lastShortExitBar = -1;
        private string countedLongOrder = null;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "F7ATRBandMeanReversion";
                Description = "MNQ M5 ATR-band buy limit and one-candle shooting-star short (historical no-stop short research only).";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.AllEntries;
                BarsRequiredToTrade = 30;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 60;
                StartBehavior = StartBehavior.WaitUntilFlat;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                ConnectionLossHandling = ConnectionLossHandling.StopStrategy;
                NumberRestartAttempts = 0;
                IsInstantiatedOnEachOptimizationIteration = true;

                EnableLongs = true;
                EnableShorts = true;
                AtrPeriod = 14;
                LongEntryAtrMultiplier = 3.1;
                LongStopAtrMultiplier = 1.5;
                LongTargetAtrMultiplier = 2.0;
                UpperWickToBodyMinimum = 2.0;
                LowerWickToUpperMaximum = 0.10;
                MinimumShortBodyTicks = 1;
                ShortHoldingBars = 1;
                RequirePreviousRthBearish = false;
                UseShortEmergencyStop = false;       // source-original, historical ONLY
                ShortEmergencyStopAtrMultiplier = 3.0;

                SessionStartHHmmss = 93500;          // first M5 candle is 09:30-09:35
                LastEntryHHmmss = 155500;
                FlattenHHmmss = 155500;               // 5-minute close-to-open buffer
                EnableTimeFlatten = true;

                UseFixedRiskSizingForLong = true;
                LongFixedContracts = 4;
                FixedRiskDollars = 100.0;
                ShortFixedContracts = 1;
                ApplyRiskSizingToProtectedShort = true;
                MaxContracts = 10;
                CostReservePerContract = 1.24;
                MaxEntriesPerDay = 0;                // 0 = unlimited
                CooldownBarsAfterExit = 0;
                PrintDiagnostics = true;
            }
            else if (State == State.DataLoaded)
                atr = ATR(AtrPeriod);
            else if (State == State.Realtime)
            {
                // The historical order object needs mapping when the
                // strategy transitions to its real-time order instance.
                if (longOrder != null)
                    longOrder = GetRealtimeOrder(longOrder);
            }
        }

        private static bool IsWorking(Order order)
        {
            return order != null &&
                (order.OrderState == OrderState.Submitted
                 || order.OrderState == OrderState.Accepted
                 || order.OrderState == OrderState.Working
                 || order.OrderState == OrderState.ChangePending
                 || order.OrderState == OrderState.ChangeSubmitted
                 || order.OrderState == OrderState.CancelPending
                 || order.OrderState == OrderState.CancelSubmitted
                 || order.OrderState == OrderState.PartFilled);
        }

        private bool IsMNQM5()
        {
            return BarsPeriod.BarsPeriodType == BarsPeriodType.Minute
                && BarsPeriod.Value == 5
                && Instrument.MasterInstrument.Name == "MNQ";
        }

        private double Round(double price)
        {
            return Instrument.MasterInstrument.RoundToTickSize(price);
        }

        private int TicksFromATR(double signalATR, double multiplier)
        {
            return Math.Max(1,
                (int)Math.Round(signalATR * multiplier / TickSize,
                    MidpointRounding.AwayFromZero));
        }

        private bool InResearchOrProtectedRealtime()
        {
            // A no-stop short may only be filled during Historical state.
            if (State != State.Realtime || UseShortEmergencyStop)
                return true;
            if (!warnedUnprotectedShort)
            {
                warnedUnprotectedShort = true;
                Print("[F7_SAFETY] Realtime no-stop shorts BLOCKED. "
                    + "Enable UseShortEmergencyStop and retest in Sim101.");
            }
            return false;
        }

        private void UpdateCalendar(int clock)
        {
            if (countDate != Time[0].Date)
            {
                countDate = Time[0].Date;
                entriesToday = 0;
            }

            if (rthDate != Time[0].Date)
            {
                if (rthObserved)
                {
                    priorRthAvailable = rthStartedAtOpen;
                    priorRthBearish = rthDayClose < rthDayOpen;
                }
                rthDate = Time[0].Date;
                rthObserved = false;
                rthStartedAtOpen = false;
            }

            // The 09:30-09:35 bar is end-stamped 09:35.
            if (clock >= 93500 && clock <= 160000)
            {
                if (!rthObserved)
                {
                    rthDayOpen = Open[0];
                    rthObserved = true;
                    rthStartedAtOpen = clock == 93500;
                }
                rthDayClose = Close[0];
            }
        }

        private bool IsUpperWickSignal()
        {
            double body = Math.Abs(Close[0] - Open[0]);
            if (body < MinimumShortBodyTicks * TickSize)
                return false;
            double upper = High[0] - Math.Max(Close[0], Open[0]);
            double lower = Math.Min(Close[0], Open[0]) - Low[0];
            return upper > 0.0
                && upper >= UpperWickToBodyMinimum * body
                && lower <= LowerWickToUpperMaximum * upper;
        }

        private int LongQuantity(int stopTicks)
        {
            int hardCap = Math.Max(1, MaxContracts);
            if (!UseFixedRiskSizingForLong)
                return Math.Min(LongFixedContracts, hardCap);
            double riskPerContract = stopTicks * TickSize
                * Instrument.MasterInstrument.PointValue
                + CostReservePerContract;
            if (riskPerContract <= 0)
                return 0;
            return (int)Math.Min(hardCap,
                Math.Floor(FixedRiskDollars / riskPerContract));
        }

        private int ShortQuantity(int stopTicks)
        {
            int qty = Math.Min(ShortFixedContracts, MaxContracts);
            // Without a real stop, NEVER pretend sizing caps actual losses.
            if (!UseShortEmergencyStop || !ApplyRiskSizingToProtectedShort)
                return qty;
            double riskPerContract = stopTicks * TickSize
                * Instrument.MasterInstrument.PointValue
                + CostReservePerContract;
            if (riskPerContract <= 0)
                return 0;
            return (int)Math.Min(qty,
                Math.Floor(FixedRiskDollars / riskPerContract));
        }

        private void CancelLongLimit(string reason)
        {
            if (IsWorking(longOrder) &&
                longOrder.OrderState != OrderState.CancelPending &&
                longOrder.OrderState != OrderState.CancelSubmitted)
            {
                if (PrintDiagnostics)
                    Print("[F7_CANCEL] " + reason + " " + Time[0]);
                CancelOrder(longOrder);
            }
        }

        private void PlaceOrRepriceLong(double sourceATR)
        {
            double limitPrice = Round(Close[0] - LongEntryAtrMultiplier * sourceATR);
            int stopTicks = TicksFromATR(sourceATR, LongStopAtrMultiplier);
            int targetTicks = TicksFromATR(sourceATR, LongTargetAtrMultiplier);
            int qty = LongQuantity(stopTicks);

            if (qty < 1)
            {
                CancelLongLimit("unaffordable fixed-risk entry");
                return;
            }
            if (limitPrice >= Close[0])
            {
                CancelLongLimit("invalid limit above signal close");
                return;
            }

            // These tick distances are bound to the most recently placed
            // entry. NinjaTrader converts them to fill-relative prices when
            // the entry executes. Do NOT update them while in a position.
            SetStopLoss(LongSignal, CalculationMode.Ticks, stopTicks, false);
            SetProfitTarget(LongSignal, CalculationMode.Ticks, targetTicks);

            if (!IsWorking(longOrder))
            {
                if (PrintDiagnostics)
                    Print("[F7_LONG_LIMIT] " + Time[0].ToString("yyyy-MM-dd HH:mm")
                        + " qty=" + qty + " price=" + limitPrice
                        + " ATR=" + sourceATR.ToString("F3")
                        + " SLticks=" + stopTicks + " TPticks=" + targetTicks);
                EnterLongLimit(0, true, qty, limitPrice, LongSignal);
            }
            else if ((longOrder.OrderState == OrderState.Working ||
                      longOrder.OrderState == OrderState.Accepted) &&
                     (Math.Abs(longOrder.LimitPrice - limitPrice) >= TickSize * 0.5 ||
                      longOrder.Quantity != qty))
            {
                if (PrintDiagnostics)
                    Print("[F7_REPRICE] " + Time[0].ToString("yyyy-MM-dd HH:mm")
                        + " qty=" + qty + " price=" + limitPrice);
                ChangeOrder(longOrder, qty, limitPrice, 0);
            }
        }

        private void SubmitShortAfterLongCancellation()
        {
            if (!shortQueued || CurrentBar != shortQueuedBar
                || Position.MarketPosition != MarketPosition.Flat
                || shortEntryPending || faulted)
            {
                shortQueued = false;
                return;
            }

            shortQueued = false;
            if (!InResearchOrProtectedRealtime()) return;
            double signalATR = shortQueuedATR;
            int protectiveTicks = TicksFromATR(signalATR,
                ShortEmergencyStopAtrMultiplier);
            int qty = ShortQuantity(protectiveTicks);
            if (qty < 1) return;

            if (UseShortEmergencyStop)
                SetStopLoss(ShortSignal, CalculationMode.Ticks,
                    protectiveTicks, false);
            // IMPORTANT: No stop/target is submitted in historical no-stop
            // mode, matching the article's model. Such trades are
            // prohibited by InResearchOrProtectedRealtime() in realtime.

            shortEntryPending = true;
            shortSignalBar = CurrentBar;
            entriesToday++;
            if (PrintDiagnostics)
                Print("[F7_SHORT_SIGNAL] "
                    + Time[0].ToString("yyyy-MM-dd HH:mm")
                    + " qty=" + qty + " ATR=" + signalATR.ToString("F3")
                    + " protection=" + (UseShortEmergencyStop
                        ? protectiveTicks + " ticks" : "NONE (RESEARCH ONLY)"));
            EnterShort(qty, ShortSignal);
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0 || !IsMNQM5() || TickSize <= 0)
                return;
            int clock = ToTime(Time[0]);
            UpdateCalendar(clock);
            if (CurrentBar < Math.Max(BarsRequiredToTrade, AtrPeriod + 2))
                return;

            if (Position.MarketPosition == MarketPosition.Short)
            {
                // Signal on bar N close -> market fill at bar N+1 open
                // -> market exit submitted at bar N+1 close
                // -> normally fills at N+2 open (~5 minutes after entry).
                if (shortSignalBar >= 0 && CurrentBar >= shortSignalBar + ShortHoldingBars)
                {
                    ExitShort("F7ShortOneBarExit", ShortSignal);
                    return;
                }
                if (EnableTimeFlatten && clock >= FlattenHHmmss)
                    ExitShort("F7ShortTimeExit", ShortSignal);
                return;
            }

            if (Position.MarketPosition == MarketPosition.Long)
            {
                if (EnableTimeFlatten && clock >= FlattenHHmmss)
                    ExitLong("F7LongTimeExit", LongSignal);
                return;
            }

            if (EnableTimeFlatten && clock >= FlattenHHmmss)
            {
                shortQueued = false;
                CancelLongLimit("session flatten cutoff");
                return;
            }

            // End-stamped 09:35 corresponds to the opening bar CLOSE.
            // It may be used to place a limit for the SECOND 5m candle,
            // never for a fill during the opening candle itself.
            bool longWindow = clock >= SessionStartHHmmss
                && clock < LastEntryHHmmss;
            bool shortWindow = clock > SessionStartHHmmss
                && clock < LastEntryHHmmss;

            if (!longWindow)
            {
                shortQueued = false;
                CancelLongLimit("outside entry window");
                return;
            }

            if (shortEntryPending || shortQueued || faulted)
                return;
            if (MaxEntriesPerDay > 0 && entriesToday >= MaxEntriesPerDay)
            {
                CancelLongLimit("entry cap");
                return;
            }
            if (CooldownBarsAfterExit > 0 &&
                CurrentBar - Math.Max(lastLongExitBar, lastShortExitBar)
                    <= CooldownBarsAfterExit)
            {
                CancelLongLimit("cooldown");
                return;
            }

            double sourceATR = atr[0]; // just-closed candle: next bar's ATR[1]
            if (double.IsNaN(sourceATR) || sourceATR <= TickSize)
            {
                CancelLongLimit("invalid ATR");
                return;
            }

            // SHORT takes priority only after a resting long order is
            // *confirmed cancelled*. This prevents simultaneous long/short
            // entries from racing. If cancellation arrives too late, skip.
            bool shortSignal = EnableShorts && shortWindow
                && IsUpperWickSignal()
                && (!RequirePreviousRthBearish
                    || (priorRthAvailable && priorRthBearish))
                && InResearchOrProtectedRealtime();

            if (shortSignal)
            {
                shortQueued = true;
                shortQueuedBar = CurrentBar;
                shortQueuedATR = sourceATR;
                if (IsWorking(longOrder))
                    CancelLongLimit("wick short takes priority");
                else
                    SubmitShortAfterLongCancellation();
                return;
            }

            if (EnableLongs)
                PlaceOrRepriceLong(sourceATR);
            else
                CancelLongLimit("long path disabled");
        }

        protected override void OnOrderUpdate(Order order, double limitPrice,
            double stopPrice, int quantity, int filled,
            double averageFillPrice, OrderState orderState, DateTime time,
            ErrorCode error, string comment)
        {
            if (order == null) return;

            if (order.Name == LongSignal &&
                order.OrderAction == OrderAction.Buy)
            {
                longOrder = order;
                if (orderState == OrderState.Filled ||
                    (orderState == OrderState.Cancelled && filled > 0))
                    shortQueued = false;

                if (orderState == OrderState.Cancelled)
                {
                    longOrder = null;
                    if (filled == 0 && shortQueued)
                        SubmitShortAfterLongCancellation();
                }
                else if (orderState == OrderState.Filled)
                    longOrder = null;
            }

            if (orderState == OrderState.Rejected
                || error != ErrorCode.NoError)
            {
                faulted = true;
                shortQueued = false;
                shortEntryPending = false;
                Print("[F7_ORDER_FAULT] " + time.ToString("yyyy-MM-dd HH:mm:ss")
                    + " " + order.Name + " " + orderState
                    + " " + error + " " + comment
                    + ". Halt further entries; inspect account/orders.");
            }

            if (order.Name == ShortSignal &&
                (order.OrderAction == OrderAction.SellShort) &&
                orderState == OrderState.Cancelled)
            {
                shortEntryPending = false;
                faulted = true;
                Print("[F7_ORDER_FAULT] Short entry cancelled unexpectedly.");
            }
        }

        protected override void OnExecutionUpdate(Execution execution,
            string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution == null || execution.Order == null)
                return;

            if (execution.Name == LongSignal &&
                execution.Order.OrderAction == OrderAction.Buy)
            {
                shortQueued = false;
                // Count one entry/order, not every partial fill.
                if (countedLongOrder != execution.Order.OrderId)
                {
                    countedLongOrder = execution.Order.OrderId;
                    entriesToday++;
                }
                if (PrintDiagnostics)
                    Print("[F7_LONG_FILL] " + time + " qty=" + quantity
                        + " at=" + price);
            }
            else if (execution.Name == ShortSignal &&
                execution.Order.OrderAction == OrderAction.SellShort)
            {
                shortEntryPending = false;
                if (PrintDiagnostics)
                    Print("[F7_SHORT_FILL] " + time + " qty=" + quantity
                        + " at=" + price);
            }

            if (marketPosition == MarketPosition.Flat)
            {
                if (execution.Order.OrderAction == OrderAction.Sell)
                    lastLongExitBar = CurrentBar;
                if (execution.Order.OrderAction == OrderAction.BuyToCover)
                {
                    lastShortExitBar = CurrentBar;
                    shortSignalBar = -1;
                }
            }
        }

        [NinjaScriptProperty]
        [Display(Name="Enable ATR-band longs", GroupName="01 Signals", Order=1)]
        public bool EnableLongs { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Enable upper-wick shorts", GroupName="01 Signals", Order=2)]
        public bool EnableShorts { get; set; }
        [NinjaScriptProperty]
        [Range(2,200)]
        [Display(Name="Wilder ATR period", GroupName="01 Signals", Order=3)]
        public int AtrPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,20.0)]
        [Display(Name="Long entry distance x ATR", GroupName="01 Signals", Order=4)]
        public double LongEntryAtrMultiplier { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,20.0)]
        [Display(Name="Long stop distance x ATR", GroupName="01 Signals", Order=5)]
        public double LongStopAtrMultiplier { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,20.0)]
        [Display(Name="Long target distance x ATR", GroupName="01 Signals", Order=6)]
        public double LongTargetAtrMultiplier { get; set; }

        [NinjaScriptProperty]
        [Range(0.1,30.0)]
        [Display(Name="Upper wick minimum / candle body", GroupName="02 Shorts", Order=1)]
        public double UpperWickToBodyMinimum { get; set; }
        [NinjaScriptProperty]
        [Range(0.0,1.0)]
        [Display(Name="Lower wick maximum / upper wick", GroupName="02 Shorts", Order=2)]
        public double LowerWickToUpperMaximum { get; set; }
        [NinjaScriptProperty]
        [Range(0,100)]
        [Display(Name="Minimum short candle body ticks", GroupName="02 Shorts", Order=3)]
        public int MinimumShortBodyTicks { get; set; }
        [NinjaScriptProperty]
        [Range(1,20)]
        [Display(Name="Hold short for N M5 bars", GroupName="02 Shorts", Order=4)]
        public int ShortHoldingBars { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Prior completed RTH day must be bearish", GroupName="02 Shorts", Order=4)]
        public bool RequirePreviousRthBearish { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Use emergency short stop (REQUIRED live)", GroupName="02 Shorts", Order=5)]
        public bool UseShortEmergencyStop { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,20.0)]
        [Display(Name="Emergency short stop x signal ATR", GroupName="02 Shorts", Order=6)]
        public double ShortEmergencyStopAtrMultiplier { get; set; }

        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="First eligible bar-close ET HHmmss", GroupName="03 Session", Order=1)]
        public int SessionStartHHmmss { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="Last eligible bar-close ET HHmmss (exclusive)", GroupName="03 Session", Order=2)]
        public int LastEntryHHmmss { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="Flatten signal ET HHmmss", GroupName="03 Session", Order=3)]
        public int FlattenHHmmss { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Request flatten at cutoff", GroupName="03 Session", Order=4)]
        public bool EnableTimeFlatten { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Long fixed-dollar risk sizing", GroupName="04 Sizing", Order=1)]
        public bool UseFixedRiskSizingForLong { get; set; }
        [NinjaScriptProperty]
        [Range(1,100)]
        [Display(Name="Fixed long contracts if risk sizing off", GroupName="04 Sizing", Order=2)]
        public int LongFixedContracts { get; set; }
        [NinjaScriptProperty]
        [Range(1.0,1000000.0)]
        [Display(Name="Planned-dollar risk", GroupName="04 Sizing", Order=3)]
        public double FixedRiskDollars { get; set; }
        [NinjaScriptProperty]
        [Range(1,100)]
        [Display(Name="Fixed short contracts (hard cap)", GroupName="04 Sizing", Order=4)]
        public int ShortFixedContracts { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Risk-size protected shorts", GroupName="04 Sizing", Order=5)]
        public bool ApplyRiskSizingToProtectedShort { get; set; }
        [NinjaScriptProperty]
        [Range(1,100)]
        [Display(Name="Max MNQ contracts", GroupName="04 Sizing", Order=6)]
        public int MaxContracts { get; set; }
        [NinjaScriptProperty]
        [Range(0.0,1000.0)]
        [Display(Name="Per-contract cost reserve USD", GroupName="04 Sizing", Order=7)]
        public double CostReservePerContract { get; set; }
        [NinjaScriptProperty]
        [Range(0,200)]
        [Display(Name="Maximum entries per ET date (0=off)", GroupName="04 Sizing", Order=8)]
        public int MaxEntriesPerDay { get; set; }
        [NinjaScriptProperty]
        [Range(0,50)]
        [Display(Name="Cooldown bars after exit", GroupName="04 Sizing", Order=9)]
        public int CooldownBarsAfterExit { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Print order diagnostics", GroupName="05 Debug", Order=1)]
        public bool PrintDiagnostics { get; set; }
    }
}
