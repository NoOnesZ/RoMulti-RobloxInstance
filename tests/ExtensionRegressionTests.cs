using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using RoMulti.Extensions;

namespace RoMulti
{
    internal static class ExtensionRegressionTests
    {
        private static int _failures;
        private static string _workRoot;

        public static int Main(string[] args)
        {
            _workRoot = args.Length > 0 ? args[0] : Path.GetTempPath();
            Run("ExtensionApi v1 contract defaults and --wait-pid parsing", TestContractDefaults);
            Run("Manifest validation rejects bad ids, versions, and traversal paths", TestManifestValidation);
            Run("GitHub URL parser, host allowlist, and release asset selector", TestGitHubUrlParsingAndAllowlist);
            Run("Zip staging rejects zip-slip, missing manifest, and missing DLL", TestZipSlipAndLimitsRejected);
            Run("Stage, commit, update preserves data dir, and uninstall deletes cleanly", TestStageCommitUpdatePreservesDataAndUninstall);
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

        private static void TestManifestValidation()
        {
            var valid = new ExtensionManifest
            {
                Id = "clover-event-watcher",
                Name = "Clover Event Watcher",
                Version = "1.0.0",
                ApiVersion = 1,
                Author = "NoOnesZ",
                EntryAssembly = "CloverEventWatcher.dll",
                EntryType = "CloverEventWatcher.CloverExtension"
            };
            Assert(ExtensionInstaller.ValidateManifest(valid) == null, "Expected valid manifest to pass");

            valid.Id = "../bad";
            Assert(ExtensionInstaller.ValidateManifest(valid) != null, "Expected traversal id to fail");
            valid.Id = "Bad_Id";
            Assert(ExtensionInstaller.ValidateManifest(valid) != null, "Expected uppercase/underscore id to fail");

            valid.Id = "clover-event-watcher";
            valid.ApiVersion = 2;
            Assert(ExtensionInstaller.ValidateManifest(valid) != null, "Expected mismatched apiVersion to fail");

            valid.ApiVersion = 1;
            valid.EntryAssembly = "..\\evil.dll";
            Assert(ExtensionInstaller.ValidateManifest(valid) != null, "Expected traversal entryAssembly to fail");

            valid.EntryAssembly = "readme.txt";
            Assert(ExtensionInstaller.ValidateManifest(valid) != null, "Expected non-dll entryAssembly to fail");
        }

        private static void TestGitHubUrlParsingAndAllowlist()
        {
            GitHubTarget t;
            string err;
            Assert(ExtensionInstaller.TryParseGitHubTarget("NoOnesZ/Clover-Event-Watcher", out t, out err) &&
                t.Owner == "NoOnesZ" && t.Repo == "Clover-Event-Watcher" && string.IsNullOrEmpty(t.Tag),
                "Expected owner/repo shorthand to parse");

            Assert(ExtensionInstaller.TryParseGitHubTarget("https://github.com/NoOnesZ/Clover-Event-Watcher/", out t, out err) &&
                t.Owner == "NoOnesZ" && t.Repo == "Clover-Event-Watcher",
                "Expected repo URL to parse");

            Assert(ExtensionInstaller.TryParseGitHubTarget("https://github.com/NoOnesZ/Clover-Event-Watcher/releases/tag/v1.0.0", out t, out err) &&
                t.Tag == "v1.0.0",
                "Expected release tag URL to parse");

            Assert(ExtensionInstaller.TryParseGitHubTarget("https://github.com/NoOnesZ/Clover-Event-Watcher/releases/download/v1.0.0/CloverEventWatcher-1.0.0.zip", out t, out err) &&
                !string.IsNullOrEmpty(t.DirectZipUrl),
                "Expected direct release zip URL to parse");

            Assert(!ExtensionInstaller.TryParseGitHubTarget("http://github.com/NoOnesZ/Clover-Event-Watcher", out t, out err),
                "Expected non-HTTPS URL to be rejected");
            Assert(!ExtensionInstaller.TryParseGitHubTarget("https://evil.example/NoOnesZ/Clover.zip", out t, out err),
                "Expected non-GitHub host to be rejected");

            Assert(ExtensionInstaller.IsAllowedDownloadUri(new Uri("https://objects.githubusercontent.com/a/b.zip")),
                "Expected objects.githubusercontent.com HTTPS allowed");
            Assert(ExtensionInstaller.IsAllowedDownloadUri(new Uri("https://release-assets.githubusercontent.com/a/b.zip")),
                "Expected release-assets.githubusercontent.com HTTPS allowed");
            Assert(!ExtensionInstaller.IsAllowedDownloadUri(new Uri("https://evil.example/a.zip")),
                "Expected arbitrary HTTPS host rejected");
            Assert(!ExtensionInstaller.IsAllowedDownloadUri(new Uri("http://github.com/a/b.zip")),
                "Expected HTTP github rejected");

            string releaseJson = "{\"tag_name\":\"v1.2.0\",\"zipball_url\":\"https://api.github.com/source.zip\",\"assets\":[{\"name\":\"notes.txt\",\"browser_download_url\":\"https://github.com/NoOnesZ/Clover/releases/download/v1.2.0/notes.txt\"},{\"name\":\"CloverEventWatcher-1.2.0.zip\",\"browser_download_url\":\"https://github.com/NoOnesZ/Clover/releases/download/v1.2.0/CloverEventWatcher-1.2.0.zip\"}]}";
            string tagName;
            string assetUrl;
            Assert(ExtensionInstaller.SelectReleaseZipAsset(releaseJson, out tagName, out assetUrl) == null &&
                tagName == "v1.2.0" && assetUrl.EndsWith("CloverEventWatcher-1.2.0.zip"),
                "Expected .zip asset to be selected over zipball/txt");

            string noZipJson = "{\"tag_name\":\"v1.2.0\",\"zipball_url\":\"https://api.github.com/source.zip\",\"assets\":[{\"name\":\"README.md\",\"browser_download_url\":\"https://github.com/NoOnesZ/Clover/releases/download/v1.2.0/README.md\"}]}";
            Assert(ExtensionInstaller.SelectReleaseZipAsset(noZipJson, out tagName, out assetUrl) != null,
                "Expected release without .zip asset to fail");

            Assert(ExtensionInstaller.IsVersionNewer("v1.1.0", "1.0.0"), "Expected v1.1.0 > 1.0.0");
            Assert(!ExtensionInstaller.IsVersionNewer("1.0.0", "1.0.0"), "Expected 1.0.0 not newer than 1.0.0");
        }

        private static string CreateZip(string name, Dictionary<string, byte[]> entries)
        {
            string zipPath = Path.Combine(_workRoot, name + "-" + Guid.NewGuid().ToString("N") + ".zip");
            using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var kv in entries)
                {
                    var entry = archive.CreateEntry(kv.Key);
                    using (var es = entry.Open())
                    {
                        es.Write(kv.Value, 0, kv.Value.Length);
                    }
                }
            }
            return zipPath;
        }

        private static void TestZipSlipAndLimitsRejected()
        {
            string manifest = "{\"id\":\"bad-addon\",\"name\":\"Bad\",\"version\":\"1.0.0\",\"apiVersion\":1,\"entryAssembly\":\"Bad.dll\",\"entryType\":\"Bad.Ext\"}";
            string slipZip = CreateZip("slip", new Dictionary<string, byte[]>
            {
                { "manifest.json", Encoding.UTF8.GetBytes(manifest) },
                { "Bad.dll", new byte[] { 1, 2, 3 } },
                { "../escape.dll", new byte[] { 9, 9, 9 } }
            });
            string err;
            var staged = ExtensionInstaller.StageZipFile(slipZip, "slip.zip", null, out err);
            Assert(staged == null && !string.IsNullOrEmpty(err), "Expected zip-slip archive to be rejected");

            string noManifestZip = CreateZip("nomanifest", new Dictionary<string, byte[]>
            {
                { "Bad.dll", new byte[] { 1, 2, 3 } }
            });
            staged = ExtensionInstaller.StageZipFile(noManifestZip, "nomanifest.zip", null, out err);
            Assert(staged == null && !string.IsNullOrEmpty(err), "Expected missing manifest.json to be rejected");

            string noDllZip = CreateZip("nodll", new Dictionary<string, byte[]>
            {
                { "manifest.json", Encoding.UTF8.GetBytes(manifest) }
            });
            staged = ExtensionInstaller.StageZipFile(noDllZip, "nodll.zip", null, out err);
            Assert(staged == null && !string.IsNullOrEmpty(err), "Expected missing entryAssembly DLL to be rejected");
        }

        private static void TestStageCommitUpdatePreservesDataAndUninstall()
        {
            string extRoot = Path.Combine(_workRoot, "ext-store-" + Guid.NewGuid().ToString("N"));
            string m1 = "{\"id\":\"sample-addon\",\"name\":\"Sample Addon\",\"version\":\"1.0.0\",\"apiVersion\":1,\"author\":\"Tester\",\"entryAssembly\":\"Sample.dll\",\"entryType\":\"Sample.Ext\",\"repoUrl\":\"https://github.com/NoOnesZ/Sample\"}";
            string zip1 = CreateZip("sample-v1", new Dictionary<string, byte[]>
            {
                { "sample-pkg/manifest.json", Encoding.UTF8.GetBytes(m1) },
                { "sample-pkg/Sample.dll", Encoding.UTF8.GetBytes("v1-bytes") }
            });

            string err;
            using (var staged1 = ExtensionInstaller.StageZipFile(zip1, "sample-v1.zip", "https://github.com/NoOnesZ/Sample", out err))
            {
                Assert(staged1 != null && err == null, "Expected wrapped zip v1 to stage: " + err);
                var rec1 = ExtensionInstaller.CommitStagedPackage(extRoot, staged1, markPendingRestart: false, error: out err);
                Assert(rec1 != null && err == null && rec1.Version == "1.0.0", "Expected commit v1 to succeed: " + err);
            }

            string dataDir = Path.Combine(extRoot, "sample-addon", "data");
            Directory.CreateDirectory(dataDir);
            string cfgPath = Path.Combine(dataDir, "config.json");
            File.WriteAllText(cfgPath, "{\"saved\":true}");

            string m2 = "{\"id\":\"sample-addon\",\"name\":\"Sample Addon\",\"version\":\"1.1.0\",\"apiVersion\":1,\"author\":\"Tester\",\"entryAssembly\":\"Sample.dll\",\"entryType\":\"Sample.Ext\",\"repoUrl\":\"https://github.com/NoOnesZ/Sample\"}";
            string zip2 = CreateZip("sample-v2", new Dictionary<string, byte[]>
            {
                { "manifest.json", Encoding.UTF8.GetBytes(m2) },
                { "Sample.dll", Encoding.UTF8.GetBytes("v2-bytes") }
            });

            using (var staged2 = ExtensionInstaller.StageZipFile(zip2, "sample-v2.zip", "https://github.com/NoOnesZ/Sample", out err))
            {
                Assert(staged2 != null && err == null, "Expected flat zip v2 to stage: " + err);
                var rec2 = ExtensionInstaller.CommitStagedPackage(extRoot, staged2, markPendingRestart: true, error: out err);
                Assert(rec2 != null && rec2.Version == "1.1.0" && rec2.PendingRestart, "Expected commit v2 to succeed with PendingRestart");
            }

            Assert(File.Exists(cfgPath) && File.ReadAllText(cfgPath) == "{\"saved\":true}",
                "Expected update to preserve extension data directory");
            Assert(File.ReadAllText(Path.Combine(extRoot, "sample-addon", "app", "Sample.dll")) == "v2-bytes",
                "Expected app directory to contain v2 DLL");

            Assert(ExtensionInstaller.UninstallPackage(extRoot, "sample-addon", out err) && err == null,
                "Expected uninstall to succeed: " + err);
            Assert(!Directory.Exists(Path.Combine(extRoot, "sample-addon")),
                "Expected uninstall to delete entire extension folder");
            Assert(ExtensionInstaller.LoadRegistry(extRoot).Count == 0,
                "Expected registry to be empty after uninstall");
        }
    }
}
