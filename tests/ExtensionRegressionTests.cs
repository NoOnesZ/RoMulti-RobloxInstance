using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using Microsoft.CSharp;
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
            Run("Newest release with a zip is found behind other releases", TestNewestZipRelease);
            Run("Zip staging rejects zip-slip, missing manifest, and missing DLL", TestZipSlipAndLimitsRejected);
            Run("Stage, commit, update preserves data dir, and uninstall deletes cleanly", TestStageCommitUpdatePreservesDataAndUninstall);
            Run("ExtensionManager loads in-memory DLL, defers CreateView, and uninstalls without file lock", TestLoadInMemoryAndUninstallWithoutFileLock);
            Run("ExtensionManager flags PendingRestart on same-session update and reinstall", TestSameSessionReinstallAndUpdateFlagsPendingRestart);
            Run("ExtensionManager isolates throwing extensions without affecting healthy addons", TestFaultyExtensionIsolated);
            Run("ExtensionFocusLock enforces non-blocking mutual exclusion", TestFocusLockMutualExclusion);
            Run("ExtensionHostContext refuses docked window and busy-lock borrows", TestHostFocusBorrowGuards);
            Run("ExtensionManager runtime fault disposes extension and fires ExtensionFaulted", TestRuntimeFaultDisposesExtension);
            Run("AppUpdater selects .exe or .zip GitHub release asset and parses release notes", TestAppUpdaterReleaseParsing);
            Run("AppUpdater validates PE header and extracts RoMulti.exe from release zip", TestAppUpdaterPeValidationAndZipExtract);
            Run("AppUpdater atomic rename-swap, rollback, and old exe cleanup", TestAppUpdaterAtomicSwapAndCleanupOld);
            Run("ExtensionManager hardens disabled PendingRestart, AssemblyResolve, UI-marshaled dispose, and failed uninstall", TestExtensionManagerHardening);
            Run("A desktop card is saved and a damaged card file is kept", TestCardStore);
            Run("Extension settings are copied to a card once", TestCardSettingsCopy);
            Run("A read-only ExtensionManager never changes the installation", TestReadOnlyManager);
            Run("An extension that runs on a card is off everywhere else", TestRunningOnCard);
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
            Assert(Program.Version == "1.7.2", "Expected Program.Version == 1.7.2, got " + Program.Version);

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
            Assert(!ExtensionInstaller.TryParseGitHubTarget("../..", out t, out err),
                "Expected dot-segment shorthand rejected");
            Assert(!ExtensionInstaller.TryParseGitHubTarget("https://github.com:8443/NoOnesZ/Clover", out t, out err),
                "Expected custom port rejected");
            Assert(!ExtensionInstaller.TryParseGitHubTarget("https://user@github.com/NoOnesZ/Clover", out t, out err),
                "Expected UserInfo rejected");
            Assert(!ExtensionInstaller.TryParseGitHubTarget("https://github.com/NoOnesZ/Clover/releases/download/bad.zip", out t, out err),
                "Expected tagless releases/download URL rejected");
            Assert(ExtensionInstaller.TryParseGitHubTarget("https://github.com/NoOnesZ/Clover/releases/tag/clover/v1.6.0", out t, out err) &&
                t.Tag == "clover/v1.6.0",
                "Expected multi-segment slash tag to parse");

            Assert(ExtensionInstaller.IsAllowedDownloadUri(new Uri("https://objects.githubusercontent.com/a/b.zip")),
                "Expected objects.githubusercontent.com HTTPS allowed");
            Assert(ExtensionInstaller.IsAllowedDownloadUri(new Uri("https://release-assets.githubusercontent.com/a/b.zip")),
                "Expected release-assets.githubusercontent.com HTTPS allowed");
            Assert(!ExtensionInstaller.IsAllowedDownloadUri(new Uri("https://evil.example/a.zip")),
                "Expected arbitrary HTTPS host rejected");
            Assert(!ExtensionInstaller.IsAllowedDownloadUri(new Uri("http://github.com/a/b.zip")),
                "Expected HTTP github rejected");
            Assert(!ExtensionInstaller.IsAllowedDownloadUri(new Uri("https://github.com:8443/a/b.zip")),
                "Expected non-default port rejected");
            Assert(!ExtensionInstaller.IsAllowedDownloadUri(new Uri("https://u@github.com/a/b.zip")),
                "Expected UserInfo rejected");

            string releaseJson = "{\"tag_name\":\"v1.2.0\",\"zipball_url\":\"https://api.github.com/source.zip\",\"assets\":[{\"name\":\"notes.txt\",\"browser_download_url\":\"https://github.com/NoOnesZ/Clover/releases/download/v1.2.0/notes.txt\"},{\"name\":\"CloverEventWatcher-1.2.0.zip\",\"browser_download_url\":\"https://github.com/NoOnesZ/Clover/releases/download/v1.2.0/CloverEventWatcher-1.2.0.zip\"}]}";
            string tagName;
            string assetUrl;
            Assert(ExtensionInstaller.SelectReleaseZipAsset(releaseJson, out tagName, out assetUrl) == null &&
                tagName == "v1.2.0" && assetUrl.EndsWith("CloverEventWatcher-1.2.0.zip"),
                "Expected .zip asset to be selected over zipball/txt");

            string noZipJson = "{\"tag_name\":\"v1.2.0\",\"zipball_url\":\"https://api.github.com/source.zip\",\"assets\":[{\"name\":\"README.md\",\"browser_download_url\":\"https://github.com/NoOnesZ/Clover/releases/download/v1.2.0/README.md\"}]}";
            Assert(ExtensionInstaller.SelectReleaseZipAsset(noZipJson, out tagName, out assetUrl) != null,
                "Expected release without .zip asset to fail");
            Assert(ExtensionInstaller.SelectReleaseZipAsset("{not-valid-json", out tagName, out assetUrl) != null,
                "Expected malformed JSON to return error string instead of throwing");

            Assert(ExtensionInstaller.IsVersionNewer("v1.1.0", "1.0.0"), "Expected v1.1.0 > 1.0.0");
            Assert(!ExtensionInstaller.IsVersionNewer("1.0.0", "1.0.0"), "Expected 1.0.0 not newer than 1.0.0");
        }

        private static string ReleaseJson(string tag, string asset, string flags)
        {
            return "{\"tag_name\":\"" + tag + "\"," + flags + "\"assets\":[{\"name\":\"" + asset + "\",\"browser_download_url\":\"https://github.com/o/r/releases/download/" + tag + "/" + asset + "\"}]}";
        }

        private static void TestNewestZipRelease()
        {
            string tag, url;
            string list = "[" + string.Join(",",
                ReleaseJson("android-v2.0.0", "App-2.0.0.apk", ""),
                ReleaseJson("v1.1.9", "Extension-1.1.9.zip", ""),
                ReleaseJson("v1.1.10", "Extension-1.1.10.zip", ""),
                ReleaseJson("v1.3.0", "Extension-1.3.0.zip", "\"draft\":true,"),
                ReleaseJson("v1.4.0", "Extension-1.4.0.zip", "\"prerelease\":true,")) + "]";
            Assert(ExtensionInstaller.SelectNewestZipRelease(list, out tag, out url) == null && tag == "1.1.10" && url.EndsWith("Extension-1.1.10.zip"),
                "Expected 1.1.10, got " + tag);
            // Clover's v1.6.1 was a release of the Android app, with the extension still at 1.6.0.
            string mixed = "[" + ReleaseJson("v1.6.1", "CloverEventWatcher-Extension-1.6.0.zip", "") + "]";
            Assert(ExtensionInstaller.SelectNewestZipRelease(mixed, out tag, out url) == null && tag == "1.6.0",
                "Expected the version of the zip, got " + tag);
            string plain = "[" + ReleaseJson("summer", "Extension.zip", "") + "," + ReleaseJson("spring", "Extension.zip", "") + "]";
            Assert(ExtensionInstaller.SelectNewestZipRelease(plain, out tag, out url) == null && tag == "summer",
                "Expected the first release when tags have no version, got " + tag);
            Assert(ExtensionInstaller.SelectNewestZipRelease("[" + ReleaseJson("v1.0.0", "App.apk", "") + "]", out tag, out url) != null,
                "Expected an error when no release has a zip");
            Assert(ExtensionInstaller.SelectNewestZipRelease("{broken", out tag, out url) != null, "Expected an error for broken JSON");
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

        private sealed class FakeHost : IRoMultiHost, IExtensionHostEvents
        {
            public int ApiVersion { get { return ExtensionApi.CurrentApiVersion; } }
            public string HostVersion { get { return Program.Version; } }
            public string ExtensionDataDir { get; set; }
            public ExtensionThemePalette CurrentTheme { get { return new ExtensionThemePalette { IsDark = true }; } }
            public List<string> Logs = new List<string>();
            public IReadOnlyList<ExtensionInstanceSnapshot> GetInstances() { return new List<ExtensionInstanceSnapshot>(); }
            public bool TryAcquireFocusLock(string ownerId, string reason, out IDisposable lease) { lease = null; return false; }
            public bool TryBorrowInstanceFocus(int processId, string reason, int minIdleMs, Func<Func<bool>, bool> onFocused) { return false; }
            public bool IsUserPhysicallyActive(int minIdleMs) { return false; }
            public bool FocusInstanceWindow(int processId) { return false; }
            public string GetSharedDiscordWebhookUrl() { return ""; }
            public void Log(string level, string message) { Logs.Add(level + ":" + message); }
            public void ShowNotification(string title, string message, bool isWarning) { }
            public event Action<IReadOnlyList<ExtensionInstanceSnapshot>> InstancesUpdated;
            public event Action<ExtensionThemePalette> ThemeChanged;
            public event Action<int, Func<bool>> AntiAfkInstanceFocused;
            public void RaiseInstancesUpdated(IReadOnlyList<ExtensionInstanceSnapshot> s) { var h = InstancesUpdated; if (h != null) h(s); }
            public void RaiseThemeChanged(ExtensionThemePalette p) { var h = ThemeChanged; if (h != null) h(p); }
            public void RaiseAntiAfkInstanceFocused(int pid, Func<bool> c) { var h = AntiAfkInstanceFocused; if (h != null) h(pid, c); }
        }

        private static string CompileTestAddonZip(string id, string version, string assemblyFileName, string typeName, string csSource)
        {
            string buildDir = Path.Combine(_workRoot, "addon-build-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(buildDir);
            string dllPath = Path.Combine(buildDir, assemblyFileName);

            using (var provider = new CSharpCodeProvider())
            {
                var parms = new CompilerParameters
                {
                    GenerateExecutable = false,
                    OutputAssembly = dllPath,
                    IncludeDebugInformation = false
                };
                parms.ReferencedAssemblies.Add(Assembly.GetExecutingAssembly().Location);
                parms.ReferencedAssemblies.Add(typeof(UIElement).Assembly.Location);
                parms.ReferencedAssemblies.Add(typeof(FrameworkElement).Assembly.Location);
                parms.ReferencedAssemblies.Add(typeof(System.Windows.Threading.DispatcherObject).Assembly.Location);
                parms.ReferencedAssemblies.Add(typeof(System.Xaml.XamlReader).Assembly.Location);
                parms.ReferencedAssemblies.Add("System.dll");
                parms.ReferencedAssemblies.Add("System.Core.dll");

                var res = provider.CompileAssemblyFromSource(parms, csSource);
                if (res.Errors.HasErrors)
                {
                    string errs = string.Join("; ", res.Errors.Cast<CompilerError>().Select(e => e.ErrorText));
                    throw new InvalidOperationException("Test addon compile failed: " + errs);
                }
            }

            string manifest = string.Format(
                "{{\"id\":\"{0}\",\"name\":\"{0}\",\"version\":\"{1}\",\"apiVersion\":1,\"author\":\"Test\",\"entryAssembly\":\"{2}\",\"entryType\":\"{3}\"}}",
                id, version, assemblyFileName, typeName);
            return CreateZip(id + "-" + version, new Dictionary<string, byte[]>
            {
                { "manifest.json", Encoding.UTF8.GetBytes(manifest) },
                { assemblyFileName, File.ReadAllBytes(dllPath) }
            });
        }

        private static string BuildGoodAddonSource(string ns, string cls, string id, string version, string markerFile)
        {
            return string.Format(@"
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using RoMulti.Extensions;
namespace {0} {{
    public sealed class {1} : IRoMultiExtension {{
        private IRoMultiHost _host;
        public string Id {{ get {{ return ""{2}""; }} }}
        public string DisplayName {{ get {{ return ""{2}""; }} }}
        public string Version {{ get {{ return ""{3}""; }} }}
        public bool HasActiveBackgroundWork {{ get {{ return true; }} }}
        public void Initialize(IRoMultiHost host) {{
            _host = host;
            File.WriteAllText(Path.Combine(host.ExtensionDataDir, ""{4}""), ""init:"" + Version);
            host.InstancesUpdated += list => File.AppendAllText(Path.Combine(host.ExtensionDataDir, ""{4}""), ""|inst:"" + list.Count);
            host.AntiAfkInstanceFocused += (pid, can) => File.AppendAllText(Path.Combine(host.ExtensionDataDir, ""{4}""), ""|afk:"" + pid);
        }}
        public UIElement CreateView() {{
            File.AppendAllText(Path.Combine(_host.ExtensionDataDir, ""{4}""), ""|view"");
            return null;
        }}
        public void OnActiveChanged(bool isSelectedInUi) {{ }}
        public void Dispose() {{
            if (_host != null && Directory.Exists(_host.ExtensionDataDir))
                File.AppendAllText(Path.Combine(_host.ExtensionDataDir, ""{4}""), ""|disposed"");
        }}
    }}
}}", ns, cls, id, version, markerFile);
        }

        private static void TestLoadInMemoryAndUninstallWithoutFileLock()
        {
            string extRoot = Path.Combine(_workRoot, "mgr-load-" + Guid.NewGuid().ToString("N"));
            string zip = CompileTestAddonZip("good-addon", "1.0.0", "GoodAddon1.dll", "GoodNs1.GoodExt1",
                BuildGoodAddonSource("GoodNs1", "GoodExt1", "good-addon", "1.0.0", "state.txt"));

            var logs = new List<string>();
            using (var mgr = new ExtensionManager(extRoot, (rec, dataDir) => new FakeHost { ExtensionDataDir = dataDir }, (lvl, msg) => logs.Add(lvl + ":" + msg)))
            {
                string err;
                using (var staged = ExtensionInstaller.StageZipFile(zip, "good.zip", null, out err))
                {
                    Assert(staged != null, "Stage failed: " + err);
                    var entry = mgr.InstallOrUpdate(staged, out err);
                    Assert(entry != null && err == null && entry.Status == ExtensionRuntimeStatus.Active,
                        "Expected Active entry, got " + (entry == null ? "null" : entry.Status.ToString()) + " err=" + err);
                }

                string markerPath = Path.Combine(extRoot, "good-addon", "data", "state.txt");
                string state = File.ReadAllText(markerPath);
                Assert(state == "init:1.0.0", "Expected Initialize without CreateView, got: " + state);
                Assert(mgr.HasActiveBackgroundWork, "Expected HasActiveBackgroundWork == true");

                mgr.NotifyInstancesUpdated(new List<ExtensionInstanceSnapshot> { new ExtensionInstanceSnapshot { ProcessId = 42 } });
                mgr.NotifyAntiAfkInstanceFocused(42, () => true);
                state = File.ReadAllText(markerPath);
                Assert(state.Contains("|inst:1") && state.Contains("|afk:42"), "Expected instance & anti-afk events delivered: " + state);

                Assert(mgr.Uninstall("good-addon", out err) && err == null, "Expected uninstall without file lock error: " + err);
                Assert(!Directory.Exists(Path.Combine(extRoot, "good-addon")), "Expected extension dir deleted immediately");
                Assert(!mgr.HasActiveBackgroundWork, "Expected HasActiveBackgroundWork == false after uninstall");
            }
        }

        private static void TestSameSessionReinstallAndUpdateFlagsPendingRestart()
        {
            string extRoot = Path.Combine(_workRoot, "mgr-restart-" + Guid.NewGuid().ToString("N"));
            string zip1 = CompileTestAddonZip("upd-addon", "1.0.0", "UpdAddon1.dll", "UpdNs.UpdExt",
                BuildGoodAddonSource("UpdNs", "UpdExt", "upd-addon", "1.0.0", "state.txt"));
            string zip2 = CompileTestAddonZip("upd-addon", "1.1.0", "UpdAddon1.dll", "UpdNs.UpdExt",
                BuildGoodAddonSource("UpdNs", "UpdExt", "upd-addon", "1.1.0", "state.txt"));

            using (var mgr = new ExtensionManager(extRoot, (rec, dataDir) => new FakeHost { ExtensionDataDir = dataDir }, (l, m) => { }))
            {
                string err;
                using (var s1 = ExtensionInstaller.StageZipFile(zip1, "v1.zip", null, out err))
                {
                    var e1 = mgr.InstallOrUpdate(s1, out err);
                    Assert(e1 != null && e1.Status == ExtensionRuntimeStatus.Active, "Expected v1 Active");
                }
                string keepFile = Path.Combine(extRoot, "upd-addon", "data", "keep.json");
                File.WriteAllText(keepFile, "keep-me");

                using (var s2 = ExtensionInstaller.StageZipFile(zip2, "v2.zip", null, out err))
                {
                    var e2 = mgr.InstallOrUpdate(s2, out err);
                    Assert(e2 != null && e2.Status == ExtensionRuntimeStatus.PendingRestart && e2.Record.PendingRestart,
                        "Expected same-session update to flag PendingRestart");
                }
                Assert(File.Exists(keepFile) && File.ReadAllText(keepFile) == "keep-me", "Expected update to preserve data dir");

                Assert(mgr.Uninstall("upd-addon", out err), "Expected uninstall before reinstall to succeed");
                using (var s3 = ExtensionInstaller.StageZipFile(zip2, "v2.zip", null, out err))
                {
                    var e3 = mgr.InstallOrUpdate(s3, out err);
                    Assert(e3 != null && e3.Status == ExtensionRuntimeStatus.PendingRestart,
                        "Expected same-session reinstall of previously loaded ID to flag PendingRestart");
                }
            }
        }

        private static void TestFaultyExtensionIsolated()
        {
            string extRoot = Path.Combine(_workRoot, "mgr-fault-" + Guid.NewGuid().ToString("N"));
            string faultySrc = @"
using System;
using System.Windows;
using RoMulti.Extensions;
namespace FaultyNs {
    public sealed class FaultyExt : IRoMultiExtension {
        public string Id { get { return ""faulty-addon""; } }
        public string DisplayName { get { return ""Faulty""; } }
        public string Version { get { return ""1.0.0""; } }
        public bool HasActiveBackgroundWork { get { throw new InvalidOperationException(""boom-bg""); } }
        public void Initialize(IRoMultiHost host) { throw new InvalidOperationException(""boom-init""); }
        public UIElement CreateView() { return null; }
        public void OnActiveChanged(bool s) { }
        public void Dispose() { }
    }
}";
            string faultyZip = CompileTestAddonZip("faulty-addon", "1.0.0", "FaultyAddon.dll", "FaultyNs.FaultyExt", faultySrc);
            string goodZip = CompileTestAddonZip("healthy-addon", "1.0.0", "HealthyAddon.dll", "HealthyNs.HealthyExt",
                BuildGoodAddonSource("HealthyNs", "HealthyExt", "healthy-addon", "1.0.0", "ok.txt"));

            string err;
            using (var sf = ExtensionInstaller.StageZipFile(faultyZip, "f.zip", null, out err))
                ExtensionInstaller.CommitStagedPackage(extRoot, sf, false, out err);
            using (var sg = ExtensionInstaller.StageZipFile(goodZip, "g.zip", null, out err))
                ExtensionInstaller.CommitStagedPackage(extRoot, sg, false, out err);

            using (var mgr = new ExtensionManager(extRoot, (rec, dataDir) => new FakeHost { ExtensionDataDir = dataDir }, (l, m) => { }))
            {
                mgr.LoadInstalledRegistry();
                mgr.InitializeAllEnabled();

                var faulty = mgr.Extensions.First(x => x.Record.Id == "faulty-addon");
                var healthy = mgr.Extensions.First(x => x.Record.Id == "healthy-addon");
                Assert(faulty.Status == ExtensionRuntimeStatus.Error && faulty.ErrorMessage.Contains("boom-init"),
                    "Expected faulty addon marked Error with boom-init");
                Assert(healthy.Status == ExtensionRuntimeStatus.Active,
                    "Expected healthy addon to stay Active despite sibling failure");
                Assert(mgr.HasActiveBackgroundWork, "Expected healthy addon background work reported safely");
            }
        }

        private static void TestFocusLockMutualExclusion()
        {
            var focusLock = new ExtensionFocusLock();
            IDisposable lease1;
            IDisposable lease2;
            Assert(focusLock.TryAcquire("anti-afk", "pulse", out lease1) && lease1 != null && focusLock.IsLocked,
                "Expected first focus lock acquire to succeed");
            Assert(!focusLock.TryAcquire("clover", "peek", out lease2) && lease2 == null,
                "Expected second concurrent acquire to fail");
            lease1.Dispose();
            lease1.Dispose(); // idempotent
            Assert(!focusLock.IsLocked, "Expected lock released after dispose");
            Assert(focusLock.TryAcquire("clover", "peek", out lease2) && lease2 != null,
                "Expected acquire to succeed after release");
            lease2.Dispose();
        }

        private static void TestHostFocusBorrowGuards()
        {
            var focusLock = new ExtensionFocusLock();
            var instances = new List<ExtensionInstanceSnapshot>
            {
                new ExtensionInstanceSnapshot { ProcessId = 100, WindowHandle = new IntPtr(100), Label = "Docked", IsDocked = true },
                new ExtensionInstanceSnapshot { ProcessId = 101, WindowHandle = new IntPtr(101), Label = "Scout", IsDocked = false, IsAfkSaver = true }
            };
            var host = new ExtensionHostContext(
                "clover",
                "Clover",
                Path.Combine(_workRoot, "host-data"),
                focusLock,
                () => instances.AsReadOnly(),
                () => new ExtensionThemePalette { IsDark = true },
                () => "",
                pid => false,
                (l, m) => { },
                (t, m, w) => { });

            bool callbackRan = false;
            Assert(!host.TryBorrowInstanceFocus(100, "peek", 0, can => { callbackRan = true; return true; }),
                "Expected docked window borrow to be refused");
            Assert(!callbackRan, "Expected docked window callback not invoked");

            IDisposable held;
            Assert(focusLock.TryAcquire("anti-afk", "pulse", out held), "Expected anti-afk lock");
            try
            {
                Assert(!host.TryBorrowInstanceFocus(101, "peek", 0, can => { callbackRan = true; return true; }),
                    "Expected busy-lock borrow to be refused");
                Assert(!callbackRan, "Expected busy-lock callback not invoked");
            }
            finally
            {
                held.Dispose();
            }
        }

        private static void TestRuntimeFaultDisposesExtension()
        {
            string extRoot = Path.Combine(_workRoot, "mgr-rtfault-" + Guid.NewGuid().ToString("N"));
            string rtFaultSrc = @"
using System;
using System.IO;
using System.Windows;
using RoMulti.Extensions;
namespace RtFaultNs {
    public sealed class RtFaultExt : IRoMultiExtension {
        private IRoMultiHost _host;
        public string Id { get { return ""rt-fault-addon""; } }
        public string DisplayName { get { return ""RtFault""; } }
        public string Version { get { return ""1.0.0""; } }
        public bool HasActiveBackgroundWork { get { return true; } }
        public void Initialize(IRoMultiHost host) {
            _host = host;
            File.WriteAllText(Path.Combine(host.ExtensionDataDir, ""rt.txt""), ""init"");
            host.AntiAfkInstanceFocused += (pid, can) => { throw new InvalidOperationException(""rt-afk-boom""); };
        }
        public UIElement CreateView() { return null; }
        public void OnActiveChanged(bool s) { }
        public void Dispose() {
            if (_host != null && Directory.Exists(_host.ExtensionDataDir))
                File.AppendAllText(Path.Combine(_host.ExtensionDataDir, ""rt.txt""), ""|disposed"");
        }
    }
}";
            string zip = CompileTestAddonZip("rt-fault-addon", "1.0.0", "RtFaultAddon.dll", "RtFaultNs.RtFaultExt", rtFaultSrc);
            string faultedId = null;
            using (var mgr = new ExtensionManager(extRoot, (rec, dataDir) => new FakeHost { ExtensionDataDir = dataDir }, (l, m) => { }))
            {
                mgr.ExtensionFaulted += e => faultedId = e.Record.Id;
                string err;
                using (var staged = ExtensionInstaller.StageZipFile(zip, "rt.zip", null, out err))
                {
                    var entry = mgr.InstallOrUpdate(staged, out err);
                    Assert(entry != null && entry.Status == ExtensionRuntimeStatus.Active, "Expected initial Active");
                }

                mgr.NotifyAntiAfkInstanceFocused(99, () => true);

                var failed = mgr.Find("rt-fault-addon");
                string marker = File.ReadAllText(Path.Combine(extRoot, "rt-fault-addon", "data", "rt.txt"));
                Assert(failed.Status == ExtensionRuntimeStatus.Error && failed.Instance == null,
                    "Expected faulted extension marked Error with null Instance");
                Assert(marker.Contains("|disposed"),
                    "Expected runtime fault to call Dispose() on faulted extension, got: " + marker);
                Assert(!mgr.HasActiveBackgroundWork,
                    "Expected faulted extension no longer reports active background work");
                Assert(faultedId == "rt-fault-addon",
                    "Expected ExtensionFaulted event to fire for rt-fault-addon");
            }
        }

        private static byte[] MakeFakePeBytes(int size, byte fill, ushort machine = 0x8664)
        {
            byte[] data = new byte[size];
            data[0] = (byte)'M';
            data[1] = (byte)'Z';
            for (int i = 2; i < size; i++) data[i] = fill;
            int peOffset = 128;
            byte[] offBytes = BitConverter.GetBytes(peOffset);
            Array.Copy(offBytes, 0, data, 60, 4);
            data[peOffset] = (byte)'P';
            data[peOffset + 1] = (byte)'E';
            data[peOffset + 2] = 0;
            data[peOffset + 3] = 0;
            byte[] machBytes = BitConverter.GetBytes(machine);
            Array.Copy(machBytes, 0, data, peOffset + 4, 2);
            return data;
        }

        private static void TestAppUpdaterReleaseParsing()
        {
            string bothJson = "{\"tag_name\":\"v1.6.0\",\"html_url\":\"https://github.com/NoOnesZ/RoMulti-RobloxInstance/releases/tag/v1.6.0\",\"body\":\"Bug fixes and speed boost\",\"assets\":[{\"name\":\"RoMulti-1.6.0-x64.zip\",\"browser_download_url\":\"https://github.com/NoOnesZ/RoMulti-RobloxInstance/releases/download/v1.6.0/RoMulti-1.6.0-x64.zip\"},{\"name\":\"RoMulti-1.6.0-x64.exe\",\"browser_download_url\":\"https://github.com/NoOnesZ/RoMulti-RobloxInstance/releases/download/v1.6.0/RoMulti-1.6.0-x64.exe\"}]}";
            var r1 = AppUpdater.ParseReleaseJson(bothJson, "1.5.0");
            Assert(r1.Error == null && r1.IsUpdateAvailable && r1.LatestVersion == "1.6.0" &&
                !r1.AssetIsZip && r1.DownloadUrl.EndsWith(".exe") &&
                r1.ReleaseNotes.Contains("speed boost"),
                "Expected .exe asset preferred when both .exe and .zip exist");

            string zipOnlyJson = "{\"tag_name\":\"v1.6.0\",\"html_url\":\"https://github.com/NoOnesZ/RoMulti-RobloxInstance/releases/tag/v1.6.0\",\"body\":\"\",\"assets\":[{\"name\":\"RoMulti-1.6.0-x64.zip\",\"browser_download_url\":\"https://github.com/NoOnesZ/RoMulti-RobloxInstance/releases/download/v1.6.0/RoMulti-1.6.0-x64.zip\"}]}";
            var r2 = AppUpdater.ParseReleaseJson(zipOnlyJson, "1.5.0");
            Assert(r2.Error == null && r2.IsUpdateAvailable && r2.AssetIsZip && r2.DownloadUrl.EndsWith(".zip"),
                "Expected fallback to .zip asset when no .exe is attached");

            var rSame = AppUpdater.ParseReleaseJson(bothJson, "1.6.0");
            Assert(rSame.Error == null && !rSame.IsUpdateAvailable,
                "Expected no update when already on 1.6.0");

            string sameNoAssetJson = "{\"tag_name\":\"v1.5.0\",\"assets\":[]}";
            var rSameNoAsset = AppUpdater.ParseReleaseJson(sameNoAssetJson, "1.5.0");
            Assert(rSameNoAsset.Error == null && !rSameNoAsset.IsUpdateAvailable,
                "Expected up-to-date release with no assets not to report Error");

            string badHostJson = "{\"tag_name\":\"v1.6.0\",\"assets\":[{\"name\":\"RoMulti-1.6.0-x64.exe\",\"browser_download_url\":\"https://evil.example/RoMulti.exe\"}]}";
            var rBad = AppUpdater.ParseReleaseJson(badHostJson, "1.5.0");
            Assert(!string.IsNullOrEmpty(rBad.Error), "Expected untrusted asset host to fail");
        }

        private static void TestAppUpdaterPeValidationAndZipExtract()
        {
            string badFile = Path.Combine(_workRoot, "not-pe.exe");
            File.WriteAllBytes(badFile, new byte[80000]);
            string err;
            Assert(!AppUpdater.ValidateExecutableFile(badFile, out err), "Expected missing MZ header rejected");

            string mzOnlyFile = Path.Combine(_workRoot, "mz-only.exe");
            byte[] mzOnly = new byte[80000];
            mzOnly[0] = (byte)'M';
            mzOnly[1] = (byte)'Z';
            File.WriteAllBytes(mzOnlyFile, mzOnly);
            Assert(!AppUpdater.ValidateExecutableFile(mzOnlyFile, out err), "Expected MZ-only file without PE signature rejected");

            string x86File = Path.Combine(_workRoot, "x86-pe.exe");
            File.WriteAllBytes(x86File, MakeFakePeBytes(80000, 0x33, machine: 0x014C));
            Assert(!AppUpdater.ValidateExecutableFile(x86File, out err), "Expected x86 PE rejected on x64 host");

            string tinyFile = Path.Combine(_workRoot, "tiny-pe.exe");
            File.WriteAllBytes(tinyFile, MakeFakePeBytes(1024, 1));
            Assert(!AppUpdater.ValidateExecutableFile(tinyFile, out err), "Expected tiny PE (<64KB) rejected");

            byte[] validPe = MakeFakePeBytes(90000, 0x42);
            string goodZip = CreateZip("romulti-rel", new Dictionary<string, byte[]>
            {
                { "RoMulti/RoMulti.exe", validPe },
                { "RoMulti/README.md", Encoding.UTF8.GetBytes("hi") }
            });
            string extractedExe = Path.Combine(_workRoot, "extracted-" + Guid.NewGuid().ToString("N") + ".exe");
            Assert(AppUpdater.ExtractExeFromReleaseZip(goodZip, extractedExe, out err) && err == null,
                "Expected valid RoMulti.exe extracted from zip: " + err);
            Assert(AppUpdater.ValidateExecutableFile(extractedExe, out err),
                "Expected extracted exe to pass PE validation: " + err);
        }

        private static void TestAppUpdaterAtomicSwapAndCleanupOld()
        {
            string dir = Path.Combine(_workRoot, "swap-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string currentExe = Path.Combine(dir, "RoMulti.exe");
            string stagedExe = Path.Combine(dir, "RoMulti.exe.new");
            File.WriteAllBytes(currentExe, MakeFakePeBytes(90000, 0x11));
            File.WriteAllBytes(stagedExe, MakeFakePeBytes(90000, 0x22));

            string oldExe;
            string err;
            Assert(AppUpdater.ApplyStagedExeSwap(currentExe, stagedExe, out oldExe, out err) && err == null,
                "Expected atomic swap to succeed: " + err);
            Assert(File.Exists(currentExe) && File.ReadAllBytes(currentExe)[2] == 0x22,
                "Expected currentExe to contain new binary bytes");
            Assert(File.Exists(oldExe) && File.ReadAllBytes(oldExe)[2] == 0x11,
                "Expected oldExe backup to contain previous binary bytes");

            AppUpdater.RollbackSwap(currentExe, oldExe);
            Assert(File.Exists(currentExe) && File.ReadAllBytes(currentExe)[2] == 0x11 && !File.Exists(oldExe),
                "Expected RollbackSwap to restore previous binary cleanly");

            File.WriteAllBytes(stagedExe, MakeFakePeBytes(90000, 0x33));
            Assert(AppUpdater.ApplyStagedExeSwap(currentExe, stagedExe, out oldExe, out err), "Expected second swap");
            AppUpdater.CleanupOldExecutable(currentExe);
            Assert(!File.Exists(oldExe), "Expected CleanupOldExecutable to delete .old file");
        }

        private static void TestExtensionManagerHardening()
        {
            string extRoot = Path.Combine(_workRoot, "mgr-hard-" + Guid.NewGuid().ToString("N"));
            string zip1 = CompileTestAddonZip("hard-addon", "1.0.0", "HardAddon.dll", "HardNs.HardExt",
                BuildGoodAddonSource("HardNs", "HardExt", "hard-addon", "1.0.0", "state.txt"));
            string zip2 = CompileTestAddonZip("hard-addon", "1.1.0", "HardAddon.dll", "HardNs.HardExt",
                BuildGoodAddonSource("HardNs", "HardExt", "hard-addon", "1.1.0", "state.txt"));

            int marshaledDisposes = 0;
            using (var mgr = new ExtensionManager(extRoot, (rec, dataDir) => new FakeHost { ExtensionDataDir = dataDir }, (l, m) => { },
                action => { marshaledDisposes++; action(); }))
            {
                string err;
                using (var s1 = ExtensionInstaller.StageZipFile(zip1, "v1.zip", null, out err))
                    mgr.InstallOrUpdate(s1, out err);
                using (var s2 = ExtensionInstaller.StageZipFile(zip2, "v2.zip", null, out err))
                {
                    var e2 = mgr.InstallOrUpdate(s2, out err);
                    Assert(e2.Status == ExtensionRuntimeStatus.PendingRestart && mgr.HasAnyPendingRestart,
                        "Expected PendingRestart when enabled");
                }

                // Disabling a PendingRestart extension should show Disabled & clear banner
                Assert(mgr.SetEnabled("hard-addon", false, out err), "Expected disable to succeed");
                var disabled = mgr.Find("hard-addon");
                Assert(disabled.Status == ExtensionRuntimeStatus.Disabled && !mgr.HasAnyPendingRestart,
                    "Expected disabled PendingRestart extension to show Disabled and hide restart banner");

                // AssemblyResolve must reject traversal names and skip disabled extensions
                Assert(mgr.ResolveAssemblyForTest("..\\evil") == null, "Expected traversal assembly name rejected");
                Assert(mgr.ResolveAssemblyForTest("HardAddon") == null, "Expected disabled extension assembly not resolved");

                // Failed uninstall due to locked file must NOT leave extension in Active state
                string lockPath = Path.Combine(extRoot, "hard-addon", "data", "locked.tmp");
                Directory.CreateDirectory(Path.GetDirectoryName(lockPath));
                using (var lockStream = new FileStream(lockPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                {
                    Assert(!mgr.Uninstall("hard-addon", out err), "Expected uninstall to fail while file locked");
                    var afterFail = mgr.Find("hard-addon");
                    Assert(afterFail != null && afterFail.Status == ExtensionRuntimeStatus.Error && afterFail.Instance == null,
                        "Expected failed uninstall to transition extension to Error, not Active");
                }
                Assert(mgr.Uninstall("hard-addon", out err), "Expected uninstall to succeed once unlocked");

                // Background fault on AntiAfkInstanceFocused must marshal Dispose to UI delegate
                string bgFaultSrc = @"
using System;
using System.Windows;
using RoMulti.Extensions;
namespace BgFaultNs {
    public sealed class BgFaultExt : IRoMultiExtension {
        public string Id { get { return ""bg-fault""; } }
        public string DisplayName { get { return ""BgFault""; } }
        public string Version { get { return ""1.0.0""; } }
        public bool HasActiveBackgroundWork { get { return false; } }
        public void Initialize(IRoMultiHost host) { host.AntiAfkInstanceFocused += (p, c) => { throw new InvalidOperationException(""bg""); }; }
        public UIElement CreateView() { return null; }
        public void OnActiveChanged(bool s) { }
        public void Dispose() { }
    }
}";
                string bgZip = CompileTestAddonZip("bg-fault", "1.0.0", "BgFault.dll", "BgFaultNs.BgFaultExt", bgFaultSrc);
                using (var sb = ExtensionInstaller.StageZipFile(bgZip, "bg.zip", null, out err))
                    mgr.InstallOrUpdate(sb, out err);
                mgr.NotifyAntiAfkInstanceFocused(1, () => true);
                Assert(marshaledDisposes == 1, "Expected background fault Dispose to marshal via marshalToUi");
            }
        }

        private static DesktopCard BackgroundCard()
        {
            return new DesktopCard { Id = DesktopCardStore.NewId(), Name = "Background", IsBackground = true, ExtensionIds = new List<string> { "fisch-macro" } };
        }

        private static void TestCardStore()
        {
            string root = Path.Combine(_workRoot, "cards-" + Guid.NewGuid().ToString("N"));
            string problem;
            Assert(DesktopCardStore.Load(root, out problem).Count == 0 && problem == null, "Expected no card and no problem on a new PC");

            var card = BackgroundCard();
            card.Name = "Akun utama \u00e9 \"x\"";
            card.PoppedOut = true; card.KeepAwake = true; card.FirstStepsClosed = true;
            Assert(DesktopCardStore.Save(root, new[] { card }), "Expected save to succeed");
            Assert(DesktopCardStore.Save(root, new[] { card }), "Expected a second save to replace the file");
            var back = DesktopCardStore.Load(root, out problem);
            Assert(problem == null && back.Count == 1, "Expected one card back");
            Assert(back[0].Id == card.Id && back[0].Name == card.Name && back[0].IsBackground && back[0].PoppedOut &&
                back[0].KeepAwake && back[0].FirstStepsClosed && back[0].ExtensionIds.Single() == "fisch-macro",
                "Expected every field back");

            string file = Path.Combine(root, "cards.json");
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Delete))
                Assert(DesktopCardStore.Load(root, out problem).Count == 0 && problem != null, "Expected a problem while another program holds the file");
            Assert(!DesktopCardStore.Save(root, new[] { BackgroundCard() }), "Expected no save over cards that were never read");
            Assert(DesktopCardStore.Load(root, out problem).Count == 1 && problem == null, "Expected the old card to be still there");
            Assert(DesktopCardStore.Save(root, new[] { card }), "Expected saving to work again after a good read");

            foreach (string damaged in new[] { "[{\"Id\":", "null", "[null]", "[{\"Id\":\"..\\\\..\\\\evil\",\"Name\":\"x\"}]" })
            {
                foreach (string old in Directory.GetFiles(root, "cards.json.invalid-*")) File.Delete(old);
                File.WriteAllText(file, damaged);
                Assert(DesktopCardStore.Load(root, out problem).Count == 0 && !string.IsNullOrEmpty(problem), "Expected a problem for " + damaged);
                Assert(Directory.GetFiles(root, "cards.json.invalid-*").Length == 1 && !File.Exists(file), "Expected the damaged file to be kept aside");
            }

            string id = DesktopCardStore.NewId();
            Assert(id.Length == 32 && DesktopCardStore.IsValidId(id), "Expected a 32 character id");
            Assert(DesktopCardStore.DataDir(root, id, "fisch-macro").StartsWith(root + "\\"), "Expected the data inside the card folder");
            foreach (var bad in new[] { new[] { "..", "fisch-macro" }, new[] { id, "..\\x" }, new[] { null, "fisch-macro" }, new[] { id.Substring(1), "fisch-macro" } })
            {
                bool refused = false;
                try { DesktopCardStore.DataDir(root, bad[0], bad[1]); }
                catch (ArgumentException) { refused = true; }
                Assert(refused, "Expected an invalid id to be refused");
            }
            Assert(ExtensionPolicy.TakesMouse("fisch-macro") && ExtensionPolicy.TakesMouse("FISCH-macro") && !ExtensionPolicy.TakesMouse("clover-event-watcher") && !ExtensionPolicy.TakesMouse(null),
                "Expected only Fisch Macro to take the mouse");
        }

        private static void TestCardSettingsCopy()
        {
            string root = Path.Combine(_workRoot, "card-data-" + Guid.NewGuid().ToString("N"));
            string extRoot = Path.Combine(_workRoot, "card-ext-" + Guid.NewGuid().ToString("N"));
            string general = Path.Combine(extRoot, "fisch-macro", "data");
            Directory.CreateDirectory(Path.Combine(general, "rods"));
            string config = Path.Combine(general, "fischmacro-config.json");
            File.WriteAllText(config, "{\"FishArea\":{\"X\":571,\"Y\":902},\"ShakeArea\":{\"X\":1},\"SelectedRodName\":\"Rod of the Depths\",\"Kp\":0.95,\"CustomRods\":[{\"Name\":\"a<b\"}]}", new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(general, "rods", "mine.txt"), "rod");
            byte[] before = File.ReadAllBytes(config);

            var card = BackgroundCard();
            Assert(DesktopCardStore.CopySettingsOnce(extRoot, root, card, "fisch-macro") == null, "Expected the copy to succeed");
            string target = DesktopCardStore.DataDir(root, card.Id, "fisch-macro");
            string copied = File.ReadAllText(Path.Combine(target, "fischmacro-config.json"));
            Assert(!copied.Contains("FishArea") && !copied.Contains("ShakeArea"), "Expected screen positions to be left out");
            Assert(copied.Contains("Rod of the Depths") && copied.Contains("0.95") && copied.Contains("CustomRods"), "Expected the other settings to be kept: " + copied);
            Assert(File.ReadAllText(Path.Combine(target, "rods", "mine.txt")) == "rod", "Expected sub folders to be copied");
            Assert(before.SequenceEqual(File.ReadAllBytes(config)), "Expected the general settings to stay untouched");

            File.WriteAllText(Path.Combine(target, "fischmacro-config.json"), "{\"FishArea\":{\"X\":7}}");
            Assert(DesktopCardStore.CopySettingsOnce(extRoot, root, card, "fisch-macro") == null, "Expected the second call to succeed");
            Assert(File.ReadAllText(Path.Combine(target, "fischmacro-config.json")).Contains("7"), "Expected settings made on the card to stay");

            // An interrupted copy is started again.
            var second = BackgroundCard();
            string target2 = DesktopCardStore.DataDir(root, second.Id, "fisch-macro");
            Directory.CreateDirectory(target2 + ".copying");
            File.WriteAllText(Path.Combine(target2 + ".copying", "half.txt"), "half");
            Assert(DesktopCardStore.CopySettingsOnce(extRoot, root, second, "fisch-macro") == null, "Expected the interrupted copy to be repeated");
            Assert(File.Exists(Path.Combine(target2, "fischmacro-config.json")) && !File.Exists(Path.Combine(target2, "half.txt")) && !Directory.Exists(target2 + ".copying"),
                "Expected a complete copy without leftovers");

            // A normal card keeps the positions; an extension without settings gets an empty folder.
            var normal = BackgroundCard();
            normal.IsBackground = false;
            DesktopCardStore.CopySettingsOnce(extRoot, root, normal, "fisch-macro");
            Assert(File.ReadAllText(Path.Combine(DesktopCardStore.DataDir(root, normal.Id, "fisch-macro"), "fischmacro-config.json")).Contains("FishArea"), "Expected a normal card to keep positions");
            Assert(DesktopCardStore.CopySettingsOnce(extRoot, root, normal, "clover-event-watcher") == null &&
                Directory.Exists(DesktopCardStore.DataDir(root, normal.Id, "clover-event-watcher")), "Expected an empty folder without general settings");

            using (new FileStream(config, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var third = BackgroundCard();
                Assert(DesktopCardStore.CopySettingsOnce(extRoot, root, third, "fisch-macro") != null &&
                    !Directory.Exists(DesktopCardStore.DataDir(root, third.Id, "fisch-macro")), "Expected an error and no half copy while the file is locked");
            }

            Assert(DesktopCardStore.DeleteCard(root, card.Id) == null && !Directory.Exists(Path.GetDirectoryName(target)), "Expected the card's data to be removed");
            Assert(Directory.Exists(target2) && File.Exists(config), "Expected other cards and the general settings to stay");
            Assert(DesktopCardStore.DeleteExtensionData(root, second.Id, "fisch-macro") == null && !Directory.Exists(target2), "Expected the data of one extension to be removed");
        }

        private static void TestReadOnlyManager()
        {
            string extRoot = Path.Combine(_workRoot, "mgr-ro-" + Guid.NewGuid().ToString("N"));
            string cardData = Path.Combine(_workRoot, "ro-data-" + Guid.NewGuid().ToString("N"));
            string err;
            foreach (string id in new[] { "ro-one", "ro-two" })
            {
                string ns = id.Replace("-", "");
                string zip = CompileTestAddonZip(id, "1.0.0", ns + ".dll", ns + ".Ext", BuildGoodAddonSource(ns, "Ext", id, "1.0.0", "state.txt"));
                using (var staged = ExtensionInstaller.StageZipFile(zip, "x.zip", null, out err))
                    ExtensionInstaller.CommitStagedPackage(extRoot, staged, true, out err);
            }
            string registry = Path.Combine(extRoot, "installed.json");
            byte[] before = File.ReadAllBytes(registry);

            var options = new ExtensionManagerOptions
            {
                ReadOnly = true,
                DataDirFor = id => Path.Combine(cardData, id),
                EnabledFor = id => id == "ro-one"
            };
            using (var mgr = new ExtensionManager(extRoot, (rec, dataDir) => new FakeHost { ExtensionDataDir = dataDir }, (l, m) => { }, null, options))
            {
                mgr.LoadInstalledRegistry();
                mgr.InitializeAllEnabled();
                Assert(mgr.Find("ro-one").Status == ExtensionRuntimeStatus.Active && mgr.Find("ro-two").Status == ExtensionRuntimeStatus.Disabled,
                    "Expected only the card's extension to run, although all are enabled in general");
                Assert(File.Exists(Path.Combine(cardData, "ro-one", "state.txt")) && !File.Exists(Path.Combine(extRoot, "ro-one", "data", "state.txt")),
                    "Expected the extension to use the card's folder");
                Assert(mgr.SetEnabled("ro-two", true, out err) && mgr.Find("ro-two").Status == ExtensionRuntimeStatus.Active, "Expected a tick to start the extension: " + err);
                Assert(mgr.SetEnabled("ro-one", false, out err) && mgr.Find("ro-one").Status == ExtensionRuntimeStatus.Disabled, "Expected an untick to stop the extension");
                Assert(!mgr.Uninstall("ro-one", out err) && err != null && Directory.Exists(Path.Combine(extRoot, "ro-one")), "Expected uninstall to be refused");
                using (var staged = ExtensionInstaller.StageZipFile(CompileTestAddonZip("ro-new", "1.0.0", "RoNew.dll", "RoNew.Ext",
                    BuildGoodAddonSource("RoNew", "Ext", "ro-new", "1.0.0", "state.txt")), "n.zip", null, out err))
                    Assert(mgr.InstallOrUpdate(staged, out err) == null && err != null && !Directory.Exists(Path.Combine(extRoot, "ro-new")), "Expected install to be refused");
            }
            Assert(before.SequenceEqual(File.ReadAllBytes(registry)), "Expected installed.json to be byte-identical");
        }

        private static void TestRunningOnCard()
        {
            string extRoot = Path.Combine(_workRoot, "mgr-card-" + Guid.NewGuid().ToString("N"));
            string zip = CompileTestAddonZip("one-place", "1.0.0", "OnePlace.dll", "OnePlace.Ext", BuildGoodAddonSource("OnePlace", "Ext", "one-place", "1.0.0", "state.txt"));
            string zip2 = CompileTestAddonZip("one-place", "1.1.0", "OnePlace.dll", "OnePlace.Ext", BuildGoodAddonSource("OnePlace", "Ext", "one-place", "1.1.0", "state.txt"));
            using (var mgr = new ExtensionManager(extRoot, (rec, dataDir) => new FakeHost { ExtensionDataDir = dataDir }, (l, m) => { }))
            {
                string err;
                using (var staged = ExtensionInstaller.StageZipFile(zip, "a.zip", null, out err)) mgr.InstallOrUpdate(staged, out err);
                string marker = Path.Combine(extRoot, "one-place", "data", "state.txt");

                mgr.SetRunningOnCard("one-place", "Background");
                var entry = mgr.Find("one-place");
                Assert(entry.Status == ExtensionRuntimeStatus.RunningOnCard && entry.CardName == "Background" && entry.Instance == null, "Expected the general copy to stop");
                Assert(File.ReadAllText(marker).EndsWith("|disposed"), "Expected the general copy to be disposed");
                Assert(entry.Record.Enabled && ExtensionInstaller.LoadRegistry(extRoot).Single().Enabled, "Expected the user's own On setting to stay");
                mgr.InitializeAllEnabled();
                Assert(entry.Instance == null, "Expected it not to start again by itself");
                Assert(mgr.SetEnabled("one-place", true, out err) && entry.Instance == null && entry.Status == ExtensionRuntimeStatus.RunningOnCard, "Expected On not to start a second copy");
                mgr.LoadInstalledRegistry();
                mgr.InitializeAllEnabled();
                Assert(mgr.Find("one-place").Status == ExtensionRuntimeStatus.RunningOnCard, "Expected a reload to keep it on the card");

                mgr.SetRunningOnCard("one-place", null);
                Assert(mgr.Find("one-place").Status == ExtensionRuntimeStatus.Active, "Expected the general copy to come back");
                mgr.SetRunningOnCard("one-place", "Background");
                Assert(mgr.SetEnabled("one-place", false, out err), "Expected Off to work while it is on the card");
                mgr.SetRunningOnCard("one-place", null);
                Assert(mgr.Find("one-place").Status == ExtensionRuntimeStatus.Disabled, "Expected Off to be respected afterwards");
                mgr.SetEnabled("one-place", true, out err);
                mgr.SetRunningOnCard("one-place", "Background");
                using (var staged = ExtensionInstaller.StageZipFile(zip2, "b.zip", null, out err)) mgr.InstallOrUpdate(staged, out err);
                Assert(mgr.Find("one-place").Status == ExtensionRuntimeStatus.RunningOnCard && mgr.HasAnyPendingRestart, "Expected an update to wait for a restart and not to start a copy");
                mgr.SetRunningOnCard("one-place", null);
                Assert(mgr.Find("one-place").Status == ExtensionRuntimeStatus.PendingRestart, "Expected the update to need a restart afterwards");
            }
        }
    }
}
