// PropRotation/NinjaTrader/ReadOnlyAccountTelemetry.cs
// OFFICIAL NinjaTrader Account API, READ ONLY. No order entry, cancel,
// flatten, or permission to infer the prop firm's loss threshold.
// Values shown as broker-reported, never upgraded to firm-verified risk.
using System;
using System.Linq;
using NinjaTrader.Cbi;

namespace NinjaTrader.NinjaScript.AddOns
{
    public sealed class ObservedAccount
    {
        public string Key { get; set; }
        public bool OrderFeedConnected { get; set; }
        public bool PriceFeedConnected { get; set; }
        public bool SnapshotRead { get; set; }
        public DateTime CapturedUtc { get; set; }
        public decimal Cash { get; set; }
        public decimal NetLiquidation { get; set; }
        public decimal Realized { get; set; }
        public decimal Unrealized { get; set; }
        public int Positions { get; set; }
        public PropRotation.Core.TradeSide PositionSide { get; set; }
        public string PositionExposureGroup { get; set; }
        public bool CandidateLocalSim { get; set; }
        public int WorkingOrders { get; set; }
        public int UnknownOrders { get; set; }
        public string Error { get; set; }
        public ObservedAccount() { Key = ""; Error = ""; PositionExposureGroup = ""; }
    }

    public static class ReadOnlyAccountTelemetry
    {
        public static string Key(Account account)
        {
            if (account == null) return "";
            string connection = account.Connection == null ||
                account.Connection.Options == null
                ? "NO_CONNECTION" : account.Connection.Options.Name;
            return connection + " :: " + account.Name;
        }

        // The NT8 data connection display name can change independently
        // of the local simulator account. Never allow that to create a
        // fresh daily-trade identity or lose a persisted Sim### mapping.
        // Non-SIM names remain strict, exact broker keys.
        private static string LocalSimName(string key)
        {
            if(String.IsNullOrWhiteSpace(key)) return "";
            int split=key.LastIndexOf(" :: ",StringComparison.Ordinal);
            if(split<0) return "";
            string name=key.Substring(split+4).Trim();
            if(name.Length<6 || name.Length>40 ||
                !name.StartsWith("Sim",StringComparison.OrdinalIgnoreCase) ||
                !name.Substring(3).All(c=>c>='0' && c<='9'))
                return "";
            return name;
        }

        public static string CanonicalAccountIdentity(string brokerKey)
        {
            string local=LocalSimName(brokerKey);
            return local.Length>0 ? "LOCAL-SIM::"+
                local.ToUpperInvariant() : brokerKey;
        }

        public static bool SameAccountIdentity(string first,string second)
        {
            return String.Equals(first,second,StringComparison.Ordinal) ||
                (!String.IsNullOrWhiteSpace(first) &&
                 !String.IsNullOrWhiteSpace(second) &&
                 String.Equals(CanonicalAccountIdentity(first),
                    CanonicalAccountIdentity(second),
                    StringComparison.OrdinalIgnoreCase));
        }

        public static Account ResolveAccount(string requestedKey)
        {
            lock(Account.All)
            {
                Account exact=Account.All.FirstOrDefault(x=>
                    Key(x)==requestedKey);
                if(exact!=null) return exact;
                string sim=LocalSimName(requestedKey);
                if(sim.Length==0) return null;
                var matching=Account.All.Where(x=>
                    x.Provider==Provider.Simulator &&
                    String.Equals(x.Name,sim,
                        StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                // Ambiguous same-number accounts FAIL CLOSED.
                return matching.Length==1 ? matching[0] : null;
            }
        }

        public static ObservedAccount Snapshot(string accountKey)
        {
            var result = new ObservedAccount { Key = accountKey };
            try
            {
                Account account=ResolveAccount(accountKey);
                if (account == null)
                {
                    result.Error = "Account not listed by NinjaTrader";
                    return result;
                }
                // NinjaTrader local SIM names are system-prefixed "Sim".
                // Name is only one layer of defense: explicit account opt-in,
                // broker snapshot validation, and SIM-only engine also apply.
                // Local simulator accounts are identified by the
                // account provider, NOT market-data connection Mode.
                result.CandidateLocalSim = account.Provider == Provider.Simulator
                    && account.Name != null
                    && account.Name.StartsWith("Sim",
                        StringComparison.OrdinalIgnoreCase)
                    && account.Name.Length >= 6 && account.Name.Length <= 40
                    && account.Name.Substring(3).All(c => c >= '0' && c <= '9');
                result.OrderFeedConnected = account.Connection != null
                    && account.Connection.Status == ConnectionStatus.Connected;
                result.PriceFeedConnected = account.Connection != null
                    && account.Connection.PriceStatus == ConnectionStatus.Connected;
                // Avoid misrepresenting stale/broker-disconnected account values.
                if (!result.OrderFeedConnected || !result.PriceFeedConnected)
                {
                    result.Error = "Price or order feed disconnected";
                    return result;
                }
                result.Cash = Checked(account.Get(AccountItem.CashValue, Currency.UsDollar));
                result.NetLiquidation = Checked(account.Get(
                    AccountItem.NetLiquidation, Currency.UsDollar));
                result.Realized = Checked(account.Get(
                    AccountItem.RealizedProfitLoss, Currency.UsDollar));
                result.Unrealized = Checked(account.Get(
                    AccountItem.UnrealizedProfitLoss, Currency.UsDollar));
                lock (account.Positions)
                {
                    var open = account.Positions.Where(p =>
                        p.MarketPosition != MarketPosition.Flat && p.Quantity != 0).ToArray();
                    result.Positions = open.Length;
                    if (open.Length == 1 && open[0].Instrument != null)
                    {
                        result.PositionSide = open[0].MarketPosition == MarketPosition.Long
                            ? PropRotation.Core.TradeSide.Long
                            : PropRotation.Core.TradeSide.Short;
                        string symbol = open[0].Instrument.MasterInstrument.Name;
                        result.PositionExposureGroup =
                            (symbol == "MNQ" || symbol == "NQ") ? "NQ" : symbol;
                    }
                }
                lock (account.Orders)
                    foreach (Order order in account.Orders)
                    {
                        if (order.OrderState == OrderState.Unknown)
                        {
                            result.UnknownOrders++;
                            result.WorkingOrders++;
                        }
                        else if (order.OrderState != OrderState.Filled
                            && order.OrderState != OrderState.Cancelled
                            && order.OrderState != OrderState.Rejected)
                            result.WorkingOrders++;
                    }
                result.CapturedUtc = DateTime.UtcNow;
                result.SnapshotRead = true;
            }
            catch (Exception ex)
            {
                result.SnapshotRead = false;
                result.Error = "Broker snapshot failed: " + ex.Message;
            }
            return result;
        }

        private static decimal Checked(double value)
        {
            if (Double.IsNaN(value) || Double.IsInfinity(value)
                || value > (double)Decimal.MaxValue || value < (double)Decimal.MinValue)
                throw new InvalidOperationException("Invalid broker account number");
            return Convert.ToDecimal(value);
        }
    }
}
