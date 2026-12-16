// Read-only inventory of NinjaTrader-exposed accounts.
// Broker account identifiers are NOT authenticated prop-firm milestones.
// No credentials, API selection, or order-submission implementation.
using System;
using System.Collections.Generic;
using System.Linq;

namespace PropRotation.Core
{
    public sealed class DiscoveredAccount
    {
        public string BrokerKey { get; set; }
        public string Connection { get; set; }
        public string AccountName { get; set; }
        public bool Tracked { get; set; }
        public string ProfileId { get; set; }
        public AccountStage? Stage { get; set; }
    }

    public static class AccountDiscovery
    {
        public static string ConnectionOf(string brokerKey)
        {
            if(String.IsNullOrWhiteSpace(brokerKey)) return "UNKNOWN CONNECTION";
            int i=brokerKey.LastIndexOf(" :: ",StringComparison.Ordinal);
            return i<0 ? "UNKNOWN CONNECTION" : brokerKey.Substring(0,i).Trim();
        }

        public static string AccountOf(string brokerKey)
        {
            if(String.IsNullOrWhiteSpace(brokerKey)) return "";
            int i=brokerKey.LastIndexOf(" :: ",StringComparison.Ordinal);
            return i<0 ? brokerKey.Trim() : brokerKey.Substring(i+4).Trim();
        }

        // Stable key from NinjaTrader connection + broker account identity.
        // Different connections may contain identically named accounts.
        // Only canonical LOCAL Sim### aliases collapse on display-name change.
        public static List<DiscoveredAccount> Discover(
            IEnumerable<string> listedKeys, IEnumerable<AccountRecord> savedAccounts)
        {
            if(listedKeys==null) throw new ArgumentNullException("listedKeys");
            if(savedAccounts==null) throw new ArgumentNullException("savedAccounts");
            var saved=savedAccounts.ToArray();
            return listedKeys.Where(k=>!String.IsNullOrWhiteSpace(k))
                .GroupBy(BrokerIdentity.Canonical,StringComparer.OrdinalIgnoreCase)
                .Select(g=>g.First())
                .Select(key=>{
                    var known=saved.FirstOrDefault(a=>
                        a.Status!=AccountStatus.Closed &&
                        BrokerIdentity.Same(a.BrokerAccountId,key));
                    return new DiscoveredAccount {
                        BrokerKey=key, Connection=ConnectionOf(key),
                        AccountName=AccountOf(key),
                        Tracked=known!=null,
                        ProfileId=known==null ? null : known.ProfileId,
                        Stage=known==null ? (AccountStage?)null : known.Stage
                    };
                })
                .OrderBy(x=>x.Connection,StringComparer.OrdinalIgnoreCase)
                .ThenBy(x=>x.AccountName,StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // Only explicit operator selection may produce registrations.
        // A connection is just the transport; the firm template is separate.
        // The engine persists each record and ALWAYS forces PAUSED.
        public static List<AccountRecord> PrepareDisabled(
            IEnumerable<DiscoveredAccount> selected, string profileId,
            AccountStage stage)
        {
            if(String.IsNullOrWhiteSpace(profileId))
                throw new ArgumentException("Select a firm and plan.");
            if(selected==null) throw new ArgumentNullException("selected");
            return selected.Where(x=>x!=null && !x.Tracked)
                .GroupBy(x=>BrokerIdentity.Canonical(x.BrokerKey),
                    StringComparer.OrdinalIgnoreCase)
                .Select(group=>{
                    var a=group.First();
                    return new AccountRecord {
                        Id="TRACK-"+Guid.NewGuid().ToString("N"),
                        BrokerAccountId=a.BrokerKey, ProfileId=profileId,
                        Stage=stage, Status=AccountStatus.Paused,
                        ManuallyEnabled=false, LocalSimApproved=false,
                        BrokerConnected=false, BrokerReconciled=false,
                        BrokerDataAuthoritative=false,
                        BrokerPermittedMicroContracts=0, OpenSide=TradeSide.Flat
                    };
                }).ToList();
        }
    }
}
