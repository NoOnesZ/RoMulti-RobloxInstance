using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RoMulti
{
    internal sealed class GameBookmark
    {
        public string Name;
        public string RawTarget;
    }

    internal static class GameBookmarkStore
    {
        private const string RegistryPath = @"Software\RoMulti";
        private const string ValueName = "GameBookmarks";
        private static readonly Regex GamesUrlRegex = new Regex(@"roblox\.com/(?:[a-z]{2}(?:-[a-z]{2})?/)?games/(\d+)", RegexOptions.IgnoreCase);
        private static readonly Regex LinkCodeRegex = new Regex(@"(?:privateServerLinkCode|linkCode)=([A-Za-z0-9_\-]+)", RegexOptions.IgnoreCase);
        private static readonly Regex PlaceParamRegex = new Regex(@"placeId=(\d+)", RegexOptions.IgnoreCase);

        public static List<GameBookmark> Load()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RegistryPath))
                {
                    if (key == null) return new List<GameBookmark>();
                    return Deserialize(key.GetValue(ValueName) as string);
                }
            }
            catch (IOException) { return new List<GameBookmark>(); }
            catch (UnauthorizedAccessException) { return new List<GameBookmark>(); }
            catch (SecurityException) { return new List<GameBookmark>(); }
        }

        public static bool Save(IEnumerable<GameBookmark> bookmarks)
        {
            try
            {
                string payload = Serialize(bookmarks);
                using (var key = Registry.CurrentUser.CreateSubKey(RegistryPath))
                {
                    key.SetValue(ValueName, payload, RegistryValueKind.String);
                }
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (SecurityException) { return false; }
        }

        public static bool TryBuildLaunchUri(string rawInput, out string launchUri, out string placeId)
        {
            launchUri = null;
            placeId = null;
            if (string.IsNullOrWhiteSpace(rawInput)) return false;

            string trimmed = rawInput.Trim();
            foreach (char c in trimmed)
            {
                if (char.IsControl(c) || char.IsWhiteSpace(c) || c == '"') return false;
            }

            // 1. Raw numeric Place ID
            long numericId;
            if (long.TryParse(trimmed, out numericId) && numericId > 0)
            {
                placeId = trimmed;
                launchUri = "roblox://experiences/start?placeId=" + trimmed;
                return true;
            }

            // 2. Direct roblox:// deep link (strict URI validation)
            Uri parsedUri;
            if (trimmed.StartsWith("roblox://", StringComparison.OrdinalIgnoreCase) &&
                Uri.TryCreate(trimmed, UriKind.Absolute, out parsedUri) &&
                string.Equals(parsedUri.Scheme, "roblox", StringComparison.OrdinalIgnoreCase))
            {
                launchUri = parsedUri.AbsoluteUri;
                var pm = PlaceParamRegex.Match(launchUri);
                if (pm.Success) placeId = pm.Groups[1].Value;
                return true;
            }

            // 3. Standard & localized Roblox game URL (with optional privateServerLinkCode)
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out parsedUri) &&
                (string.Equals(parsedUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(parsedUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)) &&
                IsRobloxHost(parsedUri.Host))
            {
                var gm = GamesUrlRegex.Match(trimmed);
                if (gm.Success)
                {
                    placeId = gm.Groups[1].Value;
                    var lm = LinkCodeRegex.Match(trimmed);
                    launchUri = lm.Success
                        ? "roblox://experiences/start?placeId=" + placeId + "&linkCode=" + Uri.EscapeDataString(lm.Groups[1].Value)
                        : "roblox://experiences/start?placeId=" + placeId;
                    return true;
                }

                // 4. Modern Private Server share link (https://www.roblox.com/share?code=...&type=Server)
                if (string.Equals(parsedUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                    parsedUri.AbsolutePath.StartsWith("/share", StringComparison.OrdinalIgnoreCase))
                {
                    launchUri = parsedUri.AbsoluteUri;
                    return true;
                }
            }

            return false;
        }

        internal static bool MatchesLaunch(SavedInstanceSession launch, RobloxInstanceInfo instance)
        {
            return launch != null && instance != null && launch.ProcessId == instance.ProcessId &&
                instance.StartTime != DateTime.MinValue &&
                launch.StartTimeUtcTicks == instance.StartTime.ToUniversalTime().Ticks;
        }

        private static bool IsRobloxHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            return string.Equals(host, "www.roblox.com", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(host, "roblox.com", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(host, "web.roblox.com", StringComparison.OrdinalIgnoreCase);
        }

        public static string Serialize(IEnumerable<GameBookmark> bookmarks)
        {
            if (bookmarks == null) return string.Empty;
            var sb = new StringBuilder();
            foreach (var b in bookmarks)
            {
                if (b == null || string.IsNullOrWhiteSpace(b.Name) || string.IsNullOrWhiteSpace(b.RawTarget))
                    continue;
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(b.Name.Trim())));
                sb.Append('|');
                sb.Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(b.RawTarget.Trim())));
            }
            return sb.ToString();
        }

        public static List<GameBookmark> Deserialize(string payload)
        {
            var list = new List<GameBookmark>();
            if (string.IsNullOrWhiteSpace(payload)) return list;

            foreach (string line in payload.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = line.Split('|');
                if (parts.Length < 2) continue;
                try
                {
                    string name = Encoding.UTF8.GetString(Convert.FromBase64String(parts[0]));
                    string target = Encoding.UTF8.GetString(Convert.FromBase64String(parts[1]));
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(target))
                        list.Add(new GameBookmark { Name = name, RawTarget = target });
                }
                catch (FormatException) { }
            }
            return list;
        }
    }
}
