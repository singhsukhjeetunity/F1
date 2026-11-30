// F5FairPriceTheoryStrategy.cs
// F5: independent MNQ 1-minute session fair-price continuation / reversion.
// Discretionary fair-pricing concepts are converted into APPROVED objective rules.
// Uses OHLCV and native NinjaTrader ATR only; no look-ahead or tick dependency.
// NinjaTrader application timezone MUST be Eastern/New York.
// Research only: compile in NT8, audit CSV, backtest & Sim101 before live use.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Text;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;

namespace NinjaTrader.NinjaScript.Strategies
{
    public enum F5EntryConfirmation
    {
        Both = 0,
        Either = 1,
        DisplacementOnly = 2,
        BosOnly = 3
    }

    public enum F5StopSizing
    {
        FixedPoints = 0,
        ATRMultiple = 1,
        ATRTiers = 2
    }

    public class F5FairPriceTheoryStrategy : Strategy
    {
        private sealed class FairSession
        {
            public string Key, Label;
            public DateTime LocalStart, StartET, EndET;
            public double FairPrice;
            public int FirstBias, Entries, ReversionLosses;
            public bool CompleteOpeningBar, LongExtension, ShortExtension;
            // Debug-only counters, never consulted by signal or risk decisions.
            public int ObservedBars, GateBlockedBars, GateReadyBars;
            public int ContinuationBars, ContinuationDeparture, ContinuationPass;
            public int ReversionBars, ReversionArmed, ReversionPass;
            public int RoomSkipped, RiskSkipped, Submissions;
            public bool DiagnosticWritten;
        }

        private sealed class SignalTrade
        {
            public string Signal, SessionKey, SessionName, Setup, Model;
            public int Direction, EntryQuantity, ExitQuantity, ExportedQuantity;
            public DateTime SignalTimeET;
            public double FairPrice, StopPrice, PlannedEntry, TargetPrice;
            public double InitialRiskPoints, InitialRiskDollars, NetAfterCommission;
            public double EntryValue, ExitValue;
            public bool FullyExited, Accounted;
        }

        private ATR atr;
        private TimeZoneInfo eastern, london;
        private bool timeZonesReady, csvFault;
        private DateTime dayET = DateTime.MinValue;
        private string startupBlockedSession = "";
        private string currentSessionKey = "";
        private FairSession activeSession;
        private readonly Dictionary<string, FairSession> sessions
            = new Dictionary<string, FairSession>();
        private readonly Dictionary<string, SignalTrade> signals
            = new Dictionary<string, SignalTrade>();

        private int lastHighSwingBar = -1, lastLowSwingBar = -1;
        private double lastHighSwing = double.NaN, lastLowSwing = double.NaN;
        private int entriesToday, sequence, lastFlatBar = -1;
        private bool entryPending, exitPending, orderFault;
        private bool pendingReversionAccounting, liveInstrumentAllowed;
        private SignalTrade activeTrade;

        private string exportFile = "", exportFolder = "", runId = "";
        private int lastExportedTradeIndex;
        private static readonly CultureInfo CI = CultureInfo.InvariantCulture;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "F5FairPriceTheoryStrategy";
                Description = "MNQ M1 session-open fair-price continuation and reversion with displacement/BOS.";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.UniqueEntries;
                BarsRequiredToTrade = 40;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 60;
                IsInstantiatedOnEachOptimizationIteration = true;
                IncludeTradeHistoryInBacktest = true;
                StartBehavior = StartBehavior.WaitUntilFlat;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                ConnectionLossHandling = ConnectionLossHandling.StopStrategy;
                DisconnectDelaySeconds = 10;
                NumberRestartAttempts = 0;
                PrintTo = PrintTo.OutputTab1;

                EnableAsia = false;
                EnableLondon = false;
                EnableNYAM = true;
                EnableNYPM = true;
                AsiaStartET = 200000;
                AsiaEndET = 213000;
                LondonStartLocal = 80000;
                LondonEndLocal = 93000;
                NYAMStartET = 93000;
                NYAMEndET = 110000;
                NYPMStartET = 140000;
                NYPMEndET = 150000;

                EnableContinuation = true;
                EnableReversion = true;
                ContinuationMinutes = 10;
                MomentumATRMultiple = 0.5;
                ReversionExtensionPoints = 25.0;
                RequireTargetRoomToFair = true;
                ReversionLossStreakLimit = 3;
                ContinuationConfirmation = F5EntryConfirmation.Both;
                ReversionConfirmation = F5EntryConfirmation.Both;
                SwingStrength = 2;
                SwingLookbackBars = 90;
                DisplacementMaxWickFraction = 0.20;

                StopSizing = F5StopSizing.FixedPoints;
                FixedStopPoints = 25;
                StopATRPeriod = 14;
                ATRStopMultiplier = 1.5;
                ATRTierLowThreshold = 7;
                ATRTierHighThreshold = 20;
                ATRTierLowStopPoints = 16.5;
                ATRTierMiddleStopPoints = 25;
                ATRTierHighStopPoints = 50;
                TargetRR = 1.5;

                FixedRiskDollars = 100;
                MaxContracts = 20;
                CostReservePerContract = 0;
                MaxEntriesPerDay = 12;
                MaxEntriesPerSession = 4;
                MaxAdverseEntrySlippageTicks = 4;
                MNQOnlyWhenLive = true;
                EnableTradeCsv = true;
                EnableFrequencyDiagnostics = true;
            }
            else if (State == State.DataLoaded)
            {
                atr = ATR(StopATRPeriod);
                if (ATRTierLowThreshold > ATRTierHighThreshold)
                {
                    orderFault = true;
                    Print("[F5] FATAL ATR tier boundaries out of order.");
                }
                try
                {
                    eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
                    london = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
                    timeZonesReady = true;
                }
                catch (Exception e)
                {
                    timeZonesReady = false;
                    orderFault = true; // Cannot safely identify trading sessions.
                    Print("[F5] FATAL timezone initialization: " + e.Message);
                }

                if (EnableTradeCsv)
                {
                    try
                    {
                        runId = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", CI)
                            + "_" + Guid.NewGuid().ToString("N").Substring(0, 10);
                        exportFolder = Path.Combine(
                            NinjaTrader.Core.Globals.UserDataDir, "F5_TradeExports");
                        Directory.CreateDirectory(exportFolder);
                        exportFile = Path.Combine(exportFolder, "F5_trades_" + runId + ".csv");
                        File.WriteAllText(exportFile,
                            "RunId,Strategy,SignalId,SessionKey,Session,Setup,EntryModel,"
                          + "Direction,EntryTimeET,ExitTimeET,EntryTimeUTC,ExitTimeUTC,"
                          + "Quantity,EntryPrice,ExitPrice,FairPrice,InitialStop,"
                          + "InitialRiskPoints,InitialRiskDollars,TargetRR,PlannedTarget,"
                          + "GrossPnL,Commission,NetPnL,RealizedR,MAEPoints,MFEPoints,"
                          + "MAECurrency,MFECurrency,NinjaTraderProfitCurrency,ExitReason"
                          + Environment.NewLine, Encoding.UTF8);
                        Print("[F5] CSV export=" + exportFile);
                    }
                    catch (Exception e)
                    {
                        csvFault = true;
                        orderFault = true; // Audit is mandatory when CSV export enabled.
                        Print("[F5] FATAL CSV initialization: " + e.Message);
                    }
                }
            }
            else if (State == State.Realtime)
            {
                liveInstrumentAllowed = !MNQOnlyWhenLive
                    || Instrument.MasterInstrument.Name == "MNQ";
                if (CurrentBar >= 0)
                {
                    string key, label; DateTime localStart, etStart, etEnd;
                    if (FindSession(Time[0].AddMinutes(-1),
                        out key, out label, out localStart, out etStart, out etEnd))
                        startupBlockedSession = key;
                }
                Print("[F5] REALTIME START account="
                    + (Account == null ? "?" : Account.Name)
                    + " instrument=" + Instrument.FullName
                    + " blockedSession=" + startupBlockedSession
                    + " csv=" + (EnableTradeCsv ? exportFile : "DISABLED"));
            }
            else if (State == State.Terminated)
            {
                // Historical performance records can become available at end.
                DrainCompletedTrades();
                if (EnableFrequencyDiagnostics)
                    foreach (FairSession session in sessions.Values)
                        PrintSessionDiagnostics(session);
            }
        }

        private static TimeSpan Clock(int hhmmss)
        {
            return new TimeSpan(hhmmss / 10000,
                (hhmmss / 100) % 100, hhmmss % 100);
        }

        private static bool IsClockValid(int clock)
        {
            int h = clock / 10000, m = (clock / 100) % 100, s = clock % 100;
            return h >= 0 && h <= 23 && m >= 0 && m <= 59 && s == 0;
        }

        // Returns session-local date key and session boundaries in ET.
        // Sessions may span midnight; Sunday/UK DST are handled by timezone data.
        private bool Candidate(DateTime barET, string code, bool enabled,
            int start, int end, bool londonClock,
            out string key, out DateTime localStart, out DateTime startET,
            out DateTime endET)
        {
            key = "";
            localStart = startET = endET = DateTime.MinValue;
            if (!enabled || !timeZonesReady || !IsClockValid(start)
                || !IsClockValid(end) || start == end)
                return false;

            DateTime ny = DateTime.SpecifyKind(barET, DateTimeKind.Unspecified);
            DateTime local = londonClock
                ? TimeZoneInfo.ConvertTime(ny, eastern, london) : ny;
            TimeSpan from = Clock(start), until = Clock(end), now = local.TimeOfDay;

            bool wraps = from > until;
            bool inside = wraps ? (now >= from || now < until)
                                : (now >= from && now < until);
            if (!inside) return false;

            localStart = local.Date + from;
            if (wraps && now < until) localStart = localStart.AddDays(-1);
            DateTime localEnd = localStart.Date + until;
            if (wraps) localEnd = localEnd.AddDays(1);

            // DST boundaries via Windows timezone conversion; fail closed
            // for manually configured opening times that are DST ambiguous.
            if (londonClock &&
                (london.IsAmbiguousTime(localStart) || london.IsInvalidTime(localStart)
                 || london.IsAmbiguousTime(localEnd) || london.IsInvalidTime(localEnd)))
                return false;

            startET = londonClock
                ? TimeZoneInfo.ConvertTime(localStart, london, eastern)
                : localStart;
            endET = londonClock
                ? TimeZoneInfo.ConvertTime(localEnd, london, eastern)
                : localEnd;
            key = code + "_" + localStart.ToString("yyyyMMdd_HHmm", CI);
            return true;
        }

        // Deterministic priority when user-configured sessions overlap:
        // NY AM > NY PM > London > Asia. No multiple fair prices at once.
        private bool FindSession(DateTime barStartET, out string key,
            out string label, out DateTime localStart,
            out DateTime startET, out DateTime endET)
        {
            key = label = "";
            localStart = startET = endET = DateTime.MinValue;
            if (Candidate(barStartET, "NYAM", EnableNYAM,
                NYAMStartET, NYAMEndET, false,
                out key, out localStart, out startET, out endET))
            { label = "NYAM"; return true; }

            if (Candidate(barStartET, "NYPM", EnableNYPM,
                NYPMStartET, NYPMEndET, false,
                out key, out localStart, out startET, out endET))
            { label = "NYPM"; return true; }

            if (Candidate(barStartET, "LDN", EnableLondon,
                LondonStartLocal, LondonEndLocal, true,
                out key, out localStart, out startET, out endET))
            { label = "London"; return true; }

            if (Candidate(barStartET, "ASIA", EnableAsia,
                AsiaStartET, AsiaEndET, false,
                out key, out localStart, out startET, out endET))
            { label = "Asia"; return true; }
            return false;
        }

        private void ResetDayIfNeeded(DateTime date)
        {
            if (dayET != date)
            {
                dayET = date;
                entriesToday = 0;
                // Account/order fault and unresolved fills remain latched.
            }
        }

        private void PrintSessionDiagnostics(FairSession session)
        {
            if (!EnableFrequencyDiagnostics || session == null
                || session.DiagnosticWritten) return;
            session.DiagnosticWritten = true;
            Print("[F5_DIAG] session=" + session.Key
                + " anchorValid=" + session.CompleteOpeningBar
                + " fair=" + session.FairPrice
                + " firstBias=" + session.FirstBias
                + " observedBars=" + session.ObservedBars
                + " gateReadyBars=" + session.GateReadyBars
                + " gateBlockedBars=" + session.GateBlockedBars
                + " contBars=" + session.ContinuationBars
                + " contDeparture=" + session.ContinuationDeparture
                + " contConfirm=" + session.ContinuationPass
                + " revBars=" + session.ReversionBars
                + " revArmed=" + session.ReversionArmed
                + " revConfirm=" + session.ReversionPass
                + " revRoomSkipped=" + session.RoomSkipped
                + " riskSkipped=" + session.RiskSkipped
                + " submissions=" + session.Submissions
                + " revLossStreak=" + session.ReversionLosses
                + " STATE orderFault=" + orderFault
                + " csvFault=" + csvFault
                + " entryPending=" + entryPending
                + " exitPending=" + exitPending
                + " accountingPending=" + pendingReversionAccounting);
        }

        private void ActivateSession(string key, string label,
            DateTime localStart, DateTime startET, DateTime endET,
            DateTime barStart)
        {
            PrintSessionDiagnostics(activeSession);
            currentSessionKey = key;
            activeSession = new FairSession
            {
                Key = key,
                Label = label,
                LocalStart = localStart,
                StartET = startET,
                EndET = endET,
                CompleteOpeningBar = barStart == startET
            };
            sessions[key] = activeSession;
            if (!activeSession.CompleteOpeningBar)
            {
                Print("[F5] SESSION BLOCK missing first M1 bar: " + key);
                return;
            }

            // Price observed at OPEN of the first session candle; trades
            // only become eligible after that candle has closed.
            activeSession.FairPrice = Open[0];
            activeSession.FirstBias = Close[0] > Open[0] ? 1
                : Close[0] < Open[0] ? -1 : 0;
            Print("[F5] FAIR PRICE " + key + " open=" + Open[0]
                + " bias=" + activeSession.FirstBias);
        }

        private void UpdateConfirmedSwings()
        {
            int n = SwingStrength;
            if (CurrentBar < 2 * n) return;

            // Verify contiguous 1m data: no hidden gaps around the
            // candidate pivot. Right bars are already CLOSED.
            for (int i = 0; i < 2 * n; i++)
                if (Time[i] - Time[i + 1] != TimeSpan.FromMinutes(1))
                    return;

            bool high = true, low = true;
            for (int i = 1; i <= n; i++)
            {
                if (High[n] <= High[n + i] || High[n] < High[n - i])
                    high = false;
                if (Low[n] >= Low[n + i] || Low[n] > Low[n - i])
                    low = false;
            }
            if (high && low) return;
            if (high)
            {
                lastHighSwing = High[n];
                lastHighSwingBar = CurrentBar - n;
            }
            if (low)
            {
                lastLowSwing = Low[n];
                lastLowSwingBar = CurrentBar - n;
            }
        }

        private bool Displacement(int direction)
        {
            double range = High[0] - Low[0];
            if (range < TickSize) return false;
            double body = Math.Abs(Close[0] - Open[0]);
            double previousBody = Math.Abs(Close[1] - Open[1]);
            if (body <= previousBody) return false;

            if (direction == 1)
            {
                double lowerWick = Math.Min(Open[0], Close[0]) - Low[0];
                return Close[0] > Open[0] && Close[1] < Open[1]
                    && Close[0] >= High[1] + TickSize - 1e-9
                    && lowerWick / range <= DisplacementMaxWickFraction;
            }
            double upperWick = High[0] - Math.Max(Open[0], Close[0]);
            return Close[0] < Open[0] && Close[1] > Open[1]
                && Close[0] <= Low[1] - TickSize + 1e-9
                && upperWick / range <= DisplacementMaxWickFraction;
        }

        private bool StructureBreak(int direction)
        {
            if (direction == 1)
                return lastHighSwingBar >= 0
                    && CurrentBar - lastHighSwingBar <= SwingLookbackBars
                    && Close[1] <= lastHighSwing
                    && Close[0] >= lastHighSwing + TickSize - 1e-9;

            return lastLowSwingBar >= 0
                && CurrentBar - lastLowSwingBar <= SwingLookbackBars
                && Close[1] >= lastLowSwing
                && Close[0] <= lastLowSwing - TickSize + 1e-9;
        }

        private bool ConfirmEntry(int direction, F5EntryConfirmation mode)
        {
            bool d = Displacement(direction);
            bool b = StructureBreak(direction);
            switch (mode)
            {
                case F5EntryConfirmation.Both: return d && b;
                case F5EntryConfirmation.Either: return d || b;
                case F5EntryConfirmation.DisplacementOnly: return d;
                case F5EntryConfirmation.BosOnly: return b;
                default: return false;
            }
        }

        private double StopPoints()
        {
            double vol = atr[0];
            if (StopSizing == F5StopSizing.ATRTiers)
            {
                if (vol < ATRTierLowThreshold) return ATRTierLowStopPoints;
                if (vol <= ATRTierHighThreshold) return ATRTierMiddleStopPoints;
                return ATRTierHighStopPoints;
            }
            if (StopSizing == F5StopSizing.ATRMultiple)
                return vol * ATRStopMultiplier;
            return FixedStopPoints;
        }

        private bool CanSubmit(FairSession session, string setup)
        {
            if (session == null || !session.CompleteOpeningBar ||
                orderFault || csvFault || entryPending || exitPending ||
                pendingReversionAccounting ||
                Position.MarketPosition != MarketPosition.Flat ||
                CurrentBar <= lastFlatBar ||
                entriesToday >= MaxEntriesPerDay ||
                session.Entries >= MaxEntriesPerSession)
                return false;

            if (setup == "Reversion" &&
                session.ReversionLosses >= ReversionLossStreakLimit)
                return false;

            if (State == State.Realtime)
                return liveInstrumentAllowed
                    && session.Key != startupBlockedSession
                    && Account != null && PositionAccount != null
                    && PositionAccount.MarketPosition == MarketPosition.Flat;

            return true;
        }

        private void Submit(FairSession session, string setup, int direction,
            F5EntryConfirmation model)
        {
            if (!CanSubmit(session, setup) || atr[0] <= 0) return;

            double entry = Close[0];
            double proposedStopPoints = StopPoints();
            if (proposedStopPoints < TickSize ||
                double.IsNaN(proposedStopPoints) ||
                double.IsInfinity(proposedStopPoints)) return;

            double stop = Instrument.MasterInstrument.RoundToTickSize(
                entry - direction * proposedStopPoints);
            double risk = direction == 1 ? entry - stop : stop - entry;
            if (risk < TickSize - 1e-9) return;

            double target = Instrument.MasterInstrument.RoundToTickSize(
                entry + direction * TargetRR * risk);
            if (direction == 1 ? target <= entry : target >= entry)
                return;

            if (setup == "Reversion" && RequireTargetRoomToFair)
            {
                double room = direction == 1
                    ? session.FairPrice - entry : entry - session.FairPrice;
                if (room + 1e-9 < Math.Abs(target - entry))
                {
                    if (session != null) session.RoomSkipped++;
                    return;
                }
            }

            double costPerContract = risk
                * Instrument.MasterInstrument.PointValue + CostReservePerContract;
            if (costPerContract <= 0 || double.IsNaN(costPerContract) ||
                double.IsInfinity(costPerContract)) return;

            int contracts = (int)Math.Floor(Math.Min((double)MaxContracts,
                FixedRiskDollars / costPerContract));
            if (contracts < 1)
            {
                if (session != null) session.RiskSkipped++;
                if (State == State.Realtime)
                    Print("[F5] SKIP risk budget cannot cover one MNQ contract: "
                        + costPerContract);
                return;
            }

            sequence++;
            string signal = "F5" + (setup == "Continuation" ? "C" : "R")
                + (direction == 1 ? "L" : "S")
                + sequence.ToString("D6", CI);
            SignalTrade meta = new SignalTrade
            {
                Signal = signal,
                SessionKey = session.Key,
                SessionName = session.Label,
                Setup = setup,
                Model = model.ToString(),
                Direction = direction,
                SignalTimeET = Time[0],
                FairPrice = session.FairPrice,
                StopPrice = stop,
                TargetPrice = target,
                PlannedEntry = entry,
                InitialRiskPoints = risk,
                InitialRiskDollars = risk * Instrument.MasterInstrument.PointValue
                    * contracts
            };
            signals[signal] = meta;
            activeTrade = meta;

            // OCO-managed stop and target, no trail, no partial exits.
            SetStopLoss(signal, CalculationMode.Price, stop, false);
            SetProfitTarget(signal, CalculationMode.Price, target);

            entryPending = true;
            entriesToday++;
            session.Entries++;
            session.Submissions++;
            Print("[F5_SIGNAL] state=SUBMITTED id=" + signal
                + " session=" + session.Key + " setup=" + setup
                + " model=" + model + " dir=" + direction
                + " timeET=" + Time[0].ToString("yyyy-MM-ddTHH:mm:ss", CI)
                + " fair=" + session.FairPrice
                + " close=" + entry + " stop=" + stop + " target=" + target
                + " qty=" + contracts + " risk=" + meta.InitialRiskDollars);
            if (direction == 1) EnterLong(contracts, signal);
            else EnterShort(contracts, signal);
        }

        private void EvaluateSignals(FairSession session, DateTime barStartET)
        {
            if (session == null) return;
            session.ObservedBars++;

            if (!session.CompleteOpeningBar ||
                !CanSubmit(session, "Continuation"))
            {
                session.GateBlockedBars++;
                return;
            }
            session.GateReadyBars++;

            double minutes = (barStartET - session.StartET).TotalMinutes;
            if (minutes < 1) return; // First session candle only anchors fair price.

            if (minutes < ContinuationMinutes)
            {
                session.ContinuationBars++;
                int direction = session.FirstBias;
                if (!EnableContinuation || direction == 0) return;
                double departure = direction * (Close[0] - session.FairPrice);
                if (departure + 1e-9 >= MomentumATRMultiple * atr[0])
                {
                    session.ContinuationDeparture++;
                    if (ConfirmEntry(direction, ContinuationConfirmation))
                    {
                        session.ContinuationPass++;
                        Submit(session, "Continuation", direction,
                            ContinuationConfirmation);
                    }
                }
                return;
            }

            session.ReversionBars++;
            if (!EnableReversion) return;
            // Extensions are armed using already completed OHLC data.
            int reversionDirection = Close[0] < session.FairPrice ? 1
                : Close[0] > session.FairPrice ? -1 : 0;
            if (reversionDirection == 1 && session.ShortExtension)
            {
                session.ReversionArmed++;
                if (ConfirmEntry(1, ReversionConfirmation))
                {
                    session.ReversionPass++;
                    Submit(session, "Reversion", 1, ReversionConfirmation);
                }
            }
            else if (reversionDirection == -1 && session.LongExtension)
            {
                session.ReversionArmed++;
                if (ConfirmEntry(-1, ReversionConfirmation))
                {
                    session.ReversionPass++;
                    Submit(session, "Reversion", -1, ReversionConfirmation);
                }
            }
        }

        private void RequestExit(string label)
        {
            if (exitPending || Position.MarketPosition == MarketPosition.Flat
                || activeTrade == null) return;

            exitPending = true;
            if (Position.MarketPosition == MarketPosition.Long)
                ExitLong(label, activeTrade.Signal);
            else if (Position.MarketPosition == MarketPosition.Short)
                ExitShort(label, activeTrade.Signal);
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0 || BarsPeriod.BarsPeriodType != BarsPeriodType.Minute
                || BarsPeriod.Value != 1 || TickSize <= 0
                || Instrument.MasterInstrument.Name != "MNQ") return;

            // Trade collection updates may lag exit execution callbacks.
            DrainCompletedTrades();

            int warmup = Math.Max(StopATRPeriod + 1, 2 * SwingStrength + 2);
            if (CurrentBar < warmup || !timeZonesReady) return;

            ResetDayIfNeeded(Time[0].Date);
            DateTime startET = Time[0].AddMinutes(-1);
            string key, label;
            DateTime localStart, sessionStartET, sessionEndET;
            bool inSession = FindSession(startET,
                out key, out label, out localStart, out sessionStartET,
                out sessionEndET);

            if (!inSession)
            {
                PrintSessionDiagnostics(activeSession);
                if (activeTrade != null &&
                    Position.MarketPosition != MarketPosition.Flat)
                    RequestExit("F5SessionExit");
                activeSession = null;
                currentSessionKey = "";
                UpdateConfirmedSwings();
                return;
            }

            if (key != currentSessionKey)
            {
                if (activeTrade != null &&
                    Position.MarketPosition != MarketPosition.Flat)
                    RequestExit("F5SessionExit");
                ActivateSession(key, label, localStart, sessionStartET,
                    sessionEndET, startET);
            }

            if (activeSession != null && activeSession.CompleteOpeningBar)
            {
                if (High[0] >= activeSession.FairPrice + ReversionExtensionPoints)
                    activeSession.LongExtension = true;
                if (Low[0] <= activeSession.FairPrice - ReversionExtensionPoints)
                    activeSession.ShortExtension = true;
            }

            // End-stamped final M1 session bar can only flatten; never enter.
            if (Time[0] >= sessionEndET)
            {
                PrintSessionDiagnostics(activeSession);
                RequestExit("F5SessionExit");
                UpdateConfirmedSwings();
                return;
            }

            EvaluateSignals(activeSession, startET);
            // A pivot confirmed on this bar becomes eligible NEXT bar only.
            UpdateConfirmedSwings();
        }

        protected override void OnExecutionUpdate(
            Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution == null || execution.Order == null || quantity <= 0)
                return;

            string name = execution.Name;
            SignalTrade meta;
            if (signals.TryGetValue(name, out meta))
            {
                // Every entry fill (including partial fills) is accumulated
                // from passed-by-value execution price and quantity.
                meta.EntryValue += price * quantity;
                meta.EntryQuantity += quantity;
                entryPending = execution.Order.OrderState != OrderState.Filled;
                if (meta.EntryQuantity > 0 &&
                    execution.Order.OrderState == OrderState.Filled)
                {
                    double fill = meta.EntryValue / meta.EntryQuantity;
                    double actualRisk = meta.Direction == 1
                        ? fill - meta.StopPrice : meta.StopPrice - fill;
                    if (State == State.Realtime)
                    {
                        double adverse = meta.Direction == 1
                            ? (fill - meta.PlannedEntry) / TickSize
                            : (meta.PlannedEntry - fill) / TickSize;
                        double cashRisk = Math.Abs(actualRisk)
                            * Instrument.MasterInstrument.PointValue
                            * meta.EntryQuantity
                            + CostReservePerContract * meta.EntryQuantity;
                        if (actualRisk < TickSize - 1e-9 ||
                            adverse > MaxAdverseEntrySlippageTicks ||
                            cashRisk > FixedRiskDollars + 0.01)
                        {
                            orderFault = true;
                            Print("[F5] EMERGENCY excess cash risk/slippage: "
                                + "id=" + name + " risk=" + cashRisk
                                + " slippageTicks=" + adverse);
                            if (marketPosition == MarketPosition.Long)
                                ExitLong("F5RiskExit", name);
                            else if (marketPosition == MarketPosition.Short)
                                ExitShort("F5RiskExit", name);
                            return;
                        }
                    }

                    // Re-anchor the target to ACTUAL completed entry fills
                    // where managed-order update timing permits it.
                    if (actualRisk > TickSize - 1e-9)
                    {
                        double target = Instrument.MasterInstrument.RoundToTickSize(
                            fill + meta.Direction * TargetRR * actualRisk);
                        SetProfitTarget(name, CalculationMode.Price, target);
                    }
                    Print("[F5_SIGNAL] state=ENTRY_FILLED id=" + name
                        + " filledQty=" + meta.EntryQuantity + " avg=" + fill);
                }
                return;
            }

            // Exits belong to the current unique signal; NinjaTrader-managed
            // stop/target order names are usually "Stop loss"/"Profit target".
            if (activeTrade == null) return;
            if (marketPosition != MarketPosition.Flat &&
                execution.Order.OrderAction != OrderAction.Sell &&
                execution.Order.OrderAction != OrderAction.BuyToCover)
                return;

            activeTrade.ExitValue += price * quantity;
            activeTrade.ExitQuantity += quantity;
            if (marketPosition == MarketPosition.Flat)
            {
                activeTrade.FullyExited = true;
                lastFlatBar = CurrentBar;
                entryPending = false;
                exitPending = false;
                if (activeTrade.Setup == "Reversion")
                    pendingReversionAccounting = true;
                Print("[F5_SIGNAL] state=FLAT id=" + activeTrade.Signal
                    + " exitTimeET=" + time.ToString("yyyy-MM-ddTHH:mm:ss", CI)
                    + " exitQty=" + activeTrade.ExitQuantity);
                activeTrade = null;
            }
        }

        protected override void OnOrderUpdate(
            Order order, double limitPrice, double stopPrice, int quantity,
            int filled, double averageFillPrice, OrderState orderState,
            DateTime time, ErrorCode error, string comment)
        {
            if (order == null) return;

            if (orderState == OrderState.Rejected || error != ErrorCode.NoError)
            {
                orderFault = true;
                entryPending = false;
                Print("[F5] ORDER ERROR: " + order.Name + " " + error
                    + " " + orderState + " " + comment);
            }
            else if (signals.ContainsKey(order.Name)
                && orderState == OrderState.Cancelled)
            {
                orderFault = true;
                entryPending = false;
                Print("[F5] CANCELLED ENTRY: inspect pending account positions");
            }
        }

        private static string Csv(string value)
        {
            return "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";
        }

        private static string N(double number)
        {
            return number.ToString("0.########", CI);
        }

        private string UtcTime(DateTime easternTime)
        {
            try
            {
                DateTime unspecified = DateTime.SpecifyKind(easternTime,
                    DateTimeKind.Unspecified);
                if (eastern.IsAmbiguousTime(unspecified)
                    || eastern.IsInvalidTime(unspecified)) return "";
                return TimeZoneInfo.ConvertTimeToUtc(unspecified, eastern)
                    .ToString("yyyy-MM-ddTHH:mm:ssZ", CI);
            }
            catch (Exception)
            {
                return ""; // Fail visibly: never pretend ET == UTC.
            }
        }

        private void DrainCompletedTrades()
        {
            // Loss-streak accounting runs even when file export is disabled.
            // If export is enabled, a missing CSV file must fail closed.
            if (csvFault || (EnableTradeCsv && string.IsNullOrEmpty(exportFile)))
                return;

            try
            {
                // May be updated a bar AFTER OnExecutionUpdate, so this
                // is called on each closed bar and again on termination.
                while (lastExportedTradeIndex < SystemPerformance.AllTrades.Count)
                {
                    Trade t = SystemPerformance.AllTrades[lastExportedTradeIndex];
                    if (t == null || t.Entry == null || t.Exit == null)
                        break;

                    string id = t.Entry.Name ?? "";
                    SignalTrade meta;
                    if (!signals.TryGetValue(id, out meta))
                    {
                        // Never invent metadata or a missing setup/risk.
                        Print("[F5] CSV unmatched trade entry signal: " + id);
                        orderFault = true;
                        csvFault = true;
                        return;
                    }

                    int direction = meta.Direction;
                    double gross = direction * (t.Exit.Price - t.Entry.Price)
                        * t.Quantity * Instrument.MasterInstrument.PointValue;
                    double commission = Math.Abs(t.Commission);
                    double net = gross - commission;
                    double initialRisk = Math.Abs(
                        (t.Entry.Price - meta.StopPrice)
                        * Instrument.MasterInstrument.PointValue * t.Quantity);
                    double rMultiple = initialRisk > 0 ? net / initialRisk : 0;
                    string line = string.Join(",", new string[]
                    {
                        Csv(runId), Csv("F5FairPriceTheoryStrategy"), Csv(id),
                        Csv(meta.SessionKey), Csv(meta.SessionName),
                        Csv(meta.Setup), Csv(meta.Model),
                        Csv(direction == 1 ? "LONG" : "SHORT"),
                        Csv(t.Entry.Time.ToString("yyyy-MM-ddTHH:mm:ss", CI)),
                        Csv(t.Exit.Time.ToString("yyyy-MM-ddTHH:mm:ss", CI)),
                        Csv(UtcTime(t.Entry.Time)), Csv(UtcTime(t.Exit.Time)),
                        N(t.Quantity), N(t.Entry.Price), N(t.Exit.Price),
                        N(meta.FairPrice), N(meta.StopPrice),
                        N(Math.Abs(t.Entry.Price - meta.StopPrice)),
                        N(initialRisk), N(TargetRR), N(meta.TargetPrice),
                        N(gross), N(commission), N(net), N(rMultiple),
                        N(t.MaePoints), N(t.MfePoints),
                        N(t.MaeCurrency), N(t.MfeCurrency),
                        N(t.ProfitCurrency), Csv(t.Exit.Name)
                    });

                    if (EnableTradeCsv)
                        File.AppendAllText(exportFile,
                            line + Environment.NewLine, Encoding.UTF8);

                    lastExportedTradeIndex++;
                    meta.ExportedQuantity += t.Quantity;
                    meta.NetAfterCommission += net;

                    // TradeCollection may split a partial-fill position into
                    // several trades. Count a reversion outcome only ONCE,
                    // after all its entry contracts have been accounted for.
                    if (meta.FullyExited && !meta.Accounted
                        && meta.EntryQuantity > 0
                        && meta.ExportedQuantity >= meta.EntryQuantity)
                    {
                        meta.Accounted = true;
                        if (meta.Setup == "Reversion")
                        {
                            FairSession session;
                            if (sessions.TryGetValue(meta.SessionKey, out session))
                                session.ReversionLosses = meta.NetAfterCommission < 0
                                    ? session.ReversionLosses + 1 : 0;
                            pendingReversionAccounting = false;
                        }
                    }

                    Print("[F5_TRADE] id=" + id + " qty=" + t.Quantity
                        + " net=" + N(net) + " commission=" + N(commission)
                        + " mae=" + N(t.MaePoints) + " mfe=" + N(t.MfePoints));
                }
            }
            catch (Exception e)
            {
                csvFault = true;
                orderFault = true;
                Print("[F5] FATAL CSV write: " + e.Message);
            }
        }

        // ==== Editable strategy inputs ====

        [NinjaScriptProperty]
        [Display(Name = "Enable Asia", GroupName = "01 Sessions", Order = 1)]
        public bool EnableAsia { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Enable London", GroupName = "01 Sessions", Order = 2)]
        public bool EnableLondon { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Enable NY AM", GroupName = "01 Sessions", Order = 3)]
        public bool EnableNYAM { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Enable NY PM", GroupName = "01 Sessions", Order = 4)]
        public bool EnableNYPM { get; set; }

        [NinjaScriptProperty]
        [Range(0, 235900)]
        [Display(Name = "Asia start ET HHmmss", GroupName = "01 Sessions", Order = 5)]
        public int AsiaStartET { get; set; }

        [NinjaScriptProperty]
        [Range(0, 235900)]
        [Display(Name = "Asia end ET HHmmss", GroupName = "01 Sessions", Order = 6)]
        public int AsiaEndET { get; set; }

        [NinjaScriptProperty]
        [Range(0, 235900)]
        [Display(Name = "London start UK HHmmss", GroupName = "01 Sessions", Order = 7)]
        public int LondonStartLocal { get; set; }

        [NinjaScriptProperty]
        [Range(0, 235900)]
        [Display(Name = "London end UK HHmmss", GroupName = "01 Sessions", Order = 8)]
        public int LondonEndLocal { get; set; }

        [NinjaScriptProperty]
        [Range(0, 235900)]
        [Display(Name = "NY AM start ET HHmmss", GroupName = "01 Sessions", Order = 9)]
        public int NYAMStartET { get; set; }

        [NinjaScriptProperty]
        [Range(0, 235900)]
        [Display(Name = "NY AM end ET HHmmss", GroupName = "01 Sessions", Order = 10)]
        public int NYAMEndET { get; set; }

        [NinjaScriptProperty]
        [Range(0, 235900)]
        [Display(Name = "NY PM start ET HHmmss", GroupName = "01 Sessions", Order = 11)]
        public int NYPMStartET { get; set; }

        [NinjaScriptProperty]
        [Range(0, 235900)]
        [Display(Name = "NY PM end ET HHmmss", GroupName = "01 Sessions", Order = 12)]
        public int NYPMEndET { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Enable continuation", GroupName = "02 Setups", Order = 1)]
        public bool EnableContinuation { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Enable reversion", GroupName = "02 Setups", Order = 2)]
        public bool EnableReversion { get; set; }

        [NinjaScriptProperty]
        [Range(2, 90)]
        [Display(Name = "Continuation window minutes", GroupName = "02 Setups", Order = 3)]
        public int ContinuationMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 10.0)]
        [Display(Name = "Departure ATR multiplier", GroupName = "02 Setups", Order = 4)]
        public double MomentumATRMultiple { get; set; }

        [NinjaScriptProperty]
        [Range(1.0, 1000.0)]
        [Display(Name = "Reversion extension points", GroupName = "02 Setups", Order = 5)]
        public double ReversionExtensionPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require target room to fair price", GroupName = "02 Setups", Order = 6)]
        public bool RequireTargetRoomToFair { get; set; }

        [NinjaScriptProperty]
        [Range(1, 20)]
        [Display(Name = "Max consecutive reversion losses", GroupName = "02 Setups", Order = 7)]
        public int ReversionLossStreakLimit { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Continuation confirmation", GroupName = "03 Confirmations", Order = 1)]
        public F5EntryConfirmation ContinuationConfirmation { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Reversion confirmation", GroupName = "03 Confirmations", Order = 2)]
        public F5EntryConfirmation ReversionConfirmation { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "BOS pivot bars each side", GroupName = "03 Confirmations", Order = 3)]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(10, 1000)]
        [Display(Name = "BOS swing lookback M1 bars", GroupName = "03 Confirmations", Order = 4)]
        public int SwingLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 1.0)]
        [Display(Name = "Displacement max wick fraction", GroupName = "03 Confirmations", Order = 5)]
        public double DisplacementMaxWickFraction { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop sizing method", GroupName = "04 Risk", Order = 1)]
        public F5StopSizing StopSizing { get; set; }

        [NinjaScriptProperty]
        [Range(0.25, 1000.0)]
        [Display(Name = "Fixed stop points", GroupName = "04 Risk", Order = 2)]
        public double FixedStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(2, 200)]
        [Display(Name = "ATR period", GroupName = "04 Risk", Order = 3)]
        public int StopATRPeriod { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 20.0)]
        [Display(Name = "ATR stop multiplier", GroupName = "04 Risk", Order = 4)]
        public double ATRStopMultiplier { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000.0)]
        [Display(Name = "Tier low ATR boundary", GroupName = "04 Risk", Order = 5)]
        public double ATRTierLowThreshold { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000.0)]
        [Display(Name = "Tier high ATR boundary", GroupName = "04 Risk", Order = 6)]
        public double ATRTierHighThreshold { get; set; }

        [NinjaScriptProperty]
        [Range(0.25, 1000.0)]
        [Display(Name = "Tier low stop points", GroupName = "04 Risk", Order = 7)]
        public double ATRTierLowStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0.25, 1000.0)]
        [Display(Name = "Tier middle stop points", GroupName = "04 Risk", Order = 8)]
        public double ATRTierMiddleStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0.25, 1000.0)]
        [Display(Name = "Tier high stop points", GroupName = "04 Risk", Order = 9)]
        public double ATRTierHighStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 20.0)]
        [Display(Name = "Reward to risk (R)", GroupName = "04 Risk", Order = 10)]
        public double TargetRR { get; set; }

        [NinjaScriptProperty]
        [Range(1.0, 1000000.0)]
        [Display(Name = "Fixed dollar risk per trade", GroupName = "04 Risk", Order = 11)]
        public double FixedRiskDollars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Maximum contracts", GroupName = "04 Risk", Order = 12)]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 1000.0)]
        [Display(Name = "Cost reserve per contract USD", GroupName = "04 Risk", Order = 13)]
        public double CostReservePerContract { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Max submitted entries per ET day", GroupName = "04 Risk", Order = 14)]
        public int MaxEntriesPerDay { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Max submitted entries per session", GroupName = "04 Risk", Order = 15)]
        public int MaxEntriesPerSession { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Max adverse entry slippage ticks", GroupName = "05 Safety", Order = 1)]
        public int MaxAdverseEntrySlippageTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "MNQ only for realtime entries", GroupName = "05 Safety", Order = 2)]
        public bool MNQOnlyWhenLive { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Export one row per closed trade to CSV", GroupName = "06 Export", Order = 1)]
        public bool EnableTradeCsv { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Print per-session frequency funnel diagnostics", GroupName = "07 Diagnostics", Order = 1)]
        public bool EnableFrequencyDiagnostics { get; set; }
    }
}
