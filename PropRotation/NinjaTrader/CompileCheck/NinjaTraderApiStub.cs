// Build-only stubs to typecheck the portable WPF portions of the AddOn.
// NOT NinjaTrader SDK. A passing build does NOT establish NT8 compatibility.
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace NinjaTrader.NinjaScript
{
    public enum State { SetDefaults, DataLoaded, Realtime, Active, Terminated }
    public abstract class AddOnBase
    {
        protected State State { get; set; }
        protected string Name { get; set; }
        protected string Description { get; set; }
        protected virtual void OnStateChange() { }
        protected virtual void OnWindowCreated(Window window) { }
        protected virtual void OnWindowDestroyed(Window window) { }
    }
}
namespace NinjaTrader.Gui
{
    public class ControlCenter : Window
    {
        public object FindFirst(string automationId) { return null; }
    }
}
namespace NinjaTrader.Gui.Tools
{
    public class NTMenuItem : MenuItem { }
    public class NTWindow : Window
    {
        public string Caption { get { return Title; } set { Title = value; } }
    }
    public class NTTabPage : TabItem
    {
        protected virtual string GetHeaderPart(string variable) { return variable; }
        protected virtual void Restore(System.Xml.Linq.XElement e) { }
        protected virtual void Save(System.Xml.Linq.XElement e) { }
        public virtual void Cleanup() { }
    }
    public static class TabControlManager
    {
        public static void SetIsMovable(TabControl tab, bool value) { }
        public static void SetCanAddTabs(TabControl tab, bool value) { }
        public static void SetCanRemoveTabs(TabControl tab, bool value) { }
    }
    public static class TabControlExtensions
    {
        public static void AddNTTabPage(this TabControl tab, NTTabPage page)
        {
            tab.Items.Add(page);
        }
    }
}
namespace NinjaTrader.Core
{
    public static class Globals
    {
        public static Dispatcher RandomDispatcher
        {
            get { return Dispatcher.CurrentDispatcher; }
        }
    }
}
namespace NinjaTrader.Cbi
{
    public enum Mode { Live, Simulation }
    public enum ConnectionStatus { Disconnected, Connected, ConnectionLost }
    public enum Currency { UsDollar }
    public enum AccountItem { CashValue, NetLiquidation, RealizedProfitLoss, UnrealizedProfitLoss }
    public enum MarketPosition { Flat, Long, Short }
    public enum OrderState { Unknown, Working, PartFilled, Submitted, Accepted, CancelPending, Filled, Cancelled, Rejected }
    public sealed class ConnectionOptions
    {
        public string Name { get; set; }
        public Mode Mode { get; set; } = Mode.Simulation;
    }
    public sealed class Connection
    {
        public ConnectionOptions Options { get; set; } = new ConnectionOptions();
        public ConnectionStatus Status { get; set; }
        public ConnectionStatus PriceStatus { get; set; }
    }
    public sealed class Position
    {
        public MarketPosition MarketPosition { get; set; }
        public int Quantity { get; set; }
    }
    public sealed class Order
    {
        public OrderState OrderState { get; set; }
    }
    public sealed class Account
    {
        public static readonly IList<Account> All = new List<Account>();
        public string Name { get; set; }
        public Connection Connection { get; set; }
        public IList<Position> Positions { get; set; } = new List<Position>();
        public IList<Order> Orders { get; set; } = new List<Order>();
        public double Get(AccountItem item, Currency currency) { return 0; }
    }
}
