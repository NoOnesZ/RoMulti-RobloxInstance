using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace RoMulti
{
    internal sealed class RobloxLogState
    {
        public long StartTimeUtcTicks;
        public string LogFilePath;
        public long ReadOffset;
        public string PlaceId;
        public bool IsDisconnected;
        public string DisconnectReason;
        public bool AlertedDisconnect;
    }

    internal static class RobloxLogWatcher
    {
        private static readonly object SyncLock = new object();
        private static readonly Dictionary<int, RobloxLogState> StateByPid = new Dictionary<int, RobloxLogState>();
        private static readonly Regex PlaceIdRegex = new Regex(@"(?:placeid:|place\s+)(\d{5,})", RegexOptions.IgnoreCase);
        private static readonly Regex DisconnectReasonRegex = new Regex(@"disconnect with reason:\s*(\d+)", RegexOptions.IgnoreCase);

        public static string GetRobloxLogsDirectory()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Roblox",
                "logs");
        }

        public static void PruneDeadPids(ISet<int> activePids)
        {
            if (activePids == null) return;
            lock (SyncLock)
            {
                var dead = new List<int>();
                foreach (int pid in StateByPid.Keys)
                {
                    if (!activePids.Contains(pid)) dead.Add(pid);
                }
                foreach (int pid in dead) StateByPid.Remove(pid);
            }
        }

        public static bool TryGetState(int pid, out string placeId, out bool isDisconnected, out string disconnectReason, out bool isNewDisconnect)
        {
            placeId = null;
            isDisconnected = false;
            disconnectReason = null;
            isNewDisconnect = false;

            lock (SyncLock)
            {
                RobloxLogState state;
                if (!StateByPid.TryGetValue(pid, out state)) return false;
                placeId = state.PlaceId;
                isDisconnected = state.IsDisconnected;
                disconnectReason = state.DisconnectReason;
                if (state.IsDisconnected && !state.AlertedDisconnect)
                {
                    state.AlertedDisconnect = true;
                    isNewDisconnect = true;
                }
                return true;
            }
        }

        public static void PollLogsForInstances(IList<RobloxInstanceInfo> instances)
        {
            if (instances == null || instances.Count == 0) return;
            string logsDir = GetRobloxLogsDirectory();
            if (!Directory.Exists(logsDir)) return;

            string[] recentFiles = null;
            lock (SyncLock)
            {
                foreach (var inst in instances)
                {
                    if (inst == null) continue;
                    long startTicks = inst.StartTime == DateTime.MinValue ? 0 : inst.StartTime.ToUniversalTime().Ticks;
                    RobloxLogState state;
                    if (!StateByPid.TryGetValue(inst.ProcessId, out state) ||
                        (startTicks != 0 && state.StartTimeUtcTicks != 0 && Math.Abs(state.StartTimeUtcTicks - startTicks) > 20000000L))
                    {
                        state = new RobloxLogState { StartTimeUtcTicks = startTicks };
                        StateByPid[inst.ProcessId] = state;
                    }
                    else if (state.StartTimeUtcTicks == 0 && startTicks != 0)
                    {
                        state.StartTimeUtcTicks = startTicks;
                    }

                    if (string.IsNullOrEmpty(state.LogFilePath) || !File.Exists(state.LogFilePath))
                    {
                        if (recentFiles == null) recentFiles = GetRecentPlayerLogFiles(logsDir);
                        string matched = FindLogFileForProcess(recentFiles, inst.ProcessId, inst.StartTime, StateByPid);
                        if (!string.IsNullOrEmpty(matched))
                        {
                            state.LogFilePath = matched;
                            state.ReadOffset = 0;
                        }
                    }

                    if (!string.IsNullOrEmpty(state.LogFilePath))
                        TailLogFile(state);
                }
            }
        }

        internal static void ParseLogLine(string line, ref string placeId, ref bool isDisconnected, ref string disconnectReason)
        {
            if (string.IsNullOrEmpty(line)) return;

            // Detect genuine joining / reconnecting events (clears prior disconnect status)
            if (line.IndexOf("! Joining game", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var m = PlaceIdRegex.Match(line);
                if (m.Success) placeId = m.Groups[1].Value;
                isDisconnected = false;
                disconnectReason = null;
                return;
            }

            if (line.IndexOf("Connection accepted from", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("OnGameJoin", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                isDisconnected = false;
                disconnectReason = null;
                return;
            }

            // Extract Place ID from non-join telemetry lines WITHOUT clearing active disconnect state
            if (line.IndexOf("placeid:", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var pm = PlaceIdRegex.Match(line);
                if (pm.Success) placeId = pm.Groups[1].Value;
            }

            // Detect disconnect / kick / idle / connection lost messages
            var reasonMatch = DisconnectReasonRegex.Match(line);
            if (reasonMatch.Success)
            {
                string code = reasonMatch.Groups[1].Value;
                if (code == "277") { isDisconnected = true; disconnectReason = "Connection lost (Error 277)"; return; }
                if (code == "273") { isDisconnected = true; disconnectReason = "Same account launched (Error 273)"; return; }
                if (code == "267") { isDisconnected = true; disconnectReason = "Kicked from experience (Error 267)"; return; }
                if (code == "278") { isDisconnected = true; disconnectReason = "Idle timeout (Error 278)"; return; }
                if (code == "279") { isDisconnected = true; disconnectReason = "Failed to connect (Error 279)"; return; }
            }

            if (line.IndexOf("Connection lost", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("Lost connection to the game server", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("Error Code: 277", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                isDisconnected = true;
                disconnectReason = "Connection lost (Error 277)";
                return;
            }

            if (line.IndexOf("Same account launched", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("Error Code: 273", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                isDisconnected = true;
                disconnectReason = "Same account launched (Error 273)";
                return;
            }

            if (line.IndexOf("You were kicked", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("Error Code: 267", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                isDisconnected = true;
                disconnectReason = "Kicked from experience (Error 267)";
                return;
            }

            if (line.IndexOf("Disconnected for being idle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("Error Code: 278", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                isDisconnected = true;
                disconnectReason = "Idle timeout (Error 278)";
                return;
            }

            if (line.IndexOf("Failed to connect to the Game", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("Error Code: 279", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                isDisconnected = true;
                disconnectReason = "Failed to connect (Error 279)";
                return;
            }

            if (line.IndexOf("Server disconnected", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                isDisconnected = true;
                disconnectReason = "Disconnected from server";
            }
        }

        internal static bool IsPlayerGameLogFile(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return false;
            return fileName.IndexOf("_Player_", StringComparison.OrdinalIgnoreCase) >= 0 &&
                   fileName.IndexOf("CrashHandler", StringComparison.OrdinalIgnoreCase) < 0 &&
                   fileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase);
        }

        private static string[] GetRecentPlayerLogFiles(string logsDir)
        {
            try
            {
                var dir = new DirectoryInfo(logsDir);
                var rawFiles = dir.GetFiles("*_Player_*.log");
                var filtered = new List<FileInfo>(rawFiles.Length);
                foreach (var f in rawFiles)
                {
                    if (IsPlayerGameLogFile(f.Name))
                        filtered.Add(f);
                }
                filtered.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
                int take = Math.Min(24, filtered.Count);
                var paths = new string[take];
                for (int i = 0; i < take; i++) paths[i] = filtered[i].FullName;
                return paths;
            }
            catch
            {
                return new string[0];
            }
        }

        private static string FindLogFileForProcess(
            string[] candidates,
            int pid,
            DateTime startTime,
            Dictionary<int, RobloxLogState> existing)
        {
            if (candidates == null || candidates.Length == 0) return null;

            var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in existing)
            {
                if (kv.Key != pid && !string.IsNullOrEmpty(kv.Value.LogFilePath))
                    claimed.Add(kv.Value.LogFilePath);
            }

            string bestTimeMatch = null;
            double bestTimeDiff = double.MaxValue;
            DateTime startUtc = startTime == DateTime.MinValue ? DateTime.MinValue : startTime.ToUniversalTime();

            foreach (string path in candidates)
            {
                if (claimed.Contains(path)) continue;
                string fileName = Path.GetFileName(path);
                if (!IsPlayerGameLogFile(fileName)) continue;

                // Match closest log creation time within +/- 20s of process start time
                if (startUtc != DateTime.MinValue)
                {
                    try
                    {
                        double diff = Math.Abs((File.GetCreationTimeUtc(path) - startUtc).TotalSeconds);
                        if (diff <= 20.0 && diff < bestTimeDiff)
                        {
                            bestTimeDiff = diff;
                            bestTimeMatch = path;
                        }
                    }
                    catch { }
                }
            }

            return bestTimeMatch;
        }

        private static void TailLogFile(RobloxLogState state)
        {
            try
            {
                using (var fs = new FileStream(state.LogFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length < state.ReadOffset) state.ReadOffset = 0;
                    if (fs.Length == state.ReadOffset) return;

                    bool isInitialRead = state.ReadOffset == 0;
                    bool skippedHead = false;
                    // On first read of a large existing log, scan up to the last 256 KB so startup stays instant.
                    if (isInitialRead && fs.Length > 262144)
                    {
                        state.ReadOffset = fs.Length - 262144;
                        skippedHead = true;
                    }

                    long toRead = fs.Length - state.ReadOffset;
                    if (toRead <= 0) return;
                    if (toRead > 524288) toRead = 524288; // Cap single-tick read to 512 KB

                    byte[] buf = new byte[(int)toRead];
                    fs.Seek(state.ReadOffset, SeekOrigin.Begin);
                    int bytesRead = fs.Read(buf, 0, buf.Length);
                    if (bytesRead <= 0) return;

                    // Only consume up to the last newline so partial mid-flush lines are never split.
                    int lastNewline = Array.LastIndexOf(buf, (byte)'\n', bytesRead - 1);
                    if (lastNewline < 0) return;

                    int usableBytes = lastNewline + 1;
                    string chunk = Encoding.UTF8.GetString(buf, 0, usableBytes);
                    int startIdx = 0;
                    if (skippedHead)
                    {
                        int firstNl = chunk.IndexOf('\n');
                        if (firstNl >= 0 && firstNl + 1 < chunk.Length)
                            startIdx = firstNl + 1;
                    }

                    using (var reader = new StringReader(startIdx > 0 ? chunk.Substring(startIdx) : chunk))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            bool prevDisc = state.IsDisconnected;
                            ParseLogLine(line, ref state.PlaceId, ref state.IsDisconnected, ref state.DisconnectReason);
                            if (prevDisc && !state.IsDisconnected)
                                state.AlertedDisconnect = false;
                        }
                    }

                    // Suppress tray/Discord alert spam for historical disconnects from before RoMulti attached,
                    // while still displaying the red DC badge in the UI.
                    if (isInitialRead && state.IsDisconnected)
                        state.AlertedDisconnect = true;

                    state.ReadOffset += usableBytes;
                }
            }
            catch { }
        }

        public static bool IsValidDiscordWebhookUrl(string webhookUrl)
        {
            if (string.IsNullOrWhiteSpace(webhookUrl)) return false;
            string trimmed = webhookUrl.Trim();
            foreach (char c in trimmed)
            {
                if (char.IsControl(c) || char.IsWhiteSpace(c)) return false;
            }

            Uri uri;
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out uri)) return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;

            string host = uri.Host ?? string.Empty;
            bool validHost =
                string.Equals(host, "discord.com", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(host, "discordapp.com", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(host, "ptb.discord.com", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(host, "canary.discord.com", StringComparison.OrdinalIgnoreCase);
            if (!validHost) return false;

            return uri.AbsolutePath.StartsWith("/api/webhooks/", StringComparison.OrdinalIgnoreCase) &&
                   uri.AbsolutePath.Length > "/api/webhooks/".Length + 5;
        }

        public static void SendDiscordAlertAsync(string webhookUrl, string title, string message)
        {
            if (!IsValidDiscordWebhookUrl(webhookUrl)) return;
            string trimmed = webhookUrl.Trim();

            Task.Run(() =>
            {
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    string payload = "{\"content\":\"**" + EscapeJson(title) + "**\\n" + EscapeJson(message) + "\"}";
                    byte[] data = Encoding.UTF8.GetBytes(payload);
                    var req = (HttpWebRequest)WebRequest.Create(trimmed);
                    req.Method = "POST";
                    req.UserAgent = "RoMulti/" + Program.Version;
                    req.ContentType = "application/json";
                    req.Timeout = 5000;
                    req.ReadWriteTimeout = 5000;
                    req.ContentLength = data.Length;
                    using (var stream = req.GetRequestStream())
                        stream.Write(data, 0, data.Length);
                    using (var resp = req.GetResponse()) { }
                }
                catch { }
            });
        }

        private static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n");
        }
    }
}
