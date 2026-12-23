using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.ServiceProcess;
using Microsoft.Win32;

namespace RoMulti
{
    internal enum SetupStep
    {
        SaveOriginal, CheckFirewall, AddBlockRules, EnableChild, AllowRdp, ServiceAutomatic, StartService,
        DenyRdp, RestoreChild, ServiceStartType, StopServices, RemoveBlockRules, DeleteSaved
    }

    // The Windows settings as they were before RoMulti changed them.
    internal sealed class SetupOriginal
    {
        public bool RdpWasOff;
        public bool ChildWasOn;
        public uint ServiceStart;
        public bool ServiceWasRunning;
        public int Port;
    }

    internal interface ISetupActions
    {
        SetupOriginal ReadSaved();
        SetupOriginal ReadLive();
        bool RdpIsOff();
        void Do(SetupStep step);
    }

    internal sealed class FirewallOffException : InvalidOperationException
    {
        public FirewallOffException() : base("Windows Firewall is off.") { }
    }

    internal sealed class BackgroundSetupStatus
    {
        public bool IsSetUp;
        public bool IsProtected;
        public bool ServiceRunning;
        public string Problem = "";
    }

    // Turns on what a background desktop needs from Windows, and puts it back.
    // Remote Desktop is never left on without the block rules, unless the user had it on before.
    internal static class BackgroundSetup
    {
        public const int Ok = 0;
        public const int FailedAndUndone = 1;
        public const int FailedStillOn = 2;
        public const int FirewallOff = 3;
        public const int SessionRunning = 4;
        public const int NotAdministrator = 5;
        public const int Declined = -1;

        private const string Argument = "--background-setup";

        internal static List<SetupStep> EnablePlan(SetupOriginal saved, SetupOriginal live)
        {
            var plan = new List<SetupStep>();
            if (saved == null) plan.Add(SetupStep.SaveOriginal);
            // During a repair the live value is already "on"; only the saved one tells what the user had.
            bool wasOff = (saved ?? live).RdpWasOff;
            if (wasOff)
            {
                plan.Add(SetupStep.CheckFirewall);
                plan.Add(SetupStep.AddBlockRules);
            }
            plan.Add(SetupStep.EnableChild);
            if (wasOff) plan.Add(SetupStep.AllowRdp);
            plan.Add(SetupStep.ServiceAutomatic);
            plan.Add(SetupStep.StartService);
            return plan;
        }

        internal static List<SetupStep> RemovePlan(SetupOriginal saved)
        {
            var plan = new List<SetupStep>();
            if (saved == null) return plan;
            if (saved.RdpWasOff) plan.Add(SetupStep.DenyRdp);
            plan.Add(SetupStep.RestoreChild);
            plan.Add(SetupStep.ServiceStartType);
            if (!saved.ServiceWasRunning) plan.Add(SetupStep.StopServices);
            if (saved.RdpWasOff) plan.Add(SetupStep.RemoveBlockRules);
            plan.Add(SetupStep.DeleteSaved);
            return plan;
        }

        internal static int Enable(ISetupActions actions)
        {
            string ignored;
            return Enable(actions, out ignored);
        }

        internal static int Enable(ISetupActions actions, out string error)
        {
            error = null;
            try
            {
                foreach (SetupStep step in EnablePlan(actions.ReadSaved(), actions.ReadLive()))
                {
                    try { actions.Do(step); }
                    catch (Exception ex)
                    {
                        error = step + ": " + ex.Message;
                        throw;
                    }
                }
                return Ok;
            }
            catch (Exception ex)
            {
                if (error == null) error = ex.Message;
                int undone = Remove(actions);
                if (undone == FailedStillOn) return FailedStillOn;
                return ex is FirewallOffException ? FirewallOff : FailedAndUndone;
            }
        }

        // A failing step does not keep the later ones from running, but the block rules
        // and the saved originals stay when anything before them went wrong.
        internal static int Remove(ISetupActions actions)
        {
            SetupOriginal saved = actions.ReadSaved();
            bool failed = false;
            foreach (SetupStep step in RemovePlan(saved))
            {
                bool guarded = step == SetupStep.RemoveBlockRules || step == SetupStep.DeleteSaved;
                if (guarded && (failed || (saved.RdpWasOff && !actions.RdpIsOff()))) { failed = true; continue; }
                try { actions.Do(step); }
                catch (Exception) { failed = true; }
            }
            if (!failed) return Ok;
            return saved.RdpWasOff && !actions.RdpIsOff() ? FailedStillOn : FailedAndUndone;
        }

        internal static bool IsProtected(bool rdpOn, bool rdpWasOff, int blockRules, bool firewallOn)
        {
            if (!rdpOn || !rdpWasOff) return true;
            return blockRules == 2 && firewallOn;
        }

        internal static bool TryParseVerb(string[] args, out string verb)
        {
            verb = null;
            if (args == null || args.Length != 2 || args[0] != Argument) return false;
            if (args[1] != "enable" && args[1] != "repair" && args[1] != "remove") return false;
            verb = args[1];
            return true;
        }

        // Runs in the elevated process that RequestElevated starts.
        internal static int RunElevated(string verb)
        {
            if (!RobloxHandleEngine.IsRunningAsAdmin()) return NotAdministrator;
            if (verb == "remove" && NativeMethods.HasChildSession()) return SessionRunning;
            var windows = new WindowsSetupActions();
            string error = null;
            int result = verb == "remove" ? Remove(windows) : Enable(windows, out error);
            WindowsSetupActions.WriteLastError(result == Ok ? null : (error ?? "A Windows setting could not be put back."));
            return result;
        }

        // Shows the Windows administrator prompt and waits. Call it outside the UI thread.
        public static int RequestElevated(string verb)
        {
            try
            {
                var start = new ProcessStartInfo
                {
                    FileName = Process.GetCurrentProcess().MainModule.FileName,
                    Arguments = Argument + " " + verb,
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var process = Process.Start(start))
                {
                    if (process == null) return FailedAndUndone;
                    process.WaitForExit();
                    return process.ExitCode;
                }
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) return Declined; // the user chose No
                throw;
            }
        }

        // Works without administrator.
        public static BackgroundSetupStatus ReadStatus()
        {
            var status = new BackgroundSetupStatus();
            try
            {
                var windows = new WindowsSetupActions();
                SetupOriginal saved = windows.ReadSaved();
                SetupOriginal live;
                try { live = windows.ReadLive(); }
                catch (Exception)
                {
                    // Without a record RoMulti has changed nothing here, so there is nothing to warn about.
                    if (saved != null) throw;
                    status.IsProtected = true;
                    return status;
                }
                bool rdpOn = !live.RdpWasOff;
                status.ServiceRunning = live.ServiceWasRunning;
                status.IsSetUp = saved != null && rdpOn && live.ChildWasOn;
                status.IsProtected = saved == null ||
                    IsProtected(rdpOn, saved.RdpWasOff, windows.CountBlockRules(), WindowsSetupActions.IsFirewallOn());
                if (!status.IsProtected)
                    status.Problem = "Remote Desktop is on, but connections from other devices are not blocked.";
                else if (saved != null && !status.IsSetUp)
                    status.Problem = "Windows settings for the background desktop were changed.";
                else if (status.IsSetUp && !status.ServiceRunning)
                    status.Problem = "The Remote Desktop service is not running.";
                else if (saved == null)
                    status.Problem = WindowsSetupActions.ReadLastError() ?? "";
            }
            catch (Exception ex)
            {
                // Not knowing is not the same as safe.
                status.IsSetUp = false;
                status.IsProtected = false;
                status.Problem = "The Windows settings could not be read: " + ex.Message;
            }
            return status;
        }
    }

    internal sealed class WindowsSetupActions : ISetupActions
    {
        private const string TerminalServer = @"SYSTEM\CurrentControlSet\Control\Terminal Server";
        private const string SavedKey = @"Software\RoMulti\BackgroundSession";
        private const string RootKey = @"Software\RoMulti";
        private const string LastErrorValue = "BackgroundSetupError";
        private const string RuleTcp = "RoMulti-BlockRemoteDesktop-TCP";
        private const string RuleUdp = "RoMulti-BlockRemoteDesktop-UDP";
        private const string Service = "TermService";
        private const int AllProfiles = 0x7FFFFFFF;
        private static readonly TimeSpan ServiceWait = TimeSpan.FromSeconds(25);

        public SetupOriginal ReadSaved()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(SavedKey))
            {
                // "complete" is written last: a half written record must never be used to put things back.
                if (key == null || !Equals(key.GetValue("complete"), 1)) return null;
                return new SetupOriginal
                {
                    RdpWasOff = Convert.ToInt32(key.GetValue("rdpWasOff")) != 0,
                    ChildWasOn = Convert.ToInt32(key.GetValue("childWasOn")) != 0,
                    ServiceStart = (uint)Convert.ToInt32(key.GetValue("serviceStart")),
                    ServiceWasRunning = Convert.ToInt32(key.GetValue("serviceWasRunning")) != 0,
                    Port = Convert.ToInt32(key.GetValue("port"))
                };
            }
        }

        public SetupOriginal ReadLive()
        {
            bool child;
            if (!NativeMethods.WTSIsChildSessionsEnabled(out child)) throw new Win32Exception();
            using (var service = new ServiceController(Service))
                return new SetupOriginal
                {
                    RdpWasOff = RdpIsOff(),
                    ChildWasOn = child,
                    ServiceStart = (uint)ReadMachineInt(@"SYSTEM\CurrentControlSet\Services\" + Service, "Start", 3),
                    ServiceWasRunning = service.Status == ServiceControllerStatus.Running,
                    Port = ReadPort()
                };
        }

        public bool RdpIsOff()
        {
            return ReadMachineInt(TerminalServer, "fDenyTSConnections", 1) == 1;
        }

        public void Do(SetupStep step)
        {
            switch (step)
            {
                case SetupStep.SaveOriginal: Save(ReadLive()); break;
                case SetupStep.CheckFirewall: if (!IsFirewallOn()) throw new FirewallOffException(); break;
                case SetupStep.AddBlockRules: AddBlockRules(); break;
                case SetupStep.EnableChild: SetChild(true); break;
                case SetupStep.AllowRdp: SetDeny(0); break;
                case SetupStep.ServiceAutomatic: SetStartType(2); break;
                case SetupStep.StartService: StartService(); break;
                case SetupStep.DenyRdp: SetDeny(1); break;
                case SetupStep.RestoreChild: SetChild(ReadSaved().ChildWasOn); break;
                case SetupStep.ServiceStartType: SetStartType(ReadSaved().ServiceStart); break;
                case SetupStep.StopServices: StopServices(); break;
                case SetupStep.RemoveBlockRules: RemoveRules(); break;
                case SetupStep.DeleteSaved: Registry.LocalMachine.DeleteSubKeyTree(SavedKey, false); break;
            }
        }

        private void Save(SetupOriginal live)
        {
            using (var key = Registry.LocalMachine.CreateSubKey(SavedKey))
            {
                key.DeleteValue("complete", false);
                key.SetValue("rdpWasOff", live.RdpWasOff ? 1 : 0);
                key.SetValue("childWasOn", live.ChildWasOn ? 1 : 0);
                key.SetValue("serviceStart", (int)live.ServiceStart);
                key.SetValue("serviceWasRunning", live.ServiceWasRunning ? 1 : 0);
                key.SetValue("port", live.Port);
                key.SetValue("complete", 1);
            }
            if (ReadSaved() == null) throw new InvalidOperationException("The original settings were not saved.");
        }

        private static int ReadMachineInt(string path, string name, int missing)
        {
            using (var key = Registry.LocalMachine.OpenSubKey(path))
            {
                object value = key == null ? null : key.GetValue(name);
                return value is int ? (int)value : missing;
            }
        }

        private static int ReadPort()
        {
            return ReadMachineInt(TerminalServer + @"\WinStations\RDP-Tcp", "PortNumber", 3389);
        }

        private void SetDeny(int value)
        {
            using (var key = Registry.LocalMachine.OpenSubKey(TerminalServer, true))
                key.SetValue("fDenyTSConnections", value, RegistryValueKind.DWord);
            if (RdpIsOff() != (value == 1)) throw new InvalidOperationException("The Remote Desktop setting did not change.");
        }

        private static void SetChild(bool on)
        {
            if (!NativeMethods.WTSEnableChildSessions(on)) throw new Win32Exception();
        }

        private static void SetStartType(uint start)
        {
            using (var service = new ServiceController(Service))
                if (!NativeMethods.ChangeServiceConfig(service.ServiceHandle, NativeMethods.SERVICE_NO_CHANGE, start,
                    NativeMethods.SERVICE_NO_CHANGE, null, null, IntPtr.Zero, null, null, null, null))
                    throw new Win32Exception();
        }

        private static void StartService()
        {
            using (var service = new ServiceController(Service))
            {
                if (service.Status != ServiceControllerStatus.Running)
                {
                    if (service.Status != ServiceControllerStatus.StartPending) service.Start();
                    service.WaitForStatus(ServiceControllerStatus.Running, ServiceWait);
                }
            }
        }

        private static void StopServices()
        {
            foreach (string name in new[] { "UmRdpService", Service, "SessionEnv" })
                using (var service = new ServiceController(name))
                {
                    if (service.Status == ServiceControllerStatus.Stopped) continue;
                    if (service.Status != ServiceControllerStatus.StopPending) service.Stop();
                    service.WaitForStatus(ServiceControllerStatus.Stopped, ServiceWait);
                }
        }

        private static dynamic FirewallPolicy()
        {
            return Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true));
        }

        internal static bool IsFirewallOn()
        {
            dynamic policy = FirewallPolicy();
            foreach (int profile in new[] { 1, 2, 4 }) // domain, private, public
                if (!(bool)policy.FirewallEnabled[profile]) return false;
            return true;
        }

        private static void RemoveRules()
        {
            dynamic rules = FirewallPolicy().Rules;
            foreach (string name in new[] { RuleTcp, RuleUdp })
                for (int i = 0; i < 10 && FindRule(rules, name) != null; i++) rules.Remove(name);
        }

        private static dynamic FindRule(dynamic rules, string name)
        {
            try { return rules.Item(name); }
            catch (FileNotFoundException) { return null; }
            catch (COMException) { return null; }
        }

        private void AddBlockRules()
        {
            RemoveRules();
            dynamic rules = FirewallPolicy().Rules;
            foreach (int protocol in new[] { 6, 17 })
            {
                dynamic rule = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule", true));
                rule.Name = protocol == 6 ? RuleTcp : RuleUdp;
                rule.Description = "Added by RoMulti: keeps other devices from connecting while the background desktop is set up.";
                rule.Protocol = protocol;
                rule.LocalPorts = ReadPort().ToString();
                rule.Direction = 1; // inbound
                rule.Action = 0;    // block
                rule.Profiles = AllProfiles;
                rule.Enabled = true;
                rules.Add(rule);
            }
            if (CountBlockRules() != 2) throw new InvalidOperationException("The firewall rules are not active.");
        }

        internal int CountBlockRules()
        {
            dynamic rules = FirewallPolicy().Rules;
            string port = ReadPort().ToString();
            int count = 0;
            foreach (string name in new[] { RuleTcp, RuleUdp })
            {
                dynamic rule = FindRule(rules, name);
                if (rule != null && (bool)rule.Enabled && (int)rule.Action == 0 && (int)rule.Direction == 1 &&
                    (int)rule.Protocol == (name == RuleTcp ? 6 : 17) &&
                    (string)rule.LocalPorts == port && ((int)rule.Profiles & 7) == 7)
                    count++;
            }
            return count;
        }

        internal static void WriteLastError(string text)
        {
            try
            {
                using (var key = Registry.LocalMachine.CreateSubKey(RootKey))
                {
                    if (text == null) key.DeleteValue(LastErrorValue, false);
                    else key.SetValue(LastErrorValue, text);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (SecurityException) { }
        }

        internal static string ReadLastError()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(RootKey))
                return key == null ? null : key.GetValue(LastErrorValue) as string;
        }
    }
}
