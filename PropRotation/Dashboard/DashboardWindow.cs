// PropRotation/Dashboard/DashboardWindow.cs
// WPF management surface for the simulation-only shared state engine.
// It does not and cannot submit live NinjaTrader/Tradovate orders.
using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PropRotation.Core;

namespace PropRotation.Dashboard
{
    public sealed class AccountRow
    {
        public string Account { get; set; }
        public string Firm { get; set; }
        public int Size { get; set; }
        public string Stage { get; set; }
        public string Status { get; set; }
        public decimal Equity { get; set; }
        public decimal RemainingDD { get; set; }
        public decimal IndicativeBudget { get; set; }
        public string ExecutableRisk { get; set; }
        public string Queue { get; set; }
        public string Progress { get; set; }
        public int TodayTrades { get; set; }
        public string Priority { get; set; }
        public string Connection { get; set; }
        public string LastUpdate { get; set; }
    }

    public sealed class DashboardWindow : Window
    {
        private readonly RotationEngine engine;
        private readonly ObservableCollection<AccountRow> rows =
            new ObservableCollection<AccountRow>();
        private readonly DataGrid grid;
        private readonly TextBlock status;
        private readonly TextBox accountInput;
        private readonly ComboBox firmInput;
        private readonly ComboBox stageInput;
        private readonly DispatcherTimer clock;

        public DashboardWindow(RotationEngine managementEngine)
        {
            engine = managementEngine;
            Title = "Futures Prop ROI — Rotation Manager (SIMULATION)";
            Width = 1600;
            Height = 760;
            MinWidth = 1050;
            MinHeight = 480;
            Background = Brushes.White;

            var root = new DockPanel { LastChildFill = true };
            Content = root;

            var heading = new StackPanel
            {
                Margin = new Thickness(14, 12, 14, 6)
            };
            heading.Children.Add(new TextBlock
            {
                Text = "Futures Prop Account Rotation",
                FontSize = 23, FontWeight = FontWeights.SemiBold
            });
            heading.Children.Add(new TextBlock
            {
                Text = "SIMULATION ONLY — NO LIVE ORDERS. Account snapshots must be broker-reconciled before future live integration.",
                FontSize = 12, Foreground = Brushes.DarkRed
            });
            DockPanel.SetDock(heading, Dock.Top);
            root.Children.Add(heading);

            var toolbar = new WrapPanel { Margin = new Thickness(12, 4, 12, 8) };
            DockPanel.SetDock(toolbar, Dock.Top);
            root.Children.Add(toolbar);

            accountInput = new TextBox
            {
                Width = 150, Text = "SIM-ACCOUNT-001",
                Margin = new Thickness(5, 3, 5, 3)
            };
            firmInput = new ComboBox
            {
                Width = 220, Margin = new Thickness(5, 3, 5, 3),
                ItemsSource = engine.Snapshot().Firms.Select(f => f.Id).ToList()
            };
            if (firmInput.Items.Count > 0) firmInput.SelectedIndex = 0;
            stageInput = new ComboBox
            {
                Width = 110, Margin = new Thickness(5, 3, 5, 3),
                ItemsSource = new[] { "Evaluation", "Funded" }, SelectedIndex = 0
            };

            toolbar.Children.Add(new TextBlock
            {
                Text = "ID:", VerticalAlignment = VerticalAlignment.Center
            });
            toolbar.Children.Add(accountInput);
            toolbar.Children.Add(firmInput);
            toolbar.Children.Add(stageInput);
            AddButton(toolbar, "Register (paused)", RegisterAccount);
            AddButton(toolbar, "Confirm SIM", ConfirmAccount);
            AddButton(toolbar, "Resume", () => PauseSelected(false));
            AddButton(toolbar, "Pause", () => PauseSelected(true));
            AddButton(toolbar, "Close", CloseSelected);
            AddButton(toolbar, "Begin ET day", BeginTradingDay);
            AddButton(toolbar, "Arm SIM", () => engine.ArmSimulation());
            AddButton(toolbar, "REFRESH", Refresh);
            AddButton(toolbar, "EMERGENCY STOP", () => engine.SetGlobalKill(true));
            AddButton(toolbar, "Reset stop", () => engine.SetGlobalKill(false));

            status = new TextBlock
            {
                Margin = new Thickness(14, 3, 14, 8), FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            };
            DockPanel.SetDock(status, Dock.Top);
            root.Children.Add(status);

            grid = new DataGrid
            {
                Margin = new Thickness(12, 4, 12, 12),
                ItemsSource = rows,
                AutoGenerateColumns = true,
                IsReadOnly = true,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                SelectionMode = DataGridSelectionMode.Single,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal
            };
            root.Children.Add(grid);

            clock = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(5)
            };
            clock.Tick += (sender, args) => Refresh();
            clock.Start();
            Closed += (sender, args) => clock.Stop();
            Refresh();
        }

        private void AddButton(Panel parent, string label, Action action)
        {
            var button = new Button
            {
                Content = label,
                MinWidth = 80,
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(3),
                Background = label == "EMERGENCY STOP"
                    ? Brushes.MistyRose : Brushes.LightGray
            };
            button.Click += (sender, args) =>
            {
                try { action(); }
                catch (Exception error)
                {
                    MessageBox.Show(error.Message, "Action denied (fail closed)",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                Refresh();
            };
            parent.Children.Add(button);
        }

        private string SelectedAccount()
        {
            AccountRow row = grid.SelectedItem as AccountRow;
            if (row == null) throw new InvalidOperationException("Select an account first");
            return row.Account;
        }

        private void RegisterAccount()
        {
            EngineState snapshot = engine.Snapshot();
            string firmId = firmInput.SelectedItem as string;
            FirmProfile p = snapshot.Firms.FirstOrDefault(x => x.Id == firmId);
            if (p == null || !p.Reviewed)
                throw new InvalidOperationException("Select a reviewed simulation profile");
            string id = accountInput.Text == null ? "" : accountInput.Text.Trim();
            if (String.IsNullOrWhiteSpace(id))
                throw new InvalidOperationException("Account ID cannot be blank");
            bool funded = stageInput.SelectedIndex == 1;
            engine.Register(new AccountRecord
            {
                Id = id, BrokerAccountId = "SIM-" + id,
                ProfileId = p.Id,
                Stage = funded ? AccountStage.Funded : AccountStage.Evaluation,
                InitialBalance = p.AccountSize,
                Balance = p.AccountSize,
                Equity = p.AccountSize,
                PeakEndOfDayBalance = p.AccountSize,
                PeakIntradayEquity = p.AccountSize,
                DrawdownFloor = p.AccountSize - p.MaxLoss,
                BrokerPermittedMicroContracts = funded
                    ? p.FundedStartingMicro : p.EvaluationMaxMicro,
                FrozenScalingMicroContracts = p.FundedStartingMicro,
                OpenSide = TradeSide.Flat
            });
            // Registration never automatically confirms or activates.
        }

        private void ConfirmAccount()
        {
            engine.ConfirmSimulatedAccount(SelectedAccount(), DateTime.UtcNow);
        }

        private void PauseSelected(bool paused)
        {
            engine.SetManualPause(SelectedAccount(), paused);
        }

        private void CloseSelected()
        {
            engine.MarkClosed(SelectedAccount());
        }

        private void BeginTradingDay()
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
            string today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz)
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            engine.BeginTradingDay(today, DateTime.UtcNow);
        }

        private void Refresh()
        {
            EngineState snapshot = engine.Snapshot();
            string selected = (grid.SelectedItem as AccountRow) == null
                ? "" : ((AccountRow)grid.SelectedItem).Account;
            rows.Clear();
            foreach (AccountRecord a in snapshot.Accounts.OrderBy(x => x.Id))
            {
                FirmProfile p = AccountRules.ProfileFor(snapshot, a);
                if (p == null) continue;
                RiskBands b = AccountRules.RiskFor(snapshot, a, p);
                decimal remaining = AccountRules.RemainingDrawdown(a);
                decimal budget = 0m;
                if (b != null)
                {
                    decimal usable = Math.Max(0m, remaining - b.SafetyReserve
                        - a.OtherCommittedRisk - a.ReservedWorstCaseLoss);
                    budget = Math.Min(a.Stage == AccountStage.Evaluation
                        ? b.EvaluationMax : b.FundedMax,
                        usable * (a.Stage == AccountStage.Evaluation
                            ? snapshot.Settings.EvaluationRiskFraction
                            : snapshot.Settings.FundedRiskFraction));
                }
                decimal progress = a.Stage == AccountStage.Evaluation
                    ? AccountRules.EvaluationProgress(a, p)
                    : Math.Max(0m, a.PayoutCycleProfit) /
                        Math.Max(1m, p.MinimumPayout / Math.Max(0.01m, p.PayoutFraction));
                string priority = a.Stage == AccountStage.Funded
                    ? (progress >= snapshot.Settings.NearObjectiveProgress
                        ? "1 projected" : "3 projected")
                    : (progress >= snapshot.Settings.NearObjectiveProgress
                        ? "2 projected" : "4 projected");
                bool connected = a.BrokerConnected && a.BrokerReconciled
                    && a.BrokerDataAuthoritative;
                bool fresh = DateTime.UtcNow >= a.LastBrokerUpdateUtc
                    && (DateTime.UtcNow - a.LastBrokerUpdateUtc).TotalSeconds
                        <= snapshot.Settings.StaleAfterSeconds;
                rows.Add(new AccountRow
                {
                    Account = a.Id, Firm = p.Firm, Size = p.AccountSize,
                    Stage = a.Stage.ToString(), Status = a.Status.ToString(),
                    Equity = a.Equity, RemainingDD = remaining,
                    IndicativeBudget = Decimal.Round(budget, 2),
                    ExecutableRisk = "Need signal stop",
                    Queue = "Unpriced",
                    Progress = Math.Min(999m, progress * 100m).ToString("F1") + "%",
                    TodayTrades = a.TodayTradeCount,
                    Priority = priority,
                    Connection = !connected ? "Unverified" : fresh ? "SIM confirmed" : "Stale",
                    LastUpdate = a.LastBrokerUpdateUtc.ToString("yyyy-MM-dd HH:mm:ss")
                });
            }
            AccountRow restore = rows.FirstOrDefault(x => x.Account == selected);
            if (restore != null) grid.SelectedItem = restore;
            status.Text = (snapshot.GlobalKill ? "GLOBAL STOP ENGAGED. " : "Routing stopped unless armed. ")
                + "Accounts=" + snapshot.Accounts.Count
                + " | Reservations=" + snapshot.Reservations.Count
                + " | Signals=" + snapshot.ReceivedSignals
                + " | Allocations=" + snapshot.AllocatedSignals
                + " | Sim payouts=$" + snapshot.TotalPayoutsNet.ToString("F2")
                + " | Firm rules / capital / execution: research only. "
                + "Executable risk and queue cannot be priced without a specific stop distance.";
            status.Foreground = snapshot.GlobalKill ? Brushes.DarkRed : Brushes.DarkSlateGray;
        }
    }
}
