using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace FolderTools.App
{
    internal sealed class GitHubReleaseInfo
    {
        public Version Version { get; set; } = new Version(0, 0);
        public string Tag { get; set; } = string.Empty;
        public string DownloadUrl { get; set; } = string.Empty;
        public string Digest { get; set; } = string.Empty;
        public long Size { get; set; }
    }

    /// <summary>Checks public GitHub releases and stages release assets downloaded over HTTPS.</summary>
    internal static class GitHubUpdateService
    {
        private const string ApiUrl = "https://api.github.com/repos/faustpronis/windows-context-menu-.nomedia/releases/latest";
        private const string RepositoryPath = "/faustpronis/windows-context-menu-.nomedia";
        private const string LatestReleasePageUrl = "https://github.com/faustpronis/windows-context-menu-.nomedia/releases/latest";
        private const long MaximumArchiveSize = 200L * 1024L * 1024L;
        private const long MaximumExtractedSize = 250L * 1024L * 1024L;

        public static GitHubReleaseInfo GetLatestRelease()
        {
            string json;
            try
            {
                json = ReadUrl(new Uri(ApiUrl), "application/vnd.github+json");
            }
            catch (WebException ex)
            {
                HttpWebResponse? response = ex.Response as HttpWebResponse;
                string error = DescribeWebException(ex);
                if (response == null
                    || ((int)response.StatusCode != 403 && (int)response.StatusCode != 429))
                    throw new InvalidOperationException(error, ex);

                try
                {
                    return GetLatestReleaseFromWebPage();
                }
                catch (Exception fallbackException)
                {
                    throw new InvalidOperationException(
                        error + " Резервная проверка через страницу GitHub Releases тоже не удалась: "
                        + fallbackException.Message,
                        fallbackException);
                }
            }

            var serializer = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
            object? parsed = serializer.DeserializeObject(json);
            var release = parsed as IDictionary<string, object>;
            if (release == null)
                throw new InvalidDataException("GitHub вернул неожиданный формат данных о релизе.");

            string tag = GetString(release, "tag_name");
            string versionText = tag.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? tag.Substring(1) : tag;
            Version version;
            if (!Version.TryParse(versionText, out version!))
                throw new InvalidDataException("Тег релиза имеет неподдерживаемый номер версии: " + tag);

            object? assetValue;
            if (!release.TryGetValue("assets", out assetValue) || !(assetValue is IEnumerable assets))
                throw new InvalidDataException("В релизе GitHub не найден список файлов.");

            string expectedAsset = "FolderTools-" + version + ".zip";
            foreach (object item in assets)
            {
                var asset = item as IDictionary<string, object>;
                if (asset == null || !string.Equals(GetString(asset, "name"), expectedAsset, StringComparison.OrdinalIgnoreCase))
                    continue;

                string downloadUrl = GetString(asset, "browser_download_url");
                Uri uri;
                if (!Uri.TryCreate(downloadUrl, UriKind.Absolute, out uri!)
                    || uri.Scheme != Uri.UriSchemeHttps
                    || !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(
                        uri.AbsolutePath,
                        "/faustpronis/windows-context-menu-.nomedia/releases/download/" + Uri.EscapeDataString(tag) + "/" + Uri.EscapeDataString(expectedAsset),
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Ссылка на архив релиза не является доверенной HTTPS-ссылкой GitHub.");

                object? sizeValue;
                long size = asset.TryGetValue("size", out sizeValue) ? Convert.ToInt64(sizeValue) : 0L;
                if (size <= 0 || size > MaximumArchiveSize)
                    throw new InvalidDataException("Размер ZIP-архива релиза некорректен или превышает лимит 200 МБ.");
                string digest = GetString(asset, "digest");
                if (!IsValidSha256Digest(digest))
                    throw new InvalidDataException("GitHub не предоставил корректную SHA-256 контрольную сумму ZIP-архива.");

                return new GitHubReleaseInfo
                {
                    Version = version,
                    Tag = tag,
                    DownloadUrl = downloadUrl,
                    Digest = digest,
                    Size = size
                };
            }

            throw new InvalidDataException("Для релиза " + tag + " не найден архив " + expectedAsset + ".");
        }

        private static GitHubReleaseInfo GetLatestReleaseFromWebPage()
        {
            string tag;
            var latestRequest = (HttpWebRequest)WebRequest.Create(new Uri(LatestReleasePageUrl));
            latestRequest.Method = "GET";
            latestRequest.UserAgent = "FolderTools-Updater/1.0";
            latestRequest.Accept = "text/html";
            latestRequest.Timeout = 20000;
            using (var response = (HttpWebResponse)latestRequest.GetResponse())
            {
                Uri finalUri = response.ResponseUri;
                string tagPrefix = RepositoryPath + "/releases/tag/";
                if (finalUri.Scheme != Uri.UriSchemeHttps
                    || !string.Equals(finalUri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
                    || !finalUri.AbsolutePath.StartsWith(tagPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Страница GitHub не перенаправила на ожидаемый тег релиза.");

                string escapedTag = finalUri.AbsolutePath.Substring(tagPrefix.Length);
                if (escapedTag.Length == 0 || escapedTag.Contains("/"))
                    throw new InvalidDataException("GitHub вернул неподдерживаемый адрес страницы релиза.");
                tag = Uri.UnescapeDataString(escapedTag);
            }

            string versionText = tag.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? tag.Substring(1) : tag;
            Version version;
            if (!Version.TryParse(versionText, out version!))
                throw new InvalidDataException("Тег релиза имеет неподдерживаемый номер версии: " + tag);

            string expectedAsset = "FolderTools-" + version + ".zip";
            string expectedAssetPath = RepositoryPath + "/releases/download/"
                + Uri.EscapeDataString(tag) + "/" + Uri.EscapeDataString(expectedAsset);
            string assetsUrl = "https://github.com" + RepositoryPath + "/releases/expanded_assets/"
                + Uri.EscapeDataString(tag);
            string html = ReadUrl(new Uri(assetsUrl), "text/html");
            var regexOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
            Match assetLink = Regex.Match(html,
                @"<a\b[^>]*href=""" + Regex.Escape(expectedAssetPath) + @"""[^>]*>", regexOptions);
            if (!assetLink.Success)
                throw new InvalidDataException("На странице релиза не найден ожидаемый архив " + expectedAsset + ".");

            Match digestMatch = Regex.Match(html,
                @"<clipboard-copy\b(?=[^>]*aria-label=""Copy to clipboard digest for "
                + Regex.Escape(expectedAsset)
                + @""")(?=[^>]*value=""(?<digest>sha256:[0-9a-fA-F]{64})"")[^>]*>",
                regexOptions);
            string digest = digestMatch.Success ? digestMatch.Groups["digest"].Value : string.Empty;
            if (!IsValidSha256Digest(digest))
                throw new InvalidDataException("Страница GitHub не содержит корректную SHA-256 контрольную сумму архива.");

            return new GitHubReleaseInfo
            {
                Version = version,
                Tag = tag,
                DownloadUrl = "https://github.com" + expectedAssetPath,
                Digest = digest,
                Size = 0L
            };
        }

        private static string DescribeWebException(WebException exception)
        {
            var response = exception.Response as HttpWebResponse;
            if (response == null) return "Не удалось обратиться к GitHub: " + exception.Message;

            string body = string.Empty;
            try
            {
                using (Stream stream = response.GetResponseStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    body = reader.ReadToEnd();
            }
            catch (Exception) { }

            if (body.Length > 700) body = body.Substring(0, 700);
            string retryAfter = response.Headers["Retry-After"];
            string detail = "GitHub API вернул HTTP " + (int)response.StatusCode + " (" + response.StatusDescription + ").";
            if (!string.IsNullOrWhiteSpace(body)) detail += " " + body;
            if (!string.IsNullOrWhiteSpace(retryAfter)) detail += " Повторите не ранее чем через " + retryAfter + " секунд.";
            return detail;
        }

        private static bool IsValidSha256Digest(string digest)
        {
            if (digest == null || digest.Length != 71
                || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                return false;
            for (int i = 7; i < digest.Length; i++)
            {
                char c = digest[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                    return false;
            }
            return true;
        }

        /// <summary>Downloads and verifies the update, then launches a helper to replace files after exit.</summary>
        public static string DownloadAndSchedule(GitHubReleaseInfo release)
        {
            if (release == null) throw new ArgumentNullException(nameof(release));
            string root = Path.Combine(Path.GetTempPath(), "FolderTools-update-" + Guid.NewGuid().ToString("N"));
            string stage = Path.Combine(root, "stage");
            Directory.CreateDirectory(stage);

            try
            {
                string archivePath = Path.Combine(root, "release.zip");
                DownloadArchive(release, archivePath);
                ExtractAllowedFiles(archivePath, stage);
                string scriptPath = Path.Combine(root, "apply-update.ps1");
                File.WriteAllText(scriptPath, ApplyScript, new UTF8Encoding(false));
                LaunchApplyScript(scriptPath, stage, root);
                return Path.Combine(Path.GetTempPath(), "FolderTools-update.log");
            }
            catch
            {
                try { Directory.Delete(root, true); }
                catch (Exception) { }
                throw;
            }
        }

        private static string ReadUrl(Uri uri, string accept)
        {
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.Method = "GET";
            request.UserAgent = "FolderTools-Updater/1.0";
            request.Accept = accept;
            if (string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase))
                request.Headers["X-GitHub-Api-Version"] = "2026-03-10";
            request.Timeout = 20000;
            request.ReadWriteTimeout = 30000;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        private static void DownloadArchive(GitHubReleaseInfo release, string target)
        {
            var uri = new Uri(release.DownloadUrl);
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.Method = "GET";
            request.UserAgent = "FolderTools-Updater/1.0";
            request.Accept = "application/octet-stream";
            request.Timeout = 30000;
            request.ReadWriteTimeout = 60000;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (Stream input = response.GetResponseStream())
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var sha = SHA256.Create())
            {
                byte[] buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > MaximumArchiveSize || (release.Size > 0 && total > release.Size))
                        throw new InvalidDataException("Скачанный архив больше заявленного размера.");
                    output.Write(buffer, 0, read);
                    sha.TransformBlock(buffer, 0, read, buffer, 0);
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                if (release.Size > 0 && total != release.Size)
                    throw new InvalidDataException("Размер скачанного архива не совпал с размером релизного файла.");
                string actual = "sha256:" + BitConverter.ToString(sha.Hash!).Replace("-", string.Empty).ToLowerInvariant();
                if (!string.Equals(actual, release.Digest, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Контрольная сумма архива не совпала с данными GitHub Releases.");
            }
        }

        private static void ExtractAllowedFiles(string archivePath, string stage)
        {
            long extracted = 0;
            bool foundExe = false;
            bool foundConfig = false;
            var foundDlls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (ZipArchive archive = ZipFile.OpenRead(archivePath))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string name = entry.FullName.Replace('\\', '/');
                    if (!name.StartsWith("FolderTools/", StringComparison.OrdinalIgnoreCase)) continue;
                    string relative = name.Substring("FolderTools/".Length);
                    if (relative.Length == 0 || relative.EndsWith("/", StringComparison.Ordinal)) continue;
                    if (relative.Split('/').Any(part => part == ".." || part == ".") || relative.Contains(":"))
                        throw new InvalidDataException("ZIP-архив содержит небезопасный путь.");

                    bool isDll = relative.StartsWith("FolderTools-wd/FolderTools_dlls/", StringComparison.OrdinalIgnoreCase)
                        && relative.Substring("FolderTools-wd/FolderTools_dlls/".Length).IndexOf('/') < 0
                        && relative.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
                    if (!isDll && relative != "FolderTools.exe" && relative != "FolderTools.exe.config" && relative != "README.md")
                        continue;
                    if (entry.Length > MaximumExtractedSize || extracted + entry.Length > MaximumExtractedSize)
                        throw new InvalidDataException("Распакованные файлы релиза превышают допустимый размер.");
                    extracted += entry.Length;

                    string destination = Path.Combine(stage, relative.Replace('/', Path.DirectorySeparatorChar));
                    string? directory = Path.GetDirectoryName(destination);
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                    using (Stream input = entry.Open())
                    using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        input.CopyTo(output);

                    if (relative == "FolderTools.exe") foundExe = true;
                    if (relative == "FolderTools.exe.config") foundConfig = true;
                    if (isDll) foundDlls.Add(Path.GetFileName(relative));
                }
            }

            if (!foundExe || !foundConfig
                || !foundDlls.Contains("FolderTools.Core.dll")
                || !foundDlls.Contains("Renci.SshNet.dll")
                || !foundDlls.Contains("System.Security.Cryptography.ProtectedData.dll"))
                throw new InvalidDataException("ZIP-архив релиза неполный: отсутствует exe, config или обязательная runtime DLL.");
        }

        private static void LaunchApplyScript(string scriptPath, string stage, string root)
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string powershell = Path.Combine(windows, "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
            if (!File.Exists(powershell))
                powershell = Path.Combine(windows, "SysWOW64", "WindowsPowerShell", "v1.0", "powershell.exe");
            if (!File.Exists(powershell))
                throw new FileNotFoundException("Windows PowerShell не найден; обновление не запускалось.");

            string executable = ProductInfo.ExecutablePath;
            string target = Path.GetDirectoryName(executable) ?? AppDomain.CurrentDomain.BaseDirectory;
            string arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "
                + Quote(scriptPath)
                + " -ProcessId " + Process.GetCurrentProcess().Id
                + " -StageDirectory " + Quote(stage)
                + " -TargetDirectory " + Quote(target)
                + " -ExecutablePath " + Quote(executable)
                + " -TempRoot " + Quote(root);
            var start = new ProcessStartInfo
            {
                FileName = powershell,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(start);
        }

        private static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";

        private static string GetString(IDictionary<string, object> dictionary, string key)
        {
            object? value;
            return dictionary.TryGetValue(key, out value) && value != null ? Convert.ToString(value) ?? string.Empty : string.Empty;
        }

        private const string ApplyScript = @"
param(
    [int]$ProcessId,
    [string]$StageDirectory,
    [string]$TargetDirectory,
    [string]$ExecutablePath,
    [string]$TempRoot
)
$ErrorActionPreference = 'Stop'
$log = Join-Path $env:TEMP 'FolderTools-update.log'
$backup = Join-Path $TempRoot 'backup'
$changed = New-Object System.Collections.ArrayList
function Write-UpdateLog([string]$message) {
    try { Add-Content -LiteralPath $log -Value $message -ErrorAction Stop } catch { }
}
try {
    $running = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
    if ($running) { $running.WaitForExit() }
    Start-Sleep -Milliseconds 300
    New-Item -ItemType Directory -Force -Path $backup | Out-Null
    Get-ChildItem -LiteralPath $StageDirectory -File -Recurse | ForEach-Object {
        $relative = $_.FullName.Substring($StageDirectory.Length).TrimStart('\', '/')
        $destination = Join-Path $TargetDirectory $relative
        $backupFile = Join-Path $backup $relative
        $hadBackup = Test-Path -LiteralPath $destination
        if ($hadBackup) {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $backupFile) | Out-Null
            Copy-Item -LiteralPath $destination -Destination $backupFile -Force
        }
        [void]$changed.Add([pscustomobject]@{ Destination = $destination; Backup = $backupFile; HadBackup = $hadBackup })
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
        Copy-Item -LiteralPath $_.FullName -Destination $destination -Force
    }
    Start-Process -FilePath $ExecutablePath
    Remove-Item -LiteralPath $TempRoot -Recurse -Force -ErrorAction SilentlyContinue
} catch {
    $updateError = $_.Exception.ToString()
    Write-UpdateLog (('[{0}] Update failed: {1}' -f (Get-Date -Format o), $updateError))
    $rollbackFailed = $false
    for ($i = $changed.Count - 1; $i -ge 0; $i--) {
        $item = $changed[$i]
        try {
            if ($item.HadBackup) {
                if (-not (Test-Path -LiteralPath $item.Backup)) { throw ('Backup is missing: ' + $item.Backup) }
                $parent = Split-Path -Parent $item.Destination
                if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
                Copy-Item -LiteralPath $item.Backup -Destination $item.Destination -Force -ErrorAction Stop
            } elseif (Test-Path -LiteralPath $item.Destination) {
                Remove-Item -LiteralPath $item.Destination -Force -ErrorAction Stop
            }
        } catch {
            $rollbackFailed = $true
            Write-UpdateLog (('[{0}] Rollback failed for {1}: {2}' -f (Get-Date -Format o), $item.Destination, $_.Exception.ToString()))
        }
    }
    if ($rollbackFailed) {
        Write-UpdateLog (('[{0}] Rollback incomplete. Backup retained at: {1}. Do not restart FolderTools until files are restored.' -f (Get-Date -Format o), $backup))
        try { Start-Process -FilePath (Join-Path $env:WINDIR 'notepad.exe') -ArgumentList ([char]34 + $log + [char]34) } catch { }
    } else {
        Write-UpdateLog (('[{0}] Rollback completed; previous application files were restored.' -f (Get-Date -Format o)))
        if (Test-Path -LiteralPath $ExecutablePath) { Start-Process -FilePath $ExecutablePath -ErrorAction SilentlyContinue }
        Remove-Item -LiteralPath $TempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
";
    }
}
