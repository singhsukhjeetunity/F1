// PropRotation/NinjaTrader/PropRotationManagerAddOn.cs
// IN-NINJATRADER TAB-BED MANAGEMENT WINDOW. SIMULATION ONLY.
// Copy this file and the shared source bundle into NT8 bin/Custom/AddOns.
// No live order transmit, copy, cancel, or flatten calls are present.
// This AddOn intentionally does NOT modify MNQFourModelPortfolio.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using PropRotation.Core;

namespace NinjaTrader.NinjaScript.AddOns
{
    public sealed class PropRotationManagerAddOn : AddOnBase
    {
        private NTMenuItem controlCenterNewMenu;
        private NTMenuItem managerMenu;
        private PropRotationManagerWindow managerWindow;
        private RotationEngine engine;
        private PropRotationSimExecutor simExecutor;
        private PropRotationManagedSignalHost managedSignals;
        private PropRotationWatchdog watchdog;
        private DispatcherTimer executionTimer;
        internal static RotationEngine SharedEngine;
        internal static PropRotationSimExecutor SharedSimExecutor;
        internal static PropRotationManagedSignalHost SharedManagedSignals;
        internal static PropRotationWatchdog SharedWatchdog;
        private string startupError = "";

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "F1 Manager";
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
                    simExecutor = new PropRotationSimExecutor(engine);
                    SharedSimExecutor = simExecutor;
                    managedSignals = new PropRotationManagedSignalHost();
                    SharedManagedSignals = managedSignals;
                    watchdog = new PropRotationWatchdog(engine, simExecutor, managedSignals);
                    SharedWatchdog = watchdog;
                    managedSignals.SignalReady += OnManagedSignal;
                    managedSignals.Faulted += OnManagedFault;
                    SignalBus.SignalPublished += OnNeutralSignal;
                    NinjaTrader.Core.Globals.RandomDispatcher.BeginInvoke(new Action(() =>
                    {
                        if (simExecutor == null) return;
                        executionTimer = new DispatcherTimer
                        {
                            Interval = TimeSpan.FromSeconds(2)
                        };
                        executionTimer.Tick += (sender, args) =>
                        {
                            if (simExecutor == null) return;
                            simExecutor.Tick(); // always manages outstanding brackets
                            if (watchdog != null) watchdog.Tick();
                        };
                        executionTimer.Start();
                    }));
                }
                catch (Exception ex)
                {
                    startupError = ex.Message;
                    // Fail closed. Keep the application running so users can
                    // read the error without crashing NinjaTrader.
                    engine = null;
                    SharedEngine = null;
                    SharedSimExecutor = null;
                    if (managedSignals != null) managedSignals.Dispose();
                    managedSignals = null;
                    SharedManagedSignals = null;
                    SharedWatchdog = null;
                    watchdog = null;
                    if (simExecutor != null) simExecutor.Dispose();
                    simExecutor = null;
                }
            }
            else if (State == State.Terminated)
            {
                SignalBus.SignalPublished -= OnNeutralSignal;
                if (managedSignals != null)
                {
                    managedSignals.SignalReady -= OnManagedSignal;
                    managedSignals.Faulted -= OnManagedFault;
                    managedSignals.Dispose();
                }
                managedSignals = null;
                SharedManagedSignals = null;
                if (executionTimer != null) executionTimer.Stop();
                if (simExecutor != null)
                {
                    simExecutor.ShutdownForProcessExit();
                    simExecutor.Dispose();
                }
                watchdog = null;
                SharedWatchdog = null;
                simExecutor = null;
                SharedSimExecutor = null;
                if (managerWindow != null)
                    managerWindow.Dispatcher.BeginInvoke(new Action(() => managerWindow.Close()));
                if (engine != null) engine.Dispose();
                engine = null;
                SharedEngine = null;
            }
        }

        private void OnNeutralSignal(object sender, SignalEventArgs e)
        {
            if (engine == null || e == null || e.Signal == null) return;
            // A legacy chart publisher cannot create duplicate signal
            // routing while the manager owns the strategy.
            if (managedSignals != null &&
                (managedSignals.Running || engine.Snapshot().AutoRunRequested))
            {
                engine.ObserveSignal(e.Signal,
                    "BLOCKED: chart publisher; manager owns strategy");
                return;
            }
            if (simExecutor != null) simExecutor.ReceiveSignal(e.Signal);
            else engine.ObserveSignal(e.Signal, "BLOCKED: SIM executor missing");
        }

        private void OnManagedSignal(TradeSignal signal)
        {
            if (signal == null || managedSignals == null ||
                !managedSignals.Running || !managedSignals.Ready) return;
            // A contract can roll mid-update while a prior trade is
            // resolving. Refuse outdated-contract signals rather than
            // routing them to another account.
            try
            {
                if (managedSignals.AutoContract != managedSignals.InstrumentName)
                {
                    if (simExecutor == null || simExecutor.ActiveSessions != 0)
                    {
                        managedSignals.Stop();
                        if (simExecutor != null) simExecutor.SuspendNew("contract rollover pending");
                    }
                    else managedSignals.RestartIfRollover();
                    return;
                }
            }
            catch (Exception)
            {
                managedSignals.Stop();
                if (simExecutor != null) simExecutor.SuspendNew("MNQ contract resolution failed");
                return;
            }
            if (simExecutor != null) simExecutor.ReceiveSignal(signal);
            else if (engine != null)
                engine.ObserveSignal(signal, "BLOCKED: SIM executor missing");
        }

        private void OnManagedFault(string reason)
        {
            // A genuine source fault must stop NEW signals, not the broker
            // stop/target pair. Safe rearming requires broker reconciliation.
            if (simExecutor != null)
                simExecutor.SuspendNew("MNQ data fault: " + reason);
            if (watchdog != null) watchdog.ReportFeedFault(reason);
        }

        protected override void OnWindowCreated(Window window)
        {
            ControlCenter cc = window as ControlCenter;
            if (cc == null || managerMenu != null) return;

            controlCenterNewMenu = cc.FindFirst("ControlCenterMenuItemNew") as NTMenuItem;
            if (controlCenterNewMenu == null) return;
            managerMenu = new NTMenuItem
            {
                Header = "F1 Manager",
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
                        "F1 Manager", MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    return;
                }
                if (managerWindow != null)
                {
                    managerWindow.Activate();
                    return;
                }
                managerWindow = new PropRotationManagerWindow(engine, simExecutor,
                    managedSignals);
                managerWindow.Closed += (o, args) => managerWindow = null;
                managerWindow.Show();
            }));
        }
    }

    // Always-on LOCAL SIM watchdog. The UI is optional; this worker belongs
    // to the AddOn, and runs on its existing 2-second dispatcher.
    // Auto-run intent survives restart; broker reconciliation never does.
    public sealed class PropRotationWatchdog
    {
        private readonly RotationEngine engine;
        private readonly PropRotationSimExecutor sim;
        private readonly PropRotationManagedSignalHost feed;
        private readonly Func<DateTime> clock;
        private DateTime nextAttemptUtc = DateTime.MinValue;
        private string status = "OFF — press Start Trading once";

        public PropRotationWatchdog(RotationEngine state,
            PropRotationSimExecutor executor, PropRotationManagedSignalHost host)
            : this(state,executor,host,()=>DateTime.UtcNow) { }

        internal PropRotationWatchdog(RotationEngine state,
            PropRotationSimExecutor executor, PropRotationManagedSignalHost host,
            Func<DateTime> utcClock)
        {
            engine = state ?? throw new ArgumentNullException("state");
            sim = executor ?? throw new ArgumentNullException("executor");
            feed = host ?? throw new ArgumentNullException("host");
            clock = utcClock ?? throw new ArgumentNullException("utcClock");
        }

        public string Status { get { return status; } }
        public void ReportFeedFault(string reason)
        {
            status = "FEED FAULT — retry after broker safety check: " + reason;
            nextAttemptUtc = clock().AddSeconds(30);
        }
        public void Enable()
        {
            engine.SetAutoRunRequested(true);
            nextAttemptUtc = DateTime.MinValue;
            status = "WATCHDOG ON — checking LOCAL SIM conditions";
        }
        public void Disable()
        {
            engine.SetAutoRunRequested(false);
            status = "OFF — stopped by operator";
        }

        private static bool EntryWindow(DateTime utc)
        {
            TimeZoneInfo et = TimeZoneInfo.FindSystemTimeZoneById(
                "Eastern Standard Time");
            DateTime local = TimeZoneInfo.ConvertTimeFromUtc(utc, et);
            if (local.DayOfWeek == DayOfWeek.Saturday ||
                local.DayOfWeek == DayOfWeek.Sunday) return false;
            int hhmmss=local.Hour*10000+local.Minute*100+local.Second;
            // Mirrors the source's Eastern entry cutoff; never place orders
            // during the 15:56 flatten window or after-hours maintenance.
            return hhmmss > 0 && hhmmss < 155600;
        }

        public void Tick()
        {
            EngineState snapshot = engine.Snapshot();
            if (!snapshot.AutoRunRequested)
            {
                status = snapshot.GlobalKill
                    ? "OFF — manual STOP / emergency latch"
                    : "OFF — press Start Trading once";
                return;
            }
            if (snapshot.GlobalKill)
            {
                status = "HARD STOP — operator review required";
                return;
            }
            DateTime now=clock();
            if (!EntryWindow(now))
            {
                if (feed.Running) feed.Stop();
                if (sim.Armed) sim.SuspendNew("outside Eastern entry window");
                status = "SCHEDULED — automatic restart next eligible session";
                return;
            }
            if (sim.ActiveSessions > 0)
            {
                // BUG FIX: never suppress FEED recovery just because a
                // protected trade is open. Restart only the read-only bars
                // request; the executor stays DISARMED during any interruption
                // and continuously reconciles broker orders on its own tick.
                if (now >= nextAttemptUtc)
                {
                    nextAttemptUtc=now.AddSeconds(45);
                    try
                    {
                        if (!feed.Running)
                            feed.Start(PropRotationManagedSignalHost.FourModelId);
                        else if (feed.Ready &&
                            feed.LastFeedUtc != DateTime.MinValue &&
                            (now-feed.LastFeedUtc).TotalMinutes > 5)
                        {
                            sim.SuspendNew("stale MNQ feed while position open");
                            feed.Stop();
                            feed.Start(PropRotationManagedSignalHost.FourModelId);
                        }
                    }
                    catch (Exception ex)
                    {
                        status="FEED RETRY WAIT: " + ex.Message;
                        nextAttemptUtc=now.AddMinutes(2);
                        return;
                    }
                }
                status = sim.Armed
                    ? "MONITORING — protected SIM position; feed checked"
                    : "RECOVERING — protected position monitored; entries "
                        + "paused until broker OCO settles and is reconciled";
                return;
            }
            if (now < nextAttemptUtc) return;
            nextAttemptUtc=now.AddSeconds(45);
            try
            {
                if (!sim.Armed)
                {
                    // Only a protected, tagged, prior-day routine flatten
                    // may be marked recovered-flat; never credit its P&L.
                    sim.TryRecoverRoutinePriorDay();
                    sim.Arm();
                }
                if (!feed.Running)
                    feed.Start(PropRotationManagedSignalHost.FourModelId);
                else
                {
                    if (feed.Ready && feed.LastFeedUtc != DateTime.MinValue &&
                        (now-feed.LastFeedUtc).TotalMinutes > 5)
                    {
                        feed.Stop();
                        feed.Start(PropRotationManagedSignalHost.FourModelId);
                        status = "RECOVERING — restarting stale MNQ data feed";
                        nextAttemptUtc=now.AddMinutes(2);
                        return;
                    }
                    feed.RestartIfRollover();
                }
                status = "MONITORING — " + (feed.Ready
                    ? "MNQ feed active" : "loading MNQ history") +
                    " / LOCAL SIM armed";
            }
            catch (Exception ex)
            {
                // No global kill reset here. Do not turn uncertain executions
                // into unattended re-entry attempts.
                status = "WAITING FOR SAFE RECOVERY — " + ex.Message;
                nextAttemptUtc=now.AddMinutes(2);
            }
        }
    }

    // Native NT8 tab pages use GetHeaderPart() for their display title.
    // NTTabPage is not a WPF TabItem and has no Header property.
    public sealed class PropRotationTabPage : NTTabPage
    {
        private readonly string tabTitle;

        public PropRotationTabPage() { tabTitle = "F1 Manager"; }

        public PropRotationTabPage(string title, UIElement body)
        {
            tabTitle = title;
            Content = body;
        }

        protected override string GetHeaderPart(string variable)
        {
            return tabTitle ?? variable;
        }

        protected override void Restore(XElement element) { }
        protected override void Save(XElement element) { }

        public override void Cleanup()
        {
            base.Cleanup();
        }
    }

    // UI-only Accounts column layout. Never serialized into trading/risk state.
    // A damaged settings file is ignored; it must not interrupt F1 execution.
    internal sealed class AccountGridColumnLayout
    {
        public string Key { get; set; }
        public int Position { get; set; }
        public bool Visible { get; set; }
        public double Weight { get; set; }
        public string Unit { get; set; }
    }

    internal static class AccountGridLayoutStore
    {
        public static List<AccountGridColumnLayout> Capture(DataGrid grid)
        {
            return grid.Columns.Select(c => new AccountGridColumnLayout {
                Key = Convert.ToString(c.Header, CultureInfo.InvariantCulture),
                // WPF can leave DisplayIndex=-1 until the grid is
                // measured. Persist declaration order in that case.
                Position = c.DisplayIndex >= 0 ?
                    c.DisplayIndex : grid.Columns.IndexOf(c),
                Visible = c.Visibility == Visibility.Visible,
                Unit = c.Width.IsStar ? "Star" : "Pixel",
                Weight = Math.Round(c.Width.IsStar ? c.Width.Value :
                    (c.ActualWidth > 1 ? c.ActualWidth : c.Width.Value), 2)
            }).OrderBy(c => c.Position).ToList();
        }

        public static string Signature(IEnumerable<AccountGridColumnLayout> columns)
        {
            return String.Join("|",columns.OrderBy(c=>c.Position).Select(c =>
                c.Key + ":" + c.Position + ":" + (c.Visible ? "1" : "0") +
                ":" + c.Weight.ToString("F2",CultureInfo.InvariantCulture) +
                ":" + (c.Unit??"Star")));
        }

        public static void Apply(DataGrid grid,
            IEnumerable<AccountGridColumnLayout> requested)
        {
            if (requested == null) return;
            var known = grid.Columns.ToDictionary(
                c => Convert.ToString(c.Header,CultureInfo.InvariantCulture),
                StringComparer.Ordinal);
            var items = requested.Where(c =>
                c != null && !String.IsNullOrWhiteSpace(c.Key) &&
                known.ContainsKey(c.Key)).OrderBy(c=>c.Position).ToList();
            if (items.Count == 0) return;
            // Corrupted/all-hidden settings must never blank the Accounts tab.
            if (!items.Any(c=>c.Visible) &&
                items.Count==known.Count) return;
            foreach (AccountGridColumnLayout item in items)
            {
                var column=known[item.Key];
                column.Visibility=item.Visible ?
                    Visibility.Visible : Visibility.Collapsed;
                if (item.Weight >= 0.1 && item.Weight <= 10000 &&
                    !Double.IsNaN(item.Weight) && !Double.IsInfinity(item.Weight))
                    column.Width=new DataGridLength(item.Weight,
                        item.Unit=="Pixel" ? DataGridLengthUnitType.Pixel :
                            DataGridLengthUnitType.Star);
            }
            int index=0;
            foreach (AccountGridColumnLayout item in items)
                known[item.Key].DisplayIndex=index++;
        }

        public static List<AccountGridColumnLayout> Read(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                XDocument doc=XDocument.Load(path);
                if (doc.Root==null || doc.Root.Name!="AccountColumns" ||
                    (string)doc.Root.Attribute("version")!="1")
                    return null;
                var list=new List<AccountGridColumnLayout>();
                foreach (XElement element in doc.Root.Elements("Column"))
                {
                    string key=(string)element.Attribute("key");
                    int index;
                    bool visible;
                    double weight;
                    string unit=(string)element.Attribute("unit") ?? "Star";
                    if (String.IsNullOrWhiteSpace(key) ||
                        !Int32.TryParse((string)element.Attribute("order"),
                            NumberStyles.Integer,CultureInfo.InvariantCulture,out index) ||
                        !Boolean.TryParse((string)element.Attribute("visible"),
                            out visible) ||
                        !Double.TryParse((string)element.Attribute("weight"),
                            NumberStyles.Float,CultureInfo.InvariantCulture,out weight) ||
                        index<0 || index>64 || weight<0.1 || weight>10000 ||
                        Double.IsNaN(weight) || Double.IsInfinity(weight) ||
                        (unit!="Star" && unit!="Pixel") ||
                        list.Any(c=>c.Key==key))
                        return null;
                    list.Add(new AccountGridColumnLayout {
                        Key=key,Position=index,Visible=visible,
                        Weight=weight,Unit=unit
                    });
                }
                if (list.Count==0 || list.Count>64 ||
                    !list.Any(c=>c.Visible))
                    return null;
                return list;
            }
            catch (Exception) { return null; } // fail open for UI, NOT trading
        }

        public static void Save(string path,
            IEnumerable<AccountGridColumnLayout> columns)
        {
            var list=columns.ToList();
            if (list.Count==0 || !list.Any(c=>c.Visible))
                throw new InvalidOperationException(
                    "Keep at least one Accounts column visible.");
            string folder=Path.GetDirectoryName(path);
            Directory.CreateDirectory(folder);
            var doc=new XDocument(new XElement("AccountColumns",
                new XAttribute("version","1"),
                list.Select(c=>new XElement("Column",
                    new XAttribute("key",c.Key),
                    new XAttribute("order",c.Position),
                    new XAttribute("visible",c.Visible),
                    new XAttribute("unit",c.Unit??"Star"),
                    new XAttribute("weight",c.Weight.ToString("F2",
                        CultureInfo.InvariantCulture))))));
            // Atomic replacement; never write partially parsed preferences.
            string temp=path+".tmp";
            try
            {
                File.WriteAllText(temp,doc.ToString(),System.Text.Encoding.UTF8);
                if (File.Exists(path)) File.Replace(temp,path,null);
                else File.Move(temp,path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }

    // Sort preferences are UI-only and independent for the two tables.
    // Never write to account, risk, order or trade-history state.
    internal sealed class AccountGridSortPreference
    {
        public string Key { get; set; }
        public ListSortDirection Direction { get; set; }
    }

    internal static class AccountGridSortStore
    {
        public static AccountGridSortPreference Read(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var doc=XDocument.Load(path);
                if (doc.Root==null || doc.Root.Name!="GridSort" ||
                    (string)doc.Root.Attribute("version")!="1") return null;
                string key=(string)doc.Root.Attribute("key");
                string direction=(string)doc.Root.Attribute("direction");
                if(String.IsNullOrWhiteSpace(key) || key.Length>100 ||
                    !System.Text.RegularExpressions.Regex.IsMatch(key,
                        @"^[A-Za-z][A-Za-z0-9_]*$") ||
                    (direction!="Ascending" && direction!="Descending"))
                    return null;
                return new AccountGridSortPreference {
                    Key=key,
                    Direction=direction=="Descending" ?
                        ListSortDirection.Descending : ListSortDirection.Ascending
                };
            }
            catch(Exception) { return null; }
        }

        public static void Save(string path, AccountGridSortPreference sort)
        {
            if(sort==null || String.IsNullOrWhiteSpace(sort.Key))
                throw new ArgumentException("Missing grid sort.");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var doc=new XDocument(new XElement("GridSort",
                new XAttribute("version","1"),
                new XAttribute("key",sort.Key),
                new XAttribute("direction",sort.Direction.ToString())));
            string tmp=path+".tmp";
            try
            {
                File.WriteAllText(tmp,doc.ToString(),
                    System.Text.Encoding.UTF8);
                if(File.Exists(path)) File.Replace(tmp,path,null);
                else File.Move(tmp,path);
            }
            finally { if(File.Exists(tmp)) File.Delete(tmp); }
        }
    }

    // A native NTWindow opened from Control Center > New.
    // Ordinary WPF tabs keep this AddOn simpler than workspace-linked
    // detachable NTTabPages. Close/reopen resets ONLY the window, never
    // persistent manager state.
    public sealed class PropRotationManagerWindow : NTWindow
    {
        private readonly RotationEngine engine;
        private readonly PropRotationSimExecutor simExecutor;
        private readonly PropRotationManagedSignalHost managedSignals;
        private readonly DispatcherTimer timer;
        private readonly DataGrid accountsGrid = new DataGrid();
        private List<AccountGridColumnLayout> defaultAccountColumns;
        private string accountLayoutPath;
        private string accountLayoutSignature;
        private bool accountLayoutReady;
        private string availableLayoutPath;
        private string availableLayoutSignature;
        private bool availableLayoutReady;
        private List<AccountGridColumnLayout> defaultAvailableColumns;
        private string accountsSortPath;
        private string availableSortPath;
        private AccountGridSortPreference accountSort;
        private AccountGridSortPreference availableSort;
        private readonly DataGrid reservationsGrid = new DataGrid();
        private readonly DataGrid signalAuditGrid = new DataGrid();
        private readonly TextBlock status = new TextBlock();
        private readonly TextBlock actionNotice = new TextBlock();
        private readonly TextBlock accountsSummary = new TextBlock();
        // Overview is read-only and never changes rotation or execution state.
        private readonly TextBlock dashboardSummary = new TextBlock();
        private readonly TextBlock dashboardHealth = new TextBlock();
        private readonly TextBlock dashboardExecution = new TextBlock();
        private readonly TextBlock dashboardMilestones = new TextBlock();
        private readonly TextBlock dashboardPnl = new TextBlock();
        private readonly TextBlock dashboardPnlBreakdown = new TextBlock();
        private readonly TextBlock dashboardStrategy = new TextBlock();
        private readonly DataGrid dashboardRotationGrid = new DataGrid();
        private readonly DataGrid dashboardTradesGrid = new DataGrid();
        private readonly TextBlock availableSummary = new TextBlock();
        private readonly DataGrid availableAccountsGrid = new DataGrid();
        private readonly TextBox availableSearch = Field("", 230);
        private readonly ComboBox availableConnectionChoice = new ComboBox();
        private readonly CheckBox availableUnaddedOnly = new CheckBox();
        private TabControl mainTabs;
        private readonly TextBlock rotationSummary = new TextBlock();
        private readonly TextBlock[] roiValues = new TextBlock[16];
        private readonly TextBlock roiBreakdown = new TextBlock();
        private readonly TextBlock roiFormula = new TextBlock();
        private readonly DataGrid roiMonthlyGrid = new DataGrid();
        private readonly TextBlock managedSourceStatus = new TextBlock();
        private readonly ComboBox managedStrategyChoice = new ComboBox();
        private readonly TextBlock managedContractLabel = new TextBlock();
        private readonly TextBlock riskSummary = new TextBlock();
        private readonly TextBlock brokerNames = new TextBlock();

        private readonly ComboBox profileId = new ComboBox();
        private readonly ComboBox firmChoice = new ComboBox();
        private readonly TextBlock templateSummary = new TextBlock();
        private readonly ComboBox accountStage = new ComboBox();

        private sealed class SizeChoice
        {
            public int Value { get; set; }
            public string Label { get; set; }
            public override string ToString() { return Label; }
        }

        private sealed class TemplateChoice
        {
            public string Id { get; set; }
            public string Label { get; set; }
            public override string ToString() { return Label ?? Id ?? ""; }
        }

        private readonly TextBox newFirmName = Field("Other firm", 140);
        private readonly TextBox newFirmSize = Field("50000", 95);
        private readonly TextBox newFirmLoss = Field("2000", 80);
        private readonly TextBox newFirmTarget = Field("3000", 80);
        private readonly TextBox newFirmCapacity = Field("10", 55);
        private readonly TextBox newFirmFundedCap = Field("5", 55);
        private readonly TextBox evalRisk = Field("0.50", 75);
        private readonly TextBox fundedRisk = Field("0.25", 75);
        private readonly TextBox tradesDaily = Field("1", 50);
        private readonly TextBox normalMinimum = Field("200", 65);
        private readonly TextBox recoveryMinimum = Field("100", 65);
        private readonly TextBox evalMaximum = Field("500", 65);
        private readonly TextBox fundedMaximum = Field("400", 65);
        private readonly TextBox safetyReserve = Field("50", 85);
        private readonly ComboBox riskSizeChoice = new ComboBox();
        private readonly ComboBox editTemplateChoice = new ComboBox();
        private readonly ComboBox editTemplateDrawdown = new ComboBox();
        private readonly TextBox editTemplateLabel = Field("", 380);
        private readonly TextBox editTemplateFirm = Field("", 140);
        private readonly TextBox editTemplateSize = Field("", 92);
        private readonly TextBox editTemplateLoss = Field("", 92);
        private readonly TextBox editTemplateTarget = Field("", 92);
        private readonly TextBox editTemplateEvalMicro = Field("", 75);
        private readonly TextBox editTemplateFundedMicro = Field("", 75);
        private readonly TextBox editTemplateHigherMicro = Field("", 75);
        private readonly TextBox editTemplateScaleProfit = Field("", 90);
        private readonly TextBox editScalingTiers = Field("", 520);
        private readonly TextBox editTemplateDays = Field("", 70);
        private readonly TextBox editTemplateConsistency = Field("", 80);
        private readonly TextBox editTemplateAccounts = Field("", 65);
        private readonly TextBox editTemplateFundedAccounts = Field("", 65);
        private readonly TextBox editTemplatePayoutDays = Field("", 70);
        private readonly TextBox editTemplateQualifyingDay = Field("", 90);
        private readonly TextBox editTemplateMinPayout = Field("", 90);
        private readonly TextBox editTemplateMaxPayout = Field("", 90);
        private readonly TextBox editTemplatePayoutFraction = Field("", 80);
        private readonly TextBox editTemplateSplit = Field("", 80);
        private readonly TextBox editTemplateLockedFloor = Field("", 90);
        private readonly TextBlock editTemplateStatus = new TextBlock();
        private readonly TextBox reviewSource = Field("", 510);
        private readonly TextBox reviewVersion = Field("", 200);
        private readonly TextBox reviewNotes = Field("", 510);
        private readonly TextBlock reviewStatus = new TextBlock();
        private readonly CheckBox[] reviewChecks = new[] {
            new CheckBox { Content="Targets & consistency" },
            new CheckBox { Content="Drawdown and lock floor" },
            new CheckBox { Content="Daily loss and reset rules" },
            new CheckBox { Content="Contracts and funded scaling" },
            new CheckBox { Content="Trading hours and news" },
            new CheckBox { Content="Payouts and trading days" },
            new CheckBox { Content="Automation, rotation and hedging" },
            new CheckBox { Content="Broker account and permissions" }
        };


        // NinjaTrader requires an NTWindow subclass with a parameterless constructor.
        public PropRotationManagerWindow() : this(
            PropRotationManagerAddOn.SharedEngine,
            PropRotationManagerAddOn.SharedSimExecutor,
            PropRotationManagerAddOn.SharedManagedSignals) { }

        public PropRotationManagerWindow(RotationEngine instance,
            PropRotationSimExecutor sim)
            : this(instance, sim, PropRotationManagerAddOn.SharedManagedSignals) { }

        public PropRotationManagerWindow(RotationEngine instance,
            PropRotationSimExecutor sim,
            PropRotationManagedSignalHost source)
        {
            if (instance == null)
                throw new InvalidOperationException("Manager state unavailable. Fail closed.");
            engine = instance;
            simExecutor = sim;
            managedSignals = source;
            Caption = "F1 Manager  |  Trading Operations";
            Width = 1440;
            Height = 900;
            MinWidth = 1060;
            MinHeight = 550;

            Background = Palette("#101317");
            Foreground = Palette("#F8FAFC");
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 14;
            var root = new DockPanel
            {
                Background = Palette("#101317"),
                LastChildFill = true
            };
            Content = root;
            var header = new StackPanel
            {
                Background = Palette("#191E23"),
                Margin = new Thickness(0, 0, 0, 1)
            };
            DockPanel.SetDock(header, Dock.Top);
            header.Children.Add(new TextBlock
            {
                Text = "F1  /  MANAGER",
                FontSize = 21,
                Foreground = Palette("#F8FAFC"),
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(24, 12, 22, 0)
            });
            header.Children.Add(new TextBlock
            {
                Text = "TRADING OPERATIONS   /   LOCAL SIM ONLY   /   EVALUATION & LIVE ROUTING DISABLED",
                Foreground = Palette("#94A3B8"),
                FontSize = 12,
                Margin = new Thickness(24, 2, 22, 8)
            });
            var actions = new WrapPanel
            {
                Margin = new Thickness(18, 0, 18, 5)
            };
            actions.Children.Add(ActionButton(
                "Start Trading", StartManagedOperation, false));
            actions.Children.Add(ActionButton(
                "Stop Trading", StopManagedOperation, true));
            actions.Children.Add(ActionButton(
                "Emergency Flatten SIM", FlattenSim, true));
            header.Children.Add(actions);
            status.Margin = new Thickness(24, 0, 22, 9);
            status.FontSize = 14;
            status.FontWeight = FontWeights.SemiBold;
            status.Foreground = Palette("#94A3B8");
            status.TextWrapping = TextWrapping.Wrap;
            header.Children.Add(status);
            actionNotice.Visibility = Visibility.Collapsed;
            actionNotice.FontSize = 12;
            actionNotice.TextWrapping = TextWrapping.Wrap;
            actionNotice.Padding = new Thickness(12, 8, 12, 8);
            actionNotice.Margin = new Thickness(22, 0, 22, 12);
            actionNotice.Background = Palette("#292E36");
            actionNotice.Foreground = Palette("#E8EDF4");
            header.Children.Add(actionNotice);
            root.Children.Add(header);

            // TradeHopper-inspired left navigation; keep the native WPF
            // TabControl so existing forms retain their state and handlers.
            // A custom template owns both navigation and selected content.
            var tabs = new TabControl
            {
                Margin = new Thickness(0),
                Background = Palette("#1B2126"),
                Foreground = Palette("#E8EFF3"),
                BorderThickness = new Thickness(0),
                FontSize = 13,
                TabStripPlacement = Dock.Left
            };
            var tabStyle = new Style(typeof(TabItem));
            tabStyle.Setters.Add(new Setter(Control.FontSizeProperty, 13.0));
            tabStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
            tabStyle.Setters.Add(new Setter(Control.ForegroundProperty, Palette("#B5C0C9")));
            tabStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(18, 13, 10, 13)));
            var tabTemplate = new ControlTemplate(typeof(TabItem));
            var navChrome = new FrameworkElementFactory(typeof(Border));
            navChrome.Name = "NavChrome";
            navChrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            navChrome.SetValue(Border.BackgroundProperty, Palette("#171C21"));
            navChrome.SetValue(Border.MarginProperty, new Thickness(9, 3, 9, 3));
            navChrome.SetValue(Border.PaddingProperty, new Thickness(12, 11, 8, 11));
            var navTitle = new FrameworkElementFactory(typeof(ContentPresenter));
            navTitle.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            navTitle.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            navChrome.AppendChild(navTitle);
            tabTemplate.VisualTree = navChrome;
            var activeNav = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
            activeNav.Setters.Add(new Setter(Border.BackgroundProperty,
                Palette("#36454F"), "NavChrome"));
            activeNav.Setters.Add(new Setter(Control.ForegroundProperty, Palette("#F5FAFD")));
            tabTemplate.Triggers.Add(activeNav);
            var hoverNav = new Trigger { Property = TabItem.IsMouseOverProperty, Value = true };
            hoverNav.Setters.Add(new Setter(Border.BackgroundProperty,
                Palette("#2D363E"), "NavChrome"));
            tabTemplate.Triggers.Add(hoverNav);
            tabStyle.Setters.Add(new Setter(Control.TemplateProperty, tabTemplate));
            tabs.ItemContainerStyle = tabStyle;

            var shell = new ControlTemplate(typeof(TabControl));
            var dock = new FrameworkElementFactory(typeof(DockPanel));
            dock.SetValue(DockPanel.LastChildFillProperty, true);
            var navPanel = new FrameworkElementFactory(typeof(Border));
            navPanel.SetValue(DockPanel.DockProperty, Dock.Left);
            navPanel.SetValue(FrameworkElement.WidthProperty, 208.0);
            navPanel.SetValue(Border.BackgroundProperty, Palette("#151A1E"));
            navPanel.SetValue(Border.BorderBrushProperty, Palette("#303940"));
            navPanel.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 1, 0));
            var navStack = new FrameworkElementFactory(typeof(DockPanel));
            var navBrand = new FrameworkElementFactory(typeof(TextBlock));
            navBrand.SetValue(DockPanel.DockProperty, Dock.Top);
            navBrand.SetValue(TextBlock.TextProperty, "F1  MANAGER");
            navBrand.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
            navBrand.SetValue(TextBlock.FontSizeProperty, 17.0);
            navBrand.SetValue(TextBlock.ForegroundProperty, Palette("#F1F6F9"));
            navBrand.SetValue(FrameworkElement.MarginProperty, new Thickness(22, 24, 8, 22));
            navStack.AppendChild(navBrand);
            var strip = new FrameworkElementFactory(typeof(TabPanel));
            strip.Name = "HeaderPanel";
            strip.SetValue(Panel.IsItemsHostProperty, true);
            navStack.AppendChild(strip);
            navPanel.AppendChild(navStack);
            dock.AppendChild(navPanel);
            var selectedSurface = new FrameworkElementFactory(typeof(Border));
            selectedSurface.SetValue(Border.BackgroundProperty, Palette("#1B2126"));
            selectedSurface.SetValue(Border.PaddingProperty, new Thickness(14, 12, 14, 14));
            var selectedContent = new FrameworkElementFactory(typeof(ContentPresenter));
            selectedContent.Name = "PART_SelectedContentHost";
            selectedContent.SetValue(ContentPresenter.ContentSourceProperty, "SelectedContent");
            selectedSurface.AppendChild(selectedContent);
            dock.AppendChild(selectedSurface);
            shell.VisualTree = dock;
            tabs.Template = shell;
            root.Children.Add(tabs);
            mainTabs = tabs;
            tabs.Items.Add(PlainTab("Dashboard", BuildDashboard()));
            tabs.Items.Add(PlainTab("Accounts", BuildAccounts()));
            tabs.Items.Add(PlainTab("Add Accounts", BuildAvailableAccounts()));
            tabs.Items.Add(PlainTab("Strategies", BuildRotation()));
            tabs.Items.Add(PlainTab("Trades & Activity", BuildActivity()));
            tabs.Items.Add(PlainTab("Performance", BuildRoiTracker()));
            tabs.Items.Add(PlainTab("Risk & Sizing", BuildRisk()));
            tabs.Items.Add(PlainTab("Firm Templates", BuildSettings()));
            tabs.SelectedIndex = 0;

            StyleGrid(accountsGrid);
            StyleGrid(dashboardRotationGrid);
            StyleGrid(dashboardTradesGrid);
            ConfigureAccountColumns();
            StyleGrid(availableAccountsGrid);
            ConfigureAvailableColumns();
            // The available-account table scrolls independently of its tab;
            // a fixed viewport and virtualization support large account pools.
            ScrollViewer.SetVerticalScrollBarVisibility(availableAccountsGrid,
                ScrollBarVisibility.Visible);
            ScrollViewer.SetHorizontalScrollBarVisibility(availableAccountsGrid,
                ScrollBarVisibility.Auto);
            availableAccountsGrid.EnableRowVirtualization = true;
            availableAccountsGrid.EnableColumnVirtualization = true;
            ScrollViewer.SetCanContentScroll(availableAccountsGrid,true);
            StyleGrid(reservationsGrid);
            StyleGrid(signalAuditGrid);
            StyleGrid(roiMonthlyGrid);
            StyleCombo(firmChoice);
            StyleCombo(profileId);
            StyleCombo(accountStage);
            StyleCombo(managedStrategyChoice);
            tabs.SelectionChanged += (sender,args) => {
                if (args.Source != tabs) return;
                // An action refusal belongs to the page where it occurred.
                // Keep safety state in the engine; only dismiss stale UI text.
                ClearActionNotice();
                if (tabs.SelectedIndex == 2) RefreshAvailableAccounts();
            };
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timer.Tick += (sender, args) => {
                Refresh();
                SaveAccountsColumnsIfChanged();
                SaveAvailableColumnsIfChanged();
            };
            timer.Start();
            Closed += (sender, args) => {
                SaveAccountsColumnsIfChanged(); // includes final resize/drag
                SaveAvailableColumnsIfChanged();
                timer.Stop();
            };
            Refresh();
        }

        // These are display preferences ONLY. No routing, firm rules, or
        // account-state XML is read or written by this feature.
        private void ConfigureAccountColumns()
        {
            accountLayoutPath=Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                "NinjaTrader 8","FuturesPropManager","accounts-grid-layout.xml");
            accountsGrid.CanUserReorderColumns=true;
            accountsGrid.CanUserResizeColumns=true;
            defaultAccountColumns=AccountGridLayoutStore.Capture(accountsGrid);
            AccountGridLayoutStore.Apply(accountsGrid,
                AccountGridLayoutStore.Read(accountLayoutPath));
            accountLayoutSignature=AccountGridLayoutStore.Signature(
                AccountGridLayoutStore.Capture(accountsGrid));
            accountLayoutReady=true;

            ConfigureGridHeaderMenu(accountsGrid,
                ()=>ShowGridColumnsDialog(accountsGrid,"Accounts",
                    SaveAccountsColumnsIfChanged,ResetAccountColumns),
                ResetAccountColumns);
            accountsSortPath=Path.Combine(
                Path.GetDirectoryName(accountLayoutPath),
                "accounts-grid-sort.xml");
            accountSort=AccountGridSortStore.Read(accountsSortPath);
            ConfigurePersistentSort(accountsGrid,false);
            // Capture interactive reorder and resize promptly. The 5-second
            // UI timer also saves changes if NinjaTrader swallows mouse-up.
            accountsGrid.ColumnReordered+=(sender,args)=>
                SaveAccountsColumnsIfChanged();
            accountsGrid.PreviewMouseLeftButtonUp+=(sender,args)=>
                SaveAccountsColumnsIfChanged();
        }

        private void ConfigureAvailableColumns()
        {
            availableLayoutPath=Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                "NinjaTrader 8","FuturesPropManager",
                "add-accounts-grid-layout.xml");
            availableAccountsGrid.CanUserReorderColumns=true;
            availableAccountsGrid.CanUserResizeColumns=true;
            defaultAvailableColumns=AccountGridLayoutStore.Capture(
                availableAccountsGrid);
            AccountGridLayoutStore.Apply(availableAccountsGrid,
                AccountGridLayoutStore.Read(availableLayoutPath));
            availableLayoutSignature=AccountGridLayoutStore.Signature(
                AccountGridLayoutStore.Capture(availableAccountsGrid));
            availableLayoutReady=true;
            ConfigureGridHeaderMenu(availableAccountsGrid,
                ()=>ShowGridColumnsDialog(availableAccountsGrid,
                    "Add Accounts",SaveAvailableColumnsIfChanged,
                    ResetAvailableColumns),
                ResetAvailableColumns);
            availableAccountsGrid.ColumnReordered+=(sender,args)=>
                SaveAvailableColumnsIfChanged();
            availableAccountsGrid.PreviewMouseLeftButtonUp+=(sender,args)=>
                SaveAvailableColumnsIfChanged();
            availableSortPath=Path.Combine(
                Path.GetDirectoryName(availableLayoutPath),
                "add-accounts-grid-sort.xml");
            availableSort=AccountGridSortStore.Read(availableSortPath);
            ConfigurePersistentSort(availableAccountsGrid,true);
        }

        private void ConfigureGridHeaderMenu(DataGrid grid,
            Action chooseColumns, Action resetLayout)
        {
            var menu=new ContextMenu {
                Background=Palette("#252E34"),
                Foreground=Palette("#F8FAFC"),
                BorderBrush=Palette("#646C75")
            };
            var choose=new MenuItem { Header="Columns…" };
            choose.Click+=(sender,args)=>chooseColumns();
            menu.Items.Add(choose);
            var reset=new MenuItem { Header="Reset to Default" };
            reset.Click+=(sender,args)=>resetLayout();
            menu.Items.Add(reset);
            var style=new Style(typeof(DataGridColumnHeader),
                grid.ColumnHeaderStyle);
            style.Setters.Add(new Setter(
                FrameworkElement.ContextMenuProperty,menu));
            grid.ColumnHeaderStyle=style;
            grid.ToolTip="Click any column heading to sort. Click again to "
                +"reverse. Right-click to show/hide, move or reset columns.";
        }

        private void SaveAvailableColumnsIfChanged()
        {
            if(!availableLayoutReady) return;
            try
            {
                var current=AccountGridLayoutStore.Capture(
                    availableAccountsGrid);
                string signature=AccountGridLayoutStore.Signature(current);
                if(signature==availableLayoutSignature) return;
                AccountGridLayoutStore.Save(availableLayoutPath,current);
                availableLayoutSignature=signature;
            }
            catch(Exception ex)
            {
                actionNotice.Text="Add Accounts layout not saved: "+
                    ex.Message+". Check folder permissions.";
                actionNotice.Visibility=Visibility.Visible;
            }
        }

        private void ResetAvailableColumns()
        {
            AccountGridLayoutStore.Apply(availableAccountsGrid,
                defaultAvailableColumns);
            SaveAvailableColumnsIfChanged();
        }

        // The default NT8/WPF sort is lost whenever ItemsSource is rebuilt
        // from the five-second broker snapshot. Own that state explicitly.
        private void ConfigurePersistentSort(DataGrid grid,bool available)
        {
            grid.CanUserSortColumns=true;
            grid.Sorting+=(sender,e)=>{
                string key=e.Column.SortMemberPath;
                if(String.IsNullOrWhiteSpace(key)) return;
                e.Handled=true;
                ListSortDirection next=e.Column.SortDirection==
                    ListSortDirection.Ascending ?
                    ListSortDirection.Descending :
                    ListSortDirection.Ascending;
                var selection=new AccountGridSortPreference {
                    Key=key,Direction=next
                };
                if(available) availableSort=selection;
                else accountSort=selection;
                ApplyGridSort(grid,selection);
                try
                {
                    AccountGridSortStore.Save(available ?
                        availableSortPath:accountsSortPath,selection);
                }
                catch(Exception ex)
                {
                    actionNotice.Text="Column sort will remain until "
                        +"reopening F1, but could not save: "+ex.Message;
                    actionNotice.Visibility=Visibility.Visible;
                }
            };
            ApplyGridSort(grid,available?availableSort:accountSort);
        }

        private static void ApplyGridSort(DataGrid grid,
            AccountGridSortPreference sort)
        {
            if(grid==null) return;
            foreach(DataGridColumn column in grid.Columns)
                column.SortDirection=null;
            if(sort==null || String.IsNullOrWhiteSpace(sort.Key)) return;
            DataGridColumn selected=grid.Columns.FirstOrDefault(column=>
                column.SortMemberPath==sort.Key);
            if(selected==null) return;
            selected.SortDirection=sort.Direction;
            if(grid.ItemsSource==null) return;
            System.ComponentModel.ICollectionView view=
                CollectionViewSource.GetDefaultView(grid.ItemsSource);
            if(view!=null && view.CanSort)
            {
                using(view.DeferRefresh())
                {
                    view.SortDescriptions.Clear();
                    view.SortDescriptions.Add(new SortDescription(
                        sort.Key,sort.Direction));
                }
            }
        }

        private void SaveAccountsColumnsIfChanged()
        {
            if (!accountLayoutReady) return;
            try
            {
                var current=AccountGridLayoutStore.Capture(accountsGrid);
                string signature=AccountGridLayoutStore.Signature(current);
                if (signature==accountLayoutSignature) return;
                AccountGridLayoutStore.Save(accountLayoutPath,current);
                accountLayoutSignature=signature;
            }
            catch (Exception ex)
            {
                // Preference write failures are INDEPENDENT of trade safety.
                actionNotice.Text="Accounts column layout not saved: " +
                    ex.Message+". Check folder permissions, then retry.";
                actionNotice.Visibility=Visibility.Visible;
            }
        }

        private void ResetAccountColumns()
        {
            AccountGridLayoutStore.Apply(accountsGrid,defaultAccountColumns);
            SaveAccountsColumnsIfChanged();
        }

        private void ShowGridColumnsDialog(DataGrid grid, string gridName,
            Action save, Action resetLayout)
        {
            var dialog=new Window {
                Title="F1 Manager  /  "+gridName+" Columns",
                Owner=this,
                Width=405,
                Height=600,
                MinWidth=355,
                MinHeight=440,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,
                ResizeMode=ResizeMode.CanResize,
                ShowInTaskbar=false,
                Background=Palette("#191E23"),
                Foreground=Palette("#F8FAFC"),
                FontFamily=new FontFamily("Segoe UI"),
                FontSize=14
            };
            var root=new DockPanel {
                Margin=new Thickness(18),
                LastChildFill=true
            };
            dialog.Content=root;
            var title=new TextBlock {
                Text="Show columns",
                FontSize=19,
                FontWeight=FontWeights.SemiBold,
                Foreground=Palette("#F8FAFC"),
                Margin=new Thickness(0,0,0,8)
            };
            DockPanel.SetDock(title,Dock.Top);
            root.Children.Add(title);
            var hint=new TextBlock {
                Text="Check the fields you want. Drag headers in the "
                    +gridName+" table to reorder or resize them.",
                TextWrapping=TextWrapping.Wrap,
                Foreground=Palette("#B6C0CB"),
                Margin=new Thickness(0,0,0,14)
            };
            DockPanel.SetDock(hint,Dock.Top);
            root.Children.Add(hint);
            var notice=new TextBlock {
                Text="Changes save automatically.",
                Foreground=Palette("#9EACB8"),
                FontSize=12,
                TextWrapping=TextWrapping.Wrap,
                Margin=new Thickness(0,10,0,8)
            };
            DockPanel.SetDock(notice,Dock.Bottom);
            root.Children.Add(notice);
            var buttons=new WrapPanel {
                HorizontalAlignment=HorizontalAlignment.Right,
                Margin=new Thickness(0,5,0,4)
            };
            DockPanel.SetDock(buttons,Dock.Bottom);
            root.Children.Add(buttons);

            var list=new StackPanel();
            var checkboxes=new Dictionary<DataGridColumn,CheckBox>();
            foreach (DataGridColumn column in grid.Columns
                .OrderBy(c=>c.DisplayIndex))
            {
                var check=new CheckBox {
                    Content=Convert.ToString(column.Header),
                    IsChecked=column.Visibility==Visibility.Visible,
                    Foreground=Palette("#F3F6F9"),
                    FontSize=14,
                    Padding=new Thickness(5),
                    Margin=new Thickness(2,3,0,3),
                    VerticalAlignment=VerticalAlignment.Center
                };
                DataGridColumn selected=column;
                check.Checked+=(sender,args)=> {
                    selected.Visibility=Visibility.Visible;
                    notice.Text="Saved column visibility.";
                    save();
                };
                check.Unchecked+=(sender,args)=> {
                    if (grid.Columns.Count(c=>
                        c.Visibility==Visibility.Visible)<=1)
                    {
                        notice.Text="Keep at least one Accounts column visible.";
                        check.IsChecked=true;
                        return;
                    }
                    selected.Visibility=Visibility.Collapsed;
                    notice.Text="Saved column visibility.";
                    save();
                };
                list.Children.Add(check);
                checkboxes.Add(column,check);
            }

            var reset=ActionButton("Reset to Default",() => {
                resetLayout();
                foreach (var entry in checkboxes)
                    entry.Value.IsChecked=
                        entry.Key.Visibility==Visibility.Visible;
                notice.Text="Default layout restored and saved.";
            },false);
            var close=ActionButton("Done",()=>dialog.Close(),false);
            buttons.Children.Add(reset);
            buttons.Children.Add(close);
            root.Children.Add(new ScrollViewer {
                Content=list,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                Background=Palette("#282B30"),
                Padding=new Thickness(12),
                BorderBrush=Palette("#34434D"),
                BorderThickness=new Thickness(1)
            });
            dialog.ShowDialog();
        }

        private static Brush Palette(string hex)
        {
            return (Brush)new BrushConverter().ConvertFromString(hex);
        }

        private static TextBox Field(string value, double width)
        {
            return new TextBox
            {
                Text = value, Width = width,
                Background = Palette("#29353D"),
                Foreground = Palette("#EDF4F7"),
                BorderBrush = Palette("#70818B"),
                FontSize = 14,
                MinHeight = 34,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5), Padding = new Thickness(8, 5, 8, 5)
            };
        }

        private static void StyleCombo(ComboBox box)
        {
            box.Background = Palette("#29353D");
            box.Foreground = Palette("#EDF4F7");
            box.BorderBrush = Palette("#94A3B8");
            box.FontSize = 14;
            box.MinHeight = 35;
            box.Padding = new Thickness(6, 4, 6, 4);
            var itemStyle = new Style(typeof(ComboBoxItem));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty,
                Palette("#EDF4F7")));
            itemStyle.Setters.Add(new Setter(Control.BackgroundProperty,
                Palette("#29353D")));
            box.ItemContainerStyle = itemStyle;
        }

        private static void StyleGrid(DataGrid grid)
        {
            grid.Background = Palette("#242C32");
            ScrollViewer.SetHorizontalScrollBarVisibility(grid, ScrollBarVisibility.Disabled);
            grid.ColumnWidth = new DataGridLength(1,DataGridLengthUnitType.Star);
            grid.Foreground = Palette("#F8FAFC");
            grid.BorderBrush = Palette("#3A464F");
            grid.RowBackground = Palette("#242C32");
            grid.AlternatingRowBackground = Palette("#283139");
            grid.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
            grid.HorizontalGridLinesBrush = Palette("#3A464F");
            grid.HeadersVisibility = DataGridHeadersVisibility.Column;
            grid.CanUserResizeColumns = true;
            grid.FontSize = 13;
            grid.RowHeight = 32;
            grid.MinColumnWidth = 28;
            grid.ColumnHeaderHeight = 38;
            var rowStyle = new Style(typeof(DataGridRow));
            rowStyle.Setters.Add(new Setter(Control.ForegroundProperty,
                Palette("#F8FAFC")));
            var selected = new Trigger
            {
                Property = DataGridRow.IsSelectedProperty,
                Value = true
            };
            selected.Setters.Add(new Setter(Control.BackgroundProperty,
                Palette("#34434D")));
            selected.Setters.Add(new Setter(Control.ForegroundProperty,
                Brushes.White));
            rowStyle.Triggers.Add(selected);
            grid.RowStyle = rowStyle;
            var headerStyle = new Style(typeof(DataGridColumnHeader));
            headerStyle.Setters.Add(new Setter(Control.BackgroundProperty,
                Palette("#303B43")));
            headerStyle.Setters.Add(new Setter(Control.ForegroundProperty,
                Palette("#F1F5F9")));
            headerStyle.Setters.Add(new Setter(Control.FontWeightProperty,
                FontWeights.SemiBold));
            headerStyle.Setters.Add(new Setter(Control.FontSizeProperty, 13.0));
            grid.ColumnHeaderStyle = headerStyle;
        }

        private static TextBlock Label(string value)
        {
            return new TextBlock
            {
                Text = value, Foreground = Palette("#CBD5E1"),
                FontSize = 13, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 5, 4, 5)
            };
        }

        private static TextBlock Note(string value)
        {
            return new TextBlock
            {
                Text = value, TextWrapping = TextWrapping.Wrap,
                FontSize = 13, Foreground = Palette("#CBD5E1"),
                Margin = new Thickness(8, 9, 8, 9)
            };
        }

        private static Button ActionButton(string text, Action action, bool danger)
        {
            // NinjaTrader skins can render white default button text on a
            // light custom background. Set BOTH content and button colors
            // explicitly, independent of the active NT8 theme.
            bool neutral = text == "Stop Trading";
            var b = new Button
            {
                Content = new TextBlock
                {
                    Text = text,
                    Foreground = Brushes.White,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 14,
                    TextAlignment = TextAlignment.Center
                },
                Foreground = Brushes.White,
                Background = neutral ? Palette("#35444E") :
                    danger ? Palette("#753F48") : Palette("#38584B"),
                BorderBrush = neutral ? Palette("#70818B") :
                    danger ? Palette("#777D84") : Palette("#AEB4BA"),
                BorderThickness = new Thickness(1),
                MinWidth = 104,
                MinHeight = 42,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(5, 3, 5, 3),
                Padding = new Thickness(15, 8, 15, 8),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            var template = new ControlTemplate(typeof(Button));
            var chrome = new FrameworkElementFactory(typeof(Border));
            chrome.Name = "chrome";
            chrome.SetValue(Border.CornerRadiusProperty,new CornerRadius(11));
            chrome.SetBinding(Border.BackgroundProperty,
                new Binding("Background") {
                    RelativeSource = RelativeSource.TemplatedParent
                });
            chrome.SetBinding(Border.BorderBrushProperty,
                new Binding("BorderBrush") {
                    RelativeSource = RelativeSource.TemplatedParent
                });
            chrome.SetBinding(Border.BorderThicknessProperty,
                new Binding("BorderThickness") {
                    RelativeSource = RelativeSource.TemplatedParent
                });
            chrome.SetBinding(Border.PaddingProperty,
                new Binding("Padding") {
                    RelativeSource = RelativeSource.TemplatedParent
                });
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(ContentPresenter.HorizontalAlignmentProperty,
                HorizontalAlignment.Center);
            content.SetValue(ContentPresenter.VerticalAlignmentProperty,
                VerticalAlignment.Center);
            content.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
            chrome.AppendChild(content);
            template.VisualTree = chrome;
            var hover = new Trigger {
                Property = Button.IsMouseOverProperty, Value = true
            };
            hover.Setters.Add(new Setter(Border.BorderBrushProperty,
                Palette("#E2E8F0"), "chrome"));
            template.Triggers.Add(hover);
            var disabled = new Trigger {
                Property = Button.IsEnabledProperty, Value = false
            };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.42));
            template.Triggers.Add(disabled);
            b.Template = template;
            b.Click += (sender, args) =>
            {
                try { action(); }
                catch (Exception ex)
                {
                    // Routine refusals are inline, not modal dialogs.
                    // The explanation includes the next operator action.
                    PropRotationManagerWindow owner =
                        Window.GetWindow(b) as PropRotationManagerWindow;
                    if (owner != null) owner.ShowRefusal(ex.Message);
                    else MessageBox.Show(ex.Message +
                        "\n\nCheck broker positions/orders before retrying.",
                        "F1 Manager: action refused",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            };
            return b;
        }

        private static string RefusalNextStep(string message)
        {
            string m=(message??"").ToLowerInvariant();
            if (m.Contains("old reservation") || m.Contains("reconciliation") ||
                m.Contains("unresolved simulation"))
                return "NEXT: Open NinjaTrader Positions and Orders. If any "
                    + "position or working order exists, leave its protective "
                    + "OCO intact. If all affected SIM accounts are confirmed "
                    + "flat with zero orders, use Start Trading for broker-flat review.";
            if (m.Contains("active") || m.Contains("position") ||
                m.Contains("working orders") || m.Contains("broker exposure"))
                return "NEXT: Check Accounts and NinjaTrader Positions / Orders. "
                    + "Do not cancel protective stops. Wait for the open position "
                    + "to settle; retry Start only after full reconciliation.";
            if (m.Contains("feed") || m.Contains("disconnect") ||
                m.Contains("broker") || m.Contains("snapshot"))
                return "NEXT: Reconnect the SIM order and MNQ data feeds. "
                    + "Check Strategy > Feed / Watchdog / Broker. Auto-recovery "
                    + "will retry after the position and OCO are verified.";
            if (m.Contains("approve") || m.Contains("enabled") ||
                m.Contains("online") || m.Contains("sim account"))
                return "NEXT: Select connected local Sim### accounts, click "
                    + "Add / Resume SIMs, verify the chosen firm template, then Start.";
            if (m.Contains("passed") || m.Contains("failed") ||
                m.Contains("payout"))
                return "NEXT: Review the account's Progress and Details. "
                    + "Passed, failed or payout-ready accounts cannot be "
                    + "resumed as the same evaluation.";
            if (m.Contains("stop") || m.Contains("kill"))
                return "NEXT: Check the red hard-stop banner for its first "
                    + "cause and verify all NinjaTrader positions/orders "
                    + "before attempting an operator-approved restart.";
            return "NEXT: Check Accounts > Details and Strategy > Feed / "
                + "Watchdog / Broker. Resolve the named restriction, then retry.";
        }

        private void ShowRefusal(string reason)
        {
            actionNotice.Foreground = Palette("#F2C18B");
            actionNotice.Text = "ACTION REFUSED  •  " + reason +
                "\n" + RefusalNextStep(reason);
            actionNotice.Visibility = Visibility.Visible;
        }

        private void ShowActionNotice(string message)
        {
            actionNotice.Foreground = Palette("#D8E0E9");
            actionNotice.Text = message;
            actionNotice.Visibility = Visibility.Visible;
        }

        private void ClearActionNotice()
        {
            actionNotice.Visibility = Visibility.Collapsed;
            actionNotice.Text = "";
        }

        private static string FormatSignedCurrency(decimal amount)
        {
            string currency = amount.ToString("C2");
            return amount > 0m ? "+" + currency : currency;
        }

        private static void Add(Panel panel, string label, UIElement control)
        {
            panel.Children.Add(Label(label));
            panel.Children.Add(control);
        }

        private static TabItem PlainTab(string title, UIElement content)
        {
            // Outer scrolling must be constrained by the TabControl's
            // finite remaining window height, not by a StackPanel.
            return new TabItem
            {
                Header = new TextBlock {
                    Text = title,
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White
                },
                Content = new ScrollViewer
                {
                    Content = content,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    CanContentScroll = false,
                    PanningMode = PanningMode.VerticalFirst,
                    Background = Palette("#1B2126"),
                    Padding = new Thickness(5)
                }
            };
        }

        private StackPanel Page()
        {
            return new StackPanel
            {
                Margin = new Thickness(12),
                Background = Palette("#1B2126")
            };
        }

        // Built-in templates stay in code, not the high-frequency XML
        // broker snapshot. Selected templates are persisted once on use.
        private List<FirmProfile> AvailableTemplates()
        {
            List<FirmProfile> saved = engine.Snapshot().Firms;
            var existing = new HashSet<string>(
                saved.Select(p => p.Id), StringComparer.Ordinal);
            foreach (FirmProfile preset in FirmTemplateCatalog.BuiltIn())
                if (existing.Add(preset.Id))
                    saved.Add(preset);
            // Existing Apex records remain in storage for history, but
            // Apex cannot be selected for new/edited account assignments.
            return saved.Where(p => p != null &&
                !String.Equals(p.Firm, "Apex",
                    StringComparison.OrdinalIgnoreCase)).ToList();
        }

        private void ConfigureFirmChoice(string preferredFirm = "Lucid",
            string preferredTemplateId = null)
        {
            string firm = firmChoice.SelectedItem as string;
            string[] firms = AvailableTemplates()
                .Select(x => x.Firm).Where(x => !String.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.Ordinal).OrderBy(x =>
                    x == "Lucid" ? 0 : 1).ThenBy(x => x).ToArray();
            firmChoice.ItemsSource = firms;
            firmChoice.SelectedItem = firms.Contains(preferredFirm) ?
                preferredFirm : firms.Contains(firm) ? firm : firms.FirstOrDefault();
            UpdateFirmTemplates(preferredTemplateId);
        }

        private void UpdateFirmTemplates(string preferredId = null)
        {
            string firm = firmChoice.SelectedItem as string;
            EngineState snapshot = engine.Snapshot();
            var previous = profileId.SelectedItem as TemplateChoice;
            string keep = preferredId ?? (previous == null ? null : previous.Id);
            var inUse = new HashSet<string>(
                snapshot.Accounts.Select(x => x.ProfileId), StringComparer.Ordinal);
            var choices = AvailableTemplates()
                .Where(p => p.Firm == firm)
                // Keep legacy templates for historical mappings, but do not
                // offer obsolete 50K/150K placeholder entries to new users.
                .Where(p => !p.Id.EndsWith("-UNVERIFIED",
                    StringComparison.Ordinal) || inUse.Contains(p.Id))
                .OrderBy(p => FirmTemplateCatalog.Display(p),
                    StringComparer.OrdinalIgnoreCase)
                .Select(p => new TemplateChoice
                {
                    Id = p.Id,
                    Label = FirmTemplateCatalog.Display(p)
                }).ToList();
            profileId.ItemsSource = choices;
            profileId.SelectedItem = choices.FirstOrDefault(x => x.Id == keep)
                ?? choices.FirstOrDefault(x =>
                    x.Id == "lucid-flex-25k-40-dll-off-v2026-10")
                ?? choices.FirstOrDefault();
            UpdateTemplateSummary();
        }

        private void UpdateTemplateSummary()
        {
            TemplateChoice choice = profileId.SelectedItem as TemplateChoice;
            FirmProfile p = choice == null ? null :
                AvailableTemplates().FirstOrDefault(x => x.Id == choice.Id);
            if (p == null)
            {
                templateSummary.Text = "Select a saved firm template.";
                return;
            }
            string consistency = p.Firm == "Topstep"
                ? "Best day <=55% of target (tracking only)"
                : p.ConsistencyLimit <= 0m ?
                    "None" : (p.ConsistencyLimit * 100m).ToString("0") + "%";
            templateSummary.Text = "Target " +
                p.EvaluationProfitTarget.ToString("C0") + "  •  Loss " +
                p.MaxLoss.ToString("C0") + "  •  " +
                (p.Drawdown == DrawdownKind.IntradayTrailing ?
                    "Intraday DD" : "EOD DD") +
                "  •  " + p.EvaluationMaxMicro +
                " MNQ  •  " + consistency +
                " consistency";
        }

        // Health dot is separately colored; the account name remains
        // readable white against the purple data grid at all times.
        private static void AddHealthAccountColumn(DataGrid table)
        {
            var cell = new DataTemplate();
            var line = new FrameworkElementFactory(typeof(StackPanel));
            line.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
            var dot = new FrameworkElementFactory(typeof(TextBlock));
            dot.SetValue(TextBlock.TextProperty,"●");
            dot.SetValue(TextBlock.FontSizeProperty,19.0);
            dot.SetValue(TextBlock.MarginProperty,new Thickness(4,0,9,0));
            dot.SetBinding(TextBlock.ForegroundProperty,
                new Binding("HealthBrush"));
            dot.SetBinding(FrameworkElement.ToolTipProperty,
                new Binding("HealthReason"));
            line.AppendChild(dot);
            var name = new FrameworkElementFactory(typeof(TextBlock));
            name.SetBinding(TextBlock.TextProperty,new Binding("BrokerAccount"));
            name.SetValue(TextBlock.ForegroundProperty,Brushes.White);
            name.SetValue(TextBlock.VerticalAlignmentProperty,
                VerticalAlignment.Center);
            line.AppendChild(name);
            cell.VisualTree=line;
            table.Columns.Add(new DataGridTemplateColumn {
                Header="Account", CellTemplate=cell,
                SortMemberPath="BrokerAccount",
                Width=new DataGridLength(1.3,DataGridLengthUnitType.Star),
                MinWidth=60
            });
        }

        // Green = routing-ready, amber = still running but attention needed,
        // red = cannot receive a new trade. Limits that are normal under a
        // selected funded plan do not imply a malfunction.
        private static void Health(EngineState state,AccountRecord a,
            FirmProfile p, ObservedAccount broker, bool trading,
            out string level,out string reason,out Brush brush)
        {
            string condition="Ready", detail="Ready for new SIM trade";
            if(a.Status==AccountStatus.Failed ||
                a.Status==AccountStatus.Closed ||
                (p!=null && a.Equity>0 && a.Equity<=a.DrawdownFloor))
            { condition="Blocked";detail="Loss limit or closed account"; }
            else if(a.Status==AccountStatus.PassedReview ||
                a.Status==AccountStatus.PayoutReview)
            { condition="Milestone";detail="SIM milestone reached; review required, no new trades"; }
            else if(a.WithdrawalReviewRequired ||
                a.PostWithdrawalRiskReviewRequired)
            { condition="Blocked";detail="Broker cash changed outside F1. "
                +"Reconcile Withdrawal; account remains paused."; }
            else if(broker==null || !broker.SnapshotRead)
            { condition="Blocked";detail="Broker snapshot unavailable / disconnected"; }
            else if(broker.UnknownOrders!=0)
            { condition="Blocked";detail="Unknown broker order"; }
            else if(p==null)
            { condition="Blocked";detail="Missing firm template"; }
            else if(!broker.CandidateLocalSim)
            { condition="Blocked";detail="Not a supported LOCAL SIM execution account"; }
            else if(!trading)
            { condition="Blocked";detail="Trading is stopped"; }
            else if(!a.LocalSimApproved || !a.ManuallyEnabled ||
                a.Status!=AccountStatus.Active)
            { condition="Blocked";detail="Account paused / not enabled"; }
            else if(!a.BrokerReconciled || !a.BrokerDataAuthoritative ||
                !a.BrokerConnected || !a.PermissionsConfirmed ||
                !a.RuleSettingsConfirmed || !a.TradingHoursConfirmed ||
                !a.NewsPermissionConfirmed ||
                !a.DailyLossLimitSettingConfirmed)
            { condition="Blocked";detail="Broker or rule state not synchronized"; }
            else if(a.LastBrokerUpdateUtc.Kind!=DateTimeKind.Utc ||
                a.LastBrokerUpdateUtc>DateTime.UtcNow.AddSeconds(3) ||
                (DateTime.UtcNow-a.LastBrokerUpdateUtc).TotalSeconds >
                    state.Settings.StaleAfterSeconds)
            { condition="Blocked";detail="Broker snapshot stale"; }
            else if(a.DailyLossLimit>0 && a.DailyPnl<=-a.DailyLossLimit)
            { condition="Blocked";detail="Daily loss limit reached"; }
            else if(a.OpenPositions!=0 || a.WorkingOrders!=0 ||
                broker.Positions!=0 || broker.WorkingOrders!=0)
            { condition="Warning";detail="Existing position/orders being managed; new entries blocked"; }
            else if(a.TodayTradeCount>=state.Settings.TradesPerAccountPerDay)
            { condition="DailyDone";detail="Daily trade cap reached (normal); resets next session"; }
            else if(a.FrozenScalingMicroContracts<=0 ||
                a.BrokerPermittedMicroContracts<=0)
            { condition="Blocked";detail="No available contract allocation"; }
            level=condition;
            reason=detail;
            brush=condition=="Ready" ? Palette("#22C55E") :
                condition=="Warning" ? Palette("#F59E0B") :
                condition=="DailyDone" ? Palette("#94A3B8") :
                condition=="Milestone" ? Palette("#60A5FA") :
                Palette("#EF4444");
        }

        // Lifecycle is separate from broker routing readiness.
        // Passing the cash target alone is NOT passing the evaluation.
        private static void Lifecycle(EngineState state, AccountRecord a,
            FirmProfile p, out string label, out string reason, out Brush color)
        {
            if (a.Status == AccountStatus.Failed)
            {
                label = "●  FAILED";
                reason = "Local SIM drawdown / loss threshold breached. No further trades.";
                color = Palette("#EF4444");
                return;
            }
            if (a.Status == AccountStatus.PassedReview)
            {
                label = "●  PASSED";
                reason = "SIM target, minimum days and consistency verified. "
                    + "Trading paused; real prop-firm approval not implied.";
                color = Palette("#22C55E");
                return;
            }
            if (a.Status == AccountStatus.PayoutReview)
            {
                label = "●  PAYOUT READY";
                reason = "SIM payout review milestone reached; actual payout not confirmed.";
                color = Palette("#22C55E");
                return;
            }
            label = "●  IN PROGRESS";
            color = Palette("#B8C2CC");
            if (a.WithdrawalReviewRequired ||
                a.PostWithdrawalRiskReviewRequired)
            {
                reason = a.WithdrawalReviewNote;
                return;
            }
            if (a.RecoveryPnlUnverified)
            {
                reason = "An operator-verified FLAT recovery lost execution-level "
                    + "P&L. Pass/payout eligibility stays blocked; review is required.";
                return;
            }
            if (p == null)
            {
                reason = "No active firm template.";
                return;
            }
            if (a.Stage == AccountStage.Funded)
            {
                reason = "Funded SIM cycle: " +
                    a.PayoutCycleQualifyingDays + "/" + p.ProfitableDaysForPayout +
                    " qualified days; profit " +
                    a.PayoutCycleProfit.ToString("C0") +
                    ". Payout readiness checked at day close.";
                return;
            }
            decimal profit = AccountRules.EvalProfit(a);
            decimal ratio = AccountRules.ConsistencyRatio(a, true);
            int days = AccountRules.EvaluationDayCount(a, true);
            reason = "SIM profit " + profit.ToString("C0") + "/" +
                p.EvaluationProfitTarget.ToString("C0") +
                " · Days " + days + "/" + p.MinimumTradingDays +
                " · Largest-day share " +
                (ratio == Decimal.MaxValue ? "N/A" : ratio.ToString("P0")) +
                " (max " + p.ConsistencyLimit.ToString("P0") + "). "
                + "Balance over target alone does not count as a pass.";
        }

        private static string AccountDetail(AccountRecord a, FirmProfile p,
            string readiness)
        {
            if (a.Status == AccountStatus.PassedReview)
                return "SIM passed · review";
            if (a.Status == AccountStatus.PayoutReview)
                return "Payout review";
            if (a.Status == AccountStatus.Failed)
                return "Failed · drawdown";
            if (a.WithdrawalReviewRequired)
                return "CASH REVIEW · "+
                    (a.WithdrawalCashAfter-a.WithdrawalCashBefore)
                        .ToString("C0")+" unexplained";
            if (a.PostWithdrawalRiskReviewRequired)
                return "Payout confirmed · drawdown review";
            if (a.RecoveryPnlUnverified)
                return "Flat recovered · P&L unverified";
            if (a.Stage == AccountStage.Evaluation && p != null &&
                AccountRules.EvalProfit(a) >= p.EvaluationProfitTarget)
            {
                int days=AccountRules.EvaluationDayCount(a, true);
                decimal consistency=AccountRules.ConsistencyRatio(a, true);
                if (days < p.MinimumTradingDays)
                    return "Target met · days " + days + "/" + p.MinimumTradingDays;
                if (consistency > p.ConsistencyLimit)
                    return "Target met · consistency " + consistency.ToString("P0") +
                        " > " + p.ConsistencyLimit.ToString("P0");
                return "Target met · review";
            }
            return readiness;
        }

        // Broker cash/equity are fresh observations, but the drawdown floor
        // is the LOCAL SIM template's modeled floor, not firm-confirmed risk.
        // Do not display a reassuring number for disconnected/stale accounts.
        private static string DrawdownLeft(EngineState state, AccountRecord a,
            ObservedAccount broker)
        {
            if (state == null || a == null || broker == null ||
                !a.LocalSimApproved || !a.BrokerConnected ||
                !a.BrokerReconciled || !a.BrokerDataAuthoritative ||
                a.WatchdogIsolated || !broker.SnapshotRead ||
                !broker.CandidateLocalSim || broker.UnknownOrders != 0 ||
                !broker.OrderFeedConnected || !broker.PriceFeedConnected ||
                a.DrawdownFloor <= 0m || broker.Cash <= 0m ||
                broker.NetLiquidation <= 0m ||
                a.LastBrokerUpdateUtc.Kind != DateTimeKind.Utc ||
                a.LastBrokerUpdateUtc > DateTime.UtcNow.AddSeconds(3) ||
                (DateTime.UtcNow-a.LastBrokerUpdateUtc).TotalSeconds >
                    state.Settings.StaleAfterSeconds)
                return "—";
            return Math.Max(0m, Math.Min(broker.Cash,
                broker.NetLiquidation)-a.DrawdownFloor).ToString("C0");
        }

        // Funded payout qualifying days are finalized at session rollover;
        // the current unfinished day never counts prematurely.
        private static string FundedWinningDaysLeft(AccountRecord a,
            FirmProfile profile)
        {
            if (a == null || a.Stage != AccountStage.Funded)
                return "—";
            if (profile == null || profile.ProfitableDaysForPayout < 1)
                return "—";
            return Math.Max(0, profile.ProfitableDaysForPayout -
                a.PayoutCycleQualifyingDays).ToString();
        }

        private static void AddLifecycleColumn(DataGrid table)
        {
            var cell = new DataTemplate();
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding("LifecycleLabel"));
            text.SetBinding(TextBlock.ForegroundProperty,
                new Binding("LifecycleBrush"));
            text.SetBinding(FrameworkElement.ToolTipProperty,
                new Binding("LifecycleReason"));
            text.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            text.SetValue(TextBlock.FontSizeProperty, 12.0);
            text.SetValue(TextBlock.VerticalAlignmentProperty,
                VerticalAlignment.Center);
            cell.VisualTree = text;
            table.Columns.Add(new DataGridTemplateColumn {
                Header="Progress", CellTemplate=cell,
                SortMemberPath="LifecycleLabel",
                Width=new DataGridLength(125),
                MinWidth=105
            });
        }

        private static void AddAccountColumn(DataGrid table, string title,
            string binding, double width, bool initiallyVisible = true)
        {
            string sortPath=binding=="Balance" ? "BalanceSort" :
                binding=="DrawdownLeft" ? "DrawdownLeftSort" :
                binding=="WinningDaysLeft" ? "WinningDaysLeftSort" :
                binding=="BrokerEquity" ? "BrokerEquitySort" :
                binding=="RealizedPnl" ? "RealizedPnlSort" :
                binding=="UnrealizedPnl" ? "UnrealizedPnlSort" :
                binding=="OpenPositions" ? "OpenPositionsSort" :
                binding=="WorkingOrders" ? "WorkingOrdersSort" :
                binding=="Progress" ? "ProgressSort" : binding;
            table.Columns.Add(new DataGridTextColumn
            {
                Header = title,
                Binding = new Binding(binding),
                SortMemberPath=sortPath,
                Width = new DataGridLength(Math.Max(1,width),
                    DataGridLengthUnitType.Star),
                MinWidth = 28,
                Visibility = initiallyVisible
                    ? Visibility.Visible : Visibility.Collapsed
            });
        }

        // Public TradeHopper illustration is a reference for hierarchy only.
        // All numbers and statuses here come from F1's actual SIM state.
        private UIElement BuildDashboard()
        {
            var page = Page();
            var heading = new TextBlock {
                Text = "Dashboard", FontSize = 25, FontWeight = FontWeights.Bold,
                Foreground = Palette("#F4F8FA"), Margin = new Thickness(8, 6, 8, 1)
            };
            page.Children.Add(heading);
            page.Children.Add(Note("Account rotation  /  MNQ  /  live broker execution disabled"));

            var today = new Border {
                Background = Palette("#222A30"),
                BorderBrush = Palette("#39454D"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9), Margin = new Thickness(7, 8, 7, 8),
                Padding = new Thickness(18, 14, 18, 16)
            };
            var todayBody = new StackPanel();
            todayBody.Children.Add(new TextBlock {
                Text = "TODAY  /  VERIFIED SIM P&L",
                FontSize = 11, FontWeight = FontWeights.SemiBold,
                Foreground = Palette("#A4B3BE")
            });
            dashboardPnl.FontSize = 30;
            dashboardPnl.FontWeight = FontWeights.Bold;
            dashboardPnl.Foreground = Palette("#8AD8AB");
            dashboardPnl.Margin = new Thickness(0, 5, 0, 4);
            todayBody.Children.Add(dashboardPnl);
            dashboardPnlBreakdown.FontSize = 12;
            dashboardPnlBreakdown.Foreground = Palette("#B4C3CC");
            dashboardPnlBreakdown.TextWrapping = TextWrapping.Wrap;
            todayBody.Children.Add(dashboardPnlBreakdown);
            today.Child = todayBody;
            page.Children.Add(today);

            var cards = new WrapPanel { Margin = new Thickness(2, 2, 2, 10) };
            foreach (var pair in new[] {
                new { Title = "ACCOUNTS", Value = dashboardSummary },
                new { Title = "ROTATION HEALTH", Value = dashboardHealth },
                new { Title = "EXECUTION", Value = dashboardExecution },
                new { Title = "ACCOUNT MILESTONES", Value = dashboardMilestones }
            })
            {
                var card = new StackPanel {
                    Width = 232, MinHeight = 127, Margin = new Thickness(5),
                    Background = Palette("#252D33")
                };
                card.Children.Add(new TextBlock {
                    Text = pair.Title, FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Palette("#A6B6C1"),
                    Margin = new Thickness(14, 13, 14, 5)
                });
                pair.Value.Margin = new Thickness(14, 4, 14, 10);
                pair.Value.FontSize = 14;
                pair.Value.TextWrapping = TextWrapping.Wrap;
                pair.Value.Foreground = Palette("#F1F6F9");
                card.Children.Add(pair.Value);
                cards.Children.Add(card);
            }
            page.Children.Add(cards);

            page.Children.Add(SectionHeader("Rotation", "Accounts →", 1));
            dashboardRotationGrid.AutoGenerateColumns = false;
            dashboardRotationGrid.IsReadOnly = true;
            dashboardRotationGrid.CanUserAddRows = false;
            AddAccountColumn(dashboardRotationGrid, "Account", "BrokerAccount", 120);
            AddAccountColumn(dashboardRotationGrid, "Status", "HealthLabel", 110);
            AddAccountColumn(dashboardRotationGrid, "Stage", "Stage", 95);
            AddAccountColumn(dashboardRotationGrid, "Balance", "Balance", 125);
            AddAccountColumn(dashboardRotationGrid, "DD left", "DrawdownLeft", 100);
            AddAccountColumn(dashboardRotationGrid, "Trades today", "DailyTrades", 95);
            dashboardRotationGrid.Height = 240;
            dashboardRotationGrid.Margin = new Thickness(7, 0, 7, 12);
            page.Children.Add(dashboardRotationGrid);

            page.Children.Add(SectionHeader("Strategy & risk", "Strategies →", 3));
            dashboardStrategy.Margin = new Thickness(14, 8, 14, 12);
            dashboardStrategy.FontSize = 13;
            dashboardStrategy.TextWrapping = TextWrapping.Wrap;
            dashboardStrategy.Foreground = Palette("#B9D1C5");
            page.Children.Add(dashboardStrategy);

            page.Children.Add(SectionHeader("Recent trades", "Full activity →", 4));
            dashboardTradesGrid.AutoGenerateColumns = false;
            dashboardTradesGrid.IsReadOnly = true;
            dashboardTradesGrid.CanUserAddRows = false;
            AddAccountColumn(dashboardTradesGrid, "Time", "Time", 130);
            AddAccountColumn(dashboardTradesGrid, "Account", "Account", 105);
            AddAccountColumn(dashboardTradesGrid, "Side", "Side", 80);
            AddAccountColumn(dashboardTradesGrid, "MNQ", "Contracts", 75);
            AddAccountColumn(dashboardTradesGrid, "Net P&L", "NetPnl", 105);
            AddAccountColumn(dashboardTradesGrid, "Status", "State", 120);
            dashboardTradesGrid.Height = 205;
            dashboardTradesGrid.Margin = new Thickness(7, 0, 7, 12);
            page.Children.Add(dashboardTradesGrid);
            page.Children.Add(Note("F1 keeps broker reconciliation, daily trade caps, priority rotation, "
                + "dynamic sizing, and fail-closed safety unchanged. "
                + "Dashboard values are internal SIM telemetry, not prop-firm verification."));
            return page;
        }

        private UIElement SectionHeader(string title, string link, int tab)
        {
            var bar = new DockPanel {
                Background = Palette("#242C32"),
                Margin = new Thickness(7, 6, 7, 0),
                LastChildFill = true
            };
            var navigate = ActionButton(link, () => mainTabs.SelectedIndex = tab, false);
            navigate.MinHeight = 29;
            navigate.MinWidth = 100;
            navigate.Padding = new Thickness(8, 3, 8, 3);
            DockPanel.SetDock(navigate, Dock.Right);
            bar.Children.Add(navigate);
            bar.Children.Add(new TextBlock {
                Text = title,
                Foreground = Palette("#F4F8FA"),
                FontWeight = FontWeights.SemiBold,
                FontSize = 15,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 8, 10, 8)
            });
            return bar;
        }

        private UIElement BuildAccounts()
        {
            var panel=Page();
            panel.Children.Add(Note("Managed accounts only. Green: ready  •  "
                +"Orange: managing  •  Grey: daily cap  •  Blue: milestone. "
                +"To register more NinjaTrader accounts, open Add Accounts."));
            var actions=new WrapPanel { Margin=new Thickness(4) };
            actions.Children.Add(ActionButton("Pause",
                ()=>PauseSelected(true),false));
            actions.Children.Add(ActionButton("Resume Selected",
                ApproveSelectedSim,false));
            actions.Children.Add(ActionButton("Reconcile Withdrawal",
                ReconcileSelectedWithdrawal,false));
            actions.Children.Add(ActionButton("Reconcile Adjustment",
                ReconcileSelectedAdjustment,false));
            actions.Children.Add(ActionButton("Review Payout Risk",
                ResolveSelectedPostPayoutRisk,false));
            actions.Children.Add(ActionButton("Promote Passed → Funded SIM",
                PromoteSelectedPassedSim,false));
            actions.Children.Add(ActionButton("Remove Selected",
                ArchiveSelected,true));
            panel.Children.Add(actions);
            panel.Children.Add(Note("Ctrl/Shift+click to select multiple rows "
                +"for removal. To change a template, pause the account, "
                +"then select it in Add Accounts."));
            accountsSummary.Margin=new Thickness(8,6,8,6);
            accountsSummary.TextWrapping=TextWrapping.Wrap;
            panel.Children.Add(accountsSummary);
            accountsGrid.IsReadOnly = true;
            accountsGrid.AutoGenerateColumns = false;
            accountsGrid.CanUserAddRows = false;
            accountsGrid.CanUserDeleteRows = false;
            accountsGrid.SelectionMode = DataGridSelectionMode.Extended;
            accountsGrid.SelectionUnit = DataGridSelectionUnit.FullRow;
            accountsGrid.MinHeight = 245;
            accountsGrid.CanUserReorderColumns = true;
            AddHealthAccountColumn(accountsGrid);
            AddAccountColumn(accountsGrid, "Template", "Template", 185);
            AddAccountColumn(accountsGrid, "Stage", "Stage", 92);
            AddAccountColumn(accountsGrid, "Status", "Status", 90);
            AddLifecycleColumn(accountsGrid);
            AddAccountColumn(accountsGrid, "Balance", "Balance", 135);
            AddAccountColumn(accountsGrid, "DD left", "DrawdownLeft", 96);
            AddAccountColumn(accountsGrid, "Win days left", "WinningDaysLeft", 108);
            AddAccountColumn(accountsGrid, "Trades today", "DailyTrades", 95);
            AddAccountColumn(accountsGrid, "Positions", "OpenPositions", 86);
            AddAccountColumn(accountsGrid, "Orders", "WorkingOrders", 76);
            AddAccountColumn(accountsGrid,"Details","Detail",165);
            // Useful optional NT8/account metrics; hidden by default to
            // preserve the compact Accounts table without horizontal scroll.
            AddAccountColumn(accountsGrid,"Firm","Firm",100,false);
            AddAccountColumn(accountsGrid,"Size","Size",70,false);
            AddAccountColumn(accountsGrid,"Equity (NT8)","BrokerEquity",130,false);
            AddAccountColumn(accountsGrid,"Realized P/L","RealizedPnl",120,false);
            AddAccountColumn(accountsGrid,"Unrealized P/L","UnrealizedPnl",130,false);
            AddAccountColumn(accountsGrid,"Eval progress","Progress",110,false);
            AddAccountColumn(accountsGrid,"Connection","Connection",135,false);
            panel.Children.Add(accountsGrid);


            return panel;
        }

        private static void AddAvailableColumn(DataGrid grid,string heading,
            string binding,double width)
        {
            string sortPath=binding=="CashLabel" ? "CashSort" :
                binding=="EquityLabel" ? "EquitySort" :
                binding=="PositionLabel" ? "PositionSort" :
                binding=="OrderLabel" ? "OrderSort" : binding;
            grid.Columns.Add(new DataGridTextColumn {
                Header=heading, Binding=new Binding(binding),
                SortMemberPath=sortPath,
                Width=new DataGridLength(width), MinWidth=55
            });
        }

        private static void AddAvailableStatusColumn(DataGrid grid)
        {
            var cell=new DataTemplate();
            var label=new FrameworkElementFactory(typeof(TextBlock));
            label.SetBinding(TextBlock.TextProperty,new Binding("StatusLabel"));
            label.SetBinding(TextBlock.ForegroundProperty,
                new Binding("StatusBrush"));
            label.SetValue(TextBlock.FontWeightProperty,FontWeights.SemiBold);
            label.SetValue(TextBlock.VerticalAlignmentProperty,
                VerticalAlignment.Center);
            cell.VisualTree=label;
            grid.Columns.Add(new DataGridTemplateColumn {
                Header="F1 Status",CellTemplate=cell,
                SortMemberPath="StatusLabel",
                Width=new DataGridLength(142),MinWidth=100
            });
        }

        private UIElement BuildAvailableAccounts()
        {
            var panel=Page();
            panel.Children.Add(new TextBlock {
                Text="NINJATRADER ACCOUNT DIRECTORY",
                Foreground=Palette("#F6F8FA"),
                FontSize=18, FontWeight=FontWeights.SemiBold,
                Margin=new Thickness(8,8,8,3)
            });
            panel.Children.Add(Note("Search and select any number of NinjaTrader "
                +"accounts to add. Added status, lifecycle, connection, broker "
                +"positions and orders refresh automatically."));
            var templateTools=new WrapPanel { Margin=new Thickness(4) };
            firmChoice.Width=160;
            firmChoice.Margin=new Thickness(4);
            Add(templateTools,"Firm",firmChoice);
            profileId.Width=335;
            profileId.Margin=new Thickness(4);
            profileId.DisplayMemberPath="Label";
            Add(templateTools,"Saved template",profileId);
            accountStage.Width=125;
            accountStage.Margin=new Thickness(4);
            accountStage.ItemsSource=new[]{"Evaluation","Funded"};
            accountStage.SelectedIndex=0;
            Add(templateTools,"Stage",accountStage);
            panel.Children.Add(templateTools);
            templateSummary.Margin=new Thickness(8,3,8,8);
            templateSummary.TextWrapping=TextWrapping.Wrap;
            templateSummary.Foreground=Palette("#D3D6DA");
            templateSummary.FontSize=13;
            panel.Children.Add(templateSummary);

            var tools=new WrapPanel { Margin=new Thickness(5,3,5,5) };
            Add(tools,"Search",availableSearch);
            availableConnectionChoice.Width = 205;
            availableConnectionChoice.Margin = new Thickness(4);
            availableConnectionChoice.ToolTip = "Only NinjaTrader-listed accounts; no additional login required.";
            StyleCombo(availableConnectionChoice);
            availableConnectionChoice.SelectionChanged += (sender,args) =>
                RefreshAvailableAccounts();
            Add(tools,"Connection",availableConnectionChoice);
            availableSearch.ToolTip="Filter by account, broker connection, "
                +"added status, firm or lifecycle.";
            availableSearch.TextChanged+=(sender,args)=>
                RefreshAvailableAccounts();
            availableUnaddedOnly.Content="Not added only";
            availableUnaddedOnly.IsChecked=false;
            availableUnaddedOnly.Foreground=Palette("#E2E8F0");
            availableUnaddedOnly.VerticalAlignment=VerticalAlignment.Center;
            availableUnaddedOnly.Margin=new Thickness(12,3,12,3);
            availableUnaddedOnly.Checked+=(sender,args)=>
                RefreshAvailableAccounts();
            availableUnaddedOnly.Unchecked+=(sender,args)=>
                RefreshAvailableAccounts();
            tools.Children.Add(availableUnaddedOnly);
            tools.Children.Add(ActionButton("Refresh list",
                RefreshAvailableAccounts,false));
            panel.Children.Add(tools);
            var actions=new WrapPanel { Margin=new Thickness(4) };
            actions.Children.Add(ActionButton("Select untracked (view)", 
                SelectUntrackedAccounts,false));
            actions.Children.Add(ActionButton("Add Selected (Disabled)",
                RegisterDisabledAccounts,false));
            actions.Children.Add(ActionButton("Apply Template",
                ApplySelectedTemplateToPaused,false));
            panel.Children.Add(actions);
            panel.Children.Add(Note("Choose connection or All connections, select rows, then bulk assign firm, plan and stage. New accounts stay DISABLED. "
// old text preserved below
                +"Ctrl/Shift+click for bulk adding. "
                +"For Apply Template, select one PAUSED existing account "
                +"and choose its new template above. "
                +"Green/blue status identifies managed and completed accounts. "
                +"External accounts can be tracked, but only verified LOCAL SIM "
                +"accounts can be approved for automated trading."));
            availableSummary.Foreground=Palette("#CBD5E1");
            availableSummary.FontSize=12;
            availableSummary.Margin=new Thickness(8,3,8,6);
            availableSummary.TextWrapping=TextWrapping.Wrap;
            panel.Children.Add(availableSummary);

            availableAccountsGrid.IsReadOnly=true;
            availableAccountsGrid.AutoGenerateColumns=false;
            availableAccountsGrid.CanUserAddRows=false;
            availableAccountsGrid.CanUserDeleteRows=false;
            availableAccountsGrid.SelectionMode=DataGridSelectionMode.Extended;
            availableAccountsGrid.SelectionUnit=DataGridSelectionUnit.FullRow;
            availableAccountsGrid.Height=405;
            availableAccountsGrid.MinHeight=280;
            availableAccountsGrid.Margin=new Thickness(6,0,6,10);
            availableAccountsGrid.CanUserSortColumns=true;
            // Fixed height is essential: nested tab ScrollViewer otherwise
            // expands the entire grid, preventing account-list scrolling.
            AddAvailableColumn(availableAccountsGrid,
                "Connection group","ConnectionGroup",160);
            AddAvailableColumn(availableAccountsGrid,
                "NT8 Account","AccountName",175);
            AddAvailableColumn(availableAccountsGrid,
                "Added?","AddedLabel",100);
            AddAvailableStatusColumn(availableAccountsGrid);
            AddAvailableColumn(availableAccountsGrid,
                "Stage","StageLabel",100);
            AddAvailableColumn(availableAccountsGrid,
                "Firm / Template","TemplateLabel",235);
            AddAvailableColumn(availableAccountsGrid,
                "Connection","ConnectionLabel",140);
            AddAvailableColumn(availableAccountsGrid,
                "Provider","ProviderLabel",110);
            AddAvailableColumn(availableAccountsGrid,
                "NT8 observation","ObservationLabel",190);
            AddAvailableColumn(availableAccountsGrid,
                "Cash","CashLabel",100);
            AddAvailableColumn(availableAccountsGrid,
                "Equity","EquityLabel",100);
            AddAvailableColumn(availableAccountsGrid,
                "Positions","PositionLabel",82);
            AddAvailableColumn(availableAccountsGrid,
                "Orders","OrderLabel",75);
            AddAvailableColumn(availableAccountsGrid,
                "Details / Next step","Detail",350);
            panel.Children.Add(availableAccountsGrid);
            panel.Children.Add(Note("This tab lists current NT8 accounts and "
                +"any tracked account currently missing from NT8. Removing an "
                +"account from F1 Manager does not delete it in NinjaTrader."));
            firmChoice.SelectionChanged+=(sender,args)=>
                UpdateFirmTemplates();
            profileId.SelectionChanged+=(sender,args)=>
                UpdateTemplateSummary();
            ConfigureFirmChoice();
            return panel;
        }

        private UIElement BuildRotation()
        {
            var panel = Page();
            panel.Children.Add(Note("Strategy and contract are managed automatically."));
            var controls = new WrapPanel { Margin = new Thickness(4) };
            managedStrategyChoice.Width = 265;
            managedStrategyChoice.Margin = new Thickness(4);
            managedStrategyChoice.ItemsSource =
                new[] { "MNQ Four-Model  /  1-minute" };
            managedStrategyChoice.SelectedIndex = 0;
            Add(controls, "Strategy", managedStrategyChoice);
            managedContractLabel.FontWeight = FontWeights.SemiBold;
            managedContractLabel.FontSize = 14;
            managedContractLabel.Foreground = Palette("#D1D5DA");
            managedContractLabel.VerticalAlignment = VerticalAlignment.Center;
            managedContractLabel.Margin = new Thickness(10, 4, 10, 4);
            controls.Children.Add(managedContractLabel);
            panel.Children.Add(controls);
            managedSourceStatus.Margin = new Thickness(12, 10, 12, 6);
            managedSourceStatus.FontSize = 14;
            managedSourceStatus.Foreground = Palette("#E3E5E8");
            managedSourceStatus.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(managedSourceStatus);
            panel.Children.Add(Note("Start Trading above to run. Stop Trading "
                + "blocks new entries; active brackets stay protected."));
            return panel;
        }

        private static string RoiPercent(decimal? ratio)
        {
            return ratio.HasValue ? ratio.Value.ToString("P1") : "—";
        }

        private static string RoiFactor(decimal? factor)
        {
            return factor.HasValue ? factor.Value.ToString("0.00") : "—";
        }

        private UIElement BuildRoiTracker()
        {
            var panel=Page();
            panel.Children.Add(new TextBlock {
                Text="F1  /  ROI & PERFORMANCE",
                FontSize=21, FontWeight=FontWeights.SemiBold,
                Foreground=Palette("#F6F8FA"),
                Margin=new Thickness(10,10,10,5)
            });
            panel.Children.Add(Note("Auto-updated from saved F1 SIM accounts, "
                +"verified trades and reviewed SIM payout records. "
                +"No manual entry, trade imports or extra software."));

            var cards=new UniformGrid {
                Columns=4,Margin=new Thickness(3,6,3,10)
            };
            string[] headings = {
                "TOTAL EVALS", "EVALS PASSED", "PAYOUTS RECORDED",
                "PAYOUT CASH (SIM)", "EVAL SPEND (EST.)",
                "MODEL NET ROI", "MODEL NET $", "PROP FIRMS",
                "PASS RATE", "PAYOUT RATE", "EVAL → PAYOUT",
                "FUNDED", "STRATEGY PF (VERIFIED)",
                "TOTAL TRADES", "WIN RATE (VERIFIED)", "WINS / LOSSES"
            };
            for(int i=0;i<headings.Length;i++)
            {
                var column=new StackPanel();
                column.Children.Add(new TextBlock {
                    Text=headings[i], FontSize=10.5,
                    Foreground=Palette("#BAC3CE"),
                    FontWeight=FontWeights.SemiBold,
                    TextWrapping=TextWrapping.Wrap
                });
                var metric=new TextBlock {
                    Text="—",FontSize=23,
                    Foreground=Palette("#F7F9FC"),
                    FontWeight=FontWeights.SemiBold,
                    Margin=new Thickness(0,9,0,0),
                    TextWrapping=TextWrapping.Wrap
                };
                roiValues[i]=metric;
                column.Children.Add(metric);
                cards.Children.Add(new Border {
                    Background=Palette(i%2==0?"#242930":"#2A2F36"),
                    BorderBrush=Palette("#3B434C"),
                    BorderThickness=new Thickness(1),
                    CornerRadius=new CornerRadius(10),
                    Padding=new Thickness(13),
                    Margin=new Thickness(4),
                    MinHeight=92,
                    Child=column
                });
            }
            panel.Children.Add(cards);

            panel.Children.Add(new TextBlock {
                Text="CONVERSION EQUATION",
                FontSize=11,FontWeight=FontWeights.SemiBold,
                Foreground=Palette("#B4BFCB"),
                Margin=new Thickness(12,6,12,2)
            });
            roiFormula.FontSize=20;
            roiFormula.FontWeight=FontWeights.SemiBold;
            roiFormula.Foreground=Palette("#F2F5F8");
            roiFormula.TextWrapping=TextWrapping.Wrap;
            roiFormula.Margin=new Thickness(12,4,12,8);
            panel.Children.Add(roiFormula);

            panel.Children.Add(new TextBlock {
                Text="MONTHLY  /  LAST 12 MONTHS (ET)",
                FontSize=16, FontWeight=FontWeights.SemiBold,
                Foreground=Palette("#F2F5F8"),
                Margin=new Thickness(12,12,12,4)
            });
            panel.Children.Add(Note("Only events with recorded dates are "
                +"placed into a month. Trades = verified closed SIM trades; "
                +"monthly PF needs at least one verified loss."));
            roiMonthlyGrid.IsReadOnly=true;
            roiMonthlyGrid.AutoGenerateColumns=false;
            roiMonthlyGrid.CanUserAddRows=false;
            roiMonthlyGrid.CanUserDeleteRows=false;
            roiMonthlyGrid.MinHeight=290;
            roiMonthlyGrid.Margin=new Thickness(5,5,5,10);
            AddAccountColumn(roiMonthlyGrid,"Month","Month",115);
            AddAccountColumn(roiMonthlyGrid,"Evals","Evaluations",62);
            AddAccountColumn(roiMonthlyGrid,"Passed","Passed",62);
            AddAccountColumn(roiMonthlyGrid,"Paid","Payouts",58);
            AddAccountColumn(roiMonthlyGrid,"Eval $","Spend",95);
            AddAccountColumn(roiMonthlyGrid,"Payout $","PayoutNet",104);
            AddAccountColumn(roiMonthlyGrid,"Net $","Net",102);
            AddAccountColumn(roiMonthlyGrid,"Trades","Trades",65);
            AddAccountColumn(roiMonthlyGrid,"Win %","WinRate",68);
            AddAccountColumn(roiMonthlyGrid,"PF","ProfitFactor",52);
            panel.Children.Add(roiMonthlyGrid);
            roiBreakdown.Foreground=Palette("#B9C4D1");
            roiBreakdown.FontSize=12;
            roiBreakdown.TextWrapping=TextWrapping.Wrap;
            roiBreakdown.Margin=new Thickness(12,4,12,12);
            panel.Children.Add(roiBreakdown);
            panel.Children.Add(Note("SIM-ONLY ACCOUNTING  /  One evaluation fee "
                +"per newly tracked evaluation is estimated using the saved "
                +"SIM fee. Payout figures reflect reviewed SIM payout events, "
                +"NOT verified bank receipts. PF and win rate use only "
                +"broker-verified trades; old unknown exits are excluded."));
            return panel;
        }

        public sealed class MonthlyRoiRow
        {
            public string Month { get; set; }
            public int Evaluations { get; set; }
            public int Passed { get; set; }
            public int Payouts { get; set; }
            public string Spend { get; set; }
            public string PayoutNet { get; set; }
            public string Net { get; set; }
            public int Trades { get; set; }
            public string WinRate { get; set; }
            public string ProfitFactor { get; set; }
        }

        private UIElement BuildActivity()
        {
            var panel = Page();
            rotationSummary.Margin = new Thickness(10, 8, 10, 10);
            rotationSummary.Foreground = Palette("#F8FAFC");
            rotationSummary.FontSize = 14;
            rotationSummary.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(rotationSummary);
            panel.Children.Add(Note("Trades"));
            reservationsGrid.AutoGenerateColumns = false;
            reservationsGrid.IsReadOnly = true;
            AddAccountColumn(reservationsGrid, "Time", "Time", 125);
            AddAccountColumn(reservationsGrid, "SIM", "Account", 110);
            AddAccountColumn(reservationsGrid, "Side", "Side", 75);
            AddAccountColumn(reservationsGrid, "Qty", "Contracts", 60);
            AddAccountColumn(reservationsGrid, "Risk $", "CashRisk", 90);
            AddAccountColumn(reservationsGrid, "P&L", "NetPnl", 90);
            AddAccountColumn(reservationsGrid, "Status", "State", 125);
            AddAccountColumn(reservationsGrid, "Note", "Note", 350);
            reservationsGrid.MinHeight = 215;
            reservationsGrid.MaxHeight = 320;
            panel.Children.Add(reservationsGrid);
            panel.Children.Add(Note("Signals"));
            signalAuditGrid.AutoGenerateColumns = false;
            signalAuditGrid.IsReadOnly = true;
            AddAccountColumn(signalAuditGrid, "UTC", "Utc", 170);
            AddAccountColumn(signalAuditGrid, "Model", "Source", 170);
            AddAccountColumn(signalAuditGrid, "MNQ", "Instrument", 110);
            AddAccountColumn(signalAuditGrid, "Side", "Direction", 75);
            AddAccountColumn(signalAuditGrid, "Stop", "StopPts", 70);
            AddAccountColumn(signalAuditGrid, "Target", "TargetPts", 80);
            AddAccountColumn(signalAuditGrid, "Outcome", "Result", 370);
            signalAuditGrid.MinHeight = 300;
            signalAuditGrid.MaxHeight = 460;
            panel.Children.Add(signalAuditGrid);
            return panel;
        }

        private void StartManagedOperation()
        {
            if (managedSignals == null || simExecutor == null)
                throw new InvalidOperationException(
                    "Manager signal source or SIM executor unavailable.");
            if (managedStrategyChoice.SelectedIndex != 0)
                throw new InvalidOperationException("Choose a supported strategy.");
            if (managedSignals.Running && simExecutor.Armed)
            {
                if (PropRotationManagerAddOn.SharedWatchdog != null)
                    PropRotationManagerAddOn.SharedWatchdog.Enable();
                Refresh();
                return;
            }

            if (simExecutor.ActiveSessions > 0)
            {
                EngineState paused = engine.Snapshot();
                string cause = paused.GlobalKill
                    ? (String.IsNullOrWhiteSpace(paused.LastStopReason)
                        ? "A broker/order safety stop was engaged."
                        : paused.LastStopReason)
                    : "Entry routing is paused while this trade is monitored.";
                ShowRefusal(
                    "Monitoring " + simExecutor.ActiveSessions +
                    " open SIM position(s); entry rearming is blocked. " +
                    "Current state: " + cause);
                Refresh();
                return;
            }
            int unresolved=simExecutor.UnresolvedReservationCount;
            if(unresolved>0)
            {
                // A NORMAL NT8 shutdown requests Flatten(), but callbacks may
                // be lost as NinjaTrader exits. The user must explicitly
                // authorize any same-day broker-flat recovery. No silent
                // resetting of open positions or protective orders.
                string message = unresolved + " saved SIM trade(s) remain "
                    + "unresolved after restart. Recovery will ONLY succeed "
                    + "if every affected LOCAL SIM is connected and the fresh "
                    + "NinjaTrader snapshot shows ZERO positions and ZERO "
                    + "working or unknown orders.\n\n"
                    + "No trade P&L, pass, payout or completed day will be "
                    + "invented. Same-day recovered accounts stay paused "
                    + "and keep their daily trade slots used.\n\n"
                    + "Inspect Accounts / Positions / Orders first. "
                    + "Approve verified-FLAT recovery now?";
                if (MessageBox.Show(message,
                    "F1 Manager — broker-flat recovery review",
                    MessageBoxButton.YesNo,MessageBoxImage.Warning)
                    != MessageBoxResult.Yes)
                    return;
                // The executor and engine repeat EVERY check atomically;
                // a stale/unsafe account leaves reservations and STOP intact.
                simExecutor.RecoverReviewedFlatSim();
            }
            try
            {
                // Start is the single daily operator action. A STOP must
                // clear before arming, but the actual SIM eligibility,
                // unknown-exposure and broker checks remain unchanged.
                if (engine.Snapshot().GlobalKill)
                    simExecutor.ResetStop();
                if (!simExecutor.Armed)
                    simExecutor.Arm();
                if (!managedSignals.Running)
                    managedSignals.Start(PropRotationManagedSignalHost.FourModelId);
                if (PropRotationManagerAddOn.SharedWatchdog != null)
                    PropRotationManagerAddOn.SharedWatchdog.Enable();
            }
            catch
            {
                if (managedSignals != null) managedSignals.Stop();
                if (simExecutor != null) simExecutor.SuspendNew("manual Start failed");
                throw;
            }
            ClearActionNotice();
            Refresh();
        }

        private void StopManagedOperation()
        {
            // Stop routing FIRST, even if persisting watchdog UI state fails.
            try { if (simExecutor != null) simExecutor.StopNew(); }
            finally
            {
                if (managedSignals != null) managedSignals.Stop();
                if (PropRotationManagerAddOn.SharedWatchdog != null)
                    PropRotationManagerAddOn.SharedWatchdog.Disable();
            }
            ClearActionNotice();
            Refresh();
        }

        private void LoadRiskSize()
        {
            SizeChoice choice = riskSizeChoice.SelectedItem as SizeChoice;
            if (choice == null) return;
            int size = choice.Value;
            RiskBands r = engine.Snapshot().Bands
                .FirstOrDefault(x => x.AccountSize == size);
            if (r == null)
            {
                riskSummary.Text = "No risk configuration for $" +
                    size.ToString("N0") + ". Configure values before routing.";
                return;
            }
            normalMinimum.Text = r.NormalMinimum.ToString(CultureInfo.InvariantCulture);
            recoveryMinimum.Text = r.RecoveryMinimum.ToString(CultureInfo.InvariantCulture);
            evalMaximum.Text = r.EvaluationMax.ToString(CultureInfo.InvariantCulture);
            fundedMaximum.Text = r.FundedMax.ToString(CultureInfo.InvariantCulture);
            safetyReserve.Text = r.SafetyReserve.ToString(CultureInfo.InvariantCulture);
            riskSummary.Text = "Eval up to $" + r.EvaluationMax
                + "  •  Funded up to $" + r.FundedMax
                + "  •  Recovery min $" + r.RecoveryMinimum
                + "  •  Reserve $" + r.SafetyReserve;
        }

        private UIElement BuildRisk()
        {
            var panel = Page();
            panel.Children.Add(Note("F1 sizes trades automatically. Select the account size."));
            EngineState snap=engine.Snapshot();
            evalRisk.Text=snap.Settings.EvaluationRiskFraction.ToString(CultureInfo.InvariantCulture);
            fundedRisk.Text=snap.Settings.FundedRiskFraction.ToString(CultureInfo.InvariantCulture);
            tradesDaily.Text=snap.Settings.TradesPerAccountPerDay.ToString();

            var picker = new WrapPanel { Margin = new Thickness(4, 10, 4, 10) };
            riskSizeChoice.Width=185;
            StyleCombo(riskSizeChoice);
            var sizes = snap.Bands.Select(x => x.AccountSize)
                .Concat(snap.Firms.Select(x => x.AccountSize))
                .Where(x => x > 0).Distinct().OrderBy(x => x).ToArray();
            var options = sizes.Select(x => new SizeChoice
            {
                Value=x,
                Label="$"+(x % 1000 == 0
                    ? (x/1000).ToString()+"K"
                    : x.ToString("N0"))
            }).ToList();
            riskSizeChoice.ItemsSource=options;
            riskSizeChoice.SelectedItem=options.FirstOrDefault(x=>x.Value==25000)
                ?? options.FirstOrDefault();
            Add(picker,"Account size",riskSizeChoice);
            panel.Children.Add(picker);

            riskSummary.Margin = new Thickness(10, 6, 8, 12);
            riskSummary.FontSize = 14;
            riskSummary.Foreground = Palette("#D3D6DA");
            riskSummary.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(riskSummary);
            var editor = new Expander
            {
                Header = "Edit limits",
                Foreground = Palette("#D3D6DA"),
                Margin = new Thickness(9, 8, 8, 6),
                IsExpanded = false
            };
            var editFields = Page();
            var limits = new WrapPanel { Margin = new Thickness(2, 3, 2, 8) };
            Add(limits, "Normal min $", normalMinimum);
            Add(limits, "Recovery min $", recoveryMinimum);
            Add(limits, "Eval max $", evalMaximum);
            Add(limits, "Funded max $", fundedMaximum);
            Add(limits, "Reserve $", safetyReserve);
            editFields.Children.Add(limits);
            editFields.Children.Add(ActionButton("Save Limits", SaveRisk, false));
            editor.Content=editFields;
            panel.Children.Add(editor);

            var advanced = new Expander
            {
                Header = "Advanced risk rules",
                Margin = new Thickness(9, 18, 8, 6),
                Foreground = Palette("#CBD5E1"),
                IsExpanded = false
            };
            var shared = new WrapPanel { Margin = new Thickness(4, 10, 4, 10) };
            Add(shared,"Eval DD fraction",evalRisk);
            Add(shared,"Funded DD fraction",fundedRisk);
            Add(shared,"Trades per account/day",tradesDaily);
            advanced.Content=shared;
            panel.Children.Add(advanced);
            panel.Children.Add(Note("SIM research only. Firm loss and contract limits take priority."));
            riskSizeChoice.SelectionChanged += (sender,args) => LoadRiskSize();
            LoadRiskSize();
            return panel;
        }

                private void RefreshEditableTemplates(string preferredId = null)
        {
            TemplateChoice previous=editTemplateChoice.SelectedItem as TemplateChoice;
            string keep=preferredId ?? (previous==null ? null : previous.Id);
            var choices=AvailableTemplates()
                .OrderBy(x=>x.Firm,StringComparer.OrdinalIgnoreCase)
                .ThenBy(x=>FirmTemplateCatalog.Display(x),
                    StringComparer.OrdinalIgnoreCase)
                .Select(x=>new TemplateChoice { Id=x.Id,
                    Label=x.Firm+"  /  "+FirmTemplateCatalog.Display(x) })
                .ToArray();
            editTemplateChoice.ItemsSource=choices;
            editTemplateChoice.SelectedItem=
                choices.FirstOrDefault(x=>x.Id==keep) ??
                choices.FirstOrDefault();
        }

        private void LoadEditableTemplate()
        {
            TemplateChoice choice=editTemplateChoice.SelectedItem as TemplateChoice;
            FirmProfile p=choice==null ? null :
                AvailableTemplates().FirstOrDefault(x=>x.Id==choice.Id);
            if(p==null) return;
            // Edit a COPY, never mutate the persistent source profile.
            editTemplateLabel.Text=FirmTemplateCatalog.Display(p)+" - Edited";
            editTemplateFirm.Text=p.Firm;
            editTemplateSize.Text=p.AccountSize.ToString();
            editTemplateLoss.Text=p.MaxLoss.ToString(CultureInfo.InvariantCulture);
            editTemplateTarget.Text=p.EvaluationProfitTarget.ToString(
                CultureInfo.InvariantCulture);
            editTemplateEvalMicro.Text=p.EvaluationMaxMicro.ToString();
            editTemplateFundedMicro.Text=p.FundedStartingMicro.ToString();
            editTemplateHigherMicro.Text=p.FundedHigherMicro.ToString();
            editTemplateScaleProfit.Text=p.FundedIncreaseProfit.ToString(
                CultureInfo.InvariantCulture);
            editScalingTiers.Text = p.FundedScalingTiers==null
                ? "" : String.Join(", ",
                    p.FundedScalingTiers.Select(t =>
                        t.ProfitThreshold.ToString(CultureInfo.InvariantCulture)
                        +":"+t.MaxMicro).ToArray());
            editTemplateDays.Text=p.MinimumTradingDays.ToString();
            editTemplateConsistency.Text=(p.ConsistencyLimit*100m).ToString(
                CultureInfo.InvariantCulture);
            editTemplateAccounts.Text=p.MaxFirmAccounts.ToString();
            editTemplateFundedAccounts.Text=p.MaxFundedAccounts.ToString();
            editTemplatePayoutDays.Text=p.ProfitableDaysForPayout.ToString();
            editTemplateQualifyingDay.Text=p.QualifyingDayProfit.ToString(
                CultureInfo.InvariantCulture);
            editTemplateMinPayout.Text=p.MinimumPayout.ToString(
                CultureInfo.InvariantCulture);
            editTemplateMaxPayout.Text=p.MaximumPayout.ToString(
                CultureInfo.InvariantCulture);
            editTemplatePayoutFraction.Text=p.PayoutFraction.ToString(
                CultureInfo.InvariantCulture);
            editTemplateSplit.Text=p.TraderSplit.ToString(
                CultureInfo.InvariantCulture);
            editTemplateLockedFloor.Text=p.LockedFloorOffset.ToString(
                CultureInfo.InvariantCulture);
            editTemplateDrawdown.SelectedIndex=
                p.Drawdown==DrawdownKind.IntradayTrailing ? 1 : 0;
            RuleReviewEvidence evidence = p.RuleReview ??
                new RuleReviewEvidence();
            reviewSource.Text = String.IsNullOrWhiteSpace(evidence.SourceUrl)
                ? p.OfficialRulesUrl : evidence.SourceUrl;
            reviewVersion.Text = evidence.SourceVersion;
            reviewNotes.Text = evidence.ReviewNotes;
            bool[] checks = {
                evidence.TargetsConsistency, evidence.DrawdownAndFloor,
                evidence.DailyLossAndReset, evidence.ContractScaling,
                evidence.TradingHoursNews, evidence.PayoutRules,
                evidence.AutomationAndRotation, evidence.AccountProvider
            };
            for(int x=0;x<reviewChecks.Length;x++)
                reviewChecks[x].IsChecked = checks[x];
            editTemplateStatus.Text="Original unchanged. Saved templates can be used immediately.";
        }

        private void SaveEditedTemplate()
        {
            TemplateChoice choice=editTemplateChoice.SelectedItem as TemplateChoice;
            FirmProfile original=choice==null ? null :
                AvailableTemplates().FirstOrDefault(x=>x.Id==choice.Id);
            if(original==null)throw new InvalidOperationException(
                "Select a template to edit");
            var state=new EngineState();
            state.Firms.Add(original);
            FirmProfile copy=StateCodec.Copy(state).Firms.Single();
            copy.Id="USER-EDIT-"+Guid.NewGuid().ToString("N");
            copy.Version="USER-EDITED-REFERENCE";
            copy.TemplateLabel=(editTemplateLabel.Text??"").Trim();
            copy.Firm=(editTemplateFirm.Text??"").Trim();
            copy.AccountSize=IntInput(editTemplateSize);
            copy.MaxLoss=DecimalInput(editTemplateLoss);
            copy.EvaluationProfitTarget=DecimalInput(editTemplateTarget);
            copy.EvaluationMaxMicro=IntInput(editTemplateEvalMicro);
            copy.FundedStartingMicro=IntInput(editTemplateFundedMicro);
            copy.FundedHigherMicro=IntInput(editTemplateHigherMicro);
            copy.FundedIncreaseProfit=DecimalInput(editTemplateScaleProfit);
            copy.FundedScalingTiers=new List<FundedScalingTier>();
            if(!String.IsNullOrWhiteSpace(editScalingTiers.Text))
            {
                foreach(string section in editScalingTiers.Text.Split(','))
                {
                    string[] pair=section.Trim().Split(':');
                    decimal profit;
                    int micros;
                    if(pair.Length!=2 ||
                        !Decimal.TryParse(pair[0],NumberStyles.Number,
                            CultureInfo.InvariantCulture,out profit) ||
                        !Int32.TryParse(pair[1],NumberStyles.Integer,
                            CultureInfo.InvariantCulture,out micros) ||
                        profit<0m || micros<=0 || micros>1000)
                        throw new InvalidOperationException(
                            "Use tiers like 0:20, 1000:30, 2000:40");
                    copy.FundedScalingTiers.Add(new FundedScalingTier {
                        ProfitThreshold=profit,MaxMicro=micros
                    });
                }
                var tiers=copy.FundedScalingTiers
                    .OrderBy(t=>t.ProfitThreshold).ToArray();
                if(tiers[0].ProfitThreshold!=0m ||
                    tiers.Select(t=>t.ProfitThreshold).Distinct().Count()!=tiers.Length ||
                    tiers.Zip(tiers.Skip(1),(a,b)=>b.MaxMicro>=a.MaxMicro)
                        .Any(ok=>!ok) ||
                    tiers.Any(t=>t.MaxMicro>copy.EvaluationMaxMicro))
                    throw new InvalidOperationException(
                        "Scaling tiers must start at 0 and increase "
                        +"with unique thresholds below contract max");
            }
            copy.MinimumTradingDays=IntInput(editTemplateDays);
            copy.ConsistencyLimit=DecimalInput(editTemplateConsistency)/100m;
            copy.MaxFirmAccounts=IntInput(editTemplateAccounts);
            copy.MaxFundedAccounts=IntInput(editTemplateFundedAccounts);
            copy.ProfitableDaysForPayout=IntInput(editTemplatePayoutDays);
            copy.QualifyingDayProfit=DecimalInput(editTemplateQualifyingDay);
            copy.MinimumPayout=DecimalInput(editTemplateMinPayout);
            copy.MaximumPayout=DecimalInput(editTemplateMaxPayout);
            copy.PayoutFraction=DecimalInput(editTemplatePayoutFraction);
            copy.TraderSplit=DecimalInput(editTemplateSplit);
            copy.LockedFloorOffset=DecimalInput(editTemplateLockedFloor);
            copy.Drawdown=editTemplateDrawdown.SelectedIndex==1
                ? DrawdownKind.IntradayTrailing
                : DrawdownKind.EndOfDayTrailing;
            if(String.Equals(copy.Firm,"Apex",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Apex is not supported.");
            if(copy.Firm.Length<2 || copy.Firm.Length>80 ||
                copy.TemplateLabel.Length<3 ||
                copy.AccountSize<1000 || copy.AccountSize>10000000 ||
                copy.MaxLoss<=0 || copy.MaxLoss>=copy.AccountSize ||
                copy.EvaluationProfitTarget<=0 ||
                copy.EvaluationMaxMicro<1 || copy.EvaluationMaxMicro>1000 ||
                copy.FundedStartingMicro<0 || copy.FundedStartingMicro>1000 ||
                copy.FundedHigherMicro<0 || copy.FundedHigherMicro>1000 ||
                copy.FundedIncreaseProfit<0 ||
                copy.MinimumTradingDays<0 || copy.MinimumTradingDays>100 ||
                copy.ConsistencyLimit<0 || copy.ConsistencyLimit>1 ||
                copy.MaxFirmAccounts<1 || copy.MaxFirmAccounts>100 ||
                copy.MaxFundedAccounts<1 ||
                copy.MaxFundedAccounts>copy.MaxFirmAccounts ||
                copy.ProfitableDaysForPayout<0 ||
                copy.QualifyingDayProfit<0 ||
                copy.MinimumPayout<0 || copy.MaximumPayout<0 ||
                copy.MinimumPayout>copy.MaximumPayout ||
                copy.PayoutFraction<0 || copy.PayoutFraction>1 ||
                copy.TraderSplit<0 || copy.TraderSplit>1 ||
                copy.LockedFloorOffset<0)
                throw new InvalidOperationException(
                    "Check template size, contract limits, consistency, "
                    +"account limits and payout values");
            // A user edited reference is NEVER a verification of real
            // firm policies, funded scaling or automated order permission.
            copy.RuleReview=new RuleReviewEvidence();
            copy.Reviewed=false;
            copy.AutomatedTradingPermitted=false;
            copy.CrossAccountAllocationPermitted=false;
            copy.TemplateNotes="User-configured copy of "+original.Id+
                ". Account settings apply automatically in LOCAL SIM.";
            engine.AddUnverifiedFirmProfile(copy);
            RefreshEditableTemplates(copy.Id);
            ConfigureFirmChoice(copy.Firm,copy.Id);
            editTemplateStatus.Text="Saved: "+copy.TemplateLabel
                +". To use for an existing new SIM: Accounts > "
                +"select it > Apply Template > Resume Selected.";
            ShowActionNotice("Template saved. Existing mappings are "
                +"unchanged. NEXT: Select a paused SIM under Accounts, "
                +"Apply Template, then Resume Selected.");
        }

        private UIElement BuildSettings()
        {
            var panel=Page();
            panel.Children.Add(Note("Pick any preset or saved template. Edit a copy."));
            editTemplateChoice.Width=560;
            StyleCombo(editTemplateChoice);
            editTemplateChoice.DisplayMemberPath="Label";
            editTemplateChoice.IsTextSearchEnabled=true;
            var picker=new WrapPanel{Margin=new Thickness(4,8,4,12)};
            Add(picker,"Template",editTemplateChoice);
            panel.Children.Add(picker);
            var main=new WrapPanel{Margin=new Thickness(4)};
            Add(main,"Edited name",editTemplateLabel);
            Add(main,"Firm",editTemplateFirm);
            Add(main,"Size $",editTemplateSize);
            Add(main,"Max loss $",editTemplateLoss);
            Add(main,"Eval target $",editTemplateTarget);
            Add(main,"Drawdown",editTemplateDrawdown);
            Add(main,"Consistency %",editTemplateConsistency);
            Add(main,"Eval days",editTemplateDays);
            Add(main,"Eval MNQ limit",editTemplateEvalMicro);
            Add(main,"Funded MNQ limit",editTemplateFundedMicro);
            Add(main,"Firm account cap",editTemplateAccounts);
            Add(main,"Funded account cap",editTemplateFundedAccounts);
            panel.Children.Add(main);
            var advanced=new Expander{
                Header="Payout & scaling values",
                IsExpanded=false,Foreground=Palette("#E2E8F0"),
                Margin=new Thickness(8,12,8,6)
            };
            var detail=new WrapPanel{Margin=new Thickness(4,8,4,8)};
            Add(detail,"Funded higher MNQ",editTemplateHigherMicro);
            Add(detail,"Scale up profit $",editTemplateScaleProfit);
            Add(detail,"Funded tiers (profit:micros)",editScalingTiers);
            Add(detail,"Payout days",editTemplatePayoutDays);
            Add(detail,"Qualifying day $",editTemplateQualifyingDay);
            Add(detail,"Min payout $",editTemplateMinPayout);
            Add(detail,"Max payout $",editTemplateMaxPayout);
            Add(detail,"Payout fraction (0-1)",editTemplatePayoutFraction);
            Add(detail,"Trader split (0-1)",editTemplateSplit);
            Add(detail,"Locked floor offset $",editTemplateLockedFloor);
            advanced.Content=detail;
            panel.Children.Add(advanced);
            panel.Children.Add(ActionButton("Save Edited Copy",
                SaveEditedTemplate,false));
            editTemplateStatus.TextWrapping=TextWrapping.Wrap;
            editTemplateStatus.Foreground=Palette("#BBD1D9");
            editTemplateStatus.Margin=new Thickness(10,8,10,12);
            panel.Children.Add(editTemplateStatus);

            var custom=new Expander {
                Header="Create blank firm template",IsExpanded=false,
                Foreground=Palette("#CBD5E1"),
                Margin=new Thickness(8,14,8,6)
            };
            var body=Page();
            var profiles=new WrapPanel();
            Add(profiles,"Firm",newFirmName);
            Add(profiles,"Size",newFirmSize);
            Add(profiles,"Max loss",newFirmLoss);
            Add(profiles,"Eval target",newFirmTarget);
            Add(profiles,"Account cap",newFirmCapacity);
            Add(profiles,"Funded cap",newFirmFundedCap);
            body.Children.Add(profiles);
            body.Children.Add(ActionButton("Save Blank Tracking Template",
                AddCustomFirm,false));
            custom.Content=body;
            panel.Children.Add(custom);
            var diagnostics=new Expander {
                Header="Diagnostics",IsExpanded=false,
                Foreground=Palette("#CBD5E1"),
                Margin=new Thickness(8,14,8,6)
            };
            var help=Page();
            help.Children.Add(ActionButton("Show NinjaTrader Accounts",
                ShowBrokerAccountNames,false));
            brokerNames.Margin=new Thickness(8);
            brokerNames.Foreground=Palette("#CBD5E1");
            help.Children.Add(brokerNames);
            diagnostics.Content=help;
            panel.Children.Add(diagnostics);
            editTemplateDrawdown.Width=190;
            StyleCombo(editTemplateDrawdown);
            editTemplateDrawdown.ItemsSource=new[]{
                "End-of-day trailing","Intraday trailing"
            };
            editTemplateChoice.SelectionChanged +=(sender,args)=>
                LoadEditableTemplate();
            RefreshEditableTemplates();
            return panel;
        }

                private void AddCustomFirm()
        {
            string firm = newFirmName.Text == null ? "" : newFirmName.Text.Trim();
            if (firm.Length < 2 || firm.Length > 80)
                throw new ArgumentException("Enter a firm name (2-80 characters).");
            if (String.Equals(firm,"Apex",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Apex is not supported.");
            int size = int.Parse(newFirmSize.Text, CultureInfo.InvariantCulture);
            int capacity = int.Parse(newFirmCapacity.Text, CultureInfo.InvariantCulture);
            int fundedCap = int.Parse(newFirmFundedCap.Text, CultureInfo.InvariantCulture);
            decimal loss = decimal.Parse(newFirmLoss.Text,
                NumberStyles.Number, CultureInfo.InvariantCulture);
            decimal target = decimal.Parse(newFirmTarget.Text,
                NumberStyles.Number, CultureInfo.InvariantCulture);
            if (size < 1000 || size > 10000000 || loss <= 0 || loss >= size
                || target <= 0 || capacity < 1 || capacity > 100
                || fundedCap < 1 || fundedCap > capacity)
                throw new ArgumentException("Invalid profile limits.");
            var profile = new FirmProfile
            {
                Id = "CUSTOM-" + Guid.NewGuid().ToString("N"),
                Firm = firm,
                Version = "CUSTOM-UNVERIFIED",
                Reviewed = false,
                AutomatedTradingPermitted = false,
                CrossAccountAllocationPermitted = false,
                HedgingProhibited = true,
                AccountSize = size,
                Drawdown = DrawdownKind.EndOfDayTrailing,
                MaxLoss = loss,
                EvaluationProfitTarget = target,
                MaxFirmAccounts = capacity,
                MaxFundedAccounts = fundedCap,
                EvaluationMaxMicro = 0,
                FundedStartingMicro = 0,
                FundedHigherMicro = 0,
                MinimumTradingDays = 0,
                ConsistencyLimit = 0m,
                MinimumPayout = 0m,
                MaximumPayout = 0m,
                PayoutFraction = 0m,
                TraderSplit = 0m,
                TemplateLabel = firm + " | Custom $" + (size / 1000) + "K",
                TemplateNotes = "User-defined SIM-inactive profile; "
                    + "firm and payout rules not verified."
            };
            engine.AddUnverifiedFirmProfile(profile);
            RefreshEditableTemplates(profile.Id);
            ConfigureFirmChoice(profile.Firm, profile.Id);
            ShowActionNotice("Firm template saved for LOCAL SIM. "
                + "NEXT: Apply it to a never-traded paused account.");
            Refresh();
        }

        private void ApplySelectedTemplateToPaused()
        {
            if(simExecutor==null)
                throw new InvalidOperationException("SIM engine unavailable");
            var selected=availableAccountsGrid.SelectedItems
                .OfType<AvailableAccountRow>().ToArray();
            if(selected.Length!=1)
                throw new InvalidOperationException(
                    "On Add Accounts, select exactly one existing PAUSED "
                    +"account to change its template. Then choose Firm "
                    +"and Saved template above and click Apply Template.");
            EngineState snapshot=engine.Snapshot();
            AccountRecord mapped=snapshot.Accounts.FirstOrDefault(a=>
                BrokerIdentity.Same(a.BrokerAccountId,selected[0].Key) &&
                a.Status!=AccountStatus.Closed);
            if(mapped==null)
                throw new InvalidOperationException(
                    "Selected account has not been added to F1. "
                    +"Use Add / Resume Selected before changing a template.");
            if(mapped.Status!=AccountStatus.Paused)
                throw new InvalidOperationException(
                    "Only a PAUSED and never-traded account can change "
                    +"templates. Pause it in Accounts, then return here.");
            string accountId=mapped.Id;
            TemplateChoice choice=profileId.SelectedItem as TemplateChoice;
            if(choice==null)
                throw new InvalidOperationException(
                    "Choose a saved template above first");
            FirmProfile newProfile=AvailableTemplates().FirstOrDefault(
                x=>x.Id==choice.Id);
            if(newProfile==null)
                throw new InvalidOperationException("Template not found");
            AccountRecord a=engine.Snapshot().Accounts
                .FirstOrDefault(x=>x.Id==accountId);
            if(a==null)
                throw new InvalidOperationException("Select a tracked account row");
            if(MessageBox.Show(
                "Apply the selected firm template to "+a.BrokerAccountId
                +"?\n\nOnly a new, never-traded, paused, FLAT LOCAL SIM "
                +"is eligible. Existing trade history will not change.",
                "Change SIM template",MessageBoxButton.YesNo,
                MessageBoxImage.Warning)!=MessageBoxResult.Yes)
                return;
            // The built-in reference catalog is lazy: persist only the
            // chosen template when the user explicitly applies it.
            if(!engine.Snapshot().Firms.Any(x=>x.Id==newProfile.Id))
            {
                if(newProfile.Reviewed)
                    throw new InvalidOperationException(
                        "Reviewed source profile missing from saved state");
                engine.AddUnverifiedFirmProfile(newProfile);
            }
            // Engine+adapter verify local account identity, exposure,
            // no working orders and zero prior reservations.
            simExecutor.ChangePausedTemplate(accountId,choice.Id);
            Refresh();
            ShowActionNotice("Template assigned. NEXT: Use Add / Resume "
                +"Selected here after broker-flat verification.");
        }

        private void ApproveSelectedSim()
        {
            if (simExecutor == null)
                throw new InvalidOperationException("SIM executor unavailable");
            var current = engine.Snapshot().Accounts.First(
                x => x.Id == SelectedAccount());
            if (!current.BrokerAccountId.Contains("Sim"))
                throw new InvalidOperationException("Not a local SIM account");
            FirmProfile profile=AccountRules.ProfileFor(engine.Snapshot(),current);
            if(profile==null)
                throw new InvalidOperationException("Missing saved firm template");
            simExecutor.Approve(current.Id);
            Refresh();
        }

        private void ArmSim()
        {
            if (simExecutor == null)
                throw new InvalidOperationException("SIM executor unavailable");
            if (MessageBox.Show(
                "Arm automatic MNQ entry and protective OCO orders on ONLY"
                + " your explicitly approved LOCAL SIM accounts?"
                + " NinjaTrader must identify each account as a local Simulator account.",
                "ARM SIM TRADING", MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            simExecutor.Arm();
            Refresh();
        }

        private void StopSim()
        {
            try
            {
                if (simExecutor != null) simExecutor.StopNew();
                else engine.SetGlobalKill(true);
            }
            finally
            {
                if (managedSignals != null) managedSignals.Stop();
                if (PropRotationManagerAddOn.SharedWatchdog != null)
                    PropRotationManagerAddOn.SharedWatchdog.Disable();
            }
            Refresh();
        }

        private void FlattenSim()
        {
            if (simExecutor == null) return;
            if (MessageBox.Show(
                "Immediately request flatten for the manager's active LOCAL"
                + " SIM positions? This is not a real-account flatten.",
                "Flatten LOCAL SIM", MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            try { simExecutor.StopAndFlattenSim(); }
            finally
            {
                if (managedSignals != null) managedSignals.Stop();
                if (PropRotationManagerAddOn.SharedWatchdog != null)
                    PropRotationManagerAddOn.SharedWatchdog.Disable();
            }
            Refresh();
        }

        private void ResetSimStop()
        {
            if (simExecutor != null) simExecutor.ResetStop();
            else engine.SetGlobalKill(false);
            Refresh();
        }

        private void ReconcileSelectedWithdrawal()
        {
            string id=SelectedAccount();
            AccountRecord a=engine.Snapshot().Accounts
                .FirstOrDefault(x=>x.Id==id);
            if(a==null || a.Stage!=AccountStage.Funded ||
                !a.WithdrawalReviewRequired)
                throw new InvalidOperationException(
                    "Select one funded account marked CASH REVIEW. "
                    +"Its broker cash must have decreased while flat, "
                    +"and its payout must be documented. Other accounts "
                    +"cannot use this action.");
            decimal amount=a.WithdrawalCashBefore-a.WithdrawalCashAfter;
            if(amount<=0m)
                throw new InvalidOperationException(
                    "No valid cash decrease. Keep the account paused "
                    +"and inspect its transaction history.");
            string message="Funded LOCAL SIM: "+
                a.BrokerAccountId.Split(':').Last().Trim()+
                "\nCash before: "+a.WithdrawalCashBefore.ToString("C2")+
                "\nCash now: "+a.WithdrawalCashAfter.ToString("C2")+
                "\nDifference: "+amount.ToString("C2")+
                "\n\nConfirm only after checking your broker/provider "
                +"statement that this ENTIRE cash reduction was an "
                +"actual payout, NOT a trading loss, fee or adjustment. "
                +"F1 will re-read the live LOCAL SIM cash and require "
                +"zero positions or working orders. It will preserve "
                +"trade P&L, reset the payout cycle and keep the "
                +"account PAUSED. Unknown firm drawdown rules are NOT "
                +"automatically verified.\n\nConfirm withdrawal?";
            if(MessageBox.Show(message,"Confirm SIM cash withdrawal",
                MessageBoxButton.YesNo,MessageBoxImage.Warning)!=
                MessageBoxResult.Yes)
                return;
            if(simExecutor==null)
                throw new InvalidOperationException(
                    "LOCAL SIM executor unavailable. Reconnect NinjaTrader.");
            decimal reconciled=simExecutor.ConfirmReviewedSimWithdrawal(id);
            Refresh();
            ShowActionNotice("Reviewed "+reconciled.ToString("C2")+
                " broker withdrawal; not a trading loss. "
                +"Account remains PAUSED. Verify the firm's drawdown "
                +"floor before resuming.");
        }

        private void PromoteSelectedPassedSim()
        {
            string id=SelectedAccount();
            EngineState state=engine.Snapshot();
            AccountRecord source=state.Accounts.FirstOrDefault(a=>a.Id==id);
            if(source==null ||
                source.Stage!=AccountStage.Evaluation ||
                source.Status!=AccountStatus.PassedReview)
                throw new InvalidOperationException(
                    "Select exactly one PASSED evaluation in Accounts.");
            if(state.Accounts.Any(a=>a.OriginEvaluationAccountId==id))
                throw new InvalidOperationException(
                    "This evaluation already has a linked funded account.");
            string[] candidates=AvailableAccountKeys().Where(key=>
                !BrokerIdentity.Same(key,source.BrokerAccountId) &&
                !state.Accounts.Any(a=>BrokerIdentity.Same(
                    a.BrokerAccountId,key) &&
                    a.Status!=AccountStatus.Closed))
                .Where(key=>{
                    ObservedAccount b=ReadOnlyAccountTelemetry.Snapshot(key);
                    return b.CandidateLocalSim && b.SnapshotRead &&
                        b.OrderFeedConnected && b.PriceFeedConnected &&
                        b.Positions==0 && b.WorkingOrders==0 &&
                        b.UnknownOrders==0 && b.Cash>0m;
                }).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            if(candidates.Length==0)
                throw new InvalidOperationException(
                    "No DIFFERENT, untracked, broker-flat LOCAL SIM account "
                    +"is available. Create a new Sim### in NinjaTrader first.");
            var dialog=new Window {
                Owner=this,Title="Link passed evaluation to funded LOCAL SIM",
                Width=500,Height=275,MinWidth=420,
                Background=Palette("#191E23"),
                Foreground=Palette("#F8FAFC"),
                FontFamily=new FontFamily("Segoe UI"),
                FontSize=14,ShowInTaskbar=false,
                WindowStartupLocation=WindowStartupLocation.CenterOwner
            };
            var panel=new StackPanel {
                Margin=new Thickness(16)
            };
            dialog.Content=panel;
            panel.Children.Add(Note("Original passed evaluation stays "
                +"recorded. Select a DIFFERENT verified, FLAT Sim### "
                +"account for the funded phase. This does NOT create or "
                +"approve a real prop funded account."));
            var chooser=new ComboBox {
                ItemsSource=candidates,
                SelectedIndex=0,
                MinWidth=355,Margin=new Thickness(4,10,4,12)
            };
            StyleCombo(chooser);
            panel.Children.Add(chooser);
            var actions=new WrapPanel {
                HorizontalAlignment=HorizontalAlignment.Right
            };
            actions.Children.Add(ActionButton("Cancel",()=>dialog.Close(),false));
            actions.Children.Add(ActionButton("Link Funded SIM",()=>{
                string target=chooser.SelectedItem as string;
                if(String.IsNullOrWhiteSpace(target))
                    throw new InvalidOperationException(
                        "Select a new LOCAL SIM funded identity.");
                if(MessageBox.Show("Link the PASSED evaluation to "+
                    target+" as a NEW funded SIM record?\n\nThe "
                    +"evaluation stays passed, and the funded account "
                    +"starts PAUSED with its actual broker balance. "
                    +"There is NO live prop account activation.",
                    "Confirm funded SIM link",MessageBoxButton.YesNo,
                    MessageBoxImage.Warning)!=MessageBoxResult.Yes)
                    return;
                string newId=simExecutor.PromotePassedToSeparateFundedSim(
                    id,target);
                dialog.Close();
                Refresh();
                ShowActionNotice("Linked new funded LOCAL SIM "+
                    newId+". Its original passed evaluation remains "
                    +"counted once in ROI. Approve separately.");
            },false));
            panel.Children.Add(actions);
            dialog.ShowDialog();
        }

        private void ReconcileSelectedAdjustment()
        {
            string id=SelectedAccount();
            AccountRecord a=engine.Snapshot().Accounts.FirstOrDefault(
                x=>x.Id==id);
            if(a==null || !a.WithdrawalReviewRequired)
                throw new InvalidOperationException(
                    "Select an account showing CASH REVIEW. "
                    +"Only an observed external credit/debit may be classified.");
            decimal delta=a.WithdrawalCashAfter-a.WithdrawalCashBefore;
            if(delta==0m)
                throw new InvalidOperationException(
                    "No outstanding external cash movement.");
            string message=a.BrokerAccountId+
                "\nBefore: "+a.WithdrawalCashBefore.ToString("C2")+
                "\nNow: "+a.WithdrawalCashAfter.ToString("C2")+
                "\nNon-trading adjustment: "+delta.ToString("C2")+
                "\n\nConfirm ONLY if provider/source records prove this "
                +"cash movement was NOT a trade and NOT a payout. "
                +"This is a manual LOCAL SIM classification, not bank "
                +"or prop-firm verification. It changes neither the broker "
                +"balance nor the strategy fills. The account stays PAUSED "
                +"and its existing drawdown floor remains enforced.";
            if(MessageBox.Show(message,"Confirm non-trade cash adjustment",
                MessageBoxButton.YesNo,MessageBoxImage.Warning)!=
                MessageBoxResult.Yes) return;
            if(simExecutor==null)
                throw new InvalidOperationException("LOCAL SIM executor unavailable.");
            decimal verified=simExecutor.ConfirmReviewedNonTradeAdjustment(id);
            Refresh();
            ShowActionNotice("External cash adjustment "+
                verified.ToString("C2")+" excluded from trade P&L. "
                +"Account remains PAUSED.");
        }

        private void ResolveSelectedPostPayoutRisk()
        {
            string id=SelectedAccount();
            AccountRecord a=engine.Snapshot().Accounts.FirstOrDefault(
                x=>x.Id==id);
            if(a==null || !a.PostWithdrawalRiskReviewRequired)
                throw new InvalidOperationException(
                    "Select a funded account with POST-PAYOUT RISK REVIEW.");
            if(MessageBox.Show("This ONLY clears the LOCAL SIM modeled "
                +"risk review if fresh broker equity is ABOVE the unchanged "
                +"drawdown floor ("+a.DrawdownFloor.ToString("C2")+"). "
                +"It cannot authorize live trading or overwrite an actual "
                +"prop firm's trailing drawdown. Verify official firm rules "
                +"separately. Continue?","Review post-payout risk",
                MessageBoxButton.YesNo,MessageBoxImage.Warning)!=
                MessageBoxResult.Yes) return;
            simExecutor.ResolveReviewedPayoutFloor(id);
            Refresh();
            ShowActionNotice("Conservative drawdown floor is satisfied. "
                +"Account remains PAUSED pending manual resume.");
        }

        private string SelectedAccount()
        {
            var selected=SelectedAccountIds();
            if (selected.Length != 1)
                throw new InvalidOperationException(
                    "Select exactly one account for this action. "
                    + "Use Remove Selected when selecting multiple accounts.");
            return selected[0];
        }

        private string[] SelectedAccountIds()
        {
            return accountsGrid.SelectedItems.OfType<AccountRow>()
                .Select(row=>row.AccountId)
                .Distinct(StringComparer.Ordinal).ToArray();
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

        private static string BrokerAccountKey(NinjaTrader.Cbi.Account account)
        {
            return ReadOnlyAccountTelemetry.Key(account);
        }

        private static List<string> AvailableAccountKeys()
        {
            lock (NinjaTrader.Cbi.Account.All)
                return NinjaTrader.Cbi.Account.All.Select(BrokerAccountKey)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(key => key, StringComparer.Ordinal).ToList();
        }

        public sealed class AvailableAccountRow
        {
            public string Key { get; set; }
            public string AccountName { get; set; }
            public string ConnectionGroup { get; set; }
            public string AddedLabel { get; set; }
            public string StatusLabel { get; set; }
            public string StageLabel { get; set; }
            public string TemplateLabel { get; set; }
            public string ConnectionLabel { get; set; }
            public string ProviderLabel { get; set; }
            public string ObservationLabel { get; set; }
            public string CashLabel { get; set; }
            public string EquityLabel { get; set; }
            public decimal? CashSort { get; set; }
            public decimal? EquitySort { get; set; }
            public int? PositionSort { get; set; }
            public int? OrderSort { get; set; }
            public string PositionLabel { get; set; }
            public string OrderLabel { get; set; }
            public string Detail { get; set; }
            public Brush StatusBrush { get; set; }
            public bool IsAdded { get; set; }
            public bool CanAddOrResume { get; set; }
        }

        // Broker availability is deliberately different from F1 registration.
        // Offline managed accounts remain visible; archived broker accounts
        // show as removed, not falsely listed as new.
        private static string ReadOnlyObservation(ObservedAccount broker,
            bool listed)
        {
            if (!listed) return "NOT LISTED";
            if (broker == null || !broker.SnapshotRead) return "DATA UNAVAILABLE";
            if (broker.CandidateLocalSim) return "LOCAL SIM";
            if (broker.UnknownOrders != 0) return "EXTERNAL · UNKNOWN ORDER";
            if (broker.Positions != 0) return "EXTERNAL · OPEN POSITION";
            if (broker.WorkingOrders != 0) return "EXTERNAL · WORKING ORDER";
            return "EXTERNAL · FLAT (NT8)";
        }

        private static AvailableAccountRow DescribeAvailableAccount(
            string key, AccountRecord managed, AccountRecord archived,
            FirmProfile profile, ObservedAccount broker, bool listed)
        {
            bool added=managed!=null;
            bool removed=!added && archived!=null;
            AccountRecord record=managed??archived;
            bool brokerFlat=broker!=null && broker.SnapshotRead &&
                broker.OrderFeedConnected && broker.PriceFeedConnected &&
                broker.Positions==0 && broker.WorkingOrders==0 &&
                broker.UnknownOrders==0;
            bool local=broker!=null && broker.CandidateLocalSim;
            string state=added ?
                managed.Status==AccountStatus.PassedReview ? "Passed" :
                managed.Status==AccountStatus.PayoutReview ? "Payout Ready" :
                managed.Status.ToString() :
                removed ? "Removed" : "Not added";
            var row=new AvailableAccountRow {
                Key=key,
                AccountName=AccountDiscovery.AccountOf(key),
                ConnectionGroup=AccountDiscovery.ConnectionOf(key),
                AddedLabel=added ? "YES" : removed ? "REMOVED" : "NO",
                IsAdded=added,
                StatusLabel=state,
                StageLabel=record==null ? "—" : record.Stage.ToString(),
                TemplateLabel=profile==null ? "—" :
                    FirmTemplateCatalog.Display(profile),
                ConnectionLabel=!listed ? "NOT LISTED" :
                    broker.SnapshotRead ? "CONNECTED" : "DISCONNECTED",
                ProviderLabel=!listed ? "UNKNOWN" :
                    local ? "LOCAL SIM" : "TRACK ONLY",
                ObservationLabel=ReadOnlyObservation(broker,listed),
                CashLabel=broker!=null && broker.SnapshotRead ?
                    broker.Cash.ToString("C0") : "—",
                EquityLabel=broker!=null && broker.SnapshotRead ?
                    broker.NetLiquidation.ToString("C0") : "—",
                CashSort=broker!=null && broker.SnapshotRead ?
                    (decimal?)broker.Cash : null,
                EquitySort=broker!=null && broker.SnapshotRead ?
                    (decimal?)broker.NetLiquidation : null,
                PositionSort=broker!=null && broker.SnapshotRead ?
                    (int?)broker.Positions : null,
                OrderSort=broker!=null && broker.SnapshotRead ?
                    (int?)broker.WorkingOrders : null,
                PositionLabel=broker!=null && broker.SnapshotRead ?
                    broker.Positions.ToString() : "—",
                OrderLabel=broker!=null && broker.SnapshotRead ?
                    broker.WorkingOrders.ToString() : "—",
                StatusBrush=added ?
                    managed.Status==AccountStatus.Failed ?
                        Palette("#EF4444") :
                    managed.Status==AccountStatus.PassedReview ||
                    managed.Status==AccountStatus.PayoutReview ?
                        Palette("#22C55E") :
                    managed.Status==AccountStatus.Paused ?
                        Palette("#F59E0B") : Palette("#60A5FA") :
                    removed ? Palette("#94A3B8") :
                        brokerFlat && local ? Palette("#22C55E") :
                            Palette("#B8C2CC")
            };
            row.CanAddOrResume=listed && brokerFlat && local &&
                !(removed && (archived.WithdrawalReviewRequired ||
                    archived.PostWithdrawalRiskReviewRequired)) &&
                (!added || managed.Status==AccountStatus.Paused);
            if (!listed)
                row.Detail="Not listed by NinjaTrader. Reconnect this "
                    +"broker/account provider before managing it.";
            else if (!broker.SnapshotRead)
                row.Detail=String.IsNullOrWhiteSpace(broker.Error) ?
                    "Broker inventory unavailable. Reconnect order/data feed."
                    : broker.Error+"; reconnect and refresh.";
            else if (broker.Positions!=0 || broker.WorkingOrders!=0 ||
                broker.UnknownOrders!=0)
                row.Detail="Broker exposure: wait for the position and all "
                    +"protective orders to reconcile before adding/resuming.";
            else if (added && (managed.Status==AccountStatus.PassedReview ||
                managed.Status==AccountStatus.PayoutReview))
                row.Detail="Milestone completed. Manage or remove in Accounts; "
                    +"do not resume this same evaluation.";
            else if (added && managed.Status==AccountStatus.Failed)
                row.Detail="Failed account. Remove in Accounts if broker flat; "
                    +"historical trade and ROI records remain.";
            else if (added && managed.Status==AccountStatus.Active)
                row.Detail="Already added and active in F1. Manage on Accounts.";
            else if (added && managed.Status==AccountStatus.Paused)
                row.Detail=local ?
                    "Already added but paused. Select and Add / Resume "
                        +"if its SIM firm rules are eligible." :
                    "Already tracked. This provider is not LOCAL SIM.";
            else if (!local)
                row.Detail="Not a connected LOCAL SIM. May be tracked, "
                    +"but cannot automatically trade via F1 SIM executor.";
            else if (removed &&
                (archived.WithdrawalReviewRequired ||
                 archived.PostWithdrawalRiskReviewRequired))
                row.Detail="REMOVED with unresolved cash/payout risk review. "
                    +"Do not reuse this Sim### identity; create a new "
                    +"local simulator account before registering.";
            else if (removed)
                row.Detail="Previously removed from F1. Select to create "
                    +"a new tracking record; old history remains.";
            else
                row.Detail="Available local SIM. Select and Add / Resume "
                    +"with a firm template.";
            return row;
        }

        private static ScrollViewer FindAccountScroller(
            DependencyObject element)
        {
            if (element==null) return null;
            ScrollViewer scroll=element as ScrollViewer;
            if (scroll!=null) return scroll;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(element);i++)
            {
                ScrollViewer child=FindAccountScroller(
                    VisualTreeHelper.GetChild(element,i));
                if (child!=null) return child;
            }
            return null;
        }

        private string availableRowsSignature = null;
        private string availableLastFilter = null;

        private void RefreshAvailableAccounts()
        {
            if (availableAccountsGrid.Columns.Count==0) return;
            EngineState snapshot=engine.Snapshot();
            var listed=new HashSet<string>(AvailableAccountKeys(),
                StringComparer.Ordinal);
            string filter=(availableSearch.Text??"").Trim();
            bool notAdded=availableUnaddedOnly.IsChecked==true;
            string[] availableConnections=listed
                .Select(AccountDiscovery.ConnectionOf)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
            string keepConnection=availableConnectionChoice.SelectedItem as string;
            var availableChoices=new List<string>{"All connections"};
            availableChoices.AddRange(availableConnections);
            if(availableConnectionChoice.ItemsSource == null ||
                !availableChoices.SequenceEqual(
                    availableConnectionChoice.Items.Cast<object>()
                        .Select(x=>Convert.ToString(x))))
            {
                availableConnectionChoice.ItemsSource=availableChoices;
                availableConnectionChoice.SelectedItem=
                    availableChoices.Contains(keepConnection) ?
                    keepConnection : "All connections";
            }
            string connectionFilter=availableConnectionChoice.SelectedItem as string;
            string effectiveFilter=filter+"|"+notAdded+"|"+connectionFilter;
            string[] selected=availableAccountsGrid.SelectedItems
                .OfType<AvailableAccountRow>()
                .Select(r=>r.Key).ToArray();
            ScrollViewer scroller=FindAccountScroller(availableAccountsGrid);
            double previousOffset=scroller==null?0:scroller.VerticalOffset;

            var keys=listed.Concat(snapshot.Accounts
                .Where(a=>a.Status!=AccountStatus.Closed)
                .Select(a=>a.BrokerAccountId))
                .Where(x=>!String.IsNullOrWhiteSpace(x))
                .GroupBy(x=>BrokerIdentity.Canonical(x),
                    StringComparer.OrdinalIgnoreCase)
                .Select(group=>group.FirstOrDefault(x=>listed.Contains(x))
                    ??group.First())
                .OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
            var rows=new List<AvailableAccountRow>(keys.Length);
            int addedCount=0,archivedCount=0,availableCount=0;
            int externalObserved=0,externalExposure=0;
            foreach(string key in keys)
            {
                AccountRecord managed=snapshot.Accounts.FirstOrDefault(a=>
                    BrokerIdentity.Same(a.BrokerAccountId,key) &&
                    a.Status!=AccountStatus.Closed);
                AccountRecord archived=managed==null ? snapshot.Accounts
                    .LastOrDefault(a=>BrokerIdentity.Same(a.BrokerAccountId,key) &&
                        a.Status==AccountStatus.Closed) : null;
                FirmProfile p=managed==null && archived==null ? null :
                    AccountRules.ProfileFor(snapshot,managed??archived);
                // Only read currently listed broker snapshots. A saved account
                // absent from NT8 shows NOT LISTED, never invented connectivity.
                ObservedAccount broker=listed.Contains(key)
                    ? ReadOnlyAccountTelemetry.Snapshot(key)
                    : new ObservedAccount {
                        Key=key, Error="Account not listed by NinjaTrader"
                    };
                if (listed.Contains(key) && broker.SnapshotRead &&
                    !broker.CandidateLocalSim)
                {
                    externalObserved++;
                    if (broker.Positions!=0 || broker.WorkingOrders!=0 ||
                        broker.UnknownOrders!=0) externalExposure++;
                }
                AvailableAccountRow row=DescribeAvailableAccount(
                    key,managed,archived,p,broker,listed.Contains(key));
                if (managed!=null) addedCount++;
                else if (archived!=null) archivedCount++;
                else availableCount++;
                if (notAdded && row.IsAdded) continue;
                if(!String.IsNullOrWhiteSpace(connectionFilter) &&
                    connectionFilter!="All connections" &&
                    !String.Equals(row.ConnectionGroup,connectionFilter,
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                if (filter.Length>0)
                {
                    string haystack=String.Join(" ",new[]{
                        row.Key,row.ConnectionGroup,row.AddedLabel,row.StatusLabel,
                        row.StageLabel,row.TemplateLabel,row.ConnectionLabel,
                        row.Detail
                    });
                    if (haystack.IndexOf(filter,
                        StringComparison.OrdinalIgnoreCase)<0)
                        continue;
                }
                rows.Add(row);
            }
            availableSummary.Text="NT8/listed + tracked: "+keys.Length+
                "  •  Added to F1: "+addedCount+
                "  •  Not added: "+availableCount+
                "  •  Previously removed: "+archivedCount+
                "  •  Displaying: "+rows.Count+
                "\nExternal NT8 read-only: "+externalObserved+
                " observed  •  "+externalExposure+
                " with position/order exposure  •  firm rules unverified";
            string signature=String.Join("\n",rows.Select(r=>
                r.Key+"|"+r.ConnectionGroup+"|"+r.AddedLabel+"|"+r.StatusLabel+"|"+
                r.StageLabel+"|"+r.TemplateLabel+"|"+
                r.ConnectionLabel+"|"+r.ProviderLabel+"|"+r.CashLabel+"|"+
                r.ObservationLabel+"|"+
                r.EquityLabel+"|"+r.PositionLabel+"|"+r.OrderLabel+"|"+
                r.Detail));
            if (signature==availableRowsSignature &&
                effectiveFilter==availableLastFilter)
                return; // no rebinding: preserves user scroll and selection
            bool filterChanged=effectiveFilter!=availableLastFilter;
            availableRowsSignature=signature;
            availableLastFilter=effectiveFilter;
            availableAccountsGrid.ItemsSource=rows;
            var grouped=System.Windows.Data.CollectionViewSource.GetDefaultView(rows);
            if(grouped!=null)
            {
                grouped.GroupDescriptions.Clear();
                grouped.GroupDescriptions.Add(
                    new System.Windows.Data.PropertyGroupDescription(
                        "ConnectionGroup"));
            }
            ApplyGridSort(availableAccountsGrid,availableSort);
            foreach(AvailableAccountRow row in rows.Where(r=>
                selected.Contains(r.Key,StringComparer.Ordinal)))
                availableAccountsGrid.SelectedItems.Add(row);
            double restoreOffset=filterChanged?0:previousOffset;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,
                new Action(()=>{
                    ScrollViewer current=FindAccountScroller(
                        availableAccountsGrid);
                    if (current!=null)
                        current.ScrollToVerticalOffset(restoreOffset);
                }));
        }

        private void SelectUntrackedAccounts()
        {
            // Visible rows only: a user-selected connection is never widened.
            availableAccountsGrid.SelectedItems.Clear();
            foreach(AvailableAccountRow row in availableAccountsGrid.Items
                .OfType<AvailableAccountRow>())
                if(!row.IsAdded && row.AddedLabel=="NO")
                    availableAccountsGrid.SelectedItems.Add(row);
            if(availableAccountsGrid.SelectedItems.Count==0)
                ShowActionNotice("No untracked accounts in the selected connection.");
        }

        private void RegisterDisabledAccounts()
        {
            var selected=availableAccountsGrid.SelectedItems
                .OfType<AvailableAccountRow>().ToArray();
            if(selected.Length==0)
                throw new InvalidOperationException(
                    "Select accounts in the directory (or Select untracked).");
            TemplateChoice choice=profileId.SelectedItem as TemplateChoice;
            FirmProfile profile=choice==null ? null :
                AvailableTemplates().FirstOrDefault(x=>x.Id==choice.Id);
            if(profile==null)
                throw new InvalidOperationException("Choose a firm plan.");
            if(!engine.Snapshot().Firms.Any(x=>x.Id==profile.Id))
            {
                if(profile.Reviewed)
                    throw new InvalidOperationException(
                        "Reviewed firm template missing from saved state.");
                engine.AddUnverifiedFirmProfile(profile);
            }
            var listed=AccountDiscovery.Discover(
                AvailableAccountKeys(), engine.Snapshot().Accounts);
            var selectedKeys=new HashSet<string>(
                selected.Where(x=>!x.IsAdded && x.AddedLabel=="NO")
                    .Select(x=>x.Key), StringComparer.Ordinal);
            var stage=accountStage.SelectedIndex==1 ?
                AccountStage.Funded : AccountStage.Evaluation;
            var plans=AccountDiscovery.PrepareDisabled(
                listed.Where(x=>selectedKeys.Contains(x.BrokerKey)),
                profile.Id,stage);
            int added=0;
            var errors=new List<string>();
            foreach(var account in plans)
            {
                try
                {
                    // Register enforces persisted identity and PAUSED;
                    // no SIM approval and no prop order submission here.
                    engine.Register(account);
                    added++;
                }
                catch(Exception ex)
                {
                    errors.Add(AccountDiscovery.AccountOf(account.BrokerAccountId)
                        + ": " + ex.Message);
                }
            }
            Refresh();
            string message="Added "+added+" account(s), DISABLED, with "+
                profile.Firm+" / "+FirmTemplateCatalog.Display(profile)+
                " / "+stage+". Existing accounts unchanged.";
            if(errors.Count>0) message+="\\n"+String.Join("\\n",errors.Take(8).ToArray());
            ShowActionNotice(message);
        }

        private void SelectLocalSims()
        {
            // Selection applies only to displayed/filter-matching rows;
            // prevents a search from unexpectedly selecting unseen accounts.
            availableAccountsGrid.SelectedItems.Clear();
            foreach(AvailableAccountRow row in availableAccountsGrid.Items
                .OfType<AvailableAccountRow>())
                if (row.CanAddOrResume)
                    availableAccountsGrid.SelectedItems.Add(row);
            if (availableAccountsGrid.SelectedItems.Count==0)
                ShowActionNotice("No eligible flat LOCAL SIM accounts in "
                    +"the current view. Clear filters or reconnect broker feeds.");
        }

        private void RegisterAccount()
        {
            string[] selected=availableAccountsGrid.SelectedItems
                .OfType<AvailableAccountRow>()
                .Select(r=>r.Key)
                .Distinct(StringComparer.Ordinal).ToArray();
            if (selected.Length==0)
                throw new InvalidOperationException(
                    "On Add Accounts, select one or more NinjaTrader account rows "
                    +"(Ctrl/Shift for multiple), or click Select eligible SIMs.");
            TemplateChoice choice = profileId.SelectedItem as TemplateChoice;
            FirmProfile p = choice == null ? null :
                AvailableTemplates().FirstOrDefault(x => x.Id == choice.Id);
            if (p == null)
                throw new InvalidOperationException("Choose a saved template.");
            if (!engine.Snapshot().Firms.Any(x => x.Id == p.Id))
            {
                // Presets are reference-only and remain unverified in state.
                // This saves only the chosen profile, not all catalog sizes.
                if (p.Reviewed)
                    throw new InvalidOperationException(
                        "Reviewed profile missing from persistent manager state");
                engine.AddUnverifiedFirmProfile(p);
            }
            AccountStage stage = accountStage.SelectedIndex == 1 ?
                AccountStage.Funded : AccountStage.Evaluation;
            int added = 0, approved = 0, tracked = 0, already = 0;
            var failures = new List<string>();
            var available = new HashSet<string>(
                AvailableAccountKeys(), StringComparer.Ordinal);
            foreach (string key in selected)
            {
                if (!available.Contains(key))
                {
                    failures.Add(key + ": no longer listed in NinjaTrader");
                    continue;
                }
                AccountRecord existing = engine.Snapshot().Accounts.FirstOrDefault(
                    a => BrokerIdentity.Same(a.BrokerAccountId,key) &&
                        a.Status != AccountStatus.Closed);
                // Existing accounts retain their original chosen firm
                // template and stage. Re-adding can safely resume a
                // previously paused LOCAL SIM without an ID mismatch.
                FirmProfile accountProfile = existing == null ? p :
                    AccountRules.ProfileFor(engine.Snapshot(), existing);
                if (accountProfile == null)
                {
                    failures.Add(key + ": saved firm template missing");
                    continue;
                }
                if (existing == null)
                {
                    try
                    {
                        var record = new AccountRecord
                        {
                            Id = "TRACK-" + Guid.NewGuid().ToString("N"),
                            BrokerAccountId = key,
                            ProfileId = p.Id,
                            Stage = stage,
                            InitialBalance = p.AccountSize,
                            Balance = 0m, Equity = 0m, DrawdownFloor = 0m,
                            BrokerPermittedMicroContracts = 0,
                            BrokerConnected = false, BrokerReconciled = false,
                            BrokerDataAuthoritative = false,
                            OpenSide = TradeSide.Flat
                        };
                        engine.Register(record);
                        existing = record;
                        added++;
                    }
                    catch (Exception ex)
                    {
                        failures.Add(key + ": " + ex.Message);
                        continue;
                    }
                }
                else already++;
                // Safe bulk approval: only explicitly connected LOCAL
                // NinjaTrader Simulator accounts using a SIM-ready profile.
                // This never sends an order; Start Trading remains explicit.
                ObservedAccount broker = ReadOnlyAccountTelemetry.Snapshot(key);
                if (!broker.CandidateLocalSim ||
                    !broker.SnapshotRead || broker.Positions != 0 ||
                    broker.WorkingOrders != 0 || simExecutor == null)
                {
                    tracked++;
                    continue;
                }
                if (engine.Snapshot().Accounts.Any(a => a.Id == existing.Id &&
                    a.LocalSimApproved && a.ManuallyEnabled))
                {
                    approved++;
                    continue;
                }
                try
                {
                    simExecutor.Approve(existing.Id);
                    approved++;
                }
                catch (Exception ex)
                {
                    // Registration remains PAUSED and no routing is armed.
                    failures.Add(key + ": not approved (" + ex.Message + ")");
                }
            }
            Refresh();
            string summary = "Registered " + added + ", already tracked " +
                already + ", SIM approved/ready " + approved +
                ", SIM-inactive " + tracked + ".";
            if (failures.Count > 0)
                summary += "\n\nReview these accounts (not auto-approved):\n" +
                    String.Join("\n", failures.Take(8).ToArray());
            summary += "\n\nClick Start Trading when ready.";
            if (failures.Count > 0) ShowRefusal(summary);
            else ShowActionNotice(summary);
        }

                private void PauseSelected(bool paused)
        {
            engine.SetManualPause(SelectedAccount(), paused);
            Refresh();
        }

        private void ArchiveSelected()
        {
            string[] ids=SelectedAccountIds();
            if (ids.Length==0)
                throw new InvalidOperationException(
                    "Select one or more account rows in Accounts. "
                    + "Use Ctrl+click or Shift+click for multiple accounts.");
            EngineState state=engine.Snapshot();
            AccountRecord[] chosen=ids.Select(id=>state.Accounts
                .FirstOrDefault(a=>a.Id==id)).ToArray();
            if (chosen.Any(a=>a==null))
                throw new InvalidOperationException(
                    "Selected account changed. Refresh Accounts and select it again.");

            // Check ALL selected accounts before prompting or changing state.
            // Passed/failed/payout-ready accounts need no manual Pause step.
            var problems=new List<string>();
            foreach (AccountRecord account in chosen)
            {
                if (account.Status==AccountStatus.Closed)
                {
                    problems.Add(account.BrokerAccountId+
                        ": already removed; refresh the Accounts tab.");
                    continue;
                }
                if (account.OpenPositions!=0 || account.WorkingOrders!=0 ||
                    account.ReservedWorstCaseLoss!=0m ||
                    state.Reservations.Any(r=>r.AccountId==account.Id &&
                        r.State!=ReservationState.Completed &&
                        r.State!=ReservationState.Cancelled &&
                        r.State!=ReservationState.RecoveredFlat))
                {
                    problems.Add(account.BrokerAccountId+
                        ": trade/position, working order, reserved risk or "
                        + "unresolved reservation. Wait for the protected "
                        + "exit to settle and reconcile in Strategy > Broker.");
                    continue;
                }
                ObservedAccount broker=ReadOnlyAccountTelemetry.Snapshot(
                    account.BrokerAccountId);
                if (!broker.SnapshotRead || !broker.OrderFeedConnected ||
                    !broker.PriceFeedConnected || broker.UnknownOrders!=0 ||
                    broker.CapturedUtc==default(DateTime) ||
                    (DateTime.UtcNow-broker.CapturedUtc).TotalSeconds>30)
                {
                    problems.Add(account.BrokerAccountId+
                        ": broker snapshot unavailable or stale. Reconnect "
                        + "NinjaTrader order/data feeds and confirm flat "
                        + "Positions and Orders before retrying.");
                    continue;
                }
                if (broker.Positions!=0 || broker.WorkingOrders!=0)
                    problems.Add(account.BrokerAccountId+
                        ": NinjaTrader still reports an open position or "
                        + "working order. Keep protective brackets in place; "
                        + "retry after the position and orders are flat.");
            }
            if (problems.Count>0)
                throw new InvalidOperationException(
                    "No accounts removed. Resolve every selected account "
                    + "before retrying:\n"+String.Join("\n",
                        problems.Take(8).ToArray()));

            string names=String.Join(", ",chosen.Select(a=>
                a.BrokerAccountId.Split(':').Last().Trim()).ToArray());
            if (MessageBox.Show(
                "Remove "+chosen.Length+" account(s) from F1 Manager?\n\n"+
                names+"\n\nThis archives their F1 records, not NinjaTrader "
                + "accounts. Trade history, passes, payouts and ROI "
                + "statistics remain saved.",
                "Confirm removal",MessageBoxButton.YesNo,
                MessageBoxImage.Warning)!=MessageBoxResult.Yes)
                return;
            // The engine revalidates all rows under its lock, then commits
            // the ENTIRE batch at once; one unsafe row archives none.
            engine.MarkClosedMany(ids);
            Refresh();
            ShowActionNotice("Removed "+ids.Length+
                " account(s) from active F1 Manager. Historical results kept.");
        }

        private void SaveRisk()
        {
            EngineState snapshot = engine.Snapshot();
            EngineSettings settings = snapshot.Settings;
            settings.EvaluationRiskFraction = DecimalInput(evalRisk);
            settings.FundedRiskFraction = DecimalInput(fundedRisk);
            settings.TradesPerAccountPerDay = IntInput(tradesDaily);
            SizeChoice choice = riskSizeChoice.SelectedItem as SizeChoice;
            if (choice == null)
                throw new InvalidOperationException("Choose account size first.");
            var bands = new RiskBands(choice.Value,
                DecimalInput(normalMinimum),
                DecimalInput(recoveryMinimum), DecimalInput(evalMaximum),
                DecimalInput(fundedMaximum), DecimalInput(safetyReserve));
            engine.UpdateRiskBands(bands);
            engine.UpdateSettings(settings);
            Refresh();
            LoadRiskSize();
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

        private void Refresh()
        {
            EngineState s = engine.Snapshot();
            var liveAccounts = s.Accounts.Where(a => a.Status != AccountStatus.Closed).ToArray();
            int activeCount = liveAccounts.Count(a => a.Status == AccountStatus.Active);
            int dashboardReviewCount = liveAccounts.Count(a => a.WatchdogIsolated
                || a.WithdrawalReviewRequired || a.PostWithdrawalRiskReviewRequired
                || !a.BrokerReconciled || !a.BrokerDataAuthoritative);
            dashboardSummary.Text = liveAccounts.Length + " managed  /  "
                + activeCount + " active\n"
                + liveAccounts.Count(a => a.Stage == AccountStage.Evaluation)
                + " eval  •  "
                + liveAccounts.Count(a => a.Stage == AccountStage.Funded) + " funded";
            dashboardHealth.Text = dashboardReviewCount + " require review / reconciliation\n"
                + liveAccounts.Count(a => a.Status == AccountStatus.Paused)
                + " paused";
            dashboardExecution.Text = (s.AutoRunRequested ? "Auto-run requested" : "Stopped")
                + "\n" + (s.GlobalKill ? "HARD STOP ACTIVE" : "No global kill")
                + "\n" + s.Reservations.Count(r =>
                    r.State == ReservationState.Uncertain) + " uncertain reservations";
            dashboardMilestones.Text =
                liveAccounts.Count(a => a.Status == AccountStatus.PassedReview)
                + " passed review\n"
                + liveAccounts.Count(a => a.Status == AccountStatus.PayoutReview)
                + " payout review  •  "
                + liveAccounts.Count(a => a.Status == AccountStatus.Failed)
                + " failed";
            decimal verifiedDayPnl = liveAccounts.Sum(a => a.DayNetProfit);
            dashboardPnl.Text = FormatSignedCurrency(verifiedDayPnl);
            dashboardPnl.Foreground = verifiedDayPnl >= 0m
                ? Palette("#8AD8AB") : Palette("#F19C9C");
            dashboardPnlBreakdown.Text = "Verified settled SIM cash P&L only  •  "
                + liveAccounts.Sum(a => a.TodayCompletedTrades)
                + " completed trade(s)  •  Open P&L excluded";
            dashboardStrategy.Text = "MNQ  •  Priority rotation  •  Dynamic sizing  •  "
                + "One trade per account per day  •  Broker-confirmed OCO";
            string source = managedSignals == null
                ? "Signal engine unavailable" : managedSignals.Status;
            managedSourceStatus.Text = "Feed  /  " + source +
                "\nWatchdog  /  " +
                (PropRotationManagerAddOn.SharedWatchdog == null
                ? "Unavailable" : PropRotationManagerAddOn.SharedWatchdog.Status) +
                (simExecutor == null ? "" :
                    "\nBroker  /  " + simExecutor.LastMessage) +
                (s.LastStopUtc == default(DateTime) ? "" :
                    "\nFirst hard stop (UTC)  /  " +
                        s.LastStopUtc.ToString("u") + "  •  " +
                        s.LastStopReason +
                        (s.GlobalKill ? " [ACTIVE]" : " [HISTORICAL]"));
            if (managedSignals != null)
            {
                try
                {
                    managedContractLabel.Text = "AUTO CONTRACT  /  " +
                        managedSignals.AutoContract;
                }
                catch (Exception)
                {
                    managedContractLabel.Text = "AUTO CONTRACT  /  FEED UNAVAILABLE";
                }
            }
            if (mainTabs!=null && mainTabs.SelectedIndex==2)
                RefreshAvailableAccounts();
            bool running = managedSignals != null &&
                managedSignals.Running && simExecutor != null &&
                simExecutor.Armed;
            int stale = simExecutor == null ? 0 :
                simExecutor.OldUncertainReservationCount;
            string[] selected = SelectedAccountIds();
            HashSet<string> listed = new HashSet<string>(
                AvailableAccountKeys(), StringComparer.Ordinal);
            var rows = new List<AccountRow>();
            foreach (AccountRecord a in s.Accounts
                .Where(x => x.Status != AccountStatus.Closed).OrderBy(x => x.BrokerAccountId))
            {
                FirmProfile p = AccountRules.ProfileFor(s, a);
                // Read-only broker values do NOT imply firm drawdown,
                // checkout rule verification or authorization to trade.
                ObservedAccount observed = ReadOnlyAccountTelemetry.Snapshot(a.BrokerAccountId);
                bool verified = a.BrokerConnected && a.BrokerReconciled
                    && a.BrokerDataAuthoritative;
                string level,reason;
                Brush dot, lifecycleBrush;
                string lifecycleLabel, lifecycleReason;
                Health(s,a,p,observed,running,out level,out reason,out dot);
                Lifecycle(s,a,p,out lifecycleLabel,out lifecycleReason,
                    out lifecycleBrush);
                rows.Add(new AccountRow
                {
                    AccountId = a.Id,
                    HealthLabel = level,
                    HealthReason = reason,
                    Detail = AccountDetail(a,p,reason),
                    HealthBrush = dot,
                    LifecycleLabel = lifecycleLabel,
                    LifecycleReason = lifecycleReason,
                    LifecycleBrush = lifecycleBrush,
                    BrokerAccount = a.BrokerAccountId.Split(':').Last().Trim(),
                    Template = FirmTemplateCatalog.Display(p),
                    Firm = p == null ? "UNKNOWN" : p.Firm,
                    Size = p == null ? 0 : p.AccountSize,
                    Stage = a.Stage.ToString(),
                    Status = a.Status.ToString(),
                    Balance = observed.SnapshotRead
                        ? observed.Cash.ToString("C2") + " (NT8)" : "UNAVAILABLE",
                    BalanceSort=observed.SnapshotRead ?
                        (decimal?)observed.Cash : null,
                    BrokerEquitySort=observed.SnapshotRead ?
                        (decimal?)observed.NetLiquidation : null,
                    RealizedPnlSort=observed.SnapshotRead ?
                        (decimal?)observed.Realized : null,
                    UnrealizedPnlSort=observed.SnapshotRead ?
                        (decimal?)observed.Unrealized : null,
                    OpenPositionsSort=observed.SnapshotRead ?
                        (int?)observed.Positions : null,
                    WorkingOrdersSort=observed.SnapshotRead ?
                        (int?)observed.WorkingOrders : null,
                    ProgressSort=verified && p!=null
                        ? (decimal?)(a.Stage==AccountStage.Evaluation ?
                            AccountRules.EvaluationProgress(a,p) :
                            a.PayoutCycleProfit) : null,
                    Drawdown = "FIRM UNVERIFIED",
                    DrawdownLeft = DrawdownLeft(s,a,observed),
                    DrawdownLeftSort =
                        DrawdownLeft(s,a,observed)=="—" ?
                        (decimal?)null : Math.Max(0m,
                            Math.Min(observed.Cash,
                                observed.NetLiquidation)-a.DrawdownFloor),
                    WinningDaysLeft = FundedWinningDaysLeft(a,p),
                    WinningDaysLeftSort=a.Stage==AccountStage.Funded &&
                        p!=null && p.ProfitableDaysForPayout>0 ?
                        (int?)Math.Max(0,p.ProfitableDaysForPayout-
                            a.PayoutCycleQualifyingDays) : null,
                    BrokerEquity = observed.SnapshotRead
                        ? observed.NetLiquidation.ToString("C2") : "UNAVAILABLE",
                    RealizedPnl = observed.SnapshotRead
                        ? observed.Realized.ToString("C2") : "UNAVAILABLE",
                    UnrealizedPnl = observed.SnapshotRead
                        ? observed.Unrealized.ToString("C2") : "UNAVAILABLE",
                    OpenPositions = observed.SnapshotRead
                        ? observed.Positions.ToString() : "?",
                    WorkingOrders = observed.SnapshotRead
                        ? observed.WorkingOrders.ToString() : "?",
                    CashRisk = verified ? "Requires verified signal" : "BLOCKED",
                    Queue = verified ? "Needs signal" : "BLOCKED",
                    Priority = "-",
                    DailyTrades = a.TodayTradeCount,
                    Progress = verified ? (a.Stage == AccountStage.Evaluation
                        ? AccountRules.EvaluationProgress(a, p).ToString("P1")
                        : a.PayoutCycleProfit.ToString("C2")) : "UNVERIFIED",
                    Connection = observed.SnapshotRead
                        ? (observed.CandidateLocalSim ? "SIM feed OK" : "Tracking only")
                        : (observed.Error == "" ? "Not connected" : observed.Error)
                });
            }
            // The main trading indicator follows the same readiness colors
            // as the account dots, including after Start Trading is pressed.
            int readyCount=rows.Count(x=>x.HealthLabel=="Ready");
            int warningCount=rows.Count(x=>x.HealthLabel=="Warning");
            int blockedCount=rows.Count(x=>x.HealthLabel=="Blocked");
            int doneCount=rows.Count(x=>x.HealthLabel=="DailyDone");
            int milestoneCount=rows.Count(x=>x.HealthLabel=="Milestone");
            bool tradingReady=running && (readyCount>0 || warningCount>0);
            bool dayComplete=running && rows.Count>0 &&
                readyCount==0 && warningCount==0 && blockedCount==0 &&
                (doneCount+milestoneCount)==rows.Count;
            bool hasAlert=stale>0 || warningCount>0 || blockedCount>0;
            bool hardStopped=s.GlobalKill;
            bool monitoringWhilePaused=!running && simExecutor != null &&
                simExecutor.ActiveSessions > 0;
            string stopCause = String.IsNullOrWhiteSpace(s.LastStopReason)
                ? "Broker/order safety lock engaged; inspect Strategy > Broker"
                : s.LastStopReason;
            status.Foreground = hardStopped ? Palette("#EF4444") :
                tradingReady
                    ? (hasAlert ? Palette("#F59E0B") : Palette("#22C55E"))
                    : dayComplete ? Palette("#A8B4C1") :
                        (s.AutoRunRequested ? Palette("#F59E0B")
                            : Palette("#EF4444"));
            status.ToolTip=hardStopped
                ? "First stop: " + s.LastStopUtc.ToString("u") +
                    "\n" + stopCause
                : null;
            status.Text = hardStopped
                ? "●  HARD STOP  •  " + stopCause +
                    (monitoringWhilePaused
                        ? "  •  " + simExecutor.ActiveSessions +
                            " SIM position(s) still monitored"
                        : "")
                : monitoringWhilePaused
                    ? "●  ENTRIES PAUSED  •  " +
                        simExecutor.ActiveSessions +
                        " SIM position(s) monitored  •  see Strategy"
                : tradingReady
                    ? "●  TRADING  •  " + readyCount + " ready / " +
                        warningCount + " managing / " + blockedCount +
                        " unavailable  •  LOCAL SIM ONLY"
                : dayComplete
                    ? "●  DAILY ROUTING COMPLETE  •  " + doneCount +
                        " daily caps / " + milestoneCount +
                        " milestones  •  auto-recovery on"
                    : s.AutoRunRequested
                        ? "●  AUTO-RECOVERY ON  •  " +
                            (PropRotationManagerAddOn.SharedWatchdog == null
                                ? "Waiting for account/feed reconciliation"
                                : PropRotationManagerAddOn.SharedWatchdog.Status)
                        : running
                            ? "●  NO ELIGIBLE SIM ACCOUNTS  •  Check Progress and Details"
                            : stale>0
                                ? "●  STOPPED  •  " + stale +
                                    " old SIM trades require recovery"
                                : "●  STOPPED  •  Press Start Trading to enable LOCAL SIM";
            ScrollViewer managedScroller=FindAccountScroller(accountsGrid);
            double managedOffset=managedScroller==null ?
                0 : managedScroller.VerticalOffset;
            accountsGrid.ItemsSource = rows;
            dashboardRotationGrid.ItemsSource = rows
                .OrderBy(x => x.HealthLabel == "Ready" ? 0 :
                    x.HealthLabel == "Warning" ? 1 : 2)
                .ThenBy(x => x.BrokerAccount).ToList();
            ApplyGridSort(accountsGrid,accountSort);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                ScrollViewer current=FindAccountScroller(accountsGrid);
                if(current!=null)
                    current.ScrollToVerticalOffset(managedOffset);
            }));
            // Refresh runs every five seconds. Preserve ALL Ctrl/Shift row
            // selections or bulk removal becomes nearly impossible.
            foreach (AccountRow previous in rows.Where(x=>
                selected.Contains(x.AccountId,StringComparer.Ordinal)))
                accountsGrid.SelectedItems.Add(previous);
            accountsSummary.Text = rows.Count + " accounts  •  " +
                s.Accounts.Count(a => a.Status == AccountStatus.PassedReview) +
                " passed  •  " +
                s.Accounts.Count(a => a.Status == AccountStatus.Failed) +
                " failed  •  " +
                rows.Count(x => x.LifecycleLabel.Contains("IN PROGRESS")) +
                " in progress";
            rotationSummary.Text = "Trades tracked  " + s.Reservations.Count +
                "     •     Verified wins  " +
                s.Reservations.Count(r =>
                    r.VerifiedLocalSimPnl && r.VerifiedLocalSimNetPnl>0m) +
                "     •     Verified losses  " +
                s.Reservations.Count(r =>
                    r.VerifiedLocalSimPnl && r.VerifiedLocalSimNetPnl<0m) +
                "     •     Flat  " +
                s.Reservations.Count(r =>
                    r.VerifiedLocalSimPnl && r.VerifiedLocalSimNetPnl==0m) +
                "     •     Historical P&L not stored  " +
                s.Reservations.Count(r =>
                    r.State == ReservationState.Completed &&
                    !r.VerifiedLocalSimPnl) +
                "     •     Recovery P&L unknown  " +
                s.Reservations.Count(r =>
                    r.State == ReservationState.RecoveredFlat);
            reservationsGrid.ItemsSource = s.Reservations
                .OrderByDescending(x => x.ReservedUtc).Take(100)
                .Select(x => new ReservationRow
                {
                    Time = x.ReservedUtc.ToString("MM-dd HH:mm"),
                    SignalId = x.SignalId,
                    Account = s.Accounts.Where(a=>a.Id==x.AccountId)
                        .Select(a=>a.BrokerAccountId.Split(':').Last().Trim())
                        .FirstOrDefault() ?? "SIM",
                    Side = x.Direction.ToString(),
                    Contracts = x.Contracts,
                    CashRisk = x.CashRisk,
                    NetPnl = x.VerifiedLocalSimPnl
                        ? x.VerifiedLocalSimNetPnl.ToString("+0.00;-0.00;0.00")
                        : "—",
                    State = x.State.ToString(),
                    Note = x.State == ReservationState.Completed &&
                        !x.VerifiedLocalSimPnl
                        ? "Old completed trade — cash P&L not separately stored"
                        : x.ReconciliationNote
                }).ToList();
            dashboardTradesGrid.ItemsSource = s.Reservations
                .OrderByDescending(x => x.ReservedUtc).Take(7)
                .Select(x => new ReservationRow {
                    Time = x.ReservedUtc.ToString("MM-dd HH:mm"),
                    Account = s.Accounts.Where(a => a.Id == x.AccountId)
                        .Select(a => a.BrokerAccountId.Split(':').Last().Trim())
                        .FirstOrDefault() ?? "SIM",
                    Side = x.Direction.ToString(),
                    Contracts = x.Contracts,
                    NetPnl = x.VerifiedLocalSimPnl
                        ? x.VerifiedLocalSimNetPnl.ToString("+0.00;-0.00;0.00")
                        : "—",
                    State = x.State.ToString()
                }).ToList();
            signalAuditGrid.ItemsSource = (s.SignalAudit ?? new List<SignalAuditEntry>())
                .OrderByDescending(x => x.SignalUtc).Take(150)
                .Select(x => new
                {
                    Utc = x.SignalUtc.ToString("yyyy-MM-dd HH:mm:ss"),
                    Source = x.Strategy,
                    Instrument = x.Instrument,
                    Direction = x.Direction,
                    StopPts = x.StopPoints,
                    TargetPts = x.TargetPoints,
                    Result = x.Result
                }).ToList();

            SimRoiReport roi=SimRoiCalculator.FromState(s);
            if (roiValues[0] != null)
            {
                roiValues[0].Text=roi.Evaluations.ToString();
                roiValues[1].Text=roi.PassedEvaluations.ToString();
                roiValues[2].Text=roi.Payouts.ToString();
                roiValues[3].Text=roi.ReviewedSimPayoutsNet.ToString("C0");
                roiValues[4].Text=roi.AssumedEvaluationFees.ToString("C0");
                roiValues[5].Text=RoiPercent(roi.ScenarioRoi);
                roiValues[6].Text=roi.ScenarioNet.ToString("C0");
                roiValues[7].Text=roi.Firms.ToString();
                roiValues[8].Text=RoiPercent(roi.PassRate);
                roiValues[9].Text=RoiPercent(roi.PayoutRate);
                roiValues[10].Text=RoiPercent(roi.EvalToPayoutRate);
                roiValues[11].Text=roi.Funded.ToString();
                roiValues[12].Text=RoiFactor(roi.StrategyProfitFactor);
                roiValues[13].Text=roi.TotalTrades.ToString();
                roiValues[14].Text=RoiPercent(roi.WinRate);
                roiValues[15].Text=roi.VerifiedWins+" / "+roi.VerifiedLosses;
                roiFormula.Text=RoiPercent(roi.PassRate)+"  ×  "+
                    RoiPercent(roi.PayoutRate)+"  =  "+
                    RoiPercent(roi.EvalToPayoutRate);
                roiMonthlyGrid.ItemsSource=roi.Months
                    .OrderByDescending(m=>m.Year)
                    .ThenByDescending(m=>m.Month)
                    .Select(m=>new MonthlyRoiRow {
                        Month=m.MonthLabel,
                        Evaluations=m.Evaluations,
                        Passed=m.Passed,
                        Payouts=m.Payouts,
                        Spend=m.Spend.ToString("C0"),
                        PayoutNet=m.PayoutCash.ToString("C0"),
                        Net=m.Net.ToString("C0"),
                        Trades=m.VerifiedTrades,
                        WinRate=RoiPercent(m.WinRate),
                        ProfitFactor=RoiFactor(m.ProfitFactor)
                    }).ToList();
                roiBreakdown.Text=
                    "Verified PF sample: "+roi.VerifiedTrades+
                    " trades (wins "+roi.VerifiedWins+", losses "+
                    roi.VerifiedLosses+", flat "+roi.VerifiedBreakeven+").  "+
                    "Historical closed trades without verified P&L: "+
                    roi.UnverifiedTrades+".  Failed accounts: "+
                    roi.Failed+".  Payout-ready accounts: "+
                    roi.PayoutReady+"."+
                    "\nUndated legacy records excluded from monthly rows: "+
                    roi.UndatedEvaluations+" evaluations, "+
                    roi.UndatedPasses+" passes, "+
                    roi.UndatedPayouts+" payouts ("+
                    roi.UndatedPayoutCash.ToString("C0")+"), "+
                    roi.UndatedVerifiedTrades+" verified trades."+
                    (roi.UnknownFundedOrigins>0 ?
                    "  "+roi.UnknownFundedOrigins+
                    " legacy funded account(s) have unconfirmed evaluation origin."
                    : "");
            }
        }

        public sealed class AccountRow
        {
            public string AccountId { get; set; }
            public string HealthLabel { get; set; }
            public string HealthReason { get; set; }
            public string Detail { get; set; }
            public Brush HealthBrush { get; set; }
            public string LifecycleLabel { get; set; }
            public string LifecycleReason { get; set; }
            public Brush LifecycleBrush { get; set; }
            public string BrokerAccount { get; set; }
            public string Template { get; set; }
            public string Firm { get; set; }
            public int Size { get; set; }
            public string Stage { get; set; }
            public string Status { get; set; }
            public string Balance { get; set; }
            public decimal? BalanceSort { get; set; }
            public decimal? DrawdownLeftSort { get; set; }
            public int? WinningDaysLeftSort { get; set; }
            public decimal? BrokerEquitySort { get; set; }
            public decimal? RealizedPnlSort { get; set; }
            public decimal? UnrealizedPnlSort { get; set; }
            public int? OpenPositionsSort { get; set; }
            public int? WorkingOrdersSort { get; set; }
            public decimal? ProgressSort { get; set; }
            public string BrokerEquity { get; set; }
            public string RealizedPnl { get; set; }
            public string UnrealizedPnl { get; set; }
            public string OpenPositions { get; set; }
            public string WorkingOrders { get; set; }
            public string Drawdown { get; set; }
            public string DrawdownLeft { get; set; }
            public string WinningDaysLeft { get; set; }
            public string CashRisk { get; set; }
            public string Queue { get; set; }
            public string Priority { get; set; }
            public int DailyTrades { get; set; }
            public string Progress { get; set; }
            public string Connection { get; set; }
        }

        public sealed class ReservationRow
        {
            public string SignalId { get; set; }
            public string Time { get; set; }
            public string Account { get; set; }
            public string Side { get; set; }
            public int Contracts { get; set; }
            public decimal CashRisk { get; set; }
            public string NetPnl { get; set; }
            public string State { get; set; }
            public string Note { get; set; }
        }
    }
}
