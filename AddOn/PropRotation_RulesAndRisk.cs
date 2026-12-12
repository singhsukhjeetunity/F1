// PropRotation/Core/RulesAndRisk.cs
using System;
using System.Linq;

namespace PropRotation.Core
{
    public sealed class Candidate
    {
        public AccountRecord Account;
        public FirmProfile Profile;
        public RiskQueue Queue;
        public int Contracts;
        public decimal Budget;
        public decimal ExecutableRisk;
        public decimal UnitRisk;
        public int Tier;
        public decimal Score;
        public string Rejection;
        public Candidate() { Rejection = ""; }
        public bool Eligible { get { return Rejection == ""; } }
    }

    // A live, read-only SIM financial *scenario*. No prop firm confirms
    // fees or payouts through NinjaTrader local SIM. Only explicitly recorded
    // reviewed payout events count as payout cash; passes are NOT revenue.
    public sealed class SimRoiReport
    {
        public int TrackedAccounts { get; set; }
        public int Evaluations { get; set; }
        public int PassedReviews { get; set; }
        public int Failed { get; set; }
        public int Funded { get; set; }
        public int PayoutReady { get; set; }
        public int PayoutCyclesRecorded { get; set; }
        public int VerifiedWins { get; set; }
        public int VerifiedLosses { get; set; }
        public int UnverifiedTrades { get; set; }
        public decimal VerifiedTradePnl { get; set; }
        public decimal AssumedEvaluationFees { get; set; }
        public decimal ReviewedSimPayoutsNet { get; set; }
        public decimal PotentialPayoutNet { get; set; }
        public decimal ScenarioNet { get; set; }
        public decimal? ScenarioRoi { get; set; }
    }

    public static class SimRoiCalculator
    {
        public static SimRoiReport FromState(EngineState state)
        {
            if (state == null) throw new ArgumentNullException("state");
            var accounts = state.Accounts.Where(a =>
                a.LocalSimApproved).ToArray();
            var verified = state.Reservations.Where(r =>
                r.VerifiedLocalSimPnl).ToArray();
            decimal assumedFee = state.Settings == null ? 0m :
                Math.Max(0m, state.Settings.SimulationEvalFee);
            decimal projected = 0m;
            foreach (AccountRecord a in accounts.Where(a =>
                a.Status == AccountStatus.PayoutReview &&
                !a.RecoveryPnlUnverified))
            {
                FirmProfile profile = AccountRules.ProfileFor(state, a);
                if (profile != null && AccountRules.CanRequestPayout(a, profile))
                    projected += AccountRules.AvailablePayout(a, profile) *
                        profile.TraderSplit;
            }
            var report = new SimRoiReport {
                TrackedAccounts = accounts.Length,
                Evaluations = accounts.Count(a =>
                    a.Stage == AccountStage.Evaluation),
                PassedReviews = accounts.Count(a =>
                    a.Status == AccountStatus.PassedReview),
                Failed = accounts.Count(a =>
                    a.Status == AccountStatus.Failed),
                Funded = accounts.Count(a =>
                    a.Stage == AccountStage.Funded),
                PayoutReady = accounts.Count(a =>
                    a.Status == AccountStatus.PayoutReview),
                PayoutCyclesRecorded = state.CompletedPayoutCycles,
                VerifiedWins = verified.Count(r =>
                    r.VerifiedLocalSimNetPnl > 0m),
                VerifiedLosses = verified.Count(r =>
                    r.VerifiedLocalSimNetPnl < 0m),
                UnverifiedTrades = state.Reservations.Count(r =>
                    r.State == ReservationState.RecoveredFlat ||
                    (r.State == ReservationState.Completed &&
                    !r.VerifiedLocalSimPnl)),
                VerifiedTradePnl = verified.Sum(r =>
                    r.VerifiedLocalSimNetPnl),
                AssumedEvaluationFees = accounts.Length * assumedFee,
                ReviewedSimPayoutsNet = state.TotalPayoutsNet,
                PotentialPayoutNet = projected
            };
            report.ScenarioNet = report.ReviewedSimPayoutsNet -
                report.AssumedEvaluationFees;
            report.ScenarioRoi = report.AssumedEvaluationFees > 0m
                ? (decimal?)(report.ScenarioNet /
                    report.AssumedEvaluationFees) : null;
            return report;
        }
    }

    public static class AccountRules
    {
        public static FirmProfile ProfileFor(EngineState state, AccountRecord account)
        {
            return state.Firms.FirstOrDefault(p => p.Id == account.ProfileId);
        }

        public static RiskBands RiskFor(EngineState state, AccountRecord account, FirmProfile profile)
        {
            return state.Bands.FirstOrDefault(p => p.AccountSize == profile.AccountSize);
        }

        // Broker-origin floor is authoritative for live use. The simulation
        // updates floor on its appropriate EOD or intraday schedule.
        public static decimal RemainingDrawdown(AccountRecord account)
        {
            decimal conservativeEquity = Math.Min(account.Equity, account.Balance);
            return Math.Max(0m, conservativeEquity - account.DrawdownFloor);
        }

        public static decimal EvalProfit(AccountRecord a)
        {
            return a.Balance - a.InitialBalance;
        }

        public static decimal EvaluationProgress(AccountRecord a, FirmProfile p)
        {
            return p.EvaluationProfitTarget <= 0 ? 0m
                : Math.Max(0m, EvalProfit(a) / p.EvaluationProfitTarget);
        }

        // A completed, verified, flat local SIM trade can be the last trade
        // of a qualifying day. Count its day exactly once while the calendar
        // rollover has not yet finalized it. Never count an open position.
        public static int EvaluationDayCount(AccountRecord a,
            bool includeCurrentCompletedDay)
        {
            return a.TradingDays +
                (includeCurrentCompletedDay && a.TodayCompletedTrades > 0 ? 1 : 0);
        }

        public static decimal ConsistencyRatio(AccountRecord a,
            bool includeCurrentCompletedDay = false)
        {
            decimal profit = EvalProfit(a);
            if (profit <= 0) return Decimal.MaxValue;
            decimal largest = Math.Max(0m, a.LargestProfitDay);
            if (includeCurrentCompletedDay && a.TodayCompletedTrades > 0)
                largest = Math.Max(largest, a.DayNetProfit);
            return largest / profit;
        }

        public static bool CanPassEvaluation(AccountRecord a, FirmProfile p,
            bool includeCurrentCompletedDay = false)
        {
            return p != null && a.Stage == AccountStage.Evaluation
                && !a.RecoveryPnlUnverified
                && EvalProfit(a) >= p.EvaluationProfitTarget
                && EvaluationDayCount(a, includeCurrentCompletedDay)
                    >= p.MinimumTradingDays
                && ConsistencyRatio(a, includeCurrentCompletedDay)
                    <= p.ConsistencyLimit
                && a.OpenPositions == 0 && a.WorkingOrders == 0;
        }

        public static decimal AvailablePayout(AccountRecord a, FirmProfile p)
        {
            if (a.Stage != AccountStage.Funded) return 0m;
            decimal halfProfit = Math.Max(0m, a.PayoutCycleProfit)
                * p.PayoutFraction;
            // If broker-reported withdrawable figure is lower, respect it.
            return Math.Max(0m, Math.Min(p.MaximumPayout,
                Math.Min(halfProfit, a.WithdrawableProfit)));
        }

        public static bool CanRequestPayout(AccountRecord a, FirmProfile p)
        {
            return a.Stage == AccountStage.Funded
                && !a.RecoveryPnlUnverified
                && a.PayoutCycleQualifyingDays >= p.ProfitableDaysForPayout
                && a.PayoutCycleProfit > 0
                && AvailablePayout(a, p) >= p.MinimumPayout
                && a.OpenPositions == 0 && a.WorkingOrders == 0;
        }

        // Funded scaling: use settled prior-session P&L, never current
        // intraday equity. Unknown tiers fail closed with zero contracts.
        public static int FundedTierForCompletedDay(FirmProfile p,
            decimal realizedProfit)
        {
            if (p == null) return 0;
            if (p.FundedScalingTiers != null &&
                p.FundedScalingTiers.Count > 0)
            {
                var tiers=p.FundedScalingTiers.OrderBy(t=>t.ProfitThreshold)
                    .ToArray();
                if (tiers[0].ProfitThreshold!=0m) return 0;
                int tierCap=0;
                foreach(FundedScalingTier tier in tiers)
                {
                    if(tier.MaxMicro<=0 || tier.ProfitThreshold<0)
                        return 0;
                    if(realizedProfit>=tier.ProfitThreshold)
                        tierCap=tier.MaxMicro;
                }
                return Math.Min(tierCap,Math.Max(0,p.EvaluationMaxMicro));
            }
            if (p.FundedStartingMicro <= 0)
                return 0;
            int cap = p.FundedStartingMicro;
            if (p.FundedMiddleMicro > 0 &&
                p.FundedMiddleIncreaseProfit > 0 &&
                realizedProfit >= p.FundedMiddleIncreaseProfit)
                cap = p.FundedMiddleMicro;
            if (p.FundedHigherMicro > 0 && p.FundedIncreaseProfit > 0 &&
                realizedProfit >= p.FundedIncreaseProfit)
                cap = p.FundedHigherMicro;
            return Math.Min(cap,Math.Max(0,p.EvaluationMaxMicro));
        }

        public static int MaxMicroContracts(AccountRecord a, FirmProfile p)
        {
            int permitted = a.Stage == AccountStage.Evaluation
                ? p.EvaluationMaxMicro : a.FrozenScalingMicroContracts;
            return Math.Max(0, Math.Min(permitted,
                a.BrokerPermittedMicroContracts));
        }

        public static string Check(EngineState state, AccountRecord a,
            FirmProfile p, TradeSignal signal, DateTime nowUtc)
        {
            if (state.GlobalKill) return "Global emergency stop";
            if (state.Mode == ExecutionMode.Live)
                return "Live routing is not implemented or authorized";
            if (p == null) return "Firm profile missing";
            // LOCAL SIM uses the saved user-configured template directly.
            // Live routing remains unavailable and cannot inherit SIM consent.
            if (a.Status != AccountStatus.Active || !a.ManuallyEnabled)
                return "Paused or inactive account";
            if (!a.PermissionsConfirmed || !a.RuleSettingsConfirmed
                || !a.DailyLossLimitSettingConfirmed || !a.TradingHoursConfirmed
                || !a.NewsPermissionConfirmed)
                return "Account rules unconfirmed";
            if (a.WatchdogIsolated) return "SIM temporarily isolated";
            if (!a.BrokerConnected || !a.BrokerReconciled
                || !a.BrokerDataAuthoritative)
                return "Unreconciled broker/account state";
            if (nowUtc < a.LastBrokerUpdateUtc ||
                (nowUtc - a.LastBrokerUpdateUtc).TotalSeconds
                    > state.Settings.StaleAfterSeconds)
                return "Stale broker snapshot";
            if (!signal.SessionAndNewsVerified)
                return "News or trading session restriction unresolved";
            if (signal.TradingDay != a.TradingDay)
                return "Unverified trading-day boundary";
            if (a.OpenPositions != 0 || a.WorkingOrders != 0
                || a.OpenSide != TradeSide.Flat || a.ReservedWorstCaseLoss > 0)
                return "Account already has position, order, or reservation";
            if (a.TodayTradeCount >= state.Settings.TradesPerAccountPerDay)
                return "Daily per-account trade cap reached";
            if (RemainingDrawdown(a) <= 0) return "Drawdown breached";
            if (a.DailyLossLimit > 0 && a.DailyPnl <= -a.DailyLossLimit)
                return "Daily loss limit reached";
            if (a.Stage == AccountStage.Evaluation &&
                CanPassEvaluation(a, p))
                return "Evaluation passed; review required";
            if (a.Stage == AccountStage.Funded &&
                CanRequestPayout(a, p))
                return "Payout ready; review required";

            int registeredFirm = state.Accounts.Count(x =>
                x.ProfileId != null &&
                state.Firms.Any(fp => fp.Id == x.ProfileId && fp.Firm == p.Firm)
                && x.Status != AccountStatus.Closed && x.Status != AccountStatus.Failed);
            int fundedFirm = state.Accounts.Count(x =>
                x.Stage == AccountStage.Funded &&
                x.Status != AccountStatus.Closed && x.Status != AccountStatus.Failed
                && state.Firms.Any(fp => fp.Id == x.ProfileId && fp.Firm == p.Firm));
            if (registeredFirm > p.MaxFirmAccounts || fundedFirm > p.MaxFundedAccounts)
                return "Firm account-capacity rule breached";
            return "";
        }

        public static bool GloballySafe(EngineState state, TradeSignal signal,
            bool localSimOnly = false)
        {
            // Unreconciled open exposure is unknown => never assume flat.
            foreach (AccountRecord a in state.Accounts)
            {
                if (a.Status == AccountStatus.Closed || a.Status == AccountStatus.Failed)
                    continue;
                // Tracking-only profiles can coexist with approved LOCAL
                // simulator accounts. Their exposure is not broker-reconciled
                // by this SIM-only adapter; never treat them as executable.
                if (localSimOnly && !a.LocalSimApproved)
                    continue;
                // Only the executor can isolate a previously flat LOCAL SIM.
                // It cannot receive orders, and an outstanding reservation
                // always blocks this exception to the global unknown check.
                if (localSimOnly && a.WatchdogIsolated &&
                    a.OpenPositions == 0 && a.WorkingOrders == 0 &&
                    a.ReservedWorstCaseLoss == 0 &&
                    !state.Reservations.Any(z => z.AccountId == a.Id &&
                        z.State != ReservationState.Completed &&
                        z.State != ReservationState.Cancelled &&
                        z.State != ReservationState.RecoveredFlat))
                    continue;
                // Prevent hedging while any registered account's exposure
                // is UNKNOWN, even if its stale local count says zero.
                if (!a.BrokerReconciled || !a.BrokerDataAuthoritative)
                    return false;
                if (a.OpenPositions > 0 &&
                    (a.OpenSide == TradeSide.Flat
                    || String.IsNullOrWhiteSpace(a.OpenSymbolGroup)))
                    return false;
                if (a.OpenPositions > 0 && a.OpenSymbolGroup == signal.ExposureGroup
                    && a.OpenSide != signal.Direction)
                    return false;
            }
            foreach (Reservation r in state.Reservations)
            {
                if (r.State != ReservationState.Completed
                    && r.State != ReservationState.Cancelled
                    && r.State != ReservationState.RecoveredFlat
                    && r.ExposureGroup == signal.ExposureGroup
                    && r.Direction != signal.Direction)
                    return false;
            }
            return true;
        }
    }

    public static class DynamicRisk
    {
        public static Candidate Evaluate(EngineState state, AccountRecord account,
            TradeSignal signal, DateTime nowUtc)
        {
            var c = new Candidate { Account = account };
            FirmProfile profile = AccountRules.ProfileFor(state, account);
            c.Profile = profile;
            c.Rejection = AccountRules.Check(state, account, profile,
                signal, nowUtc);
            if (c.Rejection != "") return c;
            RiskBands bands = AccountRules.RiskFor(state, account, profile);
            if (bands == null)
            {
                c.Rejection = "Missing risk bands for account size";
                return c;
            }
            if (signal.Direction == TradeSide.Flat || signal.Id == ""
                || signal.ExposureGroup == "" || signal.StopPoints <= 0
                || signal.TargetPoints <= 0 || signal.PointValue <= 0
                || signal.TickSize <= 0 || signal.RoundTripCommissionPerContract < 0
                || signal.ExpectedSlippageTicksPerSide < 0)
            {
                c.Rejection = "Invalid/incomplete signal specifications";
                return c;
            }

            decimal remaining = AccountRules.RemainingDrawdown(account);
            if (account.DailyLossLimit > 0)
            {
                decimal dailyCapacity = account.DailyLossLimit
                    + Math.Min(0m, account.DailyPnl);
                remaining = Math.Min(remaining, dailyCapacity);
            }

            // Deduct reserves and all known committed risk BEFORE applying
            // the percentage. No minimum threshold can raise this budget.
            decimal available = remaining - bands.SafetyReserve
                - account.OtherCommittedRisk - account.ReservedWorstCaseLoss;
            if (available <= 0m)
            {
                c.Rejection = "No usable drawdown after reserve";
                return c;
            }
            decimal maxRisk = account.Stage == AccountStage.Evaluation
                ? bands.EvaluationMax : bands.FundedMax;
            decimal fraction = account.Stage == AccountStage.Evaluation
                ? state.Settings.EvaluationRiskFraction
                : state.Settings.FundedRiskFraction;
            if (fraction <= 0 || fraction > 1)
            {
                c.Rejection = "Invalid risk percentage";
                return c;
            }
            decimal budget = Math.Min(maxRisk, fraction * available);
            decimal preObjectiveBudget = budget;

            // Slow down near objectives only when other non-profit
            // prerequisites are met. Never raise risk to 'recover'.
            decimal distance;
            bool otherConditionsMet = false;
            if (account.Stage == AccountStage.Evaluation)
            {
                distance = Math.Max(0m,
                    profile.EvaluationProfitTarget - AccountRules.EvalProfit(account));
                otherConditionsMet = account.TradingDays >= profile.MinimumTradingDays
                    && AccountRules.ConsistencyRatio(account) <= profile.ConsistencyLimit;
            }
            else
            {
                // Payout cycle profit must support the MINIMUM payout:
                // payout fraction may be less than one.
                decimal needed = profile.PayoutFraction <= 0 ? Decimal.MaxValue
                    : profile.MinimumPayout / profile.PayoutFraction;
                distance = Math.Max(0m, needed - account.PayoutCycleProfit);
                otherConditionsMet = account.PayoutCycleQualifyingDays
                    >= profile.ProfitableDaysForPayout;
            }
            if (otherConditionsMet && distance > 0
                && distance < maxRisk / state.Settings.NearObjectiveProgress)
                // Never exceed the original safety budget; do not make a
                // near-target account permanently untradeable merely by
                // setting a *voluntary* reduction below recovery minimum.
                // If the original budget is below the minimum, it still parks.
                budget = Math.Min(budget, Math.Max(bands.RecoveryMinimum,
                    distance * state.Settings.NearObjectiveFraction));

            // Round the signal stop UP to an actual tradable tick.
            decimal stopTicks = Math.Ceiling(signal.StopPoints / signal.TickSize);
            decimal stopMoney = stopTicks * signal.TickSize * signal.PointValue;
            decimal totalSlip = 2m * signal.ExpectedSlippageTicksPerSide
                * signal.TickSize * signal.PointValue;
            decimal perContract = stopMoney
                + signal.RoundTripCommissionPerContract + totalSlip;
            // Tick/contract granularity can put rounded risk just below
            // the recovery minimum. When reducing risk near an objective,
            // retain enough budget for the minimum whole-contract lot if
            // the ORIGINAL allowed safety budget can support it.
            // This never increases any hard-risk budget or contract cap.
            if (perContract > 0 && budget < preObjectiveBudget)
            {
                decimal firstEligibleLot = Math.Ceiling(
                    bands.RecoveryMinimum / perContract) * perContract;
                budget = Math.Min(preObjectiveBudget,
                    Math.Max(budget, firstEligibleLot));
            }
            int limit = AccountRules.MaxMicroContracts(account, profile);
            if (perContract <= 0 || limit <= 0)
            {
                c.Rejection = "No permissible contract size";
                return c;
            }
            c.Contracts = (int)Math.Min((decimal)limit, Math.Floor(budget / perContract));
            c.Budget = budget;
            c.UnitRisk = perContract;
            c.ExecutableRisk = c.Contracts * perContract;

            if (c.Contracts <= 0 || c.ExecutableRisk < bands.RecoveryMinimum)
            {
                c.Queue = RiskQueue.Parked;
                c.Rejection = "Executable risk below recovery minimum";
                return c;
            }
            c.Queue = c.ExecutableRisk >= bands.NormalMinimum
                ? RiskQueue.Normal : RiskQueue.Recovery;
            decimal progress = account.Stage == AccountStage.Evaluation
                ? AccountRules.EvaluationProgress(account, profile)
                : Math.Min(1m, account.PayoutCycleProfit /
                    Math.Max(1m, profile.MinimumPayout /
                        Math.Max(0.01m, profile.PayoutFraction)));
            bool nearGoal = progress >= state.Settings.NearObjectiveProgress;
            // Absolute priority across NORMAL, then recovery only when
            // no higher-priority eligible account can accept the signal.
            c.Tier = c.Queue == RiskQueue.Recovery ? 5
                : account.Stage == AccountStage.Funded
                    ? (nearGoal ? 1 : 3)
                    : (nearGoal ? 2 : 4);

            decimal pWin = signal.HasCalibratedWinProbability
                ? signal.EstimatedWinProbability
                : state.Settings.AssumedWinProbability;
            if (pWin < 0m || pWin > 1m)
            {
                c.Rejection = "Invalid win probability"; return c;
            }
            decimal rewardMoney = (signal.TargetPoints * signal.PointValue)
                * c.Contracts;
            decimal lossMoney = (stopTicks * signal.TickSize * signal.PointValue)
                * c.Contracts;
            decimal tradeCosts = (signal.RoundTripCommissionPerContract + totalSlip)
                * c.Contracts;
            decimal expectedPnl = pWin * rewardMoney
                - (1m - pWin) * lossMoney - tradeCosts;
            // Economic utility is a heuristic, not calibrated payout EV.
            decimal improvement = nearGoal ? 1.3m : 1m;
            c.Score = expectedPnl * improvement
                + Math.Min(20m, account.StarvationTicks * 0.5m);
            return c;
        }
    }
}
