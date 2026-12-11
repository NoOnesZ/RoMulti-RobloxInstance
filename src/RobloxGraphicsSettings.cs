using System;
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

        public static string GetSettingsXmlPath()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Roblox",
                "GlobalBasicSettings_13.xml");
        }

        public static string GetBackupXmlPath()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Roblox",
                "GlobalBasicSettings_13.romulti-pending.bak");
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
            string fps = Math.Max(30, Math.Min(240, fpsCap)).ToString();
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

                    RestorePendingLocked();
                    string current = File.ReadAllText(path, Encoding.UTF8);
                    string updated = ApplySmoothMainPresetXml(current, graphicsLevel, fpsCap);
                    if (!string.Equals(current, updated, StringComparison.Ordinal))
                        WriteAtomically(path, updated);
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

                        WriteAtomically(GetBackupXmlPath(), Math.Max(30, Math.Min(240, fpsCap)) + ":" +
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

        public static void ScheduleRestoreAfterLaunch(int delayMs, Action<string> reportFailure)
        {
            int waitMs = Math.Max(2000, Math.Min(15000, delayMs));
            Task.Delay(waitMs).ContinueWith(_ =>
            {
                string error = EndTemporaryLowSpecLaunch();
                if (error != null && reportFailure != null) reportFailure(error);
            });
        }

        public static string EndTemporaryLowSpecLaunch()
        {
            lock (SwapLock)
            {
                if (_activeLowSpecLaunches > 0) _activeLowSpecLaunches--;
                return _activeLowSpecLaunches == 0 ? TryRestorePendingLocked() : null;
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
                RestorePendingLocked();
                return null;
            }
            catch (Exception ex)
            {
                return "Could not restore the temporary Roblox graphics preset: " + ex.Message;
            }
        }

        private static void RestorePendingLocked()
        {
            string backup = GetBackupXmlPath();
            if (!File.Exists(backup)) return;

            string recovery = File.ReadAllText(backup, Encoding.UTF8);
            int separator = recovery.IndexOf('\n');
            if (separator < 0)
            {
                TryDeleteBackup(backup);
                throw new InvalidDataException("Removed corrupted graphics recovery file.");
            }
            string header = recovery.Substring(0, separator);
            int fpsCap = 30;
            int colon = header.IndexOf(':');
            if (colon >= 0)
            {
                if (!int.TryParse(header.Substring(0, colon), out fpsCap) || fpsCap < 30 || fpsCap > 240)
                {
                    TryDeleteBackup(backup);
                    throw new InvalidDataException("Removed invalid graphics recovery file.");
                }
                header = header.Substring(colon + 1);
            }
            if (header.Length != 64)
            {
                TryDeleteBackup(backup);
                throw new InvalidDataException("Removed corrupted graphics recovery fingerprint.");
            }

            string path = GetSettingsXmlPath();
            if (!File.Exists(path))
            {
                TryDeleteBackup(backup);
                return;
            }

            string current = File.ReadAllText(path, Encoding.UTF8);
            string original = recovery.Substring(separator + 1);
            string restored;
            try
            {
                restored = Fingerprint(current) == header
                    ? original
                    : RestorePresetProperties(current, original, fpsCap);
            }
            catch (XmlException)
            {
                TryDeleteBackup(backup);
                throw new InvalidDataException("Removed unreadable graphics recovery XML.");
            }
            if (!string.Equals(current, restored, StringComparison.Ordinal))
            {
                if (!string.Equals(File.ReadAllText(path, Encoding.UTF8), current, StringComparison.Ordinal))
                    throw new IOException("Roblox rewrote the settings during recovery.");
                WriteAtomically(path, restored);
            }

            File.Delete(backup);
        }

        private static void TryDeleteBackup(string backup)
        {
            try { if (File.Exists(backup)) File.Delete(backup); } catch { }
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
