// DEVELOPMENT-ONLY MOCK ACCOUNT INTEGRATION TEST.
// No NinjaTrader binaries are linked. This verifies the in-process
// orchestration against deliberate Cbi API stubs, NOT broker functionality.
using System;
using System.Linq;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Media;
using NinjaTrader.Cbi;
using NinjaTrader.NinjaScript.AddOns;
using PropRotation.Core;

namespace PropRotation.CompileCheck
{
    internal static class SimHarness
    {
        private static int checks;
        private static void Verify(bool condition, string explanation)
        {
            if (!condition) throw new Exception("SIM HARNESS FAIL: " + explanation);
            checks++;
        }

        private static Account CreateSim(string name)
        {
            return new Account
            {
                Name = name,
                Provider = Provider.Simulator,
                Cash = 25000,
                Connection = new Connection
                {
                    Status = ConnectionStatus.Connected,
                    PriceStatus = ConnectionStatus.Connected,
                    Options = new ConnectionOptions
                    {
                        // The DATA connection can report Live although
                        // this account uses the local Simulator provider.
                        Name = "Simulated Data Feed", Mode = Mode.Live
                    }
                }
            };
        }

        private static string EasternDay()
        {
            var et = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,
                TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"));
            return et.ToString("yyyy-MM-dd");
        }

        private static TradeSignal Signal(string key)
        {
            return new TradeSignal
            {
                Id = key, StrategyId = "NT8-STUB-SIM", Instrument = "MNQ 03-27",
                ExposureGroup = "NQ", TradingDay = EasternDay(),
                CreatedUtc = DateTime.UtcNow, Direction = TradeSide.Long,
                StopPoints = 25m, TargetPoints = 37.50m, TickSize = 0.25m,
                PointValue = 2m, RoundTripCommissionPerContract = 1.50m,
                ExpectedSlippageTicksPerSide = 2m,
                SessionAndNewsVerified = false
            };
        }

        private static AccountRecord Register(RotationEngine engine, Account broker)
        {
            var rec = new AccountRecord
            {
                Id = "REG-" + broker.Name,
                BrokerAccountId = ReadOnlyAccountTelemetry.Key(broker),
                ProfileId = DefaultProfiles.LucidFlex25K().Id,
                InitialBalance = 25000m,
                Stage = AccountStage.Evaluation,
                OpenSide = TradeSide.Flat
            };
            engine.Register(rec);
            return rec;
        }

        private static void FullStubFill(Account account)
        {
            Order entry = account.Orders.Single(x => x.Name.StartsWith("PR-ENTRY-"));
            Verify(entry.OrderType == OrderType.Market && entry.Quantity > 0,
                "accepted market order on selected local SIM");
            account.SimFill(entry, entry.Quantity, 20000.0);
            Verify(account.Orders.Count(x => x.Name == "PR-STOP") == 1,
                "entry fill created stop");
            Verify(account.Orders.Count(x => x.Name == "PR-TARGET") == 1,
                "entry fill created target");
            var stop = account.Orders.Single(x => x.Name == "PR-STOP");
            var target = account.Orders.Single(x => x.Name == "PR-TARGET");
            Verify(stop.Oco == target.Oco && stop.Oco != "",
                "stop and target have common nonempty OCO ID");
            Verify(stop.Quantity == entry.Quantity && target.Quantity == entry.Quantity,
                "protection quantity equals filled quantity");
        }

        private static void CloseStubTrade(Account account,
            PropRotationSimExecutor sim, RotationEngine engine, bool winner,
            int expectedCompleted)
        {
            Order entry = account.Orders.Single(o => o.Name.StartsWith("PR-ENTRY-"));
            var stop = account.Orders.Single(o => o.Name == "PR-STOP");
            var target = account.Orders.Single(o => o.Name == "PR-TARGET");
            account.Positions.Add(new Position
            {
                MarketPosition = MarketPosition.Long,
                Quantity = entry.Quantity,
                Instrument = entry.Instrument
            });
            sim.Tick();
            Verify(engine.Snapshot().ExecutionProtection.Any(p => p.Protected
                && p.FilledContracts == entry.Quantity),
                "SIM filled quantity protected by broker-accepted OCO orders");
            Order exit = winner ? target : stop;
            Order sibling = winner ? stop : target;
            double exitPrice = winner ? target.LimitPrice : stop.StopPrice;
            account.SimFill(exit, entry.Quantity, exitPrice);
            sibling.OrderState = OrderState.Cancelled; // mocked broker OCO
            account.Positions.Clear();
            double pnl = (exitPrice - 20000.0) * 2.0 * entry.Quantity;
            account.Cash += pnl;
            sim.Tick();
            Verify(engine.Snapshot().CompletedTrades == expectedCompleted,
                "only verified flat broker exit advances completed trade counter");
            Verify(account.Orders.All(o =>
                o.OrderState == OrderState.Filled
                || o.OrderState == OrderState.Cancelled),
                "no unprotected working order remains after OCO exit");
            Verify(winner ? account.Cash > 25000.0 : account.Cash < 25000.0,
                "realized SIM cash is used, not guessed payoff");
        }

        private static void CheckButtonContrast()
        {
            // Regresses the reported NT8 problem: white-on-light buttons.
            var builder = typeof(PropRotationManagerWindow).GetMethod(
                "ActionButton", BindingFlags.NonPublic | BindingFlags.Static);
            Verify(builder != null, "native manager button factory exists");
            foreach (bool danger in new[] { false, true })
            {
                Button button = (Button)builder.Invoke(null, new object[] {
                    "Visible label", new Action(() => { }), danger
                });
                TextBlock label = button.Content as TextBlock;
                Verify(label != null && label.Text == "Visible label",
                    "button carries a visible text element");
                Verify(Object.ReferenceEquals(label.Foreground, Brushes.White),
                    "label uses explicit white foreground");
                Verify(Object.ReferenceEquals(button.Background,
                    danger ? Brushes.Firebrick : Brushes.DarkSlateGray),
                    "button has high-contrast dark background");
            }
        }

        [STAThread]
        private static int Main()
        {
            try
            {
                CheckButtonContrast();
                var tz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
                var et = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz);
                // The engine only receives signals before 15:56 Eastern.
                // CI qualification here checks order routing during allowed clock hours.
                if (et.Hour > 15 || (et.Hour == 15 && et.Minute >= 56))
                {
                    Console.WriteLine("SIM HARNESS: trading-window test skipped after 15:56 ET");
                    return 0;
                }
                Account.All.Clear();
                var a = CreateSim("Sim101");
                var b = CreateSim("Sim102");
                Account.All.Add(a);
                Account.All.Add(b);

                using (var engine = new RotationEngine(
                    new MemoryStore(DefaultProfiles.CreateSimulationDefaults())))
                using (var sim = new PropRotationSimExecutor(engine))
                {
                    var recA = Register(engine, a);
                    var recB = Register(engine, b);
                    sim.RefreshBrokerStates();
                    sim.Approve(recA.Id);
                    sim.Approve(recB.Id);
                    sim.Arm();
                    Verify(sim.Armed, "armed after two verified local simulator accounts");
                    sim.ReceiveSignal(Signal("unique-1"));
                    Verify(a.Orders.Count(o => o.OrderType == OrderType.Market)
                        + b.Orders.Count(o => o.OrderType == OrderType.Market) == 1,
                        "one signal sends exactly one local SIM market order");
                    var first = a.Orders.Any() ? a : b;
                    var second = ReferenceEquals(first, a) ? b : a;
                    FullStubFill(first);
                    CloseStubTrade(first, sim, engine, true, 1);
                    sim.ReceiveSignal(Signal("unique-2"));
                    Verify(second.Orders.Count(o => o.OrderType == OrderType.Market) == 1,
                        "next unique signal rotates to other local SIM account");
                    FullStubFill(second);
                    CloseStubTrade(second, sim, engine, false, 2);
                    sim.ReceiveSignal(Signal("unique-3"));
                    Verify(engine.Snapshot().Reservations.Count == 2,
                        "third signal skipped after one trade/account/day");
                    sim.ReceiveSignal(Signal("unique-1"));
                    Verify(engine.Snapshot().Reservations.Count == 2,
                        "duplicate signal cannot allocate another order");
                    sim.StopNew();
                    Verify(!sim.Armed, "stop disarms new routing");
                    sim.ReceiveSignal(Signal("stopped-signal"));
                    Verify(engine.Snapshot().Reservations.Count == 2,
                        "no new order after emergency stop");
                }
                // A named 'Sim' account on a LIVE connection MUST fail.
                Account.All.Clear();
                var misleading = CreateSim("Sim103");
                misleading.Provider = Provider.Broker;
                misleading.Connection.Options.Mode = Mode.Simulation;
                Account.All.Add(misleading);
                using (var engine = new RotationEngine(
                    new MemoryStore(DefaultProfiles.CreateSimulationDefaults())))
                using (var sim = new PropRotationSimExecutor(engine))
                {
                    var mapping = Register(engine, misleading);
                    bool rejected = false;
                    try { sim.Approve(mapping.Id); }
                    catch (InvalidOperationException) { rejected = true; }
                    Verify(rejected && !sim.Armed,
                        "Sim-named broker account rejected even when data mode is Simulation");
                }
                Console.WriteLine("SIM ORDER HARNESS PASS: " + checks +
                    " assertions against Cbi stubs; NOT ACTUAL NINJATRADER");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
                return 1;
            }
        }
    }
}
