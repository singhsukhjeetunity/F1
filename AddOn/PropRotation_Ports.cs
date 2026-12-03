// PropRotation/Core/Ports.cs
// Broker and strategy interfaces. Live implementations are NOT supplied.
// These abstractions keep strategy signals independent of allocation logic.
using System;
using System.Collections.Generic;

namespace PropRotation.Core
{
    public sealed class SignalEventArgs : EventArgs
    {
        public TradeSignal Signal { get; set; }
        public SignalEventArgs() { }
        public SignalEventArgs(TradeSignal signal) { Signal = signal; }
    }

    public interface ISignalSource
    {
        event EventHandler<SignalEventArgs> SignalReady;
        // Implementations MUST emit stable IDs, completed-candle metadata,
        // original stop/target distances, not broker Entry orders.
    }

    public sealed class BrokerHealthSnapshot
    {
        public string AccountId { get; set; }
        public DateTime AsOfUtc { get; set; }
        public bool ConnectionVerified { get; set; }
        public bool FirmStateVerified { get; set; }
        public bool TradingRestrictionsVerified { get; set; }
        public bool AccountCapacityVerified { get; set; }
        public decimal Balance { get; set; }
        public decimal Equity { get; set; }
        public decimal RealizedPnl { get; set; }
        public decimal UnrealizedPnl { get; set; }
        public decimal DrawdownFloor { get; set; }
        public int FirmMaxContracts { get; set; }
        public List<BrokerPositionSummary> Positions { get; set; }
        public List<BrokerOrderSummary> WorkingOrders { get; set; }
        public BrokerHealthSnapshot()
        {
            AccountId = "";
            Positions = new List<BrokerPositionSummary>();
            WorkingOrders = new List<BrokerOrderSummary>();
        }
    }

    public sealed class BrokerOrderSummary
    {
        public string BrokerOrderId { get; set; }
        public string ReservationId { get; set; }
        public string Instrument { get; set; }
        public int OriginalContracts { get; set; }
        public int FilledContracts { get; set; }
        public bool ProtectiveStopVerified { get; set; }
        public bool TargetOcoVerified { get; set; }
        public BrokerOrderSummary()
        {
            BrokerOrderId = ""; ReservationId = ""; Instrument = "";
        }
    }

    public sealed class BrokerPositionSummary
    {
        public string Instrument { get; set; }
        public TradeSide Side { get; set; }
        public int Contracts { get; set; }
        public string ReservationId { get; set; }
        public BrokerPositionSummary()
        {
            Instrument = ""; ReservationId = "";
        }
    }

    public interface IBrokerSnapshotProvider
    {
        // Must include ALL broker positions and working orders, including
        // manual orders and orders from other NT8 scripts, not only own fills.
        BrokerHealthSnapshot GetAuthoritativeSnapshot(string brokerAccountId);
    }

    public sealed class OrderSubmissionResult
    {
        public string ReservationId { get; set; }
        public string BrokerEntryOrderId { get; set; }
        public bool AcceptedByBroker { get; set; }
        public bool ProtectionVerified { get; set; }
        public bool OutcomeUncertain { get; set; }
        public string Explanation { get; set; }
        public OrderSubmissionResult()
        {
            ReservationId = ""; BrokerEntryOrderId = ""; Explanation = "";
            OutcomeUncertain = true;
        }
    }

    public interface IExecutionGateway
    {
        // This interface is only a future integration boundary.
        // A safe real implementation needs durable idempotency, exact
        // fill quantity, server-side stop + target OCO reconciliation.
        OrderSubmissionResult SubmitProtected(
            Reservation reservation, TradeSignal originalSignal);
        bool RequestCancel(string accountId, string brokerOrderId);
        bool RequestEmergencyFlatten(string accountId);
    }

    public sealed class DisabledExecutionGateway : IExecutionGateway
    {
        private static InvalidOperationException Disabled()
        {
            return new InvalidOperationException(
                "LIVE EXECUTION IS DISABLED. Broker reconciliation, OCO protection, "
                + "prop-firm account permissions and NT8 Sim101 tests required.");
        }

        public OrderSubmissionResult SubmitProtected(
            Reservation reservation, TradeSignal originalSignal)
        {
            throw Disabled();
        }
        public bool RequestCancel(string accountId, string brokerOrderId)
        {
            throw Disabled();
        }
        public bool RequestEmergencyFlatten(string accountId)
        {
            throw Disabled();
        }
    }
}
