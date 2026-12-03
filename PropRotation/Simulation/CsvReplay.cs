// PropRotation/Simulation/CsvReplay.cs
// Normalized historical SIGNAL export replay. Same RotationEngine as synthetic.
// CSV outcomes represent gross realized R per one-contract stop distance.
// This is NOT an NT8 export parser for arbitrary NinjaTrader report formats.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Globalization;
using System.Collections.Generic;
using PropRotation.Core;

namespace PropRotation.Simulation
{
    public sealed class HistoricalSignal
    {
        public TradeSignal Signal;
        public decimal RealizedR;
    }

    public static class CsvReplay
    {
        private static List<string> Fields(string row)
        {
            var parts = new List<string>();
            var current = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < row.Length; i++)
            {
                char ch = row[i];
                if (ch == '"')
                {
                    if (quoted && i + 1 < row.Length && row[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else quoted = !quoted;
                }
                else if (ch == ',' && !quoted)
                {
                    parts.Add(current.ToString().Trim());
                    current.Clear();
                }
                else current.Append(ch);
            }
            if (quoted) throw new FormatException("Unterminated quoted CSV field");
            parts.Add(current.ToString().Trim());
            return parts;
        }

        private static decimal Number(string text)
        {
            return decimal.Parse(text, NumberStyles.Number |
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture);
        }

        public static List<HistoricalSignal> Read(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Signal CSV missing", path);
            string[] lines = File.ReadAllLines(path);
            if (lines.Length < 2) throw new FormatException("CSV has no signals");
            List<string> header = Fields(lines[0]);
            string[] required = {
                "signal_id", "utc_timestamp", "trading_day", "instrument",
                "exposure_group", "direction", "stop_points", "target_points",
                "point_value", "tick_size", "commission_rt",
                "slippage_ticks_side", "realized_r"
            };
            var indexes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < header.Count; i++)
                if (!indexes.ContainsKey(header[i])) indexes.Add(header[i], i);
            foreach (string col in required)
                if (!indexes.ContainsKey(col))
                    throw new FormatException("Required CSV field missing: " + col);
            var results = new List<HistoricalSignal>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            for (int line = 1; line < lines.Length; line++)
            {
                if (String.IsNullOrWhiteSpace(lines[line])) continue;
                List<string> data = Fields(lines[line]);
                if (data.Count != header.Count)
                    throw new FormatException("Field count differs on line " + (line + 1));
                Func<string, string> v = name => data[indexes[name]];
                string id = v("signal_id");
                if (id.Length == 0 || !seen.Add(id))
                    throw new FormatException("Missing/duplicate signal ID at line " + (line+1));
                DateTime utc = DateTime.Parse(v("utc_timestamp"),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
                if (utc.Kind != DateTimeKind.Utc)
                    throw new FormatException("Bad UTC timestamp on line " + (line+1));
                string direction = v("direction").ToUpperInvariant();
                if (direction != "LONG" && direction != "SHORT")
                    throw new FormatException("Direction must be LONG or SHORT");
                var s = new TradeSignal
                {
                    Id = id, StrategyId = "CSV-REPLAY", Instrument = v("instrument"),
                    ExposureGroup = v("exposure_group"),
                    TradingDay = v("trading_day"),
                    Direction = direction == "LONG" ? TradeSide.Long : TradeSide.Short,
                    CreatedUtc = utc,
                    StopPoints = Number(v("stop_points")),
                    TargetPoints = Number(v("target_points")),
                    PointValue = Number(v("point_value")),
                    TickSize = Number(v("tick_size")),
                    RoundTripCommissionPerContract = Number(v("commission_rt")),
                    ExpectedSlippageTicksPerSide = Number(v("slippage_ticks_side")),
                    SessionAndNewsVerified = true // historical INPUT must be pre-filtered
                };
                decimal rValue = Number(v("realized_r"));
                if (s.StopPoints <= 0 || s.TargetPoints <= 0 ||
                    s.TickSize <= 0 || s.PointValue <= 0 ||
                    s.Instrument == "" || s.ExposureGroup == "" ||
                    s.RoundTripCommissionPerContract < 0 ||
                    s.ExpectedSlippageTicksPerSide < 0)
                    throw new FormatException("Invalid signal data on line " + (line+1));
                if (s.TradingDay.Length != 10)
                    throw new FormatException("Use ISO yyyy-MM-dd trading_day");
                results.Add(new HistoricalSignal
                {
                    Signal = s, RealizedR = rValue
                });
            }
            return results
                .OrderBy(x => x.Signal.CreatedUtc)
                .ThenBy(x => x.Signal.Id, StringComparer.Ordinal)
                .ToList();
        }

        private static AccountRecord Account(int n, string profileId)
        {
            return new AccountRecord
            {
                Id = "REPLAY-" + n.ToString("D3"),
                BrokerAccountId = "REPLAY-" + n.ToString("D3"),
                ProfileId = profileId,
                Stage = AccountStage.Evaluation,
                InitialBalance = 25000m,
                Balance = 25000m, Equity = 25000m,
                DrawdownFloor = 24000m,
                PeakEndOfDayBalance = 25000m,
                PeakIntradayEquity = 25000m,
                BrokerPermittedMicroContracts = 20,
                FrozenScalingMicroContracts = 10,
                OpenSide = TradeSide.Flat
            };
        }

        public static SimResult Run(Scenario options, string input)
        {
            List<HistoricalSignal> signals = Read(input);
            var result = new SimResult();
            var payoutAccountIds = new HashSet<string>(StringComparer.Ordinal);
            using (var engine = new RotationEngine(
                new MemoryStore(DefaultProfiles.CreateSimulationDefaults())))
            {
                engine.ConfigureSimulationBankroll(options.StartingBankroll);
                EngineSettings settings = engine.Snapshot().Settings;
                settings.StaleAfterSeconds = 86400;
                settings.EvaluationRiskFraction = options.EvaluationRiskFraction;
                settings.FundedRiskFraction = options.FundedRiskFraction;
                settings.TradesPerAccountPerDay = options.MaxDailyTrades;
                settings.MaxAccountsAcrossFirms = Math.Max(25, options.Accounts);
                engine.UpdateSettings(settings);
                engine.UpdateRiskBands(new RiskBands(25000,
                    options.NormalMinimum25K, options.RecoveryMinimum25K,
                    options.EvalMax25K, options.FundedMax25K,
                    options.SafetyReserve25K));
                var profileIds = new List<string> { DefaultProfiles.LucidFlex25K().Id };
                for (int group = 2; group <= (options.Accounts + 9)/10; group++)
                {
                    FirmProfile p = DefaultProfiles.LucidFlex25K();
                    p.Id = "SYNTHETIC-CSV-" + group;
                    p.Firm = "SYNTHETIC-CSV-" + group;
                    p.Version = "SIMULATION-ONLY";
                    p.OfficialRulesUrl = "";
                    engine.AddSyntheticFirm(p);
                    profileIds.Add(p.Id);
                }
                DateTime start = signals[0].Signal.CreatedUtc;
                int nextId = 1;
                for (int i = 0; i < options.Accounts; i++)
                {
                    AccountRecord account = Account(nextId++, profileIds[i/10]);
                    engine.Register(account);
                    engine.RecordSyntheticEvaluationFee(options.EvalFee);
                    engine.ConfirmSimulatedAccount(account.Id, start);
                    engine.SetManualPause(account.Id, false);
                    string startingMonth = start.ToString("yyyy-MM");
                    if (!result.Months.ContainsKey(startingMonth))
                        result.Months.Add(startingMonth, new MonthlyStats());
                    var month = result.Months[start.ToString("yyyy-MM")];
                    month.Evaluations++;
                    month.Fees += options.EvalFee;
                }
                engine.ArmSimulation();
                string currentDay = "";
                foreach (HistoricalSignal h in signals)
                {
                    var signal = h.Signal;
                    if (signal.TradingDay != currentDay)
                    {
                        currentDay = signal.TradingDay;
                        engine.BeginTradingDay(currentDay, signal.CreatedUtc);
                        EngineState snap = engine.Snapshot();
                        foreach (AccountRecord a in snap.Accounts)
                        {
                            if (a.Status == AccountStatus.PassedReview)
                            {
                                try
                                {
                                    engine.PromotePassedEvaluation(a.Id, signal.CreatedUtc);
                                    engine.ConfirmSimulatedAccount(a.Id, signal.CreatedUtc);
                                    engine.SetManualPause(a.Id, false);
                                }
                                catch (InvalidOperationException) { }
                            }
                            else if (a.Status == AccountStatus.PayoutReview)
                            {
                                try
                                {
                                    FirmProfile p = snap.Firms.First(f => f.Id == a.ProfileId);
                                    decimal request = AccountRules.AvailablePayout(a, p);
                                    decimal cash = engine.RecordReviewedPayout(
                                        a.Id, request, signal.CreatedUtc);
                                    string month = signal.CreatedUtc.ToString("yyyy-MM");
                                    if (!result.Months.ContainsKey(month))
                                        result.Months.Add(month, new MonthlyStats());
                                    result.Months[month].Payouts++;
                                    result.Months[month].PayoutsNet += cash;
                                    payoutAccountIds.Add(a.Id);
                                    engine.ConfirmSimulatedAccount(a.Id, signal.CreatedUtc);
                                    engine.SetManualPause(a.Id, false);
                                }
                                catch (InvalidOperationException) { }
                            }
                            else if (a.Status == AccountStatus.Failed)
                            {
                                engine.MarkClosed(a.Id);
                                if (engine.Snapshot().SimulationBankroll >= options.EvalFee)
                                {
                                    var replacement = Account(nextId++, a.ProfileId);
                                    engine.Register(replacement);
                                    engine.RecordSyntheticEvaluationFee(options.EvalFee);
                                    engine.ConfirmSimulatedAccount(replacement.Id, signal.CreatedUtc);
                                    engine.SetManualPause(replacement.Id, false);
                                    string month = signal.CreatedUtc.ToString("yyyy-MM");
                                    if (!result.Months.ContainsKey(month))
                                        result.Months.Add(month, new MonthlyStats());
                                    result.Months[month].Evaluations++;
                                    result.Months[month].Fees += options.EvalFee;
                                }
                            }
                        }
                    }
                    RouteDecision route = engine.Route(signal);
                    if (!route.Accepted) continue;
                    decimal grossPerContract = h.RealizedR *
                        signal.StopPoints * signal.PointValue;
                    decimal costsPerContract = signal.RoundTripCommissionPerContract
                        + 2m * signal.ExpectedSlippageTicksPerSide *
                          signal.TickSize * signal.PointValue;
                    decimal netPnl = route.Contracts *
                        (grossPerContract - costsPerContract);
                    engine.CompleteSyntheticTrade(route.ReservationId, netPnl,
                        signal.CreatedUtc.AddSeconds(30));
                }
                // Close out the final observed session. Final-day pass/
                // payout-ready states remain in manual-review status;
                // they are NOT automatically converted to cash.
                DateTime lastUtc = signals[signals.Count - 1].Signal.CreatedUtc;
                DateTime following = lastUtc.AddDays(1);
                engine.BeginTradingDay(following.ToString("yyyy-MM-dd"),
                    following);
                EngineState final = engine.Snapshot();
                result.Evaluations = final.EvaluationPurchases;
                result.Passed = final.PassedEvaluations;
                result.PayoutCycles = final.CompletedPayoutCycles;
                result.AccountsWithPayout = payoutAccountIds.Count;
                result.CompletedTrades = final.CompletedTrades;
                result.ReceivedSignals = final.ReceivedSignals;
                result.AllocatedSignals = final.AllocatedSignals;
                result.NetPayouts = final.TotalPayoutsNet;
                result.Fees = final.TotalEvaluationFees;
                result.Ruined = final.SimulationBankroll < options.EvalFee &&
                    final.Accounts.All(a => a.Status != AccountStatus.Active);
            }
            return result;
        }
    }
}
