// PropRotation/Core/RotationEngine.cs
// One decision engine for simulation and future broker adapters.
// All changes are copy-on-write and persisted BEFORE returning a route.
// Live execution deliberately fails closed; no account.Submit calls exist.
using System;
using System.Collections.Generic;
using System.Linq;

namespace PropRotation.Core
{
    public sealed class RotationEngine : IDisposable
    {
        private readonly object sync = new object();
        private readonly IEngineStore store;
        private EngineState state;
        private bool runtimeArmed;

        public RotationEngine(IEngineStore backingStore)
        {
            if (backingStore == null) throw new ArgumentNullException("backingStore");
            store = backingStore;
            EngineState loaded = store.Load();
            state = loaded ?? DefaultProfiles.CreateSimulationDefaults();
            if (state.SchemaVersion != 1)
                throw new InvalidOperationException("Unknown state schema; fail closed");
            // Non-destructive template migration: add only NEW IDs, never
            // rewrite a user's purchased account configuration or risk band.
            EngineState defaults=DefaultProfiles.CreateSimulationDefaults();
            foreach (FirmProfile template in defaults.Firms)
                if (!state.Firms.Any(p => p.Id == template.Id))
                    state.Firms.Add(template);
            foreach (RiskBands band in defaults.Bands)
                if (!state.Bands.Any(p => p.AccountSize == band.AccountSize))
                    state.Bands.Add(band);
            // Migrate ONLY unpopulated legacy Lucid Flex reference data.
            // Never modify a user's edited copy, account assignment or
            // a manually configured nonempty scaling/payout schedule.
            var builtIns=FirmTemplateCatalog.BuiltIn();
            foreach (FirmProfile saved in state.Firms.Where(p =>
                p.Firm=="Lucid" &&
                p.Version=="REFERENCE-2026-12-04" &&
                p.FundedStartingMicro==0 &&
                (p.FundedScalingTiers==null ||
                    p.FundedScalingTiers.Count==0)))
            {
                FirmProfile current=builtIns.FirstOrDefault(p =>
                    p.Id==saved.Id && p.FundedStartingMicro>0);
                if (current==null) continue;
                saved.LockedFloorOffset=current.LockedFloorOffset;
                saved.FundedStartingMicro=current.FundedStartingMicro;
                saved.FundedMiddleMicro=current.FundedMiddleMicro;
                saved.FundedMiddleIncreaseProfit=
                    current.FundedMiddleIncreaseProfit;
                saved.FundedHigherMicro=current.FundedHigherMicro;
                saved.FundedIncreaseProfit=current.FundedIncreaseProfit;
                saved.FundedScalingTiers=current.FundedScalingTiers
                    .Select(t=>new FundedScalingTier {
                        ProfitThreshold=t.ProfitThreshold,MaxMicro=t.MaxMicro
                    }).ToList();
                if(saved.MinimumPayout<=0) {
                    saved.ProfitableDaysForPayout=current.ProfitableDaysForPayout;
                    saved.QualifyingDayProfit=current.QualifyingDayProfit;
                    saved.MinimumPayout=current.MinimumPayout;
                    saved.MaximumPayout=current.MaximumPayout;
                    saved.PayoutFraction=current.PayoutFraction;
                    saved.TraderSplit=current.TraderSplit;
                    saved.MaxPayoutsBeforeLive=current.MaxPayoutsBeforeLive;
                }
                saved.RuleReview=new RuleReviewEvidence();
                saved.TemplateNotes=(saved.TemplateNotes??"")+
                    " Updated empty reference scaling; fresh review required.";
            }
            // Any previous broker confirmation EXPIRES on process restart.
            // Reconciliation/confirmation must occur again before routing,
            // even if the saved account timestamp was only seconds old.
            runtimeArmed = false;
            if (loaded != null)
            {
                foreach (AccountRecord a in state.Accounts)
                {
                    a.BrokerReconciled = false;
                    a.BrokerDataAuthoritative = false;
                }
            }
            store.Save(state);
        }

        public EngineState Snapshot()
        {
            lock (sync) return StateCodec.Copy(state);
        }

        private void Commit(EngineState draft)
        {
            draft.Sequence++;
            draft.LastSavedUtc = DateTime.UtcNow;
            store.Save(draft);    // If persistence fails, no new routing decision.
            state = draft;
        }

        private static AccountRecord Find(EngineState s, string id)
        {
            AccountRecord a = s.Accounts.FirstOrDefault(x => x.Id == id);
            if (a == null) throw new ArgumentException("Unknown account: " + id);
            return a;
        }

        public void SuspendSimulation()
        {
            // Transient outage/session boundary: stop allocations without
            // changing the persisted operator intent or the emergency latch.
            lock (sync) runtimeArmed = false;
        }

        public void ArmSimulation()
        {
            lock (sync)
            {
                if (state.Mode != ExecutionMode.Simulation)
                    throw new InvalidOperationException("Live routing is not implemented");
                if (state.GlobalKill)
                    throw new InvalidOperationException("Global kill is active");
                runtimeArmed = true;
            }
        }

        public void Register(AccountRecord account)
        {
            lock (sync)
            {
                if (account == null || String.IsNullOrWhiteSpace(account.Id))
                    throw new ArgumentException("Account ID required");
                var draft = StateCodec.Copy(state);
                if (draft.Accounts.Any(a => a.Id == account.Id))
                    throw new InvalidOperationException("Account already exists");
                if (String.IsNullOrWhiteSpace(account.BrokerAccountId))
                    throw new ArgumentException("Broker account identifier required");
                if (draft.Accounts.Any(a => BrokerIdentity.Same(a.BrokerAccountId,account.BrokerAccountId)
                    && a.Status != AccountStatus.Closed))
                    throw new InvalidOperationException("Broker account is already tracked");
                if(draft.Accounts.Any(a=>BrokerIdentity.Same(a.BrokerAccountId,
                    account.BrokerAccountId) && a.Status==AccountStatus.Closed &&
                    (a.WithdrawalReviewRequired ||
                     a.PostWithdrawalRiskReviewRequired)))
                    throw new InvalidOperationException(
                        "This removed broker identity has an unresolved "
                        +"cash adjustment or post-payout floor. Do not "
                        +"reset F1 accounting by re-registering it; "
                        +"use a NEW simulator account identity.");
                // Archiving never erases one-trade/day history. A re-added
                // broker identity must inherit today's consumed reservation
                // slot; creating a new F1 record is NOT a new NT8 account.
                var eastern=TimeZoneInfo.FindSystemTimeZoneById(
                    "Eastern Standard Time");
                string currentDay=TimeZoneInfo.ConvertTimeFromUtc(
                    DateTime.UtcNow,eastern).ToString("yyyy-MM-dd");
                bool sameBrokerTradedToday=draft.Reservations.Any(z=>
                    z.TradingDay==currentDay &&
                    draft.Accounts.Any(existing=>existing.Id==z.AccountId &&
                        BrokerIdentity.Same(existing.BrokerAccountId,
                        account.BrokerAccountId)));
                FirmProfile p = AccountRules.ProfileFor(draft, account);
                if (p == null)
                    throw new InvalidOperationException("Firm profile missing");
                // Unverified profiles MAY be tracked for UI registration
                // but can never pass the automated eligibility gate.
                if (state.Mode != ExecutionMode.Simulation && !p.Reviewed)
                    throw new InvalidOperationException("Firm profile unverified");
                int firmCount = draft.Accounts.Count(x => x.Status != AccountStatus.Closed
                    && x.Status != AccountStatus.Failed
                    && draft.Firms.Any(fp => fp.Id == x.ProfileId && fp.Firm == p.Firm));
                int fundedCount = draft.Accounts.Count(x => x.Stage == AccountStage.Funded
                    && x.Status != AccountStatus.Closed && x.Status != AccountStatus.Failed
                    && draft.Firms.Any(fp => fp.Id == x.ProfileId && fp.Firm == p.Firm));
                if (firmCount >= p.MaxFirmAccounts ||
                    (account.Stage == AccountStage.Funded && fundedCount >= p.MaxFundedAccounts))
                    throw new InvalidOperationException("Firm account capacity exceeded");
                AccountRecord copy = StateCodec.CopyAccount(account);
                copy.RegisteredUtc = DateTime.UtcNow;
                copy.BeganAsEvaluation = copy.Stage == AccountStage.Evaluation;
                copy.AssumedEvaluationFeeAtRegistration =
                    copy.BeganAsEvaluation && draft.Settings!=null
                        ? Math.Max(0m,draft.Settings.SimulationEvalFee) : 0m;
                copy.Status = AccountStatus.Paused; // always manually activate
                if(sameBrokerTradedToday)
                {
                    copy.TradingDay=currentDay;
                    copy.TodayTradeCount=Math.Max(1,
                        draft.Reservations.Count(z=>z.TradingDay==currentDay &&
                            draft.Accounts.Any(existing=>existing.Id==z.AccountId &&
                                BrokerIdentity.Same(existing.BrokerAccountId,
                                copy.BrokerAccountId))));
                }
                copy.ManuallyEnabled = false;
                copy.BrokerReconciled = false; // never trust registration alone
                copy.BrokerDataAuthoritative = false;
                copy.BrokerConnected = false;
                draft.Accounts.Add(copy);
                Commit(draft);
            }
        }

        // Safely switch a NEW, PAUSED local SIM to a saved template.
        // Existing trades, approved accounts and real brokers can NEVER
        // be silently retargeted to changed firm economics.
        public void ChangePausedLocalSimTemplate(string accountId,
            string profileId, LocalSimulationSnapshot broker)
        {
            if (broker == null || !broker.LocalSimulatorVerified ||
                !broker.Connected || !broker.Complete ||
                broker.Positions != 0 || broker.WorkingOrders != 0 ||
                broker.UnknownOrders != 0 || broker.AsOfUtc.Kind != DateTimeKind.Utc ||
                DateTime.UtcNow.Subtract(broker.AsOfUtc).TotalSeconds > 30)
                throw new InvalidOperationException(
                    "Template changes require fresh connected FLAT local SIM");
            lock(sync)
            {
                if(state.Mode != ExecutionMode.Simulation || runtimeArmed)
                    throw new InvalidOperationException(
                        "Stop Trading before changing a saved SIM template");
                var draft=StateCodec.Copy(state);
                AccountRecord a=Find(draft,accountId);
                FirmProfile next=draft.Firms.FirstOrDefault(p=>p.Id==profileId);
                if(next==null || next.MaxLoss<=0 || next.AccountSize<1000 ||
                    next.EvaluationMaxMicro<=0)
                    throw new InvalidOperationException(
                        "Selected template has incomplete risk/contract limits");
                if(a.BrokerAccountId != broker.AccountId ||
                    a.Status != AccountStatus.Paused ||
                    a.LocalSimApproved || a.ManuallyEnabled ||
                    a.TodayTradeCount != 0 ||
                    draft.Reservations.Any(r=>r.AccountId==a.Id))
                    throw new InvalidOperationException(
                        "Only a never-traded, paused, unapproved SIM can change template");
                a.ProfileId=next.Id;
                // Adopt observed cash for a fresh SIM, independently of plan size.
                a.InitialBalance=broker.Cash;
                a.Balance=broker.Cash;
                a.Equity=broker.Equity;
                a.RealizedPnl=0m;
                a.UnrealizedPnl=broker.Equity-broker.Cash;
                a.DrawdownFloor=broker.Cash-next.MaxLoss;
                a.PeakEndOfDayBalance=broker.Cash;
                a.PeakIntradayEquity=broker.Equity;
                a.LocalSimDayOpeningCash=broker.Cash;
                a.LastObservedLocalSimCash=broker.Cash;
                a.WithdrawalReviewRequired=false;
                a.PostWithdrawalRiskReviewRequired=false;
                a.ConfirmedBrokerWithdrawals=0m;
                a.BrokerReconciled=false;
                a.BrokerDataAuthoritative=false;
                a.LastBrokerUpdateUtc=default(DateTime);
                a.LocalSimAssumptionsAccepted=false;
                a.BrokerPermittedMicroContracts=0;
                a.FrozenScalingMicroContracts=0;
                Commit(draft);
            }
        }

        // Dedicated local SIM trade-day rollover. Unlike Monte Carlo's
        // BeginTradingDay, this NEVER fabricates broker confirmations.
        public void BeginLocalSimulationDay(string day, DateTime nowUtc)
        {
            if (String.IsNullOrWhiteSpace(day) ||
                nowUtc.Kind != DateTimeKind.Utc)
                throw new ArgumentException("Valid UTC trading day required");
            lock (sync)
            {
                if (state.Mode != ExecutionMode.Simulation)
                    throw new InvalidOperationException("No live calendar path");
                var draft = StateCodec.Copy(state);
                bool changed = false;
                foreach (AccountRecord a in draft.Accounts)
                {
                    if (a.Status == AccountStatus.Closed || a.Status == AccountStatus.Failed
                        || a.TradingDay == day) continue;
                    if (a.TradingDay != "")
                    {
                        // A simulator restart, pending brackets or day rollover
                        // with unsettled exposure blocks new allocations.
                        if (draft.Reservations.Any(r => r.AccountId == a.Id
                            && r.State != ReservationState.Completed
                            && r.State != ReservationState.Cancelled
                            && r.State != ReservationState.RecoveredFlat))
                            throw new InvalidOperationException(
                                "Unresolved SIM reservation crosses day boundary");
                        bool recoveredUnknownPnl = draft.Reservations.Any(r =>
                            r.AccountId == a.Id &&
                            r.TradingDay == a.TradingDay &&
                            r.State == ReservationState.RecoveredFlat);
                        if (a.WithdrawalReviewRequired ||
                            a.PostWithdrawalRiskReviewRequired)
                        {
                            // A flat broker cash adjustment is neither an
                            // executed loss nor a verified payout. Existing
                            // verified trades may still earn their completed
                            // trading day, but do not apply the normal
                            // balance-triggered FAILED/payout transition.
                            FirmProfile p=AccountRules.ProfileFor(draft,a);
                            a.TodayCompletedTrades=Math.Max(
                                a.TodayCompletedTrades,
                                draft.Reservations.Count(r=>
                                    r.AccountId==a.Id &&
                                    r.TradingDay==a.TradingDay &&
                                    r.State==ReservationState.Completed));
                            if (p!=null && a.TodayCompletedTrades>0)
                            {
                                a.TradingDays++;
                                a.LargestProfitDay=Math.Max(
                                    a.LargestProfitDay,a.DayNetProfit);
                                if(a.DayNetProfit>=p.QualifyingDayProfit)
                                    a.QualifyingProfitableDays++;
                            }
                            a.Status=AccountStatus.Paused;
                            a.ManuallyEnabled=false;
                            a.WatchdogIsolated=true;
                        }
                        else if (recoveredUnknownPnl)
                        {
                            // An old trade has UNKNOWN realized trade P&L.
                            // Apply only conservative drawdown tracking.
                            // Never count its day as successful or qualified,
                            // and never advance eval/payout status from it.
                            FirmProfile p=AccountRules.ProfileFor(draft,a);
                            if(p!=null && p.Drawdown==DrawdownKind.EndOfDayTrailing)
                            {
                                a.PeakEndOfDayBalance=Math.Max(
                                    a.PeakEndOfDayBalance,a.Balance);
                                a.DrawdownFloor=Math.Max(a.DrawdownFloor,
                                    Math.Min(a.InitialBalance+p.LockedFloorOffset,
                                        a.PeakEndOfDayBalance-p.MaxLoss));
                            }
                            if(a.Equity<=a.DrawdownFloor)
                            {
                                a.Status=AccountStatus.Failed;
                                a.ManuallyEnabled=false;
                            }
                        }
                        else
                        {
                            a.TodayCompletedTrades = Math.Max(a.TodayCompletedTrades,
                                draft.Reservations.Count(r => r.AccountId == a.Id &&
                                    r.TradingDay == a.TradingDay &&
                                    r.State == ReservationState.Completed));
                            FinalizePreviousDay(a, AccountRules.ProfileFor(draft, a), nowUtc);
                        }
                    }
                    a.TradingDay = day;
                    a.LocalSimDayOpeningCash = a.Balance;
                    a.TodayTradeCount = 0;
                    a.TodayCompletedTrades = 0;
                    a.DayNetProfit = 0m;
                    a.DailyPnl = 0m;
                    a.BrokerReconciled = false;
                    a.BrokerDataAuthoritative = false;
                    changed = true;
                }
                if (draft.SeenSignalDay!=day)
                {
                    // Pre-upgrade records have no day tag. Preserve their
                    // unknown/same-day IDs through the FIRST upgrade day;
                    // otherwise a restart can replay an already processed
                    // signal into a second account.
                    if(!String.IsNullOrWhiteSpace(draft.SeenSignalDay))
                        draft.SeenSignalIds.Clear();
                    draft.SeenSignalDay=day;
                    changed=true;
                }
                if (changed) Commit(draft);
            }
        }

        // One-time recovery of historical, previously filled SIM reservations.
        // We can verify broker-flat TODAY, but NT8 does NOT expose prior
        // session executions. Never infer trade P&L, a verified close, or
        // an earned payout from today's account cash.
        public int RecoverPriorDayFlatSim(IEnumerable<LocalSimulationSnapshot> evidence,
            string currentDay, DateTime nowUtc)
        {
            return RecoverVerifiedFlatSim(evidence,currentDay,nowUtc,false);
        }

        // Explicit operator-reviewed recovery for a same-day shutdown whose
        // flatten confirmations were lost. NEVER invoked by the watchdog.
        public int RecoverReviewedFlatSim(IEnumerable<LocalSimulationSnapshot> evidence,
            string currentDay, DateTime nowUtc)
        {
            return RecoverVerifiedFlatSim(evidence,currentDay,nowUtc,true);
        }

        private int RecoverVerifiedFlatSim(IEnumerable<LocalSimulationSnapshot> evidence,
            string currentDay, DateTime nowUtc, bool allowSameDay)
        {
            if (evidence == null || String.IsNullOrWhiteSpace(currentDay)
                || nowUtc.Kind != DateTimeKind.Utc)
                throw new ArgumentException("Verified local SIM evidence required");
            lock (sync)
            {
                if (state.Mode != ExecutionMode.Simulation || runtimeArmed)
                    throw new InvalidOperationException(
                        "Stop SIM routing before historical recovery");
                var outstanding = state.Reservations.Where(r =>
                    r.State != ReservationState.Completed &&
                    r.State != ReservationState.Cancelled &&
                    r.State != ReservationState.RecoveredFlat).ToArray();
                if (outstanding.Length == 0) return 0;
                if (outstanding.Any(r => r.State != ReservationState.Uncertain
                    || String.IsNullOrWhiteSpace(r.TradingDay)
                    || String.CompareOrdinal(r.TradingDay,currentDay) > 0
                    || (!allowSameDay &&
                        String.CompareOrdinal(r.TradingDay,currentDay) == 0)))
                    throw new InvalidOperationException(
                        "An active or current-day trade needs broker reconciliation; "
                        + "historical recovery is not allowed");
                var snapshots = evidence.ToDictionary(x => x.AccountId,
                    StringComparer.Ordinal);
                foreach (var group in outstanding.GroupBy(r => r.AccountId))
                {
                    if (group.Count() != 1)
                        throw new InvalidOperationException(
                            "Multiple unresolved trades on one account; "
                            + "manual execution review is required");
                    AccountRecord a = state.Accounts.FirstOrDefault(x =>
                        x.Id == group.Key &&
                        x.Status != AccountStatus.Closed);
                    if (a == null || !snapshots.ContainsKey(a.BrokerAccountId))
                        throw new InvalidOperationException(
                            "Missing approved local SIM or broker snapshot");
                    LocalSimulationSnapshot snap = snapshots[a.BrokerAccountId];
                    if (!snap.LocalSimulatorVerified || !snap.Connected ||
                        !snap.Complete || snap.UnknownOrders != 0 ||
                        snap.Positions != 0 || snap.WorkingOrders != 0 ||
                        snap.Cash <= 0 || snap.Equity <= 0 ||
                        snap.AsOfUtc.Kind != DateTimeKind.Utc ||
                        snap.AsOfUtc > nowUtc.AddSeconds(15) ||
                        nowUtc.Subtract(snap.AsOfUtc).TotalSeconds > 30)
                        throw new InvalidOperationException(
                            "Cannot recover: a LOCAL SIM account is not "
                            + "freshly verified FLAT with zero working orders");
                    Reservation r = group.First();
                    EntryProtectionRecord e = state.ExecutionProtection
                        .FirstOrDefault(x => x.ReservationId == r.Id &&
                            x.AccountId == a.Id);
                    if (e == null || e.FilledContracts < 1)
                        throw new InvalidOperationException(
                            "Historical entry fill not proven; manual review required");
                }

                var draft = StateCodec.Copy(state);
                foreach (Reservation r in draft.Reservations.Where(r =>
                    outstanding.Any(o => o.Id == r.Id)))
                {
                    AccountRecord a = Find(draft,r.AccountId);
                    LocalSimulationSnapshot snap = snapshots[a.BrokerAccountId];
                    // This is recovery of a confirmed FLAT account, NOT
                    // verification of how a historical trade was closed.
                    r.State = ReservationState.RecoveredFlat;
                    bool sameDay = r.TradingDay == currentDay;
                    r.ReconciliationNote = (sameDay
                        ? "Operator-reviewed same-day SIM FLAT: "
                        : "Broker flat after day boundary: ")
                        + "trade-level P&L and OCO fills NOT verified.";
                    // Any unverified historical exit prevents simulated
                    // evaluation/payout milestones from counting unknown cash.
                    a.RecoveryPnlUnverified = true;
                    if (sameDay)
                    {
                        // An acknowledged flat position still consumes its
                        // original one-trade-per-day slot. Require an explicit
                        // subsequent account review before new routing.
                        a.Status = AccountStatus.Paused;
                        a.ManuallyEnabled = false;
                    }
                    a.ReservedWorstCaseLoss = Math.Max(0m,
                        a.ReservedWorstCaseLoss-r.CashRisk);
                    a.OpenPositions = 0;
                    a.WorkingOrders = 0;
                    a.OpenSide = TradeSide.Flat;
                    a.OpenSymbolGroup = "";
                    a.Balance = snap.Cash;
                    a.Equity = snap.Equity;
                    a.RealizedPnl = snap.Cash-a.InitialBalance+
                        a.ConfirmedBrokerWithdrawals-
                        a.ConfirmedNonTradingCashMovement;
                    a.UnrealizedPnl = 0m;
                    // Do NOT add to DayNetProfit, CompletedTrades,
                    // PayoutCycleProfit or performance results.
                    a.BrokerReconciled = false;
                    a.BrokerDataAuthoritative = false;
                    a.LastBrokerUpdateUtc = nowUtc;
                    EntryProtectionRecord e = draft.ExecutionProtection
                        .First(x => x.ReservationId == r.Id);
                    e.Lifecycle = EntryLifecycle.BrokerUnknown;
                    e.PositionFlatVerified = true;
                    e.BrokerOrdersTerminalVerified = false;
                    e.ReconciliationRequired = true;
                    e.LastEventUtc = nowUtc;
                    draft.SignalAudit.Add(new SignalAuditEntry
                    {
                        Id = "RECOVERY|" + r.Id,
                        Strategy = "SIM RECOVERY",
                        Instrument = e.Instrument,
                        Day = currentDay,
                        Direction = r.Direction.ToString(),
                        SignalUtc = nowUtc,
                        Result = "Recovered flat; historical P&L unverified"
                    });
                }
                Commit(draft);
                return outstanding.Length;
            }
        }

        // Reconcile *actual local simulator* cash, net liquidation and
        // exposures. This is NOT authoritative firm status for live trading.
        public void ReconcileLocalSim(LocalSimulationSnapshot snap)
        {
            if (snap == null || String.IsNullOrWhiteSpace(snap.AccountId)
                || snap.AsOfUtc.Kind != DateTimeKind.Utc
                || snap.AsOfUtc > DateTime.UtcNow.AddSeconds(15))
                throw new ArgumentException("Invalid local SIM snapshot");
            lock (sync)
            {
                if (state.Mode != ExecutionMode.Simulation)
                    throw new InvalidOperationException("Cannot reconcile live account as SIM");
                var draft = StateCodec.Copy(state);
                AccountRecord a = draft.Accounts.FirstOrDefault(
                    x => BrokerIdentity.Same(x.BrokerAccountId,
                        snap.AccountId)
                        && x.Status != AccountStatus.Closed);
                if (a == null) throw new InvalidOperationException("Unknown local SIM mapping");
                FirmProfile profile = AccountRules.ProfileFor(draft, a);
                bool valid = snap.LocalSimulatorVerified && snap.Connected
                    && snap.Complete && snap.UnknownOrders == 0
                    && snap.Cash > 0 && snap.Equity > 0
                    && profile != null
                    && snap.Positions >= 0 && snap.WorkingOrders >= 0
                    && (snap.Positions == 0 || (snap.Positions == 1
                        && snap.PositionSide != TradeSide.Flat
                        && !String.IsNullOrWhiteSpace(snap.PositionExposureGroup)));
                if (!valid)
                {
                    a.BrokerReconciled = false;
                    a.BrokerDataAuthoritative = false;
                    a.BrokerConnected = false;
                    runtimeArmed = false;
                    Commit(draft);
                    throw new InvalidOperationException(
                        "Local SIM disconnected, incomplete, or unknown position/order");
                }
                // Baseline only never-traded accounts at their actual SIM cash.
                // Do not reset the original P&L basis after trading or restart.
                bool newRegistration = a.LastBrokerUpdateUtc == default(DateTime)
                    && a.TodayTradeCount == 0 && a.TradingDays == 0
                    && !draft.Reservations.Any(r => r.AccountId == a.Id);
                if (newRegistration)
                {
                    a.InitialBalance = snap.Cash;
                    a.PeakEndOfDayBalance = snap.Cash;
                    a.PeakIntradayEquity = snap.Equity;
                    a.DrawdownFloor = snap.Cash - profile.MaxLoss;
                    a.LocalSimDayOpeningCash = snap.Cash;
                }
                if (a.PeakEndOfDayBalance <= 0)
                    a.PeakEndOfDayBalance = a.InitialBalance;
                if (a.DrawdownFloor <= 0)
                    a.DrawdownFloor = a.InitialBalance - profile.MaxLoss;
                if (a.TradingDay == "")
                    throw new InvalidOperationException("Begin SIM trading day before reconciliation");
                if (a.LastBrokerUpdateUtc == default(DateTime))
                    a.LocalSimDayOpeningCash = snap.Cash;
                // Both evaluation and funded accounts can receive cash
                // transfers, resets, fees or credits outside F1. Broker
                // CashValue alone cannot identify them. Quarantine BOTH
                // signs when flat and no entry/exit is unsettled; an active
                // trade is separately cross-checked against executions.
                bool noUnsettled = !draft.Reservations.Any(r=>
                    r.AccountId==a.Id &&
                    r.State!=ReservationState.Completed &&
                    r.State!=ReservationState.Cancelled &&
                    r.State!=ReservationState.RecoveredFlat);
                bool flat = snap.Positions==0 && snap.WorkingOrders==0;
                if (a.Status!=AccountStatus.Failed &&
                    a.Status!=AccountStatus.Closed &&
                    a.LastObservedLocalSimCash>0m &&
                    Math.Abs(snap.Cash-a.LastObservedLocalSimCash)>0.01m &&
                    noUnsettled && flat && !a.WithdrawalReviewRequired)
                {
                    a.WithdrawalReviewRequired=true;
                    a.WithdrawalCashBefore=a.LastObservedLocalSimCash;
                    a.WithdrawalCashAfter=snap.Cash;
                    a.WithdrawalDetectedUtc=snap.AsOfUtc;
                    a.WithdrawalDetectedDay=a.TradingDay;
                    a.StatusBeforeWithdrawalReview=a.Status;
                    a.WithdrawalReviewNote="Unexplained flat-account broker "
                        +"CASH MOVEMENT (credit, debit, payout or fee). "
                        +"Verify the provider transaction outside F1, then "
                        +"choose Reconcile Adjustment or Reconcile Withdrawal "
                        +"for an eligible funded payout. Do not classify "
                        +"unknown cash as trading P&L.";
                    a.Status=AccountStatus.Paused;
                    a.ManuallyEnabled=false;
                }
                if (a.WithdrawalReviewRequired)
                {
                    // A second account movement invalidates any old approval
                    // amount; the user must confirm the LATEST broker cash.
                    a.WithdrawalCashAfter=snap.Cash;
                    a.BrokerReconciled=false;
                }
                a.LastObservedLocalSimCash=snap.Cash;
                a.Balance = snap.Cash;
                a.Equity = snap.Equity;
                // Only previously REVIEWED broker withdrawals offset cash
                // when calculating trading performance.
                if (!a.WithdrawalReviewRequired)
                    a.RealizedPnl=snap.Cash-a.InitialBalance+
                        a.ConfirmedBrokerWithdrawals-
                        a.ConfirmedNonTradingCashMovement;
                a.UnrealizedPnl = snap.Equity - snap.Cash;
                a.PeakIntradayEquity = Math.Max(a.PeakIntradayEquity, snap.Equity);
                if (profile.Drawdown == DrawdownKind.IntradayTrailing)
                    a.DrawdownFloor = Math.Max(a.DrawdownFloor,
                        Math.Min(a.InitialBalance + profile.LockedFloorOffset,
                            a.PeakIntradayEquity - profile.MaxLoss));
                if (!a.WithdrawalReviewRequired)
                    a.DailyPnl = snap.Equity - a.LocalSimDayOpeningCash;
                a.OpenPositions = snap.Positions;
                a.WorkingOrders = snap.WorkingOrders;
                a.OpenSide = snap.PositionSide;
                a.OpenSymbolGroup = snap.PositionExposureGroup;
                int baseMicro = a.Stage == AccountStage.Evaluation
                    ? profile.EvaluationMaxMicro : AccountRules
                        .FundedTierForCompletedDay(profile,0m);
                // Do not reset a funded tier on each read-only snapshot.
                // The tier changes ONLY in FinalizePreviousDay below.
                if (a.FrozenScalingMicroContracts <= 0)
                    a.FrozenScalingMicroContracts = baseMicro;
                a.BrokerPermittedMicroContracts =
                    a.FrozenScalingMicroContracts;
                // Isolate the verified-FLAT reviewing account, NOT every
                // other healthy account in the portfolio. Global hedging
                // still fails closed if any unknown reservation appears.
                a.WatchdogIsolated=a.WithdrawalReviewRequired ||
                    a.PostWithdrawalRiskReviewRequired;
                a.BrokerConnected = true;
                a.BrokerDataAuthoritative = true;
                a.BrokerReconciled = !a.WithdrawalReviewRequired &&
                    !a.PostWithdrawalRiskReviewRequired;
                a.LastBrokerUpdateUtc = snap.AsOfUtc;
                a.PermissionsConfirmed = true; // ONLY local SIM, never live
                a.RuleSettingsConfirmed = true; // virtual firm model
                a.DailyLossLimitSettingConfirmed = true;
                a.TradingHoursConfirmed = true;
                a.NewsPermissionConfirmed = true; // SIM TEST ignores news
                if (a.WithdrawalReviewRequired ||
                    a.PostWithdrawalRiskReviewRequired)
                {
                    // Keep actual broker equity for sizing/risk display, but
                    // do not classify an unexplained cash reduction as a
                    // FAILED trade, or permit new entries.
                    a.Status=AccountStatus.Paused;
                    a.ManuallyEnabled=false;
                    a.BrokerReconciled=false;
                }
                else if (a.Equity <= a.DrawdownFloor)
                {
                    a.Status=AccountStatus.Failed;
                    a.ManuallyEnabled=false;
                    if(!flat || !noUnsettled)
                    {
                        // A failed account with exposure is a GLOBAL
                        // safety hazard. Do not let auto-run rearm it.
                        runtimeArmed=false;
                        draft.GlobalKill=true;
                        if(String.IsNullOrWhiteSpace(draft.LastStopReason))
                        {
                            draft.LastStopReason="HARD STOP: funded/eval "
                                +"drawdown breached with unresolved "
                                +"SIM broker orders or position on "+
                                a.BrokerAccountId;
                            draft.LastStopUtc=snap.AsOfUtc;
                        }
                    }
                    else
                    {
                        // A verified-flat FAILED account is removed from
                        // rotation; it must NOT unnecessarily stop the
                        // other healthy managed SIM accounts.
                        a.WatchdogIsolated=true;
                    }
                }
                else if (snap.Positions == 0 && snap.WorkingOrders == 0 &&
                    !draft.Reservations.Any(r => r.AccountId == a.Id &&
                        r.State != ReservationState.Completed &&
                        r.State != ReservationState.Cancelled &&
                        r.State != ReservationState.RecoveredFlat))
                {
                    a.TodayCompletedTrades = Math.Max(a.TodayCompletedTrades,
                        draft.Reservations.Count(r =>
                            r.AccountId == a.Id &&
                            r.TradingDay == a.TradingDay &&
                            r.State == ReservationState.Completed));
                    PauseVerifiedLocalSimMilestones(a, profile, snap.AsOfUtc);
                }
                Commit(draft);
            }
        }

        // A user may explicitly test UNVERIFIED reference firm economics
        // only on a connected NinjaTrader local simulator. Actual broker
        // routing remains absent. Consent does NOT mark profile reviewed.
        public void ConsentLocalSimReferenceTest(string accountId)
        {
            lock(sync)
            {
                if (state.Mode != ExecutionMode.Simulation)
                    throw new InvalidOperationException("Local SIM only");
                var draft=StateCodec.Copy(state);
                AccountRecord a=Find(draft,accountId);
                FirmProfile p=AccountRules.ProfileFor(draft,a);
                if(p==null || p.AccountSize<1000 || p.MaxLoss<=0 ||
                    p.EvaluationMaxMicro<=0 ||
                    a.Status==AccountStatus.Closed ||
                    a.Status==AccountStatus.Failed)
                    throw new InvalidOperationException(
                        "Reference account rules incomplete; cannot test");
                if(draft.Reservations.Any(r=>r.AccountId==a.Id &&
                    r.State!=ReservationState.Completed &&
                    r.State!=ReservationState.Cancelled &&
                    r.State!=ReservationState.RecoveredFlat))
                    throw new InvalidOperationException(
                        "Existing unresolved reservation must be reconciled");
                a.LocalSimAssumptionsAccepted=true;
                Commit(draft);
            }
        }

        public void ApproveLocalSimAccount(string accountId, bool approved)
        {
            lock (sync)
            {
                if (state.Mode != ExecutionMode.Simulation)
                    throw new InvalidOperationException("Local simulation only");
                var draft = StateCodec.Copy(state);
                AccountRecord a = Find(draft, accountId);
                if (approved && (a.WithdrawalReviewRequired ||
                    a.PostWithdrawalRiskReviewRequired ||
                    !a.BrokerReconciled || !a.BrokerDataAuthoritative
                    || a.Equity<=a.DrawdownFloor ||
                    a.OpenPositions != 0 || a.WorkingOrders != 0
                    || a.Status == AccountStatus.Closed || a.Status == AccountStatus.Failed
                    || a.Status == AccountStatus.PassedReview
                    || a.Status == AccountStatus.PayoutReview
                    || (a.Stage == AccountStage.Evaluation &&
                        AccountRules.CanPassEvaluation(a,
                            AccountRules.ProfileFor(draft, a), true))))
                    throw new InvalidOperationException(
                        "Cannot resume failed/passed/payout-ready SIM; milestone review required");
                a.LocalSimApproved = approved;
                a.Status = approved ? AccountStatus.Active : AccountStatus.Paused;
                a.ManuallyEnabled = approved;
                if (!approved) runtimeArmed = false;
                Commit(draft);
            }
        }

        // Settles from broker-reported local SIM cash AFTER entry, exit and
        // all OCO orders are verified terminal. Never a synthetic win guess.
        public void CompleteVerifiedLocalSimTrade(string reservationId,
            decimal netCashPnl, decimal verifiedCash, DateTime nowUtc)
        {
            if (nowUtc.Kind != DateTimeKind.Utc || verifiedCash <= 0)
                throw new ArgumentException("Valid broker cash/UTC required");
            lock (sync)
            {
                if (state.Mode != ExecutionMode.Simulation)
                    throw new InvalidOperationException("No live settlement");
                var draft = StateCodec.Copy(state);
                Reservation r = draft.Reservations.FirstOrDefault(
                    x => x.Id == reservationId);
                if (r == null || r.State == ReservationState.Completed ||
                    r.State == ReservationState.Cancelled ||
                    r.State == ReservationState.RecoveredFlat)
                    throw new InvalidOperationException("Duplicate/missing SIM settlement");
                EntryProtectionRecord entry = draft.ExecutionProtection.FirstOrDefault(
                    x => x.ReservationId == reservationId);
                if (entry == null || entry.Lifecycle != EntryLifecycle.ClosedVerified
                    || !entry.PositionFlatVerified || !entry.BrokerOrdersTerminalVerified)
                    throw new InvalidOperationException(
                        "Broker flat position and terminal brackets not verified");
                AccountRecord a = Find(draft, r.AccountId);
                a.ReservedWorstCaseLoss = Math.Max(0m, a.ReservedWorstCaseLoss-r.CashRisk);
                a.OpenPositions = 0;
                a.WorkingOrders = 0;
                a.OpenSide = TradeSide.Flat;
                a.OpenSymbolGroup = "";
                a.Balance = verifiedCash;
                a.Equity = verifiedCash;
                a.LastObservedLocalSimCash = verifiedCash;
                a.RealizedPnl = verifiedCash-a.InitialBalance+
                    a.ConfirmedBrokerWithdrawals-
                    a.ConfirmedNonTradingCashMovement;
                a.UnrealizedPnl = 0m;
                a.DailyPnl = verifiedCash-a.LocalSimDayOpeningCash;
                a.DayNetProfit += netCashPnl;
                a.TodayCompletedTrades++;
                FirmProfile profile=AccountRules.ProfileFor(draft,a);
                if (a.Stage == AccountStage.Funded &&
                    profile!=null)
                {
                    a.PayoutCycleProfit += netCashPnl;
                    a.WithdrawableProfit = Math.Max(0m, a.PayoutCycleProfit);
                }
                // Reference-only funded SIMs track actual broker cash,
                // but never invent official withdrawable/payout profit.
                if (a.Equity <= a.DrawdownFloor)
                {
                    a.Status = AccountStatus.Failed;
                    a.ManuallyEnabled = false;
                    runtimeArmed = false;
                }
                r.State = ReservationState.Completed;
                r.VerifiedLocalSimPnl = true;
                r.VerifiedLocalSimNetPnl = netCashPnl;
                r.VerifiedCloseUtc = nowUtc;
                draft.CompletedTrades++;
                // Broker cash + flat position + terminal OCO were already
                // verified. Do not wait until tomorrow to pause a SIM that
                // now satisfies target, trading days AND consistency.
                if (profile != null)
                    PauseVerifiedLocalSimMilestones(a, profile, nowUtc);
                Commit(draft);
            }
        }

        public void ConfirmSimulatedAccount(string accountId, DateTime nowUtc)
        {
            lock (sync)
            {
                if (state.Mode != ExecutionMode.Simulation)
                    throw new InvalidOperationException("Simulation only");
                var draft = StateCodec.Copy(state);
                AccountRecord a = Find(draft, accountId);
                a.PermissionsConfirmed = true;
                a.RuleSettingsConfirmed = true;
                a.NewsPermissionConfirmed = true;
                a.TradingHoursConfirmed = true;
                a.DailyLossLimitSettingConfirmed = true;
                a.BrokerConnected = true;
                a.BrokerReconciled = true;
                a.BrokerDataAuthoritative = true;
                a.LastBrokerUpdateUtc = nowUtc;
                Commit(draft);
            }
        }

        public void SetManualPause(string accountId, bool paused)
        {
            lock (sync)
            {
                var draft = StateCodec.Copy(state);
                AccountRecord a = Find(draft, accountId);
                if (!paused && (a.WithdrawalReviewRequired ||
                    a.PostWithdrawalRiskReviewRequired ||
                    a.Status == AccountStatus.Failed ||
                    a.Status == AccountStatus.Closed ||
                    a.Status == AccountStatus.PassedReview ||
                    a.Status == AccountStatus.PayoutReview))
                    throw new InvalidOperationException("Account needs lifecycle review");
                a.Status = paused ? AccountStatus.Paused : AccountStatus.Active;
                a.ManuallyEnabled = !paused;
                Commit(draft);
            }
        }

        public void SetAutoRunRequested(bool requested)
        {
            lock (sync)
            {
                if (state.AutoRunRequested == requested) return;
                var draft = StateCodec.Copy(state);
                draft.AutoRunRequested = requested;
                Commit(draft);
            }
        }

        // Isolate only a previously flat LOCAL SIM with zero manager exposure.
        // Never suppress unknown live positions, working orders, or reservations.
        public bool IsolateFlatLocalSim(string accountId)
        {
            lock (sync)
            {
                if (state.Mode != ExecutionMode.Simulation) return false;
                AccountRecord existing = state.Accounts.FirstOrDefault(record => record.Id == accountId);
                if (existing == null || !existing.LocalSimApproved ||
                    existing.LastBrokerUpdateUtc == default(DateTime) ||
                    existing.OpenPositions != 0 || existing.WorkingOrders != 0 ||
                    existing.ReservedWorstCaseLoss != 0 ||
                    state.Reservations.Any(z => z.AccountId == accountId &&
                        z.State != ReservationState.Completed &&
                        z.State != ReservationState.Cancelled &&
                        z.State != ReservationState.RecoveredFlat)) return false;
                if (existing.WatchdogIsolated && !existing.BrokerReconciled) return true;
                var draft = StateCodec.Copy(state);
                AccountRecord a = Find(draft, accountId);
                a.WatchdogIsolated = true;
                a.BrokerConnected = false;
                a.BrokerReconciled = false;
                a.BrokerDataAuthoritative = false;
                Commit(draft);
                return true;
            }
        }

        public void MarkRoutineSessionClose(string reservationId)
        {
            lock (sync)
            {
                var draft = StateCodec.Copy(state);
                Reservation reservation = draft.Reservations.FirstOrDefault(r => r.Id == reservationId);
                if (reservation == null || reservation.State == ReservationState.Completed ||
                    reservation.State == ReservationState.Cancelled ||
                    reservation.State == ReservationState.RecoveredFlat)
                    throw new InvalidOperationException("No active SIM reservation for routine closure");
                reservation.RoutineSessionClose = true;
                Commit(draft);
            }
        }

        public void RevokeRoutineSessionClose(string reservationId)
        {
            lock (sync)
            {
                var draft = StateCodec.Copy(state);
                Reservation r = draft.Reservations.FirstOrDefault(x => x.Id == reservationId);
                if (r == null || !r.RoutineSessionClose) return;
                r.RoutineSessionClose = false;
                Commit(draft);
            }
        }

        public void SetGlobalKill(bool engaged, string reason = null)
        {
            lock (sync)
            {
                var draft = StateCodec.Copy(state);
                // Retain the ORIGINAL cause of a hard stop rather than a
                // follow-up flatten/order callback masking the real issue.
                if (engaged && !draft.GlobalKill)
                {
                    draft.LastStopReason = String.IsNullOrWhiteSpace(reason)
                        ? "Unspecified hard stop — inspect Strategy / Broker"
                        : reason.Trim();
                    draft.LastStopUtc = DateTime.UtcNow;
                }
                draft.GlobalKill = engaged;
                if (engaged) draft.AutoRunRequested = false; // hard stop must not self-reset
                Commit(draft);
                if (engaged) runtimeArmed = false;
            }
        }

        public void ConfigureSimulationBankroll(decimal amount)
        {
            if (amount < 0) throw new ArgumentException("Bankroll cannot be negative");
            lock (sync)
            {
                if (state.Mode != ExecutionMode.Simulation ||
                    state.Accounts.Count != 0 || state.TotalEvaluationFees != 0 ||
                    state.TotalPayoutsNet != 0 || state.Reservations.Count != 0)
                    throw new InvalidOperationException(
                        "Initial bankroll can only be set before simulation activity");
                var draft = StateCodec.Copy(state);
                draft.SimulationBankroll = amount;
                draft.Settings.InitialBankroll = amount;
                Commit(draft);
            }
        }

        public void UpdateSettings(EngineSettings settings)
        {
            if (settings == null || settings.TradesPerAccountPerDay < 1 ||
                settings.EvaluationRiskFraction <= 0 ||
                settings.EvaluationRiskFraction > 1 ||
                settings.FundedRiskFraction <= 0 ||
                settings.FundedRiskFraction > 1 ||
                settings.NearObjectiveProgress <= 0 ||
                settings.NearObjectiveProgress >= 1 ||
                settings.NearObjectiveFraction <= 0 ||
                settings.NearObjectiveFraction > 1 ||
                settings.StaleAfterSeconds < 1)
                throw new ArgumentException("Unsafe settings");
            lock (sync)
            {
                var draft = StateCodec.Copy(state);
                draft.Settings = settings;
                Commit(draft);
            }
        }

        public void UpdateRiskBands(RiskBands next)
        {
            if (next == null || next.AccountSize <= 0 ||
                next.RecoveryMinimum <= 0 || next.NormalMinimum < next.RecoveryMinimum ||
                next.EvaluationMax < 0 || next.FundedMax < 0 ||
                next.SafetyReserve < 0)
                throw new ArgumentException("Invalid risk band configuration");
            lock (sync)
            {
                var draft = StateCodec.Copy(state);
                RiskBands previous = draft.Bands.FirstOrDefault(
                    b => b.AccountSize == next.AccountSize);
                if (previous != null) draft.Bands.Remove(previous);
                draft.Bands.Add(next);
                Commit(draft);
            }
        }

        // Evidence of a HUMAN review of specific official rules, not
        // independent verification by the broker or authorization to trade
        // a live/evaluation account. Persists on the exact profile ID.
        public void RecordManualRuleReview(string profileId,
            RuleReviewEvidence evidence)
        {
            if (String.IsNullOrWhiteSpace(profileId) || evidence == null ||
                !evidence.Current(DateTime.UtcNow))
                throw new InvalidOperationException(
                    "Confirm the template details before recording your review");
            lock (sync)
            {
                var draft = StateCodec.Copy(state);
                FirmProfile profile = draft.Firms.FirstOrDefault(p =>
                    p.Id == profileId);
                if (profile == null)
                    throw new InvalidOperationException("Saved template not found");
                if (profile.EvaluationProfitTarget <= 0 ||
                    profile.MaxLoss <= 0 || profile.MaxLoss >= profile.AccountSize ||
                    profile.EvaluationMaxMicro <= 0 ||
                    profile.MaxFirmAccounts < profile.MaxFundedAccounts ||
                    profile.MinimumTradingDays < 0)
                    throw new InvalidOperationException(
                        "Template risk/size/account fields are incomplete");
                profile.RuleReview = evidence;
                Commit(draft);
            }
        }

        public void AddUnverifiedFirmProfile(FirmProfile profile)
        {
            if (profile == null || String.IsNullOrWhiteSpace(profile.Id)
                || String.IsNullOrWhiteSpace(profile.Firm)
                || profile.AccountSize <= 0
                || profile.MaxFirmAccounts < 1
                || profile.MaxFundedAccounts < 1
                || profile.MaxFundedAccounts > profile.MaxFirmAccounts
                || profile.MaxLoss <= 0 || profile.EvaluationProfitTarget <= 0)
                throw new ArgumentException("Incomplete firm profile; tracking registration refused");
            lock (sync)
            {
                var draft = StateCodec.Copy(state);
                if (draft.Firms.Any(x => x.Id == profile.Id))
                    throw new InvalidOperationException("Existing profile ID");
                profile.Reviewed = false;
                draft.Firms.Add(profile);
                Commit(draft);
            }
        }

        public void AddSyntheticFirm(FirmProfile profile)
        {
            if (profile == null || String.IsNullOrWhiteSpace(profile.Id))
                throw new ArgumentException("Profile ID required");
            lock (sync)
            {
                if (state.Mode != ExecutionMode.Simulation)
                    throw new InvalidOperationException("Synthetic profiles forbidden in live mode");
                var draft = StateCodec.Copy(state);
                if (draft.Firms.Any(x => x.Id == profile.Id))
                    throw new InvalidOperationException("Duplicate profile");
                if (!profile.Firm.StartsWith("SYNTHETIC-", StringComparison.Ordinal))
                    throw new InvalidOperationException("Synthetic firm name required");
                profile.Reviewed = true; // SIMULATION ONLY; not a real firm review
                draft.Firms.Add(profile);
                Commit(draft);
            }
        }

        public void BeginTradingDay(string day, DateTime nowUtc)
        {
            if (String.IsNullOrWhiteSpace(day))
                throw new ArgumentException("Trading day required");
            lock (sync)
            {
                if (state.Mode != ExecutionMode.Simulation)
                    throw new InvalidOperationException("Live broker calendar adapter missing");
                var draft = StateCodec.Copy(state);
                if(draft.SeenSignalDay!=day)
                {
                    if(!String.IsNullOrWhiteSpace(draft.SeenSignalDay))
                        draft.SeenSignalIds.Clear();
                    draft.SeenSignalDay=day;
                }
                foreach (AccountRecord a in draft.Accounts)
                {
                    if (a.TradingDay == day)
                    {
                        a.LastBrokerUpdateUtc = nowUtc;
                        continue;
                    }
                    if (a.TradingDay != "")
                        FinalizePreviousDay(a, AccountRules.ProfileFor(draft, a), nowUtc);

                    a.TradingDay = day;
                    a.TodayTradeCount = 0;
                    a.TodayCompletedTrades = 0;
                    a.DayNetProfit = 0m;
                    a.DailyPnl = 0m;
                    a.LastBrokerUpdateUtc = nowUtc;
                    a.BrokerConnected = true;
                    a.BrokerReconciled = true;
                    a.BrokerDataAuthoritative = true;
                    if (a.Status == AccountStatus.Active &&
                        a.OpenPositions + a.WorkingOrders > 0)
                        a.Status = AccountStatus.Paused; // never carry unknown orders
                }
                Commit(draft);
            }
        }

        // SIM milestones are not real prop-firm confirmations. They exclude
        // these accounts from further rotation immediately after a VERIFIED
        // flat settlement, while leaving other accounts and feed active.
        private static void PauseVerifiedLocalSimMilestones(
            AccountRecord a, FirmProfile profile, DateTime occurredUtc)
        {
            if (a == null || profile == null ||
                a.Status == AccountStatus.Failed ||
                a.Status == AccountStatus.Closed ||
                a.Status == AccountStatus.PassedReview ||
                a.Status == AccountStatus.PayoutReview)
                return;
            if (a.Stage == AccountStage.Evaluation &&
                AccountRules.CanPassEvaluation(a, profile, true))
            {
                a.Status = AccountStatus.PassedReview;
                a.ManuallyEnabled = false;
                a.EverPassedEvaluation=true;
                // Pre-upgrade registrations have no reliable purchase
                // date. Keep their historical pass month UNDATED instead
                // of misreporting it as a new pass today.
                if (a.PassedUtc==default(DateTime) &&
                    a.RegisteredUtc!=default(DateTime))
                    a.PassedUtc=occurredUtc;
            }
            // Funded payout prerequisites are still checked at firm-day
            // finalization, never guessed from an intraday snapshot.
        }

        private static void FinalizePreviousDay(AccountRecord a, FirmProfile p,
            DateTime occurredUtc)
        {
            if (p == null) return;
            if (a.TodayCompletedTrades > 0)
            {
                a.TradingDays++;
                if (a.DayNetProfit > a.LargestProfitDay)
                    a.LargestProfitDay = a.DayNetProfit;
                if (a.DayNetProfit >= p.QualifyingDayProfit)
                {
                    a.QualifyingProfitableDays++;
                    if (a.Stage == AccountStage.Funded)
                        a.PayoutCycleQualifyingDays++;
                }
            }
            if (p.Drawdown == DrawdownKind.EndOfDayTrailing)
            {
                a.PeakEndOfDayBalance = Math.Max(a.PeakEndOfDayBalance, a.Balance);
                a.DrawdownFloor = Math.Max(a.DrawdownFloor,
                    Math.Min(a.InitialBalance + p.LockedFloorOffset,
                        a.PeakEndOfDayBalance - p.MaxLoss));
            }
            // Funded scaling uses PREVIOUS COMPLETED EOD profit only.
            if (a.Stage == AccountStage.Funded)
            {
                // Withdrawal cash is not trading profit. Funded sizing
                // restarts from the payout-cycle profit instead of lifetime
                // account cash (which falls when a payout is withdrawn).
                a.FrozenScalingMicroContracts =
                    AccountRules.FundedTierForCompletedDay(p,
                        Math.Max(0m,a.PayoutCycleProfit));
                // Synthetic broker mirror ONLY. A future LIVE adapter must
                // read the actual confirmed limit; never invent upgrades.
                a.BrokerPermittedMicroContracts = a.FrozenScalingMicroContracts;
            }

            // Check drawdown before progress. Do not promote or pay
            // automatically; put the account into manual review.
            if (Math.Min(a.Equity, a.Balance) <= a.DrawdownFloor)
            {
                a.Status = AccountStatus.Failed;
                a.ManuallyEnabled = false;
            }
            else if (a.Stage == AccountStage.Evaluation &&
                AccountRules.CanPassEvaluation(a, p))
            {
                a.Status = AccountStatus.PassedReview;
                a.ManuallyEnabled = false;
                a.EverPassedEvaluation=true;
                // Pre-upgrade registrations have no reliable purchase
                // date. Keep their historical pass month UNDATED instead
                // of misreporting it as a new pass today.
                if (a.PassedUtc==default(DateTime) &&
                    a.RegisteredUtc!=default(DateTime))
                    a.PassedUtc=occurredUtc;
            }
            else if (a.Stage == AccountStage.Funded &&
                AccountRules.CanRequestPayout(a, p))
            {
                a.Status = AccountStatus.PayoutReview;
                a.ManuallyEnabled = false;
            }
        }

        // Ledger for a FUTURE qualified execution gateway. Writing this
        // does not authorize order transmission or clear any reservation.
        public void PersistProtection(EntryProtectionRecord updated)
        {
            if (updated == null || String.IsNullOrWhiteSpace(updated.ReservationId))
                throw new ArgumentException("Protection record required");
            lock (sync)
            {
                var draft = StateCodec.Copy(state);
                if (draft.ExecutionProtection == null)
                    draft.ExecutionProtection = new List<EntryProtectionRecord>();
                if (!draft.Reservations.Any(x => x.Id == updated.ReservationId
                    && x.AccountId == updated.AccountId))
                    throw new InvalidOperationException("No matching persisted reservation");
                var old = draft.ExecutionProtection.FirstOrDefault(
                    x => x.ReservationId == updated.ReservationId);
                if (old != null)
                {
                    if (updated.LastEventUtc < old.LastEventUtc
                        || updated.FilledContracts < old.FilledContracts)
                        throw new InvalidOperationException(
                            "Out-of-order / regressed execution state refused");
                    draft.ExecutionProtection.Remove(old);
                }
                // Deep-copy through engine state persistence; caller cannot
                // mutate the durable state by retaining this object.
                draft.ExecutionProtection.Add(updated);
                Commit(draft);
            }
        }

        // Audit a real NinjaTrader signal without making any allocation.
        // Production routing must not be inferred from audit visibility.
        public void ObserveSignal(TradeSignal signal, string result)
        {
            if (signal == null || String.IsNullOrWhiteSpace(signal.Id))
                throw new ArgumentException("Signal ID required");
            lock (sync)
            {
                var draft = StateCodec.Copy(state);
                if (draft.SignalAudit == null)
                    draft.SignalAudit = new List<SignalAuditEntry>();
                if (draft.SignalAudit.Any(x => x.Id == signal.Id))
                    return; // repeated bar callbacks / restarts remain idempotent
                draft.SignalAudit.Add(new SignalAuditEntry
                {
                    Id = signal.Id,
                    Strategy = signal.StrategyId,
                    Instrument = signal.Instrument,
                    Day = signal.TradingDay,
                    Direction = signal.Direction.ToString(),
                    SignalUtc = signal.CreatedUtc,
                    StopPoints = signal.StopPoints,
                    TargetPoints = signal.TargetPoints,
                    Result = result ?? "UNROUTED"
                });
                // Bound persistent snapshot size during long-running VPS use.
                if (draft.SignalAudit.Count > 1000)
                    draft.SignalAudit.RemoveRange(0, draft.SignalAudit.Count - 1000);
                Commit(draft);
            }
        }

        public RouteDecision Route(TradeSignal signal)
        {
            return RouteInternal(signal, false);
        }

        public RouteDecision RouteApprovedLocalSim(TradeSignal signal)
        {
            // Additional hard filter: unapproved SIM mappings may never
            // receive market orders, even if manually marked active.
            return RouteInternal(signal, true);
        }

        private RouteDecision RouteInternal(TradeSignal signal, bool approvedLocalSimOnly)
        {
            if (signal == null || String.IsNullOrWhiteSpace(signal.Id))
                throw new ArgumentException("Unique signal ID required");
            lock (sync)
            {
                var result = new RouteDecision();
                if (!runtimeArmed)
                {
                    result.Reason = "Engine not armed after startup/restart";
                    return result;
                }
                var draft = StateCodec.Copy(state);
                if (draft.SeenSignalIds.Contains(signal.Id))
                {
                    result.Reason = "Duplicate signal ignored";
                    return result;
                }
                if(draft.SeenSignalIds.Count>=50000)
                {
                    result.Reason="Daily dedupe capacity reached; no "
                        +"further entries before safe day rollover";
                    return result;
                }
                if(String.IsNullOrWhiteSpace(draft.SeenSignalDay))
                    draft.SeenSignalDay=signal.TradingDay;
                draft.SeenSignalIds.Add(signal.Id);
                draft.ReceivedSignals++;
                if (signal.CreatedUtc.Kind != DateTimeKind.Utc)
                    result.Reason = "Signal timestamp must be UTC";
                else if (draft.GlobalKill)
                    result.Reason = "Emergency kill enabled";
                else if (!AccountRules.GloballySafe(draft, signal,
                    approvedLocalSimOnly))
                    result.Reason = "Cross-account hedge or unknown exposure";
                else
                {
                    List<Candidate> choices = draft.Accounts
                        .Where(a => !approvedLocalSimOnly || a.LocalSimApproved)
                        // Daily cap attaches to the underlying broker identity,
                        // not the lifecycle of a removable F1 UI row.
                        .Where(a => !draft.Reservations.Any(z=>
                            z.TradingDay==signal.TradingDay &&
                            draft.Accounts.Any(other=>other.Id==z.AccountId &&
                                other.Id!=a.Id &&
                                BrokerIdentity.Same(other.BrokerAccountId,
                                    a.BrokerAccountId))))
                        .Select(a => DynamicRisk.Evaluate(draft, a,
                            signal, signal.CreatedUtc))
                        .Where(x => x.Eligible && x.Queue != RiskQueue.Parked)
                        .OrderBy(x => x.Tier)
                        .ThenByDescending(x => x.Score)
                        .ThenBy(x => x.Account.LastAllocatedSequence)
                        .ThenBy(x => x.Account.Id, StringComparer.Ordinal)
                        .ToList();
                    if (choices.Count == 0)
                        result.Reason = "No eligible account at executable risk";
                    else
                    {
                        Candidate pick = choices[0];
                        string id = "r-" + (draft.Sequence + 1).ToString("D12");
                        var reservation = new Reservation
                        {
                            Id = id,
                            SignalId = signal.Id,
                            AccountId = pick.Account.Id,
                            TradingDay = signal.TradingDay,
                            ExposureGroup = signal.ExposureGroup,
                            Direction = signal.Direction,
                            State = ReservationState.Reserved,
                            ReservedUtc = signal.CreatedUtc,
                            Contracts = pick.Contracts,
                            CashRisk = pick.ExecutableRisk,
                            Budget = pick.Budget,
                            StopPoints = signal.StopPoints,
                            TargetPoints = signal.TargetPoints,
                            RoundTripCommissionPerContract =
                                signal.RoundTripCommissionPerContract
                        };
                        pick.Account.ReservedWorstCaseLoss += pick.ExecutableRisk;
                        pick.Account.TodayTradeCount++;
                        pick.Account.WorkingOrders++;
                        pick.Account.LastAllocatedSequence = draft.Sequence + 1;
                        pick.Account.StarvationTicks = 0;
                        foreach (Candidate other in choices.Skip(1))
                            other.Account.StarvationTicks++;
                        draft.Reservations.Add(reservation);
                        draft.AllocatedSignals++;
                        result.Accepted = true;
                        result.AccountId = reservation.AccountId;
                        result.ReservationId = reservation.Id;
                        result.Queue = pick.Queue;
                        result.Contracts = pick.Contracts;
                        result.RiskBudget = pick.Budget;
                        result.ExecutableRisk = pick.ExecutableRisk;
                        result.Tier = pick.Tier;
                        result.Reason = "Atomic account reservation committed";
                    }
                }
                Commit(draft); // dedupe/selection persists before any execution
                return result;
            }
        }

        public void SetReservationState(string reservationId,
            ReservationState nextState, string brokerOrderId)
        {
            lock (sync)
            {
                var draft = StateCodec.Copy(state);
                Reservation r = draft.Reservations.FirstOrDefault(x => x.Id == reservationId);
                if (r == null) throw new InvalidOperationException("Unknown reservation");
                if (r.State == ReservationState.Completed ||
                    r.State == ReservationState.Cancelled ||
                    r.State == ReservationState.RecoveredFlat)
                    throw new InvalidOperationException("Terminal reservation immutable");
                if (nextState == ReservationState.Completed ||
                    nextState == ReservationState.Cancelled ||
                    nextState == ReservationState.RecoveredFlat)
                    throw new InvalidOperationException("Terminal state requires verification API");
                r.State = nextState;
                if (brokerOrderId != null) r.BrokerOrderId = brokerOrderId;
                Commit(draft);
            }
        }

        // Simulation-only completion; never invoke on uncertain live fills.
        public void CompleteSyntheticTrade(string reservationId,
            decimal netPnl, DateTime nowUtc)
        {
            lock (sync)
            {
                if (state.Mode != ExecutionMode.Simulation)
                    throw new InvalidOperationException("Broker outcome cannot be fabricated");
                var draft = StateCodec.Copy(state);
                Reservation r = draft.Reservations.FirstOrDefault(x => x.Id == reservationId);
                if (r == null || r.State == ReservationState.Completed ||
                    r.State == ReservationState.Cancelled ||
                    r.State == ReservationState.RecoveredFlat)
                    throw new InvalidOperationException("Invalid/duplicate settlement");
                AccountRecord a = Find(draft, r.AccountId);
                a.ReservedWorstCaseLoss = Math.Max(0m,
                    a.ReservedWorstCaseLoss - r.CashRisk);
                a.WorkingOrders = Math.Max(0, a.WorkingOrders - 1);
                a.OpenPositions = 0;
                a.OpenSide = TradeSide.Flat;
                a.Balance += netPnl;
                a.Equity = a.Balance;
                a.RealizedPnl += netPnl;
                a.DailyPnl += netPnl;
                a.DayNetProfit += netPnl;
                a.TodayCompletedTrades++;
                if (a.Stage == AccountStage.Funded)
                {
                    a.PayoutCycleProfit += netPnl;
                    a.WithdrawableProfit = Math.Max(0m, a.PayoutCycleProfit);
                }
                a.PeakIntradayEquity = Math.Max(a.PeakIntradayEquity, a.Equity);
                FirmProfile profile = AccountRules.ProfileFor(draft, a);
                if (profile != null && profile.Drawdown == DrawdownKind.IntradayTrailing)
                    a.DrawdownFloor = Math.Max(a.DrawdownFloor,
                        Math.Min(a.InitialBalance + profile.LockedFloorOffset,
                            a.PeakIntradayEquity - profile.MaxLoss));
                if (a.Equity <= a.DrawdownFloor ||
                    (a.DailyLossLimit > 0 && a.DailyPnl <= -a.DailyLossLimit))
                {
                    a.Status = AccountStatus.Failed;
                    a.ManuallyEnabled = false;
                }
                a.LastBrokerUpdateUtc = nowUtc;
                r.State = ReservationState.Completed;
                draft.CompletedTrades++;
                Commit(draft);
            }
        }

        // A real evaluation→funded transition is a DIFFERENT broker
        // account. Never mutate the passed evaluation's identity or reuse
        // its consumed daily trade slot. This is LOCAL SIM only; no external
        // firm approval, account creation or funded entitlement is inferred.
        public string LinkPassedEvaluationToFundedSim(string passedId,
            LocalSimulationSnapshot fundedBroker, DateTime nowUtc)
        {
            if(fundedBroker==null || nowUtc.Kind!=DateTimeKind.Utc ||
                fundedBroker.AsOfUtc.Kind!=DateTimeKind.Utc ||
                (nowUtc-fundedBroker.AsOfUtc).TotalSeconds>10 ||
                fundedBroker.AsOfUtc>nowUtc.AddSeconds(5))
                throw new InvalidOperationException(
                    "Fresh verified funded LOCAL SIM broker snapshot required.");
            lock(sync)
            {
                if(state.Mode!=ExecutionMode.Simulation)
                    throw new InvalidOperationException(
                        "Live funded promotion is NOT connected.");
                var draft=StateCodec.Copy(state);
                AccountRecord source=Find(draft,passedId);
                FirmProfile p=AccountRules.ProfileFor(draft,source);
                if(source.Stage!=AccountStage.Evaluation ||
                    source.Status!=AccountStatus.PassedReview ||
                    p==null ||
                    source.OpenPositions!=0 || source.WorkingOrders!=0 ||
                    source.ReservedWorstCaseLoss!=0m ||
                    draft.Reservations.Any(z=>z.AccountId==passedId &&
                        z.State!=ReservationState.Completed &&
                        z.State!=ReservationState.Cancelled &&
                        z.State!=ReservationState.RecoveredFlat) ||
                    draft.Accounts.Any(a=>
                        a.OriginEvaluationAccountId==passedId))
                    throw new InvalidOperationException(
                        "A passed, flat, unlinked evaluation is required. "
                        +"Check previous funded links and broker orders.");
                if(!fundedBroker.LocalSimulatorVerified ||
                    !fundedBroker.Connected || !fundedBroker.Complete ||
                    fundedBroker.Positions!=0 || fundedBroker.WorkingOrders!=0 ||
                    fundedBroker.UnknownOrders!=0 || fundedBroker.Cash<=0m ||
                    fundedBroker.Equity<=0m ||
                    BrokerIdentity.Same(fundedBroker.AccountId,
                        source.BrokerAccountId) ||
                    draft.Accounts.Any(a=>BrokerIdentity.Same(a.BrokerAccountId,
                        fundedBroker.AccountId) &&
                        (a.Status!=AccountStatus.Closed ||
                         a.WithdrawalReviewRequired ||
                         a.PostWithdrawalRiskReviewRequired)))
                    throw new InvalidOperationException(
                        "Choose a DIFFERENT, untracked, flat Sim### account "
                        +"as the funded identity. The original passed "
                        +"evaluation must remain archived for ROI.");
                if(draft.Accounts.Count(a=>
                    a.Stage==AccountStage.Funded &&
                    a.Status!=AccountStatus.Closed &&
                    a.Status!=AccountStatus.Failed &&
                    draft.Firms.Any(fp=>fp.Id==a.ProfileId &&
                        fp.Firm==p.Firm))>=p.MaxFundedAccounts)
                    throw new InvalidOperationException(
                        "Funded firm capacity reached.");
                if(draft.Accounts.Count(a=>
                    a.Status!=AccountStatus.Closed &&
                    a.Status!=AccountStatus.Failed &&
                    draft.Firms.Any(fp=>fp.Id==a.ProfileId &&
                        fp.Firm==p.Firm))>=p.MaxFirmAccounts)
                    throw new InvalidOperationException(
                        "Firm total account capacity reached.");
                source.EverPassedEvaluation=true; // legacy passed SIM
                var aNew=new AccountRecord {
                    Id="FUNDED-"+Guid.NewGuid().ToString("N"),
                    BrokerAccountId=fundedBroker.AccountId,
                    ProfileId=source.ProfileId,
                    OriginEvaluationAccountId=source.Id,
                    Stage=AccountStage.Funded,
                    Status=AccountStatus.Paused,
                    RegisteredUtc=nowUtc,
                    InitialBalance=fundedBroker.Cash,
                    Balance=fundedBroker.Cash,
                    Equity=fundedBroker.Equity,
                    LastObservedLocalSimCash=fundedBroker.Cash,
                    LocalSimDayOpeningCash=fundedBroker.Cash,
                    DrawdownFloor=fundedBroker.Cash-p.MaxLoss,
                    PeakIntradayEquity=fundedBroker.Equity,
                    PeakEndOfDayBalance=fundedBroker.Cash,
                    FrozenScalingMicroContracts=p.FundedStartingMicro,
                    BrokerPermittedMicroContracts=p.FundedStartingMicro,
                    LocalSimApproved=false,
                    LocalSimAssumptionsAccepted=false,
                    ManuallyEnabled=false,
                    TradingDay=""
                };
                draft.Accounts.Add(aNew);
                Commit(draft);
                return aNew.Id;
            }
        }

        public void PromotePassedEvaluation(string accountId, DateTime nowUtc)
        {
            lock (sync)
            {
                if (state.Mode != ExecutionMode.Simulation)
                    throw new InvalidOperationException("Manual broker confirmation required");
                var draft = StateCodec.Copy(state);
                AccountRecord a = Find(draft, accountId);
                FirmProfile p = AccountRules.ProfileFor(draft, a);
                if (a.Status != AccountStatus.PassedReview ||
                    p == null || !AccountRules.CanPassEvaluation(a, p))
                    throw new InvalidOperationException("Not a verified passed evaluation");
                if(a.LocalSimApproved)
                    throw new InvalidOperationException(
                        "Do not reset a real LOCAL SIM broker identity in "
                        +"place. Link a separate funded Sim### account through "
                        +"F1 Manager instead.");
                int funded = draft.Accounts.Count(x =>
                    x.Stage == AccountStage.Funded && x.Status != AccountStatus.Closed
                    && x.Status != AccountStatus.Failed
                    && draft.Firms.Any(fp => fp.Id == x.ProfileId && fp.Firm == p.Firm));
                if (funded >= p.MaxFundedAccounts)
                    throw new InvalidOperationException("Funded capacity exceeded");
                a.BeganAsEvaluation=true; // legacy approved evaluations
                a.EverPassedEvaluation=true; // already PassedReview
                a.Stage = AccountStage.Funded;
                a.Status = AccountStatus.Paused;
                a.ManuallyEnabled = false;
                a.Balance = a.InitialBalance;
                a.Equity = a.Balance;
                a.DrawdownFloor = a.InitialBalance - p.MaxLoss;
                a.PeakEndOfDayBalance = a.InitialBalance;
                a.PeakIntradayEquity = a.InitialBalance;
                a.RealizedPnl = 0m;
                a.UnrealizedPnl = 0m;
                a.TradingDays = 0;
                a.LargestProfitDay = 0m;
                a.PayoutCycleQualifyingDays = 0;
                a.PayoutCycleProfit = 0m;
                a.WithdrawableProfit = 0m;
                a.TodayTradeCount = 0;
                a.TodayCompletedTrades = 0;
                a.DayNetProfit = 0;
                a.DailyPnl = 0;
                a.BrokerReconciled = false; // new funded account identity
                a.LastObservedLocalSimCash=0m;
                a.ConfirmedBrokerWithdrawals=0m;
                a.ConfirmedNonTradingCashMovement=0m;
                a.WithdrawalReviewRequired=false;
                a.PostWithdrawalRiskReviewRequired=false;
                a.FrozenScalingMicroContracts = p.FundedStartingMicro;
                a.BrokerPermittedMicroContracts = p.FundedStartingMicro;
                a.LastBrokerUpdateUtc = nowUtc;
                draft.PassedEvaluations++;
                Commit(draft);
            }
        }

        public decimal RecordReviewedPayout(string accountId,
            decimal requested, DateTime nowUtc)
        {
            lock (sync)
            {
                if (state.Mode != ExecutionMode.Simulation)
                    throw new InvalidOperationException("No automated live payout requests");
                var draft = StateCodec.Copy(state);
                AccountRecord a = Find(draft, accountId);
                FirmProfile p = AccountRules.ProfileFor(draft, a);
                if (p == null || a.WithdrawalReviewRequired ||
                    a.PostWithdrawalRiskReviewRequired ||
                    a.Status != AccountStatus.PayoutReview ||
                    !AccountRules.CanRequestPayout(a, p) ||
                    requested < p.MinimumPayout ||
                    requested > AccountRules.AvailablePayout(a, p))
                    throw new InvalidOperationException("Payout not eligible");
                // A human-reviewed payout request is NOT broker evidence
                // that cash was withdrawn. Keep CashValue and NetLiquidation
                // authoritative until an observed withdrawal matches the
                // ledger, otherwise an overnight rollover can falsely
                // classify the hypothetical cash deduction as a loss.
                a.WithdrawnTotal += requested;
                a.CompletedPayouts++;
                a.PayoutCycleProfit = 0m;
                a.WithdrawableProfit = 0m;
                a.PayoutCycleQualifyingDays = 0;
                // Never lower an already-higher trailing floor simply
                // because a payout was reviewed. A real firm's post-payout
                // floor still requires separate verification.
                a.DrawdownFloor = Math.Max(a.DrawdownFloor,
                    a.InitialBalance + p.LockedFloorOffset);
                a.FrozenScalingMicroContracts = p.FundedStartingMicro;
                a.BrokerPermittedMicroContracts = p.FundedStartingMicro;
                a.Status = AccountStatus.Paused;
                a.ManuallyEnabled = false;
                a.BrokerReconciled = false; // withdrawal changes account rules
                a.LastBrokerUpdateUtc = nowUtc;
                decimal net = requested * p.TraderSplit;
                if (draft.SimPayoutLedger==null)
                    draft.SimPayoutLedger=new List<SimPayoutLedgerEntry>();
                draft.SimPayoutLedger.Add(new SimPayoutLedgerEntry {
                    AccountId=a.Id, RecordedUtc=nowUtc,
                    GrossAmount=requested,NetAmount=net,
                    BrokerCashBefore=a.LastObservedLocalSimCash>0m ?
                        a.LastObservedLocalSimCash : 0m
                });
                draft.TotalPayoutsNet += net;
                draft.SimulationBankroll += net;
                draft.CompletedPayoutCycles++;
                Commit(draft);
                return net;
            }
        }

        // Explicit operator confirmation against a fresh LOCAL SIM broker
        // snapshot. There is no authenticated cash-withdrawal transaction API
        // in NinjaTrader's generic account CashValue field. Never auto-credit
        // an unexplained decrease, and never use a user-entered guessed P&L.
        public decimal ConfirmObservedSimWithdrawal(string accountId,
            LocalSimulationSnapshot broker, DateTime nowUtc)
        {
            if (broker==null || nowUtc.Kind!=DateTimeKind.Utc ||
                broker.AsOfUtc.Kind!=DateTimeKind.Utc ||
                broker.AsOfUtc>nowUtc.AddSeconds(5) ||
                (nowUtc-broker.AsOfUtc).TotalSeconds>10)
                throw new InvalidOperationException(
                    "Fresh UTC broker evidence required. Reconnect NinjaTrader "
                    +"and retry with no working positions or orders.");
            lock(sync)
            {
                if(state.Mode!=ExecutionMode.Simulation)
                    throw new InvalidOperationException(
                        "Withdrawal reconciliation is LOCAL SIM only. "
                        +"No live payout routing is connected.");
                var draft=StateCodec.Copy(state);
                AccountRecord a=Find(draft,accountId);
                FirmProfile p=AccountRules.ProfileFor(draft,a);
                if (a.Stage!=AccountStage.Funded || p==null ||
                    !a.WithdrawalReviewRequired ||
                    a.Status!=AccountStatus.Paused ||
                    !BrokerIdentity.Same(broker.AccountId,
                        a.BrokerAccountId) ||
                    !broker.LocalSimulatorVerified || !broker.Connected ||
                    !broker.Complete || broker.UnknownOrders!=0 ||
                    broker.Positions!=0 || broker.WorkingOrders!=0 ||
                    broker.Cash!=a.WithdrawalCashAfter ||
                    a.Balance!=broker.Cash || broker.Equity<=0m ||
                    draft.Reservations.Any(r=>r.AccountId==a.Id &&
                        r.State!=ReservationState.Completed &&
                        r.State!=ReservationState.Cancelled &&
                        r.State!=ReservationState.RecoveredFlat))
                    throw new InvalidOperationException(
                        "Withdrawal evidence no longer matches this PAUSED "
                        +"funded LOCAL SIM account. Check broker Positions "
                        +"and Orders; refresh the account and retry.");
                decimal gross=a.WithdrawalCashBefore-broker.Cash;
                if(gross<=0m || gross>a.WithdrawalCashBefore)
                    throw new InvalidOperationException(
                        "No valid broker cash withdrawal to reconcile.");
                // Match a previously reviewed SIM payout by its EXACT
                // pre-withdrawal cash and gross. No guessing or double count.
                SimPayoutLedgerEntry recorded=(draft.SimPayoutLedger ??
                    new List<SimPayoutLedgerEntry>())
                    .LastOrDefault(e=>e.AccountId==a.Id &&
                        !e.BrokerWithdrawalConfirmed &&
                        e.BrokerCashBefore==a.WithdrawalCashBefore &&
                        e.GrossAmount==gross &&
                        e.RecordedUtc!=default(DateTime) &&
                        e.RecordedUtc<=nowUtc &&
                        (nowUtc-e.RecordedUtc).TotalDays<=45);
                bool priorPayout=recorded!=null;
                // The review latch intentionally makes normal payout
                // eligibility FALSE. Check the PRE-REVIEW snapshot without
                // clearing the real account's safety latch or trading state.
                AccountRecord preReview=StateCodec.CopyAccount(a);
                preReview.WithdrawalReviewRequired=false;
                preReview.PostWithdrawalRiskReviewRequired=false;
                preReview.Status=a.StatusBeforeWithdrawalReview;
                if (!priorPayout &&
                    (a.StatusBeforeWithdrawalReview!=
                        AccountStatus.PayoutReview ||
                     !AccountRules.CanRequestPayout(preReview,p) ||
                     gross<p.MinimumPayout ||
                     gross>AccountRules.AvailablePayout(preReview,p)))
                    throw new InvalidOperationException(
                        "Cash decrease is NOT matched to a reviewed payout "
                        +"or a qualifying payout-ready cycle. It could be a "
                        +"loss, fee or adjustment. Leave the account PAUSED "
                        +"and check the provider's withdrawal record.");
                if (!priorPayout)
                {
                    decimal net=gross*p.TraderSplit;
                    if(draft.SimPayoutLedger==null)
                        draft.SimPayoutLedger=
                            new List<SimPayoutLedgerEntry>();
                    recorded=new SimPayoutLedgerEntry {
                        AccountId=a.Id,RecordedUtc=nowUtc,
                        GrossAmount=gross,NetAmount=net,
                        BrokerCashBefore=a.WithdrawalCashBefore
                    };
                    draft.SimPayoutLedger.Add(recorded);
                    draft.TotalPayoutsNet+=net;
                    draft.SimulationBankroll+=net;
                    draft.CompletedPayoutCycles++;
                    a.WithdrawnTotal+=gross;
                    a.CompletedPayouts++;
                }
                recorded.BrokerWithdrawalConfirmed=true;
                recorded.BrokerWithdrawalConfirmedUtc=nowUtc;
                recorded.BrokerWithdrawalReviewReference=
                    "Operator reviewed exact broker CashValue reduction";
                a.ConfirmedBrokerWithdrawals+=gross;
                // Move the TODAY cash-opening baseline down by the payout.
                // Earnings are unchanged: the withdrawal is not a loss.
                if (a.WithdrawalDetectedDay==a.TradingDay)
                    a.LocalSimDayOpeningCash-=gross;
                a.RealizedPnl=broker.Cash-a.InitialBalance+
                    a.ConfirmedBrokerWithdrawals-
                    a.ConfirmedNonTradingCashMovement;
                a.DailyPnl=broker.Equity-a.LocalSimDayOpeningCash;
                a.PayoutCycleProfit=0m;
                a.WithdrawableProfit=0m;
                a.PayoutCycleQualifyingDays=0;
                // Retain the more conservative modeled trailing floor:
                // actual provider rules are not certified by this AddOn.
                a.DrawdownFloor=Math.Max(a.DrawdownFloor,
                    a.InitialBalance+p.LockedFloorOffset);
                a.FrozenScalingMicroContracts=p.FundedStartingMicro;
                a.BrokerPermittedMicroContracts=p.FundedStartingMicro;
                a.WithdrawalReviewRequired=false;
                a.PostWithdrawalRiskReviewRequired=
                    Math.Min(broker.Cash,broker.Equity)<=a.DrawdownFloor;
                a.WithdrawalReviewNote=a.PostWithdrawalRiskReviewRequired ?
                    "Withdrawal confirmed; broker equity at/below modeled "
                    +"drawdown floor. Remain PAUSED. Verify firm-specific "
                    +"post-payout risk rules before any trading." :
                    "Withdrawal confirmed from broker CashValue by operator; "
                    +"not trading P&L. Account remains paused for review.";
                a.Balance=broker.Cash;
                a.Equity=broker.Equity;
                a.UnrealizedPnl=broker.Equity-broker.Cash;
                a.LastObservedLocalSimCash=broker.Cash;
                a.BrokerConnected=true;
                a.BrokerDataAuthoritative=true;
                a.BrokerReconciled=
                    !a.PostWithdrawalRiskReviewRequired;
                a.WatchdogIsolated=a.PostWithdrawalRiskReviewRequired;
                a.LastBrokerUpdateUtc=broker.AsOfUtc;
                a.Status=AccountStatus.Paused;
                a.ManuallyEnabled=false;
                Commit(draft);
                return gross;
            }
        }

        // Explicitly label a non-payout cash credit/debit only after the
        // operator has checked its provider/source transaction. A generic
        // CashValue change can NEVER prove that classification by itself.
        // Preserve the economic broker balance and keep the account PAUSED.
        public decimal ConfirmNonTradingCashAdjustment(string accountId,
            LocalSimulationSnapshot broker, DateTime nowUtc)
        {
            if(broker==null || nowUtc.Kind!=DateTimeKind.Utc ||
                broker.AsOfUtc.Kind!=DateTimeKind.Utc ||
                broker.AsOfUtc>nowUtc.AddSeconds(5) ||
                (nowUtc-broker.AsOfUtc).TotalSeconds>10)
                throw new InvalidOperationException(
                    "Fresh broker cash and UTC clock required.");
            lock(sync)
            {
                if(state.Mode!=ExecutionMode.Simulation)
                    throw new InvalidOperationException(
                        "LOCAL SIM adjustment review only.");
                var draft=StateCodec.Copy(state);
                AccountRecord a=Find(draft,accountId);
                if(!a.WithdrawalReviewRequired ||
                    a.Status!=AccountStatus.Paused ||
                    !broker.LocalSimulatorVerified || !broker.Connected ||
                    !broker.Complete || broker.UnknownOrders!=0 ||
                    !BrokerIdentity.Same(broker.AccountId,
                        a.BrokerAccountId) ||
                    broker.Positions!=0 || broker.WorkingOrders!=0 ||
                    broker.Cash!=a.WithdrawalCashAfter ||
                    a.Balance!=broker.Cash || broker.Cash<=0m ||
                    draft.Reservations.Any(z=>z.AccountId==a.Id &&
                        z.State!=ReservationState.Completed &&
                        z.State!=ReservationState.Cancelled &&
                        z.State!=ReservationState.RecoveredFlat))
                    throw new InvalidOperationException(
                        "Cash evidence changed or account is not flat. "
                        +"Reconcile NinjaTrader and retry.");
                decimal delta=broker.Cash-a.WithdrawalCashBefore;
                if(delta==0m) throw new InvalidOperationException(
                    "No external cash adjustment remains.");
                a.ConfirmedNonTradingCashMovement+=delta;
                a.ReviewedNonTradingAdjustments++;
                if(a.WithdrawalDetectedDay==a.TradingDay)
                    a.LocalSimDayOpeningCash+=delta;
                a.Balance=broker.Cash;
                a.Equity=broker.Equity;
                a.LastObservedLocalSimCash=broker.Cash;
                a.RealizedPnl=broker.Cash-a.InitialBalance+
                    a.ConfirmedBrokerWithdrawals-
                    a.ConfirmedNonTradingCashMovement;
                a.DailyPnl=broker.Equity-a.LocalSimDayOpeningCash;
                a.UnrealizedPnl=broker.Equity-broker.Cash;
                a.WithdrawalReviewRequired=false;
                a.PostWithdrawalRiskReviewRequired=
                    Math.Min(broker.Cash,broker.Equity)<=a.DrawdownFloor;
                a.WithdrawalReviewNote=
                    "Non-trading broker cash movement manually classified "
                    +"without adding a payout or verified trade. "
                    +"Firm reset/fee rules still require external review.";
                a.LastBrokerUpdateUtc=broker.AsOfUtc;
                a.BrokerConnected=true;
                a.BrokerDataAuthoritative=true;
                a.BrokerReconciled=!a.PostWithdrawalRiskReviewRequired;
                a.WatchdogIsolated=a.PostWithdrawalRiskReviewRequired;
                a.ManuallyEnabled=false;
                a.Status=AccountStatus.Paused;
                Commit(draft);
                return delta;
            }
        }

        public void ResolvePostPayoutRiskReview(string accountId,
            LocalSimulationSnapshot broker,DateTime nowUtc)
        {
            if(broker==null || nowUtc.Kind!=DateTimeKind.Utc ||
                broker.AsOfUtc.Kind!=DateTimeKind.Utc ||
                broker.AsOfUtc>nowUtc.AddSeconds(5) ||
                (nowUtc-broker.AsOfUtc).TotalSeconds>10)
                throw new InvalidOperationException("Fresh UTC broker snapshot required.");
            lock(sync)
            {
                var draft=StateCodec.Copy(state);
                AccountRecord a=Find(draft,accountId);
                if(draft.Mode!=ExecutionMode.Simulation ||
                    a.Stage!=AccountStage.Funded ||
                    !a.PostWithdrawalRiskReviewRequired ||
                    a.WithdrawalReviewRequired ||
                    !BrokerIdentity.Same(broker.AccountId,
                        a.BrokerAccountId) ||
                    !broker.LocalSimulatorVerified || !broker.Connected ||
                    !broker.Complete || broker.Positions!=0 ||
                    broker.WorkingOrders!=0 || broker.UnknownOrders!=0 ||
                    broker.Cash!=a.Balance ||
                    Math.Min(broker.Cash,broker.Equity)<=a.DrawdownFloor)
                    throw new InvalidOperationException(
                        "Still at/below conservative drawdown floor or "
                        +"unverified broker state. Remain paused; "
                        +"a new funded account or provider review may be required.");
                a.PostWithdrawalRiskReviewRequired=false;
                a.WithdrawalReviewNote=
                    "Verified broker equity recovered ABOVE the unchanged "
                    +"model drawdown floor. Manual resume still required.";
                a.LastBrokerUpdateUtc=broker.AsOfUtc;
                a.BrokerReconciled=true;
                a.WatchdogIsolated=false;
                a.ManuallyEnabled=false;
                a.Status=AccountStatus.Paused;
                Commit(draft);
            }
        }

        public void RecordSyntheticEvaluationFee(decimal fee)
        {
            if (fee < 0) throw new ArgumentException("Negative fee");
            lock (sync)
            {
                if (state.Mode != ExecutionMode.Simulation)
                    throw new InvalidOperationException("Live purchasing prohibited");
                var draft = StateCodec.Copy(state);
                if (draft.SimulationBankroll < fee)
                    throw new InvalidOperationException("Insufficient simulation bankroll");
                draft.SimulationBankroll -= fee;
                draft.TotalEvaluationFees += fee;
                draft.EvaluationPurchases++;
                Commit(draft);
            }
        }

        // Guard against accidental re-use of an unconfirmed cancelled entry.
        public void ConfirmSyntheticCancellation(string reservationId)
        {
            lock (sync)
            {
                if (state.Mode != ExecutionMode.Simulation)
                    throw new InvalidOperationException("Simulated cancellations only");
                var draft = StateCodec.Copy(state);
                Reservation r = draft.Reservations.FirstOrDefault(x => x.Id == reservationId);
                if (r == null || r.State != ReservationState.Reserved)
                    throw new InvalidOperationException("Cancellation not provably unfilled");
                AccountRecord a = Find(draft, r.AccountId);
                a.WorkingOrders = Math.Max(0, a.WorkingOrders - 1);
                a.ReservedWorstCaseLoss = Math.Max(0m,
                    a.ReservedWorstCaseLoss - r.CashRisk);
                // Conservatively keep the per-day signal slot consumed.
                r.State = ReservationState.Cancelled;
                Commit(draft);
            }
        }

        public void MarkClosed(string accountId)
        {
            MarkClosedMany(new[] { accountId });
        }

        // Atomic archival: a passed/failed/payout-ready or still-active FLAT
        // account requires no artificial Pause operation. All accounts must
        // be safe before even one is archived. Preserve their trade/ROI audit.
        // The NT8 AddOn additionally requires fresh flat broker snapshots.
        public void MarkClosedMany(IEnumerable<string> accountIds)
        {
            if (accountIds == null)
                throw new ArgumentNullException("accountIds");
            string[] ids = accountIds.ToArray();
            if (ids.Length == 0 || ids.Any(String.IsNullOrWhiteSpace) ||
                ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
                throw new InvalidOperationException(
                    "Select one or more different accounts to remove.");
            lock (sync)
            {
                var draft = StateCodec.Copy(state);
                foreach (string id in ids)
                {
                    AccountRecord a = Find(draft,id);
                    if (a.Status == AccountStatus.Closed)
                        throw new InvalidOperationException(
                            a.BrokerAccountId + ": already removed.");
                    if (a.OpenPositions != 0 || a.WorkingOrders != 0 ||
                        a.ReservedWorstCaseLoss != 0m)
                        throw new InvalidOperationException(
                            a.BrokerAccountId + ": manager position, orders, or "
                            + "reserved risk still present. Keep protective orders "
                            + "intact until the broker confirms a flat exit.");
                    if (draft.Reservations.Any(r=>r.AccountId==a.Id &&
                        r.State!=ReservationState.Completed &&
                        r.State!=ReservationState.Cancelled &&
                        r.State!=ReservationState.RecoveredFlat))
                        throw new InvalidOperationException(
                            a.BrokerAccountId + ": unresolved trade reservation. "
                            + "Reconcile the SIM position and orders before removing.");
                }
                foreach (string id in ids)
                {
                    AccountRecord a=Find(draft,id);
                    a.ArchivedFromStatus=a.Status;
                    a.ArchivedStatusRecorded=true;
                    if (a.Status==AccountStatus.PassedReview)
                        a.EverPassedEvaluation=true;
                    a.Status=AccountStatus.Closed;
                    a.ManuallyEnabled=false;
                    a.LocalSimApproved=false;
                }
                Commit(draft);
            }
        }

        public void Dispose() { store.Dispose(); }
    }
}
