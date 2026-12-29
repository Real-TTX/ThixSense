using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Core.Business;

/// <summary>One downloadable file of a version (Windows setup, zipped Mac app).</summary>
public sealed record UpdatePackage(
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("sha256")] string Sha256);

/// <summary>
/// The manifest CI publishes next to the packages in the rolling release of a channel.
/// <see cref="Setup"/>/<see cref="Sha256"/> are the Windows setup (read by every Windows version since 0.1);
/// <see cref="Packages"/> holds one package per platform ("win-x64", "osx-arm64", "osx-x64").
/// </summary>
public sealed record UpdateManifest(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("channel")] string Channel,
    [property: JsonPropertyName("buildNumber")] int BuildNumber,
    [property: JsonPropertyName("setup")] string Setup,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("publishedAt")] DateTimeOffset PublishedAt,
    [property: JsonPropertyName("packages")] Dictionary<string, UpdatePackage>? Packages = null);

/// <summary>
/// What an update check found. <see cref="IsBlocked"/>: a newer version exists (<see cref="Manifest"/>), but this copy cannot replace itself
/// (<see cref="UpdateService.InstallBlocker"/>; <see cref="Message"/> says why and what to do) – it is not offered for installation.
/// </summary>
public sealed record UpdateCheckResult(bool IsUpdateAvailable, string Message, UpdateManifest? Manifest = null, bool IsBlocked = false);

/// <summary>What a full auto update does with an available version now.</summary>
public enum AutoInstallDecision
{
    /// <summary>Install it now.</summary>
    Install,

    /// <summary>A log runs: wait until it ends (an update never cuts a measurement).</summary>
    WaitWhileLogging,

    /// <summary>Somebody works in the window: wait until it is quiet.</summary>
    WaitWhileWindowInUse,

    /// <summary>This version was handed to the installer before and the old version came back: never again on its own (only by hand).</summary>
    SkipFailedVersion,
}

/// <summary>
/// Over-the-air updates from GitHub releases. Each channel has one rolling release whose files every build
/// replaces: "release-channel" (branch main) and "nightly-channel" (branch dev). A build only looks at its own channel;
/// local builds never update themselves.
///
/// Windows: the package is the new ThixSense.exe itself, started with "--update" (InstallService): it ends the running
/// ThixSense, replaces the program file and starts ThixSense again in the tray.
/// macOS: the package is the zipped ThixSense.app; a small script replaces the bundle once ThixSense has ended and
/// opens it again in the tray. The user data stays as it is on both.
/// </summary>
public static class UpdateService
{
    public const string ManifestFileName = "thixsense-update.json";

    /// <summary>The Windows program started by an update installs itself silently (InstallService).</summary>
    public const string WindowsUpdateArgument = "--update";

    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    private static HttpClient Http = CreateHttpClient();

    public static DateTimeOffset? LastCheck { get; private set; }

    public static UpdateCheckResult? LastResult { get; private set; }

    /// <summary>The package name of this platform: win-x64, osx-arm64 or osx-x64.</summary>
    public static string PlatformKey { get; } =
        (OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux") + "-" +
        (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64");

    public static string ReleaseTag(string channel) => $"{channel}-channel";

    public static string ManifestUrl(string channel) =>
        $"https://github.com/{AppInfo.Repository}/releases/download/{ReleaseTag(channel)}/{ManifestFileName}";

    public static string ReleasePageUrl(string channel) =>
        $"https://github.com/{AppInfo.Repository}/releases/tag/{ReleaseTag(channel)}";

    /// <summary>
    /// This build looks for updates: a release or nightly build, not switched off by the policy, on Windows or as a Mac app bundle (not when
    /// started with "dotnet run"). Whether it can also replace itself where it is says <see cref="InstallBlocker"/>.
    /// </summary>
    public static bool CanUpdate => !AppInfo.IsLocalBuild && !AccessPolicy.AreUpdatesDisabled && !LauncherLink.IsManaged &&
                                    (OperatingSystem.IsWindows() || (OperatingSystem.IsMacOS() && MacAppBundle.Current is not null) ||
                                     (OperatingSystem.IsLinux() && LinuxApp.Current is not null));

    /// <summary>
    /// Why this copy cannot replace itself (macOS: run from the disk image, moved away by App Translocation, a folder this account may not
    /// write), in words with what to do – or null. Checked before anything is downloaded: an update that cannot be installed is not offered.
    /// </summary>
    public static string? InstallBlocker => OperatingSystem.IsMacOS() && MacAppBundle.Current is { } bundle ? MacAppBundle.ReplaceBlocker(bundle) : null;

    public static async Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        AccessPolicy.EnsureUpdatesAllowed();
        if (AppInfo.IsLocalBuild)
        {
            return Remember(new UpdateCheckResult(false, T("Lokaler Build – keine automatischen Updates.", "Local build – no automatic updates.")));
        }

        try
        {
            var manifest = await Http.GetFromJsonAsync<UpdateManifest>(ManifestUrl(AppInfo.Channel), cancellationToken);
            if (manifest is null)
            {
                return Remember(new UpdateCheckResult(false, T("Update-Information ist leer.", "The update information is empty.")));
            }

            ForgetFinishedInstalls(AppInfo.BuildNumber);
            if (!IsNewer(manifest, AppInfo.Channel, AppInfo.BuildNumber))
            {
                return Remember(new UpdateCheckResult(false, T("ThixSense ist aktuell.", "ThixSense is up to date.")));
            }

            if (PackageFor(manifest, PlatformKey) is null)
            {
                return Remember(new UpdateCheckResult(false, F("Version {0} gibt es noch nicht für dieses System ({1}).", "Version {0} is not available for this system yet ({1}).", manifest.Version, PlatformKey)));
            }

            return Remember(InstallBlocker is { } blocker
                ? new UpdateCheckResult(false, F("Version {0} ist verfügbar. {1}", "Version {0} is available. {1}", manifest.Version, blocker), manifest, IsBlocked: true)
                : new UpdateCheckResult(true, F("Version {0} ist verfügbar.", "Version {0} is available.", manifest.Version), manifest));
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Log.Warning($"Update check failed: {exception.Message}");
            return Remember(new UpdateCheckResult(false, T("Update-Prüfung fehlgeschlagen – keine Verbindung zu GitHub?", "Update check failed – no connection to GitHub?")));
        }
    }

    /// <summary>Same channel and a higher build number (build numbers only grow).</summary>
    public static bool IsNewer(UpdateManifest manifest, string channel, int buildNumber) =>
        string.Equals(manifest.Channel, channel, StringComparison.OrdinalIgnoreCase) && manifest.BuildNumber > buildNumber;

    /// <summary>The package of a platform; Windows falls back to the setup fields of older manifests.</summary>
    public static UpdatePackage? PackageFor(UpdateManifest manifest, string platformKey)
    {
        if (manifest.Packages?.TryGetValue(platformKey, out var package) == true)
        {
            return package;
        }

        return platformKey.StartsWith("win-", StringComparison.Ordinal) && manifest.Setup.Length > 0
            ? new UpdatePackage(manifest.Setup, manifest.Sha256)
            : null;
    }

    /// <summary>
    /// What a full auto update does with <paramref name="manifest"/> now: never while a log runs (it waits until the log ends – the person's
    /// measurement is never cut), not while somebody works in the window (<paramref name="isWindowInUse"/>), and never again on its own for a
    /// version whose installation failed before (<see cref="HasInstallFailed"/>: else a copy that cannot replace itself would download and
    /// restart in a loop). Installing by hand (Einstellungen › Updates) is always possible.
    /// </summary>
    public static AutoInstallDecision DecideAutoInstall(UpdateManifest manifest, bool isWindowInUse)
    {
        if (HasInstallFailed(manifest))
        {
            return AutoInstallDecision.SkipFailedVersion;
        }

        if (LogService.IsRunning)
        {
            return AutoInstallDecision.WaitWhileLogging;
        }

        return isWindowInUse ? AutoInstallDecision.WaitWhileWindowInUse : AutoInstallDecision.Install;
    }

    /// <summary>
    /// This version was handed to its installer (the marker of <see cref="DownloadAndStartInstallerAsync"/>), and yet an older build runs: the
    /// installation failed (macOS: the bundle could not be swapped; Windows: the "--update" program could not replace the program file) and
    /// the old version was started again.
    /// </summary>
    public static bool HasInstallFailed(UpdateManifest manifest) =>
        manifest.BuildNumber > AppInfo.BuildNumber && File.Exists(InstallMarker(manifest.BuildNumber));

    /// <summary>
    /// Downloads the new version, checks its SHA-256 and starts its installation. The caller ends the application
    /// right afterwards (Windows: the update would end it anyway; macOS: the bundle is replaced once it has ended).
    /// A copy that cannot replace itself (<see cref="InstallBlocker"/>) refuses before anything is downloaded.
    /// </summary>
    public static async Task DownloadAndStartInstallerAsync(UpdateManifest manifest, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default, bool showWindowAfter = false)
    {
        AccessPolicy.EnsureUpdatesAllowed();
        // every build replaces the package of the rolling channel: the manifest of an earlier check may name one that is gone
        manifest = await FreshManifestAsync(manifest, cancellationToken);
        if (InstallBlocker is { } blocker)
        {
            throw new BusinessException(blocker);
        }

        var package = PackageFor(manifest, PlatformKey);
        if (package is null || !IsSafeFileName(package.File))
        {
            throw new BusinessException(T("Die Update-Information ist ungültig.", "The update information is not valid."));
        }

        Directory.CreateDirectory(AppPaths.UpdateDirectory);
        var packagePath = Path.Combine(AppPaths.UpdateDirectory, package.File);
        var url = $"https://github.com/{AppInfo.Repository}/releases/download/{ReleaseTag(manifest.Channel)}/{package.File}";

        using (var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? 0;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var target = File.Create(packagePath);
            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                received += read;
                if (total > 0)
                {
                    progress?.Report((double)received / total);
                }
            }
        }

        // Hashing and starting the new program run off the calling (UI) thread: Windows checks a freshly downloaded,
        // unsigned program (Defender / SmartScreen) inside CreateProcess, which took 20 s once and froze the window.
        var hash = await Task.Run(() => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(packagePath))), cancellationToken);
        if (!string.Equals(hash, package.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(packagePath);
            // replaced by a newer build while it downloaded: that one (its build number is higher, so this ends)
            if (await NewerManifestAsync(manifest, cancellationToken) is { } newer)
            {
                await DownloadAndStartInstallerAsync(newer, progress, cancellationToken, showWindowAfter);
                return;
            }

            throw new BusinessException(T("Das heruntergeladene Update ist beschädigt (Prüfsumme stimmt nicht).", "The downloaded update is damaged (the checksum does not match)."));
        }

        Log.Info($"Starting update to {manifest.Version}");
        // Before the new program starts: on Windows it ends this one at once.
        if (showWindowAfter)
        {
            ShowWindowAfterUpdate();
        }

        RememberHandedOver(manifest);
        try
        {
            await StartInstallerAsync(packagePath, cancellationToken);
        }
        catch
        {
            File.Delete(InstallMarker(manifest.BuildNumber)); // nothing was handed over: a later check may try again
            throw;
        }
    }

    private static async Task StartInstallerAsync(string packagePath, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsLinux())
        {
            await Task.Run(() =>
            {
                if (OperatingSystem.IsLinux())
                {
                    LinuxApp.StartReplacement(packagePath, AppPaths.UpdateDirectory, Path.Combine(AppPaths.LogDirectory, "update.log"), "--tray");
                }
            }, cancellationToken);
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            await Task.Run(() =>
            {
                if (OperatingSystem.IsMacOS())
                {
                    MacAppBundle.StartReplacement(packagePath); // unpacking takes a moment: not on the UI thread
                }
            }, cancellationToken);
            return;
        }

        var started = Stopwatch.StartNew();
        await Task.Run(() => Process.Start(new ProcessStartInfo(packagePath, WindowsUpdateArgument)
        {
            UseShellExecute = false,
            WorkingDirectory = AppPaths.UpdateDirectory,
        })?.Dispose(), cancellationToken);
        if (started.Elapsed > TimeSpan.FromSeconds(2))
        {
            Log.Info($"Starting the update took {started.Elapsed.TotalSeconds:0} s (virus scan of the new program)");
        }
    }

    /// <summary>
    /// The update was asked for in the window (or the window was open): the ThixSense the update starts again shows its window instead of
    /// waiting in the tray. A marker in the update folder carries this over the restart (the restart itself always says "--tray").
    /// </summary>
    public static void ShowWindowAfterUpdate()
    {
        Directory.CreateDirectory(AppPaths.UpdateDirectory);
        File.WriteAllText(ShowMarker, DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>True once after an update that should show the window (a marker older than 15 minutes is stale); the marker goes.</summary>
    public static bool TakeShowWindowAfterUpdate()
    {
        if (!File.Exists(ShowMarker))
        {
            return false;
        }

        try
        {
            var written = File.GetLastWriteTimeUtc(ShowMarker);
            File.Delete(ShowMarker);
            return DateTime.UtcNow - written < TimeSpan.FromMinutes(15);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string ShowMarker => Path.Combine(AppPaths.UpdateDirectory, "show-window-after-update");

    private const string InstallMarkerPrefix = "install-started-";

    private static string InstallMarker(int buildNumber) =>
        Path.Combine(AppPaths.UpdateDirectory, InstallMarkerPrefix + buildNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// A marker in the update folder: this version was handed to its installer. Should this old version start again, the installation failed
    /// (<see cref="HasInstallFailed"/>).
    /// </summary>
    internal static void RememberHandedOver(UpdateManifest manifest)
    {
        Directory.CreateDirectory(AppPaths.UpdateDirectory);
        File.WriteAllText(InstallMarker(manifest.BuildNumber), manifest.Version);
    }

    /// <summary>The markers of versions this build has reached are done with: the update took.</summary>
    internal static void ForgetFinishedInstalls(int runningBuild)
    {
        if (!Directory.Exists(AppPaths.UpdateDirectory))
        {
            return;
        }

        foreach (var marker in Directory.EnumerateFiles(AppPaths.UpdateDirectory, InstallMarkerPrefix + "*"))
        {
            if (int.TryParse(Path.GetFileName(marker)[InstallMarkerPrefix.Length..], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var build) && build > runningBuild)
            {
                continue;
            }

            try
            {
                File.Delete(marker);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"Update marker {Path.GetFileName(marker)} could not be removed: {exception.Message}");
            }
        }
    }

    /// <summary>
    /// The manifest of the channel as it is now when it names a newer build for this system than <paramref name="manifest"/>, else
    /// <paramref name="manifest"/>. The rolling release puts every build under the same address and replaces the package there; the manifest
    /// of the last check may be hours old, and its checksum no longer matches the package: every update then failed with "Prüfsumme stimmt
    /// nicht" until the next check 6 hours later (the same as in the launcher, 6 December 2026). A manifest that cannot be read now leaves
    /// <paramref name="manifest"/>.
    /// </summary>
    internal static async Task<UpdateManifest> FreshManifestAsync(UpdateManifest manifest, CancellationToken cancellationToken) =>
        await NewerManifestAsync(manifest, cancellationToken) ?? manifest;

    /// <summary>The manifest of the channel now when it names a newer build than <paramref name="manifest"/> with a package for this system; else null.</summary>
    internal static async Task<UpdateManifest?> NewerManifestAsync(UpdateManifest manifest, CancellationToken cancellationToken)
    {
        try
        {
            var now = await Http.GetFromJsonAsync<UpdateManifest>(ManifestUrl(manifest.Channel), cancellationToken);
            if (now is not null && IsNewer(now, manifest.Channel, manifest.BuildNumber) && PackageFor(now, PlatformKey) is not null)
            {
                Log.Info($"Update {manifest.Version} was replaced by {now.Version} in the channel: downloading that one");
                return now;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or System.Text.Json.JsonException ||
                                          exception is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            Log.Warning($"The update manifest could not be read again: {exception.Message}");
        }

        return null;
    }

    /// <summary>Tests answer the requests of the updater themselves (a rolling channel with a new build); disposing restores the client.</summary>
    internal static IDisposable UseHttpHandlerForTests(HttpMessageHandler handler)
    {
        var before = Http;
        Http = new HttpClient(handler);
        return new HttpRestore(before);
    }

    private sealed class HttpRestore(HttpClient before) : IDisposable
    {
        public void Dispose() => Http = before;
    }

    internal static bool IsSafeFileName(string fileName) =>
        fileName.Length > 0 &&
        (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)) &&
        fileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !fileName.Contains("..") && !fileName.Contains('/') && !fileName.Contains('\\');

    private static UpdateCheckResult Remember(UpdateCheckResult result)
    {
        LastCheck = DateTimeOffset.Now;
        LastResult = result;
        return result;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"ThixSense/{AppInfo.BuildNumber}");
        return client;
    }
}
