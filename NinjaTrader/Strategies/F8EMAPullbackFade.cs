// F8EMAPullbackFade.cs — F8 REBUILD / frequency diagnostics.
// MNQ M1 EMA20/100 pullback + MNQ M3 EMA8/21 fade.
// SAME mechanical entry definitions; Wilder ATR + completed RTH candles.
// One shared position/pending-order lock; both entries route to M1.
// NEW: max hold (30min default; 0 disables), gap-free RTH ATR default,
// per-model DAILY SIGNAL / SKIP counters, independently editable risk.
// Research-only; NOT compiled or backtested in NT8. Use Eastern clock.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;

namespace NinjaTrader.NinjaScript.Strategies
{
    public class F8EMAPullbackFade : Strategy
    {
        private const string PbLong = "F8PBLong";
        private const string PbShort = "F8PBShort";
        private const string FdLong = "F8FDLong";
        private const string FdShort = "F8FDShort";

        private sealed class RthEma
        {
            private readonly int length;
            private readonly double alpha;
            private int seen;
            public double Value { get; private set; }
            public bool Ready { get { return seen >= length; } }
            public RthEma(int n) { length = n; alpha = 2.0 / (n + 1.0); Reset(); }
            public void Reset() { seen = 0; Value = double.NaN; }
            public void Add(double close)
            {
                Value = seen == 0 ? close : Value + alpha * (close - Value);
                seen++;
            }
        }

        private sealed class RthAtr
        {
            private readonly int length;
            private int count;
            private double trSum;
            public double Value { get; private set; }
            public bool Ready { get { return count >= length; } }
            public RthAtr(int n) { length = n; Reset(); }
            public void Reset() { count = 0; trSum = 0; Value = double.NaN; }
            public void Add(double trueRange)
            {
                if (count < length)
                {
                    trSum += trueRange;
                    count++;
                    if (count == length) Value = trSum / length;
                }
                else Value = ((length - 1.0) * Value + trueRange) / length;
            }
        }

        private sealed class Model
        {
            private readonly RthEma fast;
            private readonly RthEma slow;
            private readonly RthAtr atr;
            private DateTime lastRthDate = DateTime.MinValue;
            private double priorClose;
            private bool hasPriorClose;

            public bool Ready { get; private set; }
            public bool UpCross { get; private set; }
            public bool DownCross { get; private set; }
            public double Fast { get { return fast.Value; } }
            public double Slow { get { return slow.Value; } }
            public double Atr { get { return atr.Value; } }

            // A model emits a signal before any shared position/risk gate.
            public int RawSignals, Submitted, Filled, RiskSkips, BusySkips;
            public int SessionSkips, CooldownSkips, FaultSkips, TimeExits;
            public double LastOneContractRisk;

            public Model(int fastLength, int slowLength, int atrLength)
            {
                fast = new RthEma(fastLength);
                slow = new RthEma(slowLength);
                atr = new RthAtr(atrLength);
            }

            public void ResetCounts()
            {
                RawSignals = 0; Submitted = 0; Filled = 0;
                RiskSkips = 0; BusySkips = 0; SessionSkips = 0;
                CooldownSkips = 0; FaultSkips = 0; TimeExits = 0;
                LastOneContractRisk = 0;
            }

            public void Add(DateTime timestamp, double hi, double lo, double close,
                bool resetEachSession, bool removeOvernightGap)
            {
                bool newDate = timestamp.Date != lastRthDate;
                if (newDate)
                {
                    lastRthDate = timestamp.Date;
                    if (resetEachSession)
                    {
                        fast.Reset(); slow.Reset(); atr.Reset();
                        hasPriorClose = false;
                    }
                }

                // RTH-only ATR with configurable treatment of the overnight
                // gap. No overnight bars ever enter the EMA/ATR recurrence.
                double tr = Math.Max(0.0, hi - lo);
                if (hasPriorClose && (!newDate || !removeOvernightGap))
                {
                    tr = Math.Max(tr, Math.Max(Math.Abs(hi - priorClose),
                                               Math.Abs(lo - priorClose)));
                }

                double previousFast = fast.Value;
                double previousClose = priorClose;
                bool previousReady = fast.Ready;

                fast.Add(close);
                slow.Add(close);
                atr.Add(tr);
                Ready = fast.Ready && slow.Ready && atr.Ready;
                // Strict completed-close crosses. No prior/future bar reads.
                UpCross = Ready && previousReady
                    && previousClose <= previousFast && close > fast.Value;
                DownCross = Ready && previousReady
                    && previousClose >= previousFast && close < fast.Value;

                priorClose = close;
                hasPriorClose = true;
            }
        }

        private Model pullback, fade;
        private bool entryPending, exitPending, orderFault;
        private string activeEntry = "";
        private string pendingEntry = "";
        private int activeModel; // 1 = pullback, 2 = fade
        private int primaryEntryBar = -1;
        private int lastExitPrimaryBar = -1000000;
        private DateTime activeEntryDate = DateTime.MinValue;
        private DateTime lastRthDate = DateTime.MinValue;
        private bool summaryPrinted;
        private int entriesToday;
        private readonly HashSet<string> countedEntryOrders = new HashSet<string>();

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "F8 EMA Pullback & Fade";
                Description = "F8 rebuild: RTH-only M1 pullback and M3 fade, same EMA crosses, shared position, turnover controls and per-model diagnostics.";
                Calculate = Calculate.OnBarClose;
                BarsRequiredToTrade = 0; // allow RTH-only indicator warmup from first bar
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.AllEntries;
                IsInstantiatedOnEachOptimizationIteration = true;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 60;
                StartBehavior = StartBehavior.WaitUntilFlat;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                ConnectionLossHandling = ConnectionLossHandling.StopStrategy;
                NumberRestartAttempts = 0;

                EnablePullback = true;
                PullbackFastPeriod = 20;
                PullbackSlowPeriod = 100;
                PullbackATRPeriod = 14;
                PullbackStopATR = 4.0;
                PullbackTargetATR = 6.0;
                PullbackRiskDollars = 200.0; // prior F8 used $100
                PullbackMaxHoldMinutes = 30; // new turnover exit; set 0 for original exits

                EnableFade = true;
                FadeFastPeriod = 8;
                FadeSlowPeriod = 21;
                FadeATRPeriod = 14;
                FadeStopATR = 2.5;
                FadeTargetATR = 3.75;
                FadeRiskDollars = 200.0; // prior F8 used $100
                FadeMaxHoldMinutes = 30; // new turnover exit; set 0 for original exits

                RTHStart = 93000;
                RTHEnd = 160000;
                LastPullbackSignal = 155600;
                LastFadeSignal = 155100;
                FlattenAt = 155800;
                ResetRTHIndicatorsEachDay = false;
                ExcludeOvernightGapFromATR = true; // change from prior F8

                MaxContracts = 10;
                PerContractCostReserve = 1.24;
                MaxEntriesPerDay = 0;
                BarsAfterExit = 0;
                MinATRPoints = 0;
                PrintDailySummary = true;
                PrintEachSignal = false;
                PrintRiskSkips = true;
            }
            else if (State == State.Configure)
            {
                AddDataSeries(BarsPeriodType.Minute, 3);
            }
            else if (State == State.DataLoaded)
            {
                pullback = new Model(PullbackFastPeriod, PullbackSlowPeriod,
                    PullbackATRPeriod);
                fade = new Model(FadeFastPeriod, FadeSlowPeriod,
                    FadeATRPeriod);
            }
        }

        private bool HasExpectedSeries()
        {
            return Instrument != null
                && Instrument.MasterInstrument.Name == "MNQ"
                && BarsArray != null && BarsArray.Length == 2
                && BarsArray[0].BarsPeriod.BarsPeriodType == BarsPeriodType.Minute
                && BarsArray[0].BarsPeriod.Value == 1
                && BarsArray[1].BarsPeriod.BarsPeriodType == BarsPeriodType.Minute
                && BarsArray[1].BarsPeriod.Value == 3
                && TickSize > 0;
        }

        private bool IsRthBar(DateTime timestamp)
        {
            int clock = ToTime(timestamp);
            return timestamp.DayOfWeek != DayOfWeek.Saturday
                && timestamp.DayOfWeek != DayOfWeek.Sunday
                && clock > RTHStart && clock <= RTHEnd;
        }

        private void StartNewDate(DateTime timestamp)
        {
            if (timestamp.Date == lastRthDate) return;
            if (lastRthDate != DateTime.MinValue && !summaryPrinted)
                PrintSummary("missing-final-bar");
            lastRthDate = timestamp.Date;
            entriesToday = 0;
            summaryPrinted = false;
            pullback.ResetCounts();
            fade.ResetCounts();
        }

        private void PrintSummary(string reason)
        {
            if (summaryPrinted || !PrintDailySummary
                || lastRthDate == DateTime.MinValue) return;
            Print("[F8_DAY] " + lastRthDate.ToString("yyyy-MM-dd")
                + " reason=" + reason
                + " PB raw=" + pullback.RawSignals + " ordered=" + pullback.Submitted
                + " filled=" + pullback.Filled + " risk=" + pullback.RiskSkips
                + " occupied=" + pullback.BusySkips
                + " time=" + pullback.SessionSkips
                + " cooldown=" + pullback.CooldownSkips
                + " fault=" + pullback.FaultSkips
                + " maxHoldExit=" + pullback.TimeExits
                + " lastOneContractRisk=" + pullback.LastOneContractRisk.ToString("F2")
                + " | FD raw=" + fade.RawSignals + " ordered=" + fade.Submitted
                + " filled=" + fade.Filled + " risk=" + fade.RiskSkips
                + " occupied=" + fade.BusySkips
                + " time=" + fade.SessionSkips
                + " cooldown=" + fade.CooldownSkips
                + " fault=" + fade.FaultSkips
                + " maxHoldExit=" + fade.TimeExits
                + " lastOneContractRisk=" + fade.LastOneContractRisk.ToString("F2"));
            summaryPrinted = true;
        }

        private static bool IsEntryName(string name)
        {
            return name == PbLong || name == PbShort
                || name == FdLong || name == FdShort;
        }

        private int Ticks(double points)
        {
            return Math.Max(1, (int)Math.Round(points / TickSize,
                MidpointRounding.AwayFromZero));
        }

        private void Submit(Model model, bool isFade, int direction,
            DateTime timestamp)
        {
            model.RawSignals++;
            string label = isFade ? "FD" : "PB";
            int clock = ToTime(timestamp);
            int cutoff = isFade ? LastFadeSignal : LastPullbackSignal;

            if (clock >= FlattenAt || clock > cutoff || clock <= RTHStart)
            {
                model.SessionSkips++;
                return;
            }
            if (orderFault)
            {
                model.FaultSkips++;
                return;
            }
            if (Position.MarketPosition != MarketPosition.Flat ||
                entryPending || exitPending)
            {
                model.BusySkips++;
                return;
            }
            if ((MaxEntriesPerDay > 0 && entriesToday >= MaxEntriesPerDay)
                || (BarsAfterExit > 0
                    && CurrentBars[0] - lastExitPrimaryBar <= BarsAfterExit))
            {
                model.CooldownSkips++;
                return;
            }

            double risk = isFade ? FadeRiskDollars : PullbackRiskDollars;
            double stopMultiple = isFade ? FadeStopATR : PullbackStopATR;
            double targetMultiple = isFade ? FadeTargetATR : PullbackTargetATR;
            int stopTicks = Ticks(model.Atr * stopMultiple);
            int targetTicks = Ticks(model.Atr * targetMultiple);

            double perContract = stopTicks * TickSize
                * Instrument.MasterInstrument.PointValue
                + PerContractCostReserve;
            model.LastOneContractRisk = perContract;
            if (perContract <= 0) return;
            int quantity = (int)Math.Min(MaxContracts, Math.Floor(risk / perContract));
            if (quantity < 1)
            {
                model.RiskSkips++;
                if (PrintRiskSkips)
                    Print("[F8_SKIP_RISK] " + timestamp.ToString("yyyy-MM-dd HH:mm")
                        + " model=" + label + " needs=$" + perContract.ToString("F2")
                        + " for 1 MNQ, budget=$" + risk.ToString("F2")
                        + " ATR=" + model.Atr.ToString("F3")
                        + " stopTicks=" + stopTicks);
                return; // NEVER break the fixed cash risk cap to manufacture trades.
            }

            string entry = isFade
                ? (direction > 0 ? FdLong : FdShort)
                : (direction > 0 ? PbLong : PbShort);
            SetStopLoss(entry, CalculationMode.Ticks, stopTicks, false);
            SetProfitTarget(entry, CalculationMode.Ticks, targetTicks);
            entryPending = true; // reserve before sending, even during callbacks
            pendingEntry = entry;
            entriesToday++;
            model.Submitted++;

            if (PrintEachSignal)
                Print("[F8_ORDER] " + timestamp.ToString("yyyy-MM-dd HH:mm")
                    + " model=" + label + " side=" + (direction > 0 ? "LONG" : "SHORT")
                    + " qty=" + quantity + " ATR=" + model.Atr.ToString("F3")
                    + " SLticks=" + stopTicks + " TPticks=" + targetTicks
                    + " riskBudget=" + risk.ToString("F2"));

            // Both signals submit to PRIMARY MNQ M1. M3 signal is emitted
            // only after its M3 bar closes; historical M1 fill is causal.
            if (direction > 0) EnterLong(0, quantity, entry);
            else EnterShort(0, quantity, entry);
        }

        private void Evaluate(Model model, bool isFade, DateTime barEnd)
        {
            if (!(isFade ? EnableFade : EnablePullback)) return;
            if (!model.Ready || double.IsNaN(model.Atr)
                || model.Atr <= TickSize * 0.01
                || model.Atr < MinATRPoints) return;

            int direction = 0;
            if (!isFade)
            {
                if (model.Fast > model.Slow && model.UpCross) direction = 1;
                else if (model.Fast < model.Slow && model.DownCross) direction = -1;
            }
            else
            {
                // FADE: cross against EMA8 while trend EMA8/21 remains aligned.
                if (model.Fast > model.Slow && model.DownCross) direction = 1;
                else if (model.Fast < model.Slow && model.UpCross) direction = -1;
            }

            if (direction != 0) Submit(model, isFade, direction, barEnd);
        }

        private void ExitActive(string reason)
        {
            if (Position.MarketPosition == MarketPosition.Flat
                || exitPending || activeEntry.Length == 0) return;

            exitPending = true;
            if (reason == "MaxHold")
            {
                if (activeModel == 1) pullback.TimeExits++;
                else if (activeModel == 2) fade.TimeExits++;
            }

            if (PrintEachSignal)
                Print("[F8_EXIT_REQUEST] " + Time[0].ToString("yyyy-MM-dd HH:mm")
                    + " reason=" + reason + " entry=" + activeEntry
                    + " quantity=" + Position.Quantity);

            if (Position.MarketPosition == MarketPosition.Long)
                ExitLong(0, Position.Quantity, "F8_" + reason, activeEntry);
            else
                ExitShort(0, Position.Quantity, "F8_" + reason, activeEntry);
        }

        private void HandlePosition(DateTime timestamp)
        {
            if (Position.MarketPosition == MarketPosition.Flat) return;
            int clock = ToTime(timestamp);
            if (clock >= FlattenAt)
            {
                ExitActive("SessionFlat");
                return;
            }
            int maxHold = activeModel == 1
                ? PullbackMaxHoldMinutes : FadeMaxHoldMinutes;
            if (maxHold > 0 && primaryEntryBar >= 0 &&
                CurrentBars[0] - primaryEntryBar >= maxHold)
                ExitActive("MaxHold");
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0 && BarsInProgress != 1) return;
            if (!HasExpectedSeries()) return;
            if (CurrentBars[BarsInProgress] < 0) return;

            DateTime stamp = Times[BarsInProgress][0];
            if (!IsRthBar(stamp)) return;

            double high = Highs[BarsInProgress][0];
            double low = Lows[BarsInProgress][0];
            double close = Closes[BarsInProgress][0];

            if (BarsInProgress == 0)
            {
                StartNewDate(stamp);
                pullback.Add(stamp, high, low, close,
                    ResetRTHIndicatorsEachDay, ExcludeOvernightGapFromATR);
                HandlePosition(stamp);
                Evaluate(pullback, false, stamp);
                if (ToTime(stamp) >= RTHEnd)
                    PrintSummary("session-end");
            }
            else
            {
                // M3 calculations are self-contained and updated only by
                // completed M3 RTH candles, not synthetic 1-minute samples.
                fade.Add(stamp, high, low, close,
                    ResetRTHIndicatorsEachDay, ExcludeOvernightGapFromATR);
                Evaluate(fade, true, stamp);
            }
        }

        protected override void OnExecutionUpdate(Execution execution,
            string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution == null || execution.Order == null) return;
            string name = execution.Order.Name;

            if (IsEntryName(name) &&
                (execution.Order.OrderAction == OrderAction.Buy ||
                 execution.Order.OrderAction == OrderAction.SellShort))
            {
                activeEntry = name;
                activeModel = name == PbLong || name == PbShort ? 1 : 2;
                activeEntryDate = time.Date;
                primaryEntryBar = CurrentBars[0];
                entryPending = false;
                pendingEntry = "";
                if (countedEntryOrders.Add(orderId ?? name + time.ToString("O")))
                {
                    if (activeModel == 1) pullback.Filled++;
                    else fade.Filled++;
                }
                if (PrintEachSignal)
                    Print("[F8_FILL] " + time.ToString("yyyy-MM-dd HH:mm:ss")
                        + " entry=" + name + " qty=" + quantity
                        + " at=" + price);
            }
            else if (marketPosition == MarketPosition.Flat && !IsEntryName(name))
            {
                lastExitPrimaryBar = CurrentBars[0];
                activeEntry = "";
                activeModel = 0;
                primaryEntryBar = -1;
                exitPending = false;
                entryPending = false;
                pendingEntry = "";
                if (PrintEachSignal)
                    Print("[F8_FLAT] " + time.ToString("yyyy-MM-dd HH:mm:ss")
                        + " exit=" + name + " at=" + price);
            }
        }

        protected override void OnOrderUpdate(Order order, double limitPrice,
            double stopPrice, int quantity, int filled, double averageFillPrice,
            OrderState orderState, DateTime time, ErrorCode error, string comment)
        {
            if (order == null) return;
            if (orderState == OrderState.Rejected || error != ErrorCode.NoError)
            {
                orderFault = true;
                entryPending = false;
                exitPending = false;
                Print("[F8_ORDER_FAULT] " + time.ToString("yyyy-MM-dd HH:mm:ss")
                    + " name=" + order.Name + " state=" + orderState
                    + " code=" + error + " " + comment
                    + " — no new orders until inspect and restart");
            }
            else if (orderState == OrderState.Cancelled && filled == 0
                && IsEntryName(order.Name))
            {
                orderFault = true;
                entryPending = false;
                Print("[F8_ORDER_FAULT] Entry cancelled " + order.Name
                    + ". Inspect before restarting.");
            }
        }

        [NinjaScriptProperty]
        [Display(Name="Enable EMA Pullback (M1)", GroupName="01 Pullback", Order=1)]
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
        [Display(Name="Wilder ATR period", GroupName="01 Pullback", Order=4)]
        public int PullbackATRPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30.0)]
        [Display(Name="Stop x ATR", GroupName="01 Pullback", Order=5)]
        public double PullbackStopATR { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30.0)]
        [Display(Name="Target x ATR", GroupName="01 Pullback", Order=6)]
        public double PullbackTargetATR { get; set; }
        [NinjaScriptProperty]
        [Range(1,1000000)]
        [Display(Name="Fixed risk dollars", GroupName="01 Pullback", Order=7)]
        public double PullbackRiskDollars { get; set; }
        [NinjaScriptProperty]
        [Range(0,390)]
        [Display(Name="Max hold minutes (0=no time exit)", GroupName="01 Pullback", Order=8)]
        public int PullbackMaxHoldMinutes { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Enable EMA Fade (M3)", GroupName="02 Fade", Order=1)]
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
        [Display(Name="Wilder ATR period", GroupName="02 Fade", Order=4)]
        public int FadeATRPeriod { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30.0)]
        [Display(Name="Stop x ATR", GroupName="02 Fade", Order=5)]
        public double FadeStopATR { get; set; }
        [NinjaScriptProperty]
        [Range(0.1,30.0)]
        [Display(Name="Target x ATR", GroupName="02 Fade", Order=6)]
        public double FadeTargetATR { get; set; }
        [NinjaScriptProperty]
        [Range(1,1000000)]
        [Display(Name="Fixed risk dollars", GroupName="02 Fade", Order=7)]
        public double FadeRiskDollars { get; set; }
        [NinjaScriptProperty]
        [Range(0,390)]
        [Display(Name="Max hold minutes (0=no time exit)", GroupName="02 Fade", Order=8)]
        public int FadeMaxHoldMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="RTH starts ET HHmmss", GroupName="03 Session", Order=1)]
        public int RTHStart { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="RTH ends ET HHmmss", GroupName="03 Session", Order=2)]
        public int RTHEnd { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="Last M1 signal close ET", GroupName="03 Session", Order=3)]
        public int LastPullbackSignal { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="Last M3 signal close ET", GroupName="03 Session", Order=4)]
        public int LastFadeSignal { get; set; }
        [NinjaScriptProperty]
        [Range(0,235959)]
        [Display(Name="Flatten at M1 close ET", GroupName="03 Session", Order=5)]
        public int FlattenAt { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Reset RTH indicators each day", GroupName="03 Session", Order=6)]
        public bool ResetRTHIndicatorsEachDay { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Exclude overnight gap from first RTH ATR", GroupName="03 Session", Order=7)]
        public bool ExcludeOvernightGapFromATR { get; set; }

        [NinjaScriptProperty]
        [Range(1,100)]
        [Display(Name="Max MNQ contracts", GroupName="04 Risk", Order=1)]
        public int MaxContracts { get; set; }
        [NinjaScriptProperty]
        [Range(0,1000)]
        [Display(Name="Dollar reserve per contract", GroupName="04 Risk", Order=2)]
        public double PerContractCostReserve { get; set; }
        [NinjaScriptProperty]
        [Range(0,1000)]
        [Display(Name="Max submissions per ET day (0=off)", GroupName="04 Risk", Order=3)]
        public int MaxEntriesPerDay { get; set; }
        [NinjaScriptProperty]
        [Range(0,60)]
        [Display(Name="M1 bars after exit cooldown", GroupName="04 Risk", Order=4)]
        public int BarsAfterExit { get; set; }
        [NinjaScriptProperty]
        [Range(0,1000)]
        [Display(Name="Minimum ATR points", GroupName="04 Risk", Order=5)]
        public double MinATRPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name="Print RTH day summaries", GroupName="05 Diagnostics", Order=1)]
        public bool PrintDailySummary { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Print every signal/order/exit", GroupName="05 Diagnostics", Order=2)]
        public bool PrintEachSignal { get; set; }
        [NinjaScriptProperty]
        [Display(Name="Print risk-skipped signals", GroupName="05 Diagnostics", Order=3)]
        public bool PrintRiskSkips { get; set; }
    }
}
