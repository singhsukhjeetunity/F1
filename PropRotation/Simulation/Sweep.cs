// PropRotation/Simulation/Sweep.cs
// Experimental synthetic scenario search, NOT strategy optimization.
// Uses the same core decision engine; compares synthetic assumptions.
using System;
using System.Collections.Generic;
using System.Linq;

namespace PropRotation.Simulation
{
    public sealed class SweepResult
    {
        public decimal EvalRiskFraction;
        public decimal FundedRiskFraction;
        public decimal RecoveryMinimum;
        public int TradesPerAccount;
        public decimal Roi;
        public decimal PayoutRate;
        public decimal Utilization;
        public decimal RuinFraction;
        public decimal Profit;
    }

    public static class ScenarioSweep
    {
        private static Scenario Copy(Scenario x)
        {
            return new Scenario
            {
                Accounts = x.Accounts, Days = x.Days,
                SignalsPerDay = x.SignalsPerDay, Runs = x.Runs,
                Seed = x.Seed, WinProbability = x.WinProbability,
                RewardRisk = x.RewardRisk, EvalFee = x.EvalFee,
                StartingBankroll = x.StartingBankroll,
                MaxDailyTrades = x.MaxDailyTrades,
                EvaluationRiskFraction = x.EvaluationRiskFraction,
                FundedRiskFraction = x.FundedRiskFraction,
                NormalMinimum25K = x.NormalMinimum25K,
                RecoveryMinimum25K = x.RecoveryMinimum25K,
                EvalMax25K = x.EvalMax25K,
                FundedMax25K = x.FundedMax25K,
                SafetyReserve25K = x.SafetyReserve25K
            };
        }

        private static decimal ValidRisk(decimal fraction)
        {
            return Math.Min(1m, Math.Max(0.01m, fraction));
        }

        public static void Run(Scenario baseline)
        {
            var rows = new List<SweepResult>();
            decimal[] evaluation = new[]
            {
                ValidRisk(baseline.EvaluationRiskFraction * 0.6m),
                baseline.EvaluationRiskFraction,
                ValidRisk(baseline.EvaluationRiskFraction * 1.4m)
            }.Distinct().ToArray();
            decimal[] funded = new[]
            {
                ValidRisk(baseline.FundedRiskFraction * 0.6m),
                baseline.FundedRiskFraction,
                ValidRisk(baseline.FundedRiskFraction * 1.4m)
            }.Distinct().ToArray();
            decimal[] recovery = new[]
            {
                Math.Max(1m, baseline.RecoveryMinimum25K * 0.75m),
                baseline.RecoveryMinimum25K
            }.Distinct().ToArray();
            int[] dailyTrades = new[]
            {
                baseline.MaxDailyTrades,
                baseline.MaxDailyTrades + 1
            }.Distinct().ToArray();

            foreach (decimal evalRisk in evaluation)
            foreach (decimal fundedRisk in funded)
            foreach (decimal minRecovery in recovery)
            foreach (int trades in dailyTrades)
            {
                Scenario scenario = Copy(baseline);
                scenario.EvaluationRiskFraction = evalRisk;
                scenario.FundedRiskFraction = fundedRisk;
                scenario.RecoveryMinimum25K = minRecovery;
                scenario.MaxDailyTrades = trades;

                var results = new List<SimResult>();
                for (int r = 0; r < scenario.Runs; r++)
                    results.Add(MonteCarlo.Run(scenario, r));

                rows.Add(new SweepResult
                {
                    EvalRiskFraction = evalRisk,
                    FundedRiskFraction = fundedRisk,
                    RecoveryMinimum = minRecovery,
                    TradesPerAccount = trades,
                    Roi = results.Average(x => x.RoiPercent),
                    Profit = results.Average(x => x.NetProfit),
                    PayoutRate = results.Average(x => x.OverallPayoutRate),
                    Utilization = results.Average(x => x.Utilization),
                    RuinFraction = (decimal)results.Count(x => x.Ruined) / results.Count
                });
            }
            Console.WriteLine("SYNTHETIC RISK SWEEP; scenario-only, NOT a deployable optimum.");
            Console.WriteLine("Variants tested: " + rows.Count
                + " | Runs per variant: " + baseline.Runs);
            Console.WriteLine("Top 10 by average NET ROI (including negative results):");
            foreach (SweepResult x in rows
                .OrderByDescending(x => x.Roi)
                .ThenBy(x => x.RuinFraction)
                .Take(10))
            {
                Console.WriteLine("eval=" + x.EvalRiskFraction
                    + " funded=" + x.FundedRiskFraction
                    + " recoveryMin=$" + x.RecoveryMinimum
                    + " dailyCap=" + x.TradesPerAccount
                    + " ROI=" + x.Roi.ToString("F2") + "%"
                    + " payout=" + x.PayoutRate.ToString("F2") + "%"
                    + " utilization=" + x.Utilization.ToString("F2") + "%"
                    + " ruin=" + (100m*x.RuinFraction).ToString("F2") + "%"
                    + " meanProfit=$" + x.Profit.ToString("F2"));
            }
            Console.WriteLine("No optimization transfers to live rules without real signals, fees, firm and execution verification.");
        }
    }
}
