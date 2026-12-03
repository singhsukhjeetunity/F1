// Compile-check-only fake NinjaTrader Strategy API. NEVER DEPLOY.
using System;
namespace NinjaTrader.NinjaScript
{
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class NinjaScriptPropertyAttribute : Attribute { }
    public enum StartBehavior { WaitUntilFlat }
    public abstract class Strategy
    {
        protected State State { get; set; }
        protected string Name { get; set; }
        protected string Description { get; set; }
        protected Calculate Calculate { get; set; }
        protected int BarsRequiredToTrade { get; set; }
        protected bool IsExitOnSessionCloseStrategy { get; set; }
        protected StartBehavior StartBehavior { get; set; }
        protected int BarsInProgress { get; set; }
        protected BarsPeriod BarsPeriod { get; set; } = new BarsPeriod();
        protected Instrument Instrument { get; set; } = new Instrument();
        protected double TickSize { get; set; } = 0.25;
        protected int CurrentBar { get; set; }
        protected double[] Close { get; set; } = new double[1024];
        protected double[] Open { get; set; } = new double[1024];
        protected DateTime[] Time { get; set; } = new DateTime[1024];
        protected virtual void OnStateChange() { }
        protected virtual void OnBarUpdate() { }
        protected int ToTime(DateTime time) { return time.Hour*10000+time.Minute*100+time.Second; }
        protected NinjaTrader.NinjaScript.Indicators.ATR ATR(int x) { return new NinjaTrader.NinjaScript.Indicators.ATR(); }
        protected NinjaTrader.NinjaScript.Indicators.EMA EMA(int x) { return new NinjaTrader.NinjaScript.Indicators.EMA(); }
        protected NinjaTrader.NinjaScript.Indicators.Bollinger Bollinger(double x,int y) { return new NinjaTrader.NinjaScript.Indicators.Bollinger(); }
    }
    public enum Calculate { OnBarClose }
    public class BarsPeriod
    {
        public NinjaTrader.Data.BarsPeriodType BarsPeriodType { get; set; }
        public int Value { get; set; }
    }
    public class Instrument
    {
        public MasterInstrument MasterInstrument { get; set; } = new MasterInstrument();
        public string FullName { get; set; } = "MNQ 03-27";
    }
    public class MasterInstrument
    {
        public string Name { get; set; } = "MNQ";
        public double PointValue { get; set; } = 2.0;
    }
}
namespace NinjaTrader.Data
{
    public enum BarsPeriodType { Minute }
}
namespace NinjaTrader.NinjaScript.Indicators
{
    public class ATR { public double this[int x] { get { return 5.0; } } }
    public class EMA { public double this[int x] { get { return 5.0; } } }
    public class Bollinger
    {
        public Band Lower { get; set; } = new Band();
        public class Band { public double this[int x] { get { return 5.0; } } }
    }
}
