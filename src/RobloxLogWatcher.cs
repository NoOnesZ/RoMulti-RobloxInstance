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
        public bool SkipPartialLine;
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
        private sealed class DisconnectPattern
        {
            public readonly string Code;
            public readonly string[] Phrases;
            public readonly string Message;

            public DisconnectPattern(string code, string message, params string[] phrases)
            {
                Code = code;
                Message = message;
                Phrases = phrases;
            }
        }

        private static readonly DisconnectPattern[] DisconnectPatterns =
        {
            new DisconnectPattern("277", "Connection lost (Error 277)", "Connection lost", "Lost connection to the game server", "Error Code: 277"),
            new DisconnectPattern("273", "Same account launched (Error 273)", "Same account launched", "Error Code: 273"),
            new DisconnectPattern("267", "Kicked from experience (Error 267)", "You were kicked", "Error Code: 267"),
            new DisconnectPattern("278", "Idle timeout (Error 278)", "Disconnected for being idle", "Error Code: 278"),
            new DisconnectPattern("279", "Failed to connect (Error 279)", "Failed to connect to the Game", "Error Code: 279")
        };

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
            PollLogsForInstances(instances, GetRobloxLogsDirectory());
        }

        internal static void PollLogsForInstances(IList<RobloxInstanceInfo> instances, string logsDir)
        {
            if (instances == null || instances.Count == 0) return;
            if (!Directory.Exists(logsDir)) return;

            string[] recentFiles = null;
            lock (SyncLock)
            {
                var unmatched = new List<RobloxInstanceInfo>();
                foreach (var inst in instances)
                {
                    if (inst == null) continue;
                    long startTicks = inst.StartTime == DateTime.MinValue ? 0 : inst.StartTime.ToUniversalTime().Ticks;
                    RobloxLogState state;
                    if (!StateByPid.TryGetValue(inst.ProcessId, out state) ||
                        (startTicks != 0 && state.StartTimeUtcTicks != 0 && state.StartTimeUtcTicks != startTicks))
                    {
                        state = new RobloxLogState { StartTimeUtcTicks = startTicks };
                        StateByPid[inst.ProcessId] = state;
                    }
                    else if (state.StartTimeUtcTicks == 0 && startTicks != 0)
                    {
                        state.StartTimeUtcTicks = startTicks;
                    }

                    if (string.IsNullOrEmpty(state.LogFilePath) || !File.Exists(state.LogFilePath))
                        unmatched.Add(inst);
                }

                if (unmatched.Count > 0)
                {
                    recentFiles = GetRecentPlayerLogFiles(logsDir);
                    // Match newest processes first (tie-break by PID asc) so newer clients claim
                    // their closer logs and no longer block older clients from matching remaining logs.
                    unmatched.Sort((a, b) =>
                    {
                        int cmp = b.StartTime.ToUniversalTime().CompareTo(a.StartTime.ToUniversalTime());
                        return cmp != 0 ? cmp : a.ProcessId.CompareTo(b.ProcessId);
                    });

                    foreach (var inst in unmatched)
                    {
                        string matched = FindLogFileForProcess(recentFiles, inst.ProcessId, inst.StartTime, StateByPid, instances);
                        if (!string.IsNullOrEmpty(matched))
                        {
                            RobloxLogState prev = StateByPid[inst.ProcessId];
                            long ticks = inst.StartTime == DateTime.MinValue
                                ? prev.StartTimeUtcTicks
                                : inst.StartTime.ToUniversalTime().Ticks;
                            StateByPid[inst.ProcessId] = new RobloxLogState
                            {
                                StartTimeUtcTicks = ticks,
                                LogFilePath = matched
                            };
                        }
                    }
                }

                foreach (var inst in instances)
                {
                    if (inst == null) continue;
                    RobloxLogState state;
                    if (StateByPid.TryGetValue(inst.ProcessId, out state) &&
                        !string.IsNullOrEmpty(state.LogFilePath) &&
                        File.Exists(state.LogFilePath))
                    {
                        TailLogFile(state);
                    }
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
                foreach (var pat in DisconnectPatterns)
                {
                    if (pat.Code == code)
                    {
                        isDisconnected = true;
                        disconnectReason = pat.Message;
                        return;
                    }
                }
            }

            foreach (var pat in DisconnectPatterns)
            {
                foreach (string phrase in pat.Phrases)
                {
                    if (line.IndexOf(phrase, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        isDisconnected = true;
                        disconnectReason = pat.Message;
                        return;
                    }
                }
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
            Dictionary<int, RobloxLogState> existing, IList<RobloxInstanceInfo> instances)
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

                // A log must have been created by a process that was already running.
                if (startUtc != DateTime.MinValue)
                {
                    try
                    {
                        DateTime created = File.GetCreationTimeUtc(path);
                        double diff = (created - startUtc).TotalSeconds;
                        if (diff >= 0 && diff <= 20.0 && diff < bestTimeDiff &&
                            !HasCloserUnclaimedProcess(instances, existing, pid, startUtc, created))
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

        private static bool HasCloserUnclaimedProcess(
            IList<RobloxInstanceInfo> instances,
            Dictionary<int, RobloxLogState> existing,
            int pid,
            DateTime start,
            DateTime created)
        {
            foreach (var other in instances)
            {
                if (other == null || other.ProcessId == pid || other.StartTime == DateTime.MinValue) continue;
                RobloxLogState otherState;
                if (existing.TryGetValue(other.ProcessId, out otherState) &&
                    !string.IsNullOrEmpty(otherState.LogFilePath) &&
                    File.Exists(otherState.LogFilePath))
                    continue;

                DateTime otherStart = other.StartTime.ToUniversalTime();
                if (otherStart <= created &&
                    (otherStart > start || (otherStart == start && other.ProcessId < pid)))
                    return true;
            }
            return false;
        }

        private static void TailLogFile(RobloxLogState state)
        {
            try
            {
                using (var fs = new FileStream(state.LogFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long readOffset = state.ReadOffset;
                    bool skipPartial = state.SkipPartialLine;
                    if (fs.Length < readOffset)
                    {
                        readOffset = 0;
                        skipPartial = false;
                    }
                    if (fs.Length == readOffset) return;

                    bool isInitialRead = readOffset == 0;
                    // On first read of a large existing log, scan up to the last 256 KB so startup stays instant.
                    if (isInitialRead && fs.Length > 262144)
                    {
                        readOffset = fs.Length - 262144;
                        skipPartial = true;
                    }

                    long toRead = fs.Length - readOffset;
                    if (toRead <= 0) return;
                    if (toRead > 524288) toRead = 524288; // Cap single-tick read to 512 KB

                    byte[] buf = new byte[(int)toRead];
                    fs.Seek(readOffset, SeekOrigin.Begin);
                    int bytesRead = fs.Read(buf, 0, buf.Length);
                    if (bytesRead <= 0) return;

                    // Only consume up to the last newline so partial mid-flush lines are never split.
                    int lastNewline = Array.LastIndexOf(buf, (byte)'\n', bytesRead - 1);
                    if (lastNewline < 0)
                    {
                        if (bytesRead == 524288 || skipPartial)
                        {
                            state.ReadOffset = readOffset + bytesRead;
                            state.SkipPartialLine = true;
                        }
                        return;
                    }

                    int usableBytes = lastNewline + 1;
                    int begin = skipPartial ? Array.IndexOf(buf, (byte)'\n', 0, usableBytes) + 1 : 0;
                    string chunk = Encoding.UTF8.GetString(buf, begin, usableBytes - begin);

                    using (var reader = new StringReader(chunk))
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

                    state.ReadOffset = readOffset + usableBytes;
                    state.SkipPartialLine = false;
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
            if (!uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo)) return false;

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
                    ExtensionInstaller.EnsureTls12();
                    var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
                    string payload = ser.Serialize(new Dictionary<string, object>
                    {
                        { "content", "**" + (title ?? "") + "**\n" + (message ?? "") }
                    });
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
    }
}
