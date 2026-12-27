using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace RoMulti
{
    internal static class BackgroundRegressionTests
    {
        private static void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            Console.WriteLine("PASS " + description);
        }

        [STAThread]
        public static void Main(string[] args)
        {
            CheckSetupPlans();
            CheckSetupFailures();
            CheckSetupProtection();
            CheckViewShape();
            CheckSessionRules();
            CheckSessionStart();
            CheckSessionLink();
            CheckInputMonitor();
            CheckStartRules();
            CheckGuards();
            CheckThemeSwitch();
            CheckButtonIcons();
        }

        private static SetupOriginal WasOff()
        {
            return new SetupOriginal { RdpWasOff = true, ServiceStart = 3, Port = 3389 };
        }

        private static SetupOriginal WasOn()
        {
            return new SetupOriginal { RdpWasOff = false, ServiceStart = 2, ServiceWasRunning = true, Port = 3389 };
        }

        // A PC in memory: remembers what each step would have changed.
        private sealed class FakeSetup : ISetupActions
        {
            private readonly SetupOriginal _live;
            private SetupOriginal _saved;
            private bool _undoing;
            public readonly List<SetupStep> Done = new List<SetupStep>();
            public SetupStep? FailAt;
            public SetupStep? FailUndoAt;
            public bool FirewallOff;
            public bool RdpOn;
            public bool HasRules;
            public bool HasSaved { get { return _saved != null; } }

            public FakeSetup(SetupOriginal live, SetupOriginal saved = null)
            {
                _live = live;
                _saved = saved;
                RdpOn = !live.RdpWasOff;
            }

            public SetupOriginal ReadSaved() { return _saved; }
            public SetupOriginal ReadLive() { return _live; }
            public bool RdpIsOff() { return !RdpOn; }

            public void Do(SetupStep step)
            {
                if (!_undoing && FailAt == step) { _undoing = true; throw new InvalidOperationException("step failed"); }
                if (_undoing && FailUndoAt == step) throw new InvalidOperationException("undo failed");
                if (step == SetupStep.CheckFirewall && FirewallOff) { _undoing = true; throw new FirewallOffException(); }
                Done.Add(step);
                if (step == SetupStep.SaveOriginal) _saved = _live;
                if (step == SetupStep.AddBlockRules) HasRules = true;
                if (step == SetupStep.AllowRdp) RdpOn = true;
                if (step == SetupStep.DenyRdp) RdpOn = false;
                if (step == SetupStep.RemoveBlockRules) HasRules = false;
                if (step == SetupStep.DeleteSaved) _saved = null;
            }
        }

        private static void CheckSetupPlans()
        {
            var plan = BackgroundSetup.EnablePlan(null, WasOff());
            Check(plan[0] == SetupStep.SaveOriginal, "Setup saves the originals first");
            Check(plan.IndexOf(SetupStep.CheckFirewall) < plan.IndexOf(SetupStep.AddBlockRules) &&
                  plan.IndexOf(SetupStep.AddBlockRules) < plan.IndexOf(SetupStep.AllowRdp),
                "Setup blocks other devices before Remote Desktop is on");
            Check(plan.IndexOf(SetupStep.AllowRdp) < plan.IndexOf(SetupStep.StartService),
                "Setup turns the setting on before the service starts");
            Check(!BackgroundSetup.EnablePlan(null, WasOn()).Contains(SetupStep.AddBlockRules),
                "Setup adds no block rule for someone who already uses Remote Desktop");
            Check(!BackgroundSetup.EnablePlan(WasOff(), WasOn()).Contains(SetupStep.SaveOriginal),
                "Repair never overwrites saved originals");
            Check(BackgroundSetup.EnablePlan(WasOff(), WasOn()).Contains(SetupStep.AddBlockRules),
                "Repair trusts the saved originals, not the live value");

            var remove = BackgroundSetup.RemovePlan(WasOff());
            Check(remove.IndexOf(SetupStep.DenyRdp) < remove.IndexOf(SetupStep.RemoveBlockRules) &&
                  remove[remove.Count - 1] == SetupStep.DeleteSaved,
                "Removal turns Remote Desktop off before it drops the block rules");
            Check(remove.Contains(SetupStep.StopServices) && !BackgroundSetup.RemovePlan(WasOn()).Contains(SetupStep.StopServices),
                "Removal stops the service only when it was not running before");
            Check(!BackgroundSetup.RemovePlan(WasOn()).Contains(SetupStep.DenyRdp),
                "Removal leaves Remote Desktop on for someone who had it on");
        }

        private static void CheckSetupFailures()
        {
            var fake = new FakeSetup(WasOff());
            Check(BackgroundSetup.Enable(fake) == 0 && fake.RdpOn && fake.HasRules && fake.HasSaved, "A clean setup reports success");
            Check(BackgroundSetup.Remove(fake) == 0 && !fake.RdpOn && !fake.HasRules && !fake.HasSaved, "Removal puts everything back");

            foreach (SetupStep step in BackgroundSetup.EnablePlan(null, WasOff()))
            {
                fake = new FakeSetup(WasOff()) { FailAt = step };
                Check(BackgroundSetup.Enable(fake) == 1 && !fake.RdpOn && !fake.HasRules && !fake.HasSaved,
                    "A setup that fails at " + step + " is undone completely");
            }

            fake = new FakeSetup(WasOff()) { FailAt = SetupStep.StartService, FailUndoAt = SetupStep.DenyRdp };
            Check(BackgroundSetup.Enable(fake) == 2 && fake.RdpOn && fake.HasRules && fake.HasSaved,
                "Block rules and originals stay when Remote Desktop could not be turned off");

            fake = new FakeSetup(WasOff()) { FailAt = SetupStep.StartService, FailUndoAt = SetupStep.ServiceStartType };
            Check(BackgroundSetup.Enable(fake) == 1 && !fake.RdpOn && fake.HasSaved,
                "Originals stay when a later part of the undo failed, so removal can be tried again");

            fake = new FakeSetup(WasOff()) { FirewallOff = true };
            Check(BackgroundSetup.Enable(fake) == 3 && !fake.RdpOn && !fake.HasSaved, "Setup refuses while Windows Firewall is off");

            fake = new FakeSetup(WasOn()) { FailAt = SetupStep.StartService };
            Check(BackgroundSetup.Enable(fake) == 1 && fake.RdpOn && !fake.HasSaved,
                "A failed setup leaves Remote Desktop on for someone who had it on");

            fake = new FakeSetup(WasOff());
            Check(BackgroundSetup.Remove(fake) == 0 && fake.Done.Count == 0, "Removal without a saved record changes nothing");
        }

        private static void CheckSetupProtection()
        {
            Check(!BackgroundSetup.IsProtected(true, true, 1, true), "One missing block rule is not protected");
            Check(!BackgroundSetup.IsProtected(true, true, 2, false), "Firewall off is not protected");
            Check(BackgroundSetup.IsProtected(true, true, 2, true), "Both rules with the firewall on are protected");
            Check(BackgroundSetup.IsProtected(false, true, 0, false), "Remote Desktop off is safe");
            Check(BackgroundSetup.IsProtected(true, false, 0, true), "Someone's own Remote Desktop is not judged");

            string verb;
            Check(BackgroundSetup.TryParseVerb(new[] { "--background-setup", "enable" }, out verb) && verb == "enable", "Setup argument is recognized");
            Check(!BackgroundSetup.TryParseVerb(new[] { "--background-setup", "format" }, out verb) &&
                  !BackgroundSetup.TryParseVerb(new[] { "enable" }, out verb) && !BackgroundSetup.TryParseVerb(null, out verb),
                "Unknown setup arguments are refused");

            // Read-only look at this PC: must work without administrator and must not throw.
            var status = BackgroundSetup.ReadStatus();
            Check(status != null && status.Problem != null, "The setup status can be read without administrator");
            WindowsSetupActions.IsFirewallOn();
            Check(new WindowsSetupActions().CountBlockRules() >= 0, "Firewall state and rules can be read without administrator");
        }

        private static void CheckViewShape()
        {
            var wide = BackgroundViewFrame.Fit(new System.Windows.Size(1600, 720));
            Check(wide.Width == 1280 && wide.Height == 720, "A wide stage keeps the shape of the background desktop");
            var tall = BackgroundViewFrame.Fit(new System.Windows.Size(640, 900));
            Check(tall.Width == 640 && tall.Height == 360, "A tall stage keeps the shape of the background desktop");
            var none = BackgroundViewFrame.Fit(new System.Windows.Size(0, 0));
            Check(none.Width == 0 && none.Height == 0, "A closed stage does not break the layout");

            bool refused = false;
            try { SessionTask.Run("x.exe", "", ChildSession.OwnId()); }
            catch (InvalidOperationException) { refused = true; }
            Check(refused, "Nothing is ever started in the user's own session through the task");
        }

        private static void CheckSessionRules()
        {
            Check(!SessionRules.MayRunInSession(1, 1), "The copy never runs in the user's own session");
            Check(!SessionRules.MayRunInSession(0, 1), "The copy never runs in the services session");
            Check(!SessionRules.MayRunInSession(-1, 1) && !SessionRules.MayRunInSession(3, -1), "The copy never runs when a session is unknown");
            Check(SessionRules.MayRunInSession(3, 1), "The copy runs in the background session");

            var allowed = new[] { @"C:\Windows", @"C:\Users\x\AppData\Local\Roblox", "", null };
            Check(!SessionRules.ShouldClose(1, 3, 1, @"C:\Apps\StarDesk.exe", allowed), "A program on the main desktop is never closed");
            Check(!SessionRules.ShouldClose(1, 1, 1, @"C:\Apps\StarDesk.exe", allowed), "Nothing is closed when the copy is on the main desktop");
            Check(!SessionRules.ShouldClose(0, 0, 1, @"C:\Apps\StarDesk.exe", allowed), "A Windows service is never closed");
            Check(SessionRules.ShouldClose(3, 3, 1, @"C:\Apps\StarDesk.exe", allowed), "A startup app in the background session is closed");
            Check(!SessionRules.ShouldClose(3, 3, 1, @"c:\windows\explorer.exe", allowed), "Allowed folders ignore upper and lower case");
            Check(SessionRules.ShouldClose(3, 3, 1, @"C:\WindowsFake\a.exe", allowed), "A folder that only starts like an allowed one is not allowed");
            Check(!SessionRules.ShouldClose(3, 3, 1, @"C:\Users\x\AppData\Local\Bloxstrap\Versions\v1\RobloxPlayerBeta.exe", allowed), "Roblox is never closed as a startup app, wherever it is installed");
            Check(!SessionRules.ShouldClose(3, 3, 1, null, allowed) && !SessionRules.ShouldClose(3, 3, 1, "", allowed), "A program with an unknown path is left alone");

            var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            Check(SessionRules.SecondsSince(now, null) == -1 && SessionRules.SecondsSince(now, now.AddSeconds(-59)) == 59 && SessionRules.SecondsSince(now, now.AddSeconds(5)) == 0, "Time since the last macro input is counted");
            Check(SessionRules.Macro(-1) == MacroState.NotStarted && SessionRules.Macro(59) == MacroState.Working && SessionRules.Macro(60) == MacroState.Stopped, "A macro without a click for 60 seconds is not working");
            Check(!SessionRules.AntiAfkMayRun(179) && SessionRules.AntiAfkMayRun(180) && SessionRules.AntiAfkMayRun(-1), "Anti-AFK waits until the macro was silent for 3 minutes");
            Check(!SessionRules.ShouldSignOut(now, null) && !SessionRules.ShouldSignOut(now, now.AddSeconds(-599)) && SessionRules.ShouldSignOut(now, now.AddSeconds(-600)), "A session without a view signs out after 10 minutes");
        }

        private static void CheckSessionStart()
        {
            int pid;
            string card, id = DesktopCardStore.NewId();
            Check(SessionRules.TryParseArguments(new[] { "--background-session", "42", id }, out pid, out card) && pid == 42 && card == id, "The start arguments of the copy are read");
            foreach (var bad in new[] { null, new string[0], new[] { "--background-session", "42" }, new[] { "--background-session", "0", id }, new[] { "--background-session", "x", id }, new[] { "--background-session", "42", @"..\x" } })
                Check(!SessionRules.TryParseArguments(bad, out pid, out card), "Wrong start arguments are refused: " + (bad == null ? "none" : string.Join(" ", bad).Trim()));
            int me = Process.GetCurrentProcess().Id;
            Check(!SessionRules.IsStartedInBackground(me), "The copy refuses to run next to its parent");
            Check(!SessionRules.IsStartedInBackground(int.MaxValue), "The copy refuses to run without its parent");

            Check(SessionRules.LaunchArguments("") == "--app" && SessionRules.LaunchArguments(null) == "--app", "Roblox opens its own start page by default");
            Check(SessionRules.LaunchArguments("roblox://experiences/start?placeId=16732694052") == "\"roblox://experiences/start?placeId=16732694052\"", "A saved game is passed to Roblox");
            Check(SessionRules.LaunchArguments("https://www.roblox.com/share?code=1&type=Server") == null && SessionRules.LaunchArguments("roblox://x\" --evil") == null && SessionRules.LaunchArguments("notepad.exe") == null,
                "Anything that is not a Roblox link is refused");
        }

        private static void CheckSessionLink()
        {
            string name = "RoMulti.Background.test-" + Guid.NewGuid().ToString("N");
            var clock = Stopwatch.StartNew();
            Check(SessionLinkClient.Ask(name, "status", "", 300) == null && clock.ElapsedMilliseconds < 2000, "Nobody listening gives no answer in time");
            var asked = new List<string>();
            using (new SessionLinkServer(name, (verb, argument) =>
            {
                lock (asked) asked.Add(verb + ":" + argument);
                if (verb == "slow") Thread.Sleep(700);
                if (verb == "bad") throw new InvalidOperationException("boom");
                return new SessionStatus { InputReady = true, RobloxPid = 77, SecondsSinceMacro = 12, ExtensionErrors = new[] { "a \"quoted\"\r\nline" }, Notices = new[] { "n" } };
            }))
            {
                var answer = SessionLinkClient.Ask(name, "status", "a\r\nb \"c\"", 2000);
                Check(answer != null && answer.InputReady && !answer.DesktopGone && answer.RobloxPid == 77 && answer.SecondsSinceMacro == 12 &&
                    answer.ExtensionErrors[0] == "a \"quoted\"\r\nline" && answer.Notices.Length == 1 && answer.Error == null, "A question gets its answer");
                Check(asked[0] == "status:a\r\nb \"c\"", "A question with line breaks and quotes arrives unchanged");
                Check(SessionLinkClient.Ask(name, "status", "", 2000) != null, "A second question works after the first");
                var failed = SessionLinkClient.Ask(name, "bad", "", 2000);
                Check(failed != null && failed.Error == "boom", "A failing request reports its error");
                Check(SessionLinkClient.Ask(name, "slow", "", 200) == null, "A slow answer is given up in time");
                Check(SessionLinkClient.Ask(name, "status", "", 3000) != null, "The link works again after a given up question");
                using (var silent = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut))
                {
                    silent.Connect(2000);
                    Thread.Sleep(100);
                    Check(SessionLinkClient.Ask(name, "status", "", 5000) != null, "A client that says nothing does not block the others");
                }
            }
            Check(SessionLinkClient.Ask(name, "status", "", 300) == null, "A closed link gives no answer");
        }

        private static void CheckInputMonitor()
        {
            // Only checks that the extra callback changes nothing for Anti-AFK; no input is sent on the user's desktop.
            using (var monitor = new PhysicalInputMonitor(injected => { }))
                Check(monitor.IsAvailable, "The input monitor starts with a callback");
        }

        private static void CheckStartRules()
        {
            Check(BackgroundRules.StartRam(5.0) == RamAnswer.Ok && BackgroundRules.StartRam(4.9) == RamAnswer.Warn &&
                BackgroundRules.StartRam(4.0) == RamAnswer.Warn && BackgroundRules.StartRam(3.9) == RamAnswer.Block, "Start warns below 5 GB of free RAM and is blocked below 4 GB");
            Check(BackgroundRules.Reconnect(false, 516, 0) && BackgroundRules.Reconnect(false, 516, 1) && !BackgroundRules.Reconnect(false, 516, 2), "The first connection is retried twice while the service starts");
            Check(!BackgroundRules.Reconnect(false, 2055, 0), "A refused sign-in is not retried");
            Check(BackgroundRules.Reconnect(true, 2055, 2) && !BackgroundRules.Reconnect(true, 516, 3), "A dropped view reconnects three times");
            Check(BackgroundRules.CopyStartDue(0, 0.4) == false && BackgroundRules.CopyStartDue(0, 0.5) && !BackgroundRules.CopyStartDue(1, 11) && BackgroundRules.CopyStartDue(1, 12) && BackgroundRules.CopyStartDue(2, 30) && !BackgroundRules.CopyStartDue(3, 59),
                "The copy is started at 0.5, 12 and 30 seconds, not more often");

            var ready = new BackgroundSetupStatus { IsSetUp = true, IsProtected = true, ServiceRunning = true };
            Check(BackgroundRules.CheckStart(ready, true, false, 8).Allowed && !BackgroundRules.CheckStart(ready, true, false, 8).Warn, "Start is allowed when everything is ready");
            Check(BackgroundRules.CheckStart(ready, true, false, 4.5).Allowed && BackgroundRules.CheckStart(ready, true, false, 4.5).Warn && !BackgroundRules.CheckStart(ready, true, false, 3).Allowed, "Low RAM warns, very low RAM blocks");
            Check(!BackgroundRules.CheckStart(ready, false, false, 8).Allowed, "Start needs an installed Roblox");
            Check(!BackgroundRules.CheckStart(ready, true, true, 8).Allowed, "Start is refused while another background desktop is open");
            var check = BackgroundRules.CheckStart(new BackgroundSetupStatus { IsProtected = true }, true, false, 8);
            Check(!check.Allowed && check.NeedsSetup && !check.NeedsRepair, "Without the setup the card offers Set up");
            check = BackgroundRules.CheckStart(new BackgroundSetupStatus { IsSetUp = true, IsProtected = false, ServiceRunning = true, Problem = "open" }, true, false, 8);
            Check(!check.Allowed && check.NeedsRepair && check.Text.Contains("open"), "An unprotected Remote Desktop blocks Start and offers Repair");
            check = BackgroundRules.CheckStart(new BackgroundSetupStatus { IsProtected = true, Problem = "changed" }, true, false, 8);
            Check(!check.Allowed && check.NeedsRepair && !check.NeedsSetup, "Changed Windows settings offer Repair");
            check = BackgroundRules.CheckStart(new BackgroundSetupStatus { IsSetUp = true, IsProtected = true, Problem = "stopped" }, true, false, 8);
            Check(!check.Allowed && check.NeedsRepair, "A stopped service offers Repair");
        }

        private static void CheckGuards()
        {
            var t = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            var guard = new MemoryGuard();
            Check(guard.Check(t, 1.5) == GuardAnswer.None && guard.Check(t, 0.9) == GuardAnswer.Warn && guard.Check(t, 0.8) == GuardAnswer.None, "Low memory is told once");
            Check(guard.Check(t, 0.3) == GuardAnswer.None && guard.Check(t.AddSeconds(29), 0.3) == GuardAnswer.None && guard.Check(t.AddSeconds(30), 0.3) == GuardAnswer.Stop, "Very low memory for 30 seconds stops the session");
            guard = new MemoryGuard();
            guard.Check(t, 0.3);
            guard.Check(t.AddSeconds(20), 0.5);
            Check(guard.Check(t.AddSeconds(31), 0.3) != GuardAnswer.Stop && guard.Check(t.AddSeconds(60), 0.3) == GuardAnswer.None && guard.Check(t.AddSeconds(61), 0.3) == GuardAnswer.Stop, "One better reading starts the 30 seconds again");
            guard = new MemoryGuard();
            guard.Grace(t);
            guard.Check(t, 0.3);
            Check(guard.Check(t.AddSeconds(179), 0.3) == GuardAnswer.None, "Nothing is stopped in the first 3 minutes after a start or a join");
            Check(guard.Check(t.AddSeconds(181), 0.3) == GuardAnswer.Stop, "Memory that stays very low after that stops the session");

            var sent = new SentExtensions();
            Check(!sent.NeedsSend(new string[0]) && sent.NeedsSend(new[] { "fisch-macro" }) && !sent.MayRun("fisch-macro"), "A new session has no extensions yet");
            sent.Sending(new[] { "fisch-macro" });
            Check(sent.MayRun("Fisch-Macro") && sent.NeedsSend(new[] { "fisch-macro" }), "Without an answer the extension may run, and the list is sent again");
            sent.Answered(new[] { "fisch-macro" });
            Check(!sent.NeedsSend(new[] { "Fisch-Macro" }) && sent.MayRun("fisch-macro"), "An answered list is not sent twice");
            sent.Sending(new string[0]);
            Check(sent.MayRun("fisch-macro"), "An unticked macro counts as running in the background until the session answers");
            sent.Answered(new string[0]);
            Check(!sent.MayRun("fisch-macro"), "After the answer the macro may run on the main desktop again");
            sent.Unknown();
            Check(sent.MayRun("fisch-macro") && sent.NeedsSend(new string[0]), "In a session that was left open every extension may still run");

            var alarm = new MacroAlarm();
            Check(!alarm.Check(-1) && !alarm.Check(500), "No alarm when the macro was never seen working");
            Check(!alarm.Check(5) && !alarm.Check(179) && alarm.Check(180) && !alarm.Check(181), "One alarm 3 minutes after the macro stopped");
            Check(!alarm.Check(10) && alarm.Check(200), "A new alarm only after the macro worked again");
        }

        private static void CheckButtonIcons()
        {
            var palette = new ThemePalette();
            var button = palette.CreateButton("Games", palette.BgElevated, palette.TextPrimary, palette.BorderSubtle);
            Func<string, System.Windows.UIElement> part = name => (System.Windows.UIElement)button.Template.FindName(name, button);
            button.ApplyTemplate();
            Check(part("icon").Visibility != System.Windows.Visibility.Visible, "A button without an icon leaves no gap");
            Icons.SetGlyph(button, Icons.Games);
            button.Content = "Games (2)"; // the texts of buttons change while the program runs
            Check(part("icon").Visibility == System.Windows.Visibility.Visible && ((System.Windows.Shapes.Path)part("icon")).Data == Icons.Games, "The icon stays when the text of a button changes");
            palette.Apply(false);
            Check(((System.Windows.Shapes.Path)part("icon")).Stroke == palette.TextPrimary && !palette.TextPrimary.IsFrozen, "Icons follow the theme");
            Check(System.Windows.Automation.AutomationProperties.GetName(palette.CreateIconButton(Icons.Close, "Close")) == "Close", "A button with only an icon has a name for screen readers");
            Check(palette.CreateButton("AFK", palette.TealBg, palette.TealAccent, palette.TealAccent).BorderBrush == palette.TealBg, "Tinted buttons have no outline in the text colour");
        }

        private static void CheckThemeSwitch()
        {
            var palette = new ThemePalette();
            var resources = new System.Windows.ResourceDictionary();
            palette.RegisterStyles(resources);
            foreach (object key in resources.Keys)
            {
                var style = resources[key] as System.Windows.Style;
                if (style != null) style.Seal(); // WPF does this when a control uses the style
            }
            // A choice box on the screen, as on the Instances page
            var box = new System.Windows.Controls.ComboBox { Style = (System.Windows.Style)resources[typeof(System.Windows.Controls.ComboBox)] };
            var page = new System.Windows.Controls.Grid { Resources = resources };
            page.Children.Add(box);
            page.Measure(new System.Windows.Size(300, 100));
            page.Arrange(new System.Windows.Rect(0, 0, 300, 100));
            string problem = null;
            try { palette.Apply(false); }
            catch (InvalidOperationException ex) { problem = ex.Message; }
            Check(problem == null && palette.TextPrimary.Color == System.Windows.Media.Color.FromRgb(0x11, 0x18, 0x27), "The theme can change while controls use its styles");
        }
    }
}
