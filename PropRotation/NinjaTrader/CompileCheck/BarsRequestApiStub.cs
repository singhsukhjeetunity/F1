// Development-only BarsRequest API shims. NOT the NinjaTrader runtime.
using System;
using System.Collections.Generic;
using NinjaTrader.Cbi;

namespace NinjaTrader.Cbi
{
    public enum ErrorCode { NoError, InvalidInstrument, ConnectionLost }
}
namespace NinjaTrader.Data
{
    public enum BarsPeriodType { Minute, Day, Tick }
    public class BarsPeriod
    {
        public BarsPeriodType BarsPeriodType { get; set; }
        public int Value { get; set; }
    }
    public class TradingHours
    {
        public static TradingHours Get(string name) { return new TradingHours(); }
    }
    public class Bars
    {
        private readonly List<DateTime> times = new List<DateTime>();
        private readonly List<double> opens = new List<double>();
        private readonly List<double> highs = new List<double>();
        private readonly List<double> lows = new List<double>();
        private readonly List<double> closes = new List<double>();
        public int Count { get { return times.Count; } }
        public DateTime GetTime(int i) { return times[i]; }
        public double GetOpen(int i) { return opens[i]; }
        public double GetHigh(int i) { return highs[i]; }
        public double GetLow(int i) { return lows[i]; }
        public double GetClose(int i) { return closes[i]; }
        public void Append(DateTime time,double o,double h,double l,double c)
        {
            times.Add(time);opens.Add(o);highs.Add(h);lows.Add(l);closes.Add(c);
        }
    }
    public class BarsUpdateEventArgs : EventArgs
    {
        public Bars BarsSeries { get; set; }
        public int MinIndex { get; set; }
        public int MaxIndex { get; set; }
    }
    public sealed class BarsRequest : IDisposable
    {
        public static BarsRequest MostRecent;
        public Instrument Instrument { get; private set; }
        public Bars Bars { get; private set; }
        public BarsPeriod BarsPeriod { get; set; }
        public TradingHours TradingHours { get; set; }
        public event EventHandler<BarsUpdateEventArgs> Update;
        public BarsRequest(Instrument instrument,int barsBack)
        {
            Instrument=instrument;
            Bars=new Bars();
            MostRecent=this;
        }
        public void Request(Action<BarsRequest,ErrorCode,string> callback)
        {
            DateTime et=TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,
                TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"));
            DateTime start=et.AddMinutes(-350);
            for(int i=0;i<350;i++)
            {
                double c=20000+Math.Sin(i*.2)*8+i*.02;
                Bars.Append(start.AddMinutes(i),c,c+2,c-2,c);
            }
            callback(this,ErrorCode.NoError,"");
        }
        public void SimulateNewBar(DateTime et,double close)
        {
            Bars.Append(et,close,close+1,close-1,close);
            EventHandler<BarsUpdateEventArgs> listener=Update;
            if(listener!=null)listener(this,new BarsUpdateEventArgs
            {
                BarsSeries=Bars,MinIndex=Bars.Count-1,MaxIndex=Bars.Count-1
            });
        }
        public void Dispose() { Update=null; }
    }
}
