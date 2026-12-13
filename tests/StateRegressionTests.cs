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

            CheckRamTrimTargetSelection();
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
