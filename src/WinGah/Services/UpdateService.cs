using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinGah.Services;

public sealed class UpdateReleaseInfo
{
    public required Version Version { get; init; }
    public required string TagName { get; init; }
    public required string ReleaseName { get; init; }
    public required string ReleaseUrl { get; init; }
    public required string ReleaseNotes { get; init; }
    public string? AssetName { get; init; }
    public string? AssetDownloadUrl { get; init; }
    public long AssetSizeBytes { get; init; }
    public bool IsStandaloneMatch { get; init; }
}

public sealed record UpdateCheckResult(
    bool Success,
    bool UpdateAvailable,
    UpdateReleaseInfo? Release,
    string StatusMessage);

public sealed record UpdateApplyResult(
    bool StartedRestart,
    string Message);

public sealed class UpdateService : IDisposable
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/MohammadHosseinLotfi/WinGah/releases/latest";
    private const string FallbackReleasesPage = "https://github.com/MohammadHosseinLotfi/WinGah/releases/latest";

    private sealed class GitHubReleaseDto
    {
        [JsonPropertyName("tag_name")] public string TagName { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("html_url")] public string HtmlUrl { get; set; } = "";
        [JsonPropertyName("body")] public string Body { get; set; } = "";
        [JsonPropertyName("draft")] public bool Draft { get; set; }
        [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
        [JsonPropertyName("assets")] public List<GitHubAssetDto>? Assets { get; set; }
    }

    private sealed class GitHubAssetDto
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("browser_download_url")] public string DownloadUrl { get; set; } = "";
        [JsonPropertyName("size")] public long Size { get; set; }
    }

    private HttpClient? _http;

    public Version CurrentVersion { get; }
    public UpdateReleaseInfo? AvailableUpdate { get; private set; }
    public bool IsBusy { get; private set; }

    public string CurrentVersionDisplay => $"{CurrentVersion.Major}.{CurrentVersion.Minor}.{Math.Max(0, CurrentVersion.Build)}";

    public UpdateService()
    {
        Version raw = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 1, 0);
        CurrentVersion = new Version(raw.Major, raw.Minor, Math.Max(0, raw.Build));
    }

    private HttpClient GetOrCreateHttpClient()
    {
        if (_http is not null) return _http;
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"WinGah/{CurrentVersionDisplay}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        _http = client;
        return client;
    }

    public void Dispose()
    {
        _http?.Dispose();
        _http = null;
    }

    public static bool TryParseTagVersion(string tagName, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tagName)) return false;

        string clean = tagName.Trim();
        if (clean.StartsWith('v') || clean.StartsWith('V'))
            clean = clean[1..];

        // Strip any pre-release suffix like -beta.1
        int dash = clean.IndexOf('-');
        if (dash > 0) clean = clean[..dash];

        string[] parts = clean.Split('.');
        if (parts.Length < 2) return false;
        if (!int.TryParse(parts[0], out int major) || !int.TryParse(parts[1], out int minor))
            return false;
        int patch = parts.Length >= 3 && int.TryParse(parts[2], out int p) ? p : 0;

        version = new Version(major, minor, patch);
        return true;
    }

    public static bool IsCurrentRunningStandalone()
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
            {
                // Portable single-file is ~0.5 MB; self-contained standalone is ~60 MB
                return new FileInfo(exePath).Length > 10 * 1024 * 1024;
            }
        }
        catch { }
        return false;
    }

    public static (string? Name, string? Url, long Size, bool IsStandalone) PickMatchingAsset(
        IReadOnlyList<(string Name, string Url, long Size)> assets,
        bool preferStandalone)
    {
        var exeAssets = assets
            .Where(a => a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(a.Url))
            .ToList();

        if (exeAssets.Count == 0)
            return (null, null, 0, preferStandalone);

        if (preferStandalone)
        {
            var standalone = exeAssets.FirstOrDefault(a =>
                a.Name.Contains("standalone", StringComparison.OrdinalIgnoreCase) ||
                a.Name.Contains("self-contained", StringComparison.OrdinalIgnoreCase) ||
                a.Size > 10 * 1024 * 1024);
            if (!string.IsNullOrEmpty(standalone.Url))
                return (standalone.Name, standalone.Url, standalone.Size, true);
        }
        else
        {
            var portable = exeAssets.FirstOrDefault(a =>
                a.Name.Contains("portable", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(portable.Url))
                return (portable.Name, portable.Url, portable.Size, false);

            var smallExe = exeAssets.FirstOrDefault(a => a.Size > 0 && a.Size <= 10 * 1024 * 1024);
            if (!string.IsNullOrEmpty(smallExe.Url))
                return (smallExe.Name, smallExe.Url, smallExe.Size, false);
        }

        // Single generic WinGah.exe fallback
        var first = exeAssets[0];
        return (first.Name, first.Url, first.Size, first.Size > 10 * 1024 * 1024);
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        if (IsBusy)
            return new UpdateCheckResult(false, AvailableUpdate is not null, AvailableUpdate, "در حال بررسی...");

        IsBusy = true;
        try
        {
            using var resp = await GetOrCreateHttpClient().GetAsync(LatestReleaseApiUrl, ct);
            if (!resp.IsSuccessStatusCode)
            {
                string err = (int)resp.StatusCode == 404
                    ? "هنوز ریلیزی در گیت‌هاب منتشر نشده است."
                    : $"خطا در ارتباط با گیت‌هاب (کد {(int)resp.StatusCode}).";
                return new UpdateCheckResult(false, false, null, err);
            }

            await using Stream stream = await resp.Content.ReadAsStreamAsync(ct);
            var dto = await JsonSerializer.DeserializeAsync<GitHubReleaseDto>(stream, cancellationToken: ct);
            if (dto is null || dto.Draft || dto.Prerelease || !TryParseTagVersion(dto.TagName, out Version remoteVersion))
            {
                return new UpdateCheckResult(false, false, null, "اطلاعات نسخه معتبر دریافت نشد.");
            }

            if (remoteVersion <= CurrentVersion)
            {
                AvailableUpdate = null;
                return new UpdateCheckResult(
                    true,
                    false,
                    null,
                    $"شما از آخرین نسخه ({PersianCalendarEngine.ToPersianDigits(CurrentVersionDisplay)}) استفاده می‌کنید.");
            }

            bool wantStandalone = IsCurrentRunningStandalone();
            var assetList = (dto.Assets ?? [])
                .Select(a => (a.Name, a.DownloadUrl, a.Size))
                .ToList();
            var matched = PickMatchingAsset(assetList, wantStandalone);

            var info = new UpdateReleaseInfo
            {
                Version = remoteVersion,
                TagName = dto.TagName,
                ReleaseName = string.IsNullOrWhiteSpace(dto.Name) ? dto.TagName : dto.Name,
                ReleaseUrl = string.IsNullOrWhiteSpace(dto.HtmlUrl) ? FallbackReleasesPage : dto.HtmlUrl,
                ReleaseNotes = CleanReleaseNotesPreview(dto.Body),
                AssetName = matched.Name,
                AssetDownloadUrl = matched.Url,
                AssetSizeBytes = matched.Size,
                IsStandaloneMatch = matched.IsStandalone
            };

            AvailableUpdate = info;
            string verFa = PersianCalendarEngine.ToPersianDigits(info.TagName.TrimStart('v', 'V'));
            return new UpdateCheckResult(
                true,
                true,
                info,
                $"نسخه جدید {verFa} آماده به‌روزرسانی است.");
        }
        catch (TaskCanceledException)
        {
            return new UpdateCheckResult(false, false, null, "زمان اتصال به گیت‌هاب به پایان رسید.");
        }
        catch
        {
            return new UpdateCheckResult(false, false, null, "اتصال به اینترنت یا گیت‌هاب برقرار نشد.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<UpdateApplyResult> DownloadAndApplyUpdateAsync(
        UpdateReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (IsBusy)
            return new UpdateApplyResult(false, "عملیات دیگری در حال انجام است.");

        if (string.IsNullOrWhiteSpace(release.AssetDownloadUrl))
        {
            OpenUrl(release.ReleaseUrl);
            return new UpdateApplyResult(false, "فایل اجرایی در ریلیز پیدا نشد؛ صفحه دانلود باز شد.");
        }

        string? currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe) ||
            Path.GetFileName(currentExe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            OpenUrl(release.ReleaseUrl);
            return new UpdateApplyResult(false, "در حالت اجرای توسعه‌دهنده صفحه ریلیز باز شد.");
        }

        // Verify target directory is writable before downloading
        string? targetDir = Path.GetDirectoryName(currentExe);
        if (string.IsNullOrWhiteSpace(targetDir) || !CanWriteToDirectory(targetDir))
        {
            OpenUrl(release.ReleaseUrl);
            return new UpdateApplyResult(false, "مسیر فعلی برنامه دسترسی نوشتن ندارد؛ صفحه ریلیز باز شد.");
        }

        IsBusy = true;
        try
        {
            string updateDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WinGah",
                "updates");
            Directory.CreateDirectory(updateDir);

            string downloadedExe = Path.Combine(updateDir, "WinGah_update.exe");
            if (File.Exists(downloadedExe)) File.Delete(downloadedExe);

            using var dlClient = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            dlClient.DefaultRequestHeaders.UserAgent.ParseAdd($"WinGah/{CurrentVersionDisplay}");

            using var resp = await dlClient.GetAsync(release.AssetDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            long totalBytes = resp.Content.Headers.ContentLength ?? release.AssetSizeBytes;
            await using (Stream src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(downloadedExe, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                byte[] buffer = new byte[81920];
                long downloaded = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    downloaded += read;
                    if (totalBytes > 0)
                        progress?.Report(Math.Clamp((double)downloaded / totalBytes * 100.0, 0, 100));
                }
            }

            // Validate downloaded executable (PE "MZ" signature & minimum size)
            var fi = new FileInfo(downloadedExe);
            if (!fi.Exists || fi.Length < 100_000 || !HasValidPeHeader(downloadedExe))
            {
                try { File.Delete(downloadedExe); } catch { }
                return new UpdateApplyResult(false, "فایل دانلودشده معتبر نبود؛ لطفاً مجدد تلاش کنید.");
            }

            if (release.AssetSizeBytes > 0 && Math.Abs(fi.Length - release.AssetSizeBytes) > 4096)
            {
                try { File.Delete(downloadedExe); } catch { }
                return new UpdateApplyResult(false, "دانلود فایل به‌طور کامل انجام نشد؛ لطفاً مجدد تلاش کنید.");
            }

            // Write clean silent updater batch script that waits for current PID exit, swaps exe, and relaunches
            string scriptPath = Path.Combine(updateDir, "apply_update.cmd");
            int pid = Environment.ProcessId;
            string script = BuildUpdaterScript(pid, downloadedExe, currentExe);
            File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var psi = new ProcessStartInfo("cmd.exe", $"/c \"\"{scriptPath}\"\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi);

            return new UpdateApplyResult(true, "به‌روزرسانی آماده است؛ برنامه در حال راه‌اندازی مجدد...");
        }
        catch (TaskCanceledException)
        {
            return new UpdateApplyResult(false, "دانلود به‌روزرسانی لغو شد.");
        }
        catch
        {
            return new UpdateApplyResult(false, "خطا در دانلود نسخه جدید از گیت‌هاب.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string BuildUpdaterScript(int pid, string downloadedExe, string targetExe)
    {
        string d = downloadedExe.Replace("\"", "\"\"");
        string t = targetExe.Replace("\"", "\"\"");
        return $"""
                @echo off
                chcp 65001 >nul
                set "PID={pid}"
                set "SRC={d}"
                set "DST={t}"
                set /a TRIES=0
                :wait_loop
                tasklist /FI "PID eq %PID%" /NH 2>nul | find "%PID%" >nul
                if %ERRORLEVEL%==0 (
                    set /a TRIES+=1
                    if %TRIES% GEQ 30 goto swap
                    ping -n 2 127.0.0.1 >nul
                    goto wait_loop
                )
                :swap
                set /a SWAPS=0
                :swap_loop
                ping -n 2 127.0.0.1 >nul
                move /y "%SRC%" "%DST%" >nul 2>&1
                if not errorlevel 1 goto launch
                copy /y "%SRC%" "%DST%" >nul 2>&1
                if not errorlevel 1 (
                    del /f /q "%SRC%" >nul 2>&1
                    goto launch
                )
                set /a SWAPS+=1
                if %SWAPS% LSS 6 goto swap_loop
                :launch
                start "" "%DST%"
                del /f /q "%~f0" >nul 2>&1
                """;
    }

    private static bool HasValidPeHeader(string filePath)
    {
        try
        {
            using var fs = File.OpenRead(filePath);
            int b0 = fs.ReadByte();
            int b1 = fs.ReadByte();
            return b0 == 'M' && b1 == 'Z';
        }
        catch
        {
            return false;
        }
    }

    private static bool CanWriteToDirectory(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, $".wingah_write_test_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string CleanReleaseNotesPreview(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        var lines = body
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim().TrimStart('#', '-', '*', '>', ' '))
            .Where(l => l.Length > 2 && !l.StartsWith("---"))
            .Take(3);
        return string.Join("\n", lines);
    }

    public static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }
}
