using System;
using System.Diagnostics;

namespace RoMulti
{
    internal enum MacroState { NotStarted, Working, Stopped }

    // Decisions of the copy inside the background desktop, without side effects.
    internal static class SessionRules
    {
        public const string Argument = "--background-session";
        private const int MacroSilentSeconds = 60;
        private const int AntiAfkAfterSeconds = 180;
        private const int SignOutAfterSeconds = 600;

        // Session 0 holds the Windows services; the parent session is the user's own desktop.
        public static bool MayRunInSession(int mine, int parent)
        {
            return mine > 0 && parent >= 0 && mine != parent;
        }

        public static bool ShouldClose(int processSession, int mine, int parent, string exePath, string[] allowedDirs)
        {
            if (!MayRunInSession(mine, parent) || processSession != mine || string.IsNullOrEmpty(exePath)) return false;
            if (exePath.EndsWith("\\RobloxPlayerBeta.exe", StringComparison.OrdinalIgnoreCase)) return false;
            foreach (string dir in allowedDirs)
                if (!string.IsNullOrEmpty(dir) &&
                    exePath.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                    return false;
            return true;
        }

        // -1 = never
        public static int SecondsSince(DateTime nowUtc, DateTime? lastUtc)
        {
            return lastUtc == null ? -1 : (int)Math.Max(0, (nowUtc - lastUtc.Value).TotalSeconds);
        }

        public static MacroState Macro(int secondsSinceMacro)
        {
            if (secondsSinceMacro < 0) return MacroState.NotStarted;
            return secondsSinceMacro < MacroSilentSeconds ? MacroState.Working : MacroState.Stopped;
        }

        // The macro's own clicks keep the account active, so a pulse would only disturb it.
        public static bool AntiAfkMayRun(int secondsSinceMacro)
        {
            return secondsSinceMacro < 0 || secondsSinceMacro >= AntiAfkAfterSeconds;
        }

        // Without a view nothing in the session can click or see, so it would only use memory.
        public static bool ShouldSignOut(DateTime nowUtc, DateTime? viewLostUtc)
        {
            return viewLostUtc != null && (nowUtc - viewLostUtc.Value).TotalSeconds >= SignOutAfterSeconds;
        }

        public static bool TryParseArguments(string[] args, out int parentPid, out string cardId)
        {
            parentPid = 0;
            cardId = null;
            if (args == null || args.Length != 3 || args[0] != Argument) return false;
            if (!int.TryParse(args[1], out parentPid) || parentPid <= 0 || !DesktopCardStore.IsValidId(args[2])) return false;
            cardId = args[2];
            return true;
        }

        public static bool IsStartedInBackground(int parentPid)
        {
            try
            {
                using (var parent = Process.GetProcessById(parentPid))
                    return MayRunInSession(ChildSession.OwnId(), parent.SessionId);
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        // Null = not something Roblox may be started with.
        public static string LaunchArguments(string target)
        {
            if (string.IsNullOrEmpty(target)) return "--app";
            string uri, placeId;
            if (!GameBookmarkStore.TryBuildLaunchUri(target, out uri, out placeId) ||
                !uri.StartsWith("roblox://", StringComparison.OrdinalIgnoreCase)) return null;
            return "\"" + uri + "\"";
        }
    }
}
