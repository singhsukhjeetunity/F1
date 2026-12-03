// PropRotation/Simulation/Program.cs
// Synthetic-signal Monte Carlo runner. These results are scenarios,
// NOT strategy backtests, live fills, or prop-firm payout predictions.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PropRotation.Core;

namespace PropRotation.Simulation
{
    public sealed class Scenario
    {
        public int Accounts = 5;
        public int Days = 30;
        public int SignalsPerDay = 24;
        public int Runs = 10;
        public int Seed = 417;
        public decimal WinProbability = 0.46m;
        public decimal RewardRisk = 1.50m;
        public decimal EvalFee = 56m;   // scenario assumption, NOT live quote
        public decimal StartingBankroll = 10000m;
        public int MaxDailyTrades = 1;
        public decimal EvaluationRiskFraction = 0.50m;
        public decimal FundedRiskFraction = 0.25m;
        public decimal NormalMinimum25K = 200m;
        public decimal RecoveryMinimum25K = 100m;
        public decimal EvalMax25K = 500m;
        public decimal FundedMax25K = 400m;
        public decimal SafetyReserve25K = 50m;
    }

    public sealed class MonthlyStats
    {
        public int Evaluations;
        public int Payouts;
        public decimal Fees;
        public decimal PayoutsNet;
        public decimal Profit { get { return PayoutsNet - Fees; } }
    }

    public sealed class SimResult
    {
        public decimal NetPayouts;
        public decimal Fees;
        public decimal NetProfit { get { return NetPayouts - Fees; } }
        public decimal RoiPercent { get { return Fees > 0 ? 100m * NetProfit / Fees : 0m; } }
        public int Evaluations;
        public int Passed;
        public int PayoutCycles;
        public int AccountsWithPayout;
        public int CompletedTrades;
        public int ReceivedSignals;
        public int AllocatedSignals;
        public decimal Utilization { get { return ReceivedSignals == 0 ? 0m
            : 100m * AllocatedSignals / ReceivedSignals; } }
        public decimal PassRate { get { return Evaluations == 0 ? 0m
            : 100m * Passed / Evaluations; } }
        public decimal FundedToPayoutRate { get { return Passed == 0 ? 0m
            : 100m * AccountsWithPayout / Passed; } }
        public decimal OverallPayoutRate { get { return Evaluations == 0 ? 0m
            : 100m * AccountsWithPayout / Evaluations; } }
        public decimal MeanDaysToPass;
        public decimal MeanDaysFundedToPayout;
        public bool Ruined;
        public Dictionary<string, MonthlyStats> Months = new Dictionary<string, MonthlyStats>();
        public int SimulationDays;
    }

    public static class MonteCarlo
    {
        private static MonthlyStats Month(SimResult result, DateTime day)
        {
            string key = day.ToString("yyyy-MM");
            MonthlyStats month;
            if (!result.Months.TryGetValue(key, out month))
            {
                month = new MonthlyStats();
                result.Months.Add(key, month);
            }
            return month;
        }

        private static AccountRecord NewSyntheticAccount(
            int sequence, string firmProfileId, DateTime day)
        {
            return new AccountRecord
            {
                Id = "SIM-" + sequence.ToString("D4"),
                BrokerAccountId = "SIMBROKER-" + sequence.ToString("D4"),
                ProfileId = firmProfileId,
                Stage = AccountStage.Evaluation,
                Status = AccountStatus.Paused,
                InitialBalance = 25000m,
                Balance = 25000m,
                Equity = 25000m,
                DrawdownFloor = 24000m,
                PeakEndOfDayBalance = 25000m,
                PeakIntradayEquity = 25000m,
                BrokerPermittedMicroContracts = 20,
                FrozenScalingMicroContracts = 10,
                DailyLossLimit = 0m,
                OpenPositions = 0,
                WorkingOrders = 0,
                OpenSide = TradeSide.Flat
            };
        }

        private static FirmProfile SyntheticFirm(FirmProfile reference, int n)
        {
            FirmProfile p = DefaultProfiles.LucidFlex25K();
            p.Id = "SYNTHETIC-" + n + "-25k-v1";
            p.Firm = "SYNTHETIC-" + n;
            p.Version = "SIMULATION-ONLY";
            p.Reviewed = false;
            p.OfficialRulesUrl = "";
            return p;
        }

        private static DateTime NextWeekday(DateTime day)
        {
            DateTime d = day.AddDays(1);
            while (d.DayOfWeek == DayOfWeek.Saturday
                || d.DayOfWeek == DayOfWeek.Sunday)
                d = d.AddDays(1);
            return d;
        }

        public static SimResult Run(Scenario options, int runIndex)
        {
            var result = new SimResult();
            var rng = new Random(unchecked(options.Seed + runIndex * 7927));
            var first = new DateTime(2026, 6, 1, 13, 0, 0, DateTimeKind.Utc);
            var registeredOn = new Dictionary<string, DateTime>();
            var fundedOn = new Dictionary<string, DateTime>();
            var payoutAccounts = new HashSet<string>();
            var durationsToPass = new List<int>();
            var durationsToPayout = new List<int>();
            int nextId = 1;

            using (var engine = new RotationEngine(
                new MemoryStore(DefaultProfiles.CreateSimulationDefaults())))
            {
                engine.ConfigureSimulationBankroll(options.StartingBankroll);
                var settings = engine.Snapshot().Settings;
                settings.InitialBankroll = options.StartingBankroll;
                settings.EvaluationRiskFraction = options.EvaluationRiskFraction;
                settings.FundedRiskFraction = options.FundedRiskFraction;
                settings.AssumedWinProbability = options.WinProbability;
                settings.ExpectedRewardRisk = options.RewardRisk;
                settings.TradesPerAccountPerDay = options.MaxDailyTrades;
                settings.MaxAccountsAcrossFirms = Math.Max(25, options.Accounts);
                settings.StaleAfterSeconds = 86400; // virtual broker feed; live is 90s
                engine.UpdateSettings(settings);
                engine.UpdateRiskBands(new RiskBands(25000,
                    options.NormalMinimum25K, options.RecoveryMinimum25K,
                    options.EvalMax25K, options.FundedMax25K,
                    options.SafetyReserve25K));

                int groups = (options.Accounts + 9) / 10;
                var ids = new List<string>();
                ids.Add(DefaultProfiles.LucidFlex25K().Id);
                for (int group = 2; group <= groups; group++)
                {
                    var p = SyntheticFirm(DefaultProfiles.LucidFlex25K(), group);
                    engine.AddSyntheticFirm(p); // never a verified live profile
                    ids.Add(p.Id);
                }

                for (int i = 0; i < options.Accounts; i++)
                {
                    string profileId = ids[i / 10];
                    AccountRecord a = NewSyntheticAccount(nextId++, profileId, first);
                    engine.Register(a);
                    engine.RecordSyntheticEvaluationFee(options.EvalFee);
                    engine.ConfirmSimulatedAccount(a.Id, first);
                    engine.SetManualPause(a.Id, false);
                    registeredOn[a.Id] = first;
                    MonthlyStats month = Month(result, first);
                    month.Evaluations++;
                    month.Fees += options.EvalFee;
                }
                engine.ArmSimulation();

                DateTime tradingDay = first;
                for (int dayIndex = 0; dayIndex < options.Days; dayIndex++)
                {
                    string dayKey = tradingDay.ToString("yyyy-MM-dd");
                    engine.BeginTradingDay(dayKey, tradingDay);
                    EngineState before = engine.Snapshot();

                    foreach (AccountRecord a in before.Accounts.ToArray())
                    {
                        if (a.Status == AccountStatus.PassedReview)
                        {
                            try
                            {
                                engine.PromotePassedEvaluation(a.Id, tradingDay);
                                durationsToPass.Add((int)(tradingDay -
                                    registeredOn[a.Id]).TotalDays);
                                fundedOn[a.Id] = tradingDay;
                                engine.ConfirmSimulatedAccount(a.Id, tradingDay);
                                engine.SetManualPause(a.Id, false);
                            }
                            catch (InvalidOperationException)
                            {
                                // Funded firm capacity exhausted: leave paused.
                            }
                        }
                        else if (a.Status == AccountStatus.PayoutReview)
                        {
                            FirmProfile profile = before.Firms.First(p => p.Id == a.ProfileId);
                            decimal amount = AccountRules.AvailablePayout(a, profile);
                            try
                            {
                                decimal received = engine.RecordReviewedPayout(
                                    a.Id, amount, tradingDay);
                                MonthlyStats month = Month(result, tradingDay);
                                month.Payouts++;
                                month.PayoutsNet += received;
                                if (payoutAccounts.Add(a.Id))
                                {
                                    DateTime start;
                                    if (fundedOn.TryGetValue(a.Id, out start))
                                        durationsToPayout.Add((int)(tradingDay - start).TotalDays);
                                }
                                engine.ConfirmSimulatedAccount(a.Id, tradingDay);
                                engine.SetManualPause(a.Id, false);
                            }
                            catch (InvalidOperationException)
                            {
                                // Not eligible anymore: leave paused.
                            }
                        }
                        else if (a.Status == AccountStatus.Failed)
                        {
                            try
                            {
                                engine.MarkClosed(a.Id);
                                EngineState snapshot = engine.Snapshot();
                                if (snapshot.SimulationBankroll >= options.EvalFee)
                                {
                                    AccountRecord replacement = NewSyntheticAccount(
                                        nextId++, a.ProfileId, tradingDay);
                                    engine.Register(replacement);
                                    engine.RecordSyntheticEvaluationFee(options.EvalFee);
                                    engine.ConfirmSimulatedAccount(replacement.Id, tradingDay);
                                    engine.SetManualPause(replacement.Id, false);
                                    registeredOn[replacement.Id] = tradingDay;
                                    MonthlyStats month = Month(result, tradingDay);
                                    month.Evaluations++;
                                    month.Fees += options.EvalFee;
                                }
                            }
                            catch (InvalidOperationException)
                            {
                                result.Ruined = true;
                            }
                        }
                    }

                    for (int i = 0; i < options.SignalsPerDay; i++)
                    {
                        DateTime utc = tradingDay.AddMinutes(i * 5);
                        decimal stop = 20m + (decimal)rng.Next(10, 41);
                        var signal = new TradeSignal
                        {
                            Id = "run" + runIndex + "-d" + dayIndex + "-s" + i,
                            StrategyId = "SYNTHETIC-STRATEGY",
                            Instrument = "MNQ",
                            ExposureGroup = "NQ",
                            TradingDay = dayKey,
                            Direction = rng.Next(2) == 0
                                ? TradeSide.Long : TradeSide.Short,
                            CreatedUtc = utc,
                            StopPoints = stop,
                            TargetPoints = stop * options.RewardRisk,
                            TickSize = 0.25m,
                            PointValue = 2m,
                            RoundTripCommissionPerContract = 1.50m,
                            ExpectedSlippageTicksPerSide = 2m,
                            SessionAndNewsVerified = true,
                            HasCalibratedWinProbability = false
                        };
                        RouteDecision allocation = engine.Route(signal);
                        if (!allocation.Accepted) continue;
                        bool won = rng.NextDouble() < (double)options.WinProbability;
                        decimal grossPer = won ? signal.TargetPoints * signal.PointValue
                            : -signal.StopPoints * signal.PointValue;
                        decimal allCosts = signal.RoundTripCommissionPerContract
                            + 2m * signal.ExpectedSlippageTicksPerSide
                                * signal.TickSize * signal.PointValue;
                        decimal realized = allocation.Contracts * (grossPer - allCosts);
                        engine.CompleteSyntheticTrade(allocation.ReservationId,
                            realized, utc.AddSeconds(30));
                    }
                    tradingDay = NextWeekday(tradingDay);
                }
                // Finalize last trading day so pass/payout gates can be evaluated.
                engine.BeginTradingDay(tradingDay.ToString("yyyy-MM-dd"), tradingDay);
                EngineState finalState = engine.Snapshot();
                result.Evaluations = finalState.EvaluationPurchases;
                result.Passed = finalState.PassedEvaluations;
                result.PayoutCycles = finalState.CompletedPayoutCycles;
                result.AccountsWithPayout = payoutAccounts.Count;
                result.CompletedTrades = finalState.CompletedTrades;
                result.ReceivedSignals = finalState.ReceivedSignals;
                result.AllocatedSignals = finalState.AllocatedSignals;
                result.NetPayouts = finalState.TotalPayoutsNet;
                result.Fees = finalState.TotalEvaluationFees;
                result.MeanDaysToPass = durationsToPass.Count == 0 ? 0m
                    : (decimal)durationsToPass.Average();
                result.MeanDaysFundedToPayout = durationsToPayout.Count == 0 ? 0m
                    : (decimal)durationsToPayout.Average();
                result.SimulationDays = options.Days;
                result.Ruined = result.Ruined
                    || (finalState.SimulationBankroll < options.EvalFee
                        && finalState.Accounts.All(a => a.Status != AccountStatus.Active
                            && a.Status != AccountStatus.PassedReview));
            }
            return result;
        }
    }

    public static class Program
    {
        private static string Get(string[] args, string name, string fallback)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == name) return args[i + 1];
            return fallback;
        }

        private static int IntOption(string[] args, string name, int fallback)
        {
            return int.Parse(Get(args, name, fallback.ToString()), CultureInfo.InvariantCulture);
        }
        private static decimal DecimalOption(string[] args, string name, decimal fallback)
        {
            return decimal.Parse(Get(args, name,
                fallback.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
        }
        private static decimal Average(IEnumerable<decimal> values)
        {
            return values.DefaultIfEmpty(0m).Average();
        }

        public static int Main(string[] args)
        {
            try
            {
                if (args.Contains("--self-test"))
                {
                    SelfTests.RunAll();
                    return 0;
                }
                var options = new Scenario
                {
                    Accounts = IntOption(args, "--accounts", 5),
                    Days = IntOption(args, "--days", 30),
                    SignalsPerDay = IntOption(args, "--signals", 24),
                    Runs = IntOption(args, "--runs", 10),
                    Seed = IntOption(args, "--seed", 417),
                    WinProbability = DecimalOption(args, "--win-prob", 0.46m),
                    RewardRisk = DecimalOption(args, "--rr", 1.5m),
                    EvalFee = DecimalOption(args, "--eval-fee", 56m),
                    StartingBankroll = DecimalOption(args, "--bankroll", 10000m),
                    MaxDailyTrades = IntOption(args, "--trades-per-account", 1),
                    EvaluationRiskFraction = DecimalOption(args, "--eval-risk", 0.50m),
                    FundedRiskFraction = DecimalOption(args, "--funded-risk", 0.25m),
                    NormalMinimum25K = DecimalOption(args, "--normal-min", 200m),
                    RecoveryMinimum25K = DecimalOption(args, "--recovery-min", 100m),
                    EvalMax25K = DecimalOption(args, "--eval-max", 500m),
                    FundedMax25K = DecimalOption(args, "--funded-max", 400m),
                    SafetyReserve25K = DecimalOption(args, "--reserve", 50m)
                };
                if (options.Accounts < 1 || options.Accounts > 100 ||
                    options.Days < 1 || options.Runs < 1 || options.Runs > 1000 ||
                    options.SignalsPerDay < 1 || options.SignalsPerDay > 1000 ||
                    options.MaxDailyTrades < 1 ||
                    options.WinProbability < 0 || options.WinProbability > 1 ||
                    options.RewardRisk <= 0 || options.EvalFee < 0 ||
                    options.StartingBankroll < 0 ||
                    options.EvaluationRiskFraction <= 0 ||
                    options.EvaluationRiskFraction > 1 ||
                    options.FundedRiskFraction <= 0 ||
                    options.FundedRiskFraction > 1 ||
                    options.RecoveryMinimum25K <= 0 ||
                    options.NormalMinimum25K < options.RecoveryMinimum25K ||
                    options.EvalMax25K <= 0 || options.FundedMax25K <= 0 ||
                    options.SafetyReserve25K < 0)
                    throw new ArgumentException("Invalid scenario arguments");
                if (options.StartingBankroll < options.Accounts * options.EvalFee)
                    throw new ArgumentException("Initial bankroll cannot purchase accounts");

                string historicalCsv = Get(args, "--csv", "");
                if (!String.IsNullOrWhiteSpace(historicalCsv))
                {
                    SimResult replay = CsvReplay.Run(options, historicalCsv);
                    Console.WriteLine("NORMALIZED HISTORICAL SIGNAL REPLAY — NO LIVE BROKER ORDERS");
                    Console.WriteLine("Signals=" + replay.ReceivedSignals
                        + " Allocated=" + replay.AllocatedSignals
                        + " Utilization=" + replay.Utilization.ToString("F2") + "%"
                        + " Trades=" + replay.CompletedTrades);
                    Console.WriteLine("Evaluations=" + replay.Evaluations
                        + " Passed=" + replay.Passed
                        + " PayoutCycles=" + replay.PayoutCycles);
                    Console.WriteLine("Net payouts=$" + replay.NetPayouts.ToString("F2")
                        + " Eval fees=$" + replay.Fees.ToString("F2")
                        + " Net profit=$" + replay.NetProfit.ToString("F2")
                        + " ROI=" + replay.RoiPercent.ToString("F2") + "%");
                    foreach (var item in replay.Months.OrderBy(x => x.Key))
                        Console.WriteLine(item.Key + " evals=" + item.Value.Evaluations
                            + " payouts=" + item.Value.Payouts
                            + " profit=$" + item.Value.Profit.ToString("F2"));
                    return 0;
                }

                if (args.Contains("--sweep"))
                {
                    ScenarioSweep.Run(options);
                    return 0;
                }

                var outcomes = new List<SimResult>();
                for (int run = 0; run < options.Runs; run++)
                    outcomes.Add(MonteCarlo.Run(options, run));

                Console.WriteLine("SYNTHETIC MONTE CARLO - NOT VERIFIED PROP RETURNS");
                Console.WriteLine("Accounts=" + options.Accounts
                    + " Runs=" + options.Runs + " TradingDays=" + options.Days
                    + " Signals/Day=" + options.SignalsPerDay
                    + " P(win)=" + options.WinProbability
                    + " R:R=" + options.RewardRisk
                    + " Seed=" + options.Seed
                    + " EvalRisk=" + options.EvaluationRiskFraction
                    + " FundedRisk=" + options.FundedRiskFraction
                    + " NormalMin=" + options.NormalMinimum25K
                    + " RecoveryMin=" + options.RecoveryMinimum25K);
                Console.WriteLine("Mean evaluations purchased: " +
                    Average(outcomes.Select(x => (decimal)x.Evaluations)).ToString("F2"));
                Console.WriteLine("Mean evaluation pass rate: " +
                    Average(outcomes.Select(x => x.PassRate)).ToString("F2") + "%");
                Console.WriteLine("Mean funded-to-first-payout rate: " +
                    Average(outcomes.Select(x => x.FundedToPayoutRate)).ToString("F2") + "%");
                Console.WriteLine("Mean evaluation-to-payout rate: " +
                    Average(outcomes.Select(x => x.OverallPayoutRate)).ToString("F2") + "%");
                Console.WriteLine("Mean payout cycles: " +
                    Average(outcomes.Select(x => (decimal)x.PayoutCycles)).ToString("F2"));
                Console.WriteLine("Mean trades: " +
                    Average(outcomes.Select(x => (decimal)x.CompletedTrades)).ToString("F2"));
                Console.WriteLine("Mean signal utilization: " +
                    Average(outcomes.Select(x => x.Utilization)).ToString("F2") + "%");
                Console.WriteLine("Mean days to pass: " +
                    Average(outcomes.Select(x => x.MeanDaysToPass)).ToString("F2"));
                Console.WriteLine("Mean days funded-to-first-payout: " +
                    Average(outcomes.Select(x => x.MeanDaysFundedToPayout)).ToString("F2"));
                Console.WriteLine("Mean net payouts: $" +
                    Average(outcomes.Select(x => x.NetPayouts)).ToString("F2"));
                Console.WriteLine("Mean fees: $" +
                    Average(outcomes.Select(x => x.Fees)).ToString("F2"));
                Console.WriteLine("Mean net profit: $" +
                    Average(outcomes.Select(x => x.NetProfit)).ToString("F2"));
                Console.WriteLine("Mean NET ROI: " +
                    Average(outcomes.Select(x => x.RoiPercent)).ToString("F2") + "%");
                Console.WriteLine("Bankroll ruin runs: " + outcomes.Count(x => x.Ruined)
                    + "/" + outcomes.Count);
                Console.WriteLine("100% ROI target achieved: " +
                    outcomes.Count(x => x.RoiPercent >= 100m)
                    + "/" + outcomes.Count);

                var monthly = outcomes.SelectMany(x => x.Months)
                    .GroupBy(x => x.Key)
                    .OrderBy(x => x.Key);
                foreach (var entry in monthly)
                {
                    Console.WriteLine(entry.Key + " avg evals="
                        + Average(entry.Select(x => (decimal)x.Value.Evaluations)).ToString("F2")
                        + " avg payouts="
                        + Average(entry.Select(x => (decimal)x.Value.Payouts)).ToString("F2")
                        + " avg monthly net=$"
                        + Average(entry.Select(x => x.Value.Profit)).ToString("F2"));
                }
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("SIMULATOR FAILED CLOSED: " + error);
                return 1;
            }
        }
    }
}
