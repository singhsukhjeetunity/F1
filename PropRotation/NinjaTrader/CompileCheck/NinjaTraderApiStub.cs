// Build-only stubs to typecheck the portable WPF portions of the AddOn.
// NOT NinjaTrader SDK. A passing build does NOT establish NT8 compatibility.
using System.Collections.Generic;
using System.Linq;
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
    public class NTTabPage : ContentControl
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
    public sealed class GeneralOptionsStub
    {
        public System.TimeZoneInfo TimeZoneInfo { get; set; } =
            System.TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
    }
    public static class Globals
    {
        public static GeneralOptionsStub GeneralOptions { get; } =
            new GeneralOptionsStub();
        public static System.DateTime MaxDate { get { return System.DateTime.MaxValue; } }
        public static Dispatcher RandomDispatcher
        {
            get { return Dispatcher.CurrentDispatcher; }
        }
    }
}
namespace NinjaTrader.Cbi
{
    public enum Mode { Live, Simulation }
    public enum Provider { Simulator, Broker }
    // Real NT8 also declares AccountStatus in NinjaTrader.Cbi.
    // Include it so a future unqualified core AccountStatus use fails CI.
    public enum AccountStatus { Connected, Disconnected, Unknown }
    public enum ConnectionStatus { Disconnected, Connected, ConnectionLost }
    public enum Currency { UsDollar }
    public enum AccountItem { CashValue, NetLiquidation, RealizedProfitLoss, UnrealizedProfitLoss }
    public enum MarketPosition { Flat, Long, Short }
    public enum OrderState { Initialized, Unknown, Working, PartFilled, Submitted, Accepted, CancelPending, Filled, Cancelled, Rejected }
    public enum OrderAction { Buy, Sell, SellShort, BuyToCover }
    public enum OrderType { Market, Limit, StopMarket }
    public enum OrderEntry { Automated, Manual }
    public enum TimeInForce { Day, Gtc }
    public sealed class CustomOrder { }
    public sealed class MasterInstrument
    {
        public string Name { get; set; } = "MNQ";
        public double PointValue { get; set; } = 2.0;
        public double TickSize { get; set; } = 0.25;
        public System.DateTime GetNextExpiry(System.DateTime date)
        {
            // Stub-only quarterly calendar, NOT official exchange calendar.
            // Real NT8 delegates to the installed rollover table.
            int[] months = { 3, 6, 9, 12 };
            foreach(int year in new[] { date.Year, date.Year+1 })
                foreach(int month in months)
                {
                    System.DateTime expiry=new System.DateTime(year,month,1)
                        .AddMonths(1).AddDays(-1);
                    if(date.Date < expiry.AddDays(-12))
                        return expiry;
                }
            throw new System.InvalidOperationException("No expiry");
        }
    }
    public sealed class Instrument
    {
        public static bool MonthNameOnly { get; set; }
        public string FullName { get; set; } = "MNQ 03-27";
        public MasterInstrument MasterInstrument { get; set; } = new MasterInstrument();
        public static Instrument GetInstrument(string name)
        {
            // Match the user's real NT8 AddOn environment where the bare
            // futures master name may NOT be an Instrument instance.
            if (name == "MNQ" || name == null || name.Length < 7)
                return null;
            if (!name.StartsWith("MNQ ", System.StringComparison.Ordinal))
                return null;
            bool letters=name.Length>4 && System.Char.IsLetter(name[4]);
            if (MonthNameOnly != letters) return null;
            return new Instrument { FullName = name };
        }
    }
    public sealed class ConnectionOptions
    {
        public string Name { get; set; } = "Simulation";
        public Mode Mode { get; set; } = Mode.Simulation;
    }
    public sealed class Connection
    {
        public ConnectionOptions Options { get; set; } = new ConnectionOptions();
        public ConnectionStatus Status { get; set; } = ConnectionStatus.Connected;
        public ConnectionStatus PriceStatus { get; set; } = ConnectionStatus.Connected;
    }
    public sealed class Position
    {
        public MarketPosition MarketPosition { get; set; }
        public int Quantity { get; set; }
        public Instrument Instrument { get; set; } = new Instrument();
    }
    public sealed class Order
    {
        public OrderState OrderState { get; set; } = OrderState.Initialized;
        public string OrderId { get; set; } = System.Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public Instrument Instrument { get; set; }
        public OrderAction OrderAction { get; set; }
        public OrderType OrderType { get; set; }
        public int Quantity { get; set; }
        public double LimitPrice { get; set; }
        public double StopPrice { get; set; }
        public string Oco { get; set; }
    }
    public sealed class OrderEventArgs : System.EventArgs
    {
        public Order Order { get; set; }
        public OrderState OrderState { get; set; }
    }
    public sealed class Execution
    {
        public Order Order { get; set; }
        public Account Account { get; set; }
        public Instrument Instrument { get; set; }
        public string Name { get; set; }
        public string ExecutionId { get; set; } = System.Guid.NewGuid().ToString("N");
        public double Price { get; set; }
        public int Quantity { get; set; }
    }
    public sealed class ExecutionEventArgs : System.EventArgs
    {
        public Execution Execution { get; set; }
        public int Quantity { get; set; }
        public double Price { get; set; }
    }
    public sealed class Account
    {
        public static readonly IList<Account> All = new List<Account>();
        // Account-level provider is NOT the data connection's Mode.
        public Provider Provider { get; set; } = Provider.Simulator;
        public string Name { get; set; }
        public Connection Connection { get; set; }
        public IList<Position> Positions { get; set; } = new List<Position>();
        public IList<Order> Orders { get; set; } = new List<Order>();
        public event System.EventHandler<OrderEventArgs> OrderUpdate;
        public event System.EventHandler<ExecutionEventArgs> ExecutionUpdate;
        public double Cash { get; set; } = 25000;
        public double SimEntryPrice { get; set; } = 20000;
        public double SimFlattenPrice { get; set; } = 20010;
        public bool SimFlattenWithoutOrder { get; set; } = false;
        public bool SimFlattenRejected { get; set; } = false;
        public int SimFlattenRequests { get; private set; }
        public double Get(AccountItem item, Currency currency)
        {
            return item == AccountItem.CashValue || item == AccountItem.NetLiquidation
                ? Cash : 0;
        }
        public Order CreateOrder(Instrument instrument, OrderAction action,
            OrderType type, OrderEntry entry, TimeInForce tif,
            int qty, double limit, double stop, string oco, string name,
            System.DateTime expiry, CustomOrder custom)
        {
            return new Order { Instrument=instrument, OrderAction=action,
                OrderType=type, Quantity=qty, LimitPrice=limit,
                StopPrice=stop, Oco=oco, Name=name };
        }
        public void Submit(System.Collections.Generic.IEnumerable<Order> orders)
        {
            foreach (Order order in orders)
            {
                Orders.Add(order);
                order.OrderState = OrderState.Working;
                OrderUpdate?.Invoke(this, new OrderEventArgs
                {
                    Order=order, OrderState=order.OrderState
                });
            }
        }
        public void Flatten(System.Collections.Generic.ICollection<Instrument> instruments)
        {
            SimFlattenRequests++;
            if (SimFlattenRejected)
                throw new System.InvalidOperationException(
                    "Simulated broker rejected emergency Flatten request");
            // NinjaTrader cancels the existing protective orders, then
            // reports a *new* market order/Execution with Name == "Close".
            // Simulate that sequence instead of mutating entry fills.
            foreach (Order o in Orders.ToArray())
            {
                if (!instruments.Any(i => i.FullName == o.Instrument.FullName))
                    continue;
                if (o.OrderState == OrderState.Filled ||
                    o.OrderState == OrderState.Cancelled ||
                    o.OrderState == OrderState.Rejected) continue;
                o.OrderState = OrderState.Cancelled;
                OrderUpdate?.Invoke(this, new OrderEventArgs
                {
                    Order=o,OrderState=o.OrderState
                });
            }
            foreach (Position p in Positions.ToArray())
            {
                if (p.MarketPosition == MarketPosition.Flat || p.Quantity < 1 ||
                    !instruments.Any(i => i.FullName == p.Instrument.FullName))
                    continue;
                var close = new Order
                {
                    Name = "Close", Instrument = p.Instrument,
                    OrderAction = p.MarketPosition == MarketPosition.Long
                        ? OrderAction.Sell : OrderAction.BuyToCover,
                    OrderType = OrderType.Market, Quantity = p.Quantity,
                    OrderState = OrderState.Working
                };
                Orders.Add(close);
                if (SimFlattenWithoutOrder)
                {
                    // Official NT8 docs: some execution events omit
                    // Execution.Order. Name, Account and Instrument remain.
                    close.OrderState = OrderState.Filled;
                    ExecutionUpdate?.Invoke(this, new ExecutionEventArgs
                    {
                        Execution = new Execution
                        {
                            Account = this, Instrument = p.Instrument,
                            Name = "Close", Order = null,
                            Quantity = p.Quantity, Price = SimFlattenPrice
                        },
                        Quantity = p.Quantity, Price = SimFlattenPrice
                    });
                    OrderUpdate?.Invoke(this, new OrderEventArgs
                    {
                        Order = close, OrderState = close.OrderState
                    });
                }
                else
                    SimFill(close, p.Quantity, SimFlattenPrice);
                double direction = p.MarketPosition == MarketPosition.Long ? 1 : -1;
                Cash += (SimFlattenPrice-SimEntryPrice) * direction *
                    p.Quantity * p.Instrument.MasterInstrument.PointValue;
                Positions.Remove(p);
            }
        }
        public void SimFill(Order o, int qty, double price)
        {
            var execution = new Execution
            {
                Order = o, Account = this, Instrument = o.Instrument,
                Name = o.Name, Quantity = qty, Price = price
            };
            o.OrderState = qty==o.Quantity ? OrderState.Filled : OrderState.PartFilled;
            ExecutionUpdate?.Invoke(this,new ExecutionEventArgs {
                Execution=execution,Quantity=qty,Price=price
            });
            OrderUpdate?.Invoke(this,new OrderEventArgs {
                Order=o,OrderState=o.OrderState
            });
        }
    }
}
