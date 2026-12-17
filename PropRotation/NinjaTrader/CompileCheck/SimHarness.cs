// DEVELOPMENT-ONLY MOCK ACCOUNT INTEGRATION TEST.
// No NinjaTrader binaries are linked. This verifies the in-process
// orchestration against deliberate Cbi API stubs, NOT broker functionality.
using System;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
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

        private static TradeSignal Signal(string key, string tradingDay = null)
        {
            return new TradeSignal
            {
                Id = key, StrategyId = "NT8-STUB-SIM", Instrument = "MNQ 03-27",
                ExposureGroup = "NQ", TradingDay = tradingDay ?? EasternDay(),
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
            Reservation settled=engine.Snapshot().Reservations.Single(r =>
                r.AccountId=="REG-"+account.Name);
            Verify(settled.VerifiedLocalSimPnl &&
                (winner ? settled.VerifiedLocalSimNetPnl>0m :
                    settled.VerifiedLocalSimNetPnl<0m),
                "SIM losing fills are recorded as verified losses, never mistaken for passes");
        }

        private static void TestScheduledFlattenRollover()
        {
            // Advance only the SIM executor's injected clock. Never change
            // NinjaTrader's 15:58 cutoff, strategy targets or dashboard.
            TimeZoneInfo tz = TimeZoneInfo.FindSystemTimeZoneById(
                "Eastern Standard Time");
            DateTime etDate = TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.UtcNow, tz).Date;
            Func<DateTime, DateTime> toUtc = et => TimeZoneInfo.ConvertTimeToUtc(
                DateTime.SpecifyKind(et, DateTimeKind.Unspecified), tz);
            DateTime now = toUtc(etDate.AddHours(15).AddMinutes(45));
            string day1 = etDate.ToString("yyyy-MM-dd");

            Account.All.Clear();
            Account a = CreateSim("Sim101");
            Account b = CreateSim("Sim102");
            a.SimFlattenPrice = 20012.5; // win by actual simulated cash
            b.SimFlattenPrice = 19991.5; // loss by actual simulated cash
            b.SimFlattenWithoutOrder = true; // NT8 can omit Execution.Order
            Account.All.Add(a);
            Account.All.Add(b);
            using (var engine = new RotationEngine(
                new MemoryStore(DefaultProfiles.CreateSimulationDefaults())))
            using (var sim = new PropRotationSimExecutor(engine, () => now))
            {
                AccountRecord first = Register(engine, a);
                AccountRecord second = Register(engine, b);
                sim.RefreshBrokerStates();
                sim.Approve(first.Id);
                sim.Approve(second.Id);
                sim.Arm();
                sim.ReceiveSignal(Signal("cutoff-open-1", day1));
                sim.ReceiveSignal(Signal("cutoff-open-2", day1));
                Verify(a.Orders.Any(o => o.Name.StartsWith("PR-ENTRY-")) &&
                       b.Orders.Any(o => o.Name.StartsWith("PR-ENTRY-")),
                    "both SIM accounts hold separate pre-cutoff entries");
                FullStubFill(a);
                FullStubFill(b);

                foreach (Account account in new[] { a, b })
                {
                    Order entry = account.Orders.Single(o =>
                        o.Name.StartsWith("PR-ENTRY-"));
                    account.Positions.Add(new Position {
                        Instrument = entry.Instrument, Quantity = entry.Quantity,
                        MarketPosition = MarketPosition.Long
                    });
                }
                sim.Tick();
                Verify(engine.Snapshot().ExecutionProtection.Count(p => p.Protected) == 2,
                    "both active SIM positions have accepted OCO protection");

                now = toUtc(etDate.AddHours(15).AddMinutes(58));
                sim.Tick(); // exact existing cutoff executes Account.Flatten()
                sim.Tick(); // confirms Close fill, terminal OCO and cash snapshot

                EngineState closed = engine.Snapshot();
                Verify(!sim.Armed, "scheduled cutoff disarms new SIM routing");
                Verify(!closed.GlobalKill,
                    "protected routine 15:58 flatten does not latch permanent stop");
                Verify(sim.ActiveSessions == 0,
                    "both scheduled flatten sessions reconciled and removed");
                Verify(closed.Reservations.Count == 2 &&
                       closed.Reservations.All(r => r.State == ReservationState.Completed),
                    "both reservations settled instead of remaining Uncertain");
                Verify(closed.CompletedTrades == 2,
                    "each scheduled Close settlement counted exactly once");
                Verify(closed.ExecutionProtection.Count(x =>
                    x.Lifecycle == EntryLifecycle.ClosedVerified) == 2,
                    "both close executions have verified terminal protection ledgers");

                foreach (Account account in new[] { a, b })
                {
                    Verify(account.Positions.Count == 0,
                        "scheduled cutoff leaves each SIM account flat");
                    Verify(account.Orders.Count(o => o.Name == "Close" &&
                        o.OrderState == OrderState.Filled) == 1,
                        "NinjaTrader creates one separate Close fill per SIM");
                    Verify(account.Orders.Where(o =>
                        o.Name == "PR-STOP" || o.Name == "PR-TARGET").Count() == 2 &&
                        account.Orders.Where(o =>
                        o.Name == "PR-STOP" || o.Name == "PR-TARGET")
                        .All(o => o.OrderState == OrderState.Cancelled),
                        "both original OCO bracket orders cancel at cutoff");
                    Verify(account.Orders.All(o =>
                        o.OrderState == OrderState.Filled ||
                        o.OrderState == OrderState.Cancelled),
                        "no working orders remain after scheduled flatten");
                    AccountRecord record = closed.Accounts.Single(x =>
                        x.BrokerAccountId == ReadOnlyAccountTelemetry.Key(account));
                    Verify(record.Balance == Convert.ToDecimal(account.Cash),
                        "manager settlement matches actual broker SIM cash");
                    Verify(record.DayNetProfit ==
                        Convert.ToDecimal(account.Cash-25000d),
                        "realized daily P&L equals actual SIM cash delta");
                }
                Verify(a.Cash > 25000 && b.Cash < 25000,
                    "positive/negative actual P&L both settled");

                DateTime nextTradingDay = etDate.AddDays(1);
                while (nextTradingDay.DayOfWeek == DayOfWeek.Saturday ||
                       nextTradingDay.DayOfWeek == DayOfWeek.Sunday)
                    nextTradingDay = nextTradingDay.AddDays(1);
                now = toUtc(nextTradingDay.AddHours(9).AddMinutes(45));
                sim.ResetStop(); // normal operator STOP reset; NOT auto-arm
                Verify(!sim.Armed, "next trading day starts disarmed");
                sim.RefreshBrokerStates(); // safely rolls the day
                Verify(engine.Snapshot().Accounts.All(x => x.TodayTradeCount == 0),
                    "new trading day resets the per-account daily trade count");
                sim.Arm();
                Verify(sim.Armed, "normal operator rearming works after settlement");
                sim.ReceiveSignal(Signal("next-day-new-signal",
                    nextTradingDay.ToString("yyyy-MM-dd")));
                Verify(engine.Snapshot().Reservations.Count == 3 &&
                    engine.Snapshot().Reservations.Last().State ==
                        ReservationState.Submitted,
                    "new day can route again after verified scheduled flatten");
                sim.StopAndFlattenSim();
            }
        }

        private static void TestConnectionGroupedBulkDiscovery()
        {
            Account.All.Clear();
            var alpha=CreateSim("EVAL-001");
            var beta=CreateSim("EVAL-002");
            var gamma=CreateSim("EVAL-003");
            var delta=CreateSim("EVAL-004");
            foreach(var a in new[]{alpha,beta,gamma,delta})
                a.Provider=Provider.Broker; // never submit orders to these
            alpha.Connection.Options.Name="Prop Login A";
            beta.Connection.Options.Name="Prop Login A";
            gamma.Connection.Options.Name="Prop Login B";
            delta.Connection.Options.Name="Prop Login B";
            Account.All.Add(alpha);Account.All.Add(beta);
            Account.All.Add(gamma);Account.All.Add(delta);
            var store=new MemoryStore(DefaultProfiles.CreateSimulationDefaults());
            string[] expected={
                "Prop Login A :: EVAL-001", "Prop Login A :: EVAL-002",
                "Prop Login B :: EVAL-003", "Prop Login B :: EVAL-004"
            };
            var listed=AccountDiscovery.Discover(expected,new AccountRecord[0]);
            Verify(listed.Count==4 &&
                listed.Count(x=>x.Connection=="Prop Login A")==2 &&
                listed.Count(x=>x.Connection=="Prop Login B")==2,
                "two under one login and two on another connection group separately");
            using(var engine=new RotationEngine(store))
            using(var sim=new PropRotationSimExecutor(engine))
            {
                var window=new PropRotationManagerWindow(engine,sim);
                try
                {
                    var flags=BindingFlags.NonPublic|BindingFlags.Instance;
                    var chooser=(ComboBox)typeof(PropRotationManagerWindow)
                        .GetField("availableConnectionChoice",flags).GetValue(window);
                    var grid=(DataGrid)typeof(PropRotationManagerWindow)
                        .GetField("availableAccountsGrid",flags).GetValue(window);
                    var tabs=(window.Content as DockPanel).Children
                        .OfType<TabControl>().Single();
                    tabs.SelectedIndex=2;
                    Verify(chooser.Items.Contains("Prop Login A") &&
                        chooser.Items.Contains("Prop Login B"),
                        "native account directory exposes each NinjaTrader connection");
                    chooser.SelectedItem="Prop Login A";
                    var rows=grid.Items.OfType<
                        PropRotationManagerWindow.AvailableAccountRow>().ToArray();
                    Verify(rows.Length==2 &&
                        rows.All(x=>x.ConnectionGroup=="Prop Login A"),
                        "connection filter scopes bulk selection without other logins");
                    grid.SelectedItems.Clear();
                    foreach(var row in rows) grid.SelectedItems.Add(row);
                    typeof(PropRotationManagerWindow)
                        .GetMethod("RegisterDisabledAccounts",flags)
                        .Invoke(window,null);
                    var state=engine.Snapshot();
                    Verify(state.Accounts.Count==2 &&
                        state.Accounts.All(x=>x.Status==PropRotation.Core.AccountStatus.Paused &&
                            !x.ManuallyEnabled && !x.LocalSimApproved &&
                            !x.BrokerReconciled && !x.BrokerDataAuthoritative &&
                            x.Stage==AccountStage.Evaluation),
                        "bulk registration persists firm/stage and always disables prop accounts");
                    Verify(state.Accounts.All(x=>x.ProfileId==state.Accounts[0].ProfileId),
                        "firm plan is assigned per account, not inferred from login");
                    Verify(alpha.Orders.Count==0 && beta.Orders.Count==0,
                        "bulk discovery submits no orders to either broker account");
                    chooser.SelectedItem="Prop Login B";
                    grid.SelectedItems.Clear();
                    foreach(var row in grid.Items.OfType<
                        PropRotationManagerWindow.AvailableAccountRow>().ToArray())
                        grid.SelectedItems.Add(row);
                    var stage=(ComboBox)typeof(PropRotationManagerWindow)
                        .GetField("accountStage",flags).GetValue(window);
                    stage.SelectedIndex=1;
                    typeof(PropRotationManagerWindow)
                        .GetMethod("RegisterDisabledAccounts",flags)
                        .Invoke(window,null);
                    state=engine.Snapshot();
                    Verify(state.Accounts.Count==4 &&
                        state.Accounts.Count(x=>x.Stage==AccountStage.Funded)==2 &&
                        state.Accounts.All(x=>!x.ManuallyEnabled && !x.LocalSimApproved),
                        "second connection can bulk assign different stage disabled");
                    Verify(gamma.Orders.Count==0 && delta.Orders.Count==0,
                        "no prop order transmission on second connection");
                }
                finally {window.Close();}
            }
            using(var reopened=new RotationEngine(store))
            {
                var saved=reopened.Snapshot();
                Verify(saved.Accounts.Count==4 &&
                    saved.Accounts.Select(x=>x.BrokerAccountId).Distinct().Count()==4 &&
                    saved.Accounts.All(x=>x.Status==PropRotation.Core.AccountStatus.Paused),
                    "all four discovered broker identities survive engine restart");
                var rediscovered=AccountDiscovery.Discover(expected,saved.Accounts);
                Verify(rediscovered.All(x=>x.Tracked) &&
                    rediscovered.Count(x=>x.Stage==AccountStage.Funded)==2,
                    "reconnect discovers same accounts without duplicate registration");
            }
            Account.All.Clear();
        }

        private static void CheckTemplatePicker()
        {
            Account.All.Clear();
            Account.All.Add(CreateSim("Sim101"));
            using (var engine = new RotationEngine(
                new MemoryStore(DefaultProfiles.CreateSimulationDefaults())))
            using (var sim = new PropRotationSimExecutor(engine))
            {
                var window = new PropRotationManagerWindow(engine, sim);
                try
                {
                    var container = window.Content as DockPanel;
                    Verify(container != null,
                        "manager uses a standard WPF root container");
                    var tabs = container.Children.OfType<TabControl>().Single();
                    string[] labels = { "Dashboard", "Accounts", "Add Accounts",
                        "Strategies", "Trades & Activity", "Performance",
                        "Risk & Sizing", "Firm Templates" };
                    Verify(tabs.Items.Count == labels.Length,
                        "managed and available accounts have separate named tabs");
                    for (int i=0; i<labels.Length; i++)
                    {
                        var page = tabs.Items[i] as TabItem;
                        Verify(page != null &&
                            (page.Header as TextBlock)!=null &&
                            ((TextBlock)page.Header).Text == labels[i],
                            "all sidebar navigation destinations exist");
                        var scroll = page.Content as ScrollViewer;
                        Verify(scroll != null &&
                            scroll.VerticalScrollBarVisibility ==
                                ScrollBarVisibility.Auto &&
                            scroll.HorizontalScrollBarVisibility ==
                                ScrollBarVisibility.Disabled,
                            "each tab scrolls vertically without horizontal overflow");
                    }
                    var windowType = typeof(PropRotationManagerWindow);
                    var flags = BindingFlags.NonPublic | BindingFlags.Instance;
                    var available=(DataGrid)windowType.GetField(
                        "availableAccountsGrid",flags).GetValue(window);
                    Verify(available!=null &&
                        available.SelectionMode==DataGridSelectionMode.Extended &&
                        available.SelectionUnit==DataGridSelectionUnit.FullRow &&
                        available.Height>=400 &&
                        available.EnableRowVirtualization &&
                        ScrollViewer.GetVerticalScrollBarVisibility(available)==
                            ScrollBarVisibility.Visible &&
                        ScrollViewer.GetHorizontalScrollBarVisibility(available)==
                            ScrollBarVisibility.Auto,
                        "available accounts have a bounded, genuinely scrollable "
                        +"virtualized multi-select directory");
                    Verify(available.Columns.Any(c=>
                            Convert.ToString(c.Header)=="Added?") &&
                        available.Columns.Any(c=>
                            Convert.ToString(c.Header)=="Connection") &&
                        available.Columns.Any(c=>
                            Convert.ToString(c.Header)=="NT8 observation") &&
                        available.Columns.Any(c=>
                            Convert.ToString(c.Header)=="Details / Next step"),
                        "directory exposes broker observation and eligibility details");
                    tabs.SelectedIndex=2;
                    Verify(available.Items.OfType<
                        PropRotationManagerWindow.AvailableAccountRow>()
                        .Any(row=>row.AccountName=="Sim101" &&
                            row.AddedLabel=="NO" &&
                            row.CanAddOrResume),
                        "new tab lists connected, not-yet-added LOCAL SIM accounts");
                    var search=(TextBox)windowType.GetField(
                        "availableSearch",flags).GetValue(window);
                    search.Text="Sim999";
                    Verify(!available.Items.OfType<
                        PropRotationManagerWindow.AvailableAccountRow>().Any(),
                        "search filters accounts without enumerating an enormous list");
                    search.Text="";
                    Verify(available.Items.OfType<
                        PropRotationManagerWindow.AvailableAccountRow>()
                        .Any(row=>row.AccountName=="Sim101"),
                        "clearing search restores the available accounts");
                    tabs.SelectedIndex=1;
                    var managedPage=(StackPanel)((ScrollViewer)
                        ((TabItem)tabs.Items[1]).Content).Content;
                    var addPage=(StackPanel)((ScrollViewer)
                        ((TabItem)tabs.Items[2]).Content).Content;
                    Func<StackPanel,string,bool> hasAction=(page,label)=>
                        page.Children.OfType<WrapPanel>()
                            .SelectMany(panel=>panel.Children.OfType<Button>())
                            .Any(button=>((button.Content as TextBlock)!=null) &&
                                ((TextBlock)button.Content).Text==label);
                    Verify(!hasAction(managedPage,"Apply Template") &&
                        hasAction(addPage,"Apply Template"),
                        "Apply Template appears ONLY in Add Accounts beside its firm picker");
                    Verify(hasAction(managedPage,"Reconcile Withdrawal") &&
                        hasAction(managedPage,"Reconcile Adjustment") &&
                        hasAction(managedPage,"Review Payout Risk") &&
                        hasAction(managedPage,"Promote Passed → Funded SIM"),
                        "cash credit/debit, post-payout risk and linked funded SIM workflows are native Accounts actions");
                    var addHeader=available.ColumnHeaderStyle.Setters
                        .OfType<Setter>().FirstOrDefault(x=>
                            x.Property==FrameworkElement.ContextMenuProperty);
                    var addMenu=addHeader==null ? null :
                        addHeader.Value as ContextMenu;
                    Verify(addMenu!=null &&
                        addMenu.Items.OfType<MenuItem>().Any(x=>
                            Convert.ToString(x.Header)=="Columns…") &&
                        addMenu.Items.OfType<MenuItem>().Any(x=>
                            Convert.ToString(x.Header)=="Reset to Default"),
                        "Add Accounts has independent column visibility and reset menu");
                    Verify(available.Columns.All(c=>
                        !String.IsNullOrWhiteSpace(c.SortMemberPath)),
                        "every Add Accounts header has an explicit sortable property");
                    Verify(available.Columns.First(c=>
                        Convert.ToString(c.Header)=="Cash").SortMemberPath
                            =="CashSort" &&
                        available.Columns.First(c=>
                        Convert.ToString(c.Header)=="F1 Status").SortMemberPath
                            =="StatusLabel",
                        "cash sorts numerically and custom lifecycle badges sort by status");
                    var grid=(DataGrid)windowType.GetField("accountsGrid",flags)
                        .GetValue(window);
                    Verify(grid.Columns.Any(c=>Convert.ToString(c.Header)=="DD left")
                        && grid.Columns.Any(c=>Convert.ToString(c.Header)=="Win days left"),
                        "Accounts grid displays both new compact columns");
                    Verify(grid.Columns.All(c=>
                        !String.IsNullOrWhiteSpace(c.SortMemberPath)) &&
                        grid.Columns.First(c=>
                            Convert.ToString(c.Header)=="Balance")
                            .SortMemberPath=="BalanceSort" &&
                        grid.Columns.First(c=>
                            Convert.ToString(c.Header)=="Win days left")
                            .SortMemberPath=="WinningDaysLeftSort",
                        "every managed account header sorts, with numeric values for cash and days");
                    var optional=grid.Columns.FirstOrDefault(c=>
                        Convert.ToString(c.Header)=="Unrealized P/L");
                    Verify(optional!=null &&
                        optional.Visibility==Visibility.Collapsed &&
                        grid.Columns.Any(c=>
                            Convert.ToString(c.Header)=="Connection" &&
                            c.Visibility==Visibility.Collapsed),
                        "extra equity, PnL and connection fields are available but hidden by default");
                    Verify(grid.SelectionMode==DataGridSelectionMode.Extended &&
                        grid.SelectionUnit==DataGridSelectionUnit.FullRow,
                        "Accounts supports Ctrl/Shift multiple full-row selection for bulk removal");
                    Verify(grid.CanUserReorderColumns && grid.CanUserResizeColumns,
                        "Accounts grid supports drag reorder and edge resize");
                    var contextSetter=grid.ColumnHeaderStyle.Setters
                        .OfType<Setter>().FirstOrDefault(x=>
                            x.Property==FrameworkElement.ContextMenuProperty);
                    var context=contextSetter==null ? null :
                        contextSetter.Value as ContextMenu;
                    Verify(context!=null &&
                        context.Items.OfType<MenuItem>().Any(x=>
                            Convert.ToString(x.Header)=="Columns…") &&
                        context.Items.OfType<MenuItem>().Any(x=>
                            Convert.ToString(x.Header)=="Reset to Default"),
                        "right-click Accounts header offers Columns and Reset to Default");
                    var notice=windowType.GetField("actionNotice",flags)
                        .GetValue(window) as TextBlock;
                    Verify(notice!=null &&
                        notice.Visibility==System.Windows.Visibility.Collapsed,
                        "routine refused-action notices are inline and non-modal");
                    var signedCurrency=windowType.GetMethod(
                        "FormatSignedCurrency",BindingFlags.NonPublic|
                        BindingFlags.Static);
                    Verify(signedCurrency!=null &&
                        (string)signedCurrency.Invoke(null,new object[]{0m})==
                            0m.ToString("C2") &&
                        (string)signedCurrency.Invoke(null,new object[]{2m})==
                            "+"+2m.ToString("C2") &&
                        (string)signedCurrency.Invoke(null,new object[]{-2m})==
                            (-2m).ToString("C2"),
                        "dashboard P&L formats zero, positive and negative cash values");
                    var pnl=(TextBlock)windowType.GetField(
                        "dashboardPnl",flags).GetValue(window);
                    Verify(pnl.Text==0m.ToString("C2"),
                        "empty trading day displays zero currency, not literal C2");
                    tabs.SelectedIndex=0;
                    windowType.GetMethod("ShowRefusal",flags).Invoke(
                        window,new object[]{"Select an account showing CASH REVIEW."});
                    Verify(notice.Visibility==Visibility.Visible &&
                        notice.Text.Contains("CASH REVIEW"),
                        "a refusal remains visible on its originating page");
                    tabs.SelectedIndex=1;
                    Verify(notice.Visibility==Visibility.Collapsed &&
                        String.IsNullOrEmpty(notice.Text),
                        "navigating to another page clears a stale refusal");
                    var roi=windowType.GetField("roiValues",flags)
                        .GetValue(window) as TextBlock[];
                    Verify(roi!=null && roi.Length==16 &&
                        roi.All(v=>v!=null),
                        "ROI Tracker has sixteen read-only account, funnel and strategy KPIs");
                    var monthly=windowType.GetField("roiMonthlyGrid",flags)
                        .GetValue(window) as DataGrid;
                    Verify(monthly!=null && monthly.Columns.Count==10 &&
                        monthly.IsReadOnly &&
                        monthly.Columns.Any(c=>Convert.ToString(c.Header)=="Win %") &&
                        monthly.Columns.Any(c=>Convert.ToString(c.Header)=="PF"),
                        "ROI Tracker has a 12-month event-dated read-only performance table");
                    var formula=windowType.GetField("roiFormula",flags)
                        .GetValue(window) as TextBlock;
                    Verify(formula!=null && formula.Text.Contains("×") &&
                        formula.Text.Contains("="),
                        "ROI funnel displays pass rate × payout rate = eval-to-payout rate");
                    var profileField = windowType.GetField("profileId", flags);
                    var firmField = windowType.GetField("firmChoice", flags);
                    Verify(profileField != null && firmField != null,
                        "template and firm selection controls exist");
                    var profile = (ComboBox)profileField.GetValue(window);
                    var firm = (ComboBox)firmField.GetValue(window);
                    Verify(profile.DisplayMemberPath == "Label",
                        "WPF template dropdown binds human-readable labels");
                    Verify(profile.Items.Count > 0 && profile.SelectedItem != null,
                        "default Lucid saved templates appear");
                    Verify(profile.SelectedItem.ToString().Contains("Lucid Flex"),
                        "default preset is human-readable, not a class name");
                    Verify(firm.Items.Count >= 5 &&
                        firm.Items.Contains("TradeDay") &&
                        firm.Items.Contains("MyFundedFutures"),
                        "all current built-in firm families appear; retired Apex stays absent");
                    firm.SelectedItem = "TradeDay";
                    Verify(profile.Items.Cast<object>().Any(x =>
                        x.ToString().Contains("Quick Pay")),
                        "changing firms reveals program/size template choices");
                    firm.SelectedItem = "Tradeify";
                    Verify(profile.Items.Cast<object>().Any(x =>
                        x.ToString().Contains("Select")),
                        "payout option templates appear for Tradeify");
                    Verify(engine.Snapshot().Firms.Count < 20,
                        "opening template dropdown does not persist unused catalog");
                    var editPicker=(ComboBox)windowType.GetField(
                        "editTemplateChoice",flags).GetValue(window);
                    Verify(editPicker.Items.Count>=60,
                        "any built-in firm template is selectable for editing");
                    var choice=editPicker.Items.Cast<object>().First(
                        x=>x.ToString().Contains("Topstep") &&
                            x.ToString().Contains("$50K"));
                    editPicker.SelectedItem=choice;
                    var editLoss=(TextBox)windowType.GetField(
                        "editTemplateLoss",flags).GetValue(window);
                    var editFirm=(TextBox)windowType.GetField(
                        "editTemplateFirm",flags).GetValue(window);
                    Verify(editFirm.Text=="Topstep" &&
                        editLoss.Text=="2000",
                        "template editor loads selected firm reference values");
                    var checks=(CheckBox[])windowType.GetField(
                        "reviewChecks",flags).GetValue(window);
                    Verify(checks!=null && checks.Length==8,
                        "Templates contains eight required manual verification checks");
                    var reviewSource=(TextBox)windowType.GetField(
                        "reviewSource",flags).GetValue(window);
                    Verify(reviewSource.Text.StartsWith("https://"),
                        "official firm reference opens in source field");
                    var riskPicker=(ComboBox)windowType.GetField(
                        "riskSizeChoice",flags).GetValue(window);
                    Verify(riskPicker.Items.Cast<object>().Any(x=>
                        x.ToString()=="$25K") &&
                        riskPicker.Items.Cast<object>().Any(x=>
                        x.ToString()=="$50K") &&
                        riskPicker.Items.Cast<object>().Any(x=>
                        x.ToString()=="$100K") &&
                        riskPicker.Items.Cast<object>().Any(x=>
                        x.ToString()=="$150K"),
                        "risk profile picker uses readable dollar tiers");
                    riskPicker.SelectedItem=riskPicker.Items.Cast<object>()
                        .First(x=>x.ToString()=="$50K");
                    var normal=(TextBox)windowType.GetField(
                        "normalMinimum",flags).GetValue(window);
                    Verify(normal.Text=="400",
                        "switching risk size loads its own saved risk minimum");
                }
                finally { window.Close(); }
            }
        }

        private static void TestReferenceSim103AndTemplateEdit()
        {
            Account.All.Clear();
            Account broker=CreateSim("Sim103");
            broker.Cash=50000.0;
            Account.All.Add(broker);
            var defaults=DefaultProfiles.CreateSimulationDefaults();
            FirmProfile original=FirmTemplateCatalog.BuiltIn().First(p=>
                p.Firm=="Lucid" && p.AccountSize==50000 &&
                p.TemplateLabel.Contains("40%"));
            defaults.Firms.Add(original);
            using(var engine=new RotationEngine(new MemoryStore(defaults)))
            using(var sim=new PropRotationSimExecutor(engine))
            {
                var record=new AccountRecord
                {
                    Id="REG-Sim103",
                    BrokerAccountId=ReadOnlyAccountTelemetry.Key(broker),
                    ProfileId=original.Id,
                    InitialBalance=50000m,
                    Stage=AccountStage.Funded,
                    OpenSide=TradeSide.Flat
                };
                engine.Register(record);
                Verify(!engine.Snapshot().Accounts.Single().LocalSimApproved,
                    "new 50K SIM stays paused until explicit approval");
                var cloneState=new EngineState();
                cloneState.Firms.Add(original);
                FirmProfile edited=StateCodec.Copy(cloneState).Firms.Single();
                edited.Id="USER-EDIT-SIM103";
                edited.Version="USER-EDITED-REFERENCE";
                edited.TemplateLabel="Lucid Flex 50K edited SIM only";
                edited.MaxLoss=2100m;
                edited.Reviewed=false;
                edited.AutomatedTradingPermitted=false;
                edited.CrossAccountAllocationPermitted=false;
                engine.AddUnverifiedFirmProfile(edited);
                sim.ChangePausedTemplate(record.Id,edited.Id);
                var changed=engine.Snapshot();
                Verify(changed.Accounts.Single().ProfileId==edited.Id &&
                    changed.Accounts.Single().Status ==
                        PropRotation.Core.AccountStatus.Paused &&
                    !changed.Accounts.Single().LocalSimApproved,
                    "paused SIM reassigned only after verified-flat cash match");
                Verify(changed.Firms.First(p=>p.Id==original.Id).MaxLoss==
                    original.MaxLoss &&
                    changed.Firms.First(p=>p.Id==edited.Id).MaxLoss==2100m,
                    "original preset stays unchanged, custom copy is saved");
                sim.Approve(record.Id);
                var approved=engine.Snapshot();
                AccountRecord a=approved.Accounts.Single();
                FirmProfile p=approved.Firms.Single(x=>x.Id==a.ProfileId);
                Verify(a.LocalSimApproved &&
                    a.BrokerReconciled && a.ManuallyEnabled &&
                    a.Status==PropRotation.Core.AccountStatus.Active,
                    "custom 50K funded SIM can resume without firm verification");
                Verify(!p.Reviewed && !p.AutomatedTradingPermitted &&
                    !p.CrossAccountAllocationPermitted,
                    "SIM consent cannot mark real firm automation as verified");
                Verify(AccountRules.MaxMicroContracts(a,p)>0 &&
                    AccountRules.MaxMicroContracts(a,p)<=p.EvaluationMaxMicro &&
                    a.DrawdownFloor==47900m,
                    "funded SIM uses saved scaling rules and edited max loss");
                sim.Arm();
                Verify(sim.Armed,
                    "new 50K funded SIM can join local SIM execution rotation");
                bool editActive=false;
                try { sim.ChangePausedTemplate(record.Id,original.Id); }
                catch(InvalidOperationException) { editActive=true; }
                Verify(editActive,"active approved SIM template cannot be overwritten");
                sim.StopNew();
            }
        }

        private static void TestAccountHealthDots()
        {
            var state=DefaultProfiles.CreateSimulationDefaults();
            FirmProfile p=state.Firms.First(x=>x.AccountSize==25000 &&
                x.Reviewed);
            p.RuleReview=new RuleReviewEvidence {
                SourceUrl=p.OfficialRulesUrl,
                SourceVersion="2026-12 official",
                ReviewNotes="Official rule checklist and contract caps checked",
                ReviewedUtc=DateTime.UtcNow,
                TargetsConsistency=true,DrawdownAndFloor=true,
                DailyLossAndReset=true,ContractScaling=true,
                TradingHoursNews=true,PayoutRules=true,
                AutomationAndRotation=true,AccountProvider=true
            };
            var account=new AccountRecord {
                Id="health-sim",ProfileId=p.Id,
                Status=PropRotation.Core.AccountStatus.Active,
                ManuallyEnabled=true,LocalSimApproved=true,
                BrokerReconciled=true,BrokerDataAuthoritative=true,
                BrokerConnected=true,PermissionsConfirmed=true,
                RuleSettingsConfirmed=true,TradingHoursConfirmed=true,
                NewsPermissionConfirmed=true,
                DailyLossLimitSettingConfirmed=true,
                LastBrokerUpdateUtc=DateTime.UtcNow,
                FrozenScalingMicroContracts=p.EvaluationMaxMicro,
                BrokerPermittedMicroContracts=p.EvaluationMaxMicro,
                InitialBalance=25000m,Balance=25000m,Equity=25000m,
                DrawdownFloor=24000m,
                TodayTradeCount=0
            };
            var snapshot=new ObservedAccount {
                SnapshotRead=true,CandidateLocalSim=true,
                Cash=25000m,NetLiquidation=25000m
            };
            var health=typeof(PropRotationManagerWindow)
                .GetMethod("Health",BindingFlags.NonPublic|BindingFlags.Static);
            Verify(health!=null,
                "account readiness/dot classifier present");
            object[] args={state,account,p,snapshot,true,null,null,null};
            health.Invoke(null,args);
            Verify((string)args[5]=="Ready" &&
                ((string)args[6]).Contains("Ready"),
                "green dot only when SIM verified and fully ready");
            account.TodayTradeCount=state.Settings.TradesPerAccountPerDay;
            health.Invoke(null,args);
            Verify((string)args[5]=="DailyDone" &&
                ((string)args[6]).Contains("Daily trade"),
                "neutral dot shows normal per-account daily trade cap");
            account.OpenPositions=1;
            snapshot.Positions=1;
            snapshot.WorkingOrders=4;
            health.Invoke(null,args);
            Verify((string)args[5]=="Warning" &&
                ((string)args[6]).Contains("being managed"),
                "open protected SIM position must show managing even after daily cap");
            account.OpenPositions=0;
            snapshot.Positions=0;
            snapshot.WorkingOrders=0;
            snapshot.UnknownOrders=1;
            health.Invoke(null,args);
            Verify((string)args[5]=="Blocked" &&
                ((string)args[6]).Contains("Unknown broker"),
                "red dot blocks unknown broker orders");
            snapshot.UnknownOrders=0;
            snapshot.CandidateLocalSim=false;
            health.Invoke(null,args);
            Verify((string)args[5]=="Blocked" &&
                ((string)args[6]).Contains("LOCAL SIM"),
                "external broker never gets false green status");
        }

        private static void TestIndependentLifecycleBadges()
        {
            var state=DefaultProfiles.CreateSimulationDefaults();
            var p=state.Firms.First(x=>x.AccountSize==25000 && x.Reviewed);
            var a=new AccountRecord{
                Id="test-lifecycle",ProfileId=p.Id,
                Stage=AccountStage.Evaluation,
                Status=PropRotation.Core.AccountStatus.Active,
                InitialBalance=25000m,Balance=26500m,Equity=26500m,
                DrawdownFloor=24000m,TradingDays=2,
                TodayTradeCount=1,DayNetProfit=400m,
                LargestProfitDay=550m
            };
            var method=typeof(PropRotationManagerWindow).GetMethod(
                "Lifecycle",BindingFlags.NonPublic|BindingFlags.Static);
            Verify(method!=null,"separate colored lifecycle status classifier exists");
            object[] args={state,a,p,null,null,null};
            method.Invoke(null,args);
            Verify(((string)args[3]).Contains("IN PROGRESS") &&
                ((string)args[4]).Contains("Largest-day share"),
                "profit over target alone cannot masquerade as a SIM pass");
            a.Status=PropRotation.Core.AccountStatus.PassedReview;
            method.Invoke(null,args);
            Verify(((string)args[3]).Contains("PASSED") &&
                ((string)args[4]).Contains("paused"),
                "verified SIM pass has a distinct green milestone");
            a.Status=PropRotation.Core.AccountStatus.Failed;
            method.Invoke(null,args);
            Verify(((string)args[3]).Contains("FAILED"),
                "failed SIM has distinct red lifecycle status");
        }

        private static void TestCashInjectionDuringTradeCannotCountAsPnL()
        {
            foreach(double outsideCash in new[] {1500d,-1500d})
            {
            Account.All.Clear();
            Account broker=CreateSim("Sim118");
            Account.All.Add(broker);
            DateTime now=RecoveryTestUtc();
            using(var engine=new RotationEngine(new MemoryStore(
                DefaultProfiles.CreateSimulationDefaults())))
            using(var sim=new PropRotationSimExecutor(engine,()=>now))
            {
                AccountRecord rec=Register(engine,broker);
                sim.RefreshBrokerStates();
                sim.Approve(rec.Id);
                sim.Arm();
                sim.ReceiveSignal(Signal("cash-injected-during-trade",
                    EasternDayFor(now)));
                FullStubFill(broker);
                Order entry=broker.Orders.Single(o=>
                    o.Name.StartsWith("PR-ENTRY-"));
                Order target=broker.Orders.Single(o=>
                    o.Name=="PR-TARGET");
                Order stop=broker.Orders.Single(o=>o.Name=="PR-STOP");
                broker.Positions.Add(new Position {
                    Instrument=entry.Instrument,Quantity=entry.Quantity,
                    MarketPosition=MarketPosition.Long
                });
                sim.Tick();
                broker.SimFill(target,entry.Quantity,target.LimitPrice);
                stop.OrderState=OrderState.Cancelled;
                broker.Positions.Clear();
                double tradeGross=(target.LimitPrice-20000d) *
                    entry.Quantity*2d;
                broker.Cash+=tradeGross+outsideCash; // unrelated credit/debit
                int count=broker.Orders.Count;
                sim.Tick();
                EngineState blocked=engine.Snapshot();
                Verify(blocked.GlobalKill && !sim.Armed &&
                    blocked.CompletedTrades==0 &&
                    blocked.Reservations.Single().State==
                        ReservationState.Uncertain &&
                    !blocked.Reservations.Single().VerifiedLocalSimPnl &&
                    broker.Orders.Count==count &&
                    blocked.LastStopReason.Contains("cash"),
                    "external +/-$1500 cash change during protected trade "
                    +"cannot be verified as net PnL, ROI or eval progress");
                for(int i=0;i<3;i++)sim.Tick();
                Verify(engine.Snapshot().CompletedTrades==0 &&
                    broker.Orders.Count(o=>o.Name=="Close")==0,
                    "cash mismatch does not invent a replacement order "
                    +"or clear its uncertain reservation");
            }
            }
        }

        private static void TestLocalSimIdentitySurvivesConnectionRename()
        {
            Account.All.Clear();
            Account broker=CreateSim("Sim194");
            Account.All.Add(broker);
            string before=ReadOnlyAccountTelemetry.Key(broker);
            using(var engine=new RotationEngine(new MemoryStore(
                DefaultProfiles.CreateSimulationDefaults())))
            using(var sim=new PropRotationSimExecutor(engine))
            {
                var managed=Register(engine,broker);
                sim.RefreshBrokerStates();
                sim.Approve(managed.Id);
                broker.Connection.Options.Name="Changed Market Data Feed";
                string after=ReadOnlyAccountTelemetry.Key(broker);
                Verify(before!=after &&
                    BrokerIdentity.Same(before,after) &&
                    Object.ReferenceEquals(
                        ReadOnlyAccountTelemetry.ResolveAccount(before),broker),
                    "Sim### identity survives harmless data-connection label changes");
                sim.RefreshBrokerStates();
                var state=engine.Snapshot();
                Verify(state.Accounts.Count==1 &&
                    state.Accounts.Single().BrokerAccountId==before &&
                    state.Accounts.Single().BrokerReconciled &&
                    !state.GlobalKill,
                    "existing managed SIM stays broker-reconciled despite data source rename");
                var newRow=new AccountRecord {
                    Id="duplicate-connection-alias",
                    BrokerAccountId=after,
                    ProfileId=DefaultProfiles.LucidFlex25K().Id,
                    Stage=AccountStage.Evaluation
                };
                bool duplicate=false;
                try { engine.Register(newRow); }
                catch(InvalidOperationException){duplicate=true;}
                Verify(duplicate && engine.Snapshot().Accounts.Count==1,
                    "renaming a data connection cannot register same Sim account twice");
                var window=new PropRotationManagerWindow(engine,sim);
                try
                {
                    var tabs=(window.Content as DockPanel).Children
                        .OfType<TabControl>().Single();
                    tabs.SelectedIndex=2;
                    var flags=BindingFlags.Instance|BindingFlags.NonPublic;
                    var available=(DataGrid)typeof(PropRotationManagerWindow)
                        .GetField("availableAccountsGrid",flags).GetValue(window);
                    var rows=available.Items.OfType<
                        PropRotationManagerWindow.AvailableAccountRow>().ToArray();
                    Verify(rows.Length==1 &&
                        rows[0].AddedLabel=="YES" &&
                        rows[0].Key==after,
                        "Add Accounts shows one managed Sim account after connection rename");
                }
                finally{window.Close();}
            }
            Account.All.Clear();
        }

        private static void TestFundedLinkUsesSeparateVerifiedBroker()
        {
            Account.All.Clear();
            Account eval=CreateSim("Sim189");
            Account funded=CreateSim("Sim190");
            eval.Cash=26500;
            funded.Cash=25000;
            Account.All.Add(eval);Account.All.Add(funded);
            var state=DefaultProfiles.CreateSimulationDefaults();
            var passed=new AccountRecord {
                Id="passed-eval-189",
                BrokerAccountId=ReadOnlyAccountTelemetry.Key(eval),
                ProfileId=DefaultProfiles.LucidFlex25K().Id,
                Stage=AccountStage.Evaluation,
                Status=PropRotation.Core.AccountStatus.PassedReview,
                BeganAsEvaluation=true,EverPassedEvaluation=true,
                InitialBalance=25000m,Balance=26500m,Equity=26500m,
                DrawdownFloor=24000m,TradingDays=5,
                PeakEndOfDayBalance=26500m,PeakIntradayEquity=26500m
            };
            state.Accounts.Add(passed);
            using(var engine=new RotationEngine(new MemoryStore(state)))
            using(var sim=new PropRotationSimExecutor(engine))
            {
                var trade=new Position {
                    Instrument=Instrument.GetInstrument("MNQ 03-27"),
                    Quantity=1,MarketPosition=MarketPosition.Long
                };
                eval.Positions.Add(trade);
                bool blocked=false;
                try { sim.PromotePassedToSeparateFundedSim(
                    passed.Id,ReadOnlyAccountTelemetry.Key(funded)); }
                catch(InvalidOperationException){blocked=true;}
                Verify(blocked && engine.Snapshot().Accounts.Count==1,
                    "source evaluation cannot be promoted with broker position");
                eval.Positions.Clear();
                var foreign=new Order {
                    Instrument=Instrument.GetInstrument("MNQ 03-27"),
                    OrderState=OrderState.Working,Name="FOREIGN"
                };
                funded.Orders.Add(foreign);
                blocked=false;
                try { sim.PromotePassedToSeparateFundedSim(
                    passed.Id,ReadOnlyAccountTelemetry.Key(funded)); }
                catch(InvalidOperationException){blocked=true;}
                Verify(blocked && engine.Snapshot().Accounts.Count==1,
                    "new funded broker identity must have no unknown working orders");
                funded.Orders.Clear();
                string id=sim.PromotePassedToSeparateFundedSim(
                    passed.Id,ReadOnlyAccountTelemetry.Key(funded));
                EngineState after=engine.Snapshot();
                Verify(after.Accounts.Count==2 &&
                    after.Accounts.Single(a=>a.Id==id).Stage==AccountStage.Funded &&
                    after.Accounts.Single(a=>a.Id==id).Status==
                        PropRotation.Core.AccountStatus.Paused &&
                    after.Accounts.Single(a=>a.Id==id).OriginEvaluationAccountId==
                        passed.Id &&
                    after.Accounts.Single(a=>a.Id==passed.Id).Status==
                        PropRotation.Core.AccountStatus.PassedReview &&
                    !after.Accounts.Single(a=>a.Id==id).LocalSimApproved,
                    "funded link requires two distinct broker-flat SIM accounts and starts paused");
                bool duplicate=false;
                try { sim.PromotePassedToSeparateFundedSim(
                    passed.Id,ReadOnlyAccountTelemetry.Key(funded)); }
                catch(InvalidOperationException){duplicate=true;}
                Verify(duplicate && engine.Snapshot().Accounts.Count==2,
                    "funded promotion is one-time and cannot duplicate evaluation economics");
            }
        }

        private static void TestFundedWithdrawalViaBrokerStub()
        {
            Account.All.Clear();
            Account broker=CreateSim("Sim108");
            broker.Cash=27000;
            Account.All.Add(broker);
            DateTime now=DateTime.UtcNow;
            var state=DefaultProfiles.CreateSimulationDefaults();
            var a=new AccountRecord {
                Id="withdrawal-nt8-108",
                BrokerAccountId=ReadOnlyAccountTelemetry.Key(broker),
                ProfileId=DefaultProfiles.LucidFlex25K().Id,
                Stage=AccountStage.Funded,
                Status=PropRotation.Core.AccountStatus.PayoutReview,
                InitialBalance=25000m, Balance=27000m, Equity=27000m,
                LastObservedLocalSimCash=27000m,
                LocalSimDayOpeningCash=27000m,
                LastBrokerUpdateUtc=now.AddSeconds(-1),
                DrawdownFloor=25100m,
                RealizedPnl=2000m,
                PayoutCycleProfit=2000m,
                PayoutCycleQualifyingDays=5,
                WithdrawableProfit=1000m,
                TradingDay=EasternDay(),
                LocalSimApproved=true,
                BrokerConnected=true,BrokerReconciled=true,
                BrokerDataAuthoritative=true
            };
            state.Accounts.Add(a);
            using(var engine=new RotationEngine(new MemoryStore(state)))
            using(var sim=new PropRotationSimExecutor(engine))
            {
                sim.RefreshBrokerStates();
                Verify(!engine.Snapshot().Accounts.Single()
                    .WithdrawalReviewRequired,
                    "unchanged broker cash does not invent a payout event");
                // External broker cash reduction, no F1 orders/trades.
                broker.Cash=26000;
                sim.RefreshBrokerStates();
                var pending=engine.Snapshot().Accounts.Single();
                Verify(pending.WithdrawalReviewRequired &&
                    pending.Status==PropRotation.Core.AccountStatus.Paused &&
                    !pending.BrokerReconciled &&
                    pending.WatchdogIsolated &&
                    pending.RealizedPnl==2000m,
                    "cash decrease triggers account-local quarantine, not false trading loss");
                decimal reconciled=sim.ConfirmReviewedSimWithdrawal(a.Id);
                var after=engine.Snapshot();
                Verify(reconciled==1000m &&
                    !after.Accounts.Single().WithdrawalReviewRequired &&
                    !after.Accounts.Single().WatchdogIsolated &&
                    after.Accounts.Single().RealizedPnl==2000m &&
                    after.Accounts.Single().DailyPnl==0m,
                    "fresh NT8 Cbi CashValue approves payout without changing strategy PnL");
                Verify(after.SimPayoutLedger.Count==1 &&
                    after.CompletedPayoutCycles==1 &&
                    after.Accounts.Single().Status==
                        PropRotation.Core.AccountStatus.Paused,
                    "confirmed payout records once and remains paused until manual resume");
                sim.RefreshBrokerStates();
                Verify(engine.Snapshot().CompletedPayoutCycles==1 &&
                    engine.Snapshot().Accounts.Single().RealizedPnl==2000m,
                    "later broker polls do not duplicate the payout");
            }
            Account.All.Clear();
        }

        private static void TestDrawdownAndFundedDaysColumns()
        {
            var state=DefaultProfiles.CreateSimulationDefaults();
            FirmProfile profile=state.Firms.First(x =>
                x.AccountSize==25000 && x.Reviewed);
            var account=new AccountRecord {
                Id="column-check", Stage=AccountStage.Evaluation,
                LocalSimApproved=true, BrokerConnected=true,
                BrokerReconciled=true, BrokerDataAuthoritative=true,
                LastBrokerUpdateUtc=DateTime.UtcNow,
                DrawdownFloor=24000m
            };
            var snapshot=new ObservedAccount {
                CandidateLocalSim=true, SnapshotRead=true,
                OrderFeedConnected=true, PriceFeedConnected=true,
                Cash=25000m, NetLiquidation=24950m,
                UnknownOrders=0
            };
            var type=typeof(PropRotationManagerWindow);
            var flags=BindingFlags.NonPublic|BindingFlags.Static;
            var dd=type.GetMethod("DrawdownLeft",flags);
            var wins=type.GetMethod("FundedWinningDaysLeft",flags);
            Verify(dd!=null && wins!=null,
                "read-only drawdown and funded payout-day calculations exist");
            Func<string> left=() => (string)dd.Invoke(null,new object[] {
                state,account,snapshot
            });
            Func<string> days=() => (string)wins.Invoke(null,new object[] {
                account,profile
            });
            Verify(left().Contains("950"),
                "drawdown left uses lower broker cash/equity versus SIM floor");
            Verify(days()=="—","evaluations never show funded winning days");
            account.Stage=AccountStage.Funded;
            account.PayoutCycleQualifyingDays=2;
            Verify(days()==Math.Max(0,profile.ProfitableDaysForPayout-2).ToString(),
                "funded winning days count only completed qualifying days");
            account.PayoutCycleQualifyingDays=profile.ProfitableDaysForPayout+3;
            Verify(days()=="0",
                "funded winning days remaining never becomes negative");
            account.DrawdownFloor=26000m;
            Verify(left().Contains("0"),
                "drawdown remaining clamps to zero when the floor is breached");
            account.DrawdownFloor=24000m;
            account.LastBrokerUpdateUtc=DateTime.UtcNow.AddMinutes(-10);
            Verify(left()=="—","stale broker state hides unreliable drawdown left");
            account.LastBrokerUpdateUtc=DateTime.UtcNow;
            account.BrokerReconciled=false;
            Verify(left()=="—","unreconciled SIM never shows a firm-like safety cushion");
            account.BrokerReconciled=true;
            snapshot.UnknownOrders=1;
            Verify(left()=="—","unknown broker orders suppress drawdown-left figure");
            snapshot.UnknownOrders=0;
            snapshot.PriceFeedConnected=false;
            Verify(left()=="—","disconnected price feed suppresses drawdown-left figure");
        }

        private static void TestLargeAvailableAccountDirectory()
        {
            // A realistic pool must remain a bounded scrolling grid rather
            // than an expanding list embedded in the tab ScrollViewer.
            Account.All.Clear();
            for (int i=100;i<250;i++)
                Account.All.Add(CreateSim("Sim"+i));
            var state=DefaultProfiles.CreateSimulationDefaults();
            string key=ReadOnlyAccountTelemetry.Key(Account.All.First(
                a=>a.Name=="Sim120"));
            state.Accounts.Add(new AccountRecord {
                Id="large-managed",BrokerAccountId=key,
                ProfileId=DefaultProfiles.LucidFlex25K().Id,
                Status=PropRotation.Core.AccountStatus.PassedReview,
                Stage=AccountStage.Evaluation
            });
            using(var engine=new RotationEngine(new MemoryStore(state)))
            using(var sim=new PropRotationSimExecutor(engine))
            {
                var window=new PropRotationManagerWindow(engine,sim);
                try
                {
                    var tabs=(window.Content as DockPanel).Children
                        .OfType<TabControl>().Single();
                    tabs.SelectedIndex=2;
                    var flags=BindingFlags.Instance|BindingFlags.NonPublic;
                    var grid=(DataGrid)typeof(PropRotationManagerWindow)
                        .GetField("availableAccountsGrid",flags)
                        .GetValue(window);
                    var rows=grid.Items.OfType<
                        PropRotationManagerWindow.AvailableAccountRow>().ToArray();
                    Verify(rows.Length==150 &&
                        grid.Height==405 && grid.EnableRowVirtualization &&
                        ScrollViewer.GetVerticalScrollBarVisibility(grid)==
                            ScrollBarVisibility.Visible,
                        "150 NT8 accounts use a fixed-height virtualized directory");
                    Verify(rows.Single(r=>r.AccountName=="Sim120")
                        .AddedLabel=="YES" &&
                        rows.Single(r=>r.AccountName=="Sim121")
                        .AddedLabel=="NO",
                        "added and unadded statuses are accurate for large pools");
                    var original=grid.ItemsSource;
                    grid.SelectedItems.Add(rows.First(r=>r.AccountName=="Sim130"));
                    typeof(PropRotationManagerWindow).GetMethod(
                        "RefreshAvailableAccounts",flags).Invoke(window,null);
                    Verify(Object.ReferenceEquals(original,grid.ItemsSource) &&
                        grid.SelectedItems.Count==1,
                        "unchanged five-second refresh does not reset scrolling or selection");
                    var search=(TextBox)typeof(PropRotationManagerWindow)
                        .GetField("availableSearch",flags).GetValue(window);
                    search.Text="Sim149";
                    Verify(grid.Items.OfType<
                        PropRotationManagerWindow.AvailableAccountRow>()
                        .Count()==1,
                        "search filters 150 registered and unregistered NT8 rows");
                    search.Text="";
                    var unadded=(CheckBox)typeof(PropRotationManagerWindow)
                        .GetField("availableUnaddedOnly",flags)
                        .GetValue(window);
                    unadded.IsChecked=true;
                    Verify(grid.Items.OfType<
                        PropRotationManagerWindow.AvailableAccountRow>()
                        .Count()==149,
                        "not-added filter hides already managed accounts");
                }
                finally { window.Close(); }
            }
            Account.All.Clear();
        }

        private static void TestAvailableAccountStatuses()
        {
            Type windowType=typeof(PropRotationManagerWindow);
            var classify=windowType.GetMethod("DescribeAvailableAccount",
                BindingFlags.NonPublic|BindingFlags.Static);
            Verify(classify!=null,
                "account directory uses broker-verified, testable status classification");
            var profile=DefaultProfiles.LucidFlex25K();
            var flat=new ObservedAccount {
                CandidateLocalSim=true,SnapshotRead=true,
                OrderFeedConnected=true,PriceFeedConnected=true,
                Positions=0,WorkingOrders=0,UnknownOrders=0
            };
            Func<AccountRecord,AccountRecord,ObservedAccount,bool,
                PropRotationManagerWindow.AvailableAccountRow> classifyRow=
                (added,archived,broker,listed)=>
                    (PropRotationManagerWindow.AvailableAccountRow)
                    classify.Invoke(null,new object[]{
                        "Simulated Data Feed :: Sim105",
                        added,archived,profile,broker,listed
                    });
            var fresh=classifyRow(null,null,flat,true);
            Verify(fresh.AddedLabel=="NO" && fresh.CanAddOrResume &&
                fresh.StatusLabel=="Not added",
                "eligible unregistered SIM is clearly marked not added");
            var managed=new AccountRecord {
                Status=PropRotation.Core.AccountStatus.Active,
                Stage=AccountStage.Evaluation
            };
            var current=classifyRow(managed,null,flat,true);
            Verify(current.AddedLabel=="YES" && !current.CanAddOrResume &&
                current.StatusLabel=="Active",
                "active F1-managed account is not mistaken for an unadded account");
            managed.Status=PropRotation.Core.AccountStatus.PassedReview;
            var passed=classifyRow(managed,null,flat,true);
            Verify(passed.AddedLabel=="YES" &&
                passed.StatusLabel=="Passed" &&
                !passed.CanAddOrResume,
                "passed accounts remain added and cannot be reapproved");
            managed.Status=PropRotation.Core.AccountStatus.Paused;
            var paused=classifyRow(managed,null,flat,true);
            Verify(paused.AddedLabel=="YES" && paused.CanAddOrResume,
                "paused, broker-flat LOCAL SIM is eligible for safe resume");
            var archived=new AccountRecord {
                Status=PropRotation.Core.AccountStatus.Closed,
                Stage=AccountStage.Evaluation
            };
            var removed=classifyRow(null,archived,flat,true);
            Verify(removed.AddedLabel=="REMOVED" && removed.CanAddOrResume,
                "archived account is explicitly shown removed, not silently lost");
            flat.WorkingOrders=2;
            var exposure=classifyRow(null,null,flat,true);
            Verify(!exposure.CanAddOrResume &&
                exposure.Detail.Contains("protective orders"),
                "working broker orders block account admission");
            flat.WorkingOrders=0;
            flat.SnapshotRead=false;
            flat.Error="Price or order feed disconnected";
            var offline=classifyRow(managed,null,flat,true);
            Verify(!offline.CanAddOrResume &&
                offline.ConnectionLabel=="DISCONNECTED",
                "disconnected managed account stays visible with exact reason");
            var absent=classifyRow(managed,null,new ObservedAccount(),false);
            Verify(absent.AddedLabel=="YES" &&
                absent.ConnectionLabel=="NOT LISTED",
                "previously added account remains visible when missing from NT8 list");
            var external=new ObservedAccount {
                SnapshotRead=true,OrderFeedConnected=true,
                PriceFeedConnected=true,CandidateLocalSim=false
            };
            var observed=classifyRow(null,null,external,true);
            Verify(observed.ObservationLabel=="EXTERNAL · FLAT (NT8)" &&
                observed.ProviderLabel=="TRACK ONLY" &&
                !observed.CanAddOrResume,
                "flat external NT8 account is observed without SIM approval");
            external.Positions=1;
            observed=classifyRow(null,null,external,true);
            Verify(observed.ObservationLabel=="EXTERNAL · OPEN POSITION" &&
                !observed.CanAddOrResume,
                "external position is visible but cannot enter SIM rotation");
            external.Positions=0;
            external.WorkingOrders=1;
            observed=classifyRow(null,null,external,true);
            Verify(observed.ObservationLabel=="EXTERNAL · WORKING ORDER",
                "external working order is not mistaken for a flat account");
            external.UnknownOrders=1;
            observed=classifyRow(null,null,external,true);
            Verify(observed.ObservationLabel=="EXTERNAL · UNKNOWN ORDER",
                "unknown external order takes precedence over other states");
            external.SnapshotRead=false;
            observed=classifyRow(null,null,external,true);
            Verify(observed.ObservationLabel=="DATA UNAVAILABLE" &&
                !observed.CanAddOrResume,
                "disconnected external data is never inferred flat");
        }

        private static void TestManagerOwnedChartlessSource()
        {
            TimeZoneInfo eastern=TimeZoneInfo.FindSystemTimeZoneById(
                "Eastern Standard Time");
            DateTime etDate=TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.UtcNow,eastern).Date;
            DateTime etTime=etDate.AddHours(10);
            DateTime utc=TimeZoneInfo.ConvertTimeToUtc(etTime,eastern);
            Instrument instrument=Instrument.GetInstrument("MNQ 03-27");
            var candles=new System.Collections.Generic.List<ManagedFourModelBar>();
            for(int i=0;i<=124;i++)
            {
                DateTime t=etTime.AddMinutes(i-124);
                candles.Add(new ManagedFourModelBar
                {
                    Time=t,Open=20000,High=20002,Low=19998,Close=20000
                });
            }
            candles[124].Open=19998;
            candles[124].High=20000;
            candles[124].Low=19988;
            candles[124].Close=19990;
            TradeSignal qualifying=ManagedFourModelMath.Evaluate(
                candles,124,instrument,utc);
            Verify(qualifying!=null &&
                qualifying.StrategyId=="MNQ-FourModel-M2" &&
                qualifying.Direction==TradeSide.Long,
                "same completed candle produces the ROC-fade Long setup");
            Verify(qualifying.StopPoints>0 && qualifying.TargetPoints>0
                && qualifying.Instrument=="MNQ 03-27",
                "chartless envelope carries tick-rounded stop, target and contract");
            // Regression: platform timezone may not be Eastern on a VPS.
            var utcDisplayCandles = candles.Select(b => new ManagedFourModelBar
            {
                Time=b.Time.Add(utc-etTime),
                Open=b.Open,High=b.High,Low=b.Low,Close=b.Close
            }).ToList();
            Verify(ManagedFourModelMath.Evaluate(utcDisplayCandles,124,
                instrument,utc)==null,
                "Eastern-only freshness must not accept UTC-display bars");
            TradeSignal utcQualified=ManagedFourModelMath.Evaluate(
                utcDisplayCandles,124,instrument,utc,TimeZoneInfo.Utc);
            Verify(utcQualified!=null &&
                utcQualified.StrategyId==qualifying.StrategyId,
                "configured UTC display timezone permits valid live bars");
            Verify(ManagedFourModelMath.Evaluate(candles,113,instrument,utc)==null,
                "insufficient 1-minute history cannot produce a signal");
            Verify(ManagedFourModelMath.Evaluate(candles,124,instrument,
                utc.AddMinutes(10))==null,
                "historical/stale completed bars cannot create entries");

            Verify(Instrument.GetInstrument("MNQ")==null,
                "stub reproduces the user's bare MNQ master lookup failure");
            string front=PropRotationManagedSignalHost.ResolveFrontMonth(utc);
            Verify(front.StartsWith("MNQ ") && front.Length==9,
                "NT8 GetNextExpiry selects explicit MNQ front month");
            NinjaTrader.Cbi.Instrument.MonthNameOnly=true;
            try
            {
                string named=PropRotationManagedSignalHost.ResolveFrontMonth(utc);
                Verify(named.StartsWith("MNQ ") &&
                    named.Length==9 &&
                    Char.IsLetter(named[4]),
                    "month-name MNQ DEC26-style instruments auto-resolve");
            }
            finally { NinjaTrader.Cbi.Instrument.MonthNameOnly=false; }
            int events=0;
            using(var host=new PropRotationManagedSignalHost(() => utc))
            {
                host.SignalReady+=signal=>events++;
                bool invalid=false;
                try{host.Start(PropRotationManagedSignalHost.FourModelId,"NQ 03-27");}
                catch(InvalidOperationException){invalid=true;}
                Verify(invalid && !host.Running,
                    "reject chartless non-MNQ contracts");
                host.Start(PropRotationManagedSignalHost.FourModelId,"MNQ 03-27");
                Verify(host.Running && host.Ready &&
                    host.InstrumentName=="MNQ 03-27",
                    "host requests one-minute ETH bars without charts");
                Verify(events==0,
                    "loading historical bars does not replay previous signals");
                var bars=NinjaTrader.Data.BarsRequest.MostRecent;
                host.Stop();
                bars.SimulateNewBar(etTime,19990);
                Verify(events==0 && !host.Running,
                    "stopped feed ignores later updates and makes no orders");
                host.Start(PropRotationManagedSignalHost.FourModelId,"MNQ 03-27");
                Verify(host.Ready && events==0,
                    "host can restart with new history and no duplicates");
                host.Stop();
                host.Start(PropRotationManagedSignalHost.FourModelId);
                Verify(host.Running && host.Ready &&
                    host.InstrumentName==front,
                    "manager starts auto-expiry MNQ feed without manual contract");
                host.Stop();
            }
            DateTime rolloverNow=new DateTime(2026,12,1,15,0,0,
                DateTimeKind.Utc);
            using(var host=new PropRotationManagedSignalHost(
                () => rolloverNow))
            {
                host.Start(PropRotationManagedSignalHost.FourModelId);
                Verify(host.InstrumentName=="MNQ 12-26",
                    "auto contract initially follows December");
                Verify(!host.RestartIfRollover(),
                    "no duplicate reload when front contract unchanged");
                rolloverNow=new DateTime(2026,12,22,15,0,0,
                    DateTimeKind.Utc);
                Verify(host.RestartIfRollover() &&
                    host.InstrumentName=="MNQ 03-27" && host.Ready,
                    "manager rolls feed automatically when no trades open");
                host.Stop();
                Verify(!host.RestartIfRollover() && !host.Running,
                    "manual stop disables background contract switching");
            }
        }

        private static void TestHistoricalFlatRecovery()
        {
            // Two persisted reservations from a previous ET day, with
            // filled entries but without surviving previous-day execution
            // events. Recovery must not invent historical trade P&L.
            Account.All.Clear();
            Account a=CreateSim("Sim101"),b=CreateSim("Sim102");
            a.Cash=25071.50;
            b.Cash=25085.50;
            Account.All.Add(a);Account.All.Add(b);
            TimeZoneInfo zone=TimeZoneInfo.FindSystemTimeZoneById(
                "Eastern Standard Time");
            DateTime today=TimeZoneInfo.ConvertTimeFromUtc(
                DateTime.UtcNow,zone).Date;
            string previous=today.AddDays(-1).ToString("yyyy-MM-dd");
            string current=today.ToString("yyyy-MM-dd");
            var state=DefaultProfiles.CreateSimulationDefaults();
            foreach(Account broker in new[]{a,b})
            {
                string id="REG-"+broker.Name;
                state.Accounts.Add(new AccountRecord
                {
                    Id=id,BrokerAccountId=ReadOnlyAccountTelemetry.Key(broker),
                    ProfileId=DefaultProfiles.LucidFlex25K().Id,
                    InitialBalance=25000m,Balance=25000m,Equity=25000m,
                    LocalSimDayOpeningCash=25000m,
                    TradingDay=previous,TodayTradeCount=1,
                    Stage=AccountStage.Evaluation,Status=PropRotation.Core.AccountStatus.Active,
                    LocalSimApproved=true,ManuallyEnabled=true,
                    OpenSide=TradeSide.Short,OpenPositions=1,WorkingOrders=2,
                    ReservedWorstCaseLoss=400m
                });
                string rid="old-"+broker.Name;
                state.Reservations.Add(new Reservation
                {
                    Id=rid,SignalId="old-signal-"+broker.Name,
                    AccountId=id,TradingDay=previous,
                    State=ReservationState.Uncertain,Contracts=5,
                    CashRisk=400m,FilledQuantity=5,
                    Direction=TradeSide.Short,ReservedUtc=DateTime.UtcNow.AddDays(-1)
                });
                state.ExecutionProtection.Add(new EntryProtectionRecord
                {
                    ReservationId=rid,AccountId=id,
                    Instrument="MNQ 12-26",
                    FilledContracts=5,RequestedContracts=5,
                    Lifecycle=EntryLifecycle.BrokerUnknown,
                    ReconciliationRequired=true
                });
            }
            using(var engine=new RotationEngine(new MemoryStore(state)))
            using(var sim=new PropRotationSimExecutor(engine))
            {
                Verify(sim.OldUncertainReservationCount==2,
                    "two historical reservations recognized for recovery");
                bool blocked=false;
                try{sim.RefreshBrokerStates();}
                catch(InvalidOperationException){blocked=true;}
                Verify(blocked,"cross-day rollover rejects uncertain trades");
                b.Positions.Add(new Position {
                    Instrument=Instrument.GetInstrument("MNQ 12-26"),
                    MarketPosition=MarketPosition.Short, Quantity=5
                });
                bool unsafeAccepted=false;
                try { sim.RecoverPriorDayFlatSim(); unsafeAccepted=true; }
                catch(InvalidOperationException){ }
                Verify(!unsafeAccepted &&
                    engine.Snapshot().Reservations.All(r=>
                        r.State==ReservationState.Uncertain),
                    "any open position blocks atomic two-account recovery");
                b.Positions.Clear();
                int repaired=sim.RecoverPriorDayFlatSim();
                Verify(repaired==2,"verified-flat recovery settles both stale records");
                EngineState recovered=engine.Snapshot();
                Verify(recovered.Reservations.All(r=>
                    r.State==ReservationState.RecoveredFlat &&
                    r.ReconciliationNote.Contains("NOT verified")),
                    "historical reservations are terminal with explicit P&L uncertainty");
                Verify(recovered.CompletedTrades==0 &&
                    recovered.TotalPayoutsNet==0 &&
                    recovered.Accounts.All(x=>x.DayNetProfit==0m),
                    "recovery fabricates no completed trades, profits, or payouts");
                Verify(recovered.Accounts.Single(x=>x.BrokerAccountId==
                    ReadOnlyAccountTelemetry.Key(a)).Balance==25071.50m &&
                    recovered.Accounts.Single(x=>x.BrokerAccountId==
                    ReadOnlyAccountTelemetry.Key(b)).Balance==25085.50m,
                    "restored account balances match actual local SIM snapshots");
                sim.RefreshBrokerStates();
                Verify(engine.Snapshot().Accounts.All(x=>x.TodayTradeCount==0 &&
                    x.TradingDay==current),
                    "recovery releases next-day one-trade slots after rollover");
                sim.Arm();
                Verify(sim.Armed && sim.OldUncertainReservationCount==0,
                    "operator can start normally after recovered-flat audit");
                sim.StopNew();
            }
        }


        private static void TestSameDayReviewedFlatAfterShutdown()
        {
            Account.All.Clear();
            Account broker=CreateSim("Sim104");
            broker.Cash=26240;
            Account.All.Add(broker);
            var tz=TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
            string day=TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,tz)
                .ToString("yyyy-MM-dd");
            var initial=DefaultProfiles.CreateSimulationDefaults();
            initial.Accounts.Add(new AccountRecord {
                Id="REG-Sim104",
                BrokerAccountId=ReadOnlyAccountTelemetry.Key(broker),
                ProfileId=DefaultProfiles.LucidFlex25K().Id,
                InitialBalance=25000m,Balance=25000m,Equity=25000m,
                TradingDay=day,TodayTradeCount=1,OpenPositions=1,
                WorkingOrders=2,LocalSimApproved=true,ManuallyEnabled=true,
                Stage=AccountStage.Evaluation,
                Status=PropRotation.Core.AccountStatus.Active,
                ReservedWorstCaseLoss=120m
            });
            initial.Reservations.Add(new Reservation {
                Id="shutdown-uncertain",AccountId="REG-Sim104",
                TradingDay=day,State=ReservationState.Uncertain,
                FilledQuantity=1m,Contracts=1,CashRisk=120m
            });
            initial.ExecutionProtection.Add(new EntryProtectionRecord {
                ReservationId="shutdown-uncertain",AccountId="REG-Sim104",
                FilledContracts=1,RequestedContracts=1,
                Lifecycle=EntryLifecycle.BrokerUnknown
            });
            using(var engine=new RotationEngine(new MemoryStore(initial)))
            using(var sim=new PropRotationSimExecutor(engine))
            {
                sim.Tick(); // first restart discovers a stale saved reservation
                Verify(engine.Snapshot().GlobalKill,
                    "restart fails closed on uncertain shutdown reservation");
                bool refused=false;
                broker.Positions.Add(new Position {
                    MarketPosition=MarketPosition.Long,Quantity=1,
                    Instrument=Instrument.GetInstrument("MNQ 03-27")
                });
                try { sim.RecoverReviewedFlatSim(); }
                catch(InvalidOperationException) { refused=true; }
                Verify(refused &&
                    engine.Snapshot().Reservations.Single().State ==
                        ReservationState.Uncertain,
                    "same-day operator recovery refuses a still-open position");
                broker.Positions.Clear();
                int recovered=sim.RecoverReviewedFlatSim();
                var state=engine.Snapshot();
                Verify(recovered==1 &&
                    state.Reservations.Single().State==ReservationState.RecoveredFlat &&
                    state.Accounts.Single().TodayTradeCount==1 &&
                    state.Accounts.Single().RecoveryPnlUnverified &&
                    !state.Accounts.Single().ManuallyEnabled &&
                    state.CompletedTrades==0 && state.GlobalKill,
                    "verified-flat same-day recovery keeps daily cap and STOP latch, without fabricated PnL");
                Verify(sim.UnresolvedReservationCount==0,
                    "reviewed flat exit no longer blocks unrelated healthy SIM allocations");
            }
        }

        private static string EasternDayFor(DateTime utc)
        {
            var tz=TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
            return TimeZoneInfo.ConvertTimeFromUtc(utc,tz)
                .ToString("yyyy-MM-dd");
        }

        private static DateTime RecoveryTestUtc()
        {
            var tz=TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
            DateTime date=TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,tz).Date;
            // CI can run on weekends, but F1 routes only in an eligible
            // weekday session. Keep the synthetic broker-clock deterministic.
            while(date.DayOfWeek==DayOfWeek.Saturday ||
                date.DayOfWeek==DayOfWeek.Sunday)
                date=date.AddDays(-1);
            return TimeZoneInfo.ConvertTimeToUtc(
                DateTime.SpecifyKind(date.AddHours(10), DateTimeKind.Unspecified),tz);
        }

        private static void TestOpenSessionCrashAdoption()
        {
            // Abrupt NT8 crash is represented by disposal WITHOUT the normal
            // ShutdownForProcessExit handler (which intentionally flattens).
            Account.All.Clear();
            Account broker=CreateSim("Sim101");
            Account.All.Add(broker);
            var backing=new MemoryStore(DefaultProfiles.CreateSimulationDefaults());
            DateTime now=RecoveryTestUtc();
            string id;
            int initialOrderCount;
            using(var first=new RotationEngine(backing))
            using(var executor=new PropRotationSimExecutor(first,()=>now))
            {
                var record=Register(first,broker); id=record.Id;
                executor.RefreshBrokerStates();
                executor.Approve(id);
                executor.Arm();
                executor.ReceiveSignal(Signal("crash-open-1",
                    TimeZoneInfo.ConvertTimeFromUtc(now,
                        TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"))
                        .ToString("yyyy-MM-dd")));
                FullStubFill(broker);
                var entry=broker.Orders.Single(o=>o.Name.StartsWith("PR-ENTRY-"));
                broker.Positions.Add(new Position {
                    Instrument=entry.Instrument,Quantity=entry.Quantity,
                    MarketPosition=MarketPosition.Long
                });
                executor.Tick();
                var protectedEntry=first.Snapshot().ExecutionProtection.Single();
                Verify(protectedEntry.Protected && protectedEntry.StartingCash==25000m &&
                    protectedEntry.StopOrderId==broker.Orders.Single(o=>o.Name=="PR-STOP").OrderId &&
                    protectedEntry.TargetOrderId==broker.Orders.Single(o=>o.Name=="PR-TARGET").OrderId,
                    "entry cash and actual OCO order identifiers are durable");
                initialOrderCount=broker.Orders.Count;
            }
            // A fresh engine invalidates old broker approval on startup.
            using(var restart=new RotationEngine(backing))
            using(var restored=new PropRotationSimExecutor(restart,()=>now))
            {
                Verify(!restart.Snapshot().Accounts.Single().BrokerReconciled,
                    "startup never trusts persisted broker confirmation");
                restored.Tick();
                Verify(restored.ActiveSessions==1 &&
                    !restart.Snapshot().GlobalKill &&
                    !restored.Armed && broker.Orders.Count==initialOrderCount,
                    "crashed manager adopts exact protected SIM broker orders without re-submitting");
                restored.Tick();
                Verify(restored.ActiveSessions==1 &&
                    broker.Orders.Count==initialOrderCount,
                    "repeated recovery ticks are idempotent");
                CloseStubTrade(broker,restored,restart,true,1);
                Verify(restored.ActiveSessions==0 &&
                    restart.Snapshot().Reservations.Single().State==ReservationState.Completed &&
                    restart.Snapshot().CompletedTrades==1,
                    "restored OCO exits and settles the original reservation exactly once");
            }
        }

        private static void TestRestartWaitingAndMismatchFailClosed()
        {
            Account.All.Clear();
            Account broker=CreateSim("Sim101");
            Account.All.Add(broker);
            var backing=new MemoryStore(DefaultProfiles.CreateSimulationDefaults());
            DateTime now=RecoveryTestUtc();
            using(var first=new RotationEngine(backing))
            using(var executor=new PropRotationSimExecutor(first,()=>now))
            {
                var record=Register(first,broker);
                executor.RefreshBrokerStates();
                executor.Approve(record.Id);
                executor.Arm();
                executor.ReceiveSignal(Signal("crash-open-2",
                    TimeZoneInfo.ConvertTimeFromUtc(now,
                        TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"))
                        .ToString("yyyy-MM-dd")));
                FullStubFill(broker);
                var entry=broker.Orders.Single(o=>o.Name.StartsWith("PR-ENTRY-"));
                broker.Positions.Add(new Position {
                    Instrument=entry.Instrument,Quantity=entry.Quantity,
                    MarketPosition=MarketPosition.Long
                });
                executor.Tick();
            }
            using(var restart=new RotationEngine(backing))
            using(var restored=new PropRotationSimExecutor(restart,()=>now))
            {
                broker.Connection.Status=ConnectionStatus.Disconnected;
                restored.Tick();
                Verify(!restart.Snapshot().GlobalKill && restored.ActiveSessions==0 &&
                    !restored.Armed, "restart waits for disconnected SIM without submitting");
                broker.Connection.Status=ConnectionStatus.Connected;
                restored.Tick();
                Verify(restored.ActiveSessions==1 && !restart.Snapshot().GlobalKill,
                    "reconnect restores intact OCO after a fresh account snapshot");

                // Tamper with the protected stop; a stale stop ID must never
                // cause a second stop order or a guessed replacement.
                var stop=broker.Orders.Single(o=>o.Name=="PR-STOP");
                stop.OrderId="UNEXPECTED-BROKER-ID";
                int count=broker.Orders.Count;
                restored.Tick();
                Verify(restart.Snapshot().GlobalKill &&
                    !restart.Snapshot().AutoRunRequested &&
                    broker.Orders.Count>=count,
                    "tampered restored broker OCO hard-stops rather than re-entering");
            }
        }

        private static void TestRestartForeignExposureRejected()
        {
            Account.All.Clear();
            Account broker=CreateSim("Sim101"); Account.All.Add(broker);
            var backing=new MemoryStore(DefaultProfiles.CreateSimulationDefaults());
            DateTime now=RecoveryTestUtc();
            using(var first=new RotationEngine(backing))
            using(var executor=new PropRotationSimExecutor(first,()=>now))
            {
                var rec=Register(first,broker);
                executor.RefreshBrokerStates();executor.Approve(rec.Id);executor.Arm();
                executor.ReceiveSignal(Signal("crash-open-3",
                    TimeZoneInfo.ConvertTimeFromUtc(now,
                        TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"))
                        .ToString("yyyy-MM-dd")));
                FullStubFill(broker);
                var entry=broker.Orders.Single(o=>o.Name.StartsWith("PR-ENTRY-"));
                broker.Positions.Add(new Position{
                    Instrument=entry.Instrument,Quantity=entry.Quantity,
                    MarketPosition=MarketPosition.Long
                });
                executor.Tick();
            }
            var extra=new Order{
                OrderState=OrderState.Working,
                Name="FOREIGN-ORDER",Quantity=1,
                Instrument=broker.Orders[0].Instrument,OrderType=OrderType.Limit
            };
            broker.Orders.Add(extra);
            int orders=broker.Orders.Count;
            using(var restart=new RotationEngine(backing))
            using(var restored=new PropRotationSimExecutor(restart,()=>now))
            {
                restored.Tick();
                Verify(restart.Snapshot().GlobalKill && !restored.Armed &&
                    restored.ActiveSessions==0 && broker.Orders.Count==orders,
                    "foreign open order prevents session adoption and no orders are sent");
            }
        }

        private static void TestSim102ProtectedFeedInterruption()
        {
            // Reproduces the reported 11:47 scenario: Sim102 has one
            // existing position and exactly two original working OCO orders
            // when the SIM market-data feed disconnects.
            Account.All.Clear();
            Account broker=CreateSim("Sim102");
            Account sibling=CreateSim("Sim103");
            Account.All.Add(broker);
            Account.All.Add(sibling);
            DateTime now=RecoveryTestUtc();
            string day=EasternDayFor(now);
            using(var engine=new RotationEngine(
                new MemoryStore(DefaultProfiles.CreateSimulationDefaults())))
            using(var sim=new PropRotationSimExecutor(engine,()=>now))
            using(var feed=new PropRotationManagedSignalHost(()=>now))
            {
                var rec=Register(engine,broker);
                var other=Register(engine,sibling);
                sim.RefreshBrokerStates();
                sim.Approve(rec.Id);
                sim.Approve(other.Id);
                sim.Arm();
                var watchdog=new PropRotationWatchdog(engine,sim,feed,()=>now);
                watchdog.Enable();
                watchdog.Tick();
                sim.ReceiveSignal(Signal("sim102-repro-open",day));
                Verify(broker.Orders.Count==1,"SIM102 original entry sent once");
                FullStubFill(broker);
                Order entry=broker.Orders.Single(o=>o.Name.StartsWith("PR-ENTRY-"));
                Order stop=broker.Orders.Single(o=>o.Name=="PR-STOP");
                Order target=broker.Orders.Single(o=>o.Name=="PR-TARGET");
                broker.Positions.Add(new Position{
                    Instrument=entry.Instrument,Quantity=entry.Quantity,
                    MarketPosition=MarketPosition.Long
                });
                sim.Tick();
                Verify(engine.Snapshot().ExecutionProtection.Single().Protected,
                    "SIM102 broker accepted both original OCO orders");
                int originalOrders=broker.Orders.Count;
                // Trigger the *actual old hard-stop path* from
                // RefreshBrokerStates: order feed stays up, PRICE feed drops,
                // account inventory read becomes incomplete while trade open.
                broker.Connection.PriceStatus=ConnectionStatus.Disconnected;
                sim.Tick();
                Verify(!sim.Armed && !engine.Snapshot().GlobalKill &&
                    broker.Orders.Count==originalOrders &&
                    stop.OrderState==OrderState.Working &&
                    target.OrderState==OrderState.Working,
                    "temporary SIM102 price outage pauses routing, preserves OCO and does not hard-stop: " +
                    "armed="+sim.Armed+" kill="+engine.Snapshot().GlobalKill+
                    " msg="+sim.LastMessage+" stop="+stop.OrderState+
                    " target="+target.OrderState+" count="+broker.Orders.Count+
                    " expected="+originalOrders);
                feed.Stop();
                watchdog.ReportFeedFault("temporary MNQ data interruption");
                now=now.AddMinutes(1);
                watchdog.Tick();
                Verify(feed.Running && !sim.Armed,
                    "watchdog restarts read-only feed while protected trade open without arming");
                broker.Connection.PriceStatus=ConnectionStatus.Connected;
                sim.Tick();
                Verify(!engine.Snapshot().GlobalKill && !sim.Armed &&
                    sim.ActiveSessions==1 && broker.Orders.Count==originalOrders &&
                    stop.Oco==target.Oco,
                    "fresh broker position and exact original OCO reconcile, with no duplicate orders");
                var routeBefore=engine.Snapshot().Reservations.Count;
                sim.ReceiveSignal(Signal("sim102-blocked-during-oco",day));
                Verify(engine.Snapshot().Reservations.Count==routeBefore &&
                    sibling.Orders.Count==0,
                    "other SIM account remains blocked while recovering open session");
                // Broker fills existing target, never a synthetic replacement.
                broker.SimFill(target,entry.Quantity,target.LimitPrice);
                stop.OrderState=OrderState.Cancelled;
                broker.Positions.Clear();
                broker.Cash+=(target.LimitPrice-20000d)*2d*entry.Quantity;
                sim.Tick();
                Verify(sim.ActiveSessions==0 &&
                    engine.Snapshot().Reservations.Single().State==
                        ReservationState.Completed,
                    "original OCO exits with verified flat settlement after reconnect");
                now=now.AddMinutes(3);
                watchdog.Tick();
                Verify(sim.Armed && !engine.Snapshot().GlobalKill &&
                    broker.Orders.Count==originalOrders,
                    "auto rearming requires flat settlement and does not duplicate SIM102 entry");
                watchdog.Disable();
            }
        }

        private static void TestSim102DisconnectThenCutoff()
        {
            // Full protected SIM path: live position, temporary data outage,
            // broker reconnection and the existing 15:58 ET cutoff.
            Account.All.Clear();
            Account broker=CreateSim("Sim102");
            broker.SimFlattenPrice=20014.0;
            Account.All.Add(broker);
            DateTime now=RecoveryTestUtc();
            var zone=TimeZoneInfo.FindSystemTimeZoneById(
                "Eastern Standard Time");
            DateTime date=TimeZoneInfo.ConvertTimeFromUtc(now,zone).Date;
            Func<DateTime,DateTime> toUtc=local =>
                TimeZoneInfo.ConvertTimeToUtc(
                    DateTime.SpecifyKind(local,DateTimeKind.Unspecified),zone);
            using(var engine=new RotationEngine(
                new MemoryStore(DefaultProfiles.CreateSimulationDefaults())))
            using(var sim=new PropRotationSimExecutor(engine,()=>now))
            {
                var rec=Register(engine,broker);
                sim.RefreshBrokerStates();sim.Approve(rec.Id);sim.Arm();
                sim.ReceiveSignal(Signal("sim102-outage-cutoff",EasternDayFor(now)));
                FullStubFill(broker);
                Order entry=broker.Orders.Single(o=>o.Name.StartsWith("PR-ENTRY-"));
                broker.Positions.Add(new Position {
                    Instrument=entry.Instrument,Quantity=entry.Quantity,
                    MarketPosition=MarketPosition.Long
                });
                sim.Tick();
                int before=broker.Orders.Count;
                now=toUtc(date.AddHours(15).AddMinutes(57));
                broker.Connection.PriceStatus=ConnectionStatus.Disconnected;
                sim.Tick();
                Verify(!sim.Armed && !engine.Snapshot().GlobalKill &&
                    broker.Orders.Count==before,
                    "Sim102 protected OCO retained before cutoff while feed disconnected");
                broker.Connection.PriceStatus=ConnectionStatus.Connected;
                now=toUtc(date.AddHours(15).AddMinutes(58));
                sim.Tick();sim.Tick();
                Verify(sim.ActiveSessions==0 &&
                    !engine.Snapshot().GlobalKill &&
                    engine.Snapshot().Reservations.Single().State==
                        ReservationState.Completed,
                    "after feed reconnection, scheduled 15:58 cutoff settles exact protected SIM trade");
                Verify(broker.Positions.Count==0 &&
                    broker.Orders.Count(o=>o.Name=="Close" &&
                        o.OrderState==OrderState.Filled)==1 &&
                    broker.Orders.Count(o=>o.Name=="PR-STOP") == 1 &&
                    broker.Orders.Count(o=>o.Name=="PR-TARGET")==1 &&
                    broker.Orders.Where(o=>o.Name=="PR-STOP" ||
                        o.Name=="PR-TARGET").All(o=>
                        o.OrderState==OrderState.Cancelled),
                    "cutoff leaves no open positions, working orders or duplicated protection");
            }
        }

        private static void TestSim102BrokenOcoAfterReconnect()
        {
            Account.All.Clear();
            Account broker=CreateSim("Sim102");
            Account.All.Add(broker);
            DateTime now=RecoveryTestUtc();
            using(var engine=new RotationEngine(
                new MemoryStore(DefaultProfiles.CreateSimulationDefaults())))
            using(var sim=new PropRotationSimExecutor(engine,()=>now))
            {
                var rec=Register(engine,broker);
                sim.RefreshBrokerStates();
                sim.Approve(rec.Id);
                sim.Arm();
                sim.ReceiveSignal(Signal("sim102-missing-stop",EasternDayFor(now)));
                FullStubFill(broker);
                Order entry=broker.Orders.Single(o=>o.Name.StartsWith("PR-ENTRY-"));
                Order stop=broker.Orders.Single(o=>o.Name=="PR-STOP");
                Order target=broker.Orders.Single(o=>o.Name=="PR-TARGET");
                broker.Positions.Add(new Position{
                    Instrument=entry.Instrument,Quantity=entry.Quantity,
                    MarketPosition=MarketPosition.Long
                });
                sim.Tick();
                broker.Connection.Status=ConnectionStatus.Disconnected;
                sim.Tick();
                Verify(!engine.Snapshot().GlobalKill &&
                    !sim.Armed && sim.ActiveSessions==1,
                    "temporary order disconnect preserves protected broker trade");
                // Protection disappears while disconnected; never replace it
                // blindly or auto-arm on reconnect.
                stop.OrderState=OrderState.Cancelled;
                broker.Connection.Status=ConnectionStatus.Connected;
                int original=broker.Orders.Count;
                sim.Tick();
                Verify(engine.Snapshot().GlobalKill && !sim.Armed &&
                    broker.Positions.Count==0 &&
                    broker.Orders.Count==original+1 &&
                    target.OrderState==OrderState.Cancelled &&
                    broker.Orders.Count(o=>o.Name=="Close" &&
                        o.OrderState==OrderState.Filled)==1 &&
                    engine.Snapshot().LastStopReason.Contains("BROKEN OCO"),
                    "missing stop after reconnect triggers exactly ONE broker-verified emergency flatten");
                sim.Tick();
                Verify(sim.ActiveSessions==0 &&
                    engine.Snapshot().Reservations.Single().State==
                        ReservationState.Completed &&
                    engine.Snapshot().CompletedTrades==1,
                    "emergency flatten settles verified flat cash and original reservation");
                for(int i=0;i<5;i++) sim.Tick();
                Verify(!sim.Armed && engine.Snapshot().GlobalKill &&
                    broker.Positions.Count==0 &&
                    broker.Orders.Count==original+1 &&
                    broker.Orders.Count(o=>o.Name=="Close")==1 &&
                    broker.SimFlattenRequests==1,
                    "repeat watchdog ticks neither duplicate emergency Close nor rearm after hard stop");
            }
        }

        private static void TestUnexpectedStopLossWhileConnected()
        {
            Account.All.Clear();
            Account broker=CreateSim("Sim102");
            Account.All.Add(broker);
            DateTime now=RecoveryTestUtc();
            using(var engine=new RotationEngine(
                new MemoryStore(DefaultProfiles.CreateSimulationDefaults())))
            using(var sim=new PropRotationSimExecutor(engine,()=>now))
            {
                var rec=Register(engine,broker);
                sim.RefreshBrokerStates();
                sim.Approve(rec.Id);
                sim.Arm();
                sim.ReceiveSignal(Signal("sim102-stop-cancel",EasternDayFor(now)));
                FullStubFill(broker);
                Order entry=broker.Orders.Single(o=>o.Name.StartsWith("PR-ENTRY-"));
                Order stop=broker.Orders.Single(o=>o.Name=="PR-STOP");
                broker.Positions.Add(new Position {
                    Instrument=entry.Instrument,Quantity=entry.Quantity,
                    MarketPosition=MarketPosition.Long
                });
                sim.Tick();
                int before=broker.Orders.Count;
                // Test lost broker callback: order state changes under us.
                stop.OrderState=OrderState.Cancelled;
                sim.Tick();
                Verify(engine.Snapshot().GlobalKill && !sim.Armed &&
                    broker.Positions.Count==0 &&
                    broker.Orders.Count==before+1 &&
                    broker.Orders.Count(o=>o.Name=="Close")==1,
                    "lost stop detected by 2-second poll and exposed SIM auto-flattened");
                sim.Tick();
                Verify(engine.Snapshot().Reservations.Single().State==
                    ReservationState.Completed,
                    "emergency flattened trade is broker-flat and fully reconciled");
            }
        }

        private static void TestUnsafeOcoInventoryNeverBlindlyFlattens()
        {
            Account.All.Clear();
            Account broker=CreateSim("Sim102");
            Account.All.Add(broker);
            DateTime now=RecoveryTestUtc();
            using(var engine=new RotationEngine(
                new MemoryStore(DefaultProfiles.CreateSimulationDefaults())))
            using(var sim=new PropRotationSimExecutor(engine,()=>now))
            {
                var rec=Register(engine,broker);
                sim.RefreshBrokerStates();sim.Approve(rec.Id);sim.Arm();
                sim.ReceiveSignal(Signal("sim102-foreign",EasternDayFor(now)));
                FullStubFill(broker);
                Order entry=broker.Orders.Single(o=>o.Name.StartsWith("PR-ENTRY-"));
                Order stop=broker.Orders.Single(o=>o.Name=="PR-STOP");
                broker.Positions.Add(new Position{
                    Instrument=entry.Instrument,Quantity=entry.Quantity,
                    MarketPosition=MarketPosition.Long
                });
                sim.Tick();
                var foreign=new Order {
                    Instrument=entry.Instrument,Name="NOT-F1",Quantity=1,
                    OrderState=OrderState.Working,OrderType=OrderType.Limit,
                    OrderAction=OrderAction.Sell
                };
                broker.Orders.Add(foreign);
                stop.OrderState=OrderState.Cancelled;
                int count=broker.Orders.Count;
                sim.Tick();
                Verify(engine.Snapshot().GlobalKill && !sim.Armed &&
                    broker.Orders.Count==count &&
                    broker.Positions.Count==1 && foreign.OrderState==
                        OrderState.Working &&
                    engine.Snapshot().LastStopReason.Contains("manual"),
                    "foreign working broker order prevents blind flatten, blocks entries and warns operator");
                for(int i=0;i<3;i++) sim.Tick();
                Verify(broker.Orders.Count==count &&
                    broker.Orders.Count(o=>o.Name=="Close")==0,
                    "unsafe foreign exposure never creates duplicate or unowned Close");
            }
        }

        private static void TestBrokenOcoDisconnectedCannotSubmit()
        {
            Account.All.Clear();
            Account broker=CreateSim("Sim102");
            Account.All.Add(broker);
            DateTime now=RecoveryTestUtc();
            using(var engine=new RotationEngine(
                new MemoryStore(DefaultProfiles.CreateSimulationDefaults())))
            using(var sim=new PropRotationSimExecutor(engine,()=>now))
            {
                var rec=Register(engine,broker);
                sim.RefreshBrokerStates();sim.Approve(rec.Id);sim.Arm();
                sim.ReceiveSignal(Signal("sim102-disconnected-stop",EasternDayFor(now)));
                FullStubFill(broker);
                var entry=broker.Orders.Single(o=>o.Name.StartsWith("PR-ENTRY-"));
                var stop=broker.Orders.Single(o=>o.Name=="PR-STOP");
                broker.Positions.Add(new Position{
                    Instrument=entry.Instrument,Quantity=entry.Quantity,
                    MarketPosition=MarketPosition.Long
                });
                sim.Tick();
                broker.Connection.Status=ConnectionStatus.Disconnected;
                stop.OrderState=OrderState.Cancelled;
                int count=broker.Orders.Count;
                sim.Tick();
                Verify(engine.Snapshot().GlobalKill && !sim.Armed &&
                    broker.Positions.Count==1 && broker.Orders.Count==count,
                    "disconnected account never receives invented emergency orders");
                broker.Connection.Status=ConnectionStatus.Connected;
                sim.Tick();
                Verify(broker.Positions.Count==0 &&
                    broker.Orders.Count(o=>o.Name=="Close" &&
                        o.OrderState==OrderState.Filled)==1 &&
                    engine.Snapshot().GlobalKill,
                    "once reconnected, verified original open SIM position gets ONE controlled close");
                sim.Tick();
                Verify(engine.Snapshot().CompletedTrades==1,
                    "reconnected emergency Close settles exactly one verified trade");
            }
        }

        private static void TestRejectedEmergencyFlattenRemainsManual()
        {
            Account.All.Clear();
            Account broker=CreateSim("Sim102");
            Account.All.Add(broker);
            DateTime now=RecoveryTestUtc();
            using(var engine=new RotationEngine(
                new MemoryStore(DefaultProfiles.CreateSimulationDefaults())))
            using(var sim=new PropRotationSimExecutor(engine,()=>now))
            {
                var rec=Register(engine,broker);
                sim.RefreshBrokerStates();sim.Approve(rec.Id);sim.Arm();
                sim.ReceiveSignal(Signal("sim102-close-reject",EasternDayFor(now)));
                FullStubFill(broker);
                var entry=broker.Orders.Single(o=>o.Name.StartsWith("PR-ENTRY-"));
                var stop=broker.Orders.Single(o=>o.Name=="PR-STOP");
                var target=broker.Orders.Single(o=>o.Name=="PR-TARGET");
                broker.Positions.Add(new Position{
                    Instrument=entry.Instrument,Quantity=entry.Quantity,
                    MarketPosition=MarketPosition.Long
                });
                sim.Tick();
                broker.SimFlattenRejected=true;
                stop.OrderState=OrderState.Cancelled;
                sim.Tick();
                Verify(engine.Snapshot().GlobalKill && !sim.Armed &&
                    broker.Positions.Count==1 &&
                    target.OrderState==OrderState.Working &&
                    broker.SimFlattenRequests==1 &&
                    sim.LastMessage.Contains("MANUAL FLATTEN REQUIRED"),
                    "broker rejection leaves hard stop, still-working target and explicit manual instruction");
                for(int i=0;i<5;i++)sim.Tick();
                Verify(broker.SimFlattenRequests==1 &&
                    engine.Snapshot().CompletedTrades==0 &&
                    engine.Snapshot().Reservations.Single().State==
                        ReservationState.Uncertain,
                    "rejected flatten is never blindly resubmitted or counted as a completed trade");
            }
        }

        private static void TestWatchdogAutoRecovery()
        {
            TimeZoneInfo zone=TimeZoneInfo.FindSystemTimeZoneById(
                "Eastern Standard Time");
            DateTime et=TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,zone)
                .Date.AddHours(10);
            // The watchdog intentionally will NOT auto-route on weekends.
            // Test its normal weekday session regardless of CI run date.
            while (et.DayOfWeek==DayOfWeek.Saturday ||
                   et.DayOfWeek==DayOfWeek.Sunday)
                et=et.AddDays(-1);
            DateTime now=TimeZoneInfo.ConvertTimeToUtc(
                DateTime.SpecifyKind(et,DateTimeKind.Unspecified),zone);
            Account.All.Clear();
            Account a=CreateSim("Sim101"), b=CreateSim("Sim102");
            Account.All.Add(a);Account.All.Add(b);
            var backing=new MemoryStore(DefaultProfiles.CreateSimulationDefaults());
            using (var engine=new RotationEngine(backing))
            using (var sim=new PropRotationSimExecutor(engine,()=>now))
            using (var feed=new PropRotationManagedSignalHost(()=>now))
            {
                var one=Register(engine,a);
                var two=Register(engine,b);
                sim.RefreshBrokerStates();
                sim.Approve(one.Id);
                sim.Approve(two.Id);
                var watchdog=new PropRotationWatchdog(engine,sim,feed,()=>now);
                Verify(!engine.Snapshot().AutoRunRequested,
                    "watchdog is off by default for existing installations");
                watchdog.Enable();
                watchdog.Tick();
                Verify(engine.Snapshot().AutoRunRequested &&
                    sim.Armed && feed.Running && feed.Ready,
                    "operator Start persists intent and starts safe chartless feed");
                sim.SuspendNew("controlled test outage");
                feed.Stop();
                now=now.AddMinutes(3);
                watchdog.Tick();
                Verify(sim.Armed && feed.Running,
                    "watchdog re-arms and reloads after recoverable feed halt");
                // An isolated, previously-flat SIM must not stop a healthy one.
                b.Connection.Status=ConnectionStatus.Disconnected;
                sim.Tick();
                Verify(sim.Armed &&
                    engine.Snapshot().Accounts.Single(x=>x.Id==two.Id)
                        .WatchdogIsolated,
                    "one disconnected flat SIM is isolated without global stop");
                b.Connection.Status=ConnectionStatus.Connected;
                sim.Tick();
                Verify(!engine.Snapshot().Accounts.Single(x=>x.Id==two.Id)
                        .WatchdogIsolated,
                    "reconnected SIM is admitted only after fresh reconciliation");
                watchdog.Disable();
                sim.StopNew();
                now=now.AddMinutes(4);
                watchdog.Tick();
                Verify(!engine.Snapshot().AutoRunRequested && !sim.Armed &&
                    engine.Snapshot().GlobalKill,
                    "manual STOP persists and prevents watchdog self-restart");
            }
            // The persisted on/off intent is a setting, NOT broker approval:
            // startup still requires new broker snapshots and rearming.
            Verify(!backing.Load().AutoRunRequested,
                "disabled watchdog intent persists to the state store");
        }

        private static void TestPersistentGridSorting()
        {
            // These files are isolated from the user's UI and trading state.
            string dir=Path.Combine(Path.GetTempPath(),
                "F1GridSortHarness-"+Guid.NewGuid().ToString("N"));
            string managed=Path.Combine(dir,"accounts-grid-sort.xml");
            string directory=Path.Combine(dir,"add-accounts-grid-sort.xml");
            try
            {
                var pref=new AccountGridSortPreference {
                    Key="BalanceSort",Direction=ListSortDirection.Descending
                };
                AccountGridSortStore.Save(managed,pref);
                AccountGridSortPreference read=AccountGridSortStore.Read(managed);
                Verify(read!=null && read.Key=="BalanceSort" &&
                    read.Direction==ListSortDirection.Descending,
                    "managed account sort key/direction survive closing and restarting");
                var byAccount=new AccountGridSortPreference {
                    Key="AccountName",Direction=ListSortDirection.Ascending
                };
                AccountGridSortStore.Save(directory,byAccount);
                Verify(AccountGridSortStore.Read(directory).Key=="AccountName" &&
                    AccountGridSortStore.Read(managed).Key=="BalanceSort",
                    "directory sort is independent from managed account sort");

                var grid=new DataGrid { AutoGenerateColumns=false,
                    IsReadOnly=true };
                grid.Columns.Add(new DataGridTextColumn {
                    Header="Cash",SortMemberPath="CashSort"
                });
                grid.Columns.Add(new DataGridTextColumn {
                    Header="Account",SortMemberPath="AccountName"
                });
                var records=new List<PropRotationManagerWindow.AvailableAccountRow> {
                    new PropRotationManagerWindow.AvailableAccountRow {
                        Key="C",AccountName="Sim3",CashSort=120m
                    },
                    new PropRotationManagerWindow.AvailableAccountRow {
                        Key="A",AccountName="Sim1",CashSort=1000m
                    },
                    new PropRotationManagerWindow.AvailableAccountRow {
                        Key="B",AccountName="Sim2",CashSort=80m
                    }
                };
                grid.ItemsSource=records;
                var sort=typeof(PropRotationManagerWindow).GetMethod(
                    "ApplyGridSort",BindingFlags.NonPublic|BindingFlags.Static);
                Verify(sort!=null,"shared click sort can be reapplied after refresh");
                sort.Invoke(null,new object[]{grid,new AccountGridSortPreference {
                    Key="CashSort",Direction=ListSortDirection.Ascending
                }});
                Func<string[]> order=()=>CollectionViewSource.GetDefaultView(
                    grid.ItemsSource)
                    .Cast<PropRotationManagerWindow.AvailableAccountRow>()
                    .Select(x=>x.Key).ToArray();
                Verify(order().SequenceEqual(new[]{"B","C","A"}),
                    "numeric cash ascending sorts 80,120,1000 (not alphabetically)");
                grid.ItemsSource=records.ToList(); // same 5-second rebuild
                sort.Invoke(null,new object[]{grid,new AccountGridSortPreference {
                    Key="CashSort",Direction=ListSortDirection.Ascending
                }});
                Verify(order().SequenceEqual(new[]{"B","C","A"}),
                    "same clicked column order persists after ItemsSource rebuild");
                sort.Invoke(null,new object[]{grid,new AccountGridSortPreference {
                    Key="CashSort",Direction=ListSortDirection.Descending
                }});
                Verify(order().SequenceEqual(new[]{"A","C","B"}),
                    "a second click reverses direction on the same column");
                sort.Invoke(null,new object[]{grid,byAccount});
                Verify(order().SequenceEqual(new[]{"A","B","C"}),
                    "clicking another parameter switches whole list to its sort");
                var fixedWidthGrid=new DataGrid { AutoGenerateColumns=false };
                fixedWidthGrid.Columns.Add(new DataGridTextColumn {
                    Header="Account", Width=new DataGridLength(175,
                        DataGridLengthUnitType.Pixel)
                });
                fixedWidthGrid.Columns.Add(new DataGridTextColumn {
                    Header="Template", Width=new DataGridLength(235,
                        DataGridLengthUnitType.Pixel)
                });
                string layout=Path.Combine(dir,"add-accounts-grid-layout.xml");
                var capturedLayout=AccountGridLayoutStore.Capture(
                    fixedWidthGrid);
                Verify(capturedLayout.Count==2 &&
                    capturedLayout.All(x=>x.Unit=="Pixel"),
                    "captured fixed-column units: "+
                    String.Join(",",capturedLayout.Select(x=>
                        x.Key+"="+x.Unit+"@"+x.Position+"/"+x.Weight)));
                AccountGridLayoutStore.Save(layout,capturedLayout);
                var savedLayout=AccountGridLayoutStore.Read(layout);
                Verify(savedLayout!=null && savedLayout.Count==2 &&
                    savedLayout.All(x=>x.Unit=="Pixel"),
                    "read fixed-column layout: "+File.ReadAllText(layout));
                fixedWidthGrid.Columns[0].Width=new DataGridLength(1,
                    DataGridLengthUnitType.Star);
                AccountGridLayoutStore.Apply(fixedWidthGrid,savedLayout);
                Verify(fixedWidthGrid.Columns[0].Width.UnitType==
                    DataGridLengthUnitType.Pixel &&
                    Math.Abs(fixedWidthGrid.Columns[0].Width.Value-175)<0.01,
                    "reloading directory layout retains horizontal-scroll widths");
                File.WriteAllText(directory,"<broken");
                Verify(AccountGridSortStore.Read(directory)==null,
                    "malformed display sort preference safely falls back to default");
            }
            finally
            {
                if(Directory.Exists(dir)) Directory.Delete(dir,true);
            }
        }

        private static void TestAccountGridLayoutPersistence()
        {
            // Test isolation: never alter a user's saved column layout.
            string dir=Path.Combine(Path.GetTempPath(),
                "F1GridLayoutHarness-"+Guid.NewGuid().ToString("N"));
            string filename=Path.Combine(dir,"accounts-grid-layout.xml");
            var grid=new DataGrid { AutoGenerateColumns=false };
            grid.Columns.Add(new DataGridTextColumn {
                Header="Account", Width=new DataGridLength(1.3,
                    DataGridLengthUnitType.Star)
            });
            grid.Columns.Add(new DataGridTextColumn {
                Header="Status", Width=new DataGridLength(100,
                    DataGridLengthUnitType.Star)
            });
            grid.Columns.Add(new DataGridTextColumn {
                Header="DD left", Width=new DataGridLength(70,
                    DataGridLengthUnitType.Star)
            });
            var defaults=AccountGridLayoutStore.Capture(grid);
            try
            {
                grid.Columns[1].Visibility=Visibility.Collapsed;
                grid.Columns[2].DisplayIndex=0;
                grid.Columns[2].Width=new DataGridLength(155,
                    DataGridLengthUnitType.Star);
                var customized=AccountGridLayoutStore.Capture(grid);
                AccountGridLayoutStore.Save(filename,customized);
                Verify(File.Exists(filename),"layout uses separate UI preferences file");
                var persisted=AccountGridLayoutStore.Read(filename);
                Verify(persisted!=null && persisted.Count==3,
                    "column display settings roundtrip through XML");
                AccountGridLayoutStore.Apply(grid,defaults);
                Verify(grid.Columns.All(c=>c.Visibility==Visibility.Visible) &&
                    grid.Columns[0].DisplayIndex==0,
                    "Reset to Default restores visibility and original order");
                AccountGridLayoutStore.Apply(grid,persisted);
                Verify(grid.Columns[1].Visibility==Visibility.Collapsed &&
                    grid.Columns[2].DisplayIndex==0 &&
                    Math.Abs(grid.Columns[2].Width.Value-155)<0.1,
                    "reload restores hidden, reordered and resized columns");
                var future=new DataGridTextColumn {
                    Header="Future metric",
                    Width=new DataGridLength(55,DataGridLengthUnitType.Star)
                };
                grid.Columns.Add(future);
                AccountGridLayoutStore.Apply(grid,persisted);
                Verify(future.Visibility==Visibility.Visible,
                    "new metrics remain visible when loading older layouts");
                File.WriteAllText(filename,"<invalid");
                Verify(AccountGridLayoutStore.Read(filename)==null,
                    "corrupt UI preferences safely fall back to defaults");
                var hidden=AccountGridLayoutStore.Capture(grid);
                foreach(var c in hidden) c.Visible=false;
                bool rejected=false;
                try { AccountGridLayoutStore.Save(filename,hidden); }
                catch(InvalidOperationException){ rejected=true; }
                Verify(rejected,
                    "cannot save a layout with no visible Accounts columns");
            }
            finally
            {
                if(Directory.Exists(dir)) Directory.Delete(dir,true);
            }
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
                var bg = button.Background as SolidColorBrush;
                string expected=danger ? "#753F48" : "#38584B";
                var color=(System.Windows.Media.Color)
                    System.Windows.Media.ColorConverter.ConvertFromString(expected);
                Verify(bg!=null && bg.Color==color &&
                    button.MinHeight>=40,
                    "buttons use distinct safety/action colors with readable white text");
                var rounded = button.Template.LoadContent() as Border;
                Verify(rounded!=null && rounded.CornerRadius.TopLeft>=10,
                    "buttons have true rounded WPF corners");
            }
        }

        [STAThread]
        private static int Main()
        {
            try
            {
                CheckButtonContrast();
                TestConnectionGroupedBulkDiscovery();
                TestAccountGridLayoutPersistence();
                TestPersistentGridSorting();
                CheckTemplatePicker();
                TestAvailableAccountStatuses();
                TestLargeAvailableAccountDirectory();
                TestManagerOwnedChartlessSource();
                TestAccountHealthDots();
                TestIndependentLifecycleBadges();
                TestDrawdownAndFundedDaysColumns();
                TestFundedWithdrawalViaBrokerStub();
                TestFundedLinkUsesSeparateVerifiedBroker();
                TestLocalSimIdentitySurvivesConnectionRename();
                TestCashInjectionDuringTradeCannotCountAsPnL();
                TestReferenceSim103AndTemplateEdit();
                TestHistoricalFlatRecovery();
                TestSameDayReviewedFlatAfterShutdown();
                TestScheduledFlattenRollover();
                TestWatchdogAutoRecovery();
                TestSim102ProtectedFeedInterruption();
                TestSim102BrokenOcoAfterReconnect();
            TestUnexpectedStopLossWhileConnected();
            TestUnsafeOcoInventoryNeverBlindlyFlattens();
            TestBrokenOcoDisconnectedCannotSubmit();
            TestRejectedEmergencyFlattenRemainsManual();
                TestSim102DisconnectThenCutoff();
                TestOpenSessionCrashAdoption();
                TestRestartWaitingAndMismatchFailClosed();
                TestRestartForeignExposureRejected();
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
