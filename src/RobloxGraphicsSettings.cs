using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Threading.Tasks;

namespace RoMulti
{
    internal static class RobloxGraphicsSettings
    {
        private static readonly object SwapLock = new object();
        private static int _activeLowSpecLaunches;

        // Roblox reads the shared settings file when it starts and writes its own values back later,
        // measured about a minute after the start. So the user's originals are held until every
        // client that was started with the low preset has ended, and are put back again and again.
        private static readonly Dictionary<int, long> HeldClients = new Dictionary<int, long>(); // process id -> start, UTC ticks
        private static DateTime _holdUntilUtc = DateTime.MinValue; // for a start without a known process
        private static bool _holdLoopRunning;

        internal static string FolderOverride = null; // tests only
        internal static int FirstRepairMs = 15000; // Roblox has read the preset by then (measured)
        internal static int RepairEveryMs = 5000;
        internal static int AfterEndMs = 3000;

        private static string SettingsFolder()
        {
            return FolderOverride ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox");
        }

        public static bool IsTemporaryLowSpecSwapActive
        {
            get { lock (SwapLock) { return _activeLowSpecLaunches > 0; } }
        }

        public static string GetSettingsXmlPath()
        {
            return Path.Combine(SettingsFolder(), "GlobalBasicSettings_13.xml");
        }

        public static string GetBackupXmlPath()
        {
            return Path.Combine(SettingsFolder(), "GlobalBasicSettings_13.romulti-pending.bak");
        }

        private static readonly string[] PresetNames =
            { "FramerateCap", "GraphicsQualityLevel", "SavedQualityLevel", "ReducedMotion" };
        private static readonly string[] PresetTypes = { "int", "int", "token", "bool" };

        public static string ApplyLowSpecPresetXml(string xml, int fpsCap)
        {
            return ApplySmoothMainPresetXml(xml, 1, fpsCap);
        }

        public static string ApplySmoothMainPresetXml(string xml, int graphicsLevel, int fpsCap)
        {
            if (string.IsNullOrEmpty(xml)) return xml;
            XmlDocument document = ParseSettings(xml);
            XmlNode properties = GetProperties(document);
            string gfx = Math.Max(1, Math.Min(10, graphicsLevel)).ToString();
            string fps = Math.Max(30, Math.Min(360, fpsCap)).ToString();
            string[] values = { fps, gfx, gfx, "true" };
            for (int i = 0; i < PresetNames.Length; i++)
            {
                XmlElement property = GetProperty(properties, PresetNames[i]);
                if (property == null)
                {
                    property = document.CreateElement(PresetTypes[i]);
                    property.SetAttribute("name", PresetNames[i]);
                    properties.AppendChild(property);
                }
                property.InnerText = values[i];
            }
            return document.OuterXml;
        }

        public static string ApplyFpsCapXml(string xml, int fpsCap)
        {
            if (string.IsNullOrEmpty(xml)) return xml;
            XmlDocument document = ParseSettings(xml);
            XmlNode properties = GetProperties(document);
            string fps = Math.Max(30, Math.Min(360, fpsCap)).ToString();
            XmlElement property = GetProperty(properties, "FramerateCap");
            if (property == null)
            {
                property = document.CreateElement("int");
                property.SetAttribute("name", "FramerateCap");
                properties.AppendChild(property);
            }
            property.InnerText = fps;
            return document.OuterXml;
        }

        public static bool ApplyMainFpsCap(int fpsCap, out string note)
        {
            note = null;
            lock (SwapLock)
            {
                if (_activeLowSpecLaunches > 0)
                {
                    note = "Skipped Main FPS cap update while a temporary AFK low-spec launch is still active.";
                    return false;
                }
                try
                {
                    string path = GetSettingsXmlPath();
                    if (!File.Exists(path))
                    {
                        note = "Roblox graphics settings do not exist yet (launch Roblox once first).";
                        return false;
                    }

                    RestoreOrRepairLocked();
                    string current = File.ReadAllText(path, Encoding.UTF8);
                    string updated = ApplyFpsCapXml(current, fpsCap);
                    if (!string.Equals(current, updated, StringComparison.Ordinal))
                        WriteAtomically(path, updated);
                    UpdateHeldOriginalLocked(updated);
                    return true;
                }
                catch (Exception ex)
                {
                    note = "Could not apply Main FPS cap: " + ex.Message;
                    return false;
                }
            }
        }

        public static bool ApplyMainSmoothSettings(int graphicsLevel, int fpsCap, out string note)
        {
            note = null;
            lock (SwapLock)
            {
                if (_activeLowSpecLaunches > 0)
                {
                    note = "Skipped Low-End Main preset while a temporary AFK low-spec launch is still active.";
                    return false;
                }
                try
                {
                    string path = GetSettingsXmlPath();
                    if (!File.Exists(path))
                    {
                        note = "Roblox graphics settings do not exist yet.";
                        return false;
                    }

                    RestoreOrRepairLocked();
                    string current = File.ReadAllText(path, Encoding.UTF8);
                    string updated = ApplySmoothMainPresetXml(current, graphicsLevel, fpsCap);
                    if (!string.Equals(current, updated, StringComparison.Ordinal))
                        WriteAtomically(path, updated);
                    UpdateHeldOriginalLocked(updated);
                    return true;
                }
                catch (Exception ex)
                {
                    note = "Could not apply Low-End Main preset: " + ex.Message;
                    return false;
                }
            }
        }

        internal static string RestorePresetProperties(string current, string original, int fpsCap)
        {
            XmlDocument document = ParseSettings(current);
            XmlNode currentProperties = GetProperties(document);
            XmlNode originalProperties = GetProperties(ParseSettings(original));
            XmlNode presetProperties = GetProperties(ParseSettings(ApplyLowSpecPresetXml(original, fpsCap)));
            bool changed = false;

            foreach (string name in PresetNames)
            {
                XmlElement entry = GetProperty(currentProperties, name);
                XmlElement applied = GetProperty(presetProperties, name);
                if (entry == null || entry.Name != applied.Name || entry.InnerText.Trim() != applied.InnerText.Trim())
                    continue;

                XmlElement baseline = GetProperty(originalProperties, name);
                if (baseline == null)
                    currentProperties.RemoveChild(entry);
                else if (baseline.Name == entry.Name && baseline.InnerText == entry.InnerText)
                    continue;
                else
                    currentProperties.ReplaceChild(document.ImportNode(baseline, true), entry);
                changed = true;
            }

            return changed ? document.OuterXml : current;
        }

        private static XmlDocument ParseSettings(string xml)
        {
            var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            using (var text = new StringReader(xml))
            using (var reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
                document.Load(reader);
            return document;
        }

        private static XmlNode GetProperties(XmlDocument document)
        {
            XmlNode properties = document.SelectSingleNode("//Item[@class='UserGameSettings']/Properties")
                ?? document.SelectSingleNode("//Item/Properties");
            if (properties == null) throw new InvalidDataException("Roblox graphics properties were not found.");
            return properties;
        }

        private static XmlElement GetProperty(XmlNode properties, string name)
        {
            return properties.SelectSingleNode("*[@name='" + name + "']") as XmlElement;
        }

        public static bool BeginTemporaryLowSpecLaunch(int fpsCap, out string note)
        {
            note = null;
            lock (SwapLock)
            {
                try
                {
                    string path = GetSettingsXmlPath();
                    if (!File.Exists(path))
                    {
                        note = "Roblox graphics settings do not exist yet. Using the current defaults.";
                        return false;
                    }

                    if (_activeLowSpecLaunches == 0)
                    {
                        RestorePendingLocked();
                        string original = File.ReadAllText(path, Encoding.UTF8);
                        string preset = ApplyLowSpecPresetXml(original, fpsCap);
                        if (string.Equals(original, preset, StringComparison.Ordinal)) return false;

                        WriteAtomically(GetBackupXmlPath(), Math.Max(30, Math.Min(360, fpsCap)) + ":" +
                            Fingerprint(preset) + "\n" + original);
                        WriteAtomically(path, preset);
                    }

                    _activeLowSpecLaunches++;
                    return true;
                }
                catch (Exception ex)
                {
                    note = "Could not apply the temporary graphics preset: " + ex.Message;
                    return false;
                }
            }
        }

        // Call after BeginTemporaryLowSpecLaunch succeeded and Roblox was started.
        // A process id of 0 means Windows did not say which client it is; then the originals are held for 3 minutes.
        public static void HoldPreset(int pid, DateTime startTimeUtc, Action<string> reportFailure)
        {
            lock (SwapLock)
            {
                if (pid != 0 && startTimeUtc != DateTime.MinValue) HeldClients[pid] = startTimeUtc.Ticks;
                else _holdUntilUtc = DateTime.UtcNow.AddMinutes(3);
            }
            Task.Delay(FirstRepairMs).ContinueWith(_ =>
            {
                lock (SwapLock)
                {
                    if (_activeLowSpecLaunches > 0) _activeLowSpecLaunches--;
                }
                RunHoldLoop(reportFailure);
            });
        }

        // After a RoMulti restart: originals are still held and Roblox still runs.
        public static bool ResumeHold(IList<KeyValuePair<int, DateTime>> running, Action<string> reportFailure)
        {
            lock (SwapLock)
            {
                if (running == null || running.Count == 0 || !File.Exists(GetBackupXmlPath())) return false;
                foreach (var client in running)
                    if (client.Value != DateTime.MinValue) HeldClients[client.Key] = client.Value.ToUniversalTime().Ticks;
                if (!IsHeldLocked()) return false;
            }
            Task.Run(() => RunHoldLoop(reportFailure));
            return true;
        }

        private static async void RunHoldLoop(Action<string> reportFailure)
        {
            lock (SwapLock)
            {
                if (_holdLoopRunning) return;
                _holdLoopRunning = true;
            }
            string reported = null;
            int failures = 0;
            while (true)
            {
                string error = null;
                bool held;
                lock (SwapLock)
                {
                    held = IsHeldLocked();
                    // While another client is starting, the file must keep the preset it is about to read.
                    if (_activeLowSpecLaunches == 0)
                    {
                        try { RepairHeldFiles(GetSettingsXmlPath(), GetBackupXmlPath()); }
                        catch (Exception ex) { error = "Could not restore the temporary Roblox graphics preset: " + ex.Message; }
                    }
                }
                // Roblox may be writing at this very moment; only a lasting problem is worth a message.
                failures = error == null ? 0 : failures + 1;
                if (failures == 6 && error != reported && reportFailure != null)
                {
                    reported = error;
                    reportFailure(error);
                }
                if (held)
                {
                    await Task.Delay(RepairEveryMs).ConfigureAwait(false);
                    continue;
                }

                // Roblox writes the file once more while it closes.
                await Task.Delay(AfterEndMs).ConfigureAwait(false);
                lock (SwapLock)
                {
                    if (IsHeldLocked() || _activeLowSpecLaunches > 0) continue;
                    _holdLoopRunning = false;
                }
                string last = await RestoreWithRetriesAsync(
                    () => RestorePendingPreset(), () => RestorePendingPreset(),
                    () => File.Exists(GetBackupXmlPath()), 4, 1000).ConfigureAwait(false);
                if (last != null && reportFailure != null) reportFailure(last);
                return;
            }
        }

        private static bool IsHeldLocked()
        {
            var ended = new List<int>();
            foreach (var client in HeldClients)
                if (!IsRunning(client.Key, client.Value)) ended.Add(client.Key);
            foreach (int pid in ended) HeldClients.Remove(pid);
            return HeldClients.Count > 0 || DateTime.UtcNow < _holdUntilUtc;
        }

        private static bool IsRunning(int pid, long startTicksUtc)
        {
            try
            {
                using (var process = Process.GetProcessById(pid))
                    return !process.HasExited &&
                        Math.Abs(process.StartTime.ToUniversalTime().Ticks - startTicksUtc) < TimeSpan.TicksPerSecond * 2;
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return true; } // it exists, Windows just does not say more
        }

        internal static async Task<string> RestoreWithRetriesAsync(
            Func<string> initialAttempt,
            Func<string> retryAttempt,
            Func<bool> backupExists,
            int maxRetries,
            int delayMs)
        {
            string error = initialAttempt();
            for (int i = 0; i < maxRetries && error != null; i++)
            {
                // If backup was quarantined or already removed, preserve the failure message instead of overwriting with null.
                if (!backupExists()) break;
                if (delayMs > 0) await Task.Delay(delayMs).ConfigureAwait(false);
                if (!backupExists()) break;
                error = retryAttempt();
            }
            return error;
        }

        public static string EndTemporaryLowSpecLaunch()
        {
            lock (SwapLock)
            {
                if (_activeLowSpecLaunches > 0) _activeLowSpecLaunches--;
                return _activeLowSpecLaunches == 0 ? TryRestorePendingLocked() : null; // keeps the originals while a client is held
            }
        }

        public static string RestorePendingPreset(bool closing = false)
        {
            lock (SwapLock)
            {
                if (closing) _activeLowSpecLaunches = 0;
                return _activeLowSpecLaunches == 0 ? TryRestorePendingLocked() : null;
            }
        }

        private static string TryRestorePendingLocked()
        {
            try
            {
                RestoreOrRepairLocked();
                return null;
            }
            catch (Exception ex)
            {
                return "Could not restore the temporary Roblox graphics preset: " + ex.Message;
            }
        }

        private static void RestorePendingLocked()
        {
            RestorePendingFiles(GetSettingsXmlPath(), GetBackupXmlPath());
        }

        private static void RestoreOrRepairLocked()
        {
            if (IsHeldLocked()) RepairHeldFiles(GetSettingsXmlPath(), GetBackupXmlPath());
            else RestorePendingLocked();
        }

        private static void UpdateHeldOriginalLocked(string settings)
        {
            string backup = GetBackupXmlPath();
            if (!File.Exists(backup)) return;
            string recovery = File.ReadAllText(backup, Encoding.UTF8);
            WriteAtomically(backup, recovery.Substring(0, recovery.IndexOf('\n') + 1) + settings);
        }

        // Puts back each preset value that is in the file again, and keeps the backup.
        // A value that is not the preset is the user's own choice and becomes the new original.
        internal static bool RepairHeldFiles(string path, string backup)
        {
            if (!File.Exists(backup)) return false;
            int fpsCap;
            string fingerprint;
            string original = ReadBackup(backup, out fpsCap, out fingerprint);
            string current = File.ReadAllText(path, Encoding.UTF8);
            string repaired = RestorePresetProperties(current, original, fpsCap);
            string newOriginal = AdoptUserValues(current, original, fpsCap);
            if (!string.Equals(newOriginal, original, StringComparison.Ordinal))
                WriteAtomically(backup, fpsCap + ":" + fingerprint + "\n" + newOriginal);
            if (string.Equals(repaired, current, StringComparison.Ordinal)) return false;
            if (!string.Equals(File.ReadAllText(path, Encoding.UTF8), current, StringComparison.Ordinal))
                return false; // Roblox is writing; the next round looks again
            WriteAtomically(path, repaired);
            return true;
        }

        private static string AdoptUserValues(string current, string original, int fpsCap)
        {
            XmlNode currentProperties = GetProperties(ParseSettings(current));
            XmlDocument document = ParseSettings(original);
            XmlNode originalProperties = GetProperties(document);
            XmlNode presetProperties = GetProperties(ParseSettings(ApplyLowSpecPresetXml(original, fpsCap)));
            bool changed = false;
            foreach (string name in PresetNames)
            {
                XmlElement entry = GetProperty(currentProperties, name);
                XmlElement applied = GetProperty(presetProperties, name);
                XmlElement baseline = GetProperty(originalProperties, name);
                if (entry == null || (entry.Name == applied.Name && entry.InnerText.Trim() == applied.InnerText.Trim())) continue;
                if (baseline != null && baseline.Name == entry.Name && baseline.InnerText == entry.InnerText) continue;
                XmlNode copy = document.ImportNode(entry, true);
                if (baseline == null) originalProperties.AppendChild(copy);
                else originalProperties.ReplaceChild(copy, baseline);
                changed = true;
            }
            return changed ? document.OuterXml : original;
        }

        internal static void RestorePendingFiles(string path, string backup)
        {
            if (!File.Exists(backup)) return;
            int fpsCap;
            string header;
            string original = ReadBackup(backup, out fpsCap, out header);

            string current = File.ReadAllText(path, Encoding.UTF8);
            string restored = Fingerprint(current) == header
                ? original
                : RestorePresetProperties(current, original, fpsCap);
            if (!string.Equals(current, restored, StringComparison.Ordinal))
            {
                if (!string.Equals(File.ReadAllText(path, Encoding.UTF8), current, StringComparison.Ordinal))
                    throw new IOException("Roblox rewrote the settings during recovery.");
                WriteAtomically(path, restored);
            }

            File.Delete(backup);
        }

        private static string ReadBackup(string backup, out int fpsCap, out string fingerprint)
        {
            string recovery = File.ReadAllText(backup, Encoding.UTF8);
            int separator = recovery.IndexOf('\n');
            if (separator < 0)
            {
                throw QuarantineRecovery(backup, new InvalidDataException("Missing recovery header."));
            }
            string header = recovery.Substring(0, separator);
            fpsCap = 30;
            int colon = header.IndexOf(':');
            if (colon >= 0)
            {
                if (!int.TryParse(header.Substring(0, colon), out fpsCap) || fpsCap < 30 || fpsCap > 360)
                {
                    throw QuarantineRecovery(backup, new InvalidDataException("Invalid recovery FPS cap."));
                }
                header = header.Substring(colon + 1);
            }
            if (header.Length != 64 || Array.Exists(header.ToCharArray(), c => !Uri.IsHexDigit(c)))
                throw QuarantineRecovery(backup, new InvalidDataException("Invalid recovery fingerprint."));

            fingerprint = header;
            string original = recovery.Substring(separator + 1);
            try
            {
                GetProperties(ParseSettings(original));
            }
            catch (XmlException ex)
            {
                throw QuarantineRecovery(backup, ex);
            }
            catch (InvalidDataException ex)
            {
                throw QuarantineRecovery(backup, ex);
            }
            return original;
        }

        private static InvalidDataException QuarantineRecovery(string backup, Exception cause)
        {
            File.Move(backup, backup + ".invalid-" + Guid.NewGuid().ToString("N"));
            return new InvalidDataException("Invalid graphics backup was quarantined.", cause);
        }

        private static string Fingerprint(string content)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(content))).Replace("-", "");
        }

        private static void WriteAtomically(string path, string content)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, content, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }
}
