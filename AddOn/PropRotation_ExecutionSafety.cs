// PropRotation/Core/ExecutionSafety.cs
// Durable execution-state model for a FUTURE verified broker gateway.
// Pure .NET; no NT8 SDK, no order transmission. Fail-closed on every
// uncertain state, partial fill without coverage, or reconnect gap.
using System;
using System.Collections.Generic;
using System.Linq;

namespace PropRotation.Core
{
    public enum EntryLifecycle
    {
        Reserved, Submitted, PartFilled, Filled, Rejected,
        Cancelled, BrokerUnknown, ClosedVerified
    }

    public sealed class EntryProtectionRecord
    {
        public string ReservationId { get; set; }
        public string AccountId { get; set; }
        public string Instrument { get; set; }
        public string BrokerEntryId { get; set; }
        public string StopOrderId { get; set; }
        public string TargetOrderId { get; set; }
        // Durable cash before entry submission. Required for verified settlement
        // after an AddOn/process restart; older records lack this evidence.
        public decimal StartingCash { get; set; }
        // Durable, priced broker executions. CashValue deltas alone can
        // include deposits, withdrawals, fees and unrelated manual fills.
        public decimal EntryFillNotional { get; set; }
        public decimal ExitFillNotional { get; set; }
        public int ExitFilledContracts { get; set; }
        public List<string> ExitExecutionIds { get; set; }
        public int RequestedContracts { get; set; }
        public int FilledContracts { get; set; }
        public int StopCoveredContracts { get; set; }
        public int TargetCoveredContracts { get; set; }
        public bool ProtectionAcceptedByBroker { get; set; }
        public bool PositionFlatVerified { get; set; }
        public bool BrokerOrdersTerminalVerified { get; set; }
        public bool Disconnected { get; set; }
        public bool ReconciliationRequired { get; set; }
        public EntryLifecycle Lifecycle { get; set; }
        public DateTime LastEventUtc { get; set; }
        public List<string> ExecutionIds { get; set; }
        public EntryProtectionRecord()
        {
            ReservationId = ""; AccountId = ""; Instrument = "";
            BrokerEntryId = ""; StopOrderId = ""; TargetOrderId = "";
            ExecutionIds = new List<string>();
            ExitExecutionIds = new List<string>();
            ReconciliationRequired = true;
            Lifecycle = EntryLifecycle.Reserved;
        }
        public bool Protected
        {
            get
            {
                return FilledContracts > 0
                    && StopCoveredContracts >= FilledContracts
                    && TargetCoveredContracts >= FilledContracts
                    && ProtectionAcceptedByBroker
                    && !Disconnected && !ReconciliationRequired;
            }
        }
        public bool RequiresImmediateOperatorAttention
        {
            get
            {
                return Disconnected || ReconciliationRequired
                    || (FilledContracts > 0 &&
                        (!ProtectionAcceptedByBroker
                            || StopCoveredContracts < FilledContracts
                            || TargetCoveredContracts < FilledContracts));
            }
        }
    }

    public static class ExecutionSafety
    {
        public static EntryProtectionRecord Reserve(
            Reservation reservation, DateTime utc)
        {
            if (reservation == null || reservation.Contracts < 1 ||
                String.IsNullOrWhiteSpace(reservation.Id)
                || String.IsNullOrWhiteSpace(reservation.AccountId)
                || utc.Kind != DateTimeKind.Utc)
                throw new ArgumentException("Incomplete protected entry reservation");
            return new EntryProtectionRecord
            {
                ReservationId = reservation.Id,
                AccountId = reservation.AccountId,
                RequestedContracts = reservation.Contracts,
                Lifecycle = EntryLifecycle.Reserved,
                LastEventUtc = utc,
                ReconciliationRequired = true // until broker confirms matching orders
            };
        }

        public static void Accepted(EntryProtectionRecord record,
            string brokerEntryId, DateTime utc)
        {
            Ensure(record, utc);
            if (record.Lifecycle != EntryLifecycle.Reserved ||
                String.IsNullOrWhiteSpace(brokerEntryId))
                throw new InvalidOperationException("Unexpected broker entry acceptance");
            record.BrokerEntryId = brokerEntryId;
            record.Lifecycle = EntryLifecycle.Submitted;
            record.LastEventUtc = utc;
        }

        public static void EntryFill(EntryProtectionRecord record,
            string executionId, int incrementalContracts, DateTime utc)
        {
            Ensure(record, utc);
            if (record.Lifecycle == EntryLifecycle.ClosedVerified
                || record.Lifecycle == EntryLifecycle.Rejected
                || record.Lifecycle == EntryLifecycle.Cancelled)
                throw new InvalidOperationException("Fill after terminal entry state");
            if (String.IsNullOrWhiteSpace(executionId)
                || incrementalContracts < 1)
                throw new ArgumentException("Invalid fill event");
            if (record.ExecutionIds.Contains(executionId))
                return; // exchange/event retry, not another fill
            if (record.FilledContracts + incrementalContracts > record.RequestedContracts)
                throw new InvalidOperationException("Entry overfill: halt/reconcile");
            record.ExecutionIds.Add(executionId);
            record.FilledContracts += incrementalContracts;
            record.Lifecycle = record.FilledContracts == record.RequestedContracts
                ? EntryLifecycle.Filled : EntryLifecycle.PartFilled;
            record.ReconciliationRequired = true;
            record.ProtectionAcceptedByBroker = false;
            record.LastEventUtc = utc;
        }

        public static void ConfirmProtection(EntryProtectionRecord record,
            string stopId, string targetId,
            int stopCovered, int targetCovered, DateTime utc)
        {
            Ensure(record, utc);
            if (record.FilledContracts < 1
                || String.IsNullOrWhiteSpace(stopId)
                || String.IsNullOrWhiteSpace(targetId)
                || stopId == targetId
                || stopCovered < record.FilledContracts
                || targetCovered < record.FilledContracts
                || stopCovered > record.RequestedContracts
                || targetCovered > record.RequestedContracts
                || record.Disconnected)
                throw new InvalidOperationException("Incomplete broker-verified OCO protection");
            record.StopOrderId = stopId;
            record.TargetOrderId = targetId;
            record.StopCoveredContracts = stopCovered;
            record.TargetCoveredContracts = targetCovered;
            record.ProtectionAcceptedByBroker = true;
            record.ReconciliationRequired = false;
            record.LastEventUtc = utc;
        }

        public static void RejectOrUnknown(EntryProtectionRecord record,
            bool rejected, DateTime utc)
        {
            Ensure(record, utc);
            record.ReconciliationRequired = true;
            record.ProtectionAcceptedByBroker = false;
            record.Lifecycle = rejected ? EntryLifecycle.Rejected
                : EntryLifecycle.BrokerUnknown;
            record.LastEventUtc = utc;
        }

        public static void ConnectionLost(EntryProtectionRecord record,
            DateTime utc)
        {
            Ensure(record, utc);
            record.Disconnected = true;
            record.ReconciliationRequired = true;
            record.ProtectionAcceptedByBroker = false;
            record.Lifecycle = EntryLifecycle.BrokerUnknown;
            record.LastEventUtc = utc;
        }

        public static void ConfirmFullyClosed(EntryProtectionRecord record,
            bool flat, bool allOrdersTerminal, DateTime utc)
        {
            Ensure(record, utc);
            if (!flat || !allOrdersTerminal || record.Disconnected)
                throw new InvalidOperationException(
                    "Cannot release reservation with open exposure or unknown orders");
            record.PositionFlatVerified = true;
            record.BrokerOrdersTerminalVerified = true;
            record.ReconciliationRequired = false;
            record.Lifecycle = EntryLifecycle.ClosedVerified;
            record.LastEventUtc = utc;
        }

        private static void Ensure(EntryProtectionRecord record, DateTime utc)
        {
            if (record == null || utc.Kind != DateTimeKind.Utc ||
                utc < record.LastEventUtc)
                throw new InvalidOperationException("Out-of-order/invalid broker state transition");
        }
    }
}
