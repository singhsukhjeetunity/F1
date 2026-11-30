// F2VolumeProfileRejectionStrategy.cs
// MNQ M2: completed tick-volume profiles, rejection, confirmed pivot MSS.
// Combined F2+F3 strategy. F2 M2/tick profiles and F3 M1 OHLC.
// Research only: compile and validate on Sim101.
// Primary MNQ 1m; added 2m and 1-tick data series.
// Orders route through primary BIP 0 for same-instrument managed OCO.
// Run on standard 1-minute MNQ bars with the full ETH trading-hours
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
    public class F2F3CombinedStrategy : Strategy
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
                Name = "F2F3CombinedStrategy";
                Description = "Combined MNQ F2 M2 volume profile and F3 M1 liquidity-sweep reversal, one shared position.";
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
                EnableF2 = true;
                EnableF3 = true;
                CombinedMaxTradesPerDay = 10;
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
            else if (State == State.Configure)
            {
                // Mandatory 1-tick data, not candle-volume interpolation.
                AddDataSeries(BarsPeriodType.Minute, 2);
                AddDataSeries(BarsPeriodType.Tick, 1);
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
                    f3TimeZonesReady = false; // No DST conversion: F3 fails closed.
                    Print("[F2+F3] F3 timezone error: " + error.Message);
                }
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
                    {
                        blockedThisSession = true;
                        f2StartupBlockedDate = Times[0][0].Date;
                    }
                    string sessionKey; int sessionCode;
                    if (F3SessionForBar(Times[0][0].AddMinutes(-1),
                        out sessionKey, out sessionCode))
                        f3BlockedSession = sessionKey;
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
            sharedEntryPending = true;
            sharedOwner = "F2";
            combinedEntriesToday++;
            if (State == State.Realtime)
                Print("[F2] SUBMIT " + name + " qty=" + qty + " price="
                    + price + " stop=" + stop + " target=" + target);

            if (direction == 1) EnterLong(0, qty, name);
            else EnterShort(0, qty, name);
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
            blockedThisSession = date == f2StartupBlockedDate; // Block partial startup session.
            // Never silently clear live orderFault or entryPending.
        }

        private void ProcessM2()
        {
            if (CurrentBars[2] < 0 || CurrentBar < 4
                || BarsPeriod.BarsPeriodType != BarsPeriodType.Minute
                || BarsPeriod.Value != 2)
                return;

            int clock = ToTime(Time[0]);
            if (clock >= FlattenTime && clock <= 160000)
            {
                pending = null;
                if (sharedOwner == "F2" && Position.MarketPosition == MarketPosition.Long)
                    ExitLong(0, Position.Quantity, "F2TimeExit", "F2Long");
                else if (sharedOwner == "F2" && Position.MarketPosition == MarketPosition.Short)
                    ExitShort(0, Position.Quantity, "F2TimeExit", "F2Short");
                return;
            }
            if (clock < 93200 || clock > LastEntryTime) return;

            if (Time[0].Date != tradeDate)
                NewTradingDay(Time[0].Date);

            Rearm();
            bool allowed = !orderFault && !entryPending
                && entriesToday < MaxTradesPerDay
                && Position.MarketPosition == MarketPosition.Flat
                && !sharedEntryPending && !sharedOrderFault
                && combinedEntriesToday < CombinedMaxTradesPerDay
                && EnableF2 && CurrentBar > lastExitBar;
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
            if (BarsInProgress == 0)
            {
                DateTime thisDate = Times[0][0].Date;
                if (thisDate != combinedDate)
                {
                    combinedDate = thisDate;
                    combinedEntriesToday = 0;
                }
                if (EnableF3) F3ProcessM1();
            }
            else if (BarsInProgress == 1 && EnableF2)
                ProcessM2();
            else if (BarsInProgress == 2 && EnableF2)
                ProcessTick();
        }

        private void HandleF2Execution(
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
                            ExitLong(0, Position.Quantity, "F2Emergency", "F2Long");
                        else if (marketPosition == MarketPosition.Short)
                            ExitShort(0, Position.Quantity, "F2Emergency", "F2Short");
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
                lastExitBar = CurrentBars[1];
            }
        }

        private void HandleF2Order(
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
            sharedEntryPending = true;
            sharedOwner = "F3";
            combinedEntriesToday++;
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
                if (sharedOwner == "F3" && Position.MarketPosition == MarketPosition.Long)
                    ExitLong(0, Position.Quantity, "F3SessionExit", "F3Long");
                else if (sharedOwner == "F3" && Position.MarketPosition == MarketPosition.Short)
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
                && !sharedEntryPending && !sharedOrderFault
                && combinedEntriesToday < CombinedMaxTradesPerDay
                && EnableF3 && CurrentBar > f3LastExitBar;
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


        private void HandleF3Execution(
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
        private void HandleF3Order(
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

        // One shared managed position/order gate across both signal engines.
        private bool sharedEntryPending;
        private bool sharedOrderFault;
        private string sharedOwner = "";
        private int combinedEntriesToday;
        private DateTime combinedDate = DateTime.MinValue;
        private DateTime f2StartupBlockedDate = DateTime.MinValue;

        [NinjaScriptProperty]
        [Display(Name = "Enable F2 volume profile", GroupName = "Combined", Order = 1)]
        public bool EnableF2 { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Enable F3 liquidity sweep", GroupName = "Combined", Order = 2)]
        public bool EnableF3 { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "Maximum combined daily trades", GroupName = "Combined", Order = 3)]
        public int CombinedMaxTradesPerDay { get; set; }

        protected override void OnOrderUpdate(
            Order order, double limitPrice, double stopPrice, int quantity,
            int filled, double averageFillPrice, OrderState orderState,
            DateTime time, ErrorCode error, string comment)
        {
            if (order == null) return;
            bool f2 = order.Name == "F2Long" || order.Name == "F2Short"
                || order.FromEntrySignal == "F2Long" || order.FromEntrySignal == "F2Short";
            bool f3 = order.Name == "F3Long" || order.Name == "F3Short"
                || order.FromEntrySignal == "F3Long" || order.FromEntrySignal == "F3Short";
            if (orderState == OrderState.Rejected || error != ErrorCode.NoError)
            {
                sharedOrderFault = true;
                sharedEntryPending = false;
                Print("[F2+F3] ORDER FAULT: " + order.Name
                    + " " + orderState + " " + error + " " + comment);
            }
            if ((order.Name == "F2Long" || order.Name == "F2Short"
                 || order.Name == "F3Long" || order.Name == "F3Short")
                && orderState == OrderState.Cancelled)
            {
                sharedOrderFault = true;
                sharedEntryPending = false;
                Print("[F2+F3] ENTRY CANCELLED: manual reconciliation required.");
            }

            if (f2 || (!f3 && sharedOwner == "F2"))
                HandleF2Order(order, limitPrice, stopPrice, quantity, filled,
                    averageFillPrice, orderState, time, error, comment);
            else if (f3 || (!f2 && sharedOwner == "F3"))
                HandleF3Order(order, limitPrice, stopPrice, quantity, filled,
                    averageFillPrice, orderState, time, error, comment);
        }

        protected override void OnExecutionUpdate(
            Execution execution, string executionId, double price,
            int quantity, MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution == null || execution.Order == null
                || execution.Order.OrderState != OrderState.Filled) return;
            string signal = execution.Order.Name;
            if (signal == "F2Long" || signal == "F2Short")
            {
                HandleF2Execution(execution, executionId, price, quantity,
                    marketPosition, orderId, time);
                sharedOwner = "F2";
                sharedEntryPending = false;
            }
            else if (signal == "F3Long" || signal == "F3Short")
            {
                HandleF3Execution(execution, executionId, price, quantity,
                    marketPosition, orderId, time);
                sharedOwner = "F3";
                sharedEntryPending = false;
            }
            else if (marketPosition == MarketPosition.Flat)
            {
                if (sharedOwner == "F2")
                    HandleF2Execution(execution, executionId, price, quantity,
                        marketPosition, orderId, time);
                else if (sharedOwner == "F3")
                    HandleF3Execution(execution, executionId, price, quantity,
                        marketPosition, orderId, time);
                sharedOwner = "";
                sharedEntryPending = false;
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

        [NinjaScriptProperty]
        [Range(0.1, 20.0)]
        [Display(Name = "Target reward-to-risk (R)", GroupName = "F2 Volume Profile", Order = 1)]
        public double TargetRR { get; set; }

        [NinjaScriptProperty]
        [Range(1.0, 1000000.0)]
        [Display(Name = "Fixed risk dollars per trade", GroupName = "F2 Volume Profile", Order = 2)]
        public double FixedRiskDollars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Maximum contracts", GroupName = "F2 Volume Profile", Order = 3)]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 1000.0)]
        [Display(Name = "Risk reserve per contract ($)", GroupName = "F2 Volume Profile", Order = 4)]
        public double CostReservePerContract { get; set; }

        [NinjaScriptProperty]
        [Range(1, 5)]
        [Display(Name = "Maximum trades per day", GroupName = "F2 Volume Profile", Order = 5)]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Max adverse entry slippage ticks", GroupName = "F2 Safety", Order = 6)]
        public int MaxAdverseEntrySlippageTicks { get; set; }

        [NinjaScriptProperty]
        [Range(93200, 155900)]
        [Display(Name = "Last entry (ET HHmmss)", GroupName = "F2 Session", Order = 7)]
        public int LastEntryTime { get; set; }

        [NinjaScriptProperty]
        [Range(153000, 160000)]
        [Display(Name = "Flatten signal (ET HHmmss)", GroupName = "F2 Session", Order = 8)]
        public int FlattenTime { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "MNQ only in realtime", GroupName = "F2 Safety", Order = 9)]
        public bool MNQOnlyWhenLive { get; set; }
    }
}
