using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace RoMulti
{
    internal static class RobloxGraphicsSettings
    {
        private static readonly object SwapLock = new object();
        private static int _activeLowSpecLaunches;
        private static string _savedMainXmlContent;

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
                "GlobalBasicSettings_13.romulti-main.bak");
        }

        public static string ApplyLowSpecPresetXml(string xml, int fpsCap)
        {
            if (string.IsNullOrEmpty(xml)) return xml;
            int clampedFps = Math.Max(30, Math.Min(240, fpsCap));

            string updated = xml;
            updated = ReplaceOrInsertProperty(updated, "int", "FramerateCap", clampedFps.ToString());
            updated = ReplaceOrInsertProperty(updated, "int", "GraphicsQualityLevel", "1");
            updated = ReplaceOrInsertProperty(updated, "token", "SavedQualityLevel", "1");
            updated = ReplaceOrInsertProperty(updated, "bool", "ReducedMotion", "true");
            return updated;
        }

        private static string ReplaceOrInsertProperty(string xml, string tag, string name, string value)
        {
            string pattern = "(<" + tag + "\\s+name=\"" + Regex.Escape(name) + "\">)([^<]*)(</" + tag + ">)";
            if (Regex.IsMatch(xml, pattern, RegexOptions.IgnoreCase))
            {
                return Regex.Replace(xml, pattern, "${1}" + value + "${3}", RegexOptions.IgnoreCase);
            }

            // Insert cleanly inside <Properties> if missing
            int idx = xml.IndexOf("<Properties>", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                int insertPos = idx + "<Properties>".Length;
                string line = "\r\n\t\t\t<" + tag + " name=\"" + name + "\">" + value + "</" + tag + ">";
                return xml.Insert(insertPos, line);
            }
            return xml;
        }

        public static bool BeginTemporaryLowSpecLaunch(int fpsCap, out string note)
        {
            note = null;
            string path = GetSettingsXmlPath();
            if (!File.Exists(path))
            {
                note = "Roblox GlobalBasicSettings_13.xml not found yet; launching normally.";
                return false;
            }

            lock (SwapLock)
            {
                try
                {
                    if (_activeLowSpecLaunches == 0)
                    {
                        string original = File.ReadAllText(path, Encoding.UTF8);
                        _savedMainXmlContent = original;
                        try
                        {
                            string backupPath = GetBackupXmlPath();
                            if (!File.Exists(backupPath))
                                File.WriteAllText(backupPath, original, new UTF8Encoding(false));
                        }
                        catch { }
                    }

                    string lowSpec = ApplyLowSpecPresetXml(_savedMainXmlContent, fpsCap);
                    File.WriteAllText(path, lowSpec, new UTF8Encoding(false));
                    _activeLowSpecLaunches++;
                    return true;
                }
                catch (Exception ex)
                {
                    note = "Could not apply low-spec XML preset: " + ex.Message;
                    return false;
                }
            }
        }

        public static void ScheduleRestoreAfterLaunch(int delayMs)
        {
            int waitMs = Math.Max(2000, Math.Min(15000, delayMs));
            Task.Run(async () =>
            {
                await Task.Delay(waitMs);
                EndTemporaryLowSpecLaunch();
            });
        }

        public static void EndTemporaryLowSpecLaunch()
        {
            lock (SwapLock)
            {
                if (_activeLowSpecLaunches <= 0) return;
                _activeLowSpecLaunches--;
                if (_activeLowSpecLaunches > 0) return;

                RestoreOriginalNowLocked();
            }
        }

        public static void RestoreIfPendingOnExit()
        {
            lock (SwapLock)
            {
                if (_activeLowSpecLaunches <= 0) return;
                _activeLowSpecLaunches = 0;
                RestoreOriginalNowLocked();
            }
        }

        private static void RestoreOriginalNowLocked()
        {
            try
            {
                string path = GetSettingsXmlPath();
                if (!string.IsNullOrEmpty(_savedMainXmlContent) && Directory.Exists(Path.GetDirectoryName(path)))
                {
                    File.WriteAllText(path, _savedMainXmlContent, new UTF8Encoding(false));
                }
            }
            catch { }
            finally
            {
                _savedMainXmlContent = null;
            }
        }
    }
}
