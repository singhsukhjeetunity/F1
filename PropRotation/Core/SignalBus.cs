// PropRotation/Core/SignalBus.cs
// In-process NinjaTrader signal adapter boundary. NO BROKER ORDERS.
// Publishers must be signal-only and must not independently enter trades.
using System;

namespace PropRotation.Core
{
    public sealed class SignalAuditEntry
    {
        public string Id { get; set; }
        public string Strategy { get; set; }
        public string Instrument { get; set; }
        public string Day { get; set; }
        public string Direction { get; set; }
        public DateTime SignalUtc { get; set; }
        public decimal StopPoints { get; set; }
        public decimal TargetPoints { get; set; }
        public string Result { get; set; }
        public SignalAuditEntry()
        {
            Id = ""; Strategy = ""; Instrument = ""; Day = "";
            Direction = ""; Result = "";
        }
    }

    public static class SignalBus
    {
        // Event delivery runs on the source's NinjaScript thread; receivers
        // MUST marshal WPF access to the window dispatcher.
        public static event EventHandler<SignalEventArgs> SignalPublished;

        public static void Publish(TradeSignal signal)
        {
            if (signal == null || String.IsNullOrWhiteSpace(signal.Id)
                || String.IsNullOrWhiteSpace(signal.StrategyId)
                || signal.CreatedUtc.Kind != DateTimeKind.Utc
                || signal.StopPoints <= 0 || signal.TargetPoints <= 0
                || signal.TickSize <= 0 || signal.PointValue <= 0
                || signal.Direction == TradeSide.Flat)
                throw new ArgumentException("Signal envelope incomplete");
            EventHandler<SignalEventArgs> listeners = SignalPublished;
            if (listeners == null) return;
            var args = new SignalEventArgs(signal);
            foreach (Delegate handler in listeners.GetInvocationList())
            {
                // A telemetry plugin must never cause a strategy to bypass
                // its own safety checks or enter an unintended trade.
                try { ((EventHandler<SignalEventArgs>)handler)(null, args); }
                catch (Exception) { /* publisher is signal-only */ }
            }
        }
    }
}
