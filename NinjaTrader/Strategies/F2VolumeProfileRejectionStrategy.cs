// F2VolumeProfileRejectionStrategy.cs
// MNQ M2: completed tick-volume profiles, rejection, confirmed pivot MSS.
// Independent from F1. Research only: compile and validate on Sim101.
// Run on standard 2-minute MNQ bars with the full ETH trading-hours
// template and NinjaTrader clock/timezone set to Eastern Time.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;

namespace NinjaTrader.NinjaScript.Strategies
{
    public class F2VolumeProfileRejectionStrategy : Strategy
    {
        private class Profile
        {
            public DateTime Date;
            public long Poc, Val, Vah, Volume;
        }
        private class Pivot
        {
            public int Index, Direction; // +1 pivot high, -1 pivot low
            public DateTime Time;
            public double Price;
        }
        private class ConsumedZone
        {
            public long Tick;
            public int Direction, Bar;
        }
        private class Rejection
        {
            public long LevelTick;
            public int Direction, Bar;
            public double Mss, Extreme;
        }

        private const int PivotSide = 2;
        private const int MssMaxBars = 8;
        private const int MinLegBars = 5;
        private const int ClusterTicks = 4;
        private const int RearmTicks = 8;
        private const int MaxStoredBars = 220;

        private DateTime tradeDate = DateTime.MinValue;
        private DateTime rthDate = DateTime.MinValue, overnightTarget = DateTime.MinValue;
        private DateTime rthFirst, rthLast, overnightFirst, overnightLast;
        private bool buildingRth, buildingOvernight;

        private readonly Dictionary<long, long> rthVap = new Dictionary<long, long>();
        private readonly Dictionary<long, long> overnightVap = new Dictionary<long, long>();
        private Profile completedRth, completedOvernight, completedSwing;

        // Each tick contributes its ACTUAL last-trade price and contract volume.
        // Retain enough 2-minute buckets for a fully confirmed swing leg.
        private readonly Dictionary<DateTime, Dictionary<long, long>> barVaps
            = new Dictionary<DateTime, Dictionary<long, long>>();
        private readonly Queue<DateTime> barOrder = new Queue<DateTime>();

        private Pivot previousLegPivot;
        private double lastConfirmedHigh = double.NaN, lastConfirmedLow = double.NaN;
        private Rejection pending;
        private readonly List<ConsumedZone> consumed = new List<ConsumedZone>();
        private int entriesToday, lastExitBar = -1;
        private bool entryPending, orderFault, blockedThisSession, liveInstrumentAllowed;
        private double plannedEntry, plannedStop;
        private int plannedDirection, plannedQty;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "F2VolumeProfileRejectionStrategy";
                Description = "MNQ 2m tick-VAP VAH/VAL/POC rejection then confirmed swing market-structure shift.";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.UniqueEntries;
                BarsRequiredToTrade = 5;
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
                MaxTradesPerDay = 5;
                LastEntryTime = 153000;
                FlattenTime = 155500;
                MaxAdverseEntrySlippageTicks = 4;
                MNQOnlyWhenLive = true;
            }
            else if (State == State.Configure)
            {
                // Mandatory 1-tick data, not candle-volume interpolation.
                AddDataSeries(BarsPeriodType.Tick, 1);
            }
            else if (State == State.Realtime)
            {
                liveInstrumentAllowed = !MNQOnlyWhenLive
                    || Instrument.MasterInstrument.Name == "MNQ";
                // If starting during RTH, do not enter until a new day.
                if (CurrentBars[0] >= 0)
                {
                    int t = ToTime(Times[0][0]);
                    if (t >= 93000 && t < 160000)
                        blockedThisSession = true;
                }
                Print("[F2] START account=" + (Account == null ? "?" : Account.Name)
                    + " instrument=" + Instrument.FullName
                    + " allowed=" + liveInstrumentAllowed
                    + " startupBlock=" + blockedThisSession);
            }
        }

        private long AsTick(double price)
        {
            return (long)Math.Round(price / TickSize, MidpointRounding.AwayFromZero);
        }

        private static void Add(Dictionary<long, long> map, long key, long vol)
        {
            long previous;
            map.TryGetValue(key, out previous);
            map[key] = previous + vol;
        }

        private static void Merge(Dictionary<long, long> dst, Dictionary<long, long> src)
        {
            foreach (KeyValuePair<long, long> pair in src)
                Add(dst, pair.Key, pair.Value);
        }

        private static Profile Build(Dictionary<long, long> vap, DateTime date)
        {
            if (vap.Count == 0)
                return null;
            long total = 0, poc = 0, largest = -1;
            long smallestTick = long.MaxValue, largestTick = long.MinValue;
            foreach (KeyValuePair<long, long> p in vap)
            {
                if (p.Value <= 0) continue;
                total += p.Value;
                if (p.Value > largest || (p.Value == largest && p.Key < poc))
                {
                    largest = p.Value;
                    poc = p.Key;
                }
                if (p.Key < smallestTick) smallestTick = p.Key;
                if (p.Key > largestTick) largestTick = p.Key;
            }
            if (total <= 0) return null;

            long low = poc, high = poc, covered = largest;
            long target = (long)Math.Ceiling(total * 0.7);
            // Contiguous value-area expansion, tie toward lower tick.
            while (covered < target && (low > smallestTick || high < largestTick))
            {
                bool canLower = low > smallestTick;
                bool canUpper = high < largestTick;
                long vLower = 0, vUpper = 0;
                if (canLower) vap.TryGetValue(low - 1, out vLower);
                if (canUpper) vap.TryGetValue(high + 1, out vUpper);
                if (canLower && (!canUpper || vLower >= vUpper))
                {
                    low--;
                    covered += vLower;
                }
                else
                {
                    high++;
                    covered += vUpper;
                }
            }
            return new Profile { Date = date, Poc = poc, Val = low,
                                 Vah = high, Volume = total };
        }

        private void FinalizeRth()
        {
            if (!buildingRth) return;
            DateTime begin = rthDate.AddHours(9).AddMinutes(30);
            DateTime lastRequired = rthDate.AddHours(15).AddMinutes(55);
            // Incomplete data is not silently interpreted as a full profile.
            completedRth = rthFirst <= begin.AddMinutes(5)
                && rthLast >= lastRequired ? Build(rthVap, rthDate) : null;
            buildingRth = false;
            rthVap.Clear();
        }

        private void FinalizeOvernight()
        {
            if (!buildingOvernight) return;
            DateTime begin = overnightTarget.AddDays(-1).AddHours(18);
            DateTime lastRequired = overnightTarget.AddHours(9).AddMinutes(25);
            completedOvernight = overnightFirst <= begin.AddMinutes(5)
                && overnightLast >= lastRequired
                ? Build(overnightVap, overnightTarget) : null;
            buildingOvernight = false;
            overnightVap.Clear();
        }

        private void AddSwingTick(DateTime stamp, long tick, long qty)
        {
            // NinjaTrader 2m bars are labeled with the closing timestamp.
            long duration = 2L * TimeSpan.TicksPerMinute;
            long index = ((stamp.Ticks - 1L) / duration + 1L) * duration;
            DateTime end = new DateTime(index);
            Dictionary<long, long> prices;
            if (!barVaps.TryGetValue(end, out prices))
            {
                prices = new Dictionary<long, long>();
                barVaps.Add(end, prices);
                barOrder.Enqueue(end);
            }
            Add(prices, tick, qty);
            while (barOrder.Count > MaxStoredBars)
                barVaps.Remove(barOrder.Dequeue());
        }

        private void ProcessTick()
        {
            if (CurrentBars[1] < 0 || TickSize <= 0) return;
            DateTime stamp = Times[1][0];
            double rawVolume = Volumes[1][0], rawPrice = Closes[1][0];
            if (rawVolume <= 0 || double.IsNaN(rawVolume)
                || double.IsNaN(rawPrice) || double.IsInfinity(rawPrice))
                return;
            long volume = (long)Math.Round(rawVolume, MidpointRounding.AwayFromZero);
            if (volume <= 0) return;
            long tick = AsTick(rawPrice);
            int t = stamp.Hour * 10000 + stamp.Minute * 100 + stamp.Second;

            if (buildingRth && (stamp.Date > rthDate
                || (stamp.Date == rthDate && t >= 160000)))
                FinalizeRth();
            if (buildingOvernight && stamp.Date >= overnightTarget && t >= 93000)
                FinalizeOvernight();

            if (t >= 93000 && t < 160000)
            {
                if (!buildingRth)
                {
                    buildingRth = true;
                    rthDate = stamp.Date;
                    rthFirst = stamp;
                    rthVap.Clear();
                }
                if (stamp.Date == rthDate)
                {
                    rthLast = stamp;
                    Add(rthVap, tick, volume);
                    AddSwingTick(stamp, tick, volume);
                }
            }
            else if (t >= 180000 || t < 93000)
            {
                DateTime target = t >= 180000 ? stamp.Date.AddDays(1) : stamp.Date;
                if (buildingOvernight && overnightTarget != target)
                    FinalizeOvernight();
                if (!buildingOvernight)
                {
                    buildingOvernight = true;
                    overnightTarget = target;
                    overnightFirst = stamp;
                    overnightVap.Clear();
                }
                if (overnightTarget == target)
                {
                    overnightLast = stamp;
                    Add(overnightVap, tick, volume);
                }
            }
        }

        private Profile CompletedLeg(Pivot a, Pivot b)
        {
            if (a == null || b == null || a.Time.Date != b.Time.Date
                || b.Index - a.Index < MinLegBars)
                return null;

            Dictionary<long, long> vap = new Dictionary<long, long>();
            for (DateTime t = a.Time; t <= b.Time; t = t.AddMinutes(2))
            {
                Dictionary<long, long> prices;
                if (!barVaps.TryGetValue(t, out prices))
                    return null;
                Merge(vap, prices);
            }
            return Build(vap, tradeDate);
        }

        private void NewConfirmedPivot(Pivot next)
        {
            if (previousLegPivot == null)
            {
                previousLegPivot = next;
                return;
            }
            if (next.Index <= previousLegPivot.Index) return;

            if (next.Direction == previousLegPivot.Direction)
            {
                if ((next.Direction == 1 && next.Price >= previousLegPivot.Price)
                    || (next.Direction == -1 && next.Price <= previousLegPivot.Price))
                    previousLegPivot = next;
                return;
            }

            Profile leg = CompletedLeg(previousLegPivot, next);
            if (leg != null) completedSwing = leg;
            previousLegPivot = next;
        }

        private void UpdateConfirmedPivots()
        {
            if (CurrentBar < 4 || Time[4].Date != tradeDate
                || ToTime(Time[4]) <= 93000)
                return;

            bool high = High[2] > High[3] && High[2] > High[4]
                && High[2] >= High[1] && High[2] >= High[0];
            bool low = Low[2] < Low[3] && Low[2] < Low[4]
                && Low[2] <= Low[1] && Low[2] <= Low[0];
            if (high && low) return; // ambiguous outside-bar pivot

            if (high)
            {
                lastConfirmedHigh = High[2];
                NewConfirmedPivot(new Pivot { Index = CurrentBar - PivotSide,
                    Time = Time[2], Price = High[2], Direction = 1 });
            }
            else if (low)
            {
                lastConfirmedLow = Low[2];
                NewConfirmedPivot(new Pivot { Index = CurrentBar - PivotSide,
                    Time = Time[2], Price = Low[2], Direction = -1 });
            }
        }

        private List<long> LevelsAvailableBeforeBar()
        {
            List<long> levels = new List<long>();
            if (completedRth != null && completedRth.Date < tradeDate
                && (tradeDate - completedRth.Date).TotalDays <= 7)
            {
                levels.Add(completedRth.Val);
                levels.Add(completedRth.Poc);
                levels.Add(completedRth.Vah);
            }
            if (completedOvernight != null && completedOvernight.Date == tradeDate)
            {
                levels.Add(completedOvernight.Val);
                levels.Add(completedOvernight.Poc);
                levels.Add(completedOvernight.Vah);
            }
            if (completedSwing != null && completedSwing.Date == tradeDate)
            {
                levels.Add(completedSwing.Val);
                levels.Add(completedSwing.Poc);
                levels.Add(completedSwing.Vah);
            }
            levels.Sort();

            List<long> zones = new List<long>();
            for (int i = 0; i < levels.Count;)
            {
                int j = i + 1;
                while (j < levels.Count && levels[j] - levels[i] <= ClusterTicks)
                    j++;
                // Median of profile levels in a cluster, deterministic.
                zones.Add(levels[i + (j - i - 1) / 2]);
                i = j;
            }
            return zones;
        }

        private bool Used(long level, int direction)
        {
            foreach (ConsumedZone zone in consumed)
                if (zone.Direction == direction
                    && Math.Abs(zone.Tick - level) <= ClusterTicks)
                    return true;
            return false;
        }

        private void Rearm()
        {
            long close = AsTick(Close[0]);
            for (int i = consumed.Count - 1; i >= 0; i--)
            {
                ConsumedZone zone = consumed[i];
                if (CurrentBar <= zone.Bar) continue;
                if ((zone.Direction == 1 && close >= zone.Tick + RearmTicks)
                    || (zone.Direction == -1 && close <= zone.Tick - RearmTicks))
                    consumed.RemoveAt(i);
            }
        }

        private void CheckRejection()
        {
            List<long> zones = LevelsAvailableBeforeBar();
            long open = AsTick(Open[0]), close = AsTick(Close[0]);
            long lo = AsTick(Low[0]), hi = AsTick(High[0]);
            int chosenDirection = 0;
            long chosenTick = 0, closest = long.MaxValue;

            foreach (long level in zones)
            {
                int direction = 0;
                if (close > open && lo <= level - 2 && close >= level + 1
                    && !double.IsNaN(lastConfirmedHigh)
                    && close < AsTick(lastConfirmedHigh) && !Used(level, 1))
                    direction = 1;
                else if (close < open && hi >= level + 2 && close <= level - 1
                    && !double.IsNaN(lastConfirmedLow)
                    && close > AsTick(lastConfirmedLow) && !Used(level, -1))
                    direction = -1;
                if (direction == 0) continue;

                long distance = Math.Abs(close - level);
                if (distance < closest)
                {
                    closest = distance;
                    chosenTick = level;
                    chosenDirection = direction;
                }
            }
            if (chosenDirection == 0) return;

            pending = new Rejection
            {
                Direction = chosenDirection,
                LevelTick = chosenTick,
                Bar = CurrentBar,
                Mss = chosenDirection == 1 ? lastConfirmedHigh : lastConfirmedLow,
                Extreme = chosenDirection == 1 ? Low[0] : High[0]
            };
            consumed.Add(new ConsumedZone
            {
                Direction = chosenDirection,
                Tick = chosenTick,
                Bar = CurrentBar
            });
            if (State == State.Realtime)
                Print("[F2] REJECTION " + (chosenDirection == 1 ? "LONG" : "SHORT")
                    + " bar=" + Time[0].ToString("HH:mm")
                    + " level=" + (chosenTick * TickSize)
                    + " frozenMSS=" + pending.Mss);
        }

        private void TryMss()
        {
            if (pending == null) return;
            Rejection signal = pending;
            int barsSince = CurrentBar - signal.Bar;
            if (barsSince > MssMaxBars)
            {
                pending = null;
                return;
            }
            if (barsSince <= 0) return;

            signal.Extreme = signal.Direction == 1
                ? Math.Min(signal.Extreme, Low[0])
                : Math.Max(signal.Extreme, High[0]);

            bool confirmed = signal.Direction == 1
                ? Close[0] >= signal.Mss + TickSize - 1e-9
                : Close[0] <= signal.Mss - TickSize + 1e-9;
            if (!confirmed) return;

            pending = null;
            SubmitMssOrder(signal);
        }

        private void SubmitMssOrder(Rejection signal)
        {
            int direction = signal.Direction;
            double price = Close[0];
            double stop = Instrument.MasterInstrument.RoundToTickSize(
                signal.Extreme - direction * TickSize);
            double distance = direction == 1 ? price - stop : stop - price;
            if (distance < TickSize - 1e-9) return;

            double target = Instrument.MasterInstrument.RoundToTickSize(
                price + direction * TargetRR * distance);
            if (direction == 1 ? target <= price : target >= price) return;

            double perContract = distance
                * Instrument.MasterInstrument.PointValue + CostReservePerContract;
            if (perContract <= 0 || double.IsNaN(perContract)
                || double.IsInfinity(perContract)) return;
            int qty = (int)Math.Floor(Math.Min((double)MaxContracts,
                FixedRiskDollars / perContract));
            if (qty < 1)
            {
                if (State == State.Realtime)
                    Print("[F2] SKIP: risk/contract=" + perContract
                        + " > budget=" + FixedRiskDollars);
                return;
            }
            plannedEntry = price;
            plannedStop = stop;
            plannedDirection = direction;
            plannedQty = qty;

            string name = direction == 1 ? "F2Long" : "F2Short";
            SetStopLoss(name, CalculationMode.Price, stop, false);
            SetProfitTarget(name, CalculationMode.Price, target);
            entriesToday++;
            entryPending = true;
            if (State == State.Realtime)
                Print("[F2] SUBMIT " + name + " qty=" + qty + " price="
                    + price + " stop=" + stop + " target=" + target);

            if (direction == 1) EnterLong(qty, name);
            else EnterShort(qty, name);
        }

        private void NewTradingDay(DateTime date)
        {
            tradeDate = date;
            entriesToday = 0;
            lastExitBar = -1;
            pending = null;
            consumed.Clear();
            lastConfirmedHigh = double.NaN;
            lastConfirmedLow = double.NaN;
            previousLegPivot = null;
            completedSwing = null;
            blockedThisSession = false; // Only a new full day lifts startup block.
            // Never silently clear live orderFault or entryPending.
        }

        private void ProcessM2()
        {
            if (CurrentBars[1] < 0 || CurrentBar < 4
                || BarsPeriod.BarsPeriodType != BarsPeriodType.Minute
                || BarsPeriod.Value != 2)
                return;

            int clock = ToTime(Time[0]);
            if (clock >= FlattenTime && clock <= 160000)
            {
                pending = null;
                if (Position.MarketPosition == MarketPosition.Long)
                    ExitLong("F2TimeExit", "F2Long");
                else if (Position.MarketPosition == MarketPosition.Short)
                    ExitShort("F2TimeExit", "F2Short");
                return;
            }
            if (clock < 93200 || clock > LastEntryTime) return;

            if (Time[0].Date != tradeDate)
                NewTradingDay(Time[0].Date);

            Rearm();
            bool allowed = !orderFault && !entryPending
                && entriesToday < MaxTradesPerDay
                && Position.MarketPosition == MarketPosition.Flat
                && CurrentBar > lastExitBar;
            if (State == State.Realtime)
                allowed = allowed && !blockedThisSession && liveInstrumentAllowed
                    && Account != null && PositionAccount != null
                    && PositionAccount.MarketPosition == MarketPosition.Flat;

            if (allowed)
            {
                if (pending != null) TryMss();
                else CheckRejection();
            }
            // New swing-leg profile is usable only from NEXT M2 candle.
            UpdateConfirmedPivots();
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress == 1) ProcessTick();
            else if (BarsInProgress == 0) ProcessM2();
        }

        protected override void OnExecutionUpdate(
            Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution == null || execution.Order == null
                || execution.Order.OrderState != OrderState.Filled) return;

            Order order = execution.Order;
            if (order.Name == "F2Long" || order.Name == "F2Short")
            {
                entryPending = false;
                double fill = order.AverageFillPrice;
                double distance = plannedDirection == 1
                    ? fill - plannedStop : plannedStop - fill;

                if (State == State.Realtime)
                {
                    double adverse = plannedDirection == 1
                        ? (fill - plannedEntry) / TickSize
                        : (plannedEntry - fill) / TickSize;
                    double cashRisk = Math.Abs(distance)
                        * Instrument.MasterInstrument.PointValue * plannedQty
                        + CostReservePerContract * plannedQty;
                    if (distance <= TickSize - 1e-9 ||
                        adverse > MaxAdverseEntrySlippageTicks
                        || cashRisk > FixedRiskDollars + 0.01)
                    {
                        orderFault = true;
                        Print("[F2] EMERGENCY: adverse fill / planned risk breached."
                            + " risk=" + cashRisk + " slipTicks=" + adverse);
                        if (marketPosition == MarketPosition.Long)
                            ExitLong("F2Emergency", "F2Long");
                        else if (marketPosition == MarketPosition.Short)
                            ExitShort("F2Emergency", "F2Short");
                        return;
                    }
                }
                // Dynamic target correction from the actual final entry fill.
                // Managed target can be modified; stop remains beyond swing.
                if (distance > TickSize - 1e-9)
                {
                    double target = Instrument.MasterInstrument.RoundToTickSize(
                        fill + plannedDirection * TargetRR * distance);
                    SetProfitTarget(order.Name, CalculationMode.Price, target);
                }
            }
            else if (marketPosition == MarketPosition.Flat
                && (order.OrderAction == OrderAction.Sell
                    || order.OrderAction == OrderAction.BuyToCover))
            {
                lastExitBar = CurrentBars[0];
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
                Print("[F2] ORDER ERROR " + order.Name + " error=" + error
                    + " state=" + orderState + " comment=" + comment);
            }
            else if ((order.Name == "F2Long" || order.Name == "F2Short")
                && orderState == OrderState.Cancelled)
            {
                orderFault = true;
                entryPending = false;
                Print("[F2] ENTRY CANCELLED: reconcile live account.");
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
        [Range(1, 5)]
        [Display(Name = "Maximum trades per day", GroupName = "Parameters", Order = 5)]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Max adverse entry slippage ticks", GroupName = "Safety", Order = 6)]
        public int MaxAdverseEntrySlippageTicks { get; set; }

        [NinjaScriptProperty]
        [Range(93200, 155900)]
        [Display(Name = "Last entry (ET HHmmss)", GroupName = "Session", Order = 7)]
        public int LastEntryTime { get; set; }

        [NinjaScriptProperty]
        [Range(153000, 160000)]
        [Display(Name = "Flatten signal (ET HHmmss)", GroupName = "Session", Order = 8)]
        public int FlattenTime { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "MNQ only in realtime", GroupName = "Safety", Order = 9)]
        public bool MNQOnlyWhenLive { get; set; }
    }
}
