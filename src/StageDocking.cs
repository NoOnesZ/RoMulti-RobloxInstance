using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RoMulti
{
    internal enum StageAction { None, RaiseRoblox, PutHostBehind, ShowOnStage }

    // Keeps a docked Roblox and RoMulti together as one unit.
    internal static class StageDocking
    {
        // focusBorrowed: an extension or Anti-AFK has the focus for a moment, not the user.
        public static StageAction OnForeground(bool hostInFront, bool onStageInFront, bool outOfSightInFront, bool focusBorrowed)
        {
            if (hostInFront) return StageAction.RaiseRoblox;
            if (focusBorrowed) return StageAction.None;
            if (onStageInFront) return StageAction.PutHostBehind;
            return outOfSightInFront ? StageAction.ShowOnStage : StageAction.None;
        }

        // Not minimized, because a minimized Roblox cannot be read by the extensions.
        public static NativeMethods.RECT OutOfSight(NativeMethods.RECT window, NativeMethods.RECT virtualScreen)
        {
            int top = virtualScreen.Bottom + 50;
            return new NativeMethods.RECT { Left = window.Left, Top = top, Right = window.Right, Bottom = top + window.Bottom - window.Top };
        }

        public static bool IsInSight(NativeMethods.RECT window, NativeMethods.RECT virtualScreen)
        {
            return window.Left < virtualScreen.Right && window.Right > virtualScreen.Left &&
                window.Top < virtualScreen.Bottom && window.Bottom > virtualScreen.Top;
        }

        public static bool AntiAfkAllowed(bool isDocked, bool isInFront)
        {
            return !isDocked || !isInFront;
        }
    }

    // Where a docked window was before. Saved before it is moved, so that a crash leaves nothing out of sight.
    internal sealed class DockRecord
    {
        public const string SettingName = "DockedWindows";
        public long Handle;
        public int ProcessId;
        public long StartTicks;
        public NativeMethods.RECT Bounds;
        public bool WasMaximized;

        public bool Matches(int processId, long startTicks)
        {
            return ProcessId == processId && StartTicks == startTicks;
        }

        public static string Format(IEnumerable<DockRecord> records)
        {
            return string.Join("\n", records.Select(x => string.Join("|", new[]
            {
                x.Handle, x.ProcessId, x.StartTicks, x.Bounds.Left, x.Bounds.Top, x.Bounds.Right, x.Bounds.Bottom, x.WasMaximized ? 1 : 0
            }.Select(n => n.ToString(CultureInfo.InvariantCulture)))));
        }

        public static List<DockRecord> Parse(string text)
        {
            var result = new List<DockRecord>();
            foreach (string line in (text ?? "").Split('\n'))
            {
                string[] parts = line.Split('|');
                var n = new long[8];
                bool ok = parts.Length == n.Length;
                for (int i = 0; ok && i < n.Length; i++)
                    ok = long.TryParse(parts[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n[i]) &&
                        (i == 0 || i == 2 || (n[i] >= int.MinValue && n[i] <= int.MaxValue));
                if (!ok) continue;
                result.Add(new DockRecord
                {
                    Handle = n[0],
                    ProcessId = (int)n[1],
                    StartTicks = n[2],
                    Bounds = new NativeMethods.RECT { Left = (int)n[3], Top = (int)n[4], Right = (int)n[5], Bottom = (int)n[6] },
                    WasMaximized = n[7] != 0
                });
            }
            return result;
        }
    }
}
