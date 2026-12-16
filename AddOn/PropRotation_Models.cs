// PropRotation/Core/Models.cs
// Portable C# domain models. Compatible with .NET Framework 4.8-era C#.
using System;
using System.Collections.Generic;
using System.Linq;

namespace PropRotation.Core
{
    public enum ExecutionMode { Simulation, Live }
    public enum AccountStage { Evaluation, Funded }
    public enum AccountStatus { Active, Paused, Failed, PassedReview, PayoutReview, Closed }
    public enum DrawdownKind { Static, EndOfDayTrailing, IntradayTrailing }
    public enum TradeSide { Flat = 0, Long = 1, Short = 2 }
    public enum RiskQueue { Parked, Recovery, Normal }
    public enum ReservationState { Reserved, Submitted, PartiallyFilled, Filled, Completed, Cancelled, Uncertain, RecoveredFlat }

    // NinjaTrader can change the market-data connection DISPLAY name
    // without changing a LOCAL Sim### brokerage account. Trading-day caps
    // and archived cash-review locks attach to the stable Sim### identity.
    // Non-simulator names remain strict/exact.
    public static class BrokerIdentity
    {
        public static string Canonical(string key)
        {
            if(String.IsNullOrWhiteSpace(key)) return key??"";
            int sep=key.LastIndexOf(" :: ",StringComparison.Ordinal);
            if(sep<0) return key;
            string name=key.Substring(sep+4).Trim();
            if(name.Length<6 || name.Length>40 ||
                !name.StartsWith("Sim",StringComparison.OrdinalIgnoreCase) ||
                !name.Substring(3).All(ch=>ch>='0' && ch<='9'))
                return key;
            return "LOCAL-SIM::"+name.ToUpperInvariant();
        }

        public static bool Same(string first,string second)
        {
            return String.Equals(first,second,StringComparison.Ordinal) ||
                (first!=null && second!=null &&
                String.Equals(Canonical(first),Canonical(second),
                    StringComparison.OrdinalIgnoreCase));
        }
    }

    // Signed operator checklist referencing provider documentation. This
    // is evidence of MANUAL review, never a claim of online verification or
    // broker authorization. Real execution still requires separate checks.
    public sealed class RuleReviewEvidence
    {
        public string SourceUrl { get; set; }
        public string SourceVersion { get; set; }
        public string ReviewNotes { get; set; }
        public DateTime ReviewedUtc { get; set; }
        public bool TargetsConsistency { get; set; }
        public bool DrawdownAndFloor { get; set; }
        public bool DailyLossAndReset { get; set; }
        public bool ContractScaling { get; set; }
        public bool TradingHoursNews { get; set; }
        public bool PayoutRules { get; set; }
        public bool AutomationAndRotation { get; set; }
        public bool AccountProvider { get; set; }
        public RuleReviewEvidence()
        {
            SourceUrl = ""; SourceVersion = ""; ReviewNotes = "";
        }

        public bool Current(DateTime utcNow)
        {
            return ReviewedUtc.Kind == DateTimeKind.Utc &&
                ReviewedUtc <= utcNow &&
                (utcNow - ReviewedUtc).TotalDays <= 30 &&
                !String.IsNullOrWhiteSpace(ReviewNotes) &&
                TargetsConsistency && DrawdownAndFloor &&
                DailyLossAndReset && ContractScaling && TradingHoursNews &&
                PayoutRules && AutomationAndRotation && AccountProvider;
        }
    }

    public sealed class FundedScalingTier
    {
        public decimal ProfitThreshold { get; set; }
        public int MaxMicro { get; set; }
    }

    // All field values are per account. Missing/unknown trading rules MUST
    // prevent routing. Profile values are versioned and require review.
    public sealed class FirmProfile
    {
        public string Id { get; set; }
        public string Firm { get; set; }
        public string Version { get; set; }
        public bool Reviewed { get; set; }
        public bool AutomatedTradingPermitted { get; set; }
        public bool CrossAccountAllocationPermitted { get; set; }
        public bool HedgingProhibited { get; set; }
        public int AccountSize { get; set; }
        public DrawdownKind Drawdown { get; set; }
        public decimal MaxLoss { get; set; }
        public decimal LockedFloorOffset { get; set; }
        public decimal EvaluationProfitTarget { get; set; }
        public decimal ConsistencyLimit { get; set; }
        public int MinimumTradingDays { get; set; }
        public int MaxFirmAccounts { get; set; }
        public int MaxFundedAccounts { get; set; }
        public int EvaluationMaxMicro { get; set; }
        public int FundedStartingMicro { get; set; }
        public int FundedMiddleMicro { get; set; }
        public decimal FundedMiddleIncreaseProfit { get; set; }
        public int FundedHigherMicro { get; set; }
        public decimal FundedIncreaseProfit { get; set; }
        // Full variable-length scaling table. Tiers are only applied at
        // end-of-session; 3-field legacy defaults remain a fallback.
        public List<FundedScalingTier> FundedScalingTiers { get; set; }
        public int ProfitableDaysForPayout { get; set; }
        public decimal QualifyingDayProfit { get; set; }
        public decimal MinimumPayout { get; set; }
        public decimal MaximumPayout { get; set; }
        public decimal PayoutFraction { get; set; }
        public decimal TraderSplit { get; set; }
        public int MaxPayoutsBeforeLive { get; set; }
        public string OfficialRulesUrl { get; set; }
        // User-facing template identity; account instances reference Id.
        // Historical saved profiles without these fields still deserialize.
        public string TemplateLabel { get; set; }
        public string TemplateNotes { get; set; }
        public RuleReviewEvidence RuleReview { get; set; }
        public FirmProfile()
        {
            Id = ""; Firm = ""; Version = ""; OfficialRulesUrl = "";
            TemplateLabel = ""; TemplateNotes = "";
            RuleReview = new RuleReviewEvidence();
            FundedScalingTiers = new List<FundedScalingTier>();
        }
    }

    public sealed class RiskBands
    {
        public int AccountSize { get; set; }
        public decimal NormalMinimum { get; set; }
        public decimal RecoveryMinimum { get; set; }
        public decimal EvaluationMax { get; set; }
        public decimal FundedMax { get; set; }
        public decimal SafetyReserve { get; set; }
        public RiskBands() { }
        public RiskBands(int size, decimal normal, decimal recovery,
            decimal evalMax, decimal fundedMax, decimal reserve)
        {
            AccountSize = size; NormalMinimum = normal;
            RecoveryMinimum = recovery; EvaluationMax = evalMax;
            FundedMax = fundedMax; SafetyReserve = reserve;
        }
    }

    public sealed class EngineSettings
    {
        public decimal EvaluationRiskFraction { get; set; }
        public decimal FundedRiskFraction { get; set; }
        public decimal NearObjectiveFraction { get; set; }
        public decimal NearObjectiveProgress { get; set; }
        public int TradesPerAccountPerDay { get; set; }
        public int StaleAfterSeconds { get; set; }
        public decimal AssumedWinProbability { get; set; }
        public decimal ExpectedRewardRisk { get; set; }
        // Legacy persisted setting: no longer used to cap F1 Manager accounts.
        public int MaxAccountsAcrossFirms { get; set; }
        public decimal InitialBankroll { get; set; }
        public decimal SimulationEvalFee { get; set; }
        public decimal SimulationReplacementFee { get; set; }
        public int SyntheticSignalsPerDay { get; set; }
        public int SimulationDays { get; set; }
        public int MonteCarloRuns { get; set; }
        public int Seed { get; set; }
        public EngineSettings()
        {
            EvaluationRiskFraction = 0.50m;
            FundedRiskFraction = 0.25m;
            NearObjectiveFraction = 0.50m;
            NearObjectiveProgress = 0.80m;
            TradesPerAccountPerDay = 1;
            StaleAfterSeconds = 90;
            AssumedWinProbability = 0.46m;
            ExpectedRewardRisk = 1.5m;
            MaxAccountsAcrossFirms = 0; // Unlimited; old saved values are ignored.
            InitialBankroll = 10000m;
            SimulationEvalFee = 56m;
            SimulationReplacementFee = 56m;
            SyntheticSignalsPerDay = 24;
            SimulationDays = 60;
            MonteCarloRuns = 100;
            Seed = 417;
        }
    }

    public sealed class AccountRecord
    {
        public string Id { get; set; }
        public string BrokerAccountId { get; set; }
        public string ProfileId { get; set; }
        public AccountStage Stage { get; set; }
        public AccountStatus Status { get; set; }
        // Archive preserves the last lifecycle state for ROI and audit.
        // Older saved accounts omit these fields and remain compatible.
        public bool ArchivedStatusRecorded { get; set; }
        public AccountStatus ArchivedFromStatus { get; set; }
        // SIM scenario history. Older accounts have no trustworthy event date.
        public DateTime RegisteredUtc { get; set; }
        public DateTime PassedUtc { get; set; }
        public bool BeganAsEvaluation { get; set; }
        // Distinct funded SIM broker identity linked to the evaluated SIM.
        // The source remains a PASSED evaluation for history/ROI.
        public string OriginEvaluationAccountId { get; set; }
        public bool EverPassedEvaluation { get; set; }
        public decimal AssumedEvaluationFeeAtRegistration { get; set; }
        public bool ManuallyEnabled { get; set; }
        // Additional opt-in for LOCAL NinjaTrader simulator routing, never live.
        public bool LocalSimApproved { get; set; }
        // An approved LOCAL SIM temporarily excluded after a proven-flat feed loss.
        public bool WatchdogIsolated { get; set; }
        // A verified-flat recovery cannot prove historical execution P&L.
        // Never count that balance difference towards automatic pass/payout.
        public bool RecoveryPnlUnverified { get; set; }
        // Opt-in to TEST reference rules on local Sim### accounts only.
        // NOT verified prop eligibility, automation permission, or payout.
        public bool LocalSimAssumptionsAccepted { get; set; }
        public decimal LocalSimDayOpeningCash { get; set; }
        // Cash movement is NOT proven trading P&L. The LOCAL SIM provider
        // does not expose a trusted payout-transaction feed, so an unexplained
        // flat-account cash drop is quarantined until explicit review.
        public decimal LastObservedLocalSimCash { get; set; }
        public bool WithdrawalReviewRequired { get; set; }
        public decimal WithdrawalCashBefore { get; set; }
        public decimal WithdrawalCashAfter { get; set; }
        public DateTime WithdrawalDetectedUtc { get; set; }
        public string WithdrawalDetectedDay { get; set; }
        public AccountStatus StatusBeforeWithdrawalReview { get; set; }
        public decimal ConfirmedBrokerWithdrawals { get; set; }
        // Signed, explicitly reviewed NON-PAYOUT cash movements. Positive
        // credits and negative debits are both removed from trading P&L.
        public decimal ConfirmedNonTradingCashMovement { get; set; }
        public int ReviewedNonTradingAdjustments { get; set; }
        public string WithdrawalReviewNote { get; set; }
        public bool PostWithdrawalRiskReviewRequired { get; set; }
        public bool PermissionsConfirmed { get; set; }
        public bool RuleSettingsConfirmed { get; set; }
        public bool NewsPermissionConfirmed { get; set; }
        public bool TradingHoursConfirmed { get; set; }
        public bool BrokerConnected { get; set; }
        public bool BrokerReconciled { get; set; }
        public bool BrokerDataAuthoritative { get; set; }
        public DateTime LastBrokerUpdateUtc { get; set; }

        public decimal InitialBalance { get; set; }
        public decimal Balance { get; set; }
        public decimal RealizedPnl { get; set; }
        public decimal UnrealizedPnl { get; set; }
        public decimal Equity { get; set; }
        public decimal DrawdownFloor { get; set; }
        public decimal PeakEndOfDayBalance { get; set; }
        public decimal PeakIntradayEquity { get; set; }
        public decimal DailyLossLimit { get; set; } // zero only when confirmed disabled
        public bool DailyLossLimitSettingConfirmed { get; set; }
        public decimal DailyPnl { get; set; }
        public int TodayTradeCount { get; set; }
        // Unlike submitted trade slots, this counts only fully settled
        // executions. A cancelled entry cannot earn a qualifying day.
        public int TodayCompletedTrades { get; set; }
        public string TradingDay { get; set; }
        public decimal DayNetProfit { get; set; }
        public int TradingDays { get; set; }
        public int QualifyingProfitableDays { get; set; }
        public int PayoutCycleQualifyingDays { get; set; }
        public decimal LargestProfitDay { get; set; }
        public decimal PayoutCycleProfit { get; set; }
        public int CompletedPayouts { get; set; }
        public decimal WithdrawnTotal { get; set; }
        public decimal WithdrawableProfit { get; set; }

        public int OpenPositions { get; set; }
        public int WorkingOrders { get; set; }
        public TradeSide OpenSide { get; set; }
        public string OpenSymbolGroup { get; set; }
        public int BrokerPermittedMicroContracts { get; set; }
        public int FrozenScalingMicroContracts { get; set; }
        public decimal ReservedWorstCaseLoss { get; set; }
        public decimal OtherCommittedRisk { get; set; }
        public long LastAllocatedSequence { get; set; }
        public int StarvationTicks { get; set; }
        public AccountRecord()
        {
            Id = ""; BrokerAccountId = ""; ProfileId = "";
            TradingDay = ""; OpenSymbolGroup = "";
            WithdrawalReviewNote = "";
            Stage = AccountStage.Evaluation;
            Status = AccountStatus.Paused;
        }
    }

    // Strategy supplies stop/target distances; engine is NEVER allowed to
    // alter the underlying signal's direction, stop, or target logic.
    public sealed class TradeSignal
    {
        public string Id { get; set; }
        public string StrategyId { get; set; }
        public string Instrument { get; set; }
        public string ExposureGroup { get; set; }
        public string TradingDay { get; set; } // authoritative firm-day key
        public TradeSide Direction { get; set; }
        public DateTime CreatedUtc { get; set; }
        public decimal StopPoints { get; set; }
        public decimal TargetPoints { get; set; }
        public decimal TickSize { get; set; }
        public decimal PointValue { get; set; }
        public decimal RoundTripCommissionPerContract { get; set; }
        public decimal ExpectedSlippageTicksPerSide { get; set; }
        public bool SessionAndNewsVerified { get; set; }
        public bool HasCalibratedWinProbability { get; set; }
        public decimal EstimatedWinProbability { get; set; }
        public TradeSignal()
        {
            Id = ""; StrategyId = ""; Instrument = "";
            ExposureGroup = ""; TradingDay = "";
        }
    }

    public sealed class Reservation
    {
        public string Id { get; set; }
        public string SignalId { get; set; }
        public string AccountId { get; set; }
        public string TradingDay { get; set; }
        public string ExposureGroup { get; set; }
        public TradeSide Direction { get; set; }
        public ReservationState State { get; set; }
        public DateTime ReservedUtc { get; set; }
        public int Contracts { get; set; }
        public decimal CashRisk { get; set; }
        public decimal Budget { get; set; }
        public decimal StopPoints { get; set; }
        public decimal TargetPoints { get; set; }
        // Restore the original strategy commission assumption when a
        // protected session is adopted after process restart.
        public decimal RoundTripCommissionPerContract { get; set; }
        public decimal FilledQuantity { get; set; }
        public string BrokerOrderId { get; set; }
        // Populated ONLY after verified broker-flat + terminal protective OCO
        // settlement. Old XML records remain explicitly P&L unverified.
        public bool VerifiedLocalSimPnl { get; set; }
        public decimal VerifiedLocalSimNetPnl { get; set; }
        // Populated only for newly verified SIM settlement events.
        public DateTime VerifiedCloseUtc { get; set; }
        // A recovered-flat historical trade has UNKNOWN trade-level P&L.
        // Never count it as a verified completed trade or a payout.
        public string ReconciliationNote { get; set; }
        // Only a verified protected 15:58 ET routine exit may auto-recover next day.
        public bool RoutineSessionClose { get; set; }
        public Reservation()
        {
            Id = ""; SignalId = ""; AccountId = "";
            TradingDay = ""; ExposureGroup = ""; BrokerOrderId = "";
            ReconciliationNote = "";
        }
    }

    // A SIM payout recorded via manual-review workflow, NOT a real deposit.
    // Durable events allow accurate monthly timing for FUTURE payouts.
    public sealed class SimPayoutLedgerEntry
    {
        public string AccountId { get; set; }
        public DateTime RecordedUtc { get; set; }
        public decimal NetAmount { get; set; }
        public decimal GrossAmount { get; set; }
        // Distinguish an internal reviewed SIM payout from a broker-observed
        // matching cash withdrawal; never double-count the same payout.
        public decimal BrokerCashBefore { get; set; }
        public bool BrokerWithdrawalConfirmed { get; set; }
        public DateTime BrokerWithdrawalConfirmedUtc { get; set; }
        public string BrokerWithdrawalReviewReference { get; set; }
        public SimPayoutLedgerEntry()
        {
            AccountId=""; BrokerWithdrawalReviewReference="";
        }
    }

    public sealed class EngineState
    {
        public int SchemaVersion { get; set; }
        public ExecutionMode Mode { get; set; }
        public bool GlobalKill { get; set; }
        // The FIRST hard-stop cause survives subsequent watchdog ticks and
        // process restarts, so an operator can diagnose a stopped VPS.
        public string LastStopReason { get; set; }
        public DateTime LastStopUtc { get; set; }
        // User requested unattended LOCAL SIM operation. Default is OFF.
        public bool AutoRunRequested { get; set; }
        public long Sequence { get; set; }
        public DateTime LastSavedUtc { get; set; }
        public EngineSettings Settings { get; set; }
        public List<FirmProfile> Firms { get; set; }
        public List<RiskBands> Bands { get; set; }
        public List<AccountRecord> Accounts { get; set; }
        public List<Reservation> Reservations { get; set; }
        public List<SimPayoutLedgerEntry> SimPayoutLedger { get; set; }
        public List<SignalAuditEntry> SignalAudit { get; set; }
        public List<EntryProtectionRecord> ExecutionProtection { get; set; }
        public List<string> SeenSignalIds { get; set; }
        // Dedupe is required within the broker trading day. Prior-day
        // signal IDs are pruned ONLY during an explicit trading-day
        // transition; historical reservations remain permanently stored.
        public string SeenSignalDay { get; set; }
        public decimal SimulationBankroll { get; set; }
        public decimal TotalEvaluationFees { get; set; }
        public decimal TotalPayoutsNet { get; set; }
        public int EvaluationPurchases { get; set; }
        public int PassedEvaluations { get; set; }
        public int CompletedPayoutCycles { get; set; }
        public int CompletedTrades { get; set; }
        public int ReceivedSignals { get; set; }
        public int AllocatedSignals { get; set; }
        public EngineState()
        {
            SchemaVersion = 1;
            Mode = ExecutionMode.Simulation;
            LastStopReason = "";
            Settings = new EngineSettings();
            Firms = new List<FirmProfile>();
            Bands = new List<RiskBands>();
            Accounts = new List<AccountRecord>();
            Reservations = new List<Reservation>();
            SimPayoutLedger = new List<SimPayoutLedgerEntry>();
            SignalAudit = new List<SignalAuditEntry>();
            ExecutionProtection = new List<EntryProtectionRecord>();
            SeenSignalIds = new List<string>();
            SeenSignalDay="";
        }
    }

    public sealed class RouteDecision
    {
        public bool Accepted { get; set; }
        public string Reason { get; set; }
        public string AccountId { get; set; }
        public string ReservationId { get; set; }
        public RiskQueue Queue { get; set; }
        public int Contracts { get; set; }
        public decimal RiskBudget { get; set; }
        public decimal ExecutableRisk { get; set; }
        public int Tier { get; set; }
        public RouteDecision()
        {
            Reason = ""; AccountId = ""; ReservationId = "";
            Queue = RiskQueue.Parked;
        }
    }

    public interface IEngineStore : IDisposable
    {
        EngineState Load();
        void Save(EngineState state);
    }

    // Preloaded, reusable account/firm templates (official plan reference
    // values, NOT permission to route a real brokerage/prop account).
    // New complex firm programs are tracking-only until funded payout,
    // scaling, session, news, DLL and platform checks are implemented.
    public static class FirmTemplateCatalog
    {
        private const string ReferenceVersion = "REFERENCE-2026-12-04";

        public static string Display(FirmProfile p)
        {
            if (p == null) return "Unknown template";
            if (!String.IsNullOrWhiteSpace(p.TemplateLabel))
                return p.TemplateLabel;
            // Preserve IDs of existing F1 installations without renaming or
            // overwriting purchased-account snapshots.
            if (p.Id == "lucid-flex-25k-40-v2026-10")
                return "Lucid Flex | $25K | Legacy (DLL choice not recorded)";
            if (p.Id.StartsWith("lucid-flex-25k-", StringComparison.Ordinal))
            {
                string consistency = p.Id.Contains("-50-") ? "50%" : "40%";
                string dll = p.Id.Contains("-dll-on-") ? "DLL on" : "DLL off";
                return "Lucid Flex | $25K | " + consistency + " | " + dll;
            }
            return p.Firm + " | $" + (p.AccountSize / 1000) + "K | " + p.Id;
        }

        private static FirmProfile Reference(string firm, string plan,
            int size, decimal target, decimal maxLoss, int maxMicros,
            DrawdownKind drawdown, decimal consistency, int minDays,
            string url, string variant, int maxFunded = 5)
        {
            // Never copy payouts, approval, consistency or contract scaling
            // from the legacy Lucid default onto another firm.
            return new FirmProfile
            {
                Id = "catalog-2026-12-" + firm.ToLowerInvariant()
                    .Replace(" ", "-") + "-" + plan.ToLowerInvariant()
                    .Replace(" ", "-") + "-" + (size / 1000) + "k"
                    + (variant == "" ? "" : "-" + variant.ToLowerInvariant()
                        .Replace(" ", "-")),
                Firm = firm,
                Version = ReferenceVersion,
                Reviewed = false,
                AutomatedTradingPermitted = false,
                CrossAccountAllocationPermitted = false,
                HedgingProhibited = true,
                AccountSize = size,
                Drawdown = drawdown,
                MaxLoss = maxLoss,
                LockedFloorOffset = 0m,
                EvaluationProfitTarget = target,
                ConsistencyLimit = consistency,
                MinimumTradingDays = minDays,
                MaxFirmAccounts = 25, // manager tracking limit, NOT firm entitlement
                MaxFundedAccounts = maxFunded,
                EvaluationMaxMicro = maxMicros,
                FundedStartingMicro = 0, // multi-tier scaling not yet verified
                FundedHigherMicro = 0,
                FundedIncreaseProfit = 0m,
                ProfitableDaysForPayout = 0,
                QualifyingDayProfit = 0m,
                MinimumPayout = 0m,
                MaximumPayout = 0m,
                PayoutFraction = 0m,
                TraderSplit = 0m,
                OfficialRulesUrl = url,
                TemplateLabel = firm + " " + plan + " | $" + (size / 1000)
                    + "K" + (variant == "" ? "" : " | " + variant),
                TemplateNotes = "Tracking only. Reference evaluation values; "
                    + "funded scaling, payouts, purchase options, automation "
                    + "permission and DLL require account-specific review."
            };
        }

        public static List<FirmProfile> BuiltIn()
        {
            var presets = new List<FirmProfile>();
            int[] sizes = { 25000, 50000, 100000, 150000 };
            int[] lucidTargets = { 1250, 3000, 6000, 9000 };
            int[] lucidMll = { 1000, 2000, 3000, 4500 };
            int[] lucidContracts = { 20, 40, 60, 100 };
            const string lucidFlex = "https://support.lucidtrading.com/en/articles/12945790-lucidflex-evaluation-account";
            const string lucidPro = "https://support.lucidtrading.com/en/articles/12890029-lucidpro-evaluation-account";
            const string tradeifyGrowth = "https://help.tradeify.co/en/articles/10495915-growth-evaluation-accounts";
            const string tradeifySelect = "https://help.tradeify.co/en/articles/12853921-select-evaluation-accounts";
            const string topstep = "https://help.topstep.com/en/articles/8284197-trading-combine-parameters";
            const string mffu = "https://help.myfundedfutures.com/en/articles/11802636-traders-evaluation-simplified";
            const string tradeDay = "https://tradeday.freshdesk.com/en/support/solutions/articles/103000405228-what-is-quick-pay-";

            for (int i = 0; i < sizes.Length; i++)
            {
                int size = sizes[i];
                foreach (bool dll in new[] { false, true })
                foreach (int consistency in new[] { 40, 50 })
                {
                    if (size == 25000)
                    {
                        // Existing legacy checkout IDs are kept verbatim.
                        FirmProfile old = DefaultProfiles.Lucid25KCheckout(dll,
                            consistency == 50);
                        old.TemplateLabel = "Lucid Flex | $25K | " +
                            consistency + "% | DLL " + (dll ? "on" : "off");
                        old.TemplateNotes = dll ?
                            "25K SIM legacy profile. DLL amount still requires verification."
                            : "25K SIM legacy profile. No purchase DLL.";
                        presets.Add(old);
                    }
                    else
                    {
                        FirmProfile p = Reference("Lucid", "Flex", size,
                            lucidTargets[i], lucidMll[i], lucidContracts[i],
                            DrawdownKind.EndOfDayTrailing,
                            consistency / 100m, consistency == 40 ? 3 : 2,
                            lucidFlex, consistency + "% DLL " + (dll ? "on" : "off"));
                        // Published LucidFlex 2026 funded rules. These are
                        // reference values, NOT approval to route prop orders.
                        // Source: /12945808-lucidflex-scaling-plan and
                        // /12945796-lucidflex-payouts, dated 2026-05/07.
                        p.LockedFloorOffset=100m;
                        p.FundedStartingMicro= i==1 ? 20 : i==2 ? 30 : 40;
                        p.FundedMiddleMicro= i==1 ? 30 : i==2 ? 40 : 50;
                        p.FundedMiddleIncreaseProfit=1000m;
                        p.FundedHigherMicro= i==1 ? 40 : i==2 ? 60 : 100;
                        p.FundedIncreaseProfit= i==1 ? 2000m :
                            i==2 ? 3000m : 4500m;
                        p.FundedScalingTiers=new List<FundedScalingTier>();
                        int[] micros = i==1 ? new[]{20,30,40} :
                            i==2 ? new[]{30,40,50,60} :
                                new[]{40,50,60,80,100};
                        int[] thresholds = i==1 ? new[]{0,1000,2000} :
                            i==2 ? new[]{0,1000,2000,3000} :
                                new[]{0,1000,2000,3000,4500};
                        for(int tier=0;tier<micros.Length;tier++)
                            p.FundedScalingTiers.Add(new FundedScalingTier{
                                ProfitThreshold=thresholds[tier],
                                MaxMicro=micros[tier]
                            });
                        p.ProfitableDaysForPayout=5;
                        p.QualifyingDayProfit=i==1 ? 150m : i==2 ? 200m : 250m;
                        p.MinimumPayout=500m;
                        p.MaximumPayout=i==1 ? 2000m : i==2 ? 2500m : 3000m;
                        p.PayoutFraction=0.50m;
                        p.TraderSplit=0.90m;
                        p.MaxPayoutsBeforeLive=5;
                        p.TemplateNotes="Published LucidFlex scaling/payout "
                            +"references (2026). Checkout DLL, trading "
                            +"permissions and live provider risk remain "
                            +"unverified until separately reviewed.";
                        presets.Add(p);
                    }
                }
                presets.Add(Reference("Lucid", "Pro", size, lucidTargets[i],
                    lucidMll[i], lucidContracts[i],
                    DrawdownKind.EndOfDayTrailing, 0m, 1, lucidPro, ""));
            }

            int[] topstepSizes = { 50000, 100000, 150000 };
            int[] topstepMll = { 2000, 3000, 4500 };
            int[] topstepMicro = { 50, 100, 150 };
            for (int i = 0; i < topstepSizes.Length; i++)
            {
                // Topstep's best-day cap is 55% of the PROFIT TARGET,
                // not 55% of total realized profit. Our legacy engine's
                // ConsistencyLimit has different semantics, so do not
                // encode it there. Store this as reference-only metadata.
                FirmProfile combine = Reference("Topstep", "Trading Combine",
                    topstepSizes[i], (i + 1) * 3000, topstepMll[i],
                    topstepMicro[i], DrawdownKind.EndOfDayTrailing,
                    0m, 2, topstep, "DLL selected at checkout");
                combine.TemplateNotes +=
                    " Topstep best-day requirement = 55% of profit target.";
                presets.Add(combine);
            }

            int[] tradeifyMll = { 1000, 2000, 3500, 5000 };
            int[] tradeifyGrowthMicro = { 10, 40, 80, 120 };
            int[] tradeifySelectMll = { 1000, 2000, 3000, 4500 };
            for (int i = 0; i < sizes.Length; i++)
            {
                int target = i == 0 ? 1500 : i == 1 ? 3000 : i == 2 ? 6000 : 9000;
                presets.Add(Reference("Tradeify", "Growth", sizes[i],
                    target, tradeifyMll[i], tradeifyGrowthMicro[i],
                    DrawdownKind.EndOfDayTrailing, 0m, 1, tradeifyGrowth, ""));
                foreach (int consistency in new[] { 40, 50 })
                foreach (string policy in new[] { "Flex", "Daily" })
                    presets.Add(Reference("Tradeify", "Select", sizes[i],
                        target, tradeifySelectMll[i], tradeifyGrowthMicro[i],
                        DrawdownKind.EndOfDayTrailing, consistency / 100m,
                        consistency == 40 ? 3 : 2, tradeifySelect,
                        consistency + "% " + policy));
            }

            // Rapid Intraday, Rapid EOD and Builder are distinct programs.
            int[] mffuMicro = { 30, 50, 80, 100 };
            int[] mffuBuilderMicro = { 20, 40, 60, 90 };
            for (int i = 0; i < sizes.Length; i++)
            {
                int target = i == 0 ? 1500 : i == 1 ? 3000 : i == 2 ? 6000 : 9000;
                presets.Add(Reference("MyFundedFutures", "Rapid Intraday",
                    sizes[i], target, lucidMll[i], mffuMicro[i],
                    DrawdownKind.IntradayTrailing, 0.50m, 2,
                    mffu, "", i >= 2 ? 3 : 5));
                presets.Add(Reference("MyFundedFutures", "Builder",
                    sizes[i], target, lucidMll[i], mffuBuilderMicro[i],
                    DrawdownKind.EndOfDayTrailing, 0m, 1,
                    mffu, "", i >= 2 ? 3 : 5));
                if (i <= 1)
                    presets.Add(Reference("MyFundedFutures", "Rapid EOD",
                        sizes[i], target, lucidMll[i], i == 0 ? 20 : 30,
                        DrawdownKind.EndOfDayTrailing, 0.30m, 4,
                        mffu, "", 3));
                if (i > 0)
                    presets.Add(Reference("MyFundedFutures", "Pro",
                        sizes[i], target, lucidMll[i],
                        i == 1 ? 30 : i == 2 ? 60 : 90,
                        DrawdownKind.EndOfDayTrailing, 0.50m, 2,
                        mffu, "", i >= 2 ? 3 : 5));
            }
            // TradeDay: Quick Pay (EOD or Intraday eval) and Fast Pass
            // share targets / drawdowns, but DIFFER in minimum days,
            // consistency, and funded drawdown. Always tracking-only.
            // Quick Pay Funded Sim trails INTRADAY regardless of eval mode.
            int[] tradeDayMicro = { 20, 50, 100, 150 };
            for (int i = 0; i < sizes.Length; i++)
            {
                int target = i == 0 ? 1500 : i == 1 ? 3000
                    : i == 2 ? 6000 : 9000;
                presets.Add(Reference("TradeDay", "Quick Pay EOD",
                    sizes[i], target, lucidMll[i], tradeDayMicro[i],
                    DrawdownKind.EndOfDayTrailing, 0.30m, 5,
                    tradeDay, ""));
                presets.Add(Reference("TradeDay", "Quick Pay Intraday",
                    sizes[i], target, lucidMll[i], tradeDayMicro[i],
                    DrawdownKind.IntradayTrailing, 0.30m, 5,
                    tradeDay, ""));
                presets.Add(Reference("TradeDay", "Fast Pass EOD",
                    sizes[i], target, lucidMll[i], tradeDayMicro[i],
                    DrawdownKind.EndOfDayTrailing, 0.45m, 3,
                    tradeDay, ""));
            }
            return presets;
        }
    }

    public static class DefaultProfiles
    {
        // Official LucidFlex 25K general rules reviewed 2026-12-03.
        // Account-level checkout options and news/session permissions must
        // still be explicitly confirmed; a template is NOT broker proof.
        public static FirmProfile LucidFlex25K()
        {
            return new FirmProfile
            {
                Id = "lucid-flex-25k-40-v2026-10",
                Firm = "Lucid",
                Version = "2026-10-19",
                Reviewed = true,
                AutomatedTradingPermitted = true,
                CrossAccountAllocationPermitted = true,
                HedgingProhibited = true,
                AccountSize = 25000,
                Drawdown = DrawdownKind.EndOfDayTrailing,
                MaxLoss = 1000m,
                LockedFloorOffset = 100m,
                EvaluationProfitTarget = 1250m,
                ConsistencyLimit = 0.40m,
                MinimumTradingDays = 3,
                MaxFirmAccounts = 10,
                MaxFundedAccounts = 5,
                EvaluationMaxMicro = 20,
                FundedStartingMicro = 10,
                FundedHigherMicro = 20,
                FundedIncreaseProfit = 1000m,
                ProfitableDaysForPayout = 5,
                QualifyingDayProfit = 100m,
                MinimumPayout = 500m,
                MaximumPayout = 1000m,
                PayoutFraction = 0.50m,
                TraderSplit = 0.90m,
                MaxPayoutsBeforeLive = 5,
                OfficialRulesUrl = "https://support.lucidtrading.com/en/articles/12945790-lucidflex-evaluation-account"
            };
        }

        // Purchased checkout choices are IMMUTABLE per account.
        // DLL dollar amount is NOT inferred; it must be verified separately.
        public static FirmProfile Lucid25KCheckout(bool dllEnabled, bool fiftyPercent)
        {
            FirmProfile p = LucidFlex25K();
            p.Id = "lucid-flex-25k-" + (fiftyPercent ? "50" : "40")
                + "-dll-" + (dllEnabled ? "on" : "off") + "-v2026-10";
            p.Version = "2026-10-20";
            p.ConsistencyLimit = fiftyPercent ? 0.50m : 0.40m;
            p.MinimumTradingDays = fiftyPercent ? 2 : 3;
            p.OfficialRulesUrl =
                "https://support.lucidtrading.com/en/articles/16226050-lucidflex-customization";
            return p;
        }

        // Prepopulated REFERENCE templates for registration convenience;
        // scaling has more than two funded tiers on larger accounts.
        // These MUST NOT be used for automated allocation until a verified
        // firm profile and confirmed purchased checkout configuration exist.
        public static FirmProfile LucidLargerUnverified(int accountSize)
        {
            if (accountSize != 50000 && accountSize != 150000)
                throw new ArgumentException("Only 50K and 150K templates");
            var p = LucidFlex25K();
            p.Id = "lucid-flex-" + (accountSize / 1000) + "k-UNVERIFIED";
            p.AccountSize = accountSize;
            p.EvaluationProfitTarget = accountSize == 50000 ? 3000m : 9000m;
            p.MaxLoss = accountSize == 50000 ? 2000m : 4500m;
            p.EvaluationMaxMicro = accountSize == 50000 ? 40 : 100;
            p.FundedStartingMicro = accountSize == 50000 ? 20 : 40;
            p.FundedHigherMicro = accountSize == 50000 ? 30 : 50;
            p.AutomatedTradingPermitted = false;
            p.CrossAccountAllocationPermitted = false;
            p.Reviewed = false;
            p.Version = "REFERENCE_ONLY_V2026-10";
            return p;
        }

        public static EngineState CreateSimulationDefaults()
        {
            var state = new EngineState();
            state.Firms.Add(LucidFlex25K()); // preserve legacy saved ID
            state.Firms.Add(Lucid25KCheckout(true, false));
            state.Firms.Add(Lucid25KCheckout(true, true));
            state.Firms.Add(Lucid25KCheckout(false, false));
            state.Firms.Add(Lucid25KCheckout(false, true));
            state.Firms.Add(LucidLargerUnverified(50000));
            state.Firms.Add(LucidLargerUnverified(150000));
            // Do not persist the entire reference catalog on each broker
            // tick. The built-in library is always available from code;
            // only account-selected templates are stored in engine state.
            state.Bands.Add(new RiskBands(25000, 200m, 100m, 500m, 400m, 50m));
            state.Bands.Add(new RiskBands(50000, 400m, 200m, 1000m, 800m, 100m));
            state.Bands.Add(new RiskBands(100000, 700m, 350m, 1500m, 1200m, 175m));
            state.Bands.Add(new RiskBands(150000, 900m, 450m, 2250m, 1800m, 225m));
            state.SimulationBankroll = state.Settings.InitialBankroll;
            return state;
        }
    }
}
