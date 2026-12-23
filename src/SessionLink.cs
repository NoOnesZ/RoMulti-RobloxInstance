using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace RoMulti
{
    // What the copy in the background desktop tells the main RoMulti.
    internal sealed class SessionStatus
    {
        public bool InputReady { get; set; }          // clicks and screen reading work
        public bool DesktopGone { get; set; }
        public int RobloxPid { get; set; }
        public int SecondsSinceMacro { get; set; }    // -1 = never
        public bool MacroWindowVisible { get; set; }
        public string GameRequest { get; set; }       // a saved game was chosen in the background
        public string[] ExtensionErrors { get; set; }
        public string[] Notices { get; set; }         // each one is told once
        public string Error { get; set; }

        public SessionStatus()
        {
            SecondsSinceMacro = -1;
            ExtensionErrors = new string[0];
            Notices = new string[0];
        }
    }

    // One question and one answer per connection, each one line of JSON. Only the same Windows user may connect.
    internal static class SessionLink
    {
        public const string Regular = "regular"; // the status question that also takes notices and game requests

        public static string PipeName(int sessionId)
        {
            return "RoMulti.Background." + sessionId;
        }

        internal static readonly Encoding Text = new UTF8Encoding(false);

        // False when nothing complete arrived in time.
        internal static bool TryReadLine(PipeStream pipe, int timeoutMs, out string line)
        {
            line = null;
            var task = new StreamReader(pipe, Text, false, 1024, true).ReadLineAsync();
            try
            {
                if (!task.Wait(Math.Max(1, timeoutMs))) return false;
                line = task.Result;
                return line != null;
            }
            catch (AggregateException) { return false; }
        }

        internal static void WriteLine(PipeStream pipe, string line)
        {
            byte[] bytes = Text.GetBytes(line + "\n");
            pipe.Write(bytes, 0, bytes.Length);
            pipe.Flush();
        }
    }

    internal sealed class SessionLinkServer : IDisposable
    {
        private const int QuestionTimeoutMs = 1500;
        private readonly string _name;
        private readonly Func<string, string, SessionStatus> _answer;
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private readonly Thread _thread;

        public SessionLinkServer(string pipeName, Func<string, string, SessionStatus> answer)
        {
            _name = pipeName;
            _answer = answer;
            _thread = new Thread(Run) { IsBackground = true, Name = "RoMulti.SessionLink" };
            _thread.Start();
        }

        private void Run()
        {
            while (!_stop.WaitOne(0))
            {
                try
                {
                    using (var pipe = Create())
                    {
                        IAsyncResult waiting = pipe.BeginWaitForConnection(null, null);
                        if (WaitHandle.WaitAny(new[] { _stop, waiting.AsyncWaitHandle }) == 0) return;
                        pipe.EndWaitForConnection(waiting);
                        Serve(pipe);
                    }
                }
                catch (IOException) { _stop.WaitOne(100); }
                catch (UnauthorizedAccessException) { _stop.WaitOne(500); }
                catch (ObjectDisposedException) { }
            }
        }

        private NamedPipeServerStream Create()
        {
            var security = new PipeSecurity();
            using (var me = WindowsIdentity.GetCurrent())
                security.AddAccessRule(new PipeAccessRule(me.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            return new NamedPipeServerStream(_name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 0, 0, security);
        }

        private void Serve(NamedPipeServerStream pipe)
        {
            string line;
            if (!SessionLink.TryReadLine(pipe, QuestionTimeoutMs, out line)) return;
            var json = new JavaScriptSerializer();
            SessionStatus status;
            try
            {
                var question = json.Deserialize<Dictionary<string, string>>(line);
                string verb, argument;
                question.TryGetValue("verb", out verb);
                question.TryGetValue("argument", out argument);
                status = _answer(verb ?? "", argument ?? "") ?? new SessionStatus();
            }
            catch (Exception ex)
            {
                // Told to the main RoMulti instead of ending the copy with the macro in it.
                status = new SessionStatus { Error = ex.Message };
            }
            SessionLink.WriteLine(pipe, json.Serialize(status));
            pipe.WaitForPipeDrain();
        }

        public void Dispose()
        {
            _stop.Set();
            if (_thread.Join(2000)) _stop.Dispose();
        }
    }

    internal static class SessionLinkClient
    {
        // Null when the copy did not answer in time. Not for the UI thread.
        public static SessionStatus Ask(string pipeName, string verb, string argument, int timeoutMs)
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                using (var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
                {
                    try
                    {
                        pipe.Connect(15); // short: Connect keeps a processor core busy while it waits
                        var json = new JavaScriptSerializer();
                        SessionLink.WriteLine(pipe, json.Serialize(
                            new Dictionary<string, string> { { "verb", verb }, { "argument", argument ?? "" } }));
                        string line;
                        if (!SessionLink.TryReadLine(pipe, timeoutMs - (int)clock.ElapsedMilliseconds, out line)) return null;
                        return json.Deserialize<SessionStatus>(line);
                    }
                    catch (TimeoutException) { }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { return null; }
                    catch (ArgumentException) { return null; }
                    catch (InvalidOperationException) { return null; }
                }
                if (clock.ElapsedMilliseconds + 60 >= timeoutMs) return null;
                Thread.Sleep(60);
            }
        }
    }
}
