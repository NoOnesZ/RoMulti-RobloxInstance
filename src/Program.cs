using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;

namespace RoMulti
{
    internal static class Program
    {
        internal const string Version = "1.5.0";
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

        internal static bool HasFlagArg(string[] args, string flag)
        {
            if (args == null || string.IsNullOrEmpty(flag)) return false;
            foreach (string a in args)
            {
                if (string.Equals(a, flag, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static void WaitForPreviousProcessIfRequested(string[] args)
        {
            int waitPid;
            if (!TryParseWaitPidArg(args, out waitPid)) return;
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

            bool waitedForPrevious = false;
            int waitPid;
            if (TryParseWaitPidArg(args, out waitPid))
            {
                waitedForPrevious = true;
                WaitForPreviousProcessIfRequested(args);
            }

            if (HasFlagArg(args, "--cleanup-old"))
            {
                try { AppUpdater.CleanupOldExecutable(Process.GetCurrentProcess().MainModule.FileName); }
                catch { }
            }
            else
            {
                // Best-effort cleanup of any leftover .old binary from an earlier self-update
                try
                {
                    string selfExe = Process.GetCurrentProcess().MainModule.FileName;
                    if (System.IO.File.Exists(selfExe + ".old"))
                        AppUpdater.CleanupOldExecutable(selfExe);
                }
                catch { }
            }

            Mutex mutex = null;
            bool createdNew = false;
            try
            {
                int attempts = waitedForPrevious ? 15 : 1;
                for (int i = 0; i < attempts; i++)
                {
                    mutex = new Mutex(true, AppMutexName, out createdNew);
                    if (createdNew) break;
                    mutex.Dispose();
                    mutex = null;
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
