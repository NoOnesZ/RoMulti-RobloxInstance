using System;
using System.Collections.Generic;
using System.Linq;

namespace RoMulti
{
    internal enum RamAnswer { Ok, Warn, Block }
    internal enum GuardAnswer { None, Warn, Stop }

    internal sealed class StartCheck
    {
        public bool Allowed;
        public bool Warn;
        public bool NeedsSetup;
        public bool NeedsRepair;
        public string Text = "";
    }

    // Decisions for the background desktop, with the limits that were measured in the tests.
    internal static class BackgroundRules
    {
        private const int ServiceNotReady = 516;
        private static readonly double[] CopyStartSeconds = { 0.5, 12, 30 };

        // The session settles at about 2 GB, but joining a game takes about 4 GB for a short time.
        public static RamAnswer StartRam(double freeGb)
        {
            return freeGb < 4.0 ? RamAnswer.Block : freeGb < 5.0 ? RamAnswer.Warn : RamAnswer.Ok;
        }

        // attempts = how often it was tried again already
        public static bool Reconnect(bool signedInBefore, int code, int attempts)
        {
            return signedInBefore ? attempts < 3 : code == ServiceNotReady && attempts < 2;
        }

        public static bool CopyStartDue(int startsSoFar, double secondsSinceSignIn)
        {
            return startsSoFar < CopyStartSeconds.Length && secondsSinceSignIn >= CopyStartSeconds[startsSoFar];
        }

        public static StartCheck CheckStart(BackgroundSetupStatus setup, bool robloxInstalled, bool sessionOpen, double freeGb)
        {
            if (sessionOpen) return new StartCheck { Text = "A background desktop is still open. Stop it first." };
            if (!setup.IsProtected)
                return new StartCheck
                {
                    NeedsRepair = true,
                    Text = setup.Problem + " Someone on your network could try to sign in to this PC. Use Repair or Remove setup."
                };
            if (!setup.IsSetUp || !setup.ServiceRunning)
            {
                bool changed = !string.IsNullOrEmpty(setup.Problem);
                return new StartCheck
                {
                    NeedsRepair = changed,
                    NeedsSetup = !changed,
                    Text = changed ? setup.Problem : "Windows needs a one-time setup."
                };
            }
            if (!robloxInstalled) return new StartCheck { Text = "Roblox is not installed on this PC." };
            string free = freeGb.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB RAM is free. ";
            switch (StartRam(freeGb))
            {
                case RamAnswer.Block:
                    return new StartCheck { Text = "Only " + free + "At least 4 GB is needed. Close heavy programs first." };
                case RamAnswer.Warn:
                    return new StartCheck { Allowed = true, Warn = true, Text = free + "Joining a game needs about 4 GB for a moment. Close heavy programs if you can." };
                default:
                    return new StartCheck { Allowed = true };
            }
        }
    }

    internal sealed class MemoryGuard
    {
        private DateTime _graceUntil = DateTime.MinValue;
        private DateTime? _lowSince;
        private bool _warned;

        // Loading a game takes a lot of memory for a short time; that is healthy.
        public void Grace(DateTime nowUtc)
        {
            _graceUntil = nowUtc.AddMinutes(3);
        }

        public GuardAnswer Check(DateTime nowUtc, double freeGb)
        {
            if (freeGb >= 0.4) _lowSince = null;
            else if (_lowSince == null) _lowSince = nowUtc;
            if (_lowSince != null && nowUtc >= _graceUntil && (nowUtc - _lowSince.Value).TotalSeconds >= 30)
                return GuardAnswer.Stop;
            if (freeGb >= 1.0 || _warned) return GuardAnswer.None;
            _warned = true;
            return GuardAnswer.Warn;
        }
    }

    // Which extensions may be running in the background desktop. One that takes the mouse may run in one place only.
    internal sealed class SentExtensions
    {
        private readonly HashSet<string> _may = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _unknown, _unanswered;

        // A session that was left open: nobody here knows what it was told.
        public void Unknown()
        {
            _unknown = true;
        }

        // Before asking: without an answer both the old and the new ones may be running.
        public void Sending(IEnumerable<string> ids)
        {
            _may.UnionWith(ids);
            _unanswered = true;
        }

        public void Answered(IEnumerable<string> ids)
        {
            _may.Clear();
            _may.UnionWith(ids);
            _unknown = _unanswered = false;
        }

        public bool NeedsSend(IEnumerable<string> ids)
        {
            return _unknown || _unanswered || !_may.SetEquals(ids);
        }

        public bool MayRun(string id)
        {
            return _unknown || _may.Contains(id);
        }
    }

    // Tells once that a macro that was clicking has stopped.
    internal sealed class MacroAlarm
    {
        private bool _worked;

        public bool Check(int secondsSinceMacro)
        {
            if (SessionRules.Macro(secondsSinceMacro) == MacroState.Working) _worked = true;
            if (!_worked || secondsSinceMacro < 180) return false;
            _worked = false;
            return true;
        }
    }
}
