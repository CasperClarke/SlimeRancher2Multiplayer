using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using SR2MP.Shared.Utils;

namespace SR2MP;

/// <summary>
/// Keeps everyone on the same co-op build. At startup it looks for a newer build in the co-op fork's
/// GitHub releases (tags named "coop-&lt;build&gt;" with an SR2MP.dll attached), downloads it and puts it
/// in place of this DLL. Windows lets a loaded DLL be renamed but not overwritten, so the running one
/// becomes SR2MP.dll.old (removed on the next start) and the new one is used after a restart.
/// </summary>
internal static class CoopUpdater
{
    /// <summary>The GitHub repository ("owner/name") whose releases are the co-op builds.</summary>
    internal const string Repository = "CasperClarke/SlimeRancher2Multiplayer";

    private const string TagPrefix = "coop-";
    private const string AssetName = "SR2MP.dll";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    private const uint MB_OK = 0x00000000;
    private const uint MB_YESNO = 0x00000004;
    private const uint MB_ICON_INFORMATION = 0x00000040;
    private const uint MB_ICON_WARNING = 0x00000030;
    private const int ID_YES = 6;

    internal static void Initialize()
    {
        SrLogger.LogMessage($"{BuildInfo.Name} co-op build {CoopBuildInfo.Build}");

        var dllPath = GetDllPath();
        DeleteLeftovers(dllPath);

        if (!Main.AutoUpdate)
        {
            SrLogger.LogMessage("Automatic updates are turned off.");
            return;
        }

        Task.Run(() => CheckAsync(dllPath));
    }

    private static string GetDllPath()
    {
        var location = typeof(CoopUpdater).Assembly.Location;
        return !string.IsNullOrEmpty(location)
            ? location
            : Path.Combine(MelonLoader.Utils.MelonEnvironment.ModsDirectory, AssetName);
    }

    private static void DeleteLeftovers(string dllPath)
    {
        foreach (var leftover in new[] { dllPath + ".old", dllPath + ".download" })
        {
            try
            {
                if (File.Exists(leftover))
                    File.Delete(leftover);
            }
            catch (Exception ex)
            {
                SrLogger.LogDebug($"Could not delete {leftover}: {ex.Message}");
            }
        }
    }

    private sealed record Release(long Build, string Tag, string DownloadUrl, string? Sha256);

    private static async Task CheckAsync(string dllPath)
    {
        try
        {
            // ReSharper disable once ShortLivedHttpClient
            using var client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SR2MP-Updater", "1.0"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            var json = await client.GetStringAsync($"https://api.github.com/repos/{Repository}/releases?per_page=30");
            var latest = FindLatest(json);

            if (latest == null || latest.Build <= CoopBuildInfo.Build)
            {
                SrLogger.LogMessage(latest == null
                    ? "No co-op builds have been released yet."
                    : $"Co-op build is up to date (latest release is {latest.Build}).");
                return;
            }

            SrLogger.LogMessage($"Downloading co-op build {latest.Build} (this is {CoopBuildInfo.Build})...");
            var bytes = await client.GetByteArrayAsync(latest.DownloadUrl);

            if (!LooksValid(bytes, latest.Sha256, out var problem))
            {
                SrLogger.LogWarning($"Co-op build {latest.Build} was not installed: {problem}");
                return;
            }

            Install(dllPath, bytes);
            SrLogger.LogMessage($"Installed co-op build {latest.Build}; it is used after a restart.");

            var answer = MessageBoxW(IntPtr.Zero,
                $"{BuildInfo.Name} was updated to co-op build {latest.Build}.\n\n" +
                "Restart the game to use it. Until then you can't join players on the new build.\n\n" +
                "Close the game now?",
                "SR2MP – Update Installed",
                MB_YESNO | MB_ICON_INFORMATION);

            if (answer == ID_YES)
                QuitOnMainThread();
        }
        catch (TaskCanceledException)
        {
            SrLogger.LogWarning("Co-op update check timed out");
        }
        catch (HttpRequestException ex)
        {
            SrLogger.LogWarning($"Co-op update check failed: network error\n{ex.Message}");
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Co-op update failed\n{ex}");

            MessageBoxW(IntPtr.Zero,
                $"{BuildInfo.Name} found an update but could not install it:\n{ex.Message}\n\n" +
                $"You can download SR2MP.dll yourself from github.com/{Repository}/releases",
                "SR2MP – Update Failed",
                MB_OK | MB_ICON_WARNING);
        }
    }

    private static Release? FindLatest(string json)
    {
        Release? best = null;

        using var doc = JsonDocument.Parse(json);
        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean())
                continue;

            var tag = release.GetProperty("tag_name").GetString() ?? string.Empty;
            if (!tag.StartsWith(TagPrefix, StringComparison.Ordinal) || !long.TryParse(tag[TagPrefix.Length..], out var build))
                continue;

            if (best != null && build <= best.Build)
                continue;

            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != AssetName)
                    continue;

                // GitHub reports "sha256:<hex>" for assets uploaded since mid-2025.
                string? sha = null;
                if (asset.TryGetProperty("digest", out var digest) && digest.ValueKind == JsonValueKind.String)
                {
                    var value = digest.GetString() ?? string.Empty;
                    if (value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                        sha = value["sha256:".Length..];
                }

                best = new Release(build, tag, asset.GetProperty("browser_download_url").GetString()!, sha);
                break;
            }
        }

        return best;
    }

    private static bool LooksValid(byte[] bytes, string? sha256, out string problem)
    {
        if (bytes.Length < 1024 || bytes[0] != 'M' || bytes[1] != 'Z')
        {
            problem = "the download is not a DLL";
            return false;
        }

        if (sha256 != null)
        {
            var actual = Convert.ToHexString(SHA256.HashData(bytes));
            if (!actual.Equals(sha256, StringComparison.OrdinalIgnoreCase))
            {
                problem = "the download is damaged (checksum mismatch)";
                return false;
            }
        }

        problem = string.Empty;
        return true;
    }

    private static void Install(string dllPath, byte[] bytes)
    {
        var download = dllPath + ".download";
        var old = dllPath + ".old";

        File.WriteAllBytes(download, bytes);

        // The running DLL can't be overwritten, but it can be moved out of the way.
        File.Move(dllPath, old, true);
        try
        {
            File.Move(download, dllPath);
        }
        catch
        {
            File.Move(old, dllPath, true);
            throw;
        }
    }

    private static void QuitOnMainThread()
    {
        var dispatcher = MainThreadDispatcher.Instance;
        if (dispatcher)
            dispatcher.Enqueue(Application.Quit);
        else
            SrLogger.LogWarning("Could not close the game for the update; please restart it.");
    }
}
