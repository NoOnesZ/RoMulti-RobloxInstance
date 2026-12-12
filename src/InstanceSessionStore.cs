using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace RoMulti
{
    internal sealed class SavedInstanceSession
    {
        public int ProcessId;
        public long StartTimeUtcTicks;
        public InstanceRole Role;
        public string CustomLabel;
        public InstanceAntiAfkMode AntiAfkModeOverride;
    }

    internal static class AppRegistry
    {
        private const string RegistryPath = @"Software\RoMulti";

        public static object ReadValue(string name)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RegistryPath))
                    return key == null ? null : key.GetValue(name);
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (SecurityException) { return null; }
        }

        public static string ReadString(string name)
        {
            return ReadValue(name) as string;
        }

        public static bool WriteValue(string name, object value, RegistryValueKind kind)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RegistryPath))
                    key.SetValue(name, value, kind);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (SecurityException) { return false; }
        }
    }

    internal static class InstanceSessionStore
    {
        private const string ValueName = "ActiveInstanceSession";
        private const long StartTimeToleranceTicks = 20000000L; // 2 seconds

        public static Dictionary<int, SavedInstanceSession> Load()
        {
            string raw = AppRegistry.ReadString(ValueName);
            return raw == null ? new Dictionary<int, SavedInstanceSession>() : Deserialize(raw);
        }

        public static bool Save(IEnumerable<SavedInstanceSession> entries)
        {
            return AppRegistry.WriteValue(ValueName, Serialize(entries), RegistryValueKind.String);
        }

        public static bool MatchesProcess(SavedInstanceSession saved, int pid, DateTime startTime)
        {
            if (saved == null || saved.ProcessId != pid) return false;
            if (saved.StartTimeUtcTicks <= 0 || startTime == DateTime.MinValue) return false;
            long actualTicks = startTime.ToUniversalTime().Ticks;
            return Math.Abs(actualTicks - saved.StartTimeUtcTicks) <= StartTimeToleranceTicks;
        }

        public static string Serialize(IEnumerable<SavedInstanceSession> entries)
        {
            if (entries == null) return string.Empty;
            var sb = new StringBuilder();
            foreach (var entry in entries)
            {
                if (entry == null || entry.ProcessId <= 0 || entry.StartTimeUtcTicks <= 0) continue;
                string labelB64 = string.IsNullOrWhiteSpace(entry.CustomLabel)
                    ? string.Empty
                    : Convert.ToBase64String(Encoding.UTF8.GetBytes(entry.CustomLabel.Trim()));
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(entry.ProcessId);
                sb.Append('|');
                sb.Append(entry.StartTimeUtcTicks);
                sb.Append('|');
                sb.Append(entry.Role == InstanceRole.AfkSaver ? "AFK" : "MAIN");
                sb.Append('|');
                sb.Append(labelB64);
                if (entry.AntiAfkModeOverride != InstanceAntiAfkMode.Default)
                {
                    sb.Append('|');
                    sb.Append(entry.AntiAfkModeOverride);
                }
            }
            return sb.ToString();
        }

        public static Dictionary<int, SavedInstanceSession> Deserialize(string payload)
        {
            var result = new Dictionary<int, SavedInstanceSession>();
            if (string.IsNullOrWhiteSpace(payload)) return result;

            string[] lines = payload.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string line in lines)
            {
                string[] parts = line.Split('|');
                if (parts.Length < 3) continue;

                int pid;
                long ticks;
                if (!int.TryParse(parts[0], out pid) || pid <= 0) continue;
                if (!long.TryParse(parts[1], out ticks) || ticks <= 0) continue;

                InstanceRole role = string.Equals(parts[2], "AFK", StringComparison.OrdinalIgnoreCase)
                    ? InstanceRole.AfkSaver
                    : InstanceRole.Main;

                string label = null;
                if (parts.Length >= 4 && !string.IsNullOrEmpty(parts[3]))
                {
                    try
                    {
                        label = Encoding.UTF8.GetString(Convert.FromBase64String(parts[3]));
                    }
                    catch (FormatException)
                    {
                        label = null;
                    }
                }

                InstanceAntiAfkMode overrideMode;
                if (parts.Length < 5 || !Enum.TryParse(parts[4], out overrideMode) ||
                    !Enum.IsDefined(typeof(InstanceAntiAfkMode), overrideMode))
                    overrideMode = InstanceAntiAfkMode.Default;

                result[pid] = new SavedInstanceSession
                {
                    ProcessId = pid,
                    StartTimeUtcTicks = ticks,
                    Role = role,
                    CustomLabel = label,
                    AntiAfkModeOverride = overrideMode
                };
            }

            return result;
        }
    }
}
