using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace RoMulti
{
    public sealed class AppUpdateInfo
    {
        public string LatestVersion { get; set; }
        public string ReleasePageUrl { get; set; }
        public string DownloadUrl { get; set; }
        public bool AssetIsZip { get; set; }
        public string ReleaseNotes { get; set; }
        public bool IsUpdateAvailable { get; set; }
        public string Error { get; set; }
    }

    public static class AppUpdater
    {
        public const string ReleasesPageUrl = "https://github.com/NoOnesZ/RoMulti-RobloxInstance/releases/latest";
        private const string LatestReleaseApiUrl = "https://api.github.com/repos/NoOnesZ/RoMulti-RobloxInstance/releases/latest";
        private const long MinValidExeBytes = 64L * 1024L;
        private const long MaxValidExeBytes = 25L * 1024L * 1024L;

        public static async Task<AppUpdateInfo> CheckForUpdateAsync(CancellationToken ct)
        {
            try
            {
                ExtensionInstaller.EnsureTls12();
                string json = await ExtensionInstaller.FetchStringWithAllowlistedRedirectsAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);
                return ParseReleaseJson(json, Program.Version);
            }
            catch (Exception ex)
            {
                return new AppUpdateInfo { Error = ex.Message, ReleasePageUrl = ReleasesPageUrl };
            }
        }

        public static AppUpdateInfo ParseReleaseJson(string releaseJson, string currentVersion)
        {
            var info = new AppUpdateInfo { ReleasePageUrl = ReleasesPageUrl };
            if (string.IsNullOrWhiteSpace(releaseJson))
            {
                info.Error = "Empty GitHub release response.";
                return info;
            }

            try
            {
                var ser = new JavaScriptSerializer();
                var root = ser.DeserializeObject(releaseJson) as Dictionary<string, object>;
                if (root == null)
                {
                    info.Error = "Invalid GitHub release JSON.";
                    return info;
                }

                string tag = ExtensionInstaller.ReadJsonString(root, "tag_name");
                if (string.IsNullOrWhiteSpace(tag))
                {
                    info.Error = "GitHub release is missing tag_name.";
                    return info;
                }

                string htmlUrl = ExtensionInstaller.ReadJsonString(root, "html_url");
                Uri htmlUri;
                if (!string.IsNullOrWhiteSpace(htmlUrl) &&
                    Uri.TryCreate(htmlUrl, UriKind.Absolute, out htmlUri) &&
                    ExtensionInstaller.IsAllowedDownloadUri(htmlUri))
                {
                    info.ReleasePageUrl = htmlUri.AbsoluteUri;
                }

                info.LatestVersion = tag.Trim().TrimStart('v', 'V');
                info.ReleaseNotes = (ExtensionInstaller.ReadJsonString(root, "body") ?? "").Trim();
                info.IsUpdateAvailable = ExtensionInstaller.IsVersionNewer(tag, currentVersion);

                object assetsObj;
                var assets = root.TryGetValue("assets", out assetsObj) ? assetsObj as object[] : null;
                string exeUrl = null;
                string zipUrl = null;

                if (assets != null)
                {
                    foreach (object item in assets)
                    {
                        var asset = item as Dictionary<string, object>;
                        if (asset == null) continue;
                        string name = ExtensionInstaller.ReadJsonString(asset, "name") ?? "";
                        string url = ExtensionInstaller.ReadJsonString(asset, "browser_download_url") ?? "";
                        Uri parsed;
                        if (!Uri.TryCreate(url, UriKind.Absolute, out parsed) || !ExtensionInstaller.IsAllowedDownloadUri(parsed))
                            continue;

                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && exeUrl == null)
                            exeUrl = parsed.AbsoluteUri;
                        else if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && zipUrl == null)
                            zipUrl = parsed.AbsoluteUri;
                    }
                }

                if (!string.IsNullOrEmpty(exeUrl))
                {
                    info.DownloadUrl = exeUrl;
                    info.AssetIsZip = false;
                }
                else if (!string.IsNullOrEmpty(zipUrl))
                {
                    info.DownloadUrl = zipUrl;
                    info.AssetIsZip = true;
                }
                else if (info.IsUpdateAvailable)
                {
                    info.Error = "No valid HTTPS RoMulti .exe or .zip asset was found in the latest GitHub release.";
                }

                return info;
            }
            catch (Exception ex)
            {
                info.Error = "Failed to parse GitHub release metadata: " + ex.Message;
                return info;
            }
        }

        public static bool ValidateExecutableFile(string filePath, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                error = "Downloaded executable file is missing.";
                return false;
            }

            try
            {
                var fi = new FileInfo(filePath);
                if (fi.Length < MinValidExeBytes || fi.Length > MaxValidExeBytes)
                {
                    error = "Downloaded executable size is invalid (" + fi.Length + " bytes).";
                    return false;
                }

                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    byte[] dos = new byte[64];
                    if (fs.Read(dos, 0, 64) != 64 || dos[0] != (byte)'M' || dos[1] != (byte)'Z')
                    {
                        error = "Downloaded file is not a valid Windows executable.";
                        return false;
                    }

                    int peOffset = BitConverter.ToInt32(dos, 60);
                    if (peOffset < 64 || peOffset > fi.Length - 6)
                    {
                        error = "Downloaded executable has an invalid PE header offset.";
                        return false;
                    }

                    fs.Seek(peOffset, SeekOrigin.Begin);
                    byte[] peHead = new byte[6];
                    if (fs.Read(peHead, 0, 6) != 6 ||
                        peHead[0] != (byte)'P' || peHead[1] != (byte)'E' ||
                        peHead[2] != 0 || peHead[3] != 0)
                    {
                        error = "Downloaded executable is missing a valid PE signature.";
                        return false;
                    }

                    ushort machine = BitConverter.ToUInt16(peHead, 4);
                    if (machine != 0x8664)
                    {
                        error = "Downloaded executable is not an x64 (AMD64) binary.";
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "Failed to validate executable: " + ex.Message;
                return false;
            }
        }

        public static bool ExtractExeFromReleaseZip(string zipPath, string destExePath, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            {
                error = "Release zip archive not found.";
                return false;
            }

            try
            {
                using (var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var archive = new ZipArchive(fs, ZipArchiveMode.Read))
                {
                    ZipArchiveEntry target = null;
                    foreach (var entry in archive.Entries)
                    {
                        string name = Path.GetFileName(entry.FullName ?? "");
                        if (string.Equals(name, "RoMulti.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            target = entry;
                            break;
                        }
                        if (target == null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            target = entry;
                    }

                    if (target == null)
                    {
                        error = "Release zip does not contain RoMulti.exe.";
                        return false;
                    }

                    bool exceeded = false;
                    long written = 0;
                    byte[] buffer = new byte[81920];
                    using (var src = target.Open())
                    using (var dst = new FileStream(destExePath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        int read;
                        while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            written += read;
                            if (written > MaxValidExeBytes)
                            {
                                exceeded = true;
                                break;
                            }
                            dst.Write(buffer, 0, read);
                        }
                    }
                    if (exceeded)
                    {
                        ExtensionInstaller.TryDeleteFile(destExePath);
                        error = "Extracted executable exceeds 25 MB safety limit.";
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "Failed to extract RoMulti.exe from release zip: " + ex.Message;
                ExtensionInstaller.TryDeleteFile(destExePath);
                return false;
            }
        }

        public static async Task<string> DownloadAndStageExeAsync(AppUpdateInfo info, string targetDir, CancellationToken ct)
        {
            if (info == null || string.IsNullOrWhiteSpace(info.DownloadUrl))
                throw new InvalidOperationException("Update download URL is missing.");

            ExtensionInstaller.EnsureTls12();
            string stamp = Guid.NewGuid().ToString("N");
            string stagedExe = Path.Combine(targetDir, "RoMulti-" + stamp + ".new.exe");
            string tempZip = info.AssetIsZip ? Path.Combine(Path.GetTempPath(), "RoMulti-Update-" + stamp + ".zip") : null;

            try
            {
                if (info.AssetIsZip)
                {
                    await ExtensionInstaller.DownloadFileWithAllowlistedRedirectsAsync(info.DownloadUrl, tempZip, ct).ConfigureAwait(false);
                    string extErr;
                    if (!ExtractExeFromReleaseZip(tempZip, stagedExe, out extErr))
                        throw new InvalidOperationException(extErr);
                }
                else
                {
                    await ExtensionInstaller.DownloadFileWithAllowlistedRedirectsAsync(info.DownloadUrl, stagedExe, ct).ConfigureAwait(false);
                }

                string peErr;
                if (!ValidateExecutableFile(stagedExe, out peErr))
                    throw new InvalidOperationException(peErr);

                return stagedExe;
            }
            catch
            {
                ExtensionInstaller.TryDeleteFile(stagedExe);
                throw;
            }
            finally
            {
                if (tempZip != null) ExtensionInstaller.TryDeleteFile(tempZip);
            }
        }

        public static bool ApplyStagedExeSwap(string currentExePath, string stagedExePath, out string oldExePath, out string error)
        {
            oldExePath = currentExePath + ".old";
            error = null;

            string peErr;
            if (!ValidateExecutableFile(stagedExePath, out peErr))
            {
                error = peErr;
                return false;
            }

            try
            {
                if (File.Exists(oldExePath))
                    File.Delete(oldExePath);

                File.Move(currentExePath, oldExePath);
                try
                {
                    File.Move(stagedExePath, currentExePath);
                }
                catch
                {
                    // Roll back original executable so user is never left without RoMulti.exe
                    try
                    {
                        if (!File.Exists(currentExePath) && File.Exists(oldExePath))
                            File.Move(oldExePath, currentExePath);
                    }
                    catch { }
                    throw;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                ExtensionInstaller.TryDeleteFile(stagedExePath);
                return false;
            }
        }

        public static void RollbackSwap(string currentExePath, string oldExePath)
        {
            if (string.IsNullOrWhiteSpace(currentExePath) || string.IsNullOrWhiteSpace(oldExePath)) return;
            try
            {
                if (!File.Exists(oldExePath)) return;
                if (File.Exists(currentExePath))
                    File.Delete(currentExePath);
                File.Move(oldExePath, currentExePath);
            }
            catch { }
        }

        public static void CleanupOldExecutable(string currentExePath)
        {
            if (string.IsNullOrWhiteSpace(currentExePath)) return;
            string oldPath = currentExePath + ".old";
            for (int i = 0; i < 6; i++)
            {
                if (!File.Exists(oldPath)) return;
                try
                {
                    File.Delete(oldPath);
                    return;
                }
                catch
                {
                    Thread.Sleep(250);
                }
            }
        }
    }
}
