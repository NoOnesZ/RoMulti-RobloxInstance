using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace RoMulti
{
    // The one background Windows session that belongs to the user's own desktop.
    internal static class ChildSession
    {
        public static bool TryGetId(out int id)
        {
            id = -1;
            uint raw;
            if (!NativeMethods.WTSGetChildSessionId(out raw) || raw == 0xFFFFFFFF) return false;
            if (raw == 0 || raw == (uint)OwnId()) return false;
            id = (int)raw;
            return true;
        }

        public static int OwnId()
        {
            using (var me = Process.GetCurrentProcess()) return me.SessionId;
        }

        // Signs out only the background session. True when there is nothing left to sign out.
        public static bool Logoff()
        {
            int id;
            if (!TryGetId(out id)) return true;
            return NativeMethods.WTSLogoffSession(IntPtr.Zero, (uint)id, true);
        }
    }

    // Starts a program in the background session. A normal process cannot do that directly;
    // the Windows Task Scheduler can, without administrator, for the same user.
    internal static class SessionTask
    {
        private const string Name = "RoMulti-BackgroundDesktop";

        public static void Run(string exe, string arguments, int session)
        {
            if (session <= 0 || session == ChildSession.OwnId())
                throw new InvalidOperationException("Not the background session.");
            dynamic service = Connect();
            dynamic task = service.NewTask(0);
            task.Principal.LogonType = 3; // the signed-in user
            task.Settings.DisallowStartIfOnBatteries = false;
            task.Settings.StopIfGoingOnBatteries = false;
            task.Settings.ExecutionTimeLimit = "PT0S"; // no limit
            task.Settings.Priority = 5; // the default for tasks would slow everything in the session down
            dynamic action = task.Actions.Create(0);
            action.Path = exe;
            action.Arguments = arguments;
            action.WorkingDirectory = Path.GetDirectoryName(exe);
            dynamic registered = service.GetFolder("\\").RegisterTaskDefinition(Name, task, 6, null, null, 3, null);
            registered.RunEx(null, 4, session, null);
        }

        // Removing the task does not end the program it started.
        public static void Delete()
        {
            try { Connect().GetFolder("\\").DeleteTask(Name, 0); }
            catch (FileNotFoundException) { }
            catch (COMException) { }
        }

        private static dynamic Connect()
        {
            Type type = Type.GetTypeFromProgID("Schedule.Service");
            if (type == null) throw new Win32Exception("The Windows Task Scheduler is not available.");
            dynamic service = Activator.CreateInstance(type);
            service.Connect();
            return service;
        }
    }
}
