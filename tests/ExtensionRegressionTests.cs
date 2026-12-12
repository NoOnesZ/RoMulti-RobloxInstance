using System;
using System.Collections.Generic;
using System.IO;
using RoMulti.Extensions;

namespace RoMulti
{
    internal static class ExtensionRegressionTests
    {
        private static int _failures;

        public static int Main(string[] args)
        {
            string workRoot = args.Length > 0 ? args[0] : Path.GetTempPath();
            Run("ExtensionApi v1 contract defaults and --wait-pid parsing", TestContractDefaults);
            return _failures == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                Console.WriteLine("PASS " + name);
            }
            catch (Exception ex)
            {
                _failures++;
                Console.WriteLine("FAIL " + name + ": " + ex.Message);
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void TestContractDefaults()
        {
            Assert(ExtensionApi.CurrentApiVersion == 1, "Expected CurrentApiVersion == 1");
            Assert(Program.Version == "1.5.0", "Expected Program.Version == 1.5.0, got " + Program.Version);

            int pid;
            Assert(Program.TryParseWaitPidArg(new[] { "--wait-pid", "12345" }, out pid) && pid == 12345,
                "Expected valid --wait-pid to parse 12345");
            Assert(!Program.TryParseWaitPidArg(new[] { "--wait-pid", "0" }, out pid),
                "Expected --wait-pid 0 to fail");
            Assert(!Program.TryParseWaitPidArg(new[] { "--wait-pid", "abc" }, out pid),
                "Expected non-numeric --wait-pid to fail");
            Assert(!Program.TryParseWaitPidArg(new string[0], out pid),
                "Expected empty args to fail");
        }
    }
}
