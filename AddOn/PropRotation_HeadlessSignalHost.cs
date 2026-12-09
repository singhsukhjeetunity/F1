// Manager-owned, CHARTLESS MNQ M1 signal source. NO broker calls.
// The source uses NinjaTrader's supported BarsRequest AddOn API, not a
// hidden chart or an unsupported Strategy instance. Local SIM only.
// NOTE: Mathematical parity to NT8 built-in EMA/ATR/BB must be checked
// against existing MNQFourModelSignalOnly on the user's real NT8 build.
using System;
using System.Collections.Generic;
using System.Linq;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using PropRotation.Core;

namespace NinjaTrader.NinjaScript.AddOns
{
    public sealed class ManagedFourModelBar
    {
        public DateTime Time;
        public double Open, High, Low, Close;
    }

    // Pure, dependency-free completed-bar computation. No order methods.
    // Preserve the original four-model publisher's defaults and precedence.
    public static class ManagedFourModelMath
    {
        public static TradeSignal Evaluate(IList<ManagedFourModelBar> bars,
            int index, Instrument instrument, DateTime nowUtc,
            TimeZoneInfo barTimeZone = null)
        {
            if (bars == null || instrument == null || nowUtc.Kind != DateTimeKind.Utc
                || index < 114 || index >= bars.Count
                || instrument.MasterInstrument == null
                || instrument.MasterInstrument.Name != "MNQ"
                || instrument.MasterInstrument.TickSize <= 0)
                return null;

            // Require a current completed bar; never emit an historical
            // catch-up trade following initial backfill, a feed gap or restart.
            TimeZoneInfo eastern = TimeZoneInfo.FindSystemTimeZoneById(
                "Eastern Standard Time");
            DateTime nowET = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, eastern);
            DateTime barTime = bars[index].Time;
            // BarsRequest timestamps follow the configured display time
            // zone, which may differ from Eastern on a remote VPS.
            // Trading sessions and trading day remain Eastern.
            TimeZoneInfo displayZone = barTimeZone ?? eastern;
            DateTime nowDisplay = TimeZoneInfo.ConvertTimeFromUtc(
                nowUtc, displayZone);
            if (Math.Abs((nowDisplay - barTime).TotalMinutes) > 2.0)
                return null;
            int clock = nowET.Hour * 10000 + nowET.Minute * 100 + nowET.Second;
            if (clock <= 0 || clock > 155600 || clock >= 160000)
                return null;

            double[] atr = new double[index+1];
            double[] emaFast = new double[index+1];
            double[] emaSlow = new double[index+1];
            double[] lower = new double[index+1];
            const int atrPeriod = 14, fastPeriod = 12, slowPeriod = 20;
            const int bollingerPeriod = 20;
            const double sigma = 1.0;
            double fastAlpha = 2.0/(fastPeriod+1);
            double slowAlpha = 2.0/(slowPeriod+1);
            double rolling = 0, rollingSquares = 0;
            for (int i = 0; i <= index; i++)
            {
                ManagedFourModelBar current = bars[i];
                if (current.Close <= 0 || current.High < current.Low)
                    return null;
                double tr = current.High-current.Low;
                if (i > 0)
                {
                    double pc = bars[i-1].Close;
                    tr = Math.Max(tr, Math.Max(Math.Abs(current.High-pc),
                        Math.Abs(current.Low-pc)));
                }
                // NT8 ATR uses Wilder smoothing (1/period) after its
                // initial running-average period.
                atr[i] = i == 0 ? tr : i < atrPeriod
                    ? (atr[i-1]*i+tr)/(i+1)
                    : (atr[i-1]*(atrPeriod-1)+tr)/atrPeriod;
                emaFast[i] = i == 0 ? current.Close
                    : emaFast[i-1] + fastAlpha*(current.Close-emaFast[i-1]);
                emaSlow[i] = i == 0 ? current.Close
                    : emaSlow[i-1] + slowAlpha*(current.Close-emaSlow[i-1]);
                rolling += current.Close;
                rollingSquares += current.Close*current.Close;
                if (i >= bollingerPeriod)
                {
                    rolling -= bars[i-bollingerPeriod].Close;
                    rollingSquares -= bars[i-bollingerPeriod].Close*
                        bars[i-bollingerPeriod].Close;
                }
                int count = Math.Min(i+1, bollingerPeriod);
                double mean = rolling/count;
                double variance = Math.Max(0, rollingSquares/count-mean*mean);
                lower[i] = mean - sigma*Math.Sqrt(variance);
            }

            double currentAtr = atr[index], previousAtr = atr[index-1];
            if (!Finite(currentAtr) || !Finite(previousAtr)
                || currentAtr <= 0 || previousAtr <= 0) return null;
            double[] med = new double[100];
            for (int i = 0; i < med.Length; i++)
                med[i] = atr[index-i];
            Array.Sort(med);
            double median = (med[49]+med[50])/2.0;
            bool low = currentAtr <= median, high = currentAtr > median;
            int m1 = 0, m2 = 0, m3 = 0, m4 = 0;

            if (low)
            {
                if (emaFast[index] > emaSlow[index] &&
                    emaFast[index-1] <= emaSlow[index-1]) m1 = 1;
                else if (emaFast[index] < emaSlow[index] &&
                    emaFast[index-1] >= emaSlow[index-1]) m1 = -1;
            }
            if (high)
            {
                double roc0 = (bars[index].Close-bars[index-2].Close)/currentAtr;
                double roc1 = (bars[index-1].Close-bars[index-3].Close)/previousAtr;
                if (roc1 >= -1.5 && roc0 < -1.5) m2 = 1;
                else if (roc1 <= 1.5 && roc0 > 1.5) m2 = -1;
            }
            if (bars[index-1].Close >= lower[index-1] &&
                bars[index].Close < lower[index]) m3 = -1;
            if (low)
            {
                double body = bars[index].Close-bars[index].Open;
                if (body >= currentAtr) m4 = 1;
                else if (-body >= currentAtr) m4 = -1;
            }
            int model = 0, direction = 0;
            if (m1 != 0) { model=1; direction=m1; }
            else if (m2 != 0) { model=2; direction=m2; }
            else if (m3 != 0) { model=3; direction=m3; }
            else if (m4 != 0) { model=4; direction=m4; }
            if (model == 0) return null;

            double multiplier = model == 1 ? 3.0 : model == 2
                ? 2.5 : model == 3 ? 3.0 : 4.0;
            double tick = instrument.MasterInstrument.TickSize;
            int stopTicks = Math.Max(1,(int)Math.Ceiling(
                Math.Max(2.0,currentAtr*multiplier)/tick-1e-10));
            int targetTicks = Math.Max(1,(int)Math.Round(stopTicks*1.5,
                MidpointRounding.AwayFromZero));
            return new TradeSignal
            {
                Id="4M|"+instrument.FullName+"|"+barTime.Ticks+"|M"+
                    model+"|"+(direction==1?"L":"S"),
                StrategyId="MNQ-FourModel-M"+model,
                Instrument=instrument.FullName,
                ExposureGroup="NQ",
                TradingDay=nowET.ToString("yyyy-MM-dd"),
                Direction=direction==1?TradeSide.Long:TradeSide.Short,
                CreatedUtc=nowUtc,
                StopPoints=(decimal)(stopTicks*tick),
                TargetPoints=(decimal)(targetTicks*tick),
                TickSize=(decimal)tick,
                PointValue=(decimal)instrument.MasterInstrument.PointValue,
                RoundTripCommissionPerContract=1.50m,
                ExpectedSlippageTicksPerSide=2m,
                SessionAndNewsVerified=false
            };
        }

        private static bool Finite(double x)
        {
            return !Double.IsNaN(x) && !Double.IsInfinity(x);
        }
    }

    // The AddOn owns this subscription, even when the management window
    // closes. Start never sends a broker order. Reopening a window never
    // creates another BarsRequest. A stop/disconnect shuts down signals.
    public sealed class PropRotationManagedSignalHost : IDisposable
    {
        public const string FourModelId = "MNQ-FOUR-MODEL";
        private readonly object gate = new object();
        private readonly Func<DateTime> utcClock;
        private BarsRequest request;
        private Instrument instrument;
        private string lastContract="";
        private int generation;
        private bool running, ready, disposed;
        private DateTime lastClosedBar = DateTime.MinValue;
        private DateTime lastTickUtc = DateTime.MinValue;
        private DateTime feedReadyUtc = DateTime.MinValue;
        private int barsEvaluated, signalsQualified, barsWithNoSetup;
        private string status = "STOPPED";
        public event Action<TradeSignal> SignalReady;
        public event Action<string> Faulted;

        public PropRotationManagedSignalHost()
            : this(() => DateTime.UtcNow) { }
        internal PropRotationManagedSignalHost(Func<DateTime> clock)
        {
            utcClock = clock ?? throw new ArgumentNullException("clock");
        }

        public bool Running { get { lock(gate) return running; } }
        public bool Ready { get { lock(gate) return ready; } }
        // Read-only heartbeat for the AddOn watchdog. Stale data never
        // generates synthetic candles or orders.
        public DateTime LastFeedUtc { get { lock(gate)
            return lastTickUtc == DateTime.MinValue ? feedReadyUtc : lastTickUtc; } }

        public string Status
        {
            get
            {
                lock(gate)
                {
                    if (!running || !ready) return status;
                    DateTime lastFeed = lastTickUtc == DateTime.MinValue
                        ? feedReadyUtc : lastTickUtc;
                    if (lastFeed != DateTime.MinValue &&
                        (utcClock()-lastFeed).TotalSeconds > 150)
                        return "NO LIVE MNQ M1 BAR UPDATES for >150 seconds; " +
                            "check contract, data connection and market hours. " +
                            "Last update: " +
                            lastFeed.ToString("yyyy-MM-dd HH:mm:ss") + " UTC";
                    return status + "  |  Bars checked: " + barsEvaluated +
                        "  |  Qualified: " + signalsQualified +
                        "  |  No setup: " + barsWithNoSetup;
                }
            }
        }
        public string InstrumentName { get { lock(gate)
            return instrument == null ? lastContract : instrument.FullName; } }
        public DateTime LastClosedBar { get { lock(gate) return lastClosedBar; } }

        // Resolve contract from NinjaTrader's own rollover calendar, not
        // hard-coded quarterly dates. GetNextExpiry is the supported NT8 API.
        public static string ResolveFrontMonth(DateTime utcNow)
        {
            if (utcNow.Kind != DateTimeKind.Utc)
                throw new ArgumentException("UTC required");
            TimeZoneInfo zone=TimeZoneInfo.FindSystemTimeZoneById(
                "Eastern Standard Time");
            DateTime eastern=TimeZoneInfo.ConvertTimeFromUtc(utcNow,zone);

            // NT8 may not resolve bare "MNQ" from Instrument.GetInstrument,
            // especially from an AddOn without a chart. Discover a real
            // CONTRACT instrument first, then use its master rollover
            // calendar. Probe only nearby quarterly expiries; NEVER use a
            // guessed candidate as the trading contract.
            Instrument example=null;
            int quarterlyMonth=((eastern.Month-1)/3)*3+3;
            DateTime quarter=new DateTime(eastern.Year,quarterlyMonth,1);
            foreach (int distance in new[] { 0, 1, -1, 2, -2, 3, 4 })
            {
                DateTime expiryMonth=quarter.AddMonths(distance*3);
                foreach(string candidate in ContractNames(expiryMonth))
                {
                    Instrument found=null;
                    try { found=Instrument.GetInstrument(candidate); }
                    catch { }
                    if(found!=null && found.MasterInstrument!=null &&
                        found.MasterInstrument.Name=="MNQ" &&
                        found.MasterInstrument.TickSize>0)
                    {
                        example=found;
                        break;
                    }
                }
                if(example!=null) break;
            }
            if(example==null)
                throw new InvalidOperationException(
                    "No MNQ futures contract found in NinjaTrader. "
                    + "Check Tools > Instruments and your market-data connection.");
            DateTime expiry=example.MasterInstrument.GetNextExpiry(eastern);
            if (expiry.Year<utcNow.Year-1 || expiry.Year>utcNow.Year+2)
                throw new InvalidOperationException(
                    "NinjaTrader returned an invalid MNQ rollover expiry");
            foreach(string symbol in ContractNames(expiry))
            {
                Instrument selected=null;
                try { selected=Instrument.GetInstrument(symbol); }
                catch { }
                if(selected!=null && selected.MasterInstrument!=null &&
                    selected.MasterInstrument.Name=="MNQ" &&
                    selected.MasterInstrument.TickSize>0)
                    return selected.FullName;
            }
            throw new InvalidOperationException(
                "Active MNQ contract unavailable. Check Tools > Instruments.");
        }

        private static string[] ContractNames(DateTime month)
        {
            // NT8 can display the same futures contract either numerically
            // (MNQ 12-26) or with a month label (MNQ DEC26).
            string name = month.ToString("MMM",
                System.Globalization.CultureInfo.InvariantCulture)
                .ToUpperInvariant();
            return new[] {
                "MNQ "+month.ToString("MM-yy"),
                "MNQ "+name+month.ToString("yy")
            };
        }

        public string AutoContract
        {
            get { return ResolveFrontMonth(utcClock()); }
        }

        public void Start(string strategyId)
        {
            Start(strategyId,ResolveFrontMonth(utcClock()));
        }

        // Scheduled rollover between trading sessions (never inside a
        // position). Caller ensures the executor has no active sessions.
        public bool RestartIfRollover()
        {
            string next=ResolveFrontMonth(utcClock());
            lock(gate)
            {
                if(!running || disposed || instrument==null ||
                    instrument.FullName==next) return false;
                StopInternal("ROLLING CONTRACT");
                Start(FourModelId,next);
                return true;
            }
        }

        public void Start(string strategyId, string contract)
        {
            if (strategyId != FourModelId)
                throw new InvalidOperationException("Only the audited Four-Model source is implemented");
            if (String.IsNullOrWhiteSpace(contract) ||
                !contract.Trim().StartsWith("MNQ ", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "MNQ futures expiry required.");
            lock(gate)
            {
                if (disposed) throw new ObjectDisposedException("ManagedSignalHost");
                if (running) throw new InvalidOperationException(
                    "Signal source already running; stop before reselecting.");
                Instrument selected = Instrument.GetInstrument(contract.Trim());
                if (selected == null || selected.MasterInstrument == null ||
                    selected.MasterInstrument.Name != "MNQ" ||
                    selected.MasterInstrument.TickSize <= 0)
                    throw new InvalidOperationException("Invalid/unknown MNQ futures contract");
                instrument=selected;
                lastContract=selected.FullName;
                generation++;
                int token=generation;
                lastClosedBar=DateTime.MinValue;
                lastTickUtc=DateTime.MinValue;
                feedReadyUtc=DateTime.MinValue;
                barsEvaluated=0;
                signalsQualified=0;
                barsWithNoSetup=0;
                status="LOADING MNQ M1 ETH HISTORY — NO SIGNALS YET";
                running=true;
                ready=false;
                try
                {
                    request=new BarsRequest(instrument,3000);
                    request.BarsPeriod=new NinjaTrader.Data.BarsPeriod {
                        BarsPeriodType=BarsPeriodType.Minute, Value=1 };
                    request.TradingHours=TradingHours.Get("CME US Index Futures ETH");
                    if (request.TradingHours==null)
                        throw new InvalidOperationException(
                            "Missing CME US Index Futures ETH trading-hours template");
                    request.Update+=OnUpdate;
                    request.Request((bars,error,message) =>
                    {
                        string fail=null;
                        lock(gate)
                        {
                            if (!running || generation != token) return;
                            if (error != ErrorCode.NoError ||
                                bars == null || bars.Bars == null ||
                                bars.Bars.Count < 116)
                            {
                                fail="MNQ M1 history unavailable: " +
                                    error + " " + message;
                            }
                            else
                            {
                                // No historical catch-up signals on START.
                                // A new completed real-time bar is required.
                                lastClosedBar=bars.Bars.GetTime(bars.Bars.Count-2);
                                ready=true;
                                feedReadyUtc=utcClock();
                                status="FEED READY — waiting for next live MNQ M1 close";
                            }
                        }
                        if (fail != null) Fail(fail);
                    });
                }
                catch(Exception ex)
                {
                    StopInternal("START FAILED: "+ex.Message);
                    throw;
                }
            }
        }

        // BarsRequest events may update the forming bar multiple times.
        // Evaluate exactly the PREVIOUS bar on the first update to a new
        // M1 bar; never dispatch partial candles or request-history bars.
        private void OnUpdate(object sender, BarsUpdateEventArgs e)
        {
            TradeSignal signal=null;
            string fail=null;
            lock(gate)
            {
                if (!running || !ready || disposed || e==null ||
                    e.BarsSeries==null || request==null)
                    return;
                try
                {
                    int closed=e.BarsSeries.Count-2;
                    if(closed < 114) return;
                    DateTime time=e.BarsSeries.GetTime(closed);
                    if(time <= lastClosedBar) return;
                    lastClosedBar=time;
                    DateTime now=utcClock();
                    if(now.Kind!=DateTimeKind.Utc)
                        throw new InvalidOperationException("Managed source clock not UTC");
                    lastTickUtc=now;
                    // Bounded history prevents the per-minute indicator
                    // calculation from growing unbounded on an unattended VPS.
                    // 1,500 bars is ample for EMA/ATR initialization.
                    int first=Math.Max(0,closed-1499);
                    var bars=new List<ManagedFourModelBar>(closed-first+1);
                    for(int i=first;i<=closed;i++)
                        bars.Add(new ManagedFourModelBar {
                            Time=e.BarsSeries.GetTime(i),
                            Open=e.BarsSeries.GetOpen(i),
                            High=e.BarsSeries.GetHigh(i),
                            Low=e.BarsSeries.GetLow(i),
                            Close=e.BarsSeries.GetClose(i)
                        });
                    TimeZoneInfo platformZone =
                        NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo;
                    signal=ManagedFourModelMath.Evaluate(bars,
                        bars.Count-1,instrument,now,platformZone);
                    barsEvaluated++;
                    if(signal==null) barsWithNoSetup++;
                    else signalsQualified++;
                    status="MNQ M1 LIVE — last closed "+
                        time.ToString("yyyy-MM-dd HH:mm")+
                        (signal==null ? " (no setup)" : " (QUALIFIED)");
                }
                catch(Exception ex) { fail=ex.Message; }
            }
            if (fail!=null) { Fail(fail); return; }
            if (signal!=null)
            {
                try { Action<TradeSignal> handler=SignalReady;
                    if(handler!=null && Running) handler(signal);
                }
                catch(Exception ex) { Fail("Signal dispatch failed: "+ex.Message); }
            }
        }

        private void Fail(string message)
        {
            lock(gate) StopInternal("FAULT — "+message);
            Action<string> handler=Faulted;
            if (handler!=null) handler(message);
        }

        public void Stop()
        {
            lock(gate) StopInternal("STOPPED — MANUAL REARM REQUIRED");
        }
        private void StopInternal(string reason)
        {
            running=false;
            ready=false;
            generation++;
            status=reason;
            BarsRequest old=request;request=null;
            if(old!=null)
            {
                old.Update-=OnUpdate;
                old.Dispose();
            }
            instrument=null;
        }
        public void Dispose()
        {
            lock(gate)
            {
                if(disposed)return;
                disposed=true;
                StopInternal("DISPOSED");
            }
        }
    }
}
