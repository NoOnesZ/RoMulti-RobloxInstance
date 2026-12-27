using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using RoMulti.Extensions;

namespace RoMulti
{
    public sealed class StagedExtensionPackage : IDisposable
    {
        public ExtensionManifest Manifest { get; set; }
        public string StagingDir { get; set; }
        public string ContentDir { get; set; }
        public string SourceLabel { get; set; }
        public string SourceUrl { get; set; }

        public void Dispose()
        {
            if (string.IsNullOrEmpty(StagingDir)) return;
            try
            {
                if (Directory.Exists(StagingDir))
                    Directory.Delete(StagingDir, true);
            }
            catch { }
            StagingDir = null;
        }
    }

    public sealed class GitHubTarget
    {
        public string Owner { get; set; }
        public string Repo { get; set; }
        public string Tag { get; set; }
        public string DirectZipUrl { get; set; }

        public string CanonicalRepoUrl
        {
            get
            {
                if (string.IsNullOrEmpty(Owner) || string.IsNullOrEmpty(Repo)) return null;
                return "https://github.com/" + Owner + "/" + Repo;
            }
        }
    }

    public sealed class ReleaseCheckResult
    {
        public string LatestVersion { get; set; }
        public string DownloadUrl { get; set; }
        public bool IsNewer { get; set; }
        public string Error { get; set; }
    }

    public static class ExtensionInstaller
    {
        public const long MaxUncompressedBytes = 25L * 1024L * 1024L;
        public const int MaxArchiveEntries = 200;

        private static readonly Regex ValidIdRegex = new Regex("^[a-z0-9][a-z0-9\\-]{1,47}$", RegexOptions.Compiled);
        private static readonly Regex ValidSlugRegex = new Regex("^[A-Za-z0-9_\\.\\-]{1,100}$", RegexOptions.Compiled);
        private static readonly string[] AllowedHosts = new[]
        {
            "github.com",
            "api.github.com",
            "objects.githubusercontent.com",
            "release-assets.githubusercontent.com"
        };

        public static string GetDefaultExtensionsRoot()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RoMulti",
                "Extensions");
        }

        internal static bool IsValidExtensionId(string id)
        {
            return !string.IsNullOrWhiteSpace(id) && ValidIdRegex.IsMatch(id);
        }

        internal static bool IsValidEntryAssemblyName(string asmName)
        {
            if (string.IsNullOrWhiteSpace(asmName)) return false;
            string asm = asmName.Trim();
            return !Path.IsPathRooted(asm) &&
                asm.IndexOf("..", StringComparison.Ordinal) < 0 &&
                asm.IndexOf('/') < 0 &&
                asm.IndexOf('\\') < 0 &&
                asm.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        }

        public static string ValidateManifest(ExtensionManifest manifest)
        {
            if (manifest == null) return "Manifest is missing or unreadable.";
            if (!IsValidExtensionId(manifest.Id))
                return "Invalid extension id. Must be 2-48 lowercase letters, digits, or hyphens.";
            if (string.IsNullOrWhiteSpace(manifest.Name))
                return "Manifest is missing 'name'.";
            if (string.IsNullOrWhiteSpace(manifest.Version))
                return "Manifest is missing 'version'.";
            if (manifest.ApiVersion != ExtensionApi.CurrentApiVersion)
                return string.Format("Incompatible extension API version {0} (RoMulti requires {1}).",
                    manifest.ApiVersion, ExtensionApi.CurrentApiVersion);
            if (string.IsNullOrWhiteSpace(manifest.EntryAssembly))
                return "Manifest is missing 'entryAssembly'.";
            if (string.IsNullOrWhiteSpace(manifest.EntryType))
                return "Manifest is missing 'entryType'.";

            if (!IsValidEntryAssemblyName(manifest.EntryAssembly))
            {
                return "Invalid 'entryAssembly': must be a single relative .dll filename.";
            }

            if (!string.IsNullOrWhiteSpace(manifest.RepoUrl))
            {
                GitHubTarget ignored;
                string repoErr;
                if (!TryParseGitHubTarget(manifest.RepoUrl, out ignored, out repoErr))
                    return "Invalid 'repoUrl' in manifest: " + repoErr;
            }

            return null;
        }

        public static bool IsAllowedDownloadUri(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri) return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
            if (!uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo)) return false;
            string host = uri.Host ?? "";
            foreach (string allowed in AllowedHosts)
            {
                if (string.Equals(host, allowed, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool IsValidSlug(string value)
        {
            return !string.IsNullOrEmpty(value) &&
                value != "." &&
                value != ".." &&
                ValidSlugRegex.IsMatch(value);
        }

        public static bool TryParseGitHubTarget(string input, out GitHubTarget target, out string error)
        {
            target = null;
            error = null;
            if (string.IsNullOrWhiteSpace(input))
            {
                error = "Enter a GitHub repository or release URL.";
                return false;
            }

            string trimmed = input.Trim();
            if (trimmed.IndexOf("://", StringComparison.Ordinal) < 0)
            {
                string[] parts = trimmed.Trim('/').Split('/');
                if (parts.Length == 2 && IsValidSlug(parts[0]) && IsValidSlug(parts[1]))
                {
                    target = new GitHubTarget { Owner = parts[0], Repo = StripGitSuffix(parts[1]) };
                    return true;
                }
                error = "Use a valid HTTPS GitHub URL or owner/repo shorthand.";
                return false;
            }

            Uri uri;
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out uri))
            {
                error = "Invalid URL format.";
                return false;
            }
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                error = "Only HTTPS GitHub URLs are supported.";
                return false;
            }
            if (!uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo))
            {
                error = "GitHub URLs must not specify custom ports or credentials.";
                return false;
            }
            if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            {
                error = "Only github.com repository or release links are supported.";
                return false;
            }

            string[] segs = uri.AbsolutePath.Trim('/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length < 2 || !IsValidSlug(segs[0]) || !IsValidSlug(segs[1]))
            {
                error = "GitHub URL must include owner and repository name.";
                return false;
            }

            string owner = segs[0];
            string repo = StripGitSuffix(segs[1]);

            if (segs.Length >= 4 &&
                string.Equals(segs[2], "releases", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(segs[3], "download", StringComparison.OrdinalIgnoreCase))
            {
                if (segs.Length < 6 || !segs[segs.Length - 1].EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    error = "GitHub release download URL must include both a release tag and a .zip filename.";
                    return false;
                }
                string tag = string.Join("/", segs.Skip(4).Take(segs.Length - 5).Select(Uri.UnescapeDataString));
                target = new GitHubTarget
                {
                    Owner = owner,
                    Repo = repo,
                    Tag = tag,
                    DirectZipUrl = uri.AbsoluteUri
                };
                return true;
            }

            if (segs.Length >= 4 &&
                string.Equals(segs[2], "releases", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(segs[3], "tag", StringComparison.OrdinalIgnoreCase))
            {
                if (segs.Length < 5)
                {
                    error = "GitHub release tag URL is missing a tag name.";
                    return false;
                }
                string tag = string.Join("/", segs.Skip(4).Select(Uri.UnescapeDataString));
                target = new GitHubTarget
                {
                    Owner = owner,
                    Repo = repo,
                    Tag = tag
                };
                return true;
            }

            target = new GitHubTarget { Owner = owner, Repo = repo };
            return true;
        }

        private static string StripGitSuffix(string repo)
        {
            if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase) && repo.Length > 4)
                return repo.Substring(0, repo.Length - 4);
            return repo;
        }

        public static string SelectReleaseZipAsset(string releaseJson, out string tagName, out string assetUrl)
        {
            tagName = null;
            assetUrl = null;
            if (string.IsNullOrWhiteSpace(releaseJson))
                return "Empty GitHub release response.";

            Dictionary<string, object> root;
            try
            {
                var ser = new JavaScriptSerializer();
                root = ser.DeserializeObject(releaseJson) as Dictionary<string, object>;
            }
            catch (Exception ex)
            {
                return "Invalid GitHub release JSON: " + ex.Message;
            }
            if (root == null) return "Invalid GitHub release JSON.";

            object tagObj;
            if (root.TryGetValue("tag_name", out tagObj) && tagObj != null)
                tagName = tagObj.ToString().Trim();

            object assetsObj;
            var assets = root.TryGetValue("assets", out assetsObj) ? assetsObj as object[] : null;
            if (assets == null || assets.Length == 0)
                return "This GitHub release has no attached .zip extension asset.";

            string preferredUrl = null;
            string fallbackUrl = null;
            foreach (object item in assets)
            {
                var asset = item as Dictionary<string, object>;
                if (asset == null) continue;
                object nameObj, urlObj;
                if (!asset.TryGetValue("name", out nameObj) || !asset.TryGetValue("browser_download_url", out urlObj))
                    continue;
                string name = nameObj == null ? "" : nameObj.ToString().Trim();
                string url = urlObj == null ? "" : urlObj.ToString().Trim();
                if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                Uri parsed;
                if (!Uri.TryCreate(url, UriKind.Absolute, out parsed) || !IsAllowedDownloadUri(parsed))
                    continue;

                if (fallbackUrl == null) fallbackUrl = url;
                if (preferredUrl == null &&
                    (name.IndexOf("extension", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     name.IndexOf("addon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     name.IndexOf("romulti", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    preferredUrl = url;
                }
            }

            assetUrl = preferredUrl ?? fallbackUrl;
            if (string.IsNullOrEmpty(assetUrl))
                return "No valid HTTPS .zip asset was found in this GitHub release.";
            return null;
        }

        // A repository can also release other things, such as an Android app, so GitHub's "latest" may have no extension.
        public static string SelectNewestZipRelease(string releasesJson, out string version, out string assetUrl)
        {
            version = null;
            assetUrl = null;
            var ser = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 };
            object[] releases;
            try { releases = ser.DeserializeObject(releasesJson) as object[]; }
            catch (Exception ex) { return "Invalid GitHub release JSON: " + ex.Message; }
            if (releases == null) return "Invalid GitHub release JSON.";

            foreach (object item in releases)
            {
                var release = item as Dictionary<string, object>;
                if (release == null || ReadJsonString(release, "draft") == "True" || ReadJsonString(release, "prerelease") == "True") continue;
                string tag, url;
                if (SelectReleaseZipAsset(ser.Serialize(release), out tag, out url) != null) continue;
                // The zip can be older than its release, for example when only the Android app is new.
                var inName = Regex.Matches(url.Substring(url.LastIndexOf('/') + 1), @"\d+(\.\d+)+");
                string found = inName.Count > 0 ? inName[inName.Count - 1].Value : tag;
                if (assetUrl != null && !IsVersionNewer(found, version)) continue;
                version = found;
                assetUrl = url;
            }
            return assetUrl == null ? "No GitHub release of this repository has a .zip extension." : null;
        }

        public static bool IsVersionNewer(string candidateVersion, string currentVersion)
        {
            int[] cand = ParseVersionParts(candidateVersion);
            int[] curr = ParseVersionParts(currentVersion);
            int max = Math.Max(cand.Length, curr.Length);
            for (int i = 0; i < max; i++)
            {
                int a = i < cand.Length ? cand[i] : 0;
                int b = i < curr.Length ? curr[i] : 0;
                if (a != b) return a > b;
            }
            return false;
        }

        private static int[] ParseVersionParts(string version)
        {
            if (string.IsNullOrWhiteSpace(version)) return new[] { 0 };
            string clean = version.Trim();
            if (clean.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                clean = clean.Substring(1);
            int dash = clean.IndexOf('-');
            if (dash >= 0) clean = clean.Substring(0, dash);
            string[] parts = clean.Split('.');
            var nums = new List<int>();
            foreach (string p in parts)
            {
                int n;
                nums.Add(int.TryParse(p, out n) ? n : 0);
            }
            return nums.Count > 0 ? nums.ToArray() : new[] { 0 };
        }

        public static StagedExtensionPackage StageZipFile(string zipPath, string sourceLabel, string sourceUrl, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            {
                error = "Extension archive file was not found.";
                return null;
            }

            string stagingRoot = Path.Combine(Path.GetTempPath(), "RoMulti-ExtStage-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingRoot);
            string stagingFull = Path.GetFullPath(stagingRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

            try
            {
                int entryCount = 0;
                long totalBytes = 0;
                byte[] buffer = new byte[81920];

                using (var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var archive = new ZipArchive(fs, ZipArchiveMode.Read))
                {
                    foreach (var entry in archive.Entries)
                    {
                        entryCount++;
                        if (entryCount > MaxArchiveEntries)
                        {
                            error = "Archive exceeds maximum allowed file count (" + MaxArchiveEntries + ").";
                            return CleanupFailedStage(stagingRoot);
                        }

                        string entryName = (entry.FullName ?? "").Replace('/', Path.DirectorySeparatorChar);
                        if (string.IsNullOrWhiteSpace(entryName)) continue;
                        if (Path.IsPathRooted(entryName))
                        {
                            error = "Archive contains an unsafe rooted path: " + entry.FullName;
                            return CleanupFailedStage(stagingRoot);
                        }

                        string targetPath = Path.GetFullPath(Path.Combine(stagingRoot, entryName));
                        if (!targetPath.StartsWith(stagingFull, StringComparison.OrdinalIgnoreCase))
                        {
                            error = "Archive contains an unsafe path traversal entry: " + entry.FullName;
                            return CleanupFailedStage(stagingRoot);
                        }

                        if (entryName.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                        {
                            Directory.CreateDirectory(targetPath);
                            continue;
                        }

                        string parentDir = Path.GetDirectoryName(targetPath);
                        if (!string.IsNullOrEmpty(parentDir))
                            Directory.CreateDirectory(parentDir);

                        using (var src = entry.Open())
                        using (var dst = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            int read;
                            while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                totalBytes += read;
                                if (totalBytes > MaxUncompressedBytes)
                                {
                                    error = "Archive exceeds maximum uncompressed size (25 MB).";
                                    return CleanupFailedStage(stagingRoot);
                                }
                                dst.Write(buffer, 0, read);
                            }
                        }
                    }
                }

                string contentDir = ResolvePackageContentDir(stagingRoot);
                string manifestPath = Path.Combine(contentDir, "manifest.json");
                if (!File.Exists(manifestPath))
                {
                    error = "Archive is missing manifest.json.";
                    return CleanupFailedStage(stagingRoot);
                }

                ExtensionManifest manifest = ParseManifestJson(File.ReadAllText(manifestPath, Encoding.UTF8));
                string manifestErr = ValidateManifest(manifest);
                if (manifestErr != null)
                {
                    error = manifestErr;
                    return CleanupFailedStage(stagingRoot);
                }

                string entryDllPath = Path.Combine(contentDir, manifest.EntryAssembly.Trim());
                if (!File.Exists(entryDllPath))
                {
                    error = "Archive is missing entry assembly: " + manifest.EntryAssembly;
                    return CleanupFailedStage(stagingRoot);
                }

                return new StagedExtensionPackage
                {
                    Manifest = manifest,
                    StagingDir = stagingRoot,
                    ContentDir = contentDir,
                    SourceLabel = sourceLabel ?? Path.GetFileName(zipPath),
                    SourceUrl = sourceUrl
                };
            }
            catch (InvalidDataException)
            {
                error = "The selected file is not a valid .zip archive.";
                return CleanupFailedStage(stagingRoot);
            }
            catch (Exception ex)
            {
                error = "Failed to inspect extension archive: " + ex.Message;
                return CleanupFailedStage(stagingRoot);
            }
        }

        private static StagedExtensionPackage CleanupFailedStage(string stagingRoot)
        {
            try { if (Directory.Exists(stagingRoot)) Directory.Delete(stagingRoot, true); }
            catch { }
            return null;
        }

        private static string ResolvePackageContentDir(string stagingRoot)
        {
            if (File.Exists(Path.Combine(stagingRoot, "manifest.json")))
                return stagingRoot;

            string[] dirs = Directory.GetDirectories(stagingRoot);
            string[] files = Directory.GetFiles(stagingRoot);
            if (files.Length == 0 && dirs.Length == 1 && File.Exists(Path.Combine(dirs[0], "manifest.json")))
                return dirs[0];

            return stagingRoot;
        }

        private static ExtensionManifest ParseManifestJson(string json)
        {
            var ser = new JavaScriptSerializer();
            var map = ser.DeserializeObject(json) as Dictionary<string, object>;
            if (map == null) return null;

            return new ExtensionManifest
            {
                Id = ReadJsonString(map, "id"),
                Name = ReadJsonString(map, "name"),
                Version = ReadJsonString(map, "version"),
                ApiVersion = ReadJsonInt(map, "apiVersion"),
                Author = ReadJsonString(map, "author") ?? "",
                Description = ReadJsonString(map, "description") ?? "",
                EntryAssembly = ReadJsonString(map, "entryAssembly"),
                EntryType = ReadJsonString(map, "entryType"),
                RepoUrl = ReadJsonString(map, "repoUrl") ?? ""
            };
        }

        internal static string ReadJsonString(Dictionary<string, object> map, string key)
        {
            foreach (var kv in map)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
                    return kv.Value.ToString().Trim();
            }
            return null;
        }

        internal static void TryDeleteFile(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    File.Delete(path);
            }
            catch { }
        }

        private static int ReadJsonInt(Dictionary<string, object> map, string key)
        {
            foreach (var kv in map)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase) && kv.Value != null)
                {
                    if (kv.Value is int) return (int)kv.Value;
                    int parsed;
                    if (int.TryParse(kv.Value.ToString(), out parsed)) return parsed;
                }
            }
            return 0;
        }

        public static async Task<StagedExtensionPackage> StageFromGitHubAsync(string inputUrl, CancellationToken ct)
        {
            GitHubTarget target;
            string parseErr;
            if (!TryParseGitHubTarget(inputUrl, out target, out parseErr))
                throw new InvalidOperationException(parseErr);

            EnsureTls12();
            string downloadUrl = target.DirectZipUrl;
            if (string.IsNullOrEmpty(downloadUrl))
            {
                string api = string.Format("https://api.github.com/repos/{0}/{1}/releases", target.Owner, target.Repo);
                bool newest = string.IsNullOrEmpty(target.Tag);
                string releaseJson = await FetchStringWithAllowlistedRedirectsAsync(
                    newest ? api + "?per_page=30" : api + "/tags/" + Uri.EscapeDataString(target.Tag), ct).ConfigureAwait(false);
                string tag;
                string assetErr = newest
                    ? SelectNewestZipRelease(releaseJson, out tag, out downloadUrl)
                    : SelectReleaseZipAsset(releaseJson, out tag, out downloadUrl);
                if (assetErr != null) throw new InvalidOperationException(assetErr);
            }

            return await StageFromAllowedZipUrlAsync(downloadUrl, target.CanonicalRepoUrl, ct).ConfigureAwait(false);
        }

        public static async Task<StagedExtensionPackage> StageFromAllowedZipUrlAsync(string downloadUrl, string repoUrl, CancellationToken ct)
        {
            Uri uri;
            if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out uri) || !IsAllowedDownloadUri(uri))
                throw new InvalidOperationException("Download URL is not on an allowed HTTPS GitHub host.");

            EnsureTls12();
            string tempZip = Path.Combine(Path.GetTempPath(), "RoMulti-ExtDl-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                await DownloadFileWithAllowlistedRedirectsAsync(uri.AbsoluteUri, tempZip, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                string stageErr;
                string label = !string.IsNullOrWhiteSpace(repoUrl) ? repoUrl : uri.AbsoluteUri;
                var staged = StageZipFile(tempZip, label, label, out stageErr);
                if (staged == null) throw new InvalidOperationException(stageErr ?? "Failed to stage downloaded package.");
                if (string.IsNullOrWhiteSpace(staged.Manifest.RepoUrl) && !string.IsNullOrWhiteSpace(repoUrl))
                    staged.Manifest.RepoUrl = repoUrl;
                return staged;
            }
            finally
            {
                TryDeleteFile(tempZip);
            }
        }

        public static async Task<ReleaseCheckResult> CheckForUpdateAsync(string repoUrl, string currentVersion, CancellationToken ct)
        {
            var result = new ReleaseCheckResult();
            GitHubTarget target;
            string parseErr;
            if (!TryParseGitHubTarget(repoUrl, out target, out parseErr))
            {
                result.Error = parseErr;
                return result;
            }

            try
            {
                EnsureTls12();
                string apiUrl = string.Format("https://api.github.com/repos/{0}/{1}/releases?per_page=30", target.Owner, target.Repo);
                string releaseJson = await FetchStringWithAllowlistedRedirectsAsync(apiUrl, ct).ConfigureAwait(false);
                string tag, assetUrl;
                string assetErr = SelectNewestZipRelease(releaseJson, out tag, out assetUrl);
                if (assetErr != null)
                {
                    result.Error = assetErr;
                    return result;
                }
                result.LatestVersion = string.IsNullOrEmpty(tag) ? "latest" : tag.TrimStart('v', 'V');
                result.DownloadUrl = assetUrl;
                result.IsNewer = IsVersionNewer(tag, currentVersion);
                return result;
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                return result;
            }
        }

        internal static void EnsureTls12()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; }
            catch { }
        }

        private static HttpClient CreateGitHubClient()
        {
            var handler = new HttpClientHandler { AllowAutoRedirect = false };
            var client = new HttpClient(handler);
            client.Timeout = TimeSpan.FromSeconds(20);
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "RoMulti/" + Program.Version);
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            return client;
        }

        private static async Task<HttpResponseMessage> SendWithAllowlistedRedirectsAsync(HttpClient client, string initialUrl, CancellationToken ct)
        {
            Uri current;
            if (!Uri.TryCreate(initialUrl, UriKind.Absolute, out current) || !IsAllowedDownloadUri(current))
                throw new InvalidOperationException("URL is not on an allowed HTTPS GitHub host.");

            for (int hop = 0; hop < 6; hop++)
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, current))
                {
                    var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    int code = (int)resp.StatusCode;
                    if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                    {
                        Uri next = resp.Headers.Location;
                        resp.Dispose();
                        if (next == null)
                            throw new InvalidOperationException("GitHub redirect response missing Location header.");
                        if (!next.IsAbsoluteUri)
                            next = new Uri(current, next);
                        if (!IsAllowedDownloadUri(next))
                            throw new InvalidOperationException("Blocked redirect to untrusted host: " + next.Host);
                        current = next;
                        continue;
                    }
                    return resp;
                }
            }
            throw new InvalidOperationException("Too many HTTP redirects while contacting GitHub.");
        }

        internal static async Task<string> FetchStringWithAllowlistedRedirectsAsync(string url, CancellationToken ct)
        {
            using (var client = CreateGitHubClient())
            using (var resp = await SendWithAllowlistedRedirectsAsync(client, url, ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode)
                    throw new InvalidOperationException("GitHub returned HTTP " + (int)resp.StatusCode + " (" + resp.ReasonPhrase + ").");
                return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }

        internal static async Task DownloadFileWithAllowlistedRedirectsAsync(string url, string destinationPath, CancellationToken ct)
        {
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(60));
                CancellationToken linked = timeoutCts.Token;

                using (var client = CreateGitHubClient())
                using (var resp = await SendWithAllowlistedRedirectsAsync(client, url, linked).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode)
                        throw new InvalidOperationException("GitHub download failed with HTTP " + (int)resp.StatusCode + ".");

                    long? expectedLen = resp.Content.Headers.ContentLength;
                    if (expectedLen.HasValue && expectedLen.Value > MaxUncompressedBytes)
                        throw new InvalidOperationException("Download exceeds 25 MB limit.");

                    long downloaded = 0;
                    byte[] buffer = new byte[81920];
                    try
                    {
                        using (linked.Register(() => { try { resp.Dispose(); } catch { } }))
                        using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var dst = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            int read;
                            while ((read = await src.ReadAsync(buffer, 0, buffer.Length, linked).ConfigureAwait(false)) > 0)
                            {
                                downloaded += read;
                                if (downloaded > MaxUncompressedBytes)
                                    throw new InvalidOperationException("Downloaded archive exceeds 25 MB limit.");
                                dst.Write(buffer, 0, read);
                            }
                        }
                    }
                    catch
                    {
                        if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
                        if (timeoutCts.IsCancellationRequested)
                            throw new TimeoutException("Download timed out after 60 seconds.");
                        throw;
                    }

                    if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
                    if (timeoutCts.IsCancellationRequested)
                        throw new TimeoutException("Download timed out after 60 seconds.");
                    if (expectedLen.HasValue && downloaded != expectedLen.Value)
                        throw new IOException(string.Format("Download incomplete ({0} of {1} bytes received).", downloaded, expectedLen.Value));
                }
            }
        }

        public static InstalledExtensionRecord CommitStagedPackage(
            string extensionsRoot,
            StagedExtensionPackage staged,
            bool markPendingRestart,
            out string error)
        {
            error = null;
            if (staged == null || staged.Manifest == null)
            {
                error = "No staged package to install.";
                return null;
            }
            string manifestErr = ValidateManifest(staged.Manifest);
            if (manifestErr != null)
            {
                error = manifestErr;
                return null;
            }

            try
            {
                Directory.CreateDirectory(extensionsRoot);
                string extDir = Path.Combine(extensionsRoot, staged.Manifest.Id);
                string appDir = Path.Combine(extDir, "app");
                string dataDir = Path.Combine(extDir, "data");
                string tempNewApp = Path.Combine(extDir, "app.new-" + Guid.NewGuid().ToString("N"));
                string backupApp = Path.Combine(extDir, "app.old-" + Guid.NewGuid().ToString("N"));

                Directory.CreateDirectory(extDir);
                Directory.CreateDirectory(dataDir);

                bool movedOld = false;
                try
                {
                    CopyDirectoryRecursive(staged.ContentDir, tempNewApp);
                    if (Directory.Exists(appDir))
                    {
                        Directory.Move(appDir, backupApp);
                        movedOld = true;
                    }
                    Directory.Move(tempNewApp, appDir);
                    if (movedOld && Directory.Exists(backupApp))
                    {
                        try { Directory.Delete(backupApp, true); } catch { }
                    }
                }
                catch
                {
                    if (movedOld && !Directory.Exists(appDir) && Directory.Exists(backupApp))
                    {
                        try { Directory.Move(backupApp, appDir); } catch { }
                    }
                    if (Directory.Exists(tempNewApp))
                    {
                        try { Directory.Delete(tempNewApp, true); } catch { }
                    }
                    throw;
                }

                var records = LoadRegistry(extensionsRoot);
                var existing = records.FirstOrDefault(r => string.Equals(r.Id, staged.Manifest.Id, StringComparison.OrdinalIgnoreCase));
                bool enabled = existing == null ? true : existing.Enabled;
                if (existing != null) records.Remove(existing);

                var record = new InstalledExtensionRecord
                {
                    Id = staged.Manifest.Id,
                    Name = staged.Manifest.Name,
                    Version = staged.Manifest.Version,
                    Author = staged.Manifest.Author ?? "",
                    Description = staged.Manifest.Description ?? "",
                    EntryAssembly = staged.Manifest.EntryAssembly.Trim(),
                    EntryType = staged.Manifest.EntryType.Trim(),
                    RepoUrl = !string.IsNullOrWhiteSpace(staged.Manifest.RepoUrl)
                        ? staged.Manifest.RepoUrl.Trim()
                        : (existing != null ? existing.RepoUrl : ""),
                    SourceUrl = staged.SourceUrl ?? (existing != null ? existing.SourceUrl : ""),
                    Enabled = enabled,
                    PendingRestart = markPendingRestart,
                    InstalledUtc = DateTime.UtcNow.ToString("o")
                };

                records.Add(record);
                SaveRegistry(extensionsRoot, records);
                return record;
            }
            catch (Exception ex)
            {
                error = "Failed to install extension files: " + ex.Message;
                return null;
            }
        }

        public static bool UninstallPackage(string extensionsRoot, string extensionId, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(extensionId) || !ValidIdRegex.IsMatch(extensionId))
            {
                error = "Invalid extension id.";
                return false;
            }

            try
            {
                string extDir = Path.Combine(extensionsRoot, extensionId);
                if (Directory.Exists(extDir))
                    Directory.Delete(extDir, true);

                var records = LoadRegistry(extensionsRoot);
                records.RemoveAll(r => string.Equals(r.Id, extensionId, StringComparison.OrdinalIgnoreCase));
                SaveRegistry(extensionsRoot, records);
                return true;
            }
            catch (Exception ex)
            {
                error = "Failed to remove extension files: " + ex.Message;
                return false;
            }
        }

        public static List<InstalledExtensionRecord> LoadRegistry(string extensionsRoot)
        {
            string regPath = Path.Combine(extensionsRoot, "installed.json");
            if (!File.Exists(regPath)) return new List<InstalledExtensionRecord>();
            try
            {
                string raw = File.ReadAllText(regPath, Encoding.UTF8);
                var ser = new JavaScriptSerializer();
                var list = ser.Deserialize<List<InstalledExtensionRecord>>(raw);
                return list ?? new List<InstalledExtensionRecord>();
            }
            catch
            {
                return new List<InstalledExtensionRecord>();
            }
        }

        public static void SaveRegistry(string extensionsRoot, IList<InstalledExtensionRecord> records)
        {
            Directory.CreateDirectory(extensionsRoot);
            string regPath = Path.Combine(extensionsRoot, "installed.json");
            string tmpPath = regPath + ".tmp";
            var ser = new JavaScriptSerializer();
            string json = ser.Serialize(records ?? new List<InstalledExtensionRecord>());
            File.WriteAllText(tmpPath, json, Encoding.UTF8);
            if (File.Exists(regPath))
                File.Replace(tmpPath, regPath, null, true);
            else
                File.Move(tmpPath, regPath);
        }

        private static void CopyDirectoryRecursive(string sourceDir, string targetDir)
        {
            Directory.CreateDirectory(targetDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string dest = Path.Combine(targetDir, Path.GetFileName(file));
                File.Copy(file, dest, true);
            }
            foreach (string dir in Directory.GetDirectories(sourceDir))
            {
                string dest = Path.Combine(targetDir, Path.GetFileName(dir));
                CopyDirectoryRecursive(dir, dest);
            }
        }
    }
}
