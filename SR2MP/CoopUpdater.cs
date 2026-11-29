using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SR2MP.Shared.Utils;

namespace SR2MP;

/// <summary>
/// Keeps everyone on the same co-op build. At startup it looks for a newer build in the co-op fork's
/// GitHub releases (tags named "coop-&lt;build&gt;" with an SR2MP.dll attached) and, if there is one,
/// the Multiplayer UI shows a warning with an "Update DLL and restart" button (see
/// MultiplayerUI.CoopUpdate). Nothing is downloaded until the player presses it.
/// Windows lets a loaded DLL be renamed but not overwritten, so the running one becomes
/// SR2MP.dll.old (removed on the next start) and the game restarts on the new one.
/// </summary>
internal static class CoopUpdater
{
    /// <summary>The GitHub repository ("owner/name") whose releases are the co-op builds.</summary>
    internal const string Repository = "CasperClarke/SlimeRancher2Multiplayer";

    private const string TagPrefix = "coop-";
    private const string AssetName = "SR2MP.dll";

    internal enum UpdateState
    {
        /// <summary>Not checked yet, checking, up to date, or the check failed: nothing to show.</summary>
        None,
        Available,
        Downloading,
        Restarting,
        Failed,
    }

    internal sealed record Release(long Build, string Tag, string DownloadUrl, string? Sha256);

    private static volatile UpdateState state;
    private static volatile Release? available;
    private static volatile string error = string.Empty;
    private static string dllPath = string.Empty;

    internal static UpdateState State => state;

    /// <summary>The newer release found at startup, if any.</summary>
    internal static Release? Available => available;

    /// <summary>Why the last update attempt failed.</summary>
    internal static string Error => error;

    internal static void Initialize()
    {
        SrLogger.LogMessage($"{BuildInfo.Name} co-op build {CoopBuildInfo.Build}");

        dllPath = GetDllPath();
        DeleteLeftovers();

        if (!Main.AutoUpdate)
        {
            SrLogger.LogMessage("Checking for co-op updates is turned off.");
            return;
        }

        Task.Run(CheckAsync);
    }

    /// <summary>Downloads and installs the available build, then restarts the game on it.</summary>
    internal static void StartUpdate()
    {
        var release = available;
        if (release == null || state is UpdateState.Downloading or UpdateState.Restarting)
            return;

        state = UpdateState.Downloading;
        Task.Run(() => UpdateAsync(release));
    }

    private static string GetDllPath()
    {
        var location = typeof(CoopUpdater).Assembly.Location;
        return !string.IsNullOrEmpty(location)
            ? location
            : Path.Combine(MelonLoader.Utils.MelonEnvironment.ModsDirectory, AssetName);
    }

    private static void DeleteLeftovers()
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

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SR2MP-Updater", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    private static async Task CheckAsync()
    {
        try
        {
            using var client = CreateClient();
            var json = await client.GetStringAsync($"https://api.github.com/repos/{Repository}/releases?per_page=30");
            var latest = FindLatest(json);

            if (latest == null || latest.Build <= CoopBuildInfo.Build)
            {
                SrLogger.LogMessage(latest == null
                    ? "No co-op builds have been released yet."
                    : $"Co-op build is up to date (latest release is {latest.Build}).");
                return;
            }

            SrLogger.LogMessage($"Co-op build {latest.Build} is available (this is {CoopBuildInfo.Build}).");
            available = latest;
            state = UpdateState.Available;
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
            SrLogger.LogWarning($"Co-op update check failed\n{ex}");
        }
    }

    private static async Task UpdateAsync(Release release)
    {
        try
        {
            SrLogger.LogMessage($"Downloading co-op build {release.Build}...");

            byte[] bytes;
            using (var client = CreateClient())
                bytes = await client.GetByteArrayAsync(release.DownloadUrl);

            if (!LooksValid(bytes, release.Sha256, out var problem))
                throw new InvalidDataException(problem);

            Install(bytes);
            SrLogger.LogMessage($"Installed co-op build {release.Build}; restarting the game.");
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Co-op update failed\n{ex}");
            error = ex switch
            {
                TaskCanceledException => "The download timed out.",
                HttpRequestException => $"Network error: {ex.Message}",
                _ => ex.Message,
            };
            state = UpdateState.Failed;
            return;
        }

        state = UpdateState.Restarting;
        MainThreadDispatcher.Instance.Enqueue(() => RestartOnMainThread(release));
    }

    // Starting a process from a background thread froze the whole game (the helper never started),
    // so the helper is started on the main thread through the shell, as StartupCheck opens links.
    private static void RestartOnMainThread(Release release)
    {
        try
        {
            SrLogger.LogMessage("Starting the restart helper...");
            StartRelauncher();
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not restart the game after the update\n{ex}");
            available = null;
            error = $"Build {release.Build} is installed, but the game could not restart itself. Please restart it.";
            state = UpdateState.Failed;
            return;
        }

        SrLogger.LogMessage("Restart helper started; closing the game.");
        Application.Quit();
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
            problem = "The download is not a DLL.";
            return false;
        }

        if (sha256 != null)
        {
            var actual = Convert.ToHexString(SHA256.HashData(bytes));
            if (!actual.Equals(sha256, StringComparison.OrdinalIgnoreCase))
            {
                problem = "The download is damaged (checksum mismatch).";
                return false;
            }
        }

        problem = string.Empty;
        return true;
    }

    private static void Install(byte[] bytes)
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

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ShellExecuteW(IntPtr hwnd, string operation, string file, string parameters, string directory, int showCmd);

    private const int SW_HIDE = 0;

    // How long the game gets to close by itself before the helper ends it.
    private const int QuitTimeoutSeconds = 60;

    /// <summary>
    /// Starts a hidden helper that waits for this game process to exit and then starts the game again
    /// with the same arguments. It inherits Steam's environment from the game, so the new game runs
    /// under Steam without going through the Steam client again. Main thread only.
    /// </summary>
    private static void StartRelauncher()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("The game's path is unknown.");
        var gameId = Environment.ProcessId;
        var argList = string.Join(",", Environment.GetCommandLineArgs().Skip(1).Select(QuotePowerShell));

        var script = new StringBuilder()
            .Append($"Wait-Process -Id {gameId} -Timeout {QuitTimeoutSeconds} -ErrorAction SilentlyContinue; ")
            .Append($"Stop-Process -Id {gameId} -Force -ErrorAction SilentlyContinue; ")
            .Append($"Wait-Process -Id {gameId} -ErrorAction SilentlyContinue; ")
            .Append($"Start-Process -FilePath {QuotePowerShell(exe)} ")
            .Append($"-WorkingDirectory {QuotePowerShell(Path.GetDirectoryName(exe)!)}")
            .Append(argList.Length > 0 ? $" -ArgumentList {argList}" : string.Empty)
            .ToString();

        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var parameters = "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand " +
                         Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

        var result = ShellExecuteW(IntPtr.Zero, "open", powershell, parameters, Path.GetDirectoryName(exe)!, SW_HIDE);
        if (result.ToInt64() <= 32)
            throw new InvalidOperationException($"The restart helper could not be started (error {result.ToInt64()}).");
    }

    private static string QuotePowerShell(string value) => "'" + value.Replace("'", "''") + "'";
}
