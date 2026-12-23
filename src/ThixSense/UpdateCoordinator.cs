using Avalonia.Threading;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;

namespace ThixSense;

/// <summary>
/// When to look for updates and what to do with one: check shortly after start and every 6 hours (when enabled),
/// install on its own with "full auto update", otherwise only point to it (tray, settings). A full auto update never restarts ThixSense
/// under the hands of a person and never cuts a measurement: while a log runs, or the window is open and was used in the last minutes, it
/// waits and tries again later (<see cref="UpdateService.DecideAutoInstall"/>). A version whose installation failed is not installed again
/// on its own, and a copy that cannot replace itself (macOS: run from the disk image) is told so once instead of downloading.
/// </summary>
internal static class UpdateCoordinator
{
    private static readonly DispatcherTimer Timer = new() { Interval = UpdateService.CheckInterval };

    /// <summary>How long the window has to be left alone before a full auto update installs while it is open; also the pause between two
    /// looks while it waits.</summary>
    private static readonly TimeSpan QuietTime = TimeSpan.FromMinutes(10);

    private static bool _isRetryScheduled;
    private static bool _isInstalling;
    private static int _toldBuild;

    /// <summary>Raised on the UI thread with the newest result.</summary>
    public static event EventHandler<UpdateCheckResult>? Checked;

    public static void Start()
    {
        if (!UpdateService.CanUpdate)
        {
            return;
        }

        Timer.Tick += async (_, _) => await CheckInBackgroundAsync();
        Timer.Start();

        // The first check waits a bit: the sign-in has more important things to do.
        DispatcherTimer.RunOnce(() => _ = CheckInBackgroundAsync(), TimeSpan.FromSeconds(45));
    }

    public static async Task<UpdateCheckResult> CheckAsync()
    {
        var result = await UpdateService.CheckAsync();
        Checked?.Invoke(null, result);
        return result;
    }

    /// <summary>
    /// Downloads and starts the installation, then ends ThixSense; the update starts it again - with its window when the update was asked
    /// for there (<paramref name="showWindow"/>) or the window was open, else quietly in the tray. A running log ends cleanly only on the way
    /// out, once the installer has started (its file and statistics are complete): a failed download leaves it running.
    /// </summary>
    public static async Task InstallAsync(UpdateManifest manifest, IProgress<double>? progress = null, bool showWindow = false)
    {
        if (_isInstalling)
        {
            throw new Core.Models.BusinessException(T("Das Update wird bereits installiert.", "The update is already being installed."));
        }

        _isInstalling = true;
        try
        {
            await UpdateService.DownloadAndStartInstallerAsync(manifest, progress, showWindowAfter: showWindow || App.Instance.IsMainWindowShown);
        }
        finally
        {
            _isInstalling = false;
        }

        App.Instance.ExitApplication(forUpdate: true);
    }

    private static async Task CheckInBackgroundAsync()
    {
        // The new version could not start while the display of a Mac sleeps: the update waits for it, and this one works through the night.
        if (MatDesktop.MatDisplay.PostponeUntilOn(CheckInBackgroundAsync))
        {
            return;
        }

        var settings = SettingsService.Get();
        if (!settings.CheckForUpdates || _isInstalling)
        {
            return;
        }

        try
        {
            var result = await CheckAsync();
            if (result is { IsBlocked: true, Manifest: { } blocked })
            {
                TellOnce(blocked, T("Update nicht möglich", "Update not possible"), result.Message);
                return;
            }

            if (result is not { IsUpdateAvailable: true, Manifest: { } manifest } || !settings.InstallUpdatesAutomatically)
            {
                return;
            }

            var isWindowInUse = App.Instance.IsMainWindowShown && App.Instance.MainWindow is { } window && DateTime.UtcNow - window.LastActivity < QuietTime;
            switch (UpdateService.DecideAutoInstall(manifest, isWindowInUse))
            {
                case AutoInstallDecision.SkipFailedVersion:
                    Log.Info($"Full auto update: {manifest.Version} failed to install before, it is not installed again on its own");
                    TellOnce(manifest, T("Update fehlgeschlagen", "Update failed"),
                        F("ThixSense {0} ließ sich nicht installieren und wird nicht von selbst erneut versucht. Erneut versuchen: Einstellungen › Updates.",
                            "ThixSense {0} could not be installed and is not tried again on its own. To try again: Settings › Updates.", manifest.Version));
                    return;
                case AutoInstallDecision.WaitWhileLogging:
                    Log.Info($"Full auto update: {manifest.Version} waits until the running log ends");
                    RetryLater();
                    return;
                case AutoInstallDecision.WaitWhileWindowInUse:
                    Log.Info($"Full auto update: {manifest.Version} waits while the window is in use");
                    RetryLater();
                    return;
            }

            Log.Info($"Full auto update: installing {manifest.Version}");
            await InstallAsync(manifest);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or Core.Models.BusinessException)
        {
            Log.Warning($"Automatic update failed: {exception.Message}");
        }
        catch (Exception exception)
        {
            // a timer callback: nothing may escape, but nothing may pass unnoticed either
            Log.Error("Automatic update failed", exception);
        }
    }

    /// <summary>One more look after <see cref="QuietTime"/> – only one is ever pending (the 6-hour timer would otherwise start another chain).</summary>
    private static void RetryLater()
    {
        if (_isRetryScheduled)
        {
            return;
        }

        _isRetryScheduled = true;
        DispatcherTimer.RunOnce(() =>
        {
            _isRetryScheduled = false;
            _ = CheckInBackgroundAsync();
        }, QuietTime);
    }

    /// <summary>A notification about a version that cannot be installed on its own – once per version and run, never at every check.</summary>
    private static void TellOnce(UpdateManifest manifest, string title, string text)
    {
        if (_toldBuild == manifest.BuildNumber)
        {
            return;
        }

        _toldBuild = manifest.BuildNumber;
        App.Instance.Notify(title, text, isWarning: true, navigate: window => window.ShowSettings(Pages.SettingsPage.UpdatesTab));
    }
}
