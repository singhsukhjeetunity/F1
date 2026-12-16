// Dedicated local NinjaTrader Simulation Account execution adapter.
// NEVER use with brokerage demo, prop evaluation or real funded accounts.
// Hard gate: "Sim"-prefixed LOCAL account + Account.Provider == Provider.Simulator.
// Orders are submitted only after explicit per-account approval + arming.
using System;
using System.Collections.Generic;
using System.Linq;
using NinjaTrader.Cbi;
using PropRotation.Core;

namespace NinjaTrader.NinjaScript.AddOns
{
    public sealed class PropRotationSimExecutor : IDisposable
    {
        private readonly object gate = new object();
        private readonly RotationEngine engine;
        private readonly Dictionary<string, TradeSession> sessions
            = new Dictionary<string, TradeSession>();
        private readonly HashSet<Account> observedAccounts = new HashSet<Account>();
        // Injectable clock only for deterministic cutoff/day-rollover tests.
        // Production always uses UTC; this does not change the cutoff.
        private readonly Func<DateTime> utcClock;
        private bool armed;
        private bool disposed;
        public string LastMessage { get; private set; }
        public bool Armed { get { lock (gate) return armed; } }
        public int ActiveSessions { get { lock (gate) return sessions.Count; } }

        private sealed class Bracket
        {
            public Order Stop, Target;
            public int Quantity;
            public bool Closed;
        }
        private sealed class TradeSession
        {
            public string LocalAccountId;
            public Account Account;
            public Instrument Instrument;
            public Reservation Reservation;
            public Order Entry;
            public TradeSignal Signal;
            public EntryProtectionRecord Protection;
            public List<Bracket> Brackets = new List<Bracket>();
            public HashSet<string> ExitExecutionIds = new HashSet<string>();
            // Flatten creates separate NinjaTrader "Close" orders, which are
            // neither the entry nor a tracked stop/target bracket.
            public HashSet<Order> FlattenCloseOrders = new HashSet<Order>();
            public int ExitedContracts;
            public decimal StartingCash;
            public DateTime LastProgressUtc;
            public bool FlattenRequested;
            // Adopts existing broker order objects; recovery NEVER submits replacements.
            public bool RecoveredFromRestart;
            // A temporary broker/price feed interruption must not cancel
            // existing accepted OCO orders. New entries remain suspended
            // until a fresh full order/position inventory is verified.
            public bool FeedPaused;
        }

        public PropRotationSimExecutor(RotationEngine manager)
            : this(manager, () => DateTime.UtcNow) { }

        // Used only by the offline NinjaTrader API-shim regression harness.
        internal PropRotationSimExecutor(RotationEngine manager,
            Func<DateTime> clock)
        {
            engine = manager ?? throw new ArgumentNullException("manager");
            utcClock = clock ?? throw new ArgumentNullException("clock");
            LastMessage = "DISARMED: simulated broker orders not yet enabled";
        }

        private DateTime ClockUtc()
        {
            DateTime now = utcClock();
            if (now.Kind != DateTimeKind.Utc)
                throw new InvalidOperationException("SIM clock must be UTC");
            return now;
        }

        private string EasternDay()
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
            return TimeZoneInfo.ConvertTimeFromUtc(ClockUtc(), zone)
                .ToString("yyyy-MM-dd");
        }

        private int EasternClock()
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
            var et = TimeZoneInfo.ConvertTimeFromUtc(ClockUtc(), zone);
            return et.Hour * 10000 + et.Minute * 100 + et.Second;
        }

        private static Account FindAccount(string key)
        {
            return ReadOnlyAccountTelemetry.ResolveAccount(key);
        }

        // NinjaTrader local Sim101/Sim102 accounts can follow a market-data
        // connection whose Options.Mode is Live. That setting identifies
        // the DATA connection, not the execution account. Require the
        // actual account-level Provider.Simulator; never trust name alone.
        private static bool IsLocalSim(Account a)
        {
            if (a == null || String.IsNullOrEmpty(a.Name)
                || a.Provider != Provider.Simulator
                || a.Connection == null || a.Connection.Options == null
                || a.Connection.Status != ConnectionStatus.Connected)
                return false;
            if (!a.Name.StartsWith("Sim", StringComparison.OrdinalIgnoreCase)
                || a.Name.Length < 6 || a.Name.Length > 40)
                return false;
            // Restrict local execution to NinjaTrader's conventional
            // Sim### accounts. A prop/demo account named "SimXYZ"
            // can never satisfy the provider-level simulator guard.
            for (int i = 3; i < a.Name.Length; i++)
                if (a.Name[i] < '0' || a.Name[i] > '9') return false;
            return true;
        }

        private static LocalSimulationSnapshot SnapshotFor(Account a)
        {
            if (!IsLocalSim(a))
                throw new InvalidOperationException(
                    "Only locally simulated NinjaTrader accounts on Simulation-mode connections");
            ObservedAccount o = ReadOnlyAccountTelemetry.Snapshot(
                ReadOnlyAccountTelemetry.Key(a));
            return new LocalSimulationSnapshot
            {
                AccountId = o.Key,
                AsOfUtc = o.CapturedUtc,
                Connected = o.OrderFeedConnected && o.PriceFeedConnected,
                Complete = o.SnapshotRead,
                LocalSimulatorVerified = o.CandidateLocalSim,
                Cash = o.Cash,
                Equity = o.NetLiquidation,
                Positions = o.Positions,
                WorkingOrders = o.WorkingOrders,
                UnknownOrders = o.UnknownOrders,
                PositionSide = o.PositionSide,
                PositionExposureGroup = o.PositionExposureGroup
            };
        }

        // A known, fully filled LOCAL SIM trade with an accepted OCO can
        // survive a temporary feed outage without cancelling its orders.
        // Partial/unprotected/unknown trades are NOT eligible for this path.
        private bool PauseProtectedFeedLoss(string accountId, Account account,
            string reason)
        {
            TradeSession session;
            if (!sessions.TryGetValue(accountId, out session) ||
                account == null || account.Provider != Provider.Simulator ||
                !Object.ReferenceEquals(account, session.Account) ||
                session.FlattenRequested ||
                !session.Protection.Protected ||
                session.Protection.FilledContracts != session.Reservation.Contracts ||
                session.Brackets.Count != 1 ||
                !WorkingProtection(session.Brackets[0].Stop) ||
                !WorkingProtection(session.Brackets[0].Target))
                return false;
            session.FeedPaused = true;
            armed = false;
            engine.SuspendSimulation();
            LastMessage = "FEED INTERRUPTED: " + session.Account.Name +
                " has a protected open OCO; new entries paused. " + reason +
                ". Reconnect data/order feed and verify the same position " +
                "and both original orders before any new entry.";
            return true;
        }

        // A missing/rejected original protective stop or target can expose
        // an otherwise fully verified SIM position. If the broker is ONLINE,
        // its fresh inventory proves exactly that owned position and ONLY the
        // surviving original OCO orders, request one account-level Flatten.
        // Do not synthesize a replacement stop, touch foreign orders or use
        // stale/disconnected snapshots to infer an exit.
        private bool TryFlattenVerifiedBrokenOco(TradeSession session,
            string cause)
        {
            if (session.FlattenRequested) return true;
            if (!IsLocalSim(session.Account) || session.FeedPaused ||
                !session.Protection.Protected ||
                session.Protection.FilledContracts != session.Reservation.Contracts ||
                session.ExitedContracts != 0 || session.Brackets.Count != 1)
                return false;
            Bracket bracket=session.Brackets[0];
            OrderAction expectedExit=session.Signal.Direction==TradeSide.Long ?
                OrderAction.Sell : OrderAction.BuyToCover;
            if (bracket.Stop==null || bracket.Target==null ||
                bracket.Stop.OrderId != session.Protection.StopOrderId ||
                bracket.Target.OrderId != session.Protection.TargetOrderId ||
                bracket.Stop.Name!="PR-STOP" || bracket.Target.Name!="PR-TARGET" ||
                bracket.Stop.OrderType!=OrderType.StopMarket ||
                bracket.Target.OrderType!=OrderType.Limit ||
                bracket.Stop.OrderAction!=expectedExit ||
                bracket.Target.OrderAction!=expectedExit ||
                bracket.Stop.Quantity!=session.Reservation.Contracts ||
                bracket.Target.Quantity!=session.Reservation.Contracts ||
                !SameInstrument(bracket.Stop,session.Instrument.FullName) ||
                !SameInstrument(bracket.Target,session.Instrument.FullName) ||
                String.IsNullOrWhiteSpace(bracket.Stop.Oco) ||
                bracket.Stop.Oco != bracket.Target.Oco ||
                // A Filled exit is already in progress; broker position
                // updates can lag callbacks. Never race it with a second Close.
                bracket.Stop.OrderState==OrderState.Filled ||
                bracket.Target.OrderState==OrderState.Filled)
                return false;

            ObservedAccount snapshot=ReadOnlyAccountTelemetry.Snapshot(
                ReadOnlyAccountTelemetry.Key(session.Account));
            if (!snapshot.CandidateLocalSim || !snapshot.SnapshotRead ||
                !snapshot.OrderFeedConnected || !snapshot.PriceFeedConnected ||
                snapshot.CapturedUtc==default(DateTime) ||
                (DateTime.UtcNow-snapshot.CapturedUtc).TotalSeconds>5 ||
                snapshot.Positions!=1 || snapshot.UnknownOrders!=0 ||
                snapshot.WorkingOrders>2)
                return false;
            Position[] positions;
            Order[] working;
            lock(session.Account.Positions)
                positions=session.Account.Positions.Where(p=>
                    p.MarketPosition!=MarketPosition.Flat && p.Quantity!=0)
                    .ToArray();
            lock(session.Account.Orders)
                working=session.Account.Orders.Where(o=>!OrderTerminal(o))
                    .ToArray();
            if (positions.Length!=1 ||
                positions[0].Quantity!=session.Reservation.Contracts ||
                positions[0].MarketPosition!=
                    (session.Signal.Direction==TradeSide.Long ?
                        MarketPosition.Long : MarketPosition.Short) ||
                !SameInstrument(positions[0],session.Instrument.FullName) ||
                working.Length!=snapshot.WorkingOrders ||
                working.Any(o=>(o!=bracket.Stop && o!=bracket.Target) ||
                    !SameInstrument(o,session.Instrument.FullName)))
                return false;
            // A protective order MUST actually be missing. A foreign,
            // duplicated or mutated original order is NOT an approved reason
            // to flatten an exposure F1 cannot identify.
            if (WorkingProtection(bracket.Stop) &&
                WorkingProtection(bracket.Target))
                return false;
            if (working.Any(o=>o.OrderAction!=
                (session.Signal.Direction==TradeSide.Long ?
                    OrderAction.Sell : OrderAction.BuyToCover)))
                return false;
            RequestSimFlatten(session,"BROKEN OCO / VERIFIED SIM EXPOSURE: " +
                session.Account.Name + " / " + cause +
                ". Broker-confirmed emergency flatten of original " +
                session.Instrument.FullName + " position; no replacement OCO.");
            return true;
        }

        private void HandleBrokenOco(TradeSession session, string reason)
        {
            if (session.FlattenRequested) return;
            // Do not issue any close while feed or inventory is uncertain.
            // A hard-stop persists, but future reconciliation ticks can
            // attempt a single emergency flatten once broker evidence returns.
            if (!TryFlattenVerifiedBrokenOco(session,reason))
                FailProtectedFeedRecheck(session,
                    reason+"; unable to prove a safe emergency flatten. " +
                    "Inspect NinjaTrader Positions / Orders. If exposed, " +
                    "flatten the LOCAL SIM manually when connected.");
        }

        private void FailProtectedFeedRecheck(TradeSession session,
            string reason)
        {
            armed = false;
            engine.SuspendSimulation();
            LastMessage = "HARD STOP: original protected SIM position/order " +
                "cannot be verified after feed reconnect on " +
                session.Account.Name + ": " + reason +
                ". Review NinjaTrader Positions and Orders; no new orders sent.";
            engine.SetGlobalKill(true, LastMessage);
        }

        public void RefreshBrokerStates()
        {
            lock (gate)
            {
                if (disposed) return;
                EngineState current = engine.Snapshot();
                if (current.Mode != ExecutionMode.Simulation)
                    throw new InvalidOperationException("Never reconcile live mode");
                engine.BeginLocalSimulationDay(EasternDay(), DateTime.UtcNow);
                current = engine.Snapshot();
                foreach (AccountRecord a in current.Accounts.Where(x =>
                    x.Status != PropRotation.Core.AccountStatus.Closed && x.Status != PropRotation.Core.AccountStatus.Failed))
                {
                    Account acc = FindAccount(a.BrokerAccountId);
                    if (!a.LocalSimApproved)
                    {
                        // Tracking-only templates are not SIM execution
                        // accounts. Never require prop/logged accounts to
                        // masquerade as local NinjaTrader Sim accounts.
                        // Still refuse external positions on a tracked
                        // local SIM account to prevent hidden hedge exposure.
                        if (IsLocalSim(acc))
                        {
                            ObservedAccount unapproved = ReadOnlyAccountTelemetry
                                .Snapshot(a.BrokerAccountId);
                            if (!unapproved.SnapshotRead ||
                                unapproved.Positions != 0 ||
                                unapproved.WorkingOrders != 0)
                            {
                                armed = false;
                                throw new InvalidOperationException(
                                    "Unapproved tracked local SIM has unknown exposure");
                            }
                        }
                        continue;
                    }
                    if (!IsLocalSim(acc))
                    {
                        // A previously flat and reservation-free LOCAL SIM can
                        // be isolated; its siblings must keep receiving signals.
                        // A session/unknown exposure is a GLOBAL hard stop.
                        if (PauseProtectedFeedLoss(a.Id, acc,
                            "Order connection unavailable"))
                            continue;
                        if (sessions.ContainsKey(a.Id) ||
                            !engine.IsolateFlatLocalSim(a.Id))
                        {
                            armed = false;
                            LastMessage = "HARD STOP: unresolved SIM exposure / connection: " +
                                a.BrokerAccountId;
                            engine.SetGlobalKill(true, LastMessage);
                            throw new InvalidOperationException(LastMessage);
                        }
                        LastMessage = "WATCHDOG isolated disconnected " + a.BrokerAccountId;
                        continue;
                    }
                    try
                    {
                        LocalSimulationSnapshot snapshot = SnapshotFor(acc);
                        if(ReadOnlyAccountTelemetry.SameAccountIdentity(
                            snapshot.AccountId,a.BrokerAccountId))
                            snapshot.AccountId=a.BrokerAccountId;
                        engine.ReconcileLocalSim(snapshot);
                    }
                    catch (Exception ex)
                    {
                        ObservedAccount observed = ReadOnlyAccountTelemetry.Snapshot(a.BrokerAccountId);
                        bool knownFlat = observed.SnapshotRead &&
                            observed.UnknownOrders == 0 && observed.Positions == 0 &&
                            observed.WorkingOrders == 0;
                        // Only a known, already-protected OCO with a
                        // temporarily unavailable feed may recover without a
                        // global kill. No position/order is submitted/cancelled.
                        if (!observed.SnapshotRead &&
                            (!observed.OrderFeedConnected ||
                                !observed.PriceFeedConnected) &&
                            PauseProtectedFeedLoss(a.Id, acc,
                                observed.Error + " / " + ex.Message))
                            continue;
                        if (!knownFlat || sessions.ContainsKey(a.Id) ||
                            !engine.IsolateFlatLocalSim(a.Id))
                        {
                            armed = false;
                            LastMessage = "HARD STOP: uncertain SIM orders/exposure: " +
                                a.BrokerAccountId + " / " + ex.Message;
                            engine.SetGlobalKill(true, LastMessage);
                            throw new InvalidOperationException(LastMessage);
                        }
                        LastMessage = "WATCHDOG isolated " + a.BrokerAccountId +
                            ": " + ex.Message;
                    }
                }
                foreach (TradeSession session in sessions.Values.ToArray())
                {
                    if (session.FeedPaused)
                    {
                        if (!IsLocalSim(session.Account))
                            continue; // no fresh broker evidence yet
                        ObservedAccount fresh=ReadOnlyAccountTelemetry.Snapshot(
                            ReadOnlyAccountTelemetry.Key(session.Account));
                        if (!fresh.SnapshotRead || !fresh.OrderFeedConnected ||
                            !fresh.PriceFeedConnected)
                            continue; // NEVER classify missing feed as bad OCO
                        try
                        {
                            VerifyAdoptedInventory(session);
                            session.FeedPaused = false;
                            LastMessage = "FEED RECOVERED: " +
                                session.Account.Name +
                                " original position and two OCO orders verified. " +
                                "New entries remain paused until trade settlement.";
                        }
                        catch (Exception ex)
                        {
                            session.FeedPaused=false;
                            HandleBrokenOco(session,
                                "Protected OCO changed after reconnect: "+
                                ex.Message);
                            continue;
                        }
                    }
                    ReconcileTrade(session);
                }
                // A rejected snapshot may have suspended the core engine
                // before the executor isolated that proven-flat account.
                // Re-enable core routing only if the executor stayed armed
                // and no global hard stop was raised.
                if (armed && !engine.Snapshot().GlobalKill)
                    engine.ArmSimulation();
            }
        }

        public int OldUncertainReservationCount
        {
            get
            {
                lock(gate)
                {
                    string today=EasternDay();
                    return engine.Snapshot().Reservations.Count(r =>
                        r.State == ReservationState.Uncertain &&
                        String.CompareOrdinal(r.TradingDay,today)<0);
                }
            }
        }

        public int UnresolvedReservationCount
        {
            get
            {
                lock (gate)
                    return engine.Snapshot().Reservations.Count(r =>
                        r.State != ReservationState.Completed &&
                        r.State != ReservationState.Cancelled &&
                        r.State != ReservationState.RecoveredFlat);
            }
        }

        // Current-day recovery is exclusively operator approved; it is never
        // attempted by the auto-run watchdog.
        public int RecoverReviewedFlatSim()
        {
            return RecoverFlatSim(true);
        }

        public int RecoverPriorDayFlatSim()
        {
            return RecoverFlatSim(false);
        }

        // Fresh broker/provider snapshots must prove that every affected
        // LOCAL SIM is FLAT with zero working and unknown orders.
        private int RecoverFlatSim(bool operatorReviewed)
        {
            lock(gate)
            {
                if (disposed || armed || sessions.Count != 0)
                    throw new InvalidOperationException(
                        "Historical recovery requires a stopped manager, "
                        + "with no active in-memory trade");
                EngineState state=engine.Snapshot();
                var unresolved=state.Reservations.Where(r =>
                    r.State != ReservationState.Completed &&
                    r.State != ReservationState.Cancelled &&
                    r.State != ReservationState.RecoveredFlat).ToArray();
                var evidence=new List<LocalSimulationSnapshot>();
                foreach (string accountId in unresolved.Select(r=>r.AccountId)
                    .Distinct(StringComparer.Ordinal))
                {
                    AccountRecord record=state.Accounts.FirstOrDefault(a =>
                        a.Id==accountId && a.Status != PropRotation.Core.AccountStatus.Closed);
                    if (record==null)
                        throw new InvalidOperationException(
                            "Unresolved trade on an unapproved account");
                    Account broker=FindAccount(record.BrokerAccountId);
                    if (!IsLocalSim(broker))
                        throw new InvalidOperationException(
                            "Local SIM brokerage provider unavailable");
                    evidence.Add(SnapshotFor(broker));
                }
                int count=operatorReviewed
                    ? engine.RecoverReviewedFlatSim(evidence,
                        EasternDay(),DateTime.UtcNow)
                    : engine.RecoverPriorDayFlatSim(evidence,
                        EasternDay(),DateTime.UtcNow);
                LastMessage=count+" operator-verified FLAT SIM reservations, "
                    +"P&L UNVERIFIED. No completed trades or payouts credited.";
                return count;
            }
        }

        public void ChangePausedTemplate(string managerAccountId, string profileId)
        {
            lock(gate)
            {
                if(disposed || armed || sessions.Count!=0)
                    throw new InvalidOperationException(
                        "Stop Trading before updating a SIM template");
                AccountRecord mapping=engine.Snapshot().Accounts
                    .FirstOrDefault(x=>x.Id==managerAccountId);
                if(mapping==null)
                    throw new InvalidOperationException("Unknown SIM mapping");
                Account broker=FindAccount(mapping.BrokerAccountId);
                if(!IsLocalSim(broker))
                    throw new InvalidOperationException(
                        "Only verified NinjaTrader LOCAL SIM accounts");
                engine.ChangePausedLocalSimTemplate(managerAccountId,
                    profileId, SnapshotFor(broker));
            }
        }

        public decimal ConfirmReviewedSimWithdrawal(string managerAccountId)
        {
            lock (gate)
            {
                if (disposed)
                    throw new ObjectDisposedException("SimExecutor");
                if (String.IsNullOrWhiteSpace(managerAccountId))
                    throw new InvalidOperationException(
                        "Select exactly one paused funded SIM account.");
                AccountRecord a=engine.Snapshot().Accounts.FirstOrDefault(
                    x=>x.Id==managerAccountId);
                if (a==null || !a.WithdrawalReviewRequired)
                    throw new InvalidOperationException(
                        "No pending cash withdrawal for this account. "
                        +"Only a fresh unexplained broker cash reduction "
                        +"can be manually reconciled.");
                if (sessions.ContainsKey(managerAccountId))
                    throw new InvalidOperationException(
                        "An F1 managed position is still open. Let the "
                        +"broker position and original OCO settle before "
                        +"confirming a withdrawal.");
                Account broker=FindAccount(a.BrokerAccountId);
                if (!IsLocalSim(broker))
                    throw new InvalidOperationException(
                        "LOCAL NinjaTrader SIM accounts only; live "
                        +"prop payout verification is not supported.");
                LocalSimulationSnapshot fresh=SnapshotFor(broker);
                if(ReadOnlyAccountTelemetry.SameAccountIdentity(
                    fresh.AccountId,a.BrokerAccountId))
                    fresh.AccountId=a.BrokerAccountId;
                decimal gross=engine.ConfirmObservedSimWithdrawal(
                    managerAccountId,fresh,DateTime.UtcNow);
                LastMessage="SIM withdrawal reconciled: "+
                    a.BrokerAccountId+" / "+gross.ToString("C2")+
                    ". No trading loss credited; remains PAUSED.";
                return gross;
            }
        }

        public decimal ConfirmReviewedNonTradeAdjustment(
            string managerAccountId)
        {
            lock(gate)
            {
                if(disposed) throw new ObjectDisposedException("SimExecutor");
                AccountRecord a=engine.Snapshot().Accounts.FirstOrDefault(x=>
                    x.Id==managerAccountId && x.WithdrawalReviewRequired);
                if(a==null || sessions.ContainsKey(managerAccountId))
                    throw new InvalidOperationException(
                        "Select a CASH REVIEW account with no open F1 trade.");
                Account broker=FindAccount(a.BrokerAccountId);
                if(!IsLocalSim(broker))
                    throw new InvalidOperationException(
                        "LOCAL SIM provider and connected order feed required.");
                LocalSimulationSnapshot evidence=SnapshotFor(broker);
                if(ReadOnlyAccountTelemetry.SameAccountIdentity(
                    evidence.AccountId,a.BrokerAccountId))
                    evidence.AccountId=a.BrokerAccountId;
                decimal delta=engine.ConfirmNonTradingCashAdjustment(
                    a.Id,evidence,DateTime.UtcNow);
                LastMessage="Non-trading cash movement reviewed: "+
                    delta.ToString("C2")+"; account remains PAUSED.";
                return delta;
            }
        }

        public void ResolveReviewedPayoutFloor(string managerAccountId)
        {
            lock(gate)
            {
                if(disposed) throw new ObjectDisposedException("SimExecutor");
                AccountRecord a=engine.Snapshot().Accounts.FirstOrDefault(x=>
                    x.Id==managerAccountId &&
                    x.PostWithdrawalRiskReviewRequired);
                if(a==null || sessions.ContainsKey(managerAccountId))
                    throw new InvalidOperationException(
                        "Select a post-payout risk-review funded SIM "
                        +"with no open manager trade.");
                Account broker=FindAccount(a.BrokerAccountId);
                if(!IsLocalSim(broker))
                    throw new InvalidOperationException(
                        "LOCAL SIM provider required; real drawdown rules "
                        +"must be separately checked.");
                LocalSimulationSnapshot evidence=SnapshotFor(broker);
                if(ReadOnlyAccountTelemetry.SameAccountIdentity(
                    evidence.AccountId,a.BrokerAccountId))
                    evidence.AccountId=a.BrokerAccountId;
                engine.ResolvePostPayoutRiskReview(
                    a.Id,evidence,DateTime.UtcNow);
                LastMessage="Modeled drawdown check cleared against "
                    +"unchanged floor; account remains PAUSED.";
            }
        }

        public string PromotePassedToSeparateFundedSim(
            string passedEvaluationId,string newSimBrokerKey)
        {
            lock(gate)
            {
                if(disposed) throw new ObjectDisposedException("SimExecutor");
                if(sessions.ContainsKey(passedEvaluationId))
                    throw new InvalidOperationException(
                        "Protected evaluation position still open.");
                AccountRecord source=engine.Snapshot().Accounts.FirstOrDefault(
                    a=>a.Id==passedEvaluationId);
                Account prior=source==null ? null :
                    FindAccount(source.BrokerAccountId);
                if(!IsLocalSim(prior))
                    throw new InvalidOperationException(
                        "Original passed evaluation is not connected "
                        +"as a LOCAL SIM. Confirm it is flat before linking.");
                LocalSimulationSnapshot original=SnapshotFor(prior);
                if(!original.Complete || !original.LocalSimulatorVerified ||
                    !original.Connected || original.Positions!=0 ||
                    original.WorkingOrders!=0 || original.UnknownOrders!=0)
                    throw new InvalidOperationException(
                        "Original passed broker account has open or "
                        +"unknown exposure. Reconcile it before promotion.");
                Account target=FindAccount(newSimBrokerKey);
                if(!IsLocalSim(target))
                    throw new InvalidOperationException(
                        "Choose a different connected NinjaTrader LOCAL SIM.");
                var snapshot=SnapshotFor(target);
                string id=engine.LinkPassedEvaluationToFundedSim(
                    passedEvaluationId,snapshot,DateTime.UtcNow);
                LastMessage="New funded LOCAL SIM registered PAUSED; "
                    +"original passed evaluation and history preserved.";
                return id;
            }
        }

        public void Approve(string managerAccountId)
        {
            lock (gate)
            {
                AccountRecord a = engine.Snapshot().Accounts
                    .FirstOrDefault(x => x.Id == managerAccountId);
                if (a == null) throw new InvalidOperationException("Unknown selected account");
                Account acc = FindAccount(a.BrokerAccountId);
                if (!IsLocalSim(acc))
                    throw new InvalidOperationException("Not a LOCAL NinjaTrader SIM account");
                RefreshBrokerStates();
                ObservedAccount status = ReadOnlyAccountTelemetry.Snapshot(a.BrokerAccountId);
                if (!status.SnapshotRead || status.Positions > 0 || status.WorkingOrders > 0)
                    throw new InvalidOperationException(
                        "Account must be flat with zero working orders before SIM approval");
                LocalSimulationSnapshot fresh=SnapshotFor(acc);
                if(ReadOnlyAccountTelemetry.SameAccountIdentity(
                    fresh.AccountId,a.BrokerAccountId))
                    fresh.AccountId=a.BrokerAccountId;
                engine.ReconcileLocalSim(fresh);
                engine.ApproveLocalSimAccount(managerAccountId, true);
                LastMessage = "Approved LOCAL SIM only: " + a.BrokerAccountId;
            }
        }

        public void Arm()
        {
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("SimExecutor");
                if (sessions.Count != 0)
                    throw new InvalidOperationException("Unresolved simulation positions/orders");
                if (engine.Snapshot().Reservations.Any(r =>
                    r.State != ReservationState.Completed
                    && r.State != ReservationState.Cancelled
                    && r.State != ReservationState.RecoveredFlat))
                    throw new InvalidOperationException(
                        "Old reservation requires manual broker reconciliation before arming");
                RefreshBrokerStates();
                var accounts = engine.Snapshot().Accounts.Where(a =>
                    a.LocalSimApproved && a.ManuallyEnabled
                    && a.Status == PropRotation.Core.AccountStatus.Active).ToArray();
                if (accounts.Length == 0)
                    throw new InvalidOperationException("Approve at least one local SIM account");
                int online = 0;
                foreach (AccountRecord a in accounts)
                {
                    if (a.WatchdogIsolated) continue;
                    if (!IsLocalSim(FindAccount(a.BrokerAccountId)) ||
                        !a.BrokerReconciled)
                        throw new InvalidOperationException("Active SIM account not reconciled");
                    online++;
                }
                if (online == 0)
                    throw new InvalidOperationException("All enabled SIM accounts are offline");
                if (engine.Snapshot().GlobalKill)
                    throw new InvalidOperationException("Manager STOP is engaged");
                engine.ArmSimulation();
                armed = true;
                LastMessage = "ARMED FOR LOCAL SIM ACCOUNTS ONLY";
            }
        }

        // Transient feed/session pause: preserve persisted operator intent.
        // Never modifies a hard GlobalKill or fabricates broker safety.
        public void SuspendNew(string reason)
        {
            lock (gate)
            {
                armed = false;
                engine.SuspendSimulation();
                LastMessage = "WATCHDOG PAUSED: " + reason;
            }
        }

        public void ShutdownForProcessExit()
        {
            lock (gate)
            {
                if (sessions.Count > 0)
                {
                    engine.SetGlobalKill(true, "NinjaTrader shutdown with " +
                        sessions.Count + " open managed SIM session(s)");
                    foreach (TradeSession session in sessions.Values.ToArray())
                        RequestSimFlatten(session, "Process shutdown with open SIM trade");
                }
                armed = false;
            }
        }

        // Only routine, explicitly tagged 15:58 closures qualify for
        // conservative *next-day* recovery after fresh flat snapshots.
        public int TryRecoverRoutinePriorDay()
        {
            lock (gate)
            {
                if (disposed || armed || sessions.Count != 0 ||
                    engine.Snapshot().GlobalKill) return 0;
                EngineState state = engine.Snapshot();
                var outstanding = state.Reservations.Where(r =>
                    r.State != ReservationState.Completed &&
                    r.State != ReservationState.Cancelled &&
                    r.State != ReservationState.RecoveredFlat).ToArray();
                if (outstanding.Length == 0) return 0;
                string today = EasternDay();
                if (outstanding.Any(r => !r.RoutineSessionClose ||
                    r.State != ReservationState.Uncertain ||
                    String.CompareOrdinal(r.TradingDay, today) >= 0))
                    throw new InvalidOperationException(
                        "Non-routine or same-day unresolved SIM order requires manual review");
                return RecoverPriorDayFlatSim();
            }
        }

        public void StopNew()
        {
            lock (gate)
            {
                armed = false;
                engine.SetGlobalKill(true,
                    "Operator pressed Stop Trading (existing brackets remain monitored)");
                LastMessage = "STOPPED by operator / hard stop. Brackets remain managed.";
            }
        }

        public void ResetStop()
        {
            lock (gate)
            {
                armed = false;
                engine.SetGlobalKill(false);
                LastMessage = "STOP cleared; SIM still DISARMED. Arm again explicitly.";
            }
        }

        public void StopAndFlattenSim()
        {
            lock (gate)
            {
                StopNew();
                foreach (TradeSession s in sessions.Values.ToArray())
                    RequestSimFlatten(s, "Operator STOP + FLATTEN");
            }
        }

        private void Subscribe(Account account)
        {
            if (observedAccounts.Add(account))
            {
                account.ExecutionUpdate += OnExecution;
                account.OrderUpdate += OnOrder;
            }
        }


        // Rehydrate only a COMPLETE, independently verified, SAME-DAY local
        // SIM bracket after an abrupt process exit. A pending/partial entry,
        // lost stop, foreign order, unknown fill, or legacy record without
        // a durable cash basis MUST NOT be guessed or re-submitted.
        private bool RestorePersistedSessions()
        {
            EngineState state = engine.Snapshot();
            if (state.Mode != ExecutionMode.Simulation)
                throw new InvalidOperationException("SIM-only restart recovery");
            Reservation[] outstanding = state.Reservations.Where(r =>
                r.State != ReservationState.Completed &&
                r.State != ReservationState.Cancelled &&
                r.State != ReservationState.RecoveredFlat).ToArray();
            if (outstanding.Length == 0) return true;

            string today = EasternDay();
            bool waiting = false;
            foreach (Reservation r in outstanding)
            {
                if (sessions.ContainsKey(r.AccountId)) continue;

                // Preserve existing deliberate next-day flat recovery. Unknown
                // historical fills never count as an earned trade or payout.
                if (r.TradingDay != today)
                {
                    armed = false;
                    engine.SuspendSimulation();
                    LastMessage = "REVIEW REQUIRED: prior-day reservation " + r.Id +
                        " cannot be adopted as an active position";
                    waiting = true;
                    continue;
                }

                AccountRecord record = state.Accounts.FirstOrDefault(a =>
                    a.Id == r.AccountId && a.LocalSimApproved &&
                    a.Status != PropRotation.Core.AccountStatus.Closed);
                if (record == null)
                {
                    FailRestartRecovery("Missing approved local SIM mapping for " + r.Id);
                    waiting = true;
                    continue;
                }
                Account account = FindAccount(record.BrokerAccountId);
                if (!IsLocalSim(account))
                {
                    // NT8 may enumerate the account before the data/broker
                    // connection comes up. Do not arm, submit, or silently
                    // clear reservations while waiting for real evidence.
                    armed = false;
                    engine.SuspendSimulation();
                    LastMessage = "WAITING FOR SIM CONNECTION / BROKER SNAPSHOT: " +
                        record.BrokerAccountId;
                    waiting = true;
                    continue;
                }
                try
                {
                    TradeSession session = AdoptProtectedOpenTrade(state, r, account);
                    Subscribe(account);
                    // Re-check the inventory after subscribing so an execution
                    // delivered during startup cannot be silently overlooked.
                    VerifyAdoptedInventory(session);
                    sessions.Add(r.AccountId, session);
                    armed = false; // no fresh entry until all exposure settles
                    engine.SuspendSimulation();
                    LastMessage = "RECOVERED: monitoring existing protected SIM trade " +
                        r.Id + "; no orders submitted";
                }
                catch (Exception ex)
                {
                    FailRestartRecovery(r.Id + ": " + ex.Message);
                    waiting = true;
                    continue;
                }
            }
            return !waiting;
        }

        private void FailRestartRecovery(string reason)
        {
            armed = false;
            LastMessage = "HARD STOP / RESTART RECONCILIATION: " + reason;
            engine.SetGlobalKill(true, LastMessage); // requires human review
        }

        private static bool WorkingProtection(Order order)
        {
            return order != null &&
                (order.OrderState == OrderState.Working ||
                 order.OrderState == OrderState.Accepted);
        }

        private static bool SameInstrument(Order order, string fullName)
        {
            return order != null && order.Instrument != null &&
                String.Equals(order.Instrument.FullName, fullName,
                    StringComparison.Ordinal);
        }

        private static bool SameInstrument(Position position, string fullName)
        {
            return position != null && position.Instrument != null &&
                String.Equals(position.Instrument.FullName, fullName,
                    StringComparison.Ordinal);
        }

        private static void VerifyAdoptedInventory(TradeSession session)
        {
            ObservedAccount snap = ReadOnlyAccountTelemetry.Snapshot(
                ReadOnlyAccountTelemetry.Key(session.Account));
            if (!snap.CandidateLocalSim || !snap.SnapshotRead ||
                snap.Positions != 1 || snap.WorkingOrders != 2 ||
                snap.UnknownOrders != 0 || !snap.OrderFeedConnected ||
                !snap.PriceFeedConnected)
                throw new InvalidOperationException(
                    "Broker inventory is not exactly one position and two known working orders");
            Position[] positions;
            Order[] orders;
            lock(session.Account.Positions)
                positions = session.Account.Positions.Where(p =>
                    p.MarketPosition != MarketPosition.Flat && p.Quantity != 0)
                    .ToArray();
            lock(session.Account.Orders)
                orders = session.Account.Orders.Where(o =>
                    !OrderTerminal(o)).ToArray();
            if (positions.Length != 1 ||
                positions[0].Quantity != session.Reservation.Contracts ||
                positions[0].MarketPosition !=
                    (session.Signal.Direction == TradeSide.Long
                        ? MarketPosition.Long : MarketPosition.Short) ||
                !SameInstrument(positions[0], session.Instrument.FullName) ||
                orders.Length != 2 ||
                !orders.Contains(session.Brackets[0].Stop) ||
                !orders.Contains(session.Brackets[0].Target) ||
                !WorkingProtection(session.Brackets[0].Stop) ||
                !WorkingProtection(session.Brackets[0].Target) ||
                session.Brackets[0].Stop.OrderId != session.Protection.StopOrderId ||
                session.Brackets[0].Target.OrderId != session.Protection.TargetOrderId ||
                session.Brackets[0].Stop.Oco != session.Brackets[0].Target.Oco ||
                String.IsNullOrWhiteSpace(session.Brackets[0].Stop.Oco))
                throw new InvalidOperationException(
                    "Open position or broker OCO changed during restart");
        }

        private TradeSession AdoptProtectedOpenTrade(EngineState state,
            Reservation r, Account account)
        {
            AccountRecord record = state.Accounts.Single(a => a.Id == r.AccountId);
            EntryProtectionRecord p = state.ExecutionProtection.SingleOrDefault(x =>
                x.ReservationId == r.Id && x.AccountId == r.AccountId);
            if (p == null || p.StartingCash <= 0m ||
                !p.Protected || p.FilledContracts != r.Contracts ||
                p.RequestedContracts != r.Contracts || r.Contracts < 1 ||
                r.State != ReservationState.Filled ||
                r.RoutineSessionClose || p.Lifecycle != EntryLifecycle.Filled ||
                String.IsNullOrWhiteSpace(p.Instrument) ||
                String.IsNullOrWhiteSpace(p.BrokerEntryId) ||
                String.IsNullOrWhiteSpace(r.BrokerOrderId) ||
                String.IsNullOrWhiteSpace(p.StopOrderId) ||
                String.IsNullOrWhiteSpace(p.TargetOrderId) ||
                !String.Equals(p.BrokerEntryId,r.BrokerOrderId,
                    StringComparison.Ordinal) ||
                (r.Direction != TradeSide.Long && r.Direction != TradeSide.Short))
                throw new InvalidOperationException(
                    "Incomplete/legacy protection or cash ledger; manual review required");

            ObservedAccount snap = ReadOnlyAccountTelemetry.Snapshot(
                record.BrokerAccountId);
            if (!snap.CandidateLocalSim || !snap.SnapshotRead ||
                snap.UnknownOrders != 0 || snap.Positions != 1 ||
                snap.WorkingOrders != 2)
                throw new InvalidOperationException(
                    "Broker is not verified as one open SIM position with one OCO pair");
            Order[] orders;
            Position[] positions;
            lock(account.Orders) orders = account.Orders.ToArray();
            lock(account.Positions) positions = account.Positions.Where(x =>
                x.MarketPosition != MarketPosition.Flat && x.Quantity != 0)
                .ToArray();
            if (positions.Length != 1 || positions[0].Quantity != r.Contracts ||
                !SameInstrument(positions[0],p.Instrument) ||
                positions[0].MarketPosition != (r.Direction==TradeSide.Long
                    ? MarketPosition.Long : MarketPosition.Short))
                throw new InvalidOperationException("Position identity/quantity mismatch");

            Order[] entries = orders.Where(o =>
                o.Name == "PR-ENTRY-" + r.Id).ToArray();
            Order[] stops = orders.Where(o =>
                o.OrderId == p.StopOrderId).ToArray();
            Order[] targets = orders.Where(o =>
                o.OrderId == p.TargetOrderId).ToArray();
            if (entries.Length != 1 || stops.Length != 1 ||
                targets.Length != 1)
                throw new InvalidOperationException(
                    "One persisted entry and both exact broker order IDs required");
            Order entry = entries[0], stop = stops[0], target = targets[0];
            OrderAction entrySide=r.Direction==TradeSide.Long
                ? OrderAction.Buy : OrderAction.SellShort;
            OrderAction exitSide=r.Direction==TradeSide.Long
                ? OrderAction.Sell : OrderAction.BuyToCover;
            if (entry.OrderState != OrderState.Filled ||
                entry.OrderId != p.BrokerEntryId ||
                entry.OrderAction != entrySide ||
                entry.OrderType != OrderType.Market ||
                entry.Quantity != r.Contracts ||
                !SameInstrument(entry,p.Instrument) ||
                !WorkingProtection(stop) || !WorkingProtection(target) ||
                stop.Name != "PR-STOP" || target.Name != "PR-TARGET" ||
                stop.OrderType != OrderType.StopMarket ||
                target.OrderType != OrderType.Limit ||
                stop.OrderAction != exitSide || target.OrderAction != exitSide ||
                stop.Quantity != r.Contracts || target.Quantity != r.Contracts ||
                !SameInstrument(stop,p.Instrument) ||
                !SameInstrument(target,p.Instrument) ||
                String.IsNullOrWhiteSpace(stop.Oco) || stop.Oco != target.Oco)
                throw new InvalidOperationException(
                    "Broker entry / stop / target signatures do not match reservation");

            // Exact original strategy stop/target separation, not a guessed
            // entry price. No position repricing or protective orders created.
            double gap = Math.Abs(target.LimitPrice - stop.StopPrice);
            double expected = (double)(r.StopPoints+r.TargetPoints);
            double tick = positions[0].Instrument.MasterInstrument.TickSize;
            bool sidesCorrect = r.Direction == TradeSide.Long
                ? stop.StopPrice < target.LimitPrice
                : stop.StopPrice > target.LimitPrice;
            if (stop.StopPrice <= 0 || target.LimitPrice <= 0 ||
                expected <= 0 || tick <= 0 || !sidesCorrect ||
                Math.Abs(gap-expected) > 2*tick)
                throw new InvalidOperationException(
                    "Protective stop/target prices differ from original strategy distances");

            return new TradeSession {
                LocalAccountId=r.AccountId, Account=account,
                Instrument=positions[0].Instrument,
                Reservation=r, Entry=entry, Protection=p,
                StartingCash=p.StartingCash, LastProgressUtc=DateTime.UtcNow,
                RecoveredFromRestart=true,
                Signal=new TradeSignal {
                    Id=r.SignalId, Instrument=p.Instrument, ExposureGroup=r.ExposureGroup,
                    TradingDay=r.TradingDay, Direction=r.Direction,
                    StopPoints=r.StopPoints, TargetPoints=r.TargetPoints,
                    RoundTripCommissionPerContract=
                        r.RoundTripCommissionPerContract>0m ?
                        r.RoundTripCommissionPerContract : 1.50m,
                    CreatedUtc=DateTime.UtcNow
                },
                Brackets=new List<Bracket> {
                    new Bracket{ Stop=stop,Target=target,Quantity=r.Contracts }
                }
            };
        }

        // Call from completed REALTIME strategy candle. No accounts may be
        // selected or risk computed from the strategy's own chart account.
        public void ReceiveSignal(TradeSignal source)
        {
            if (source == null) return;
            lock (gate)
            {
                if (disposed) return;
                if (!armed)
                {
                    engine.ObserveSignal(source, "BLOCKED: SIM rotation not armed");
                    return;
                }
                try
                {
                    if (DateTime.UtcNow.Subtract(source.CreatedUtc).TotalSeconds > 20 ||
                        source.CreatedUtc > DateTime.UtcNow.AddSeconds(2) ||
                        source.Instrument == null || !source.Instrument.StartsWith("MNQ ",
                            StringComparison.Ordinal) ||
                        source.TradingDay != EasternDay() ||
                        EasternClock() >= 155600)
                        throw new InvalidOperationException(
                            "Stale signal, wrong contract/trading day, or after entry cutoff");
                    RefreshBrokerStates();
                    // Only this local SIM adapter can verify virtual simulator
                    // session rules. It does NOT verify real firm news calendars.
                    TradeSignal signal = PropRotationSignalCopy(source);
                    signal.CreatedUtc = DateTime.UtcNow;
                    signal.SessionAndNewsVerified = true; // LOCAL SIM TEST ONLY
                    RouteDecision route = engine.RouteApprovedLocalSim(signal);
                    if (!route.Accepted)
                    {
                        engine.ObserveSignal(source, "SKIPPED: " + route.Reason);
                        LastMessage = route.Reason;
                        return;
                    }
                    EngineState current = engine.Snapshot();
                    AccountRecord selected = current.Accounts.First(
                        a => a.Id == route.AccountId);
                    Account account = FindAccount(selected.BrokerAccountId);
                    if (!IsLocalSim(account) || sessions.ContainsKey(selected.Id))
                        throw new InvalidOperationException(
                            "Selected account cannot be safely addressed as local SIM");
                    ObservedAccount o = ReadOnlyAccountTelemetry.Snapshot(selected.BrokerAccountId);
                    if (!o.SnapshotRead || o.Positions != 0 || o.WorkingOrders != 0)
                        throw new InvalidOperationException("Selected SIM has foreign exposure");
                    Instrument instrument = Instrument.GetInstrument(signal.Instrument);
                    if (instrument == null || instrument.MasterInstrument == null
                        || instrument.MasterInstrument.Name != "MNQ")
                        throw new InvalidOperationException("Unable to resolve exact MNQ contract");
                    Reservation reservation = current.Reservations.Single(
                        r => r.Id == route.ReservationId);
                    var session = new TradeSession
                    {
                        LocalAccountId = selected.Id,
                        Account = account,
                        Instrument = instrument,
                        Signal = signal,
                        Reservation = reservation,
                        StartingCash = o.Cash,
                        LastProgressUtc = DateTime.UtcNow,
                        Protection = ExecutionSafety.Reserve(reservation, DateTime.UtcNow)
                    };
                    // Make original instrument and pre-entry cash durable BEFORE
                    // submitting the broker order. Never reconstruct profit from
                    // the current cash balance after a process crash.
                    session.Protection.Instrument = instrument.FullName;
                    session.Protection.StartingCash = o.Cash;
                    engine.PersistProtection(session.Protection);
                    sessions.Add(selected.Id, session);
                    Subscribe(account);
                    OrderAction action = signal.Direction == TradeSide.Long
                        ? OrderAction.Buy : OrderAction.SellShort;
                    session.Entry = account.CreateOrder(
                        instrument, action, OrderType.Market,
                        OrderEntry.Automated, TimeInForce.Day,
                        route.Contracts, 0, 0, "",
                        "PR-ENTRY-" + route.ReservationId,
                        NinjaTrader.Core.Globals.MaxDate, null);
                    engine.SetReservationState(route.ReservationId,
                        ReservationState.Submitted, null);
                    account.Submit(new[] { session.Entry });
                    engine.ObserveSignal(source, "SIM SUBMITTED to " +
                        selected.BrokerAccountId + " qty=" + route.Contracts);
                    LastMessage = "SIM ENTRY " + selected.BrokerAccountId +
                        " contracts=" + route.Contracts;
                }
                catch (Exception ex)
                {
                    armed = false;
                    LastMessage = "SIM FAIL-CLOSED: " + ex.Message;
                    engine.SetGlobalKill(true, LastMessage);
                    try { engine.ObserveSignal(source, "BLOCKED: " + ex.Message); }
                    catch { }
                    foreach (TradeSession s in sessions.Values.ToArray())
                        RequestSimFlatten(s, "Uncertain submission");
                }
            }
        }

        private static TradeSignal PropRotationSignalCopy(TradeSignal x)
        {
            return new TradeSignal
            {
                Id=x.Id, StrategyId=x.StrategyId, Instrument=x.Instrument,
                ExposureGroup=x.ExposureGroup, TradingDay=x.TradingDay,
                Direction=x.Direction, CreatedUtc=x.CreatedUtc,
                StopPoints=x.StopPoints, TargetPoints=x.TargetPoints,
                TickSize=x.TickSize, PointValue=x.PointValue,
                RoundTripCommissionPerContract=x.RoundTripCommissionPerContract,
                ExpectedSlippageTicksPerSide=x.ExpectedSlippageTicksPerSide
            };
        }

        // Broker Flatten() emits a separate market order named "Close".
        // Accept it only after THIS manager requested flatten, and only
        // for the same local SIM account, exact contract and exit side.
        // An unrelated manual or other-account execution must not settle
        // a manager reservation.
        private static bool IsTrackedFlattenClose(TradeSession session,
            Execution fill)
        {
            if (!session.FlattenRequested || !IsLocalSim(session.Account)
                || fill == null || !Object.ReferenceEquals(fill.Account, session.Account)
                || fill.Instrument == null || session.Instrument == null
                || !String.Equals(fill.Instrument.FullName,
                    session.Instrument.FullName, StringComparison.Ordinal)
                || !String.Equals(fill.Name, "Close",
                    StringComparison.OrdinalIgnoreCase))
                return false;
            // Some valid NT8 executions have no Order object. When one
            // exists, additionally check its market exit side; an
            // orderless Close must still pass the account/instrument,
            // exit-quantity, flat-position, terminal-OCO and cash checks.
            return fill.Order == null ||
                (fill.Order.OrderType == OrderType.Market &&
                 fill.Order.OrderAction ==
                    (session.Signal.Direction == TradeSide.Long
                        ? OrderAction.Sell : OrderAction.BuyToCover));
        }

        private void OnExecution(object sender, ExecutionEventArgs e)
        {
            if (e == null || e.Execution == null)
                return;
            lock (gate)
            {
                foreach (TradeSession session in sessions.Values.ToArray())
                {
                    try
                    {
                        Execution fill = e.Execution;
                        string executionId = fill.ExecutionId;
                        if (fill.Order == session.Entry)
                        {
                            bool freshEntry=!session.Protection.ExecutionIds
                                .Contains(executionId);
                            if(e.Quantity<1 || e.Price<=0d)
                                throw new InvalidOperationException(
                                    "Unpriced or invalid broker entry fill");
                            ExecutionSafety.EntryFill(session.Protection,
                                executionId, e.Quantity, DateTime.UtcNow);
                            if(!freshEntry) return;
                            session.Protection.EntryFillNotional+=
                                Convert.ToDecimal(e.Price)*e.Quantity;
                            session.Protection.BrokerEntryId = session.Entry.OrderId;
                            engine.PersistProtection(session.Protection);
                            engine.SetReservationState(session.Reservation.Id,
                                session.Protection.FilledContracts ==
                                session.Reservation.Contracts ?
                                ReservationState.Filled : ReservationState.PartiallyFilled,
                                session.Entry.OrderId);
                            SubmitBracket(session, e.Price, e.Quantity);
                            return;
                        }
                        Bracket bracket = session.Brackets.FirstOrDefault(
                            b => b.Stop == fill.Order || b.Target == fill.Order);
                        bool flattenClose = bracket == null &&
                            IsTrackedFlattenClose(session, fill);
                        if (bracket == null && !flattenClose) continue;
                        if (String.IsNullOrWhiteSpace(executionId) || e.Quantity <= 0)
                            throw new InvalidOperationException("Invalid SIM exit execution");
                        if (session.ExitExecutionIds.Contains(executionId))
                            return; // duplicate broker execution, no double count
                        if (e.Quantity > session.Protection.FilledContracts -
                            session.ExitedContracts || e.Price<=0d)
                            throw new InvalidOperationException(
                                "SIM exit overfilled or unpriced");
                        session.ExitExecutionIds.Add(executionId);
                        if(session.Protection.ExitExecutionIds==null)
                            session.Protection.ExitExecutionIds=
                                new List<string>();
                        if(!session.Protection.ExitExecutionIds.Contains(executionId))
                        {
                            session.Protection.ExitExecutionIds.Add(executionId);
                            session.Protection.ExitFilledContracts+=e.Quantity;
                            session.Protection.ExitFillNotional+=
                                Convert.ToDecimal(e.Price)*e.Quantity;
                            engine.PersistProtection(session.Protection);
                        }
                        if (flattenClose && fill.Order != null)
                            session.FlattenCloseOrders.Add(fill.Order);
                        session.ExitedContracts += e.Quantity;
                        session.LastProgressUtc = DateTime.UtcNow;
                        // Close and bracket exit quantities share one ledger.
                        // Only verified flat broker state + terminal orders
                        // can mark the reservation Completed.
                        return;
                    }
                    catch (Exception ex)
                    {
                        RequestSimFlatten(session, "Execution uncertainty: " + ex.Message);
                        return;
                    }
                }
            }
        }

        private static bool OrderReady(Order order)
        {
            return order != null && (order.OrderState == OrderState.Accepted
                || order.OrderState == OrderState.Working
                || order.OrderState == OrderState.PartFilled
                || order.OrderState == OrderState.Filled);
        }

        private static bool OrderTerminal(Order order)
        {
            return order != null && (order.OrderState == OrderState.Filled
                || order.OrderState == OrderState.Cancelled
                || order.OrderState == OrderState.Rejected);
        }

        private static double ToTick(double price, double tick)
        {
            return Math.Round(price / tick, 0, MidpointRounding.AwayFromZero) * tick;
        }

        private void SubmitBracket(TradeSession session, double fillPrice, int qty)
        {
            if (!IsLocalSim(session.Account) || qty < 1)
                throw new InvalidOperationException("Not a local SIM fill");
            double tick = session.Instrument.MasterInstrument.TickSize;
            double stopPoints = (double)session.Signal.StopPoints;
            double targetPoints = (double)session.Signal.TargetPoints;
            bool longSide = session.Signal.Direction == TradeSide.Long;
            double stopPrice = ToTick(longSide ? fillPrice-stopPoints : fillPrice+stopPoints, tick);
            double targetPrice = ToTick(longSide ? fillPrice+targetPoints : fillPrice-targetPoints, tick);
            string oco = "PR-" + Guid.NewGuid().ToString("N");
            OrderAction exitAction = longSide ? OrderAction.Sell : OrderAction.BuyToCover;
            var bracket = new Bracket { Quantity=qty };
            bracket.Stop = session.Account.CreateOrder(
                session.Instrument, exitAction, OrderType.StopMarket,
                OrderEntry.Automated, TimeInForce.Day, qty,
                0, stopPrice, oco, "PR-STOP",
                NinjaTrader.Core.Globals.MaxDate, null);
            bracket.Target = session.Account.CreateOrder(
                session.Instrument, exitAction, OrderType.Limit,
                OrderEntry.Automated, TimeInForce.Day, qty,
                targetPrice, 0, oco, "PR-TARGET",
                NinjaTrader.Core.Globals.MaxDate, null);
            session.Brackets.Add(bracket);
            session.Account.Submit(new[] { bracket.Stop, bracket.Target });
            session.LastProgressUtc = DateTime.UtcNow;
        }

        private void OnOrder(object sender, OrderEventArgs e)
        {
            if (e == null || e.Order == null) return;
            lock (gate)
            {
                foreach (TradeSession session in sessions.Values.ToArray())
                {
                    bool ours = session.Entry == e.Order ||
                        session.Brackets.Any(b =>
                            b.Stop == e.Order || b.Target == e.Order);
                    if (!ours) continue;
                    bool protectionOrder = session.Brackets.Any(b =>
                        b.Stop == e.Order || b.Target == e.Order);
                    if (protectionOrder &&
                        (e.OrderState==OrderState.Rejected ||
                         e.OrderState==OrderState.Unknown ||
                         e.OrderState==OrderState.Cancelled) &&
                        session.ExitedContracts <
                            session.Protection.FilledContracts &&
                        !session.FlattenRequested &&
                        session.Protection.Protected)
                        HandleBrokenOco(session,
                            "Original "+e.Order.Name+" is "+e.OrderState);
                    else if (e.OrderState == OrderState.Rejected ||
                        e.OrderState == OrderState.Unknown ||
                        (protectionOrder && e.OrderState == OrderState.Cancelled
                         && session.ExitedContracts < session.Protection.FilledContracts))
                        RequestSimFlatten(session,
                            "Unexpected order state: " + e.OrderState);
                    return;
                }
            }
        }

        private void RequestSimFlatten(TradeSession session, string reason,
            bool routineClose = false)
        {
            if (session.FlattenRequested)
            {
                // Flatten() cancels protective OCO orders as part of a
                // normal Close. Do not mistake those expected Cancelled
                // callbacks for another, permanent emergency stop.
                if (reason == "Unexpected order state: Cancelled") return;
                // Other errors during an in-flight routine flatten are
                // genuinely uncertain and must revoke recovery permission.
                if (!routineClose)
                {
                    try { engine.RevokeRoutineSessionClose(session.Reservation.Id); }
                    catch { }
                    LastMessage = "HARD STOP DURING SIM FLATTEN: " + reason;
                    try { engine.SetGlobalKill(true, LastMessage); }
                    catch { }
                }
                return;
            }
            // Routine close has a confirmed entry and protective brackets.
            // Any unprotected/uncertain position remains a HARD global stop.
            bool safeRoutine = routineClose && session.Protection.Protected &&
                session.Protection.FilledContracts > 0 &&
                session.Brackets.Count > 0 &&
                session.Brackets.All(b => OrderReady(b.Stop) && OrderReady(b.Target));
            armed = false;
            engine.SuspendSimulation();
            LastMessage = (safeRoutine ? "SESSION CLOSE: " : "HARD STOP / FLATTEN SIM: ") +
                reason;
            if (!safeRoutine)
            {
                try { engine.SetGlobalKill(true, LastMessage); }
                catch { }
            }
            session.FlattenRequested = true; // at-most-once request
            try
            {
                if (!IsLocalSim(session.Account))
                    throw new InvalidOperationException(
                        "SIM identity no longer verified; manual intervention required");
                if (safeRoutine)
                    engine.MarkRoutineSessionClose(session.Reservation.Id);
                ExecutionSafety.RejectOrUnknown(session.Protection,
                    false, DateTime.UtcNow);
                engine.PersistProtection(session.Protection);
                engine.SetReservationState(session.Reservation.Id,
                    ReservationState.Uncertain, null);
                session.Account.Flatten(new[] { session.Instrument });
            }
            catch (Exception ex)
            {
                // Failure of a scheduled flatten is never a recoverable
                // routine close. Clear its permission and latch hard STOP.
                try { engine.RevokeRoutineSessionClose(session.Reservation.Id); }
                catch { }
                LastMessage += " / HARD STOP, MANUAL FLATTEN REQUIRED: " + ex.Message;
                try { engine.SetGlobalKill(true, LastMessage); }
                catch { }
            }
        }

        private static bool VerifyExecutionCashPnl(TradeSession session,
            decimal brokerCash, out string reason)
        {
            EntryProtectionRecord p=session.Protection;
            decimal cashDelta=brokerCash-session.StartingCash;
            reason="";
            if(p==null || p.StartingCash<=0m ||
                p.EntryFillNotional<=0m || p.ExitFillNotional<=0m ||
                p.ExitFilledContracts!=p.FilledContracts ||
                p.FilledContracts!=session.Reservation.Contracts ||
                session.ExitedContracts!=session.Reservation.Contracts ||
                session.Instrument==null ||
                session.Instrument.MasterInstrument==null)
            {
                reason="Missing durable priced execution evidence. "
                    +"Broker cash alone cannot certify net trading P&L.";
                return false;
            }
            decimal signedPoints=p.ExitFillNotional-p.EntryFillNotional;
            if(session.Signal.Direction==TradeSide.Short)
                signedPoints=-signedPoints;
            decimal gross=signedPoints*Convert.ToDecimal(
                session.Instrument.MasterInstrument.PointValue);
            // F1 cannot read reliable per-fill commissions in every NT8
            // provider adapter; compare broker net cash against price-based
            // gross with a small bounded commission/rounding allowance.
            // A material unrelated cash adjustment is NEVER a trade.
            decimal maximumFees=Math.Max(3m,
                Math.Abs(session.Signal.RoundTripCommissionPerContract)*
                    session.Reservation.Contracts+2m);
            // Routine commissions can DECREASE net cash P&L, never increase
            // it above verified gross. Bound both sides independently.
            if(cashDelta<gross-maximumFees || cashDelta>gross+2m)
            {
                reason="Broker cash changed "+cashDelta.ToString("F2")+
                    " but verified MNQ entry/exit fills imply "+
                    gross.ToString("F2")+" gross (allowed fees up to "+
                    maximumFees.ToString("F2")+"). Suspected external cash "
                    +"movement or another account fill; trade P&L UNKNOWN.";
                return false;
            }
            return true;
        }

        private void QuarantineCashSettlement(TradeSession session,
            string explanation)
        {
            armed=false;
            engine.SuspendSimulation();
            LastMessage="HARD STOP: "+session.Account.Name+" "+explanation+
                " Broker is flat and original orders terminal, but settlement "
                +"cash cannot be attributed solely to this trade. Keep payout, "
                +"pass and performance counts blocked; review broker "
                +"executions and cash adjustments before manual recovery.";
            try { engine.SetReservationState(session.Reservation.Id,
                ReservationState.Uncertain,null); }
            catch(InvalidOperationException) { }
            engine.SetGlobalKill(true,LastMessage);
            sessions.Remove(session.LocalAccountId);
        }

        private void ReconcileTrade(TradeSession session)
        {
            if (session.FeedPaused) return; // preserve existing broker OCO
            if (!IsLocalSim(session.Account))
            {
                if (PauseProtectedFeedLoss(session.LocalAccountId,
                    session.Account, "Order connection dropped during trade"))
                    return;
                // No reliable execution feed exists. Do not blindly send a
                // flatten request that can cancel surviving protection.
                FailProtectedFeedRecheck(session,
                    "Unprotected or partially filled position lost order connection");
                return;
            }
            if (session.RecoveredFromRestart && !session.FlattenRequested &&
                session.ExitedContracts == 0)
            {
                try { VerifyAdoptedInventory(session); }
                catch (Exception ex)
                {
                    HandleBrokenOco(session,
                        "Restored bracket/position no longer matches: " +
                        ex.Message);
                    return;
                }
            }
            // An accepted OCO can lose its stop/target at any time, even
            // without a disconnect or order-update callback. Inspect its
            // original order state on EVERY reconciliation tick.
            if (!session.FlattenRequested &&
                session.Protection.Protected &&
                session.Protection.FilledContracts>0 &&
                session.ExitedContracts==0 &&
                session.Brackets.Count==1 &&
                (!WorkingProtection(session.Brackets[0].Stop) ||
                 !WorkingProtection(session.Brackets[0].Target)))
            {
                HandleBrokenOco(session,"Original protective order no longer working");
                return;
            }
            if (!session.FlattenRequested && EasternClock() >= 155800)
            {
                RequestSimFlatten(session, "15:58 ET scheduled SIM flatten", true);
                return;
            }
            if (session.Protection.FilledContracts == 0 &&
                (DateTime.UtcNow-session.LastProgressUtc).TotalSeconds > 20)
            {
                RequestSimFlatten(session, "SIM entry acknowledgement timeout");
                return;
            }
            if (session.Protection.FilledContracts > 0 && !session.FlattenRequested)
            {
                if (session.Brackets.Sum(b=>b.Quantity) <
                    session.Protection.FilledContracts)
                {
                    RequestSimFlatten(session, "SIM fill missing protective bracket");
                    return;
                }
                if (session.Brackets.All(b=>OrderReady(b.Stop)&&OrderReady(b.Target))
                    && session.ExitedContracts == 0)
                {
                    int protectedQty = session.Brackets.Sum(b=>b.Quantity);
                    if (!session.Protection.Protected &&
                        session.Protection.FilledContracts == protectedQty)
                    {
                        try
                        {
                            ExecutionSafety.ConfirmProtection(session.Protection,
                                session.Brackets.Count == 1
                                    ? session.Brackets[0].Stop.OrderId
                                    : String.Join("|",session.Brackets.Select(b => b.Stop.OrderId)),
                                session.Brackets.Count == 1
                                    ? session.Brackets[0].Target.OrderId
                                    : String.Join("|",session.Brackets.Select(b => b.Target.OrderId)),
                                protectedQty, protectedQty, DateTime.UtcNow);
                            engine.PersistProtection(session.Protection);
                        }
                        catch (Exception ex)
                        {
                            RequestSimFlatten(session, "Protection not accepted: " + ex.Message);
                        }
                    }
                }
                else if (session.ExitedContracts == 0 &&
                         (DateTime.UtcNow-session.LastProgressUtc).TotalSeconds > 5)
                    RequestSimFlatten(session, "Unconfirmed stop/target after 5s");
            }

            if (session.Protection.FilledContracts > 0 &&
                session.ExitedContracts == session.Protection.FilledContracts &&
                OrderTerminal(session.Entry) &&
                session.Brackets.All(b=>OrderTerminal(b.Stop)&&OrderTerminal(b.Target)) &&
                session.FlattenCloseOrders.All(OrderTerminal))
            {
                ObservedAccount snap = ReadOnlyAccountTelemetry.Snapshot(
                    ReadOnlyAccountTelemetry.Key(session.Account));
                if (snap.SnapshotRead && snap.Positions == 0 && snap.WorkingOrders == 0)
                {
                    try
                    {
                        // Broker CashValue includes unrelated credits and
                        // withdrawals. Require durable, priced entry/exit
                        // executions consistent with the cash change.
                        string cashRisk;
                        if(!VerifyExecutionCashPnl(session,snap.Cash,
                            out cashRisk))
                        {
                            QuarantineCashSettlement(session,cashRisk);
                            return;
                        }
                        ExecutionSafety.ConfirmFullyClosed(session.Protection,
                            true, true, DateTime.UtcNow);
                        engine.PersistProtection(session.Protection);
                        engine.CompleteVerifiedLocalSimTrade(
                            session.Reservation.Id, snap.Cash-session.StartingCash,
                            snap.Cash, DateTime.UtcNow);
                        sessions.Remove(session.LocalAccountId);
                        LastMessage = "SIM TRADE CLOSED " + session.LocalAccountId +
                            " net cash $" + (snap.Cash-session.StartingCash).ToString("F2");
                    }
                    catch (Exception ex)
                    {
                        RequestSimFlatten(session, "Close/settlement uncertain: " + ex.Message);
                    }
                }
            }
        }

        public void Tick()
        {
            lock (gate)
            {
                if (disposed) return;
                try
                {
                    if (!RestorePersistedSessions())
                    {
                        // A second disconnected account must not prevent us
                        // from protecting any successfully re-adopted sessions.
                        foreach (TradeSession active in sessions.Values.ToArray())
                            ReconcileTrade(active);
                        return;
                    }
                    RefreshBrokerStates();
                    if (engine.Snapshot().GlobalKill) armed = false;
                }
                catch (Exception ex)
                {
                    armed = false;
                    engine.SuspendSimulation();
                    LastMessage = "WATCHDOG blocked on reconciliation: " + ex.Message;
                }
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                armed = false;
                foreach (Account a in observedAccounts)
                {
                    a.ExecutionUpdate -= OnExecution;
                    a.OrderUpdate -= OnOrder;
                }
                observedAccounts.Clear();
                // Persisted reservations stay locked after restart until
                // verified; never assume a closed NinjaTrader window means flat.
            }
        }
    }
}
