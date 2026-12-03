// Build-only stubs to typecheck the portable WPF portions of the AddOn.
// NOT NinjaTrader SDK. A passing build does NOT establish NT8 compatibility.
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace NinjaTrader.NinjaScript
{
    public enum State { SetDefaults, Active, Terminated }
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
    public sealed class Connection
    {
        public string Name { get; set; }
    }
    public sealed class Account
    {
        public static readonly IList<Account> All = new List<Account>();
        public string Name { get; set; }
        public Connection Connection { get; set; }
    }
}
