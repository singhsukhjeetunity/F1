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
    public sealed class Account
    {
        public static readonly IList<Account> All = new List<Account>();
        public string Name { get; set; }
    }
}
