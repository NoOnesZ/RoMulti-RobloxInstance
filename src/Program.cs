using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;

namespace RoMulti
{
    internal static class Program
    {
        internal const string Version = "1.7.0";
        private const string AppMutexName = "RoMulti_SingleInstance_AppGuard";

        internal static bool TryParseWaitPidArg(string[] args, out int pid)
        {
            pid = 0;
            if (args == null || args.Length < 2) return false;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], "--wait-pid", StringComparison.Ordinal))
                {
                    int parsed;
                    if (int.TryParse(args[i + 1], out parsed) && parsed > 0)
                    {
                        pid = parsed;
                        return true;
                    }
                    return false;
                }
            }
            return false;
        }

        private static void WaitForPreviousProcess(int waitPid)
        {
            try
            {
                using (var proc = Process.GetProcessById(waitPid))
                {
                    proc.WaitForExit(8000);
                }
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        [STAThread]
        public static void Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--cpu-cap-guard")
            {
                AfkOptimizer.RunCpuCapGuard();
                return;
            }

            string setupVerb;
            if (BackgroundSetup.TryParseVerb(args, out setupVerb))
            {
                Environment.ExitCode = BackgroundSetup.RunElevated(setupVerb);
                return;
            }

            if (args.Length > 0 && args[0] == SessionRules.Argument)
            {
                int parentPid;
                string cardId;
                Environment.ExitCode = SessionRules.TryParseArguments(args, out parentPid, out cardId)
                    ? SessionWindow.Run(parentPid, cardId) : 2;
                return;
            }

            int waitPid;
            bool waitedForPrevious = TryParseWaitPidArg(args, out waitPid);
            if (waitedForPrevious)
                WaitForPreviousProcess(waitPid);

            Mutex mutex = null;
            bool createdNew = false;
            try
            {
                int attempts = waitedForPrevious ? 15 : 1;
                for (int i = 0; i < attempts; i++)
                {
                    try
                    {
                        mutex = new Mutex(true, AppMutexName, out createdNew);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        // Existing mutex is owned by an elevated RoMulti instance; retry during --wait-pid
                        // handoff or fall through to the "already running" dialog.
                        createdNew = false;
                        mutex = null;
                    }

                    if (createdNew) break;
                    if (mutex != null)
                    {
                        mutex.Dispose();
                        mutex = null;
                    }
                    if (i + 1 < attempts) Thread.Sleep(200);
                }

                if (!createdNew)
                {
                    MessageBox.Show(
                        "RoMulti is already running. Check your taskbar or System Tray.",
                        "RoMulti",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                // Clean up any leftover .old executable from an in-app self-update after owning the mutex
                try { AppUpdater.CleanupOldExecutable(Process.GetCurrentProcess().MainModule.FileName); }
                catch { }

                // Best-effort SeDebugPrivilege when running elevated
                NativeMethods.TryEnableDebugPrivilege();

                var app = new Application();
                app.DispatcherUnhandledException += (s, e) =>
                {
                    MessageBox.Show(
                        "Unexpected error:\n" + e.Exception.Message,
                        "RoMulti Error",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    e.Handled = true;
                };

                app.Run(new MainWindow());
            }
            finally
            {
                if (mutex != null) mutex.Dispose();
            }
        }
    }
}
