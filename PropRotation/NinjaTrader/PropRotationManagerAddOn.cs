// PropRotation/NinjaTrader/PropRotationManagerAddOn.cs
// IN-NINJATRADER TAB-BED MANAGEMENT WINDOW. SIMULATION ONLY.
// Copy this file and the shared source bundle into NT8 bin/Custom/AddOns.
// No live order transmit, copy, cancel, or flatten calls are present.
// This AddOn intentionally does NOT modify MNQFourModelPortfolio.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using PropRotation.Core;
using PropRotation.Simulation;

namespace NinjaTrader.NinjaScript.AddOns
{
    public sealed class PropRotationManagerAddOn : AddOnBase
    {
        private NTMenuItem controlCenterNewMenu;
        private NTMenuItem managerMenu;
        private PropRotationManagerWindow managerWindow;
        private RotationEngine engine;
        internal static RotationEngine SharedEngine;
        private string startupError = "";

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "Futures Prop Manager (SIMULATION)";
                Description = "Integrated prop-account manager, risk preview and simulator. Live execution disabled.";
            }
            else if (State == State.Active)
            {
                try
                {
                    string home = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "NinjaTrader 8", "FuturesPropManager");
                    engine = new RotationEngine(new AtomicXmlStore(
                        Path.Combine(home, "account-state.xml")));
                    startupError = "";
                    SharedEngine = engine;
                }
                catch (Exception ex)
                {
                    startupError = ex.Message;
                    // Fail closed. Keep the application running so users can
                    // read the error without crashing NinjaTrader.
                    engine = null;
                    SharedEngine = null;
                }
            }
            else if (State == State.Terminated)
            {
                if (managerWindow != null)
                    managerWindow.Dispatcher.BeginInvoke(new Action(() => managerWindow.Close()));
                if (engine != null) engine.Dispose();
                engine = null;
                SharedEngine = null;
            }
        }

        protected override void OnWindowCreated(Window window)
        {
            ControlCenter cc = window as ControlCenter;
            if (cc == null || managerMenu != null) return;

            controlCenterNewMenu = cc.FindFirst("ControlCenterMenuItemNew") as NTMenuItem;
            if (controlCenterNewMenu == null) return;
            managerMenu = new NTMenuItem
            {
                Header = "Futures Prop Manager",
                Style = Application.Current.TryFindResource("MainMenuItem") as Style
            };
            controlCenterNewMenu.Items.Add(managerMenu);
            managerMenu.Click += OnOpenManager;
        }

        protected override void OnWindowDestroyed(Window window)
        {
            if (!(window is ControlCenter) || managerMenu == null) return;
            managerMenu.Click -= OnOpenManager;
            if (controlCenterNewMenu != null &&
                controlCenterNewMenu.Items.Contains(managerMenu))
                controlCenterNewMenu.Items.Remove(managerMenu);
            controlCenterNewMenu = null;
            managerMenu = null;
        }

        private void OnOpenManager(object sender, RoutedEventArgs e)
        {
            // NT8's supported AddOn dispatcher window launch pattern.
            NinjaTrader.Core.Globals.RandomDispatcher.BeginInvoke(new Action(() =>
            {
                if (engine == null)
                {
                    MessageBox.Show("The manager is DISABLED (fail closed):\n"
                        + startupError
                        + "\n\nInspect the account-state file and other NinjaTrader instances.",
                        "Futures Prop Manager", MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    return;
                }
                if (managerWindow != null)
                {
                    managerWindow.Activate();
                    return;
                }
                managerWindow = new PropRotationManagerWindow(engine);
                managerWindow.Closed += (o, args) => managerWindow = null;
                managerWindow.Show();
            }));
        }
    }

    // Native NT8 tab page wrapper for a fixed five-tab management surface.
    // No instrument link, drag-to-new-window or workspace duplication.
    public sealed class PropRotationTabPage : NTTabPage
    {
        public PropRotationTabPage() { }

        public PropRotationTabPage(string title, UIElement body)
        {
            Header = title;
            Content = body;
        }

        protected override string GetHeaderPart(string variable)
        {
            return variable;
        }

        protected override void Restore(XElement element) { }
        protected override void Save(XElement element) { }

        public override void Cleanup()
        {
            base.Cleanup();
        }
    }

    // A native NTWindow opened from Control Center > New.
    // Ordinary WPF tabs keep this AddOn simpler than workspace-linked
    // detachable NTTabPages. Close/reopen resets ONLY the window, never
    // persistent manager state.
    public sealed class PropRotationManagerWindow : NTWindow
    {
        private readonly RotationEngine engine;
        private readonly DispatcherTimer timer;
        private readonly DataGrid accountsGrid = new DataGrid();
        private readonly DataGrid reservationsGrid = new DataGrid();
        private readonly TextBlock status = new TextBlock();
        private readonly TextBlock accountsSummary = new TextBlock();
        private readonly TextBlock rotationSummary = new TextBlock();
        private readonly TextBlock riskSummary = new TextBlock();
        private readonly TextBlock brokerNames = new TextBlock();
        private readonly TextBox log = new TextBox();

        private readonly TextBox accountId = Field("SIM-001", 145);
        private readonly ListBox ntAccountChoices = new ListBox();
        private readonly ComboBox profileId = new ComboBox();
        private readonly ComboBox accountStage = new ComboBox();
        private readonly TextBox signalStop = Field("25", 75);
        private readonly TextBox signalResultR = Field("1.5", 75);
        private readonly ComboBox direction = new ComboBox();

        private readonly TextBox evalRisk = Field("0.50", 75);
        private readonly TextBox fundedRisk = Field("0.25", 75);
        private readonly TextBox tradesDaily = Field("1", 50);
        private readonly TextBox normalMinimum = Field("200", 65);
        private readonly TextBox recoveryMinimum = Field("100", 65);
        private readonly TextBox evalMaximum = Field("500", 65);
        private readonly TextBox fundedMaximum = Field("400", 65);
        private readonly TextBox safetyReserve = Field("50", 65);

        private readonly TextBox simAccounts = Field("5", 55);
        private readonly TextBox simDays = Field("20", 55);
        private readonly TextBox simSignals = Field("20", 55);
        private readonly TextBox simRuns = Field("3", 55);
        private readonly TextBox simPwin = Field("0.46", 65);
        private readonly TextBox simRR = Field("1.5", 55);
        private readonly TextBox simBankroll = Field("10000", 85);
        private readonly TextBox simEvalFee = Field("56", 55);
        private readonly TextBox simulationOutput = new TextBox();
        private readonly Button runSimulation;

        // NinjaTrader requires an NTWindow subclass with a parameterless constructor.
        public PropRotationManagerWindow() : this(PropRotationManagerAddOn.SharedEngine) { }

        public PropRotationManagerWindow(RotationEngine instance)
        {
            if (instance == null)
                throw new InvalidOperationException("Manager state unavailable. Fail closed.");
            engine = instance;
            Caption = "Futures Prop Manager | REGISTRATION ONLY";
            Width = 1400;
            Height = 820;
            MinWidth = 950;
            MinHeight = 550;

            var root = new DockPanel();
            Content = root;
            var header = new StackPanel { Margin = new Thickness(14, 12, 14, 6) };
            DockPanel.SetDock(header, Dock.Top);
            header.Children.Add(new TextBlock
            {
                Text = "Futures Prop ROI — Account Manager",
                FontSize = 23,
                FontWeight = FontWeights.SemiBold
            });
            header.Children.Add(new TextBlock
            {
                Text = "SIMULATION ONLY  |  Live Tradovate routing, broker liquidation, and strategy signal forwarding: DISABLED",
                Foreground = Brushes.DarkRed,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 5, 0, 0)
            });
            root.Children.Add(header);

            var actions = new WrapPanel { Margin = new Thickness(12, 5, 12, 8) };
            DockPanel.SetDock(actions, Dock.Top);
            actions.Children.Add(ActionButton("Refresh", Refresh, false));
            actions.Children.Add(ActionButton("STOP NEW ROUTING", () => engine.SetGlobalKill(true), true));
            actions.Children.Add(ActionButton("Reset stop (disarmed)", () => engine.SetGlobalKill(false), false));
            root.Children.Add(actions);

            status.Margin = new Thickness(14, 2, 14, 8);
            status.TextWrapping = TextWrapping.Wrap;
            DockPanel.SetDock(status, Dock.Top);
            root.Children.Add(status);

            // Use native NinjaTrader NTTabPage items rather than WPF TabItems.
            var tabs = new TabControl { Margin = new Thickness(10) };
            TabControlManager.SetCanAddTabs(tabs, false);
            TabControlManager.SetCanRemoveTabs(tabs, false);
            TabControlManager.SetIsMovable(tabs, false);
            root.Children.Add(tabs);
            tabs.AddNTTabPage(new PropRotationTabPage("Accounts", BuildAccounts()));
            tabs.AddNTTabPage(new PropRotationTabPage("Rotation", BuildRotation()));
            tabs.AddNTTabPage(new PropRotationTabPage("Settings", BuildSettings()));

            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timer.Tick += (sender, args) => Refresh();
            timer.Start();
            Closed += (sender, args) => timer.Stop();
            Refresh();
        }

        private static TextBox Field(string value, double width)
        {
            return new TextBox
            {
                Text = value, Width = width,
                Margin = new Thickness(4), Padding = new Thickness(5, 3, 5, 3)
            };
        }

        private static TextBlock Label(string value)
        {
            return new TextBlock
            {
                Text = value,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(7, 4, 3, 4)
            };
        }

        private static TextBlock Note(string value)
        {
            return new TextBlock
            {
                Text = value, TextWrapping = TextWrapping.Wrap,
                Foreground = Brushes.DimGray,
                Margin = new Thickness(8, 6, 8, 6)
            };
        }

        private static Button ActionButton(string text, Action action, bool danger)
        {
            var b = new Button
            {
                Content = text, Margin = new Thickness(3),
                Padding = new Thickness(10, 6, 10, 6),
                Background = danger ? Brushes.MistyRose : Brushes.LightGray,
                MinWidth = 80
            };
            b.Click += (sender, args) =>
            {
                try { action(); }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "Futures Prop Manager: action refused",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            };
            return b;
        }

        private static void Add(Panel panel, string label, UIElement control)
        {
            panel.Children.Add(Label(label));
            panel.Children.Add(control);
        }

        private StackPanel Page()
        {
            return new StackPanel { Margin = new Thickness(8) };
        }

        private UIElement BuildAccounts()
        {
            var panel = Page();
            panel.Children.Add(Note("Choose accounts already visible in NinjaTrader. Registration stores a PAUSED mapping only; it cannot connect, trade or read real firm limits."));
            var tools = new WrapPanel();
            profileId.Width = 245;
            profileId.Margin = new Thickness(4);
            profileId.ItemsSource = engine.Snapshot().Firms
                .Where(p => p.Reviewed).Select(p => p.Id).ToArray();
            if (profileId.Items.Count > 0) profileId.SelectedIndex = 0;
            Add(tools, "Firm/size", profileId);
            accountStage.Width = 125;
            accountStage.Margin = new Thickness(4);
            accountStage.ItemsSource = new[] { "Evaluation", "Funded" };
            accountStage.SelectedIndex = 0;
            Add(tools, "Stage", accountStage);
            tools.Children.Add(ActionButton("Track selected NT accounts", RegisterAccount, false));
            panel.Children.Add(tools);
            panel.Children.Add(Note("Connected accounts (select multiple using Ctrl or Shift). No IDs need typing."));
            ntAccountChoices.SelectionMode = SelectionMode.Extended;
            ntAccountChoices.MinHeight = 90;
            ntAccountChoices.MaxHeight = 135;
            ntAccountChoices.Margin = new Thickness(8, 0, 8, 7);
            panel.Children.Add(ntAccountChoices);
            var actions = new WrapPanel();
            actions.Children.Add(ActionButton("Pause", () => PauseSelected(true), false));
            actions.Children.Add(ActionButton("Resume tracking only", () => PauseSelected(false), false));
            actions.Children.Add(ActionButton("Remove from manager", ArchiveSelected, true));
            panel.Children.Add(actions);
            accountsSummary.Margin = new Thickness(8, 6, 8, 6);
            accountsSummary.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(accountsSummary);
            accountsGrid.IsReadOnly = true;
            accountsGrid.AutoGenerateColumns = true;
            accountsGrid.CanUserAddRows = false;
            accountsGrid.CanUserDeleteRows = false;
            accountsGrid.SelectionMode = DataGridSelectionMode.Single;
            accountsGrid.MinHeight = 250;
            panel.Children.Add(accountsGrid);
            return panel;
        }

        private UIElement BuildRotation()
        {
            var panel = Page();
            panel.Children.Add(Note("Rotation decisions, account priority and reservations will appear here once the strategy-neutral signal and verified broker adapter are connected. No trades are sent by this screen."));
            rotationSummary.Margin = new Thickness(8, 8, 8, 5);
            rotationSummary.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(rotationSummary);
            reservationsGrid.AutoGenerateColumns = true;
            reservationsGrid.IsReadOnly = true;
            reservationsGrid.MinHeight = 300;
            panel.Children.Add(reservationsGrid);
            return panel;
        }

        private UIElement BuildRisk()
        {
            var panel = Page();
            panel.Children.Add(Note("Experimental defaults. Dollar thresholds never override firm drawdown, scaling or executable-contract constraints."));
            var grid = new WrapPanel();
            Add(grid, "Evaluation DD %", evalRisk);
            Add(grid, "Funded DD %", fundedRisk);
            Add(grid, "Trades/day/account", tradesDaily);
            panel.Children.Add(grid);
            var bands = new WrapPanel();
            Add(bands, "25K normal min", normalMinimum);
            Add(bands, "25K recovery min", recoveryMinimum);
            Add(bands, "25K evaluation cap", evalMaximum);
            Add(bands, "25K funded cap", fundedMaximum);
            Add(bands, "25K reserve", safetyReserve);
            panel.Children.Add(bands);
            panel.Children.Add(ActionButton("Save risk settings (SIM only)", SaveRisk, false));
            riskSummary.Margin = new Thickness(8, 10, 8, 6);
            riskSummary.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(riskSummary);
            return panel;
        }

        private UIElement BuildSimulation()
        {
            var panel = Page();
            panel.Children.Add(Note("Synthetic Monte Carlo: entirely inside NinjaTrader using the SAME core routing/risk engine. Results are NOT live prop-return forecasts."));
            var options = new WrapPanel();
            Add(options, "Accounts", simAccounts);
            Add(options, "Days", simDays);
            Add(options, "Signals/day", simSignals);
            Add(options, "Runs", simRuns);
            Add(options, "Win probability", simPwin);
            Add(options, "Target R:R", simRR);
            Add(options, "Bankroll ($)", simBankroll);
            Add(options, "Evaluation fee ($)", simEvalFee);
            panel.Children.Add(options);
            panel.Children.Add(new WrapPanel()); // Run button inserted by constructor
            simulationOutput.IsReadOnly = true;
            simulationOutput.AcceptsReturn = true;
            simulationOutput.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            simulationOutput.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            simulationOutput.TextWrapping = TextWrapping.Wrap;
            simulationOutput.MinHeight = 300;
            simulationOutput.Margin = new Thickness(6);
            simulationOutput.FontFamily = new FontFamily("Consolas");
            simulationOutput.Text = "Set a synthetic scenario above and click Run. No trading strategy or broker is contacted.";
            panel.Children.Add(simulationOutput);
            return panel;
        }

        private UIElement BuildSettings()
        {
            var panel = Page();
            panel.Children.Add(BuildRisk());
            panel.Children.Add(Note("Live execution: DISABLED. Existing Four-Model Portfolio orders are independent of this manager. The stop switch blocks manager routing only, not ordinary NinjaTrader strategies."));
            panel.Children.Add(Note("To add/remove real connections, use NinjaTrader Control Center > Connections > configure. To remove a single provider-owned live account, contact the provider if it cannot be removed from that connection."));
            panel.Children.Add(Note("Persisted state: %LOCALAPPDATA%\\NinjaTrader 8\\FuturesPropManager\\account-state.xml. Engine starts disarmed after restarts."));
            panel.Children.Add(ActionButton("List NinjaTrader account names (read-only)", ShowBrokerAccountNames, false));
            brokerNames.Margin = new Thickness(8);
            brokerNames.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(brokerNames);
            return panel;
        }

        private string SelectedAccount()
        {
            AccountRow row = accountsGrid.SelectedItem as AccountRow;
            if (row == null)
                throw new InvalidOperationException("Select an account in Accounts tab");
            return row.AccountId;
        }

        private static decimal DecimalInput(TextBox text)
        {
            return decimal.Parse(text.Text, NumberStyles.Float,
                CultureInfo.InvariantCulture);
        }

        private static int IntInput(TextBox text)
        {
            return int.Parse(text.Text, CultureInfo.InvariantCulture);
        }

        private static string EasternTradingDay()
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz)
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private static string BrokerAccountKey(NinjaTrader.Cbi.Account account)
        {
            string connection = account.Connection == null ? "UNKNOWN"
                : account.Connection.Name;
            return connection + " :: " + account.Name;
        }

        private static List<string> AvailableAccountKeys()
        {
            lock (NinjaTrader.Cbi.Account.All)
                return NinjaTrader.Cbi.Account.All.Select(BrokerAccountKey)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(key => key, StringComparer.Ordinal).ToList();
        }

        private void RefreshAvailableAccounts()
        {
            var keys = AvailableAccountKeys();
            var selected = ntAccountChoices.SelectedItems.Cast<string>().ToList();
            if (!keys.SequenceEqual(ntAccountChoices.Items.Cast<string>()))
            {
                ntAccountChoices.ItemsSource = keys;
                foreach (string id in selected)
                    if (keys.Contains(id)) ntAccountChoices.SelectedItems.Add(id);
            }
        }

        private void RegisterAccount()
        {
            string[] selected = ntAccountChoices.SelectedItems.Cast<string>().ToArray();
            if (selected.Length == 0)
                throw new InvalidOperationException("Select one or more accounts from NinjaTrader.");
            EngineState snap = engine.Snapshot();
            string firmId = profileId.SelectedItem as string;
            FirmProfile p = snap.Firms.FirstOrDefault(x => x.Id == firmId);
            if (p == null || !p.Reviewed)
                throw new InvalidOperationException("Select a reviewed firm/size profile.");
            bool funded = accountStage.SelectedIndex == 1;
            int tracked = 0;
            foreach (string key in selected)
            {
                if (!AvailableAccountKeys().Contains(key))
                    throw new InvalidOperationException("An account disconnected; refresh and retry.");
                if (engine.Snapshot().Accounts.Any(a => a.BrokerAccountId == key
                    && a.Status != AccountStatus.Closed))
                    continue; // Already tracked; never create two active mappings.
                engine.Register(new AccountRecord
                {
                    Id = "TRACK-" + Guid.NewGuid().ToString("N"),
                    BrokerAccountId = key,
                    ProfileId = p.Id,
                    Stage = funded ? AccountStage.Funded : AccountStage.Evaluation,
                    InitialBalance = p.AccountSize,
                    // Never fabricate live balances, drawdown floor or contract permissions.
                    Balance = 0m, Equity = 0m, DrawdownFloor = 0m,
                    BrokerPermittedMicroContracts = 0,
                    BrokerConnected = false,
                    BrokerReconciled = false,
                    BrokerDataAuthoritative = false,
                    OpenSide = TradeSide.Flat
                });
                tracked++;
            }
            MessageBox.Show("Tracked " + tracked + " account(s), all PAUSED. "
                + "This does NOT authorize live trading.", "Account registry",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Refresh();
        }

        private void ConfirmSelected()
        {
            engine.ConfirmSimulatedAccount(SelectedAccount(), DateTime.UtcNow);
            Log("Simulated confirmation stored, NOT broker verification.");
            Refresh();
        }

        private void PauseSelected(bool paused)
        {
            engine.SetManualPause(SelectedAccount(), paused);
            Refresh();
        }

        private void ArchiveSelected()
        {
            string id = SelectedAccount();
            AccountRecord account = engine.Snapshot().Accounts.First(x => x.Id == id);
            if (account.Status != AccountStatus.Paused)
                throw new InvalidOperationException("Pause this account before removal.");
            if (account.OpenPositions != 0 || account.WorkingOrders != 0
                || account.ReservedWorstCaseLoss != 0)
                throw new InvalidOperationException("Open exposure or reservations prevent removal.");
            if (MessageBox.Show("Remove " + account.BrokerAccountId
                + " from active manager rotation? Its audit record remains saved. "
                + "It will still exist in NinjaTrader.",
                "Confirm account archive", MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            engine.MarkClosed(id);
            Refresh();
        }

        private void CloseSelected()
        {
            engine.MarkClosed(SelectedAccount());
            Refresh();
        }

        private void BeginDay()
        {
            engine.BeginTradingDay(EasternTradingDay(), DateTime.UtcNow);
            Refresh();
        }

        private TradeSignal TestSignal(decimal stop, TradeSide side)
        {
            string day = EasternTradingDay();
            return new TradeSignal
            {
                Id = "NT8-SIM-" + Guid.NewGuid().ToString("N"),
                StrategyId = "MANUAL-SIM-TEST",
                Instrument = "MNQ",
                ExposureGroup = "NQ",
                TradingDay = day,
                CreatedUtc = DateTime.UtcNow,
                Direction = side,
                StopPoints = stop,
                TargetPoints = stop * 1.5m,
                TickSize = 0.25m, PointValue = 2m,
                RoundTripCommissionPerContract = 1.50m,
                ExpectedSlippageTicksPerSide = 2m,
                SessionAndNewsVerified = true
            };
        }

        private void SendSyntheticSignal()
        {
            decimal stop = DecimalInput(signalStop);
            decimal resultR = DecimalInput(signalResultR);
            if (stop <= 0) throw new ArgumentException("Stop must be positive");
            TradeSide side = direction.SelectedIndex == 1
                ? TradeSide.Short : TradeSide.Long;
            var signal = TestSignal(stop, side);
            RouteDecision allocation = engine.Route(signal);
            if (!allocation.Accepted)
            {
                Log("SKIP: " + allocation.Reason);
                Refresh();
                return;
            }
            decimal fees = signal.RoundTripCommissionPerContract
                + 2m * signal.ExpectedSlippageTicksPerSide
                * signal.TickSize * signal.PointValue;
            decimal cashNet = allocation.Contracts *
                (resultR * signal.StopPoints * signal.PointValue - fees);
            engine.CompleteSyntheticTrade(allocation.ReservationId,
                cashNet, DateTime.UtcNow);
            Log("SIM " + allocation.AccountId + ": " + allocation.Contracts
                + " MNQ, " + allocation.Queue + ", risk $"
                + allocation.ExecutableRisk.ToString("F2")
                + ", synthetic P&L $" + cashNet.ToString("F2"));
            Refresh();
        }

        private void SaveRisk()
        {
            EngineState snapshot = engine.Snapshot();
            EngineSettings settings = snapshot.Settings;
            settings.EvaluationRiskFraction = DecimalInput(evalRisk);
            settings.FundedRiskFraction = DecimalInput(fundedRisk);
            settings.TradesPerAccountPerDay = IntInput(tradesDaily);
            var bands = new RiskBands(25000, DecimalInput(normalMinimum),
                DecimalInput(recoveryMinimum), DecimalInput(evalMaximum),
                DecimalInput(fundedMaximum), DecimalInput(safetyReserve));
            engine.UpdateRiskBands(bands);
            engine.UpdateSettings(settings);
            Log("SIM risk settings updated; not broker account limits.");
            Refresh();
        }

        private void StartMonteCarlo()
        {
            var options = new Scenario
            {
                Accounts = IntInput(simAccounts),
                Days = IntInput(simDays),
                SignalsPerDay = IntInput(simSignals),
                Runs = IntInput(simRuns),
                WinProbability = DecimalInput(simPwin),
                RewardRisk = DecimalInput(simRR),
                StartingBankroll = DecimalInput(simBankroll),
                EvalFee = DecimalInput(simEvalFee)
            };
            if (options.Accounts < 1 || options.Accounts > 25 ||
                options.Days < 1 || options.Days > 60 ||
                options.SignalsPerDay < 1 || options.SignalsPerDay > 100 ||
                options.Runs < 1 || options.Runs > 20 ||
                options.WinProbability < 0 || options.WinProbability > 1 ||
                options.RewardRisk <= 0 ||
                options.StartingBankroll < options.Accounts * options.EvalFee ||
                options.EvalFee < 0)
                throw new ArgumentException("Invalid scenario or above safe UI limits");
            EngineState snapshot = engine.Snapshot();
            options.MaxDailyTrades = snapshot.Settings.TradesPerAccountPerDay;
            options.EvaluationRiskFraction = snapshot.Settings.EvaluationRiskFraction;
            options.FundedRiskFraction = snapshot.Settings.FundedRiskFraction;
            RiskBands risk = snapshot.Bands.FirstOrDefault(x => x.AccountSize == 25000);
            if (risk == null) throw new InvalidOperationException("No 25K risk bands");
            options.NormalMinimum25K = risk.NormalMinimum;
            options.RecoveryMinimum25K = risk.RecoveryMinimum;
            options.EvalMax25K = risk.EvaluationMax;
            options.FundedMax25K = risk.FundedMax;
            options.SafetyReserve25K = risk.SafetyReserve;

            runSimulation.IsEnabled = false;
            simulationOutput.Text = "Running synthetic-only Monte Carlo in memory; persistent accounts untouched.";
            Task.Run(() =>
            {
                var outcomes = new List<SimResult>();
                for (int i = 0; i < options.Runs; i++)
                    outcomes.Add(MonteCarlo.Run(options, i));
                return outcomes;
            }).ContinueWith(t =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    runSimulation.IsEnabled = true;
                    if (t.IsFaulted)
                    {
                        simulationOutput.Text = "Simulation failed closed: "
                            + t.Exception.GetBaseException().Message;
                        return;
                    }
                    List<SimResult> results = t.Result;
                    simulationOutput.Text =
                        "SIMULATED ACCOUNT ROTATION — NOT LIVE PERFORMANCE\r\n"
                        + "Accounts=" + options.Accounts + " Days=" + options.Days
                        + " Runs=" + options.Runs + "\r\n\r\n"
                        + "Mean eval pass rate: "
                        + results.Average(x => x.PassRate).ToString("F2") + "%\r\n"
                        + "Funded-to-payout rate: "
                        + results.Average(x => x.FundedToPayoutRate).ToString("F2") + "%\r\n"
                        + "Eval-to-payout rate: "
                        + results.Average(x => x.OverallPayoutRate).ToString("F2") + "%\r\n"
                        + "Mean payout cycles: "
                        + results.Average(x => x.PayoutCycles).ToString("F2") + "\r\n"
                        + "Mean evaluation purchases: "
                        + results.Average(x => x.Evaluations).ToString("F2") + "\r\n"
                        + "Mean signal utilization: "
                        + results.Average(x => x.Utilization).ToString("F2") + "%\r\n"
                        + "Mean net profit: $"
                        + results.Average(x => x.NetProfit).ToString("F2") + "\r\n"
                        + "Mean NET ROI: "
                        + results.Average(x => x.RoiPercent).ToString("F2") + "%\r\n"
                        + "Bankroll ruin runs: " + results.Count(x => x.Ruined)
                        + "/" + results.Count + "\r\n"
                        + "100% ROI target runs: "
                        + results.Count(x => x.RoiPercent >= 100m)
                        + "/" + results.Count + "\r\n\r\n"
                        + "CAUTION: synthetic win rate and R:R were user assumptions.";
                }));
            });
        }

        private void StartCsvReplay()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose a normalized signal CSV (NOT ordinary NinjaTrader Trades export)",
                Filter = "Normalized signal CSV (*.csv)|*.csv",
                CheckFileExists = true,
                Multiselect = false
            };
            if (dialog.ShowDialog() != true) return;
            var scenario = new Scenario
            {
                Accounts = IntInput(simAccounts),
                StartingBankroll = DecimalInput(simBankroll),
                EvalFee = DecimalInput(simEvalFee)
            };
            if (scenario.Accounts < 1 || scenario.Accounts > 25 ||
                scenario.EvalFee < 0 ||
                scenario.StartingBankroll < scenario.Accounts * scenario.EvalFee)
                throw new ArgumentException("Invalid historical replay account/bankroll settings");
            EngineState current = engine.Snapshot();
            scenario.MaxDailyTrades = current.Settings.TradesPerAccountPerDay;
            scenario.EvaluationRiskFraction = current.Settings.EvaluationRiskFraction;
            scenario.FundedRiskFraction = current.Settings.FundedRiskFraction;
            RiskBands b = current.Bands.FirstOrDefault(x => x.AccountSize == 25000);
            if (b == null) throw new InvalidOperationException("Missing 25K risk bands");
            scenario.NormalMinimum25K = b.NormalMinimum;
            scenario.RecoveryMinimum25K = b.RecoveryMinimum;
            scenario.EvalMax25K = b.EvaluationMax;
            scenario.FundedMax25K = b.FundedMax;
            scenario.SafetyReserve25K = b.SafetyReserve;

            simulationOutput.Text = "Reading normalized historical signals... No live orders.";
            Task.Run(() => CsvReplay.Run(scenario, dialog.FileName)).ContinueWith(t =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (t.IsFaulted)
                    {
                        simulationOutput.Text = "Historical replay rejected: "
                            + t.Exception.GetBaseException().Message;
                        return;
                    }
                    SimResult r = t.Result;
                    simulationOutput.Text =
                        "HISTORICAL SIGNAL CSV REPLAY (NORMALIZED) — NO LIVE BROKER ORDERS\r\n"
                        + "Signal opportunities: " + r.ReceivedSignals + "\r\n"
                        + "Account allocations: " + r.AllocatedSignals + "\r\n"
                        + "Signal utilization: " + r.Utilization.ToString("F2") + "%\r\n"
                        + "Simulated trades: " + r.CompletedTrades + "\r\n"
                        + "Evaluation purchases: " + r.Evaluations + "\r\n"
                        + "Passed evaluations: " + r.Passed + "\r\n"
                        + "Payout cycles: " + r.PayoutCycles + "\r\n"
                        + "Net cash payouts: $" + r.NetPayouts.ToString("F2") + "\r\n"
                        + "Evaluation fees: $" + r.Fees.ToString("F2") + "\r\n"
                        + "Net cash profit: $" + r.NetProfit.ToString("F2") + "\r\n"
                        + "Net ROI: " + r.RoiPercent.ToString("F2") + "%\r\n\r\n"
                        + "CAUTION: replay is signal-level, settles without realistic intratrade durations.";
                }));
            });
        }

        private void ShowBrokerAccountNames()
        {
            // Read-only enumeration only; this is NOT brokerage reconciliation.
            string[] names;
            lock (NinjaTrader.Cbi.Account.All)
                names = NinjaTrader.Cbi.Account.All
                    .Select(x => x.Name).OrderBy(x => x).ToArray();
            brokerNames.Text = names.Length == 0
                ? "No accounts found in this NT8 session."
                : "CONNECTED/LISTED BY NT8 (NOT VERIFIED FOR ROUTING):\n"
                    + string.Join("\n", names);
        }

        private void Log(string line)
        {
            log.Text = DateTime.Now.ToString("HH:mm:ss") + "  " + line
                + Environment.NewLine + log.Text;
            if (log.Text.Length > 12000) log.Text = log.Text.Substring(0, 12000);
        }

        private void Refresh()
        {
            RefreshAvailableAccounts();
            EngineState s = engine.Snapshot();
            status.Foreground = Brushes.DarkRed;
            status.Text = (s.GlobalKill ? "MANAGER STOP ACTIVE" : "LIVE ROUTING DISABLED")
                + " | Broker account reconciliation: NOT IMPLEMENTED"
                + " | Existing NinjaTrader strategy orders are NOT affected.";
            string selected = (accountsGrid.SelectedItem as AccountRow) == null
                ? "" : ((AccountRow)accountsGrid.SelectedItem).AccountId;
            HashSet<string> listed = new HashSet<string>(
                AvailableAccountKeys(), StringComparer.Ordinal);
            var rows = new List<AccountRow>();
            foreach (AccountRecord a in s.Accounts
                .Where(x => x.Status != AccountStatus.Closed).OrderBy(x => x.BrokerAccountId))
            {
                FirmProfile p = AccountRules.ProfileFor(s, a);
                bool verified = a.BrokerConnected && a.BrokerReconciled
                    && a.BrokerDataAuthoritative;
                rows.Add(new AccountRow
                {
                    AccountId = a.Id,
                    Firm = p == null ? "UNKNOWN" : p.Firm,
                    Size = p == null ? 0 : p.AccountSize,
                    Stage = a.Stage.ToString(),
                    Status = a.Status.ToString(),
                    Balance = verified ? a.Balance : 0m,
                    Drawdown = verified ? AccountRules.RemainingDrawdown(a) : 0m,
                    CashRisk = 0m,
                    Queue = verified ? "Needs signal" : "BLOCKED",
                    Priority = "-",
                    DailyTrades = a.TodayTradeCount,
                    Progress = verified ? (a.Stage == AccountStage.Evaluation
                        ? AccountRules.EvaluationProgress(a, p).ToString("P1")
                        : a.PayoutCycleProfit.ToString("C2")) : "UNVERIFIED",
                    Connection = listed.Contains(a.BrokerAccountId)
                        ? "Listed, NOT reconciled" : "MISSING"
                });
            }
            accountsGrid.ItemsSource = rows;
            AccountRow previous = rows.FirstOrDefault(x => x.AccountId == selected);
            if (previous != null) accountsGrid.SelectedItem = previous;
            accountsSummary.Text = rows.Count + " tracked account(s). "
                + "Zero displayed balances are placeholders—not verified broker balances. "
                + "All newly registered accounts start PAUSED, with zero executable risk.";
            rotationSummary.Text = "Reservations: " + s.Reservations.Count
                + " | Received signals: " + s.ReceivedSignals
                + " | Allocated: " + s.AllocatedSignals
                + " | Unlinked: strategy does not publish signals to this manager.";
            reservationsGrid.ItemsSource = s.Reservations
                .OrderByDescending(x => x.ReservedUtc).Take(100)
                .Select(x => new ReservationRow
                {
                    SignalId = x.SignalId,
                    Account = x.AccountId,
                    Side = x.Direction.ToString(),
                    Contracts = x.Contracts,
                    CashRisk = x.CashRisk,
                    State = x.State.ToString()
                }).ToList();
            RiskBands b = s.Bands.FirstOrDefault(x => x.AccountSize == 25000);
            if (b != null)
                riskSummary.Text = "25K: Normal ≥ $" + b.NormalMinimum
                    + ", Recovery ≥ $" + b.RecoveryMinimum
                    + ", Eval cap $" + b.EvaluationMax
                    + ", Funded cap $" + b.FundedMax
                    + ", Reserve $" + b.SafetyReserve;
        }

        private decimal SafeStop()
        {
            decimal n;
            return decimal.TryParse(signalStop.Text, NumberStyles.Float,
                CultureInfo.InvariantCulture, out n) && n > 0m ? n : 25m;
        }

        public sealed class AccountRow
        {
            public string AccountId { get; set; }
            public string Firm { get; set; }
            public int Size { get; set; }
            public string Stage { get; set; }
            public string Status { get; set; }
            public decimal Balance { get; set; }
            public decimal Drawdown { get; set; }
            public decimal CashRisk { get; set; }
            public string Queue { get; set; }
            public string Priority { get; set; }
            public int DailyTrades { get; set; }
            public string Progress { get; set; }
            public string Connection { get; set; }
        }

        public sealed class ReservationRow
        {
            public string SignalId { get; set; }
            public string Account { get; set; }
            public string Side { get; set; }
            public int Contracts { get; set; }
            public decimal CashRisk { get; set; }
            public string State { get; set; }
        }
    }
}
