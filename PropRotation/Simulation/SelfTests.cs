// PropRotation/Simulation/SelfTests.cs
// Framework-free deterministic tests; run: dotnet run -- --self-test.
using System;
using System.IO;
using System.Linq;
using PropRotation.Core;

namespace PropRotation.Simulation
{
    public static class SelfTests
    {
        private static int count;
        private static readonly DateTime Day1 =
            new DateTime(2026, 6, 1, 13, 0, 0, DateTimeKind.Utc);

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception("ASSERTION FAILED: " + message);
            count++;
        }

        private static AccountRecord Account(string id,
            AccountStage stage = AccountStage.Evaluation, decimal balance = 25000m,
            decimal floor = 24000m)
        {
            return new AccountRecord
            {
                Id = id, BrokerAccountId = "BROKER-" + id,
                ProfileId = DefaultProfiles.LucidFlex25K().Id,
                Stage = stage, InitialBalance = 25000m,
                Balance = balance, Equity = balance,
                DrawdownFloor = floor,
                PeakEndOfDayBalance = Math.Max(25000m, balance),
                PeakIntradayEquity = Math.Max(25000m, balance),
                BrokerPermittedMicroContracts =
                    stage == AccountStage.Funded ? 10 : 20,
                FrozenScalingMicroContracts = 10,
                DailyLossLimit = 0,
                OpenSide = TradeSide.Flat
            };
        }

        private static RotationEngine Setup(int n)
        {
            var engine = new RotationEngine(new MemoryStore(
                DefaultProfiles.CreateSimulationDefaults()));
            for (int i = 0; i < n; i++)
            {
                var a = Account("A" + (i+1));
                engine.Register(a);
                engine.ConfirmSimulatedAccount(a.Id, Day1);
                engine.SetManualPause(a.Id, false);
            }
            engine.BeginTradingDay("2026-06-01", Day1);
            engine.ArmSimulation();
            return engine;
        }

        private static TradeSignal Signal(string key, DateTime when,
            TradeSide direction = TradeSide.Long, decimal stop = 20m)
        {
            return new TradeSignal
            {
                Id = key, StrategyId = "synthetic-unit-test", Instrument = "MNQ",
                ExposureGroup = "NQ", TradingDay = when.ToString("yyyy-MM-dd"),
                CreatedUtc = when, Direction = direction, StopPoints = stop,
                TargetPoints = stop * 1.5m, TickSize = 0.25m,
                PointValue = 2m, RoundTripCommissionPerContract = 1.50m,
                ExpectedSlippageTicksPerSide = 2m,
                SessionAndNewsVerified = true
            };
        }

        private static void TestDiscoveryXmlRestart()
        {
            string dir = Path.Combine(Path.GetTempPath(), "f1-discovery-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "state.xml");
            string[] keys = { "A :: 101", "A :: 102", "B :: 101", "B :: 102" };
            string eval = DefaultProfiles.LucidFlex25K().Id;
            string funded = DefaultProfiles.Lucid25KCheckout(true, false).Id;
            try
            {
                var rows = AccountDiscovery.Discover(keys, new AccountRecord[0]);
                using (var engine = new RotationEngine(new AtomicXmlStore(file)))
                {
                    foreach (var account in AccountDiscovery.PrepareDisabled(
                        rows.Where(x => x.Connection == "A"), eval, AccountStage.Evaluation))
                        engine.Register(account);
                    foreach (var account in AccountDiscovery.PrepareDisabled(
                        rows.Where(x => x.Connection == "B"), funded, AccountStage.Funded))
                        engine.Register(account);
                }
                using (var reopened = new RotationEngine(new AtomicXmlStore(file)))
                {
                    var saved = reopened.Snapshot().Accounts;
                    Assert(saved.Count == 4 && saved.All(a => a.Status == AccountStatus.Paused &&
                        !a.ManuallyEnabled && !a.LocalSimApproved && !a.BrokerReconciled &&
                        !a.BrokerDataAuthoritative && a.BrokerPermittedMicroContracts == 0),
                        "XML restart keeps all four external accounts disabled");
                    var again = AccountDiscovery.Discover(Enumerable.Reverse(keys).Concat(keys), saved);
                    Assert(again.Count == 4 && again.All(x => x.Tracked && (x.Connection == "A"
                        ? x.ProfileId == eval && x.Stage == AccountStage.Evaluation
                        : x.Connection == "B" && x.ProfileId == funded && x.Stage == AccountStage.Funded)),
                        "same account names retain independent connection mappings after XML restart");
                    Assert(AccountDiscovery.PrepareDisabled(again, eval, AccountStage.Evaluation).Count == 0,
                        "repeat bulk selection cannot reassign tracked accounts");
                    Assert(!AccountDiscovery.Discover(new[] { "Renamed :: 101" }, saved).Single().Tracked,
                        "renamed external connection requires separate review");
                }
            }
            finally { Directory.Delete(dir, true); }
        }

        private static void TestReadOnlyMultiConnectionDiscovery()
        {
            string[] listed = {
                "Login-A :: 25001", "Login-A :: 25002",
                "Login-B :: 25003", "Login-B :: 25004"
            };
            var found=AccountDiscovery.Discover(listed,new AccountRecord[0]);
            Assert(found.Count==4 &&
                found.Count(x=>x.Connection=="Login-A")==2 &&
                found.Count(x=>x.Connection=="Login-B")==2,
                "discovery preserves two separate accounts per broker connection");
            var planned=AccountDiscovery.PrepareDisabled(found,
                DefaultProfiles.LucidFlex25K().Id,AccountStage.Evaluation);
            Assert(planned.Count==4 &&
                planned.All(x=>x.Status==AccountStatus.Paused &&
                    !x.ManuallyEnabled && !x.LocalSimApproved &&
                    !x.BrokerDataAuthoritative && !x.BrokerReconciled),
                "bulk registration planner never authorizes execution");
            var store=new MemoryStore(DefaultProfiles.CreateSimulationDefaults());
            using(var engine=new RotationEngine(store))
            {
                foreach(var a in planned) engine.Register(a);
                Assert(engine.Snapshot().Accounts.Count==4,
                    "four distinct accounts register under the same firm plan");
            }
            using(var next=new RotationEngine(store))
            {
                var persisted=next.Snapshot().Accounts;
                Assert(persisted.Count==4 &&
                    AccountDiscovery.Discover(listed,persisted).All(x=>x.Tracked),
                    "restart retains accounts and prevents discovery duplicates");
            }
            Assert(AccountDiscovery.ConnectionOf("Login A :: 123")=="Login A" &&
                AccountDiscovery.AccountOf("Login A :: 123")=="123",
                "discovery does not confuse connection names with broker IDs");
        }

        private static void TestDuplicateAndRotation()
        {
            using (var engine = Setup(2))
            {
                RouteDecision first = engine.Route(Signal("first", Day1));
                Assert(first.Accepted, "first signal accepted");
                Assert(first.AccountId == "A1", "stable deterministic first choice");
                Assert(engine.Route(Signal("first", Day1)).Accepted == false,
                    "duplicate signal cannot route");
                RouteDecision second = engine.Route(Signal("second", Day1.AddSeconds(1)));
                Assert(second.Accepted && second.AccountId == "A2",
                    "second unique signal must rotate to second account");
                Assert(!engine.Route(Signal("third", Day1.AddSeconds(2))).Accepted,
                    "daily cap and outstanding orders block third");
                var s = engine.Snapshot();
                Assert(s.Reservations.Count == 2 && s.AllocatedSignals == 2,
                    "one durable reservation per unique routed signal");
            }
        }

        private static void TestRiskAndContractCap()
        {
            using (var engine = Setup(1))
            {
                RouteDecision r = engine.Route(Signal("small-stop", Day1, TradeSide.Long, 2m));
                Assert(r.Accepted && r.Contracts == 20,
                    "firm eval 20 micros cap despite larger affordable quantity");
                Assert(r.ExecutableRisk <= r.RiskBudget,
                    "actual executable risk does not exceed budget");
            }
            using (var engine = new RotationEngine(new MemoryStore(
                DefaultProfiles.CreateSimulationDefaults())))
            {
                var parked = Account("low", AccountStage.Evaluation,
                    24070m, 24000m);
                engine.Register(parked);
                engine.ConfirmSimulatedAccount("low", Day1);
                engine.SetManualPause("low", false);
                engine.BeginTradingDay("2026-06-01", Day1);
                engine.ArmSimulation();
                Assert(!engine.Route(Signal("too-small", Day1)).Accepted,
                    "no forced contract below recovery risk");
            }
            using (var engine = new RotationEngine(new MemoryStore(
                DefaultProfiles.CreateSimulationDefaults())))
            {
                var recovery = Account("recover", AccountStage.Evaluation,
                    24480m, 24000m);
                engine.Register(recovery);
                engine.ConfirmSimulatedAccount("recover", Day1);
                engine.SetManualPause("recover", false);
                engine.BeginTradingDay("2026-06-01", Day1);
                engine.ArmSimulation();
                RouteDecision r = engine.Route(Signal("recovery", Day1,
                    TradeSide.Long, 90m));
                Assert(r.Accepted && r.Queue == RiskQueue.Recovery,
                    "classification uses rounded executable risk");
                Assert(r.Tier == 5, "recovery always last tier");
            }
        }

        private static void TestHedgingAndStaleness()
        {
            using (var engine = Setup(2))
            {
                Assert(engine.Route(Signal("long", Day1)).Accepted,
                    "baseline long allocated");
                Assert(!engine.Route(Signal("short", Day1.AddSeconds(1),
                    TradeSide.Short)).Accepted,
                    "opposing account reservations blocked globally");
            }
            using (var engine = Setup(1))
            {
                Assert(!engine.Route(Signal("stale", Day1.AddMinutes(5))).Accepted,
                    "broker state older than 90 seconds is fail-closed");
            }
        }

        private static void TestSafetyAndManualPause()
        {
            using (var engine = Setup(1))
            {
                engine.SetManualPause("A1", true);
                Assert(!engine.Route(Signal("pause", Day1)).Accepted,
                    "manual pause blocks trades");
                engine.SetManualPause("A1", false);
                engine.SetGlobalKill(true);
                Assert(!engine.Route(Signal("kill", Day1.AddSeconds(1))).Accepted,
                    "global kill blocks trades");
                engine.SetGlobalKill(false);
                Assert(!engine.Route(Signal("not-armed", Day1.AddSeconds(2))).Accepted,
                    "emergency reset never auto-arms");
                engine.ArmSimulation();
                Assert(engine.Route(Signal("armed", Day1.AddSeconds(3))).Accepted,
                    "explicit rearming required");
            }
            using (var engine = new RotationEngine(new MemoryStore(
                DefaultProfiles.CreateSimulationDefaults())))
            {
                engine.Register(Account("unverified"));
                engine.BeginTradingDay("2026-06-01", Day1);
                engine.ArmSimulation();
                Assert(!engine.Route(Signal("unknown-profile-permissions", Day1)).Accepted,
                    "unconfirmed account permissions fail closed");
            }
        }

        private static void TestRestartPersistence()
        {
            string dir = Path.Combine(Path.GetTempPath(),
                "prop-rotation-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "state.xml");
            try
            {
                using (var engine = new RotationEngine(new AtomicXmlStore(file)))
                {
                    engine.Register(Account("durable"));
                    engine.Register(Account("idle"));
                    engine.ConfirmSimulatedAccount("durable", Day1);
                    engine.ConfirmSimulatedAccount("idle", Day1);
                    engine.SetManualPause("durable", false);
                    engine.SetManualPause("idle", false);
                    engine.BeginTradingDay("2026-06-01", Day1);
                    engine.ArmSimulation();
                    Assert(engine.Route(Signal("persist-me", Day1)).Accepted,
                        "original route accepted");
                }
                using (var restarted = new RotationEngine(new AtomicXmlStore(file)))
                {
                    Assert(!restarted.Route(Signal("restart", Day1)).Accepted,
                        "restart cannot auto-arm");
                    restarted.ArmSimulation();
                    Assert(!restarted.Route(Signal("persist-me", Day1)).Accepted,
                        "dedupe survives process restart");
                    Assert(!restarted.Route(Signal("new", Day1)).Accepted,
                        "all accounts require fresh reconciliation after restart");
                    restarted.ConfirmSimulatedAccount("idle", Day1);
                    Assert(!restarted.Route(Signal("only-one-reconciled", Day1)).Accepted,
                        "unknown other-account exposure blocks global routing");
                    restarted.ConfirmSimulatedAccount("durable", Day1);
                    Assert(restarted.Route(Signal("reconciled", Day1)).Accepted,
                        "unused account routes only after ALL accounts reconcile");
                    Assert(restarted.Snapshot().Reservations.Count == 2,
                        "persisted reservation plus new reconciled reservation");
                }
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }

        private static void TestEvaluationLifecycle()
        {
            using (var engine = Setup(1))
            {
                DateTime day = Day1;
                for (int i = 0; i < 3; i++)
                {
                    engine.BeginTradingDay(day.ToString("yyyy-MM-dd"), day);
                    RouteDecision r = engine.Route(Signal("win-" + i, day));
                    Assert(r.Accepted, "evaluation entry day " + i);
                    engine.CompleteSyntheticTrade(r.ReservationId, 450m,
                        day.AddSeconds(30));
                    day = day.AddDays(1);
                }
                engine.BeginTradingDay(day.ToString("yyyy-MM-dd"), day);
                var a = engine.Snapshot().Accounts.Single();
                Assert(a.Status == AccountStatus.PassedReview,
                    "evaluation pauses on target+days+consistency");
                Assert(a.TodayTradeCount == 0, "daily count resets");
                Assert(a.LargestProfitDay == 450m, "largest day tracked");
                engine.PromotePassedEvaluation(a.Id, day);
                Assert(engine.Snapshot().Accounts.Single().Status == AccountStatus.Paused,
                    "funding requires manual activation");
            }
        }

        private static void TestVerifiedLocalSimPassTimingAndPnl()
        {
            // The third qualifying trade should pause the evaluation
            // immediately once its flat broker cash and OCO are verified.
            foreach (int caseId in new[] { 0, 1, 2 })
            {
                var initial=DefaultProfiles.CreateSimulationDefaults();
                var a=Account("BROKER-PASS-" + caseId, balance:26100m);
                a.Status=AccountStatus.Active;
                a.ManuallyEnabled=true;
                a.LocalSimApproved=true;
                a.TradingDay="2026-06-03";
                a.TradingDays=caseId==1 ? 1 : 2;
                a.TodayTradeCount=1;
                a.DayNetProfit=0m;
                a.LargestProfitDay=caseId==2 ? 900m : 550m;
                a.LocalSimDayOpeningCash=26100m;
                a.OpenPositions=1;
                a.WorkingOrders=2;
                a.ReservedWorstCaseLoss=70m;
                initial.Accounts.Add(a);
                var r=new Reservation{
                    Id="verified-"+caseId,AccountId=a.Id,
                    TradingDay=a.TradingDay,State=ReservationState.Filled,
                    CashRisk=70m,Contracts=1
                };
                initial.Reservations.Add(r);
                initial.ExecutionProtection.Add(new EntryProtectionRecord {
                    AccountId=a.Id,ReservationId=r.Id,
                    Lifecycle=EntryLifecycle.ClosedVerified,
                    PositionFlatVerified=true,
                    BrokerOrdersTerminalVerified=true
                });
                using (var engine=new RotationEngine(new MemoryStore(initial)))
                {
                    engine.CompleteVerifiedLocalSimTrade(r.Id,400m,26500m,Day1);
                    EngineState after=engine.Snapshot();
                    AccountRecord updated=after.Accounts.Single();
                    if(caseId==0)
                    {
                        Assert(updated.Status==AccountStatus.PassedReview &&
                            !updated.ManuallyEnabled,
                            "SIM evaluation pauses on third eligible verified flat close");
                        bool resumed=false;
                        try { engine.ApproveLocalSimAccount(a.Id, true); resumed=true; }
                        catch (InvalidOperationException) { }
                        Assert(!resumed &&
                            engine.Snapshot().Accounts.Single().Status==AccountStatus.PassedReview,
                            "Resume Selected cannot reactivate a passed evaluation");
                    }
                    else if(caseId==1)
                        Assert(updated.Status==AccountStatus.Active,
                            "target cannot pass SIM before 3 qualified trading days");
                    else
                        Assert(updated.Status==AccountStatus.Active,
                            "target cannot pass SIM when largest day violates consistency");
                    Assert(after.Reservations.Single().VerifiedLocalSimPnl &&
                        after.Reservations.Single().VerifiedLocalSimNetPnl==400m,
                        "verified SIM win/loss cash PnL persisted once for audit");
                    Assert(after.CompletedTrades==1,
                        "verified local SIM settlement creates exactly one completed trade");
                }
            }

            // Existing installations may have passed yesterday but still
            // show Active. Backfill only after a FRESH flat broker snapshot.
            var saved=DefaultProfiles.CreateSimulationDefaults();
            var account=Account("EXISTING-ELIGIBLE",balance:26500m);
            account.Status=AccountStatus.Active;
            account.ManuallyEnabled=true;
            account.LocalSimApproved=true;
            account.TradingDay="2026-06-03";
            account.TradingDays=2;
            account.TodayTradeCount=1;
            account.DayNetProfit=400m;
            account.LargestProfitDay=550m;
            account.LastBrokerUpdateUtc=Day1;
            saved.Accounts.Add(account);
            saved.Reservations.Add(new Reservation {
                Id="already-completed",AccountId=account.Id,
                TradingDay=account.TradingDay,State=ReservationState.Completed
            });
            using (var engine=new RotationEngine(new MemoryStore(saved)))
            {
                engine.ReconcileLocalSim(new LocalSimulationSnapshot {
                    AccountId=account.BrokerAccountId,
                    AsOfUtc=DateTime.UtcNow,
                    Connected=true,Complete=true,LocalSimulatorVerified=true,
                    Cash=26500m,Equity=26500m,Positions=0,WorkingOrders=0,
                    UnknownOrders=0,PositionSide=TradeSide.Flat
                });
                Assert(engine.Snapshot().Accounts.Single().Status ==
                    AccountStatus.PassedReview &&
                    !engine.Snapshot().Accounts.Single().ManuallyEnabled,
                    "previously eligible local SIM paused after verified flat refresh");
            }
            // A reserved/cancelled entry is NOT a completed trading day.
            var empty=DefaultProfiles.CreateSimulationDefaults();
            var cancelled=Account("CANCELLED-SLOT",balance:26500m);
            cancelled.Status=AccountStatus.Active;
            cancelled.ManuallyEnabled=true;
            cancelled.LocalSimApproved=true;
            cancelled.TradingDay="2026-06-03";
            cancelled.TradingDays=2;
            cancelled.TodayTradeCount=1;
            cancelled.DayNetProfit=0m;
            cancelled.LargestProfitDay=550m;
            cancelled.LastBrokerUpdateUtc=Day1;
            empty.Accounts.Add(cancelled);
            empty.Reservations.Add(new Reservation {
                Id="cancelled-unfilled",AccountId=cancelled.Id,
                TradingDay=cancelled.TradingDay,State=ReservationState.Cancelled
            });
            using (var engine=new RotationEngine(new MemoryStore(empty)))
            {
                engine.ReconcileLocalSim(new LocalSimulationSnapshot {
                    AccountId=cancelled.BrokerAccountId,
                    AsOfUtc=DateTime.UtcNow,
                    Connected=true,Complete=true,LocalSimulatorVerified=true,
                    Cash=26500m,Equity=26500m,Positions=0,WorkingOrders=0,
                    UnknownOrders=0,PositionSide=TradeSide.Flat
                });
                Assert(engine.Snapshot().Accounts.Single().Status ==
                    AccountStatus.Active,
                    "cancelled order does not count as the third evaluation trading day");
            }
        }

        private static void TestExplicitSameDayFlatRecovery()
        {
            var initial=DefaultProfiles.CreateSimulationDefaults();
            var a=Account("shutdown-flat", balance:26500m);
            a.Status=AccountStatus.Active;
            a.ManuallyEnabled=true;
            a.LocalSimApproved=true;
            a.TradingDay="2026-06-01";
            a.TradingDays=3;
            a.TodayTradeCount=1;
            a.TodayCompletedTrades=0;
            a.LargestProfitDay=450m;
            a.DayNetProfit=0m;
            a.OpenPositions=1;
            a.WorkingOrders=2;
            a.ReservedWorstCaseLoss=100m;
            initial.Accounts.Add(a);
            initial.Reservations.Add(new Reservation {
                Id="shutdown-uncertain",AccountId=a.Id,
                TradingDay=a.TradingDay,State=ReservationState.Uncertain,
                FilledQuantity=1m,Contracts=1,CashRisk=100m
            });
            initial.ExecutionProtection.Add(new EntryProtectionRecord {
                ReservationId="shutdown-uncertain",AccountId=a.Id,
                FilledContracts=1,RequestedContracts=1,
                Lifecycle=EntryLifecycle.BrokerUnknown
            });
            var flat=new LocalSimulationSnapshot {
                AccountId=a.BrokerAccountId,
                LocalSimulatorVerified=true,Connected=true,Complete=true,
                AsOfUtc=Day1,Cash=26600m,Equity=26600m,
                Positions=0,WorkingOrders=0,UnknownOrders=0,
                PositionSide=TradeSide.Flat
            };
            using (var engine=new RotationEngine(new MemoryStore(initial)))
            {
                bool blocked=false;
                try { engine.RecoverPriorDayFlatSim(
                    new[]{flat},"2026-06-01",Day1); }
                catch (InvalidOperationException) { blocked=true; }
                Assert(blocked,"watchdog cannot auto-recover an uncertain same-day exit");
                flat.WorkingOrders=1;
                blocked=false;
                try { engine.RecoverReviewedFlatSim(
                    new[]{flat},"2026-06-01",Day1); }
                catch (InvalidOperationException) { blocked=true; }
                Assert(blocked &&
                    engine.Snapshot().Reservations.Single().State ==
                        ReservationState.Uncertain,
                    "same-day review rejects broker working orders atomically");
                flat.WorkingOrders=0;
                Assert(engine.RecoverReviewedFlatSim(
                    new[]{flat},"2026-06-01",Day1)==1,
                    "operator may reconcile a verified-flat same-day SIM exit");
                var result=engine.Snapshot();
                var recovered=result.Accounts.Single();
                Assert(result.Reservations.Single().State ==
                    ReservationState.RecoveredFlat &&
                    result.Reservations.Single().ReconciliationNote.Contains("NOT verified"),
                    "uncertain shutdown cannot fabricate execution-level PnL");
                Assert(recovered.TodayTradeCount==1 && !recovered.ManuallyEnabled &&
                    recovered.Status==AccountStatus.Paused &&
                    recovered.RecoveryPnlUnverified,
                    "same-day flat recovery parks account and preserves daily trade cap");
                Assert(result.CompletedTrades==0 && recovered.DayNetProfit==0 &&
                    result.TotalPayoutsNet==0m,
                    "recovered SIM exit generates no verified trade, day profit or payout");
                Assert(!AccountRules.CanPassEvaluation(recovered,
                    DefaultProfiles.LucidFlex25K(),true),
                    "unknown recovered PnL cannot manufacture evaluation pass");
            }
        }

        private static void TestFundedPayout()
        {
            var state = DefaultProfiles.CreateSimulationDefaults();
            using (var engine = new RotationEngine(new MemoryStore(state)))
            {
                var a = Account("FUNDED", AccountStage.Funded);
                engine.Register(a);
                engine.ConfirmSimulatedAccount(a.Id, Day1);
                engine.SetManualPause(a.Id, false);
                engine.ArmSimulation();
                DateTime day = Day1;
                for (int i = 0; i < 5; i++)
                {
                    engine.BeginTradingDay(day.ToString("yyyy-MM-dd"), day);
                    RouteDecision r = engine.Route(Signal("funded-" + i, day));
                    Assert(r.Accepted, "funded qualifying day allocation");
                    engine.CompleteSyntheticTrade(r.ReservationId, 500m,
                        day.AddSeconds(30));
                    day = day.AddDays(1);
                }
                engine.BeginTradingDay(day.ToString("yyyy-MM-dd"), day);
                a = engine.Snapshot().Accounts.Single();
                Assert(a.Status == AccountStatus.PayoutReview,
                    "5 qualifying days + payout threshold pause account");
                Assert(a.FrozenScalingMicroContracts == 20,
                    "funded scaling updates after completed session");
                decimal net = engine.RecordReviewedPayout(a.Id, 1000m, day);
                Assert(net == 900m, "90/10 payout split applied");
                Assert(engine.Snapshot().Accounts.Single().DrawdownFloor == 25100m,
                    "post payout locks drawdown floor");
                Assert(engine.Snapshot().Accounts.Single().Status == AccountStatus.Paused,
                    "post payout manually reviewed before resume");
            }
        }

        private static LocalSimulationSnapshot FundedCashSnapshot(
            AccountRecord account, decimal cash, DateTime now)
        {
            return new LocalSimulationSnapshot {
                AccountId=account.BrokerAccountId,AsOfUtc=now,
                Connected=true,Complete=true,LocalSimulatorVerified=true,
                Cash=cash,Equity=cash,Positions=0,WorkingOrders=0,
                UnknownOrders=0,PositionSide=TradeSide.Flat
            };
        }

        private static AccountRecord FundedWithdrawalTestAccount(
            string id, DateTime now, decimal floor=25100m)
        {
            var a=Account(id,AccountStage.Funded,27000m,floor);
            a.TradingDay=now.ToString("yyyy-MM-dd");
            a.LastBrokerUpdateUtc=now.AddSeconds(-1);
            a.LastObservedLocalSimCash=27000m;
            a.LocalSimDayOpeningCash=27000m;
            a.RealizedPnl=2000m;
            a.PayoutCycleProfit=2000m;
            a.WithdrawableProfit=1000m;
            a.PayoutCycleQualifyingDays=5;
            a.Status=AccountStatus.PayoutReview;
            a.ManuallyEnabled=false;
            a.LocalSimApproved=true;
            a.BrokerConnected=true;
            a.BrokerReconciled=true;
            a.BrokerDataAuthoritative=true;
            return a;
        }

        private static void TestBrokerCashWithdrawalReview()
        {
            DateTime now=DateTime.UtcNow;
            var state=DefaultProfiles.CreateSimulationDefaults();
            var a=FundedWithdrawalTestAccount("BROKER-PAYOUT",now);
            state.Accounts.Add(a);
            using(var engine=new RotationEngine(new MemoryStore(state)))
            {
                // A previously reviewed payout is a modeled deduction, NOT
                // proof that NinjaTrader has changed its broker CashValue.
                decimal net=engine.RecordReviewedPayout(a.Id,1000m,now);
                Assert(net==900m && engine.Snapshot().CompletedPayoutCycles==1,
                    "reviewed SIM payout creates exactly one synthetic ledger entry");
                engine.ReconcileLocalSim(FundedCashSnapshot(a,27000m,
                    DateTime.UtcNow));
                Assert(!engine.Snapshot().Accounts.Single().WithdrawalReviewRequired &&
                    engine.Snapshot().Accounts.Single().Balance==27000m,
                    "broker cash remains authoritative while the virtual payout has not posted");
                engine.ReconcileLocalSim(FundedCashSnapshot(a,26000m,
                    DateTime.UtcNow));
                var pending=engine.Snapshot().Accounts.Single();
                Assert(pending.WithdrawalReviewRequired &&
                    pending.Status==AccountStatus.Paused &&
                    !pending.ManuallyEnabled && !pending.BrokerReconciled &&
                    pending.Balance==26000m &&
                    pending.RealizedPnl==2000m && pending.DailyPnl==0m,
                    "external cash drop quarantined without fake loss or premature FAILED outcome");
                Assert(engine.Snapshot().CompletedPayoutCycles==1 &&
                    engine.Snapshot().CompletedTrades==0,
                    "cash change alone creates no trading execution or second payout");
                decimal reconciled=engine.ConfirmObservedSimWithdrawal(a.Id,
                    FundedCashSnapshot(a,26000m,DateTime.UtcNow),
                    DateTime.UtcNow);
                var after=engine.Snapshot().Accounts.Single();
                Assert(reconciled==1000m && !after.WithdrawalReviewRequired &&
                    !after.PostWithdrawalRiskReviewRequired &&
                    after.ConfirmedBrokerWithdrawals==1000m &&
                    after.RealizedPnl==2000m && after.DailyPnl==0m &&
                    after.DayNetProfit==0m && after.Status==AccountStatus.Paused,
                    "verified withdrawal offsets trading PnL and preserves past winning days");
                Assert(after.WithdrawnTotal==1000m &&
                    after.CompletedPayouts==1 &&
                    engine.Snapshot().CompletedPayoutCycles==1 &&
                    engine.Snapshot().TotalPayoutsNet==900m &&
                    engine.Snapshot().SimPayoutLedger.Single()
                        .BrokerWithdrawalConfirmed,
                    "confirmed broker cash matches the approved payout exactly once");
                engine.ReconcileLocalSim(FundedCashSnapshot(a,26000m,
                    DateTime.UtcNow));
                var persisted=engine.Snapshot().Accounts.Single();
                Assert(persisted.RealizedPnl==2000m &&
                    persisted.DailyPnl==0m &&
                    !persisted.WithdrawalReviewRequired &&
                    persisted.Balance==26000m,
                    "ongoing broker polls do not reclassify or rebook the same withdrawal");
                bool doubleBooked=false;
                try
                {
                    engine.ConfirmObservedSimWithdrawal(a.Id,
                        FundedCashSnapshot(a,26000m,DateTime.UtcNow),
                        DateTime.UtcNow);
                }
                catch(InvalidOperationException) { doubleBooked=true; }
                Assert(doubleBooked &&
                    engine.Snapshot().CompletedPayoutCycles==1,
                    "second confirmation is rejected and payout ledger is idempotent");
            }
        }

        private static void TestUnreviewedBrokerCashAndRiskFloor()
        {
            DateTime now=DateTime.UtcNow;
            var state=DefaultProfiles.CreateSimulationDefaults();
            var a=FundedWithdrawalTestAccount("BROKER-FRESH",now);
            state.Accounts.Add(a);
            using(var engine=new RotationEngine(new MemoryStore(state)))
            {
                engine.ReconcileLocalSim(FundedCashSnapshot(a,26000m,
                    DateTime.UtcNow));
                Assert(engine.Snapshot().Accounts.Single().WithdrawalReviewRequired,
                    "unknown external withdrawal automatically quarantines funded account");
                bool staleRefused=false;
                try
                {
                    engine.ConfirmObservedSimWithdrawal(a.Id,
                        FundedCashSnapshot(a,25900m,DateTime.UtcNow),
                        DateTime.UtcNow);
                }
                catch(InvalidOperationException){staleRefused=true;}
                Assert(staleRefused && engine.Snapshot().CompletedPayoutCycles==0,
                    "mismatched fresh broker cash cannot confirm a withdrawal");
                decimal confirmed=engine.ConfirmObservedSimWithdrawal(a.Id,
                    FundedCashSnapshot(a,26000m,DateTime.UtcNow),
                    DateTime.UtcNow);
                var after=engine.Snapshot();
                Assert(confirmed==1000m && after.CompletedPayoutCycles==1 &&
                    after.SimPayoutLedger.Single().BrokerWithdrawalConfirmed &&
                    after.TotalPayoutsNet==900m &&
                    after.Accounts.Single().WithdrawnTotal==1000m,
                    "qualified payout-ready external withdrawal is recorded once");
                Assert(after.Accounts.Single().PayoutCycleProfit==0m &&
                    after.Accounts.Single().PayoutCycleQualifyingDays==0 &&
                    after.Accounts.Single().FrozenScalingMicroContracts==
                        DefaultProfiles.LucidFlex25K().FundedStartingMicro,
                    "post-payout cycle and contract tier reset only after verified withdrawal");
            }

            var unsafeState=DefaultProfiles.CreateSimulationDefaults();
            var unqualified=FundedWithdrawalTestAccount("BROKER-UNQUALIFIED",now);
            unqualified.Status=AccountStatus.Active;
            unqualified.PayoutCycleQualifyingDays=0;
            unqualified.PayoutCycleProfit=0m;
            unqualified.WithdrawableProfit=0m;
            unsafeState.Accounts.Add(unqualified);
            using(var engine=new RotationEngine(new MemoryStore(unsafeState)))
            {
                engine.ReconcileLocalSim(FundedCashSnapshot(unqualified,
                    26000m,DateTime.UtcNow));
                bool refused=false;
                try
                {
                    engine.ConfirmObservedSimWithdrawal(unqualified.Id,
                        FundedCashSnapshot(unqualified,26000m,
                            DateTime.UtcNow),DateTime.UtcNow);
                }
                catch(InvalidOperationException){refused=true;}
                Assert(refused && engine.Snapshot().Accounts.Single().Status==
                    AccountStatus.Paused &&
                    engine.Snapshot().Accounts.Single().WithdrawalReviewRequired &&
                    engine.Snapshot().CompletedPayoutCycles==0,
                    "unqualified cash decrease is NOT fabricated into a payout");
                bool resumed=false;
                try { engine.SetManualPause(unqualified.Id,false); }
                catch(InvalidOperationException){resumed=true;}
                Assert(resumed,"pending external cash review cannot be bypassed by Resume");
            }

            var floorState=DefaultProfiles.CreateSimulationDefaults();
            var nearFloor=FundedWithdrawalTestAccount(
                "BROKER-LOCKED",now,26500m);
            floorState.Accounts.Add(nearFloor);
            using(var engine=new RotationEngine(new MemoryStore(floorState)))
            {
                engine.RecordReviewedPayout(nearFloor.Id,1000m,now);
                engine.ReconcileLocalSim(FundedCashSnapshot(nearFloor,
                    26000m,DateTime.UtcNow));
                Assert(engine.Snapshot().Accounts.Single().Status==
                    AccountStatus.Paused &&
                    engine.Snapshot().Accounts.Single().WithdrawalReviewRequired,
                    "external payout below modeled drawdown floor pauses rather than guessing a trade loss");
                engine.ConfirmObservedSimWithdrawal(nearFloor.Id,
                    FundedCashSnapshot(nearFloor,26000m,DateTime.UtcNow),
                    DateTime.UtcNow);
                var locked=engine.Snapshot().Accounts.Single();
                Assert(locked.PostWithdrawalRiskReviewRequired &&
                    locked.DrawdownFloor==26500m &&
                    locked.Status==AccountStatus.Paused &&
                    !locked.BrokerReconciled,
                    "conservative original trailing floor survives payout and blocks rearming when breached");
                engine.ReconcileLocalSim(FundedCashSnapshot(nearFloor,
                    26000m,DateTime.UtcNow));
                Assert(engine.Snapshot().Accounts.Single().Status==
                    AccountStatus.Paused,
                    "future snapshots cannot mislabel an external cash payout as a failed trade");
            }
        }

        private static void TestWithdrawalRolloverAndPortfolioIsolation()
        {
            DateTime now=DateTime.UtcNow;
            var state=DefaultProfiles.CreateSimulationDefaults();
            var a=FundedWithdrawalTestAccount("PAYOUT-NEXT-DAY",now);
            state.Accounts.Add(a);
            using(var engine=new RotationEngine(new MemoryStore(state)))
            {
                engine.ReconcileLocalSim(FundedCashSnapshot(a,26000m,
                    DateTime.UtcNow));
                var pending=engine.Snapshot().Accounts.Single();
                Assert(pending.WithdrawalReviewRequired &&
                    pending.WatchdogIsolated &&
                    AccountRules.GloballySafe(engine.Snapshot(),new TradeSignal {
                        ExposureGroup="NQ",Direction=TradeSide.Long
                    },true),
                    "flat withdrawal review isolates one funded SIM without globally blocking healthy accounts");
                engine.BeginLocalSimulationDay("2099-12-31",DateTime.UtcNow);
                var rolled=engine.Snapshot().Accounts.Single();
                Assert(rolled.WithdrawalReviewRequired &&
                    rolled.Status==AccountStatus.Paused &&
                    rolled.WatchdogIsolated && rolled.DailyPnl==0m &&
                    rolled.LocalSimDayOpeningCash==26000m,
                    "unresolved payout crossing midnight neither fabricates failure nor carries cash drop into new day PnL");
                engine.ConfirmObservedSimWithdrawal(a.Id,
                    FundedCashSnapshot(a,26000m,DateTime.UtcNow),
                    DateTime.UtcNow);
                var confirmed=engine.Snapshot().Accounts.Single();
                Assert(!confirmed.WithdrawalReviewRequired &&
                    confirmed.DailyPnl==0m &&
                    confirmed.LocalSimDayOpeningCash==26000m &&
                    confirmed.RealizedPnl==2000m,
                    "next-day operator confirmation offsets historical realized PnL without manufacturing current-day profit");
            }

            var withOrders=DefaultProfiles.CreateSimulationDefaults();
            var trading=FundedWithdrawalTestAccount("ACTIVE-TRADE",now);
            trading.Status=AccountStatus.Active;
            withOrders.Accounts.Add(trading);
            withOrders.Reservations.Add(new Reservation {
                Id="still-open-trade",AccountId=trading.Id,
                TradingDay=trading.TradingDay,
                State=ReservationState.Uncertain
            });
            using(var engine=new RotationEngine(new MemoryStore(withOrders)))
            {
                engine.ReconcileLocalSim(FundedCashSnapshot(trading,
                    26900m,DateTime.UtcNow));
                Assert(!engine.Snapshot().Accounts.Single()
                    .WithdrawalReviewRequired,
                    "unsettled F1 trade forbids attributing account cash movement to a payout");
            }
            var failedState=DefaultProfiles.CreateSimulationDefaults();
            var failed=FundedWithdrawalTestAccount("FAILED-CASH",now);
            failed.Status=AccountStatus.Failed;
            failedState.Accounts.Add(failed);
            using(var engine=new RotationEngine(new MemoryStore(failedState)))
            {
                engine.ReconcileLocalSim(FundedCashSnapshot(failed,
                    26000m,DateTime.UtcNow));
                Assert(engine.Snapshot().Accounts.Single().Status==
                    AccountStatus.Failed &&
                    !engine.Snapshot().Accounts.Single().WithdrawalReviewRequired,
                    "cash-drop detection never converts an existing failed account into paused");
            }
        }

        private static void TestSimulationAndLimits()
        {
            var scenario = new Scenario { Accounts = 5, Days = 8,
                SignalsPerDay = 10, Runs = 1, Seed = 99 };
            var first = MonteCarlo.Run(scenario, 0);
            var second = MonteCarlo.Run(scenario, 0);
            Assert(first.CompletedTrades == second.CompletedTrades
                && first.NetProfit == second.NetProfit
                && first.Evaluations == second.Evaluations,
                "seeded runs deterministic");
            Assert(first.AllocatedSignals <= first.ReceivedSignals,
                "signal utilization cannot exceed 100 percent");
            Assert(first.CompletedTrades == first.AllocatedSignals,
                "synthetic settled trades match reservations");
            var multiFirm = new Scenario { Accounts = 25, Days = 2,
                SignalsPerDay = 40, Runs = 1, Seed = 12 };
            var result = MonteCarlo.Run(multiFirm, 0);
            Assert(result.Evaluations >= 25,
                "25-account simulated 3-firm capacity works");
        }

        private static void TestHistoricalCsvReplay()
        {
            string path = Path.Combine(Path.GetTempPath(),
                "prop-rotation-csv-" + Guid.NewGuid().ToString("N") + ".csv");
            try
            {
                File.WriteAllLines(path, new[]
                {
                    "signal_id,utc_timestamp,trading_day,instrument,exposure_group,direction,stop_points,target_points,point_value,tick_size,commission_rt,slippage_ticks_side,realized_r",
                    "h1,2026-06-01T13:00:00Z,2026-06-01,MNQ,NQ,LONG,25,37.5,2,0.25,1.50,2,1.5",
                    "h2,2026-06-01T13:05:00Z,2026-06-01,MNQ,NQ,SHORT,25,37.5,2,0.25,1.50,2,-1"
                });
                var scenarios = new Scenario
                {
                    Accounts = 2, Days = 1, SignalsPerDay = 2,
                    Runs = 1, Seed = 123
                };
                SimResult r = CsvReplay.Run(scenarios, path);
                Assert(r.ReceivedSignals == 2, "CSV signals ingested");
                Assert(r.AllocatedSignals == 2 && r.CompletedTrades == 2,
                    "historical signals allocated once each");
                Assert(r.Evaluations == 2 && r.Fees == 112m,
                    "historical replay charges only synthetic registration fees");
                string[] repeated = File.ReadAllLines(path);
                repeated[2] = repeated[2].Replace("h2,", "h1,");
                File.WriteAllLines(path, repeated);
                bool failed = false;
                try { CsvReplay.Read(path); }
                catch (FormatException) { failed = true; }
                Assert(failed, "duplicate historical IDs rejected at import");
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        private static void TestAccountRegistrationAndArchive()
        {
            using (var engine = Setup(1))
            {
                bool duplicateBlocked = false;
                try
                {
                    var second = Account("A2");
                    second.BrokerAccountId = "BROKER-A1";
                    engine.Register(second);
                }
                catch (InvalidOperationException) { duplicateBlocked = true; }
                Assert(duplicateBlocked,
                    "one active mapping per broker account, independent of local ID");

                // A safely flat Active account can be archived without an
                // artificial pause; the broker/UI performs its own flat check.
                engine.MarkClosed("A1");
                Assert(engine.Snapshot().Accounts.Single(x => x.Id == "A1")
                    .Status == AccountStatus.Closed,
                    "archiving preserves audit history");
                var replacement = Account("A3");
                replacement.BrokerAccountId = "BROKER-A1";
                engine.Register(replacement);
                Assert(engine.Snapshot().Accounts.Single(x => x.Id == "A3")
                    .Status == AccountStatus.Paused,
                    "re-tracking an archived broker account starts paused");
                Assert(engine.Snapshot().Accounts.Count == 2,
                    "archiving retains prior local account record");
            }
        }

        private static void TestBatchArchiveLifecycleAndSafety()
        {
            EngineState state=DefaultProfiles.CreateSimulationDefaults();
            AccountRecord passed=Account("PASS");
            passed.Status=AccountStatus.PassedReview;
            passed.BeganAsEvaluation=true;
            // Legacy PASSED records predate the new EverPassed flag.
            passed.EverPassedEvaluation=false;
            AccountRecord failed=Account("FAIL");
            failed.Status=AccountStatus.Failed;
            AccountRecord payout=Account("PAYOUT",AccountStage.Funded);
            payout.Status=AccountStatus.PayoutReview;
            AccountRecord running=Account("RUN");
            running.Status=AccountStatus.Active;
            AccountRecord unsafeAccount=Account("OPEN");
            unsafeAccount.Status=AccountStatus.Active;
            unsafeAccount.OpenPositions=1;
            unsafeAccount.WorkingOrders=2;
            state.Accounts.AddRange(new[]{passed,failed,payout,running,unsafeAccount});
            state.Reservations.Add(new Reservation {
                Id="historical-completed",AccountId="PASS",
                State=ReservationState.Completed,VerifiedLocalSimPnl=true,
                VerifiedLocalSimNetPnl=175m,VerifiedCloseUtc=Day1
            });
            state.Reservations.Add(new Reservation {
                Id="historical-uncertain",AccountId="OPEN",
                State=ReservationState.Uncertain,Contracts=1
            });
            using(var engine=new RotationEngine(new MemoryStore(state)))
            {
                bool refused=false;
                try
                {
                    engine.MarkClosedMany(new[]{
                        "PASS","FAIL","PAYOUT","RUN","OPEN"});
                }
                catch(InvalidOperationException){refused=true;}
                Assert(refused &&
                    engine.Snapshot().Accounts.All(a=>a.Status!=AccountStatus.Closed),
                    "unsafe member refuses ENTIRE bulk archive without partial changes");
                engine.MarkClosedMany(new[]{"PASS","FAIL","PAYOUT","RUN"});
                EngineState after=engine.Snapshot();
                Assert(after.Accounts.Count(a=>a.Status==AccountStatus.Closed)==4 &&
                    after.Accounts.Single(a=>a.Id=="OPEN").Status==AccountStatus.Active,
                    "passed/failed/payout-ready/flat active bulk archived without pause");
                Assert(after.Reservations.Count==2 &&
                    after.Reservations.Single(r=>r.Id=="historical-completed")
                        .VerifiedLocalSimNetPnl==175m &&
                    after.Accounts.Single(a=>a.Id=="PASS").EverPassedEvaluation &&
                    after.Accounts.Single(a=>a.Id=="PASS").ArchivedStatusRecorded &&
                    after.Accounts.Single(a=>a.Id=="PASS")
                        .ArchivedFromStatus==AccountStatus.PassedReview,
                    "archival preserves SIM trades and legacy pass outcome");
                SimRoiReport roi=SimRoiCalculator.FromState(after);
                Assert(roi.PassedEvaluations==1 && roi.Failed==1 &&
                    roi.TotalTrades==1 && roi.VerifiedTradePnl==175m,
                    "archived passed/failed accounts and completed PnL remain in ROI");
                bool stillUnsafe=false;
                after.Accounts.Single(a=>a.Id=="OPEN").OpenPositions=0;
                after.Accounts.Single(a=>a.Id=="OPEN").WorkingOrders=0;
                using(var pending=new RotationEngine(new MemoryStore(after)))
                {
                    try { pending.MarkClosedMany(new[]{"OPEN"}); }
                    catch(InvalidOperationException){stillUnsafe=true;}
                    Assert(stillUnsafe &&
                        pending.Snapshot().Accounts.Single(a=>a.Id=="OPEN")
                            .Status==AccountStatus.Active,
                        "unresolved reservation blocks archive even when counters show flat");
                }
                bool duplicate=false;
                try { engine.MarkClosedMany(new[]{"PASS","PASS"}); }
                catch(InvalidOperationException){duplicate=true;}
                Assert(duplicate,
                    "duplicate selections cannot produce double archive operations");
            }
        }

        private static void TestUnverifiedFirmProfiles()
        {
            var defaults = DefaultProfiles.CreateSimulationDefaults();
            Assert(defaults.Firms.Count(x => x.Firm == "Lucid") == 7,
                "only the seven legacy Lucid profiles are persisted by default");
            Assert(defaults.Firms.Single(x => x.AccountSize == 50000
                && x.Id.Contains("UNVERIFIED")).Reviewed == false,
                "50K template must never be considered automatically approved");
            Assert(DefaultProfiles.Lucid25KCheckout(false, true).ConsistencyLimit == 0.50m,
                "50% add-on recognized");
            Assert(DefaultProfiles.Lucid25KCheckout(true, false).MinimumTradingDays == 3,
                "40% checkout minimum three days");
            using (var engine = new RotationEngine(new MemoryStore(defaults)))
            {
                var profile = DefaultProfiles.LucidLargerUnverified(50000);
                var account = Account("TRACK-50");
                account.ProfileId = profile.Id;
                account.InitialBalance = 50000m;
                account.Balance = 50000m;
                account.Equity = 50000m;
                account.DrawdownFloor = 48000m;
                engine.Register(account);
                Assert(engine.Snapshot().Accounts.Single().Status == AccountStatus.Paused,
                    "unverified firm may register for tracking only");
                engine.ConfirmSimulatedAccount(account.Id, Day1);
                engine.SetManualPause(account.Id, false);
                engine.BeginTradingDay("2026-06-01", Day1);
                engine.ArmSimulation();
                Assert(engine.Route(Signal("unverified-firm-route", Day1)).Accepted,
                    "synthetic SIM uses saved user-defined rules without a verify gate");
            }
        }

        private static void TestNeutralSignalAudit()
        {
            using (var engine = new RotationEngine(
                new MemoryStore(DefaultProfiles.CreateSimulationDefaults())))
            {
                var signal = Signal("audit-1", Day1);
                engine.ObserveSignal(signal, "BLOCKED: firm broker unknown");
                engine.ObserveSignal(signal, "Duplicate ignored");
                EngineState snap = engine.Snapshot();
                Assert(snap.SignalAudit.Count == 1,
                    "one durable audit record per immutable signal ID");
                Assert(snap.Reservations.Count == 0,
                    "observing a signal never reserves an account");
                Assert(snap.SignalAudit[0].Result.Contains("BLOCKED"),
                    "audited failure reason remains visible");
            }
            int callbacks = 0;
            EventHandler<SignalEventArgs> receiver = (sender, args) =>
            {
                callbacks++;
            };
            SignalBus.SignalPublished += receiver;
            try
            {
                SignalBus.Publish(Signal("published", Day1));
                Assert(callbacks == 1,
                    "neutral signal source publishes one event to subscribed manager");
            }
            finally { SignalBus.SignalPublished -= receiver; }
        }

        private static void TestExecutionProtectionLifecycle()
        {
            var reservation = new Reservation
            {
                Id = "broker-safety-1",
                AccountId = "A1",
                Contracts = 4
            };
            var e = ExecutionSafety.Reserve(reservation, Day1);
            Assert(e.RequiresImmediateOperatorAttention,
                "unreconciled reservation must be blocked");
            ExecutionSafety.Accepted(e, "entry-id", Day1.AddSeconds(1));
            ExecutionSafety.EntryFill(e, "fill-a", 2, Day1.AddSeconds(2));
            Assert(e.FilledContracts == 2 && !e.Protected,
                "partial fill is unsafe until stops and targets verified");
            ExecutionSafety.EntryFill(e, "fill-a", 2, Day1.AddSeconds(2));
            Assert(e.FilledContracts == 2,
                "duplicate broker execution event must not double-count");
            ExecutionSafety.ConfirmProtection(e, "stop", "target",
                2, 2, Day1.AddSeconds(3));
            Assert(e.Protected, "partial fill with matched brackets becomes protected");
            ExecutionSafety.EntryFill(e, "fill-b", 2, Day1.AddSeconds(4));
            Assert(!e.Protected && e.RequiresImmediateOperatorAttention,
                "additional fill invalidates prior bracket coverage");
            ExecutionSafety.ConfirmProtection(e, "stop", "target",
                4, 4, Day1.AddSeconds(5));
            Assert(e.Protected, "full position requires full broker-confirmed coverage");
            ExecutionSafety.ConnectionLost(e, Day1.AddSeconds(6));
            Assert(!e.Protected && e.RequiresImmediateOperatorAttention,
                "connection loss re-locks execution");
            bool releaseDenied = false;
            try
            {
                ExecutionSafety.ConfirmFullyClosed(e, true, true, Day1.AddSeconds(7));
            }
            catch (InvalidOperationException) { releaseDenied = true; }
            Assert(releaseDenied,
                "cannot auto-release an account after disconnect without reconciliation");
        }

        private static void TestUnknownAccountGlobalHedgeLock()
        {
            using (var engine = Setup(2))
            {
                engine.Register(Account("unknown-third"));
                Assert(!engine.Route(Signal("block-unknown", Day1)).Accepted,
                    "unknown exposures across a third tracked account block all rotation");
                engine.ConfirmSimulatedAccount("unknown-third", Day1);
                Assert(engine.Route(Signal("known-third", Day1)).Accepted,
                    "risk rotation recovers only after ALL tracked accounts are reconciled");
            }
        }

        private static void TestDurableExecutionLedger()
        {
            using (var engine = Setup(1))
            {
                RouteDecision d = engine.Route(Signal("protected", Day1));
                Assert(d.Accepted, "reservation created for execution ledger");
                Reservation r = engine.Snapshot().Reservations.Single();
                EntryProtectionRecord ledger = ExecutionSafety.Reserve(r, Day1);
                engine.PersistProtection(ledger);
                Assert(engine.Snapshot().ExecutionProtection.Count == 1,
                    "protection ledger serializes inside engine state");
                ExecutionSafety.Accepted(ledger, "broker-entry", Day1.AddSeconds(1));
                ExecutionSafety.EntryFill(ledger, "fill-1", 1, Day1.AddSeconds(2));
                engine.PersistProtection(ledger);
                Assert(engine.Snapshot().ExecutionProtection.Single().FilledContracts == 1,
                    "partial broker fill stored durably");
                bool regressed = false;
                try
                {
                    engine.PersistProtection(ExecutionSafety.Reserve(r, Day1));
                }
                catch (InvalidOperationException) { regressed = true; }
                Assert(regressed, "older execution state cannot replace newer broker fill");
            }
        }

        private static void TestRealLocalSimRouting()
        {
            using (var engine = new RotationEngine(
                new MemoryStore(DefaultProfiles.CreateSimulationDefaults())))
            {
                var first = Account("sim-a");
                first.BrokerAccountId = "Simulation :: Sim101";
                var second = Account("sim-b");
                second.BrokerAccountId = "Simulation :: Sim102";
                engine.Register(first);
                engine.Register(second);
                engine.BeginLocalSimulationDay("2026-06-01", Day1);
                foreach (string broker in new[] { first.BrokerAccountId, second.BrokerAccountId })
                {
                    engine.ReconcileLocalSim(new LocalSimulationSnapshot
                    {
                        AccountId = broker, AsOfUtc = Day1, LocalSimulatorVerified = true,
                        Connected = true, Complete = true, Cash = 25000m,
                        Equity = 25000m, Positions = 0, WorkingOrders = 0
                    });
                }
                engine.ApproveLocalSimAccount(first.Id, true);
                engine.ApproveLocalSimAccount(second.Id, true);
                engine.ArmSimulation();
                RouteDecision one = engine.RouteApprovedLocalSim(Signal("sim-entry-1", Day1));
                RouteDecision two = engine.RouteApprovedLocalSim(Signal("sim-entry-2", Day1));
                Assert(one.Accepted && two.Accepted && one.AccountId != two.AccountId,
                    "two unique SIM signals rotate to different approved accounts");
                Assert(!engine.RouteApprovedLocalSim(Signal("sim-entry-3", Day1)).Accepted,
                    "daily one-trade/account limit enforced for local SIM");
                Assert(!engine.RouteApprovedLocalSim(Signal("sim-entry-1", Day1)).Accepted,
                    "SIM duplicate signal never routes twice");
                // Reconciliation with a disconnected account blocks all new
                // allocations, never silently trusts an old broker cache.
                bool stopped = false;
                try
                {
                    engine.ReconcileLocalSim(new LocalSimulationSnapshot
                    {
                        AccountId = first.BrokerAccountId,
                        AsOfUtc = Day1.AddSeconds(4),
                        LocalSimulatorVerified = true,
                        Connected = false, Complete = false
                    });
                }
                catch (InvalidOperationException) { stopped = true; }
                Assert(stopped, "SIM connection loss must disarm the engine");
                Assert(!engine.RouteApprovedLocalSim(Signal("after-disconnect", Day1)).Accepted,
                    "SIM routing cannot resume after disconnection");
            }
        }

        private static void TestReusableFirmTemplateCatalog()
        {
            EngineState defaults = DefaultProfiles.CreateSimulationDefaults();
            var profiles = defaults.Firms.Concat(FirmTemplateCatalog.BuiltIn())
                .GroupBy(p => p.Id, StringComparer.Ordinal)
                .Select(g => g.First()).ToList();
            Assert(profiles.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count()
                == profiles.Count, "all built-in template IDs are unique");
            foreach (string firm in new[] { "Lucid", "Topstep",
                "Tradeify", "MyFundedFutures", "TradeDay" })
            {
                Assert(profiles.Any(p => p.Firm == firm),
                    "preloaded reusable catalog covers " + firm);
            }
            Assert(profiles.Count >= 60,
                "firm/size/checkout program variants are already saved");
            Assert(!FirmTemplateCatalog.BuiltIn().Any(p => p.Firm == "Apex"),
                "retired Apex templates are excluded from new registrations");
            Assert(profiles.Any(p => p.Firm == "Tradeify"
                && p.TemplateLabel.Contains("Select")
                && p.TemplateLabel.Contains("Daily")),
                "funded payout policy variants must not merge");
            Assert(profiles.Any(p => p.Firm == "Lucid"
                && p.TemplateLabel.Contains("DLL on")
                && p.TemplateLabel.Contains("50%")),
                "Lucid checkout options preserved");
            Assert(profiles.Where(p => p.Firm != "Lucid")
                .All(p => !p.Reviewed && !p.AutomatedTradingPermitted),
                "non-Lucid firm references cannot become executable");
            Assert(profiles.Where(p => p.Version.StartsWith("REFERENCE-"))
                .All(p => !p.Reviewed && !p.CrossAccountAllocationPermitted
                    && p.EvaluationProfitTarget > 0 && p.MaxLoss > 0
                    && p.OfficialRulesUrl.StartsWith("https://")),
                "every reference template includes source and remains fail-closed");

            // Same immutable template can be attached to many account
            // instances without creating copies or overwriting old mapping.
            using (var engine = new RotationEngine(new MemoryStore(defaults)))
            {
                FirmProfile p = FirmTemplateCatalog.BuiltIn().First(x =>
                    x.Firm == "Tradeify" && x.TemplateLabel.Contains("Growth"));
                engine.AddUnverifiedFirmProfile(p);
                for (int i = 0; i < 3; i++)
                {
                    AccountRecord account = Account("reuse-" + i);
                    account.ProfileId = p.Id;
                    account.InitialBalance = p.AccountSize;
                    engine.Register(account);
                }
                Assert(engine.Snapshot().Accounts.Count(a => a.ProfileId == p.Id) == 3,
                    "one saved template reused across three account instances");
                Assert(engine.Snapshot().Accounts.All(a =>
                    a.Status == AccountStatus.Paused && !a.LocalSimApproved),
                    "tracking-only templates never auto-approve");
            }

            // A persisted original profile and account are never overwritten.
            var legacy = new EngineState();
            FirmProfile legacyProfile = DefaultProfiles.LucidFlex25K();
            legacyProfile.TemplateLabel = "Existing purchased rules";
            legacy.Firms.Add(legacyProfile);
            AccountRecord existing = Account("historical-sim");
            legacy.Accounts.Add(existing);
            using (var migrated = new RotationEngine(new MemoryStore(legacy)))
            {
                EngineState state = migrated.Snapshot();
                Assert(state.Accounts.Single().ProfileId == legacyProfile.Id,
                    "original purchased account retains its saved profile ID");
                Assert(state.Firms.Single(x => x.Id == legacyProfile.Id)
                    .TemplateLabel == "Existing purchased rules",
                    "existing purchased profile metadata is never replaced");
                Assert(FirmTemplateCatalog.BuiltIn().Any(x => x.Firm == "Topstep"),
                    "new presets available without inflating persisted old state");
                Assert(!state.Firms.Any(x => x.Firm == "Topstep"),
                    "unselected reference templates are not persisted");
            }
        }

        private static void TestTrackingOnlyAndLocalSimIsolation()
        {
            using (var engine = new RotationEngine(new MemoryStore(
                DefaultProfiles.CreateSimulationDefaults())))
            {
                AccountRecord sim = Account("approved-sim");
                sim.BrokerAccountId = "Simulated Data Feed :: Sim101";
                engine.Register(sim);
                AccountRecord unverified = Account("track-only");
                unverified.BrokerAccountId = "Broker :: Topstep-50k";
                FirmProfile topstep = FirmTemplateCatalog.BuiltIn().First(
                    x => x.Firm == "Topstep");
                engine.AddUnverifiedFirmProfile(topstep);
                unverified.ProfileId = topstep.Id;
                unverified.InitialBalance = 50000m;
                engine.Register(unverified);
                engine.BeginLocalSimulationDay("2026-06-01", Day1);
                engine.ReconcileLocalSim(new LocalSimulationSnapshot
                {
                    AccountId = sim.BrokerAccountId, AsOfUtc = Day1,
                    LocalSimulatorVerified = true, Connected = true,
                    Complete = true, Cash = 25000m, Equity = 25000m,
                    Positions = 0, WorkingOrders = 0
                });
                engine.ApproveLocalSimAccount(sim.Id, true);
                engine.ArmSimulation();
                Assert(engine.RouteApprovedLocalSim(
                    Signal("isolated-local-sim", Day1)).Accepted,
                    "tracking-only foreign firm cannot block approved LOCAL SIM");
                Assert(engine.Snapshot().Accounts.Single(x =>
                    x.Id == unverified.Id).Status == AccountStatus.Paused,
                    "tracked prop account remains non-executable");
                Assert(!engine.Snapshot().Accounts.Single(x =>
                    x.Id == unverified.Id).BrokerReconciled,
                    "tracking-only account is never given fake broker confirmation");
            }
        }

        private static void TestManualRuleReviewAndMultiTierScaling()
        {
            EngineState defaults=DefaultProfiles.CreateSimulationDefaults();
            FirmProfile p=FirmTemplateCatalog.BuiltIn().First(x=>
                x.Firm=="Lucid" && x.AccountSize==50000 &&
                x.TemplateLabel.Contains("Flex") &&
                x.TemplateLabel.Contains("40%") &&
                x.TemplateLabel.Contains("DLL off"));
            Assert(AccountRules.FundedTierForCompletedDay(p,0m)==20 &&
                AccountRules.FundedTierForCompletedDay(p,1000m)==30 &&
                AccountRules.FundedTierForCompletedDay(p,2000m)==40,
                "Lucid 50K published funded 20/30/40 scaling reference");
            Assert(AccountRules.FundedTierForCompletedDay(p,1500m)==30,
                "scaling holds until next official profit threshold");
            using(var manager=new RotationEngine(new MemoryStore(defaults)))
            {
                manager.AddUnverifiedFirmProfile(p);
                var e=new RuleReviewEvidence {
                    SourceUrl=p.OfficialRulesUrl,
                    SourceVersion="2026-12-05 official rule review",
                    ReviewNotes="Checked official evaluations and funded scaling",
                    ReviewedUtc=DateTime.UtcNow,
                    TargetsConsistency=true,DrawdownAndFloor=true,
                    DailyLossAndReset=true,ContractScaling=true,
                    TradingHoursNews=true,PayoutRules=true,
                    AutomationAndRotation=true,AccountProvider=false
                };
                bool incomplete=false;
                try { manager.RecordManualRuleReview(p.Id,e); }
                catch(InvalidOperationException) { incomplete=true; }
                Assert(incomplete,"missing a rule category cannot be reviewed");
                e.AccountProvider=true;
                e.SourceUrl=""; // No external site checking in user-confirmed templates.
                manager.RecordManualRuleReview(p.Id,e);
                FirmProfile stored=manager.Snapshot().Firms.Single(x=>x.Id==p.Id);
                Assert(stored.RuleReview!=null &&
                    stored.RuleReview.Current(DateTime.UtcNow),
                    "signed review evidence persists through XML snapshot");
                Assert(!stored.Reviewed &&
                    !stored.AutomatedTradingPermitted &&
                    !stored.CrossAccountAllocationPermitted,
                    "operator review does not enable prop broker execution");
            }
            var stale=new RuleReviewEvidence {
                SourceUrl=p.OfficialRulesUrl,
                SourceVersion="outdated",
                ReviewNotes="Historical source",
                ReviewedUtc=DateTime.UtcNow.AddDays(-31),
                TargetsConsistency=true,DrawdownAndFloor=true,
                DailyLossAndReset=true,ContractScaling=true,
                TradingHoursNews=true,PayoutRules=true,
                AutomationAndRotation=true,AccountProvider=true
            };
            Assert(!stale.Current(DateTime.UtcNow),
                "evidence automatically expires after 30 days");

            // Migration of a previously registered 50K account must add
            // only missing official reference tiers, never remap accounts
            // or silently promote a template to broker-approved.
            EngineState legacy=DefaultProfiles.CreateSimulationDefaults();
            FirmProfile older=FirmTemplateCatalog.BuiltIn().First(x=>
                x.Id==p.Id);
            older.FundedStartingMicro=0;
            older.FundedScalingTiers.Clear();
            older.MinimumPayout=0m;
            legacy.Firms.Add(older);
            AccountRecord existing=Account("historical-lucid-50k");
            existing.ProfileId=older.Id;
            existing.InitialBalance=50000m;
            legacy.Accounts.Add(existing);
            using(var migrated=new RotationEngine(new MemoryStore(legacy)))
            {
                EngineState current=migrated.Snapshot();
                FirmProfile upgraded=current.Firms.Single(x=>x.Id==older.Id);
                Assert(upgraded.FundedScalingTiers.Count==3 &&
                    upgraded.MinimumPayout==500m &&
                    current.Accounts.Single().ProfileId==older.Id,
                    "old linked 50K ref safely receives official tier values");
                Assert(upgraded.RuleReview!=null &&
                    !upgraded.RuleReview.Current(DateTime.UtcNow) &&
                    !upgraded.Reviewed,
                    "migrated rule changes require new operator review");
            }
        }

        private static void TestAutomaticSimRoiScenario()
        {
            var state=DefaultProfiles.CreateSimulationDefaults();
            state.Accounts.Add(new AccountRecord {
                Id="roi-pass",LocalSimApproved=true,
                Stage=AccountStage.Evaluation,
                Status=AccountStatus.PassedReview
            });
            state.Accounts.Add(new AccountRecord {
                Id="roi-fail",LocalSimApproved=true,
                Stage=AccountStage.Evaluation,
                Status=AccountStatus.Failed
            });
            state.Accounts.Add(new AccountRecord {
                Id="roi-funded",LocalSimApproved=true,
                Stage=AccountStage.Funded,
                Status=AccountStatus.Active
            });
            state.Reservations.Add(new Reservation {
                Id="roi-win",VerifiedLocalSimPnl=true,
                VerifiedLocalSimNetPnl=85m,
                State=ReservationState.Completed
            });
            state.Reservations.Add(new Reservation {
                Id="roi-loss",VerifiedLocalSimPnl=true,
                VerifiedLocalSimNetPnl=-35m,
                State=ReservationState.Completed
            });
            state.Reservations.Add(new Reservation {
                Id="roi-unknown",VerifiedLocalSimPnl=false,
                State=ReservationState.RecoveredFlat
            });
            SimRoiReport r=SimRoiCalculator.FromState(state);
            Assert(r.TrackedAccounts==3 && r.PassedReviews==1 &&
                r.Failed==1 && r.Funded==1 && r.PayoutReady==0,
                "ROI tracks actual saved SIM lifecycle, no user inputs");
            Assert(r.Evaluations==2 && r.AssumedEvaluationFees==112m &&
                r.ReviewedSimPayoutsNet==0m &&
                r.ScenarioNet==-112m && r.ScenarioRoi==-1m,
                "direct-funded accounts are not invented as purchased evaluations");
            Assert(r.VerifiedTradePnl==50m && r.VerifiedWins==1 &&
                r.VerifiedLosses==1 && r.UnverifiedTrades==1,
                "ROI separates verified trade PnL and unknown prior exits");
            state.TotalPayoutsNet=300m;
            r=SimRoiCalculator.FromState(state);
            Assert(r.ScenarioNet==188m &&
                r.ScenarioRoi==188m/112m,
                "read-only model ROI uses only recorded synthetic payout cash");
            state.Accounts.Clear();
            r=SimRoiCalculator.FromState(state);
            Assert(!r.ScenarioRoi.HasValue,
                "zero-account scenario has no misleading divide-by-zero ROI");
        }

        private static void TestRoiFunnelAndMonthlyHistory()
        {
            var state=DefaultProfiles.CreateSimulationDefaults();
            var topstep=FirmTemplateCatalog.BuiltIn().First(p=>p.Firm=="Topstep");
            state.Firms.Add(topstep);
            DateTime nov=new DateTime(2026,11,5,15,0,0,DateTimeKind.Utc);
            DateTime novPass=new DateTime(2026,11,25,15,0,0,DateTimeKind.Utc);
            DateTime dec=new DateTime(2026,12,5,15,0,0,DateTimeKind.Utc);
            for(int i=0;i<3;i++)
            {
                state.Accounts.Add(new AccountRecord {
                    Id="eval-"+i,
                    LocalSimApproved=true,
                    ProfileId=DefaultProfiles.LucidFlex25K().Id,
                    Stage=i==1? AccountStage.Funded : AccountStage.Evaluation,
                    Status=i==0? AccountStatus.PassedReview :
                        i==2? AccountStatus.Failed : AccountStatus.Active,
                    RegisteredUtc=nov,
                    BeganAsEvaluation=true,
                    AssumedEvaluationFeeAtRegistration=56m,
                    EverPassedEvaluation=i!=2,
                    PassedUtc=i==2? default(DateTime):novPass,
                    CompletedPayouts=i==1?1:0
                });
            }
            // A firm account begun directly as funded has no purchased eval.
            state.Accounts.Add(new AccountRecord {
                Id="funded-direct",ProfileId=topstep.Id,
                Stage=AccountStage.Funded,Status=AccountStatus.Active,
                RegisteredUtc=nov,BeganAsEvaluation=false
            });
            state.Reservations.Add(new Reservation {
                Id="win",AccountId="eval-0",State=ReservationState.Completed,
                VerifiedLocalSimPnl=true,VerifiedLocalSimNetPnl=150m,
                VerifiedCloseUtc=nov
            });
            state.Reservations.Add(new Reservation {
                Id="loss",AccountId="eval-1",State=ReservationState.Completed,
                VerifiedLocalSimPnl=true,VerifiedLocalSimNetPnl=-100m,
                VerifiedCloseUtc=dec
            });
            state.Reservations.Add(new Reservation {
                Id="old-no-pnl",State=ReservationState.Completed
            });
            state.SimPayoutLedger.Add(new SimPayoutLedgerEntry {
                AccountId="eval-1",RecordedUtc=dec,
                GrossAmount=1000m,NetAmount=900m
            });
            state.TotalPayoutsNet=900m;
            state.CompletedPayoutCycles=1;
            var roi=SimRoiCalculator.FromState(state,
                new DateTime(2026,12,15,18,0,0,DateTimeKind.Utc));
            Assert(roi.Evaluations==3 && roi.PassedEvaluations==2 &&
                roi.Payouts==1 && roi.PayingEvaluationAccounts==1 &&
                roi.Firms==2 && roi.AssumedEvaluationFees==168m,
                "evaluations, passes, payout accounts, fee estimate and firm sites are unique");
            Assert(roi.PassRate==2m/3m && roi.PayoutRate==0.5m &&
                roi.EvalToPayoutRate==1m/3m &&
                Math.Abs(roi.PassRate.Value*roi.PayoutRate.Value-
                    roi.EvalToPayoutRate.Value)<0.000000000001m,
                "pass rate times payout rate equals unique eval-to-payout rate (within decimal precision)");
            Assert(roi.TotalTrades==3 && roi.VerifiedTrades==2 &&
                roi.VerifiedWins==1 && roi.VerifiedLosses==1 &&
                roi.UnverifiedTrades==1 && roi.StrategyProfitFactor==1.5m &&
                roi.WinRate==0.5m,
                "net PF and WR exclude historical trades with unverified P&L");
            SimRoiMonth n=roi.Months.Single(m=>
                m.Year==2026 && m.Month==11);
            SimRoiMonth d=roi.Months.Single(m=>
                m.Year==2026 && m.Month==12);
            Assert(n.Evaluations==3 && n.Passed==2 && n.Spend==168m &&
                n.VerifiedTrades==1 && n.Payouts==0,
                "Nov stats bucket purchase, pass and first verified win by date");
            Assert(d.Payouts==1 && d.PayoutCash==900m &&
                d.VerifiedTrades==1 && d.Losses==1 && d.GrossLosses==100m,
                "Dec stats bucket reviewed SIM payout cash and verified loss");
            Assert(roi.ReviewedSimPayoutsNet==900m &&
                roi.ScenarioNet==732m && roi.ScenarioRoi==732m/168m,
                "scenario net is SIM recorded payout cash less modeled fee spend");

            // Legacy migration must never turn absent timestamps into
            // fabricated monthly cash or infer a direct-funded eval.
            var legacy=DefaultProfiles.CreateSimulationDefaults();
            legacy.Accounts.Add(new AccountRecord {
                Id="undated-eval",Stage=AccountStage.Evaluation,
                Status=AccountStatus.PassedReview,LocalSimApproved=true
            });
            legacy.TotalPayoutsNet=250m;
            legacy.CompletedPayoutCycles=1;
            var prior=SimRoiCalculator.FromState(legacy,
                new DateTime(2026,12,15,18,0,0,DateTimeKind.Utc));
            Assert(prior.Evaluations==1 && prior.PassedEvaluations==1 &&
                prior.UndatedEvaluations==1 && prior.UndatedPasses==1 &&
                prior.UndatedPayouts==1 && prior.UndatedPayoutCash==250m &&
                prior.Months.All(m=>m.Evaluations==0 && m.Passed==0 &&
                    m.PayoutCash==0m),
                "legacy lifetime metrics remain while monthly date gaps are disclosed");
        }

        private static void TestFirstHardStopReasonPersistence()
        {
            var store=new MemoryStore(DefaultProfiles.CreateSimulationDefaults());
            using(var engine=new RotationEngine(store))
            {
                Assert(!engine.Snapshot().GlobalKill,
                    "fresh SIM begins without an emergency stop");
                engine.SetGlobalKill(true,
                    "HARD STOP: broker exposure Sim102 / unexpected order state");
                EngineState first=engine.Snapshot();
                Assert(first.GlobalKill && !first.AutoRunRequested &&
                    first.LastStopReason.Contains("Sim102") &&
                    first.LastStopUtc.Kind==DateTimeKind.Utc,
                    "first emergency stop records its cause and UTC time");
                engine.SetGlobalKill(true,
                    "Later callback must never overwrite the first cause");
                Assert(engine.Snapshot().LastStopReason==first.LastStopReason &&
                    engine.Snapshot().LastStopUtc==first.LastStopUtc,
                    "subsequent broker callbacks cannot mask original stop trigger");
                engine.SetGlobalKill(false);
                Assert(!engine.Snapshot().GlobalKill &&
                    engine.Snapshot().LastStopReason==first.LastStopReason,
                    "operator reset preserves original stop diagnostic history");
            }
            using(var reopened=new RotationEngine(store))
            {
                Assert(reopened.Snapshot().LastStopReason.Contains("Sim102"),
                    "latched stop cause survives process restart");
                reopened.SetGlobalKill(true,
                    "Fresh failure after reset");
                Assert(reopened.Snapshot().LastStopReason=="Fresh failure after reset",
                    "next distinct stop records its new actual cause");
            }
        }

        private static void TestCrossLifecycleBrokerDailyCap()
        {
            var state=DefaultProfiles.CreateSimulationDefaults();
            string day=TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,
                TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"))
                .ToString("yyyy-MM-dd");
            var previous=Account("PREVIOUS");
            previous.BrokerAccountId="SIM-REUSED-ACCOUNT";
            previous.Status=AccountStatus.Closed;
            previous.TradingDay=day;
            previous.TodayTradeCount=1;
            state.Accounts.Add(previous);
            state.Reservations.Add(new Reservation {
                Id="legacy-res",AccountId=previous.Id,
                TradingDay=day,State=ReservationState.Completed,
                Contracts=1
            });
            using(var engine=new RotationEngine(new MemoryStore(state)))
            {
                var again=Account("NEW-RECORD");
                again.BrokerAccountId=previous.BrokerAccountId;
                engine.Register(again);
                var copy=engine.Snapshot().Accounts.Single(x=>
                    x.Id=="NEW-RECORD");
                Assert(copy.TodayTradeCount>=1 && copy.TradingDay==day,
                    "readding an archived SIM inherits consumed broker-day slot");
                DateTime now=DateTime.UtcNow;
                engine.ConfirmSimulatedAccount(again.Id,now);
                engine.SetManualPause(again.Id,false);
                engine.BeginTradingDay(day,now);
                engine.ArmSimulation();
                TradeSignal sig=Signal("new-record-same-day",now);
                sig.TradingDay=day;
                Assert(!engine.Route(sig).Accepted,
                    "new lifecycle ID cannot evade one trade per broker per day");
            }
        }

        private static void TestCashCreditsCannotBuyEvaluationPass()
        {
            DateTime now=DateTime.UtcNow;
            var state=DefaultProfiles.CreateSimulationDefaults();
            var eval=Account("CREDIT-EVAL");
            eval.TradingDay=now.ToString("yyyy-MM-dd");
            eval.LastObservedLocalSimCash=25000m;
            eval.LastBrokerUpdateUtc=now.AddSeconds(-1);
            eval.LocalSimDayOpeningCash=25000m;
            eval.Status=AccountStatus.Active;
            eval.ManuallyEnabled=true;
            eval.TradingDays=10;
            state.Accounts.Add(eval);
            using(var engine=new RotationEngine(new MemoryStore(state)))
            {
                engine.ReconcileLocalSim(FundedCashSnapshot(eval,27000m,
                    DateTime.UtcNow));
                var pending=engine.Snapshot().Accounts.Single();
                Assert(pending.WithdrawalReviewRequired &&
                    pending.Status==AccountStatus.Paused &&
                    pending.RealizedPnl==0m &&
                    !AccountRules.CanPassEvaluation(pending,
                        DefaultProfiles.LucidFlex25K()),
                    "outside cash CREDIT quarantined; never an eval pass");
                decimal adjustment=engine.ConfirmNonTradingCashAdjustment(
                    eval.Id,FundedCashSnapshot(eval,27000m,
                        DateTime.UtcNow),DateTime.UtcNow);
                var reviewed=engine.Snapshot().Accounts.Single();
                Assert(adjustment==2000m &&
                    reviewed.ConfirmedNonTradingCashMovement==2000m &&
                    reviewed.RealizedPnl==0m && reviewed.DailyPnl==0m &&
                    AccountRules.EvalProfit(reviewed)==0m &&
                    reviewed.Status==AccountStatus.Paused,
                    "manual credit classification removes unearned profit "
                    +"from evaluation progress, PnL and daily figures");
                Assert(engine.Snapshot().CompletedPayoutCycles==0 &&
                    !engine.Snapshot().Accounts.Single()
                        .WithdrawalReviewRequired,
                    "credit does not create a payout or persistent cash loop");
                engine.ReconcileLocalSim(FundedCashSnapshot(eval,27000m,
                    DateTime.UtcNow));
                Assert(!engine.Snapshot().Accounts.Single()
                    .WithdrawalReviewRequired,
                    "unchanged broker cash never reopens the same credit review");
                bool repeatDenied=false;
                try
                {
                    engine.ConfirmNonTradingCashAdjustment(eval.Id,
                        FundedCashSnapshot(eval,27000m,DateTime.UtcNow),
                        DateTime.UtcNow);
                }
                catch(InvalidOperationException){repeatDenied=true;}
                Assert(repeatDenied,
                    "external cash adjustment cannot be confirmed twice");
            }
        }

        private static void TestDrawdownFloorAndFundedCycleAfterPayout()
        {
            DateTime now=DateTime.UtcNow;
            var state=DefaultProfiles.CreateSimulationDefaults();
            var funded=FundedWithdrawalTestAccount("FLOOR-EOD",now,26500m);
            funded.PeakEndOfDayBalance=27000m;
            state.Accounts.Add(funded);
            using(var engine=new RotationEngine(new MemoryStore(state)))
            {
                engine.RecordReviewedPayout(funded.Id,1000m,now);
                var paid=engine.Snapshot().Accounts.Single();
                Assert(paid.DrawdownFloor==26500m &&
                    paid.PayoutCycleProfit==0m,
                    "reviewed payout cannot lower prior locked drawdown");
                engine.BeginLocalSimulationDay("2099-09-08",DateTime.UtcNow);
                var later=engine.Snapshot().Accounts.Single();
                Assert(later.DrawdownFloor>=26500m,
                    "EOD drawdown routine cannot reduce the conservative post-payout floor");
                Assert(later.FrozenScalingMicroContracts==
                    DefaultProfiles.LucidFlex25K().FundedStartingMicro,
                    "contract scale uses new payout-cycle profit, not cash "
                    +"or profits earned before payout");
            }
        }

        private static void TestDistinctFundedPromotionAndRoiLink()
        {
            DateTime now=DateTime.UtcNow;
            var state=DefaultProfiles.CreateSimulationDefaults();
            var passed=Account("PASSED-PARENT",balance:26500m);
            passed.Status=AccountStatus.PassedReview;
            passed.EverPassedEvaluation=true;
            passed.BeganAsEvaluation=true;
            passed.TradingDays=6;
            passed.LargestProfitDay=450m;
            passed.BrokerAccountId="LOCAL-SIM::Sim177";
            state.Accounts.Add(passed);
            using(var engine=new RotationEngine(new MemoryStore(state)))
            {
                var target=FundedCashSnapshot(passed,25000m,now);
                target.AccountId="LOCAL-SIM::Sim178";
                string id=engine.LinkPassedEvaluationToFundedSim(
                    passed.Id,target,now);
                var snap=engine.Snapshot();
                var source=snap.Accounts.Single(a=>a.Id==passed.Id);
                var funded=snap.Accounts.Single(a=>a.Id==id);
                Assert(snap.Accounts.Count==2 &&
                    source.Status==AccountStatus.PassedReview &&
                    source.Stage==AccountStage.Evaluation &&
                    funded.Status==AccountStatus.Paused &&
                    funded.Stage==AccountStage.Funded &&
                    funded.OriginEvaluationAccountId==source.Id &&
                    funded.BrokerAccountId!=source.BrokerAccountId &&
                    funded.InitialBalance==25000m &&
                    !funded.ManuallyEnabled && !funded.LocalSimApproved,
                    "promotion retains passed evaluation and registers "
                    +"different, flat, paused funded broker identity");
                Assert(SimRoiCalculator.FromState(snap).Evaluations==1 &&
                    SimRoiCalculator.FromState(snap).PassedEvaluations==1 &&
                    SimRoiCalculator.FromState(snap).AssumedEvaluationFees==
                        state.Settings.SimulationEvalFee,
                    "promotion does not create another evaluation purchase");
                bool duplicate=false;
                try { engine.LinkPassedEvaluationToFundedSim(
                    passed.Id,target,now); }
                catch(InvalidOperationException){duplicate=true;}
                Assert(duplicate,"one passed evaluation cannot be linked twice");
                var paid=engine.Snapshot();
                paid.Accounts.Single(a=>a.Id==id).CompletedPayouts=1;
                paid.Accounts.Single(a=>a.Id==id).Status=AccountStatus.Closed;
                var roi=SimRoiCalculator.FromState(paid);
                Assert(roi.PayingEvaluationAccounts==1 &&
                    roi.EvalToPayoutRate==1m &&
                    roi.Evaluations==1,
                    "linked funded payout flows back to exactly one eval-to-payout conversion");
            }
        }

        private static void TestPersistedDailyDedupeCompactionAndScale()
        {
            var state=DefaultProfiles.CreateSimulationDefaults();
            state.SeenSignalDay="2026-06-01";
            for(int i=0;i<4000;i++)
                state.SeenSignalIds.Add("OLD-DAY-"+i);
            for(int i=0;i<250;i++)
            {
                var a=Account("SCALE-"+i);
                a.Status=AccountStatus.Paused;
                a.TradingDay="2026-06-01";
                state.Accounts.Add(a);
            }
            for(int i=0;i<2000;i++)
                state.Reservations.Add(new Reservation {
                    Id="historical-retained-"+i,
                    AccountId="SCALE-"+(i%250),
                    TradingDay="2026-06-01",
                    State=ReservationState.Completed,
                    VerifiedLocalSimPnl=true,
                    VerifiedLocalSimNetPnl=i==0?25m:1m
                });
            var perf=System.Diagnostics.Stopwatch.StartNew();
            using(var engine=new RotationEngine(new MemoryStore(state)))
            {
                engine.BeginLocalSimulationDay("2026-06-02",Day1.AddDays(1));
                var next=engine.Snapshot();
                Assert(next.SeenSignalIds.Count==0 &&
                    next.SeenSignalDay=="2026-06-02" &&
                    next.Accounts.Count==250 &&
                    next.Reservations.Count==2000 &&
                    next.Reservations[0].VerifiedLocalSimNetPnl==25m &&
                    SimRoiCalculator.FromState(next).VerifiedTrades==2000,
                    "250-account day rollover compacts 4k obsolete dedupe "
                    +"IDs without losing 2k verified trade/ROI records");
                for(int i=0;i<3;i++)
                {
                    var copy=StateCodec.Copy(engine.Snapshot());
                    Assert(copy.Accounts.Count==250 &&
                        copy.Reservations.Count==2000 &&
                        copy.SeenSignalDay=="2026-06-02",
                        "large durable account snapshot deep-copy stays consistent");
                }
            }
            perf.Stop();
            Console.WriteLine("STRESS PASS: 250 accounts / 2000 historical "
                +"verified trades / 4000 old signal IDs in "+
                perf.ElapsedMilliseconds+"ms (CI test stub, not VPS).");
        }

        private static void TestLegacyDedupeMigrationAndArchivedRisk()
        {
            var state=DefaultProfiles.CreateSimulationDefaults();
            state.SeenSignalIds.Add("legacy-current-day-processed");
            // Legacy state has no SeenSignalDay attribute. Initial startup
            // MUST keep dedupe keys even if the account is already day-set.
            var old=Account("LEGACY-DEDUP");
            old.TradingDay="2026-06-01";
            old.Status=AccountStatus.Paused;
            state.Accounts.Add(old);
            using(var engine=new RotationEngine(new MemoryStore(state)))
            {
                engine.BeginLocalSimulationDay("2026-06-01",Day1);
                Assert(engine.Snapshot().SeenSignalIds.Contains(
                    "legacy-current-day-processed"),
                    "upgrade preserves same-day dedupe IDs from older XML");
                engine.BeginLocalSimulationDay("2026-06-02",Day1.AddDays(1));
                Assert(!engine.Snapshot().SeenSignalIds.Contains(
                    "legacy-current-day-processed"),
                    "only a subsequent verified trading-day boundary "
                    +"prunes a pre-upgrade signal key");
            }
            var archivedState=DefaultProfiles.CreateSimulationDefaults();
            var blocked=Account("ARCHIVED-CASH-REVIEW");
            blocked.BrokerAccountId="SIM-UNRESOLVED";
            blocked.Status=AccountStatus.Closed;
            blocked.WithdrawalReviewRequired=true;
            archivedState.Accounts.Add(blocked);
            using(var engine=new RotationEngine(new MemoryStore(archivedState)))
            {
                var again=Account("NEW-PAID-EVAL");
                again.BrokerAccountId=blocked.BrokerAccountId;
                bool refused=false;
                try { engine.Register(again); }
                catch(InvalidOperationException){refused=true;}
                Assert(refused && engine.Snapshot().Accounts.Count==1,
                    "remove/re-add cannot erase unresolved cash review "
                    +"and silently rebaseline the same broker identity");
            }
        }

        private static void TestManualPostPayoutRiskReviewGuard()
        {
            var state=DefaultProfiles.CreateSimulationDefaults();
            DateTime now=DateTime.UtcNow;
            var funded=FundedWithdrawalTestAccount(
                "POST-PAYOUT-FLOOR",now,26500m);
            funded.Status=AccountStatus.Paused;
            funded.WithdrawalReviewRequired=false;
            funded.PostWithdrawalRiskReviewRequired=true;
            funded.Balance=26000m;
            funded.Equity=26000m;
            state.Accounts.Add(funded);
            using(var engine=new RotationEngine(new MemoryStore(state)))
            {
                bool denied=false;
                try { engine.ResolvePostPayoutRiskReview(funded.Id,
                    FundedCashSnapshot(funded,26000m,DateTime.UtcNow),
                    DateTime.UtcNow); }
                catch(InvalidOperationException){denied=true;}
                Assert(denied && engine.Snapshot().Accounts.Single()
                    .PostWithdrawalRiskReviewRequired,
                    "operator cannot waive locked floor while broker cash "
                    +"is below that floor");
            }
            funded.Balance=26700m;
            funded.Equity=26700m;
            using(var engine=new RotationEngine(new MemoryStore(state)))
            {
                engine.ResolvePostPayoutRiskReview(funded.Id,
                    FundedCashSnapshot(funded,26700m,DateTime.UtcNow),
                    DateTime.UtcNow);
                var cleared=engine.Snapshot().Accounts.Single();
                Assert(!cleared.PostWithdrawalRiskReviewRequired &&
                    cleared.Status==AccountStatus.Paused &&
                    !cleared.ManuallyEnabled &&
                    cleared.DrawdownFloor==26500m,
                    "fresh broker cash ABOVE same firm floor clears only "
                    +"the SIM risk review, never auto-resumes or lowers floor");
            }
        }

        private static void TestFlatFailedAccountDoesNotStopHealthyRotation()
        {
            DateTime now=DateTime.UtcNow;
            string day=TimeZoneInfo.ConvertTimeFromUtc(now,
                TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"))
                .ToString("yyyy-MM-dd");
            var state=DefaultProfiles.CreateSimulationDefaults();
            var failed=Account("BREACHED",balance:24400m,floor:24500m);
            failed.Status=AccountStatus.Active;
            failed.ManuallyEnabled=true;
            failed.TradingDay=day;
            failed.LastBrokerUpdateUtc=now.AddSeconds(-1);
            failed.LastObservedLocalSimCash=24400m;
            failed.LocalSimDayOpeningCash=24400m;
            var good=Account("HEALTHY");
            good.Status=AccountStatus.Active;
            good.ManuallyEnabled=true;
            good.TradingDay=day;
            good.LastBrokerUpdateUtc=now.AddSeconds(-1);
            good.BrokerConnected=true;
            good.BrokerReconciled=true;
            good.BrokerDataAuthoritative=true;
            good.PermissionsConfirmed=true;
            good.RuleSettingsConfirmed=true;
            good.NewsPermissionConfirmed=true;
            good.TradingHoursConfirmed=true;
            good.DailyLossLimitSettingConfirmed=true;
            state.Accounts.Add(failed);
            state.Accounts.Add(good);
            using(var engine=new RotationEngine(new MemoryStore(state)))
            {
                // Every persisted broker confirmation deliberately expires
                // at engine restart. Reconcile the healthy sibling first,
                // exactly as the LOCAL SIM executor does at startup.
                engine.ConfirmSimulatedAccount(good.Id,now);
                engine.ArmSimulation();
                engine.ReconcileLocalSim(FundedCashSnapshot(failed,
                    24400m,DateTime.UtcNow));
                EngineState after=engine.Snapshot();
                Assert(after.Accounts.Single(a=>a.Id==failed.Id).Status==
                    AccountStatus.Failed && !after.GlobalKill,
                    "verified-flat failed evaluation is isolated, not "
                    +"a global safety-stop on healthy accounts");
                TradeSignal signal=Signal("healthy-after-fail",now);
                signal.TradingDay=day;
                RouteDecision routed=engine.Route(signal);
                Assert(routed.Accepted && routed.AccountId==good.Id,
                    "healthy account can receive next signal after "
                    +"another broker-flat account fails evaluation; route="+
                    routed.Reason+" / kill="+engine.Snapshot().GlobalKill);
            }
            var unresolved=DefaultProfiles.CreateSimulationDefaults();
            failed=Account("OPEN-BREACHED",balance:24400m,floor:24500m);
            failed.Status=AccountStatus.Active;
            failed.ManuallyEnabled=true;
            failed.TradingDay=day;
            failed.LastBrokerUpdateUtc=now.AddSeconds(-1);
            failed.LastObservedLocalSimCash=24400m;
            failed.OpenPositions=1;
            unresolved.Accounts.Add(failed);
            using(var engine=new RotationEngine(new MemoryStore(unresolved)))
            {
                var snap=FundedCashSnapshot(failed,24400m,
                    DateTime.UtcNow);
                snap.Positions=1;
                snap.PositionSide=TradeSide.Long;
                snap.PositionExposureGroup="NQ";
                engine.ReconcileLocalSim(snap);
                Assert(engine.Snapshot().GlobalKill &&
                    engine.Snapshot().LastStopReason.Contains("unresolved"),
                    "account failing drawdown WITH exposure latches "
                    +"portfolio HARD STOP, rather than silently rotating");
            }
        }

        public static void RunAll()
        {
            count = 0;
            TestReadOnlyMultiConnectionDiscovery();
            TestDiscoveryXmlRestart();
            TestDuplicateAndRotation();
            TestRiskAndContractCap();
            TestHedgingAndStaleness();
            TestSafetyAndManualPause();
            TestFirstHardStopReasonPersistence();
            TestAutomaticSimRoiScenario();
            TestRoiFunnelAndMonthlyHistory();
            TestRestartPersistence();
            TestEvaluationLifecycle();
            TestExplicitSameDayFlatRecovery();
            TestVerifiedLocalSimPassTimingAndPnl();
            TestFundedPayout();
            TestBrokerCashWithdrawalReview();
            TestUnreviewedBrokerCashAndRiskFloor();
            TestWithdrawalRolloverAndPortfolioIsolation();
            TestCashCreditsCannotBuyEvaluationPass();
            TestCrossLifecycleBrokerDailyCap();
            TestDrawdownFloorAndFundedCycleAfterPayout();
            TestDistinctFundedPromotionAndRoiLink();
            TestPersistedDailyDedupeCompactionAndScale();
            TestLegacyDedupeMigrationAndArchivedRisk();
            TestManualPostPayoutRiskReviewGuard();
            TestFlatFailedAccountDoesNotStopHealthyRotation();
            TestSimulationAndLimits();
            TestHistoricalCsvReplay();
            TestAccountRegistrationAndArchive();
            TestBatchArchiveLifecycleAndSafety();
            TestUnverifiedFirmProfiles();
            TestNeutralSignalAudit();
            TestExecutionProtectionLifecycle();
            TestUnknownAccountGlobalHedgeLock();
            TestDurableExecutionLedger();
            TestRealLocalSimRouting();
            TestReusableFirmTemplateCatalog();
            TestTrackingOnlyAndLocalSimIsolation();
            TestManualRuleReviewAndMultiTierScaling();
            Console.WriteLine("SELF-TEST PASS: " + count
                + " assertions across 20 deterministic suites.");
        }
    }
}
