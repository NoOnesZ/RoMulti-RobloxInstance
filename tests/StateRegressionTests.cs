using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace RoMulti
{
    internal static class StateRegressionTests
    {
        private static void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            Console.WriteLine("PASS " + description);
        }

        public static void Main(string[] args)
        {
            CheckPhysicalInputMonitor();
            CheckGraphics(args[0]);
            CheckPresetHold(args[0]);
            CheckSessionFilter(args[0]);
            CheckStageDocking();
            CheckLogs(args[0]);
            CheckBookmarkRoles();
            CheckPerformance();
        }

        private static void CheckPhysicalInputMonitor()
        {
            Check(!PhysicalInputMonitor.ShouldTreatAsPhysicalEvent(0, 0x0101, 0, 0x12, true),
                "PhysicalInputMonitor ignores WM_KEYUP so keyboard-triggered Test Pulse does not self-abort");
            Check(!PhysicalInputMonitor.ShouldTreatAsPhysicalEvent(0, 0x0105, 0, 0x12, true),
                "PhysicalInputMonitor ignores WM_SYSKEYUP");
            Check(!PhysicalInputMonitor.ShouldTreatAsPhysicalEvent(0, 0x0100, 0x10, 0x12, true),
                "PhysicalInputMonitor ignores LLKHF_INJECTED keydown");
            Check(!PhysicalInputMonitor.ShouldTreatAsPhysicalEvent(0, 0x0100, 0x02, 0x12, true),
                "PhysicalInputMonitor ignores LLKHF_LOWER_IL_INJECTED keydown");
            Check(PhysicalInputMonitor.ShouldTreatAsPhysicalEvent(0, 0x0100, 0, 0x12, true),
                "PhysicalInputMonitor detects real WM_KEYDOWN");
            Check(!PhysicalInputMonitor.ShouldTreatAsPhysicalEvent(0, 0x0200, 0x01, 0x03, false),
                "PhysicalInputMonitor ignores LLMHF_INJECTED mouse move");
            Check(PhysicalInputMonitor.ShouldTreatAsPhysicalEvent(0, 0x0200, 0, 0x03, false),
                "PhysicalInputMonitor detects real mouse move");

            using (var monitor = new PhysicalInputMonitor())
            {
                Check(monitor.IsAvailable, "Real PhysicalInputMonitor installs hooks on dedicated message-pump thread");
                monitor.Dispose(); // Verify idempotent Dispose
            }
            Check(true, "Real PhysicalInputMonitor disposes cleanly without hanging");
        }

        private static void CheckGraphics(string root)
        {
            const string original = "<roblox><Item class='UserGameSettings'><Properties>" +
                "<int name='GraphicsQualityLevel'>7</int></Properties></Item></roblox>";
            string path = Path.Combine(root, "settings.xml");
            string backup = Path.Combine(root, "pending.bak");
            string preset = RobloxGraphicsSettings.ApplyLowSpecPresetXml(original, 30);
            string header;
            using (var sha = SHA256.Create())
                header = "30:" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(preset))).Replace("-", "") + "\n";

            File.WriteAllText(backup, header + original);
            try { RobloxGraphicsSettings.RestorePendingFiles(path, backup); }
            catch (FileNotFoundException) { }
            Check(File.Exists(backup), "A missing live XML retains the backup");
            File.WriteAllText(path, "<roblox>");
            try { RobloxGraphicsSettings.RestorePendingFiles(path, backup); }
            catch (XmlException) { }
            Check(File.ReadAllText(backup) == header + original, "Partial live XML retains the original backup");
            File.WriteAllText(path, preset);
            RobloxGraphicsSettings.RestorePendingFiles(path, backup);
            Check(File.ReadAllText(path) == original && !File.Exists(backup), "Recovery succeeds after the live XML stabilizes");

            File.WriteAllText(path, preset);
            File.WriteAllText(backup, header + "<truncated>");
            bool rejected = false;
            try { RobloxGraphicsSettings.RestorePendingFiles(path, backup); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected && File.ReadAllText(path) == preset &&
                Directory.GetFiles(root, "pending.bak.invalid-*").Length == 1,
                "Matching fingerprint cannot apply a truncated backup");

            int retriesRun = 0;
            string quarantineErr = RobloxGraphicsSettings.RestoreWithRetriesAsync(
                () => "Invalid graphics backup was quarantined.",
                () => { retriesRun++; return null; },
                () => false,
                4,
                0).GetAwaiter().GetResult();
            Check(quarantineErr != null && retriesRun == 0,
                "ScheduleRestoreAfterLaunch preserves quarantine error instead of overwriting with null");

            string fps360 = RobloxGraphicsSettings.ApplyFpsCapXml(original, 360);
            Check(fps360.Contains("<int name=\"FramerateCap\">360</int>") &&
                fps360.Contains("<int name=\"GraphicsQualityLevel\">7</int>") &&
                !fps360.Contains("ReducedMotion"),
                "ApplyFpsCapXml writes 360 FPS cap without altering existing graphics quality");

            string fpsClampedHigh = RobloxGraphicsSettings.ApplyFpsCapXml(original, 999);
            Check(fpsClampedHigh.Contains("<int name=\"FramerateCap\">360</int>"),
                "ApplyFpsCapXml clamps values above 360 to 360");

            string fpsClampedLow = RobloxGraphicsSettings.ApplyFpsCapXml(original, 10);
            Check(fpsClampedLow.Contains("<int name=\"FramerateCap\">30</int>"),
                "ApplyFpsCapXml clamps values below 30 to 30");

            string smooth360 = RobloxGraphicsSettings.ApplySmoothMainPresetXml(original, 2, 360);
            Check(smooth360.Contains("<int name=\"FramerateCap\">360</int>") &&
                smooth360.Contains("<int name=\"GraphicsQualityLevel\">2</int>"),
                "ApplySmoothMainPresetXml supports custom 360 FPS cap alongside low graphics preset");

            // Roundtrip backup recovery with 360 FPS cap header must succeed (not quarantine).
            string preset360 = RobloxGraphicsSettings.ApplyLowSpecPresetXml(original, 360);
            string header360;
            using (var sha = SHA256.Create())
                header360 = "360:" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(preset360))).Replace("-", "") + "\n";
            File.WriteAllText(path, preset360);
            File.WriteAllText(backup, header360 + original);
            RobloxGraphicsSettings.RestorePendingFiles(path, backup);
            Check(File.ReadAllText(path) == original && !File.Exists(backup),
                "RestorePendingFiles accepts and restores a 360 FPS recovery backup header");
        }

        private static string Settings(int fps, int quality)
        {
            return "<roblox><Item class='UserGameSettings'><Properties><int name='FramerateCap'>" + fps +
                "</int><int name='GraphicsQualityLevel'>" + quality + "</int><string name='Other'>keep</string></Properties></Item></roblox>";
        }

        private static string ReadSettings(string path)
        {
            var document = new XmlDocument();
            document.Load(path);
            return document.SelectSingleNode("//*[@name='FramerateCap']").InnerText + "/" +
                document.SelectSingleNode("//*[@name='GraphicsQualityLevel']").InnerText;
        }

        private static bool Eventually(Func<bool> condition, int timeoutMs)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < timeoutMs)
            {
                try { if (condition()) return true; }
                catch (IOException) { }
                catch (XmlException) { }
                System.Threading.Thread.Sleep(30);
            }
            return false;
        }

        private static void CheckPresetHold(string root)
        {
            string folder = Path.Combine(root, "hold");
            Directory.CreateDirectory(folder);
            RobloxGraphicsSettings.FolderOverride = folder;
            RobloxGraphicsSettings.FirstRepairMs = 300;
            RobloxGraphicsSettings.RepairEveryMs = 100;
            RobloxGraphicsSettings.AfterEndMs = 150;
            string path = RobloxGraphicsSettings.GetSettingsXmlPath(), backup = RobloxGraphicsSettings.GetBackupXmlPath();
            try
            {
                string note;
                File.WriteAllText(path, Settings(120, 3));
                Check(RobloxGraphicsSettings.BeginTemporaryLowSpecLaunch(30, out note) && ReadSettings(path) == "30/1", "A low graphics start applies the preset");
                RobloxGraphicsSettings.RepairHeldFiles(path, backup);
                Check(ReadSettings(path) == "120/3" && File.Exists(backup), "The user's values come back and the originals are kept");
                string low = RobloxGraphicsSettings.ApplyLowSpecPresetXml(Settings(120, 3), 30);
                File.WriteAllText(path, low);
                Check(RobloxGraphicsSettings.RepairHeldFiles(path, backup) && ReadSettings(path) == "120/3", "Low values that Roblox writes back later are repaired");
                Check(!RobloxGraphicsSettings.RepairHeldFiles(path, backup), "Nothing is written when nothing changed");
                File.WriteAllText(path, Settings(144, 3));
                RobloxGraphicsSettings.RepairHeldFiles(path, backup);
                Check(ReadSettings(path) == "144/3", "A value the user changed meanwhile is left alone");
                File.WriteAllText(path, low);
                RobloxGraphicsSettings.RepairHeldFiles(path, backup);
                Check(ReadSettings(path) == "144/3", "The user's newest value comes back, not the one from before the start");
                File.WriteAllText(path, "<roblox>");
                try { RobloxGraphicsSettings.RepairHeldFiles(path, backup); }
                catch (XmlException) { }
                Check(File.Exists(backup), "A half written settings file keeps the originals");
                File.WriteAllText(path, Settings(144, 3));
                Check(RobloxGraphicsSettings.EndTemporaryLowSpecLaunch() == null && !File.Exists(backup), "A start that failed leaves nothing behind");

                // The whole life of one background client, with a harmless program in its place.
                File.WriteAllText(path, Settings(120, 3));
                RobloxGraphicsSettings.BeginTemporaryLowSpecLaunch(30, out note);
                using (var client = Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
                {
                    RobloxGraphicsSettings.HoldPreset(client.Id, client.StartTime.ToUniversalTime(), null);
                    Check(ReadSettings(path) == "30/1", "The preset stays until Roblox has read it");
                    Check(Eventually(() => ReadSettings(path) == "120/3", 3000), "The user's values are back soon after the start");
                    File.WriteAllText(path, low);
                    Check(Eventually(() => ReadSettings(path) == "120/3", 3000), "They come back again while the client runs");
                    Check(File.Exists(backup), "The originals are kept while the client runs");

                    Check(RobloxGraphicsSettings.ApplyMainSmoothSettings(1, 60, out note), "A Main preset can be chosen while a low graphics client runs");
                    System.Threading.Thread.Sleep(400);
                    Check(ReadSettings(path) == "60/1", "A Main preset with the same low quality is not undone");

                    Check(RobloxGraphicsSettings.RestorePendingPreset(true) == null && File.Exists(backup), "Closing RoMulti keeps the originals while the client runs");
                    client.Kill();
                    client.WaitForExit();
                    File.WriteAllText(path, low);
                    Check(Eventually(() => !File.Exists(backup), 4000) && ReadSettings(path) == "60/1", "The last write of the client is repaired after it ended");
                }
            }
            finally
            {
                RobloxGraphicsSettings.FolderOverride = null;
            }
        }

        private static void CheckStageDocking()
        {
            Check(StageDocking.OnForeground(false, false, true, false) == StageAction.ShowOnStage, "Activating a hidden docked Roblox shows it on the stage");
            Check(StageDocking.OnForeground(false, false, true, true) == StageAction.None, "A borrowed focus never brings RoMulti forward");
            Check(StageDocking.OnForeground(false, true, false, true) == StageAction.None, "A borrowed focus on the stage leaves RoMulti where it is");
            Check(StageDocking.OnForeground(true, false, false, false) == StageAction.RaiseRoblox, "RoMulti in front brings the docked Roblox along");
            Check(StageDocking.OnForeground(false, true, false, false) == StageAction.PutHostBehind, "The docked Roblox in front brings RoMulti along");
            Check(StageDocking.OnForeground(false, false, false, false) == StageAction.None, "Another app in front changes nothing");
            Check(StageDocking.AntiAfkAllowed(true, false), "A docked Roblox that is not in use still gets Anti-AFK");
            Check(!StageDocking.AntiAfkAllowed(true, true), "No pulse into the docked Roblox the user is playing");
            Check(StageDocking.AntiAfkAllowed(false, true), "A Roblox that is not docked keeps today's rule");

            // A second screen left of the first and higher
            var screens = new NativeMethods.RECT { Left = -1920, Top = -300, Right = 1920, Bottom = 1080 };
            var window = new NativeMethods.RECT { Left = -200, Top = 50, Right = 760, Bottom = 590 };
            var away = StageDocking.OutOfSight(window, screens);
            Check(away.Top >= screens.Bottom && away.Left == -200 && away.Right == 760 && away.Bottom - away.Top == 540, "Out of sight is below every screen, with the same size");
            Check(StageDocking.IsInSight(window, screens) && !StageDocking.IsInSight(away, screens), "A window below every screen is not in sight");

            var records = new[]
            {
                new DockRecord { Handle = 77, ProcessId = 5, StartTicks = 123456789, Bounds = new NativeMethods.RECT { Left = -10, Top = 20, Right = 1270, Bottom = 740 }, WasMaximized = true },
                new DockRecord { Handle = 78, ProcessId = 6, StartTicks = 9, Bounds = window }
            };
            var read = DockRecord.Parse(DockRecord.Format(records));
            Check(read.Count == 2 && read[0].Bounds.Left == -10 && read[0].Bounds.Top == 20 && read[0].Bounds.Right == 1270 && read[0].Bounds.Bottom == 740 && read[0].WasMaximized && !read[1].WasMaximized,
                "The original place of a docked window survives a crash exactly");
            Check(read[0].Matches(5, 123456789) && !read[0].Matches(5, 5) && !read[0].Matches(6, 123456789), "A window of another process or a reused process id is left alone");
            Check(DockRecord.Parse(null).Count == 0 && DockRecord.Parse("x|1|2\n77|5|abc|1|2|3|4|0").Count == 0, "Damaged docking data is ignored");
        }

        private static void CheckSessionFilter(string root)
        {
            var first = new RobloxInstanceInfo { ProcessId = 1, SessionId = 1 };
            var background = new RobloxInstanceInfo { ProcessId = 2, SessionId = 3 };
            var second = new RobloxInstanceInfo { ProcessId = 3, SessionId = 1 };
            var unknown = new RobloxInstanceInfo { ProcessId = 4, SessionId = -1 };
            var others = new List<RobloxInstanceInfo>();
            var own = RobloxHandleEngine.SplitBySession(new[] { first, background, second, unknown }, 1, others);
            Check(own.Count == 2 && own[0] == first && own[1] == second, "Only Roblox of the own Windows session is managed, in the same order");
            Check(others.Count == 2 && others[0] == background && others[1] == unknown, "A Roblox with an unknown session is never managed");
            Check(RobloxHandleEngine.SplitBySession(new[] { background }, 1, null).Count == 0, "Other sessions are left out even when nobody asks for them");
            Check(new RobloxInstanceInfo().SessionId == -1, "A session that was not read counts as unknown");

            // The background client started a second later: with only the own list, its log could be given to the own client.
            string dir = Path.Combine(root, "session-logs");
            Directory.CreateDirectory(dir);
            DateTime start = DateTime.UtcNow.AddSeconds(-6);
            var mine = new RobloxInstanceInfo { ProcessId = 6100, SessionId = 1, StartTime = start };
            var other = new RobloxInstanceInfo { ProcessId = 6101, SessionId = 3, StartTime = start.AddSeconds(1) };
            string otherLog = Path.Combine(dir, "0.750_Player_Other_last.log"), myLog = Path.Combine(dir, "0.750_Player_Mine_last.log");
            File.WriteAllText(otherLog, "! Joining game with placeid:777777\n");
            File.SetCreationTimeUtc(otherLog, start.AddSeconds(1.5));
            RobloxLogWatcher.PollLogsForInstances(RobloxHandleEngine.WithOtherSessions(new List<RobloxInstanceInfo> { mine }, new List<RobloxInstanceInfo> { other }), dir);
            string place, reason;
            bool disconnected, alert;
            RobloxLogWatcher.TryGetState(mine.ProcessId, out place, out disconnected, out reason, out alert);
            Check(place == null, "The log of a background client is not given to the own client");
            File.WriteAllText(myLog, "! Joining game with placeid:888888\n");
            File.SetCreationTimeUtc(myLog, start.AddSeconds(0.5));
            RobloxLogWatcher.PollLogsForInstances(RobloxHandleEngine.WithOtherSessions(new List<RobloxInstanceInfo> { mine }, new List<RobloxInstanceInfo> { other }), dir);
            RobloxLogWatcher.TryGetState(mine.ProcessId, out place, out disconnected, out reason, out alert);
            string otherPlace;
            RobloxLogWatcher.TryGetState(other.ProcessId, out otherPlace, out disconnected, out reason, out alert);
            Check(place == "888888" && otherPlace == "777777", "Clients in two sessions each get their own log");
        }

        private static void CheckLogs(string root)
        {
            string oldLog = Path.Combine(root, "old_Player_1.log");
            string currentLog = Path.Combine(root, "current_Player_1.log");
            var instance = new RobloxInstanceInfo { ProcessId = 4200, StartTime = DateTime.UtcNow.AddSeconds(-3) };
            var instances = new[] { instance };
            File.WriteAllText(oldLog, "! Joining game with placeid:99999\nError Code: 277\n");
            File.SetCreationTimeUtc(oldLog, instance.StartTime.AddSeconds(-15));
            RobloxLogWatcher.PollLogsForInstances(instances, root);
            string place, reason;
            bool disconnected, alert;
            RobloxLogWatcher.TryGetState(instance.ProcessId, out place, out disconnected, out reason, out alert);
            Check(place == null && !disconnected, "An older log is not attributed to a new process");

            File.WriteAllText(currentLog, "! Joining game with placeid:22222\n");
            File.SetCreationTimeUtc(currentLog, instance.StartTime.AddSeconds(1));
            RobloxLogWatcher.PollLogsForInstances(instances, root);
            RobloxLogWatcher.TryGetState(instance.ProcessId, out place, out disconnected, out reason, out alert);
            Check(place == "22222" && !disconnected, "The real client log is attached when it appears");

            File.AppendAllText(currentLog, new string('x', 600000) + "\nError Code: 277\n");
            RobloxLogWatcher.PollLogsForInstances(instances, root);
            RobloxLogWatcher.PollLogsForInstances(instances, root);
            RobloxLogWatcher.TryGetState(instance.ProcessId, out place, out disconnected, out reason, out alert);
            Check(disconnected && alert, "A long log line does not block later disconnect events");
            File.AppendAllText(currentLog, "! Joining game with placeid:33333\n");
            RobloxLogWatcher.PollLogsForInstances(instances, root);
            RobloxLogWatcher.TryGetState(instance.ProcessId, out place, out disconnected, out reason, out alert);
            Check(place == "33333" && !disconnected, "Joining again clears disconnect status");

            // Deleting/pruning the log file preserves prior PlaceId & DC state when no replacement exists.
            File.AppendAllText(currentLog, "Error Code: 277\n");
            RobloxLogWatcher.PollLogsForInstances(instances, root);
            File.Delete(currentLog);
            RobloxLogWatcher.PollLogsForInstances(instances, root);
            RobloxLogWatcher.TryGetState(instance.ProcessId, out place, out disconnected, out reason, out alert);
            Check(place == "33333" && disconnected, "Pruning an old log file preserves DC and PlaceId state");

            // Multi-instance rapid launch: neither client is stranded when Client B starts before Client A's log appears.
            string multiDir = Path.Combine(root, "multi-logs");
            Directory.CreateDirectory(multiDir);
            DateTime t0 = DateTime.UtcNow.AddSeconds(-5);
            var clientA = new RobloxInstanceInfo { ProcessId = 5100, StartTime = t0 };
            var clientB = new RobloxInstanceInfo { ProcessId = 5101, StartTime = t0.AddSeconds(1.0) };
            string logA = Path.Combine(multiDir, "0.750_Player_A1_last.log");
            string logB = Path.Combine(multiDir, "0.750_Player_B2_last.log");
            File.WriteAllText(logA, "! Joining game with placeid:111111\n");
            File.WriteAllText(logB, "! Joining game with placeid:222222\n");
            File.SetCreationTimeUtc(logA, t0.AddSeconds(1.5));
            File.SetCreationTimeUtc(logB, t0.AddSeconds(2.5));
            RobloxLogWatcher.PollLogsForInstances(new[] { clientA, clientB }, multiDir);
            string pA, pB, rA, rB;
            bool dA, dB, aA, aB;
            RobloxLogWatcher.TryGetState(clientA.ProcessId, out pA, out dA, out rA, out aA);
            RobloxLogWatcher.TryGetState(clientB.ProcessId, out pB, out dB, out rB, out aB);
            Check(!string.IsNullOrEmpty(pA) && !string.IsNullOrEmpty(pB) && pA != pB,
                "Rapid multi-instance launch attaches distinct logs to both clients without stranding");

            // Identical StartTime ticks: deterministic tie-breaking attaches both clients cleanly.
            string tieDir = Path.Combine(root, "tie-logs");
            Directory.CreateDirectory(tieDir);
            DateTime tSame = DateTime.UtcNow.AddSeconds(-4);
            var tie1 = new RobloxInstanceInfo { ProcessId = 5200, StartTime = tSame };
            var tie2 = new RobloxInstanceInfo { ProcessId = 5201, StartTime = tSame };
            string tLog1 = Path.Combine(tieDir, "0.750_Player_T1_last.log");
            string tLog2 = Path.Combine(tieDir, "0.750_Player_T2_last.log");
            File.WriteAllText(tLog1, "! Joining game with placeid:333333\n");
            File.WriteAllText(tLog2, "! Joining game with placeid:444444\n");
            File.SetCreationTimeUtc(tLog1, tSame.AddSeconds(1.0));
            File.SetCreationTimeUtc(tLog2, tSame.AddSeconds(1.5));
            RobloxLogWatcher.PollLogsForInstances(new[] { tie1, tie2 }, tieDir);
            RobloxLogWatcher.TryGetState(tie1.ProcessId, out pA, out dA, out rA, out aA);
            RobloxLogWatcher.TryGetState(tie2.ProcessId, out pB, out dB, out rB, out aB);
            Check(!string.IsNullOrEmpty(pA) && !string.IsNullOrEmpty(pB) && pA != pB,
                "Identical StartTime ticks attach distinct logs to both clients");

            Check(RobloxLogWatcher.IsValidDiscordWebhookUrl("https://discord.com/api/webhooks/123456789/token"),
                "IsValidDiscordWebhookUrl accepts standard Discord webhook URL");
            Check(!RobloxLogWatcher.IsValidDiscordWebhookUrl("https://discord.com:8443/api/webhooks/123456789/token"),
                "IsValidDiscordWebhookUrl rejects non-default port");
            Check(!RobloxLogWatcher.IsValidDiscordWebhookUrl("https://user:pass@discord.com/api/webhooks/123456789/token"),
                "IsValidDiscordWebhookUrl rejects URL with UserInfo");
        }

        private static void CheckBookmarkRoles()
        {
            var instance = new RobloxInstanceInfo { ProcessId = 12, StartTime = DateTime.UtcNow };
            var launch = new SavedInstanceSession
            {
                ProcessId = 12, StartTimeUtcTicks = instance.StartTime.Ticks, Role = InstanceRole.Main
            };
            Check(GameBookmarkStore.MatchesLaunch(launch, instance), "Direct Main bookmark matches its verified process");
            Check(!GameBookmarkStore.MatchesLaunch(null, instance), "A browser-only launch cannot match a client");
            instance.StartTime = instance.StartTime.AddMilliseconds(1);
            Check(!GameBookmarkStore.MatchesLaunch(launch, instance), "A reused PID cannot claim a bookmark role");
        }

        private static void CheckPerformance()
        {
            var instances = new[] { new RobloxInstanceInfo { Role = InstanceRole.AfkSaver } };
            Check(!AfkOptimizer.ShouldIsolateMain(true, false, instances, (pid, start) => true),
                "Turning off the CPU cap also turns off Main core isolation");
            Check(!AfkOptimizer.ShouldIsolateMain(true, true, instances, (pid, start) => false),
                "Main stays unrestricted when AFK affinity failed");
            Check(AfkOptimizer.ShouldIsolateMain(true, true, instances, (pid, start) => true),
                "A capped AFK client with restricted affinity enables Main isolation");

            Guid highPerformance = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
            Guid saved = Guid.NewGuid();
            Check(!AfkOptimizer.RestoreOwnedPowerPlan(highPerformance, saved, target => false),
                "Failed power-plan restoration reports pending recovery");
            Check(AfkOptimizer.RestoreOwnedPowerPlan(highPerformance, saved, target => target == saved),
                "Power-plan restoration retries the saved plan");
            Check(AfkOptimizer.RestoreOwnedPowerPlan(Guid.NewGuid(), saved,
                target => { throw new InvalidOperationException("Overrode the new power plan"); }),
                "Power-plan restoration leaves the user's new selection in place");

            CheckPowerOverlayAndCpuBoost();
            CheckGpuBoostEngine();
            CheckRamTrimTargetSelection();
        }

        private static void CheckPowerOverlayAndCpuBoost()
        {
            Guid bestPerf = AfkOptimizer.BestPerformanceOverlayScheme;
            Guid balanced = Guid.Empty; // Windows Balanced overlay returns Guid.Empty!
            Guid custom = Guid.NewGuid();

            Check(!AfkOptimizer.RestoreOwnedPowerOverlay(bestPerf, balanced, target => false),
                "Failed power-overlay restoration reports pending recovery");
            Check(AfkOptimizer.RestoreOwnedPowerOverlay(bestPerf, balanced, target => target == balanced),
                "Power-overlay restoration restores Guid.Empty Balanced overlay cleanly");
            Check(AfkOptimizer.RestoreOwnedPowerOverlay(custom, balanced,
                target => { throw new InvalidOperationException("Overrode user overlay"); }),
                "Power-overlay restoration leaves the user's new overlay selection in place");

            uint val;
            string label;
            Check(!AfkOptimizer.TryMapCpuBoostMode("Auto", out val, out label),
                "CPU boost mode Auto does not override PERFBOOSTMODE");
            Check(!AfkOptimizer.TryMapCpuBoostMode("InvalidMode", out val, out label),
                "Unknown CPU boost mode safely falls back to no override");
            Check(AfkOptimizer.TryMapCpuBoostMode("Aggressive", out val, out label) && val == 2u && !string.IsNullOrEmpty(label),
                "CPU boost mode Aggressive maps to PERFBOOSTMODE=2");
            Check(AfkOptimizer.TryMapCpuBoostMode("CoolAfk", out val, out label) && val == 0u && !string.IsNullOrEmpty(label),
                "CPU boost mode CoolAfk maps to PERFBOOSTMODE=0 (Disabled)");

            Check(AfkOptimizer.RestoreOwnedCpuBoost(2u, 2u, 1u, target => target == 1u),
                "CPU boost restoration restores original AC value when our applied value is still active");
            Check(!AfkOptimizer.RestoreOwnedCpuBoost(2u, 2u, 1u, target => false),
                "Failed CPU boost restoration reports pending recovery");
            Check(AfkOptimizer.RestoreOwnedCpuBoost(4u, 2u, 1u,
                target => { throw new InvalidOperationException("Overrode manual PERFBOOSTMODE"); }),
                "CPU boost restoration respects manual user PERFBOOSTMODE changes");

            Guid testScheme = Guid.NewGuid();
            string guardCmd = string.Format("B|{0}|1|0|2", testScheme.ToString("D"));
            Guid parsedScheme;
            uint parsedAc, parsedDc, parsedApplied;
            Check(AfkOptimizer.TryParseCpuBoostGuardCommand(guardCmd, out parsedScheme, out parsedAc, out parsedDc, out parsedApplied) &&
                parsedScheme == testScheme && parsedAc == 1u && parsedDc == 0u && parsedApplied == 2u,
                "CPU boost guard command roundtrips scheme, orig AC/DC, and applied value");
            Check(!AfkOptimizer.TryParseCpuBoostGuardCommand("B|" + Guid.Empty.ToString("D") + "|1|0|2", out parsedScheme, out parsedAc, out parsedDc, out parsedApplied),
                "CPU boost guard rejects Guid.Empty power scheme");
            Check(!AfkOptimizer.TryParseCpuBoostGuardCommand("B|bad-guid|1|0|2", out parsedScheme, out parsedAc, out parsedDc, out parsedApplied),
                "CPU boost guard rejects malformed scheme GUID");

            // Read-only live probe of Windows active power scheme & PERFBOOSTMODE AC index (never writes).
            IntPtr activePtr;
            uint activeRet = NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out activePtr);
            Check(activeRet == 0 && activePtr != IntPtr.Zero, "PowerGetActiveScheme succeeds on host");
            try
            {
                Guid activeScheme = (Guid)System.Runtime.InteropServices.Marshal.PtrToStructure(activePtr, typeof(Guid));
                Guid sub = AfkOptimizer.ProcessorSettingsSubgroup;
                Guid setting = AfkOptimizer.ProcessorPerfBoostMode;
                uint acVal;
                uint readRet = NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref activeScheme, ref sub, ref setting, out acVal);
                Check(readRet == 0 && acVal <= 6u,
                    "Read-only PowerReadACValueIndex reads live PERFBOOSTMODE (" + acVal + ") on active scheme");
            }
            finally
            {
                if (activePtr != IntPtr.Zero) NativeMethods.LocalFree(activePtr);
            }
        }

        private static void CheckGpuBoostEngine()
        {
            // Verify exact NVAPI struct sizes matching NVIDIA/nvapi + nvidiaProfileInspector ABI (x64 Pack=8, Unicode).
            // NVDRS_SETTING: 4 (ver) + 4096 (name) + 20 (5 uint/int) + 4100 (predefined) + 4100 (current) = 12320
            // NVDRS_PROFILE: 4 (ver) + 4096 (name) + 16 (4 uint) = 4116
            // NVDRS_APPLICATION_V4: 8 (2 uint) + 4*4096 (4 strings) + 4 (bitvector1) + 4096 (cmdLine) = 20492
            Check(GpuBoostEngine.GetNvDrsSettingSize() == 12320,
                "NVDRS_SETTING ABI size matches official NVAPI layout (12320 bytes)");
            Check(GpuBoostEngine.GetNvDrsProfileSize() == 4116,
                "NVDRS_PROFILE ABI size matches official NVAPI layout (4116 bytes)");
            Check(GpuBoostEngine.GetNvDrsApplicationV4Size() == 20492,
                "NVDRS_APPLICATION_V4 ABI size matches official NVAPI layout (20492 bytes)");

            var nvSnaps = new[]
            {
                new GpuBoostEngine.NvidiaSettingSnapshot { SettingId = GpuBoostEngine.NvidiaPreferredPStateId, Origin = 'U', Value = 5u },
                new GpuBoostEngine.NvidiaSettingSnapshot { SettingId = GpuBoostEngine.NvidiaPreRenderLimitId, Origin = 'P', Value = 0u },
                new GpuBoostEngine.NvidiaSettingSnapshot { SettingId = GpuBoostEngine.NvidiaQualityEnhancementsId, Origin = 'N', Value = 0u }
            };
            string nvRaw = GpuBoostEngine.SerializeNvidiaSnapshot(nvSnaps);
            var nvParsed = GpuBoostEngine.DeserializeNvidiaSnapshot(nvRaw);
            Check(nvParsed.Count == 3 &&
                nvParsed[0].SettingId == GpuBoostEngine.NvidiaPreferredPStateId && nvParsed[0].Origin == 'U' && nvParsed[0].Value == 5u &&
                nvParsed[1].SettingId == GpuBoostEngine.NvidiaPreRenderLimitId && nvParsed[1].Origin == 'P' &&
                nvParsed[2].SettingId == GpuBoostEngine.NvidiaQualityEnhancementsId && nvParsed[2].Origin == 'N',
                "NVIDIA DRS backup snapshot serializes and deserializes losslessly");
            Check(GpuBoostEngine.DeserializeNvidiaSnapshot("v1;BAD:U:0;ZZZZZZZZ:U:0;1057EB71:Z:1;1057EB71:U:NOHEX").Count == 0,
                "NVIDIA DRS snapshot parser safely ignores corrupted entries");
            Check(GpuBoostEngine.ClassifyNvidiaSettingOrigin(0, 0u, 0u) == 'U' &&
                GpuBoostEngine.ClassifyNvidiaSettingOrigin(0, 1u, 1u) == 'P' &&
                GpuBoostEngine.ClassifyNvidiaSettingOrigin(0, 1u, 0u) == 'N' &&
                GpuBoostEngine.ClassifyNvidiaSettingOrigin(1, 1u, 1u) == 'N' &&
                GpuBoostEngine.ClassifyNvidiaSettingOrigin(2, 0u, 1u) == 'N',
                "ClassifyNvidiaSettingOrigin treats Global/Base inherited settings as absent in current profile");

            var amdSnaps = new[]
            {
                new GpuBoostEngine.AmdGpu3DSnapshot { GpuIndex = 0, AntiLagChanged = true, OriginalAntiLag = false, BoostChanged = true, OriginalBoost = false },
                new GpuBoostEngine.AmdGpu3DSnapshot { GpuIndex = 1, AntiLagChanged = true, OriginalAntiLag = true, BoostChanged = false, OriginalBoost = false }
            };
            string amdRaw = GpuBoostEngine.SerializeAmdSnapshot(amdSnaps);
            var amdParsed = GpuBoostEngine.DeserializeAmdSnapshot(amdRaw);
            Check(!amdRaw.Contains("|") && amdParsed.Count == 2 &&
                amdParsed[0].GpuIndex == 0 && amdParsed[0].AntiLagChanged && !amdParsed[0].OriginalAntiLag && amdParsed[0].BoostChanged &&
                amdParsed[1].GpuIndex == 1 && amdParsed[1].AntiLagChanged && amdParsed[1].OriginalAntiLag && !amdParsed[1].BoostChanged,
                "AMD ADLX guard snapshot serializes without pipe delimiter and roundtrips cleanly");
            Check(GpuBoostEngine.IsAdlxSuccess(0) && GpuBoostEngine.IsAdlxSuccess(1) && GpuBoostEngine.IsAdlxSuccess(2) &&
                !GpuBoostEngine.IsAdlxSuccess(3) && !GpuBoostEngine.IsAdlxSuccess(-1),
                "ADLX result helper treats OK / ALREADY_ENABLED / ALREADY_INITIALIZED as success");

            GpuBoostCapability cap = GpuBoostEngine.DetectCapability();
            Check(cap != null && !string.IsNullOrEmpty(cap.ShortTag) && !string.IsNullOrEmpty(cap.Summary),
                "GpuBoostEngine.DetectCapability returns valid vendor summary (" + cap.ShortTag + ")");

            if (cap.HasNvidiaDrs)
            {
                bool found;
                string probeDetail;
                bool probeOk = GpuBoostEngine.TryProbeNvidiaRobloxProfileReadOnly(out found, out probeDetail);
                Check(probeOk && !string.IsNullOrEmpty(probeDetail),
                    "Live read-only NVIDIA NVAPI DRS probe succeeded (" + probeDetail + ")");
            }
        }

        private static void CheckRamTrimTargetSelection()
        {
            var mainWin = new RobloxWindowInfo { Handle = new IntPtr(101) };
            var afkDockedWin = new RobloxWindowInfo { Handle = new IntPtr(202) };
            var mainInst = new RobloxInstanceInfo { ProcessId = 10, Role = InstanceRole.Main };
            mainInst.Windows.Add(mainWin);
            var afkInst = new RobloxInstanceInfo { ProcessId = 20, Role = InstanceRole.AfkSaver };
            afkInst.Windows.Add(afkDockedWin);
            var windowlessAfk = new RobloxInstanceInfo { ProcessId = 30, Role = InstanceRole.AfkSaver };

            var autoTargets = AfkOptimizer.SelectRamTrimTargets(
                new[] { mainInst, afkInst, windowlessAfk },
                foregroundHwnd: new IntPtr(999),
                isManual: false);
            Check(autoTargets.Count == 2 && autoTargets.Any(x => x.ProcessId == 20) && autoTargets.Any(x => x.ProcessId == 30),
                "Auto RAM trim includes docked and windowless AFK accounts when not foreground");

            var autoSkipFg = AfkOptimizer.SelectRamTrimTargets(
                new[] { afkInst },
                foregroundHwnd: afkDockedWin.Handle,
                isManual: false);
            Check(autoSkipFg.Count == 0, "Auto RAM trim skips an AFK account while it is actively foreground");

            var manualWithAfk = AfkOptimizer.SelectRamTrimTargets(
                new[] { mainInst, afkInst },
                foregroundHwnd: afkDockedWin.Handle,
                isManual: true);
            Check(manualWithAfk.Count == 1 && manualWithAfk[0].ProcessId == 20,
                "Manual Optimize RAM always trims AFK Saver accounts even when docked");

            var manualSelectedMain = AfkOptimizer.SelectRamTrimTargets(
                new[] { mainInst, afkInst },
                foregroundHwnd: IntPtr.Zero,
                isManual: true,
                preferredPid: 10);
            Check(manualSelectedMain.Count == 2 && manualSelectedMain.Any(x => x.ProcessId == 10),
                "Manual Trim RAM with a selected Main PID trims both the selected account and AFK Saver accounts");

            var manualMainOnly = AfkOptimizer.SelectRamTrimTargets(
                new[] { mainInst },
                foregroundHwnd: new IntPtr(999),
                isManual: true);
            Check(manualMainOnly.Count == 1 && manualMainOnly[0].ProcessId == 10,
                "Manual Optimize RAM falls back to non-foreground Main accounts when no AFK Saver accounts exist");

            double beforeMb, afterMb;
            string trimErr;
            bool trimmedSelf = AfkOptimizer.TrimWorkingSet(Process.GetCurrentProcess().Id, out beforeMb, out afterMb, out trimErr);
            Check(trimmedSelf && beforeMb > 0 && trimErr == null,
                "AfkOptimizer.TrimWorkingSet trims current process cleanly without error");
        }
    }
}
