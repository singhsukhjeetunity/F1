// F2VolumeProfileRejectionStrategy.cs
// MNQ M2: completed tick-volume profiles, rejection, confirmed pivot MSS.
// Single strategy hosting original F1 and F2 signal engines.
// Research only: compile and validate on Sim101.
// Primary MNQ 2-minute and added MNQ 5-minute + tick series.
// Route all managed entry/exit orders to primary BIP 0 to satisfy
// same-instrument SetStopLoss/SetProfitTarget order handling rules.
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
    public class F1F2CombinedStrategy : Strategy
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
        private int f2EntriesToday, f2LastExitBar = -1;
        private bool f2EntryPending, f2OrderFault, f2BlockedThisSession, f2LiveInstrumentAllowed;
        private double f2PlannedEntry, f2PlannedStop;
        private int f2PlannedDirection, f2PlannedQty;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "F1F2CombinedStrategy";
                Description = "F1 5-minute breakout plus F2 M2 tick volume profile in one non-overlapping strategy.";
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

                F2TargetRR = 2.0;
                F2FixedRiskDollars = 100.0;
                F2MaxContracts = 20;
                F2CostReservePerContract = 0.0;
                F2MaxTradesPerDay = 5;
                F2LastEntryTime = 153000;
                F2FlattenTime = 155500;
                F2MaxAdverseEntrySlippageTicks = 4;
                F2MNQOnlyWhenLive = true;
                EnableF1 = true;
                EnableF2 = true;
                F1FixedRiskDollars = 100.0;
                F1MaxContracts = 20;
                F1CostReservePerContract = 0.0;
                F1LastEntryTime = 153000;
                F1FlattenTime = 155500;
                F1MaxStopPoints = 0;
                F1MaxAdverseEntrySlippageTicks = 4;
                F1MNQOnlyWhenLive = true;
            }
            else if (State == State.Configure)
            {
                // Mandatory 1-tick data, not candle-volume interpolation.
                AddDataSeries(BarsPeriodType.Minute, 5);
                AddDataSeries(BarsPeriodType.Tick, 1);
            }
            else if (State == State.Realtime)
            {
                f1LiveConnectionReady = true;
                f1LiveInstrumentAllowed = !F1MNQOnlyWhenLive
                    || Instrument.MasterInstrument.Name == "MNQ";
                f2LiveInstrumentAllowed = !F2MNQOnlyWhenLive
                    || Instrument.MasterInstrument.Name == "MNQ";
                // If starting during RTH, do not enter until a new day.
                if (CurrentBars[0] >= 0)
                {
                    int t = ToTime(Times[0][0]);
                    if (t >= 93000 && t < 160000)
                    {
                        f2BlockedThisSession = true;
                        startupBlockedDate = Times[0][0].Date;
                    }
                    if (CurrentBars[1] >= 0)
                    {
                        int lastFiveClock = ToTime(Times[1][0]);
                        if (lastFiveClock >= 93500 && lastFiveClock < 160000)
                            f1SuppressCurrentSession = true;
                    }
                }
                Print("[F2] START account=" + (Account == null ? "?" : Account.Name)
                    + " instrument=" + Instrument.FullName
                    + " allowed=" + f2LiveInstrumentAllowed
                    + " startupBlock=" + f2BlockedThisSession);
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
            if (CurrentBars[2] < 0 || TickSize <= 0) return;
            DateTime stamp = Times[2][0];
            double rawVolume = Volumes[2][0], rawPrice = Closes[2][0];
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
                price + direction * F2TargetRR * distance);
            if (direction == 1 ? target <= price : target >= price) return;

            double perContract = distance
                * Instrument.MasterInstrument.PointValue + F2CostReservePerContract;
            if (perContract <= 0 || double.IsNaN(perContract)
                || double.IsInfinity(perContract)) return;
            int qty = (int)Math.Floor(Math.Min((double)F2MaxContracts,
                F2FixedRiskDollars / perContract));
            if (qty < 1)
            {
                if (State == State.Realtime)
                    Print("[F2] SKIP: risk/contract=" + perContract
                        + " > budget=" + F2FixedRiskDollars);
                return;
            }
            f2PlannedEntry = price;
            f2PlannedStop = stop;
            f2PlannedDirection = direction;
            f2PlannedQty = qty;

            string name = direction == 1 ? "F2Long" : "F2Short";
            SetStopLoss(name, CalculationMode.Price, stop, false);
            SetProfitTarget(name, CalculationMode.Price, target);
            f2EntriesToday++;
            f2EntryPending = true;
            sharedEntryPending = true;
            sharedOwner = "F2";
            if (State == State.Realtime)
                Print("[F2] SUBMIT " + name + " qty=" + qty + " price="
                    + price + " stop=" + stop + " target=" + target);

            if (direction == 1) EnterLong(qty, name);
            else EnterShort(qty, name);
        }

        private void NewTradingDay(DateTime date)
        {
            tradeDate = date;
            f2EntriesToday = 0;
            f2LastExitBar = -1;
            pending = null;
            consumed.Clear();
            lastConfirmedHigh = double.NaN;
            lastConfirmedLow = double.NaN;
            previousLegPivot = null;
            completedSwing = null;
            f2BlockedThisSession = date == startupBlockedDate; // No trading on mid-session startup day.
            // Never silently clear live f2OrderFault or f2EntryPending.
        }

        private void ProcessM2()
        {
            if (CurrentBars[2] < 0 || CurrentBar < 4
                || BarsPeriod.BarsPeriodType != BarsPeriodType.Minute
                || BarsPeriod.Value != 2)
                return;

            int clock = ToTime(Time[0]);
            if (clock >= F2FlattenTime && clock <= 160000)
            {
                pending = null;
                if (sharedOwner == "F2" && Position.MarketPosition == MarketPosition.Long)
                    ExitLong("F2TimeExit", "F2Long");
                else if (sharedOwner == "F2" && Position.MarketPosition == MarketPosition.Short)
                    ExitShort("F2TimeExit", "F2Short");
                return;
            }
            if (clock < 93200 || clock > F2LastEntryTime) return;

            if (Time[0].Date != tradeDate)
                NewTradingDay(Time[0].Date);

            Rearm();
            bool allowed = !f2OrderFault && !f2EntryPending
                && f2EntriesToday < F2MaxTradesPerDay
                && Position.MarketPosition == MarketPosition.Flat
                && !sharedEntryPending && !sharedOrderFault && EnableF2
                && CurrentBar > f2LastExitBar;
            if (State == State.Realtime)
                allowed = allowed && !f2BlockedThisSession && f2LiveInstrumentAllowed
                    && f1LiveConnectionReady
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
            if (BarsInProgress == 0 && EnableF2) ProcessM2();
            else if (BarsInProgress == 1 && EnableF1) ProcessF1Bar();
            else if (BarsInProgress == 2 && EnableF2) ProcessTick();
        }

        private void F2ExecutionUpdate(
            Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution == null || execution.Order == null
                || execution.Order.OrderState != OrderState.Filled) return;

            Order order = execution.Order;
            if (order.Name == "F2Long" || order.Name == "F2Short")
            {
                f2EntryPending = false;
                double fill = order.AverageFillPrice;
                double distance = f2PlannedDirection == 1
                    ? fill - f2PlannedStop : f2PlannedStop - fill;

                if (State == State.Realtime)
                {
                    double adverse = f2PlannedDirection == 1
                        ? (fill - f2PlannedEntry) / TickSize
                        : (f2PlannedEntry - fill) / TickSize;
                    double cashRisk = Math.Abs(distance)
                        * Instrument.MasterInstrument.PointValue * f2PlannedQty
                        + F2CostReservePerContract * f2PlannedQty;
                    if (distance <= TickSize - 1e-9 ||
                        adverse > F2MaxAdverseEntrySlippageTicks
                        || cashRisk > F2FixedRiskDollars + 0.01)
                    {
                        f2OrderFault = true;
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
                        fill + f2PlannedDirection * F2TargetRR * distance);
                    SetProfitTarget(order.Name, CalculationMode.Price, target);
                }
            }
            else if (marketPosition == MarketPosition.Flat
                && (order.OrderAction == OrderAction.Sell
                    || order.OrderAction == OrderAction.BuyToCover))
            {
                f2LastExitBar = CurrentBars[0];
            }
        }

        private void F2OrderUpdate(
            Order order, double limitPrice, double stopPrice, int quantity,
            int filled, double averageFillPrice, OrderState orderState,
            DateTime time, ErrorCode error, string comment)
        {
            if (order == null) return;
            if (orderState == OrderState.Rejected || error != ErrorCode.NoError)
            {
                f2OrderFault = true;
                f2EntryPending = false;
                Print("[F2] ORDER ERROR " + order.Name + " error=" + error
                    + " state=" + orderState + " comment=" + comment);
            }
            else if ((order.Name == "F2Long" || order.Name == "F2Short")
                && orderState == OrderState.Cancelled)
            {
                f2OrderFault = true;
                f2EntryPending = false;
                Print("[F2] ENTRY CANCELLED: reconcile live account.");
            }
        }



        private DateTime f1SessionDate = DateTime.MinValue;
        private int f1OpeningBar = -1;
        private double f1OpeningHigh;
        private double f1OpeningLow;
        private double f1SumPriceVolume;
        private double f1SumVolume;
        private int f1EntriesToday;
        private int f1FirstDirection; // 1 = long, -1 = short
        private int f1LastExitBar = -1;

        // Live-safety state: historical entry/exit rules remain unchanged.
        private bool f1EntryPending;
        private bool f1LiveInstrumentAllowed;
        private bool f1LiveFault;
        // Transient connection availability is separate from latched order faults.
        private bool f1LiveConnectionReady = true;
        private bool f1MissingOpenBarLogged;
        private bool f1SuppressCurrentSession;
        private double f1PlannedEntryPrice;
        private double f1PlannedStopPrice;
        private int f1PlannedDirection, f1PlannedQuantity;



        private void F1Diag(string message, bool toControlCenter = false)
        {
            if (State != State.Realtime)
                return;

            string line = "[F1] " + DateTime.Now.ToString("HH:mm:ss")
                + " " + message;
            Print(line);
            if (toControlCenter)
                Log(line, LogLevel.Information);
        }

        private void F1EmergencyStop(string reason)
        {
            if (f1LiveFault) return;
            f1LiveFault = true;
            F1Diag("EMERGENCY STOP: " + reason, true);
            // Only close the position managed by this strategy.
            if (State == State.Realtime)
                CloseStrategy("F1EmergencyClose");
        }

        private void F1ConnectionStatus(
            ConnectionStatusEventArgs update)
        {
            if (State != State.Realtime || update == null)
                return;

            // Temporary adapter transitions block entries only while the
            // connection is not ready. They must NOT latch f1LiveFault.
            // NinjaTrader's StopStrategy policy still handles a sustained loss.
            bool ready = update.Status == ConnectionStatus.Connected
                && update.PriceStatus == ConnectionStatus.Connected;
            if (ready != f1LiveConnectionReady)
            {
                f1LiveConnectionReady = ready;
                F1Diag("CONNECTION " + (ready ? "RECOVERED" : "NOT READY")
                    + " orderFeed=" + update.Status
                    + " priceFeed=" + update.PriceStatus
                    + " (platform StopStrategy remains enabled)", true);
            }
        }

        private void F1OrderUpdate(Order order, double limitPrice,
            double stopPrice, int quantity, int filled, double averageFillPrice,
            OrderState orderState, DateTime time, ErrorCode error, string comment)
        {
            if (State != State.Realtime || order == null) return;
            if (orderState == OrderState.Rejected || error != ErrorCode.NoError)
            {
                f1LiveFault = true;
                F1Diag("ORDER ERROR " + order.Name + " " + orderState +
                    " " + error + " " + comment +
                    "; platform StopCancelClose remains enabled", true);
            }
            if ((order.Name == "Long1" || order.Name == "Short1")
                && orderState == OrderState.Cancelled)
            {
                f1LiveFault = true;
                F1Diag("ENTRY CANCELLED: manual order/position reconciliation required", true);
            }
        }

        private bool F1RealtimeAccountSafe()
        {
            // Safeguard against collisions with manual/other strategy positions.
            return f1LiveInstrumentAllowed && f1LiveConnectionReady
                && !f1LiveFault && !f1SuppressCurrentSession
                && !sharedOrderFault && !sharedEntryPending
                && Account != null && PositionAccount != null
                && PositionAccount.MarketPosition == MarketPosition.Flat;
        }

        private void F1ResetSession(DateTime date)
        {
            f1SessionDate = date;
            f1OpeningBar = -1;
            f1OpeningHigh = 0;
            f1OpeningLow = 0;
            f1SumPriceVolume = 0;
            f1SumVolume = 0;
            f1EntriesToday = 0;
            f1FirstDirection = 0;
            f1LastExitBar = -1;
            f1EntryPending = false;
            f1MissingOpenBarLogged = false;
            // f1LiveFault deliberately persists until manual intervention.
        }

        private void F1ExecutionUpdate(
            Execution execution,
            string executionId,
            double price,
            int quantity,
            MarketPosition marketPosition,
            string orderId,
            DateTime time)
        {
            if (execution == null || execution.Order == null ||
                execution.Order.OrderState != OrderState.Filled)
                return;

            // Only a completed exit permits an opposite-side second entry.
            // The new confirmation must also be from a later finished 5-minute bar.
            OrderAction action = execution.Order.OrderAction;
            if (action == OrderAction.Buy || action == OrderAction.SellShort)
            {
                if (execution.Order.OrderState == OrderState.Filled)
                    f1EntryPending = false;

                if (State == State.Realtime)
                {
                    F1Diag("ENTRY FILL: " + action + " qty=" + quantity
                        + " price=" + price.ToString("F2"));
                    if (f1LiveInstrumentAllowed && !f1LiveFault)
                    {
                        double adverse = f1PlannedDirection == 1
                            ? (price - f1PlannedEntryPrice) / TickSize
                            : (f1PlannedEntryPrice - price) / TickSize;
                        double riskAtFill = Math.Abs(price - f1PlannedStopPrice) *
                            Instrument.MasterInstrument.PointValue * f1PlannedQuantity +
                            F1CostReservePerContract * f1PlannedQuantity;
                        if (adverse > F1MaxAdverseEntrySlippageTicks ||
                            riskAtFill > F1FixedRiskDollars + 0.01)
                            F1EmergencyStop("Adverse fill/risk over budget: ticks="
                                + adverse.ToString("F1") + " risk="
                                + riskAtFill.ToString("F2"));
                    }
                }
            }
            else if ((action == OrderAction.Sell || action == OrderAction.BuyToCover) &&
                marketPosition == MarketPosition.Flat)
            {
                f1LastExitBar = CurrentBars[1];
                F1Diag("EXIT FILL: " + action + " qty=" + quantity
                    + " price=" + price.ToString("F2"));
            }
        }

        private void ProcessF1Bar()
        {
            if (BarsInProgress != 1 || CurrentBars[1] < 1)
                return;

            if (BarsPeriod.BarsPeriodType != BarsPeriodType.Minute || BarsPeriod.Value != 5)
                return;

            int clock = ToTime(Time[0]);
            if (Time[0].Date != f1SessionDate)
                F1ResetSession(Time[0].Date);

            if (clock == 93500)
            {
                F1ResetSession(Time[0].Date);
                f1OpeningBar = CurrentBars[1];
                f1OpeningHigh = High[0];
                f1OpeningLow = Low[0];
                f1SuppressCurrentSession = false;
                if (State == State.Realtime)
                    F1Diag("NY SESSION reset time=" + Time[0].ToString("HH:mm:ss")
                        + " f1OpeningHigh=" + f1OpeningHigh.ToString("F2")
                        + " f1OpeningLow=" + f1OpeningLow.ToString("F2")
                        + " instrumentAllowed=" + f1LiveInstrumentAllowed
                        + " connectionReady=" + f1LiveConnectionReady
                        + " f1LiveFault=" + f1LiveFault, true);
            }

            if (f1OpeningBar < 0 || clock < 93500)
            {
                if (State == State.Realtime && clock >= 93500
                    && clock <= 103000 && !f1MissingOpenBarLogged)
                {
                    f1MissingOpenBarLogged = true;
                    F1Diag("BLOCKED: missing the 09:35 ET opening-range bar; "
                        + "barTime=" + Time[0].ToString("HH:mm:ss"), true);
                }
                return;
            }

            // VWAP approximation reset at the 09:30-09:35 NY candle.
            if (clock <= 160000)
            {
                double typical = (High[0] + Low[0] + Close[0]) / 3.0;
                f1SumPriceVolume += typical * Volume[0];
                f1SumVolume += Volume[0];
            }

            // Live-only diagnostics: show each 5-minute bar through 10:30 ET,
            // and any potential breakout later in the session. All signal
            // calculations and historical orders below are unchanged.
            if (State == State.Realtime)
            {
                double diagnosticVwap = f1SumVolume > 0
                    ? f1SumPriceVolume / f1SumVolume : double.NaN;
                bool possibleLong = CurrentBars[1] > f1OpeningBar && f1SumVolume > 0
                    && Close[1] <= f1OpeningHigh && Close[0] > f1OpeningHigh
                    && Close[0] > diagnosticVwap;
                bool possibleShort = CurrentBars[1] > f1OpeningBar && f1SumVolume > 0
                    && Close[1] >= f1OpeningLow && Close[0] < f1OpeningLow
                    && Close[0] < diagnosticVwap;

                if ((clock >= 93500 && clock <= 103000)
                    || possibleLong || possibleShort)
                {
                    F1Diag("BAR timeET=" + Time[0].ToString("HH:mm:ss")
                        + " close=" + Close[0].ToString("F2")
                        + " priorClose=" + Close[1].ToString("F2")
                        + " openHi=" + f1OpeningHigh.ToString("F2")
                        + " openLo=" + f1OpeningLow.ToString("F2")
                        + " vwap=" + diagnosticVwap.ToString("F2")
                        + " long=" + possibleLong + " short=" + possibleShort
                        + " connReady=" + f1LiveConnectionReady
                        + " fault=" + f1LiveFault
                        + " startupBlocked=" + f1SuppressCurrentSession
                        + " acctFlat=" + (PositionAccount != null
                            && PositionAccount.MarketPosition == MarketPosition.Flat)
                        + " f1EntryPending=" + f1EntryPending
                        + " f1EntriesToday=" + f1EntriesToday);
                }

                if ((possibleLong || possibleShort) && !F1RealtimeAccountSafe())
                    F1Diag("BLOCKED breakout at " + Time[0].ToString("HH:mm:ss")
                        + ": connectionReady=" + f1LiveConnectionReady
                        + ", instrumentAllowed=" + f1LiveInstrumentAllowed
                        + ", f1LiveFault=" + f1LiveFault
                        + ", midSessionStartup=" + f1SuppressCurrentSession
                        + ", accountAvailable=" + (Account != null)
                        + ", accountFlat=" + (PositionAccount != null
                            && PositionAccount.MarketPosition == MarketPosition.Flat),
                        true);
            }

            // Research-only NY cash-session flatten safeguard.
            // With OnBarClose, the exit is submitted after this bar's close,
            // normally filling on the subsequent bar. Verify trading-hours template.
            if (clock >= F1FlattenTime)
            {
                if (sharedOwner == "F1" && Position.MarketPosition == MarketPosition.Long)
                    ExitLong(0, Position.Quantity, "ResearchTimeExit", "Long1");
                else if (sharedOwner == "F1" && Position.MarketPosition == MarketPosition.Short)
                    ExitShort(0, Position.Quantity, "ResearchTimeExit", "Short1");
                return;
            }

            // Historical entry logic remains untouched. Native Enabled controls
            // live execution; faults and conflicting account positions block entries.
            if (State == State.Realtime && !F1RealtimeAccountSafe())
                return;

            if (clock > F1LastEntryTime ||
                CurrentBars[1] <= f1OpeningBar ||
                f1SumVolume <= 0 ||
                f1EntriesToday >= 2 ||
                f1EntryPending ||
                sharedEntryPending ||
                Position.MarketPosition != MarketPosition.Flat ||
                f1LastExitBar >= CurrentBars[1])
                return;

            // Require a fresh, strict cross, not just a wick touching the level.
            double vwap = f1SumPriceVolume / f1SumVolume;
            bool goLong = Close[1] <= f1OpeningHigh && Close[0] > f1OpeningHigh && Close[0] > vwap;
            bool goShort = Close[1] >= f1OpeningLow && Close[0] < f1OpeningLow && Close[0] < vwap;
            int direction = goLong ? 1 : goShort ? -1 : 0;
            if (direction == 0 || (f1EntriesToday == 1 && direction == f1FirstDirection))
                return;

            // Use the confirmation bar CLOSE as the planned entry price, as in
            // the provided video. Actual Strategy Analyzer market fill differs.
            double plannedEntry = Close[0];
            double stop = Instrument.MasterInstrument.RoundToTickSize(
                direction == 1 ? Low[0] : High[0]);
            double risk = direction == 1 ? plannedEntry - stop : stop - plannedEntry;
            if (risk < TickSize || (F1MaxStopPoints > 0 && risk > F1MaxStopPoints))
                return;

            double target = Instrument.MasterInstrument.RoundToTickSize(
                plannedEntry + direction * 0.5 * risk);
            if (direction == 1 ? target <= plannedEntry : target >= plannedEntry)
                return;

            // Size from the stop's distance in points multiplied by the cash
            // value of one futures point for this instrument (MNQ: $2, NQ: $20).
            // Use only the strategy's PLANNED signal-close entry price.
            // Any next-bar gap, slippage, commission or stop-market overfill
            // can make ACTUAL losses exceed F1FixedRiskDollars.
            double pointValue = Instrument.MasterInstrument.PointValue;
            if (pointValue <= 0 || double.IsNaN(pointValue))
                return;

            double plannedLossPerContract = risk * pointValue + F1CostReservePerContract;
            if (plannedLossPerContract <= 0 ||
                double.IsNaN(plannedLossPerContract) ||
                double.IsInfinity(plannedLossPerContract))
                return;

            int quantity = (int)Math.Floor(
                Math.Min((double)F1MaxContracts, F1FixedRiskDollars / plannedLossPerContract));

            // Skip rather than forcing one contract and exceeding the cap.
            if (quantity < 1)
            {
                if (State == State.Realtime)
                    F1Diag("BLOCKED breakout: risk budget " + F1FixedRiskDollars
                        + " cannot cover one contract; stopPoints="
                        + risk.ToString("F2") + " perContractRisk="
                        + plannedLossPerContract.ToString("F2"), true);
                return;
            }

            string entryName = direction == 1 ? "Long1" : "Short1";
            // NinjaTrader managed stop/target orders are OCO-linked.
            // Target is anchored to planned close, NOT the next-bar fill.
            SetStopLoss(entryName, CalculationMode.Price, stop, false);
            SetProfitTarget(entryName, CalculationMode.Price, target);

            f1PlannedDirection = direction;
            f1PlannedEntryPrice = plannedEntry;
            f1PlannedStopPrice = stop;
            f1PlannedQuantity = quantity;
            f1EntryPending = true;
            sharedEntryPending = true;
            sharedOwner = "F1";

            // Reserve the daily entry slot before submission; no retry on
            // cancellation or error and never a third session entry.
            f1EntriesToday++;
            if (f1EntriesToday == 1)
                f1FirstDirection = direction;
            if (State == State.Realtime)
                F1Diag("SUBMIT " + entryName + " qty=" + quantity
                    + " plannedEntry=" + plannedEntry.ToString("F2")
                    + " stop=" + stop.ToString("F2")
                    + " target=" + target.ToString("F2")
                    + " plannedRisk=" + (plannedLossPerContract * quantity).ToString("F2"),
                    true);

            if (direction == 1)
                EnterLong(0, quantity, entryName);
            else
                EnterShort(0, quantity, entryName);
        }



        // Both engines trade the same MNQ account with a shared position gate.
        private bool sharedEntryPending;
        private bool sharedOrderFault;
        private string sharedOwner = "";
        private DateTime startupBlockedDate = DateTime.MinValue;

        [NinjaScriptProperty]
        [Display(Name = "Enable F1 opening breakout", GroupName = "Combined", Order = 1)]
        public bool EnableF1 { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Enable F2 volume profile", GroupName = "Combined", Order = 2)]
        public bool EnableF2 { get; set; }

        protected override void OnConnectionStatusUpdate(ConnectionStatusEventArgs update)
        {
            F1ConnectionStatus(update);
        }

        protected override void OnOrderUpdate(
            Order order, double limitPrice, double stopPrice, int quantity,
            int filled, double averageFillPrice, OrderState orderState,
            DateTime time, ErrorCode error, string comment)
        {
            if (order == null) return;
            bool f1 = order.Name == "Long1" || order.Name == "Short1"
                || order.FromEntrySignal == "Long1" || order.FromEntrySignal == "Short1";
            bool f2 = order.Name == "F2Long" || order.Name == "F2Short"
                || order.FromEntrySignal == "F2Long" || order.FromEntrySignal == "F2Short";

            if (orderState == OrderState.Rejected || error != ErrorCode.NoError)
            {
                sharedOrderFault = true;
                sharedEntryPending = false;
                Print("[F1+F2] ORDER ERROR " + order.Name
                    + " state=" + orderState + " error=" + error + " " + comment);
            }
            if ((order.Name == "Long1" || order.Name == "Short1"
                || order.Name == "F2Long" || order.Name == "F2Short")
                && orderState == OrderState.Cancelled)
            {
                sharedOrderFault = true;
                sharedEntryPending = false;
                Print("[F1+F2] ENTRY CANCELLED: reconciliation required.");
            }

            if (f1 || (!f2 && sharedOwner == "F1"))
                F1OrderUpdate(order, limitPrice, stopPrice, quantity, filled,
                    averageFillPrice, orderState, time, error, comment);
            else if (f2 || (!f1 && sharedOwner == "F2"))
                F2OrderUpdate(order, limitPrice, stopPrice, quantity, filled,
                    averageFillPrice, orderState, time, error, comment);
        }

        protected override void OnExecutionUpdate(
            Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution == null || execution.Order == null ||
                execution.Order.OrderState != OrderState.Filled)
                return;

            string name = execution.Order.Name;
            if (name == "Long1" || name == "Short1")
            {
                F1ExecutionUpdate(execution, executionId, price, quantity,
                    marketPosition, orderId, time);
                sharedOwner = "F1";
                sharedEntryPending = false;
            }
            else if (name == "F2Long" || name == "F2Short")
            {
                F2ExecutionUpdate(execution, executionId, price, quantity,
                    marketPosition, orderId, time);
                sharedOwner = "F2";
                sharedEntryPending = false;
            }
            else if (marketPosition == MarketPosition.Flat)
            {
                if (sharedOwner == "F1")
                    F1ExecutionUpdate(execution, executionId, price, quantity,
                        marketPosition, orderId, time);
                else if (sharedOwner == "F2")
                    F2ExecutionUpdate(execution, executionId, price, quantity,
                        marketPosition, orderId, time);
                sharedOwner = "";
                sharedEntryPending = false;
            }
        }

        [NinjaScriptProperty]
        [Range(1.0, 1000000.0)]
        [Display(Name = "Fixed risk dollars per trade", GroupName = "F1 Opening Breakout", Order = 1)]
        public double F1FixedRiskDollars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Maximum contracts", GroupName = "F1 Opening Breakout", Order = 2)]
        public int F1MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 1000.0)]
        [Display(Name = "Cost reserve per contract ($)", GroupName = "F1 Opening Breakout", Order = 3)]
        public double F1CostReservePerContract { get; set; }

        [NinjaScriptProperty]
        [Range(93500, 155500)]
        [Display(Name = "Last entry time (ET HHmmss)", GroupName = "F1 Opening Breakout", Order = 4)]
        public int F1LastEntryTime { get; set; }

        [NinjaScriptProperty]
        [Range(93500, 160000)]
        [Display(Name = "Flatten time (ET HHmmss)", GroupName = "F1 Opening Breakout", Order = 5)]
        public int F1FlattenTime { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100000)]
        [Display(Name = "Max stop points (0 disables)", GroupName = "F1 Opening Breakout", Order = 6)]
        public double F1MaxStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Max adverse entry slippage (ticks)", GroupName = "F1 Safety", Order = 7)]
        public int F1MaxAdverseEntrySlippageTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "MNQ only when live", GroupName = "F1 Safety", Order = 8)]
        public bool F1MNQOnlyWhenLive { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 20.0)]
        [Display(Name = "Target reward-to-risk (R)", GroupName = "F2 Volume Profile", Order = 1)]
        public double F2TargetRR { get; set; }

        [NinjaScriptProperty]
        [Range(1.0, 1000000.0)]
        [Display(Name = "Fixed risk dollars per trade", GroupName = "F2 Volume Profile", Order = 2)]
        public double F2FixedRiskDollars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Maximum contracts", GroupName = "F2 Volume Profile", Order = 3)]
        public int F2MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 1000.0)]
        [Display(Name = "Risk reserve per contract ($)", GroupName = "F2 Volume Profile", Order = 4)]
        public double F2CostReservePerContract { get; set; }

        [NinjaScriptProperty]
        [Range(1, 5)]
        [Display(Name = "Maximum trades per day", GroupName = "F2 Volume Profile", Order = 5)]
        public int F2MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Max adverse entry slippage ticks", GroupName = "F2 Safety", Order = 6)]
        public int F2MaxAdverseEntrySlippageTicks { get; set; }

        [NinjaScriptProperty]
        [Range(93200, 155900)]
        [Display(Name = "Last entry (ET HHmmss)", GroupName = "F2 Session", Order = 7)]
        public int F2LastEntryTime { get; set; }

        [NinjaScriptProperty]
        [Range(153000, 160000)]
        [Display(Name = "Flatten signal (ET HHmmss)", GroupName = "F2 Session", Order = 8)]
        public int F2FlattenTime { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "MNQ only in realtime", GroupName = "F2 Safety", Order = 9)]
        public bool F2MNQOnlyWhenLive { get; set; }
    }
}
