// PropRotation/NinjaTrader/PropRotationObserverAddOn.cs
// READ-ONLY NinjaTrader 8 AddOn INTEGRATION SCAFFOLD.
// There is NO broker order creation, submission, cancellation or flattening.
// The observer does not arm account routing and does not bind accounts to
// PropRotation.Core. NEVER treat it as a production Tradovate adapter.
// Compile in NinjaTrader 8 only after reviewing the target NT8 API version.

using System;
using System.Collections.Generic;
using NinjaTrader.Cbi;
using NinjaTrader.NinjaScript;

namespace NinjaTrader.NinjaScript.AddOns
{
    public class PropRotationObserverAddOn : AddOnBase
    {
        private readonly List<Account> subscribedAccounts = new List<Account>();
        private readonly object accountLock = new object();

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "Prop Rotation Observer (Read Only)";
                Description = "Account update observer for future prop rotation integration. NO ORDER SUBMISSION.";
            }
            else if (State == State.Active)
            {
                Account.AccountStatusUpdate += OnStatus;
                SubscribeExistingAccounts();
                Trace("Observer active. Execution remains disabled.");
            }
            else if (State == State.Terminated)
            {
                Account.AccountStatusUpdate -= OnStatus;
                Unsubscribe();
            }
        }

        private static void Trace(string message)
        {
            NinjaTrader.Code.Output.Process(
                "[PROP_ROTATION_OBSERVER] " + message,
                NinjaTrader.Code.PrintTo.OutputTab1);
        }

        private void SubscribeExistingAccounts()
        {
            lock (accountLock)
            {
                lock (Account.All)
                {
                    foreach (Account account in Account.All)
                    {
                        if (subscribedAccounts.Contains(account)) continue;
                        account.AccountItemUpdate += OnItem;
                        account.ExecutionUpdate += OnExecution;
                        account.OrderUpdate += OnOrder;
                        account.PositionUpdate += OnPosition;
                        subscribedAccounts.Add(account);
                        Trace("Subscribed: " + account.Name);
                    }
                }
            }
        }

        private void Unsubscribe()
        {
            lock (accountLock)
            {
                foreach (Account account in subscribedAccounts)
                {
                    account.AccountItemUpdate -= OnItem;
                    account.ExecutionUpdate -= OnExecution;
                    account.OrderUpdate -= OnOrder;
                    account.PositionUpdate -= OnPosition;
                }
                subscribedAccounts.Clear();
            }
        }

        private void OnStatus(object sender, AccountStatusEventArgs e)
        {
            // Accounts may appear after an initial AddOn activation.
            SubscribeExistingAccounts();
        }

        private void OnItem(object sender, AccountItemEventArgs e)
        {
            // Intentionally do not propagate account values to executable
            // risk without a reconciliation adapter and firm policy data.
        }

        private void OnOrder(object sender, OrderEventArgs e)
        {
            if (e.OrderState == OrderState.Rejected)
                Trace("ORDER REJECTION observed: " + e.Order.Name);
        }

        private void OnExecution(object sender, ExecutionEventArgs e)
        {
            // A production adapter must handle duplicate/amended fills,
            // partial fills, timestamps, protective OCO orders and replay.
        }

        private void OnPosition(object sender, PositionEventArgs e)
        {
            Trace("Position update observed: "
                + e.Position.Instrument.FullName + " "
                + e.MarketPosition + " qty=" + e.Quantity);
        }
    }
}
