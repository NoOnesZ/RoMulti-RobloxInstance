using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace RoMulti
{
    internal enum BackgroundPhase
    {
        Off, OpeningDesktop, Preparing, OpeningRoMulti, OpeningRoblox, Ready, Reconnecting, Stopping, Failed, Leftover
    }

    // Starts, watches and stops the one background desktop. Use it from the UI thread.
    internal sealed class BackgroundDesktop : IDisposable
    {
        private const int PresetFps = 30;
        private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
        private readonly Action<string, string> _log;
        private DesktopCard _card;
        private MemoryGuard _guard = new MemoryGuard();
        private MacroAlarm _alarm = new MacroAlarm();
        private readonly SentExtensions _sent = new SentExtensions();
        private bool _adopted;          // the session was open before this view
        private int _run;               // a new number makes every older step stop
        private int _session = -1;
        private int _retries, _heldPid, _silentAsks;
        private bool _signedIn, _toldNoAnswer, _busy, _disposed;
        private string _placeId;
        private bool _wasDisconnected;
        private DateTime _signedInUtc;

        public BackgroundPhase Phase { get; private set; }
        public string Message { get; private set; }
        public SessionStatus Status { get; private set; }
        public BackgroundView View { get; private set; }
        public RobloxInstanceInfo Roblox { get; private set; }
        public double FreeGb { get; private set; }

        public event Action Changed;
        public event Action<string> Notify;

        public BackgroundDesktop(Action<string, string> log)
        {
            _log = log;
            Message = "";
        }

        // Something is open in the background, so RoMulti must not just close.
        public bool IsRunning
        {
            get { return Phase != BackgroundPhase.Off && Phase != BackgroundPhase.Failed; }
        }

        public int SessionId { get { return _session; } }

        // --- Before the start ---

        // Reads Windows settings: not for the UI thread.
        public static StartCheck CheckStart()
        {
            double free;
            uint load;
            AfkOptimizer.GetMemoryStats(out free, out load);
            int session;
            return BackgroundRules.CheckStart(
                BackgroundSetup.ReadStatus(),
                !string.IsNullOrEmpty(RobloxHandleEngine.FindLatestRobloxPlayerExe()),
                ChildSession.TryGetId(out session),
                free);
        }

        // A session that an earlier RoMulti left behind, for example after a crash.
        public void FindLeftover()
        {
            int session;
            if (Phase != BackgroundPhase.Off || !ChildSession.TryGetId(out session)) return;
            _session = session;
            _sent.Unknown();
            Leftover("A background desktop is already open on this PC. Show it here, or stop it.");
        }

        public void Start(DesktopCard card)
        {
            if (IsRunning) return;
            _card = card;
            _adopted = false;
            _sent.Answered(new string[0]);
            _guard = new MemoryGuard();
            Open("Opening the desktop. If Windows asks, type your account password there.");
        }

        public void Adopt(DesktopCard card)
        {
            if (Phase != BackgroundPhase.Leftover || SessionGone()) return;
            _card = card;
            _adopted = true;
            Open("Showing the background desktop again.");
        }

        private void Open(string message)
        {
            int run = ++_run;
            _alarm = new MacroAlarm();
            _signedIn = _toldNoAnswer = false;
            _retries = _silentAsks = _heldPid = 0;
            _placeId = null;
            Status = null;
            Roblox = null;
            DropView();
            View = new BackgroundView();
            View.Reported += (name, code) => { if (name != "Connecting" && name != "Connected") _log("INFO", "Background view: " + name + " " + code); };
            View.SignedIn += () => { if (run == _run) OnSignedIn(run); };
            View.Dropped += (code, text) => { if (run == _run) OnDropped(run, code, text); };
            Set(BackgroundPhase.OpeningDesktop, message); // the window puts the view on the stage now
            _dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (run == _run) Connect(); }));
            Watch(WaitForSignIn(run));
        }

        private void Connect()
        {
            try { View.Connect(); }
            catch (Exception ex) { FailSignIn("The background desktop could not be opened: " + ex.Message); }
        }

        private async Task WaitForSignIn(int run)
        {
            await Task.Delay(TimeSpan.FromSeconds(150));
            if (run == _run && !_signedIn) FailSignIn("Windows did not sign in within 150 seconds.");
        }

        private void OnSignedIn(int run)
        {
            bool first = !_signedIn;
            _signedIn = true;
            _retries = 0;
            if (first)
            {
                _signedInUtc = DateTime.UtcNow;
                Watch(RunSession(run));
            }
            else if (Phase == BackgroundPhase.Reconnecting) Set(BackgroundPhase.Ready, "");
        }

        private void OnDropped(int run, int code, string text)
        {
            if (Phase == BackgroundPhase.Stopping || Phase == BackgroundPhase.Off || Phase == BackgroundPhase.Failed) return;
            int session;
            if (_signedIn && !ChildSession.TryGetId(out session))
            {
                Finish(BackgroundPhase.Off, "The background desktop was signed out.");
                Tell("The background desktop was closed.");
                return;
            }
            if (BackgroundRules.Reconnect(_signedIn, code, _retries))
            {
                _retries++;
                if (_signedIn && Phase == BackgroundPhase.Ready) Set(BackgroundPhase.Reconnecting, "The view was disconnected. Connecting again…");
                Watch(ReconnectSoon(run));
                return;
            }
            _log("WARN", "Background view disconnected: " + code + " " + text);
            if (!_signedIn)
            {
                FailSignIn("Windows did not open the background desktop: " + text +
                    " If the password was refused: lock the PC (Win+L), sign in once with your account password instead of the PIN, then start again.");
                return;
            }
            // The session itself is still there; it signs itself out after 10 minutes without a view.
            DropView();
            Leftover("The view of the background desktop was lost, so the macro cannot click. Show it again, or stop it.");
            Tell("The view of the background desktop was lost. The macro stands still until you show it again.");
        }

        private async Task ReconnectSoon(int run)
        {
            await Task.Delay(1500);
            if (run == _run) Connect();
        }

        // --- The session ---

        private async Task RunSession(int run)
        {
            int session;
            if (!ChildSession.TryGetId(out session)) { Fail("Windows opened no background session."); return; }
            _session = session;
            Set(BackgroundPhase.Preparing, "Preparing the desktop. This takes about half a minute.");

            SessionStatus status = null;
            int starts = 0;
            while (status == null || !status.InputReady)
            {
                double waited = (DateTime.UtcNow - _signedInUtc).TotalSeconds;
                if (status == null && waited > 60) { Fail("RoMulti did not start in the background desktop."); return; }
                if (waited > 90) { Fail("The background desktop did not become ready. Try Repair, then start again."); return; }
                // Asked first: after a RoMulti restart the copy may already be there.
                if (status == null && BackgroundRules.CopyStartDue(starts, waited))
                {
                    status = await Ask(run, "status", "", 400);
                    if (run != _run) return;
                    if (status == null)
                    {
                        starts++;
                        string error = await Task.Run(() => StartCopy(session));
                        if (run != _run) return;
                        if (error != null) _log("WARN", error);
                    }
                }
                await Task.Delay(400);
                if (run != _run) return;
                status = await Ask(run, "status", "", 1500) ?? status;
                if (run != _run) return;
            }
            await Task.Run(() => SessionTask.Delete());
            if (run != _run) return;
            Status = status;

            Set(BackgroundPhase.OpeningRoMulti, "Opening the extensions of this card.");
            await SendExtensions(run);
            if (run != _run) return;

            string problem = "";
            if (Status.RobloxPid == 0) problem = await OpenRobloxAsync(run, "");
            else await Task.Run(() => HoldAnotherClient(Status.RobloxPid));
            if (run != _run) return;
            Set(BackgroundPhase.Ready, problem ?? "");
            await Poll(run);
        }

        private string StartCopy(int session)
        {
            try
            {
                string exe;
                int pid;
                using (var me = Process.GetCurrentProcess())
                {
                    exe = me.MainModule.FileName;
                    pid = me.Id;
                }
                SessionTask.Run(exe, SessionRules.Argument + " " + pid + " " + _card.Id, session);
                return null;
            }
            catch (Exception ex) { return "RoMulti could not be started in the background desktop: " + ex.Message; }
        }

        private Task<SessionStatus> Ask(int run, string verb, string argument, int timeoutMs)
        {
            string pipe = SessionLink.PipeName(_session);
            return Task.Run(() => SessionLinkClient.Ask(pipe, verb, argument, timeoutMs));
        }

        private async Task Poll(int run)
        {
            while (run == _run)
            {
                await Task.Delay(1000);
                if (run != _run) return;
                if (_busy) continue;
                if (Status != null && _silentAsks == 0 && _sent.NeedsSend(_card.ExtensionIds)) await SendExtensions(run);
                if (run != _run) return;
                var status = await Ask(run, "status", SessionLink.Regular, 2500);
                if (run != _run) return;

                double free;
                uint load;
                AfkOptimizer.GetMemoryStats(out free, out load);
                FreeGb = free;
                GuardAnswer memory = _guard.Check(DateTime.UtcNow, free);
                if (memory == GuardAnswer.Warn) Tell("Less than 1 GB of RAM is free. Close a heavy program to keep the background desktop safe.");
                if (memory == GuardAnswer.Stop)
                {
                    Tell("The background desktop was stopped: almost no RAM was free for 30 seconds.");
                    await StopAsync("Stopped, because almost no RAM was free. Close heavy programs before you start again.");
                    return;
                }

                if (status == null)
                {
                    int session;
                    if (!ChildSession.TryGetId(out session))
                    {
                        Finish(BackgroundPhase.Off, "The background desktop was signed out.");
                        Tell("The background desktop was closed.");
                        return;
                    }
                    if (++_silentAsks >= 10 && !_toldNoAnswer)
                    {
                        _toldNoAnswer = true;
                        Message = "RoMulti in the background desktop does not answer. Stop it and start again.";
                        Tell(Message);
                    }
                    Raise();
                    continue;
                }

                if (_toldNoAnswer) Message = "";
                _silentAsks = 0;
                _toldNoAnswer = false;
                Status = status;
                foreach (string notice in status.Notices) Tell(notice);
                if (_alarm.Check(status.SecondsSinceMacro)) Tell("The macro in the background desktop has not clicked for 3 minutes.");
                if (status.RobloxPid != 0 && status.RobloxPid != _heldPid)
                {
                    int pid = status.RobloxPid;
                    _heldPid = pid;
                    await Task.Run(() => HoldAnotherClient(pid));
                    if (run != _run) return;
                }
                if (!string.IsNullOrEmpty(status.GameRequest) && Phase == BackgroundPhase.Ready) await OpenGame(run, status.GameRequest);
                if (run != _run) return;
                Raise();
            }
        }

        // --- Roblox ---

        public void OpenRoblox()
        {
            if (Phase == BackgroundPhase.Ready) Watch(OpenGame(_run, ""));
        }

        private async Task OpenGame(int run, string target)
        {
            if (_busy) return;
            string problem = await OpenRobloxAsync(run, target);
            if (run == _run) Set(BackgroundPhase.Ready, problem ?? "");
        }

        // The order matters: Roblox reads the shared settings file while it starts.
        private async Task<string> OpenRobloxAsync(int run, string target)
        {
            _busy = true;
            try
            {
                Set(BackgroundPhase.OpeningRoblox, "Opening Roblox.");
                string note = null;
                bool preset = await Task.Run(() => RobloxGraphicsSettings.BeginTemporaryLowSpecLaunch(PresetFps, out note));
                if (note != null) _log("WARN", note);
                var status = run == _run ? await Ask(run, "roblox", target, 15000) : null;
                bool opened = status != null && status.Error == null && status.RobloxPid != 0;
                if (preset)
                {
                    int pid = opened ? status.RobloxPid : 0;
                    if (opened)
                        await Task.Run(() => RobloxGraphicsSettings.HoldPreset(pid, StartTime(pid), e => _log("WARN", e)));
                    else
                    {
                        string error = await Task.Run(() => RobloxGraphicsSettings.EndTemporaryLowSpecLaunch());
                        if (error != null) _log("WARN", error);
                    }
                }
                if (run != _run) return null;
                if (!opened) return status == null ? "RoMulti in the background desktop did not answer." : status.Error ?? "Roblox closed again.";
                Status = status;
                _heldPid = status.RobloxPid;
                _guard.Grace(DateTime.UtcNow);
                return null;
            }
            finally { _busy = false; }
        }

        private void HoldAnotherClient(int pid)
        {
            RobloxGraphicsSettings.ResumeHold(
                new[] { new KeyValuePair<int, DateTime>(pid, StartTime(pid)) }, e => _log("WARN", e));
        }

        private static DateTime StartTime(int pid)
        {
            try
            {
                using (var process = Process.GetProcessById(pid)) return process.StartTime.ToUniversalTime();
            }
            catch (ArgumentException) { return DateTime.MinValue; }
            catch (InvalidOperationException) { return DateTime.MinValue; }
            catch (System.ComponentModel.Win32Exception) { return DateTime.MinValue; }
        }

        // From the main window after each scan: Roblox of other sessions, with the log folder already read.
        public void OnScan(IList<RobloxInstanceInfo> otherSessions)
        {
            if (_session < 0 || !IsRunning) return;
            Roblox = otherSessions.Where(x => x.SessionId == _session)
                .OrderByDescending(x => x.StartTime).FirstOrDefault();
            if (Roblox == null) return;
            string place, reason;
            bool disconnected, isNew;
            if (!RobloxLogWatcher.TryGetState(Roblox.ProcessId, out place, out disconnected, out reason, out isNew)) return;
            Roblox.PlaceId = place;
            Roblox.IsDisconnected = disconnected;
            Roblox.DisconnectReason = reason;
            if (place != _placeId || (_wasDisconnected && !disconnected)) _guard.Grace(DateTime.UtcNow);
            _placeId = place;
            _wasDisconnected = disconnected;
            if (isNew) Tell("Roblox in the background desktop was disconnected: " + (reason ?? "lost connection"));
        }

        // --- While it runs ---

        public void ToggleMacroWindow()
        {
            if (Phase == BackgroundPhase.Ready) Watch(Send("macro-window", ""));
        }

        // While it cannot be asked, it counts as running there. A changed tick is sent within a second.
        public bool MayRunExtension(string id)
        {
            return IsRunning && _sent.MayRun(id);
        }

        private async Task SendExtensions(int run)
        {
            var ids = _card.ExtensionIds.ToArray();
            _sent.Sending(ids);
            var status = await Ask(run, "extensions", string.Join(",", ids), 15000);
            if (run != _run || status == null || status.Error != null) return;
            _sent.Answered(ids);
            Status = status;
            Raise();
        }

        private async Task Send(string verb, string argument)
        {
            int run = _run;
            var status = await Ask(run, verb, argument, 15000);
            if (run != _run) return;
            if (status == null || status.Error != null)
                Message = status == null ? "RoMulti in the background desktop did not answer." : status.Error;
            else Status = status;
            Raise();
        }

        public void Stop()
        {
            if (IsRunning && Phase != BackgroundPhase.Stopping) Watch(StopAsync(""));
        }

        public async Task StopAsync(string message)
        {
            _run++;
            Set(BackgroundPhase.Stopping, "Closing the background desktop.");
            bool connecting = !_signedIn;
            if (connecting) DropView(); // or Windows could still open the desktop after the sign-out
            bool gone = await Task.Run(() =>
            {
                SessionTask.Delete();
                bool closed = ChildSession.Logoff();
                if (!connecting) return closed;
                System.Threading.Thread.Sleep(2000);
                return ChildSession.Logoff();
            });
            if (gone) Finish(BackgroundPhase.Off, message);
            else
            {
                DropView();
                Leftover("Windows did not close the background desktop. Try Stop again.");
            }
        }

        // A desktop that was already open keeps running when only showing it failed.
        private void FailSignIn(string message)
        {
            if (!_adopted) { Fail(message); return; }
            DropView();
            Leftover(message);
        }

        private void Leftover(string message)
        {
            int run = ++_run;
            Set(BackgroundPhase.Leftover, message);
            Watch(WaitUntilGone(run));
        }

        // Without a view it signs itself out after 10 minutes.
        private async Task WaitUntilGone(int run)
        {
            while (run == _run && !SessionGone()) await Task.Delay(5000);
        }

        private bool SessionGone()
        {
            int session;
            if (ChildSession.TryGetId(out session)) return false;
            Finish(BackgroundPhase.Off, "The background desktop has closed. Start opens a new one.");
            return true;
        }

        private void Fail(string message)
        {
            _log("ERR", message);
            Watch(FailAsync(message));
        }

        private async Task FailAsync(string message)
        {
            await StopAsync(message);
            if (Phase == BackgroundPhase.Off) Set(BackgroundPhase.Failed, message);
        }

        private void Finish(BackgroundPhase phase, string message)
        {
            _run++;
            _session = -1;
            _sent.Answered(new string[0]);
            Status = null;
            Roblox = null;
            DropView();
            Set(phase, message);
        }

        private void DropView()
        {
            var view = View;
            if (view == null) return;
            View = null;
            Raise(); // the window takes it off the stage first
            view.Dispose();
        }

        // Nothing may end silently: a failing step is shown on the card and the session is closed.
        private async void Watch(Task work)
        {
            try { await work; }
            catch (Exception ex)
            {
                _busy = false;
                _log("ERR", "Background desktop: " + ex.Message);
                if (Phase == BackgroundPhase.Stopping) Leftover("The background desktop could not be closed: " + ex.Message);
                else if (IsRunning) Fail("The background desktop stopped working: " + ex.Message);
            }
        }

        private void Set(BackgroundPhase phase, string message)
        {
            Phase = phase;
            Message = message ?? "";
            if (Message.Length > 0) _log("INFO", Message);
            Raise();
        }

        private void Tell(string text)
        {
            var notify = Notify;
            if (notify != null) notify(text);
        }

        private void Raise()
        {
            var changed = Changed;
            if (changed != null && !_disposed) changed();
        }

        // Does not end the session: whoever closes RoMulti has asked the user before.
        public void Dispose()
        {
            _disposed = true;
            _run++;
            if (View != null) View.Dispose();
            View = null;
        }
    }
}
