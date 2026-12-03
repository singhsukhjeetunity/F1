// PropRotation/Core/Models.cs
// Portable C# domain models. Compatible with .NET Framework 4.8-era C#.
using System;
using System.Collections.Generic;

namespace PropRotation.Core
{
    public enum ExecutionMode { Simulation, Live }
    public enum AccountStage { Evaluation, Funded }
    public enum AccountStatus { Active, Paused, Failed, PassedReview, PayoutReview, Closed }
    public enum DrawdownKind { Static, EndOfDayTrailing, IntradayTrailing }
    public enum TradeSide { Flat = 0, Long = 1, Short = 2 }
    public enum RiskQueue { Parked, Recovery, Normal }
    public enum ReservationState { Reserved, Submitted, PartiallyFilled, Filled, Completed, Cancelled, Uncertain }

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
        public int FundedHigherMicro { get; set; }
        public decimal FundedIncreaseProfit { get; set; }
        public int ProfitableDaysForPayout { get; set; }
        public decimal QualifyingDayProfit { get; set; }
        public decimal MinimumPayout { get; set; }
        public decimal MaximumPayout { get; set; }
        public decimal PayoutFraction { get; set; }
        public decimal TraderSplit { get; set; }
        public int MaxPayoutsBeforeLive { get; set; }
        public string OfficialRulesUrl { get; set; }
        public FirmProfile()
        {
            Id = ""; Firm = ""; Version = ""; OfficialRulesUrl = "";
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
            MaxAccountsAcrossFirms = 25;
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
        public bool ManuallyEnabled { get; set; }
        // Additional opt-in for LOCAL NinjaTrader simulator routing, never live.
        public bool LocalSimApproved { get; set; }
        public decimal LocalSimDayOpeningCash { get; set; }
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
        public decimal FilledQuantity { get; set; }
        public string BrokerOrderId { get; set; }
        public Reservation()
        {
            Id = ""; SignalId = ""; AccountId = "";
            TradingDay = ""; ExposureGroup = ""; BrokerOrderId = "";
        }
    }

    public sealed class EngineState
    {
        public int SchemaVersion { get; set; }
        public ExecutionMode Mode { get; set; }
        public bool GlobalKill { get; set; }
        public long Sequence { get; set; }
        public DateTime LastSavedUtc { get; set; }
        public EngineSettings Settings { get; set; }
        public List<FirmProfile> Firms { get; set; }
        public List<RiskBands> Bands { get; set; }
        public List<AccountRecord> Accounts { get; set; }
        public List<Reservation> Reservations { get; set; }
        public List<SignalAuditEntry> SignalAudit { get; set; }
        public List<EntryProtectionRecord> ExecutionProtection { get; set; }
        public List<string> SeenSignalIds { get; set; }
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
            Settings = new EngineSettings();
            Firms = new List<FirmProfile>();
            Bands = new List<RiskBands>();
            Accounts = new List<AccountRecord>();
            Reservations = new List<Reservation>();
            SignalAudit = new List<SignalAuditEntry>();
            ExecutionProtection = new List<EntryProtectionRecord>();
            SeenSignalIds = new List<string>();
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
            state.Bands.Add(new RiskBands(25000, 200m, 100m, 500m, 400m, 50m));
            state.Bands.Add(new RiskBands(50000, 400m, 200m, 1000m, 800m, 100m));
            state.Bands.Add(new RiskBands(150000, 900m, 450m, 2250m, 1800m, 225m));
            state.SimulationBankroll = state.Settings.InitialBankroll;
            return state;
        }
    }
}
