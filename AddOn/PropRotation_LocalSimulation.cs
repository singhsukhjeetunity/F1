// SIM-only account snapshot: a local NinjaTrader SIM broker, not a firm feed.
// No live execution path consumes this model. Opaque account identity must be
// verified by the NT8 adapter BEFORE invoking ReconcileLocalSim.
using System;

namespace PropRotation.Core
{
    public sealed class LocalSimulationSnapshot
    {
        public string AccountId { get; set; }
        public DateTime AsOfUtc { get; set; }
        public bool LocalSimulatorVerified { get; set; }
        public bool Connected { get; set; }
        public bool Complete { get; set; }
        public decimal Cash { get; set; }
        public decimal Equity { get; set; }
        public int Positions { get; set; }
        public int WorkingOrders { get; set; }
        public int UnknownOrders { get; set; }
        public TradeSide PositionSide { get; set; }
        public string PositionExposureGroup { get; set; }
        public LocalSimulationSnapshot()
        {
            AccountId = "";
            PositionExposureGroup = "";
            PositionSide = TradeSide.Flat;
        }
    }
}
