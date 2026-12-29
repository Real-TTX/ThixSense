using Microsoft.Win32;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors.Windows;
using ThixSense.Core.Sensors.Windows.Native;

namespace ThixSense.Tests;

/// <summary>
/// Setup, autostart and updates. Nothing here touches the real program folder, registry values, LaunchAgents or the sensor service (its state is
/// scripted, its jobs answer without UAC).
/// </summary>
public sealed class PlatformTests : IDisposable
{
    private readonly TestData _data = new();

    public PlatformTests()
    {
        // no sensor service on this computer, as far as the tests know
        SensorServiceManager.FactsForTests = () => new SensorServiceFacts(ServiceRunState.NotInstalled, null, null, null, null, false);
    }

    public void Dispose()
    {
        SensorServiceManager.FactsForTests = null;
        ElevationService.LauncherForTests = null;
        if (OperatingSystem.IsWindows())
        {
            InstallService.UseLocationsForTests(null);
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\ThixSenseTests", throwOnMissingSubKey: false);
        }

        AutostartService.UseLaunchAgentFolderForTests(null);
        AutostartService.UseInMemoryEntry(null);
        InstallerOptions.UseConfigForTests(null);
        AppInfo.Pin(null);
        _data.Dispose();
    }

    [Fact]
    public void The_setup_installs_into_the_program_folder_and_uninstalls_everything()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var program = Path.Combine(_data.Folder, "Programs", "ThixSense");
        var shortcuts = Path.Combine(_data.Folder, "StartMenu");
        InstallService.UseLocationsForTests(program, shortcuts, @"Software\ThixSenseTests\Uninstall");
        var source = Path.Combine(_data.Folder, "Downloads", "ThixSenseSetup.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        File.WriteAllBytes(source, new byte[1024 * 8]);

        AutostartService.UseInMemoryEntry(false);
        var steps = new List<string>();
        InstallService.Install(source, new InstallChoices(DesktopShortcut: true, Autostart: false), steps.Add);

        Assert.True(File.Exists(InstallService.InstalledExecutable));
        Assert.True(File.Exists(InstallService.StartMenuShortcut));
        Assert.True(File.Exists(InstallService.DesktopShortcut));
        Assert.True(InstallService.IsInstalled);
        Assert.Equal(AppInfo.Version, InstallService.InstalledVersion);
        Assert.Contains("Installation abgeschlossen", steps);
        Assert.False(AutostartService.IsEnabled());
        Assert.True(SettingsService.Get().InstallUpdatesAutomatically, "not given: the default of installer.json");
        Assert.True(SettingsService.Get().MinimizeToTray, "not given: the default of installer.json");

        // An update keeps the shortcuts as they are; a given option changes it.
        InstallService.Install(source, null, _ => { });
        Assert.True(File.Exists(InstallService.DesktopShortcut));
        Assert.False(AutostartService.IsEnabled());
        InstallService.Install(source, new InstallChoices(Autostart: true, AutomaticUpdates: false, MinimizeToTray: false), _ => { });
        Assert.True(AutostartService.IsEnabled());
        Assert.False(SettingsService.Get().InstallUpdatesAutomatically);
        Assert.False(SettingsService.Get().MinimizeToTray);
        Assert.False(InstallerOptions.Current().MinimizeToTray);
        Assert.True(File.Exists(InstallService.DesktopShortcut));
        Assert.Equal((true, true, false), (InstallerOptions.Current().DesktopShortcut, InstallerOptions.Current().Autostart, InstallerOptions.Current().AutomaticUpdates));

        var removeLater = InstallService.Uninstall(deleteUserData: false, _ => { });
        Assert.False(removeLater);
        Assert.False(InstallService.IsInstalled);
        Assert.False(File.Exists(InstallService.StartMenuShortcut));
        Assert.False(Directory.Exists(program));
        Assert.True(Directory.Exists(AppPaths.DataDirectory), "the alerts, logs and settings stay unless the user deletes them");
        Assert.False(AutostartService.IsEnabled());
    }

    [Fact]
    public void Uninstalling_removes_the_sensor_service_too_and_goes_on_when_the_prompt_is_declined()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var program = Path.Combine(_data.Folder, "Programs", "ThixSense");
        InstallService.UseLocationsForTests(program, Path.Combine(_data.Folder, "StartMenu"), @"Software\ThixSenseTests\Uninstall");
        var source = Path.Combine(_data.Folder, "Downloads", "ThixSenseSetup.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        File.WriteAllBytes(source, new byte[1024]);
        AutostartService.UseInMemoryEntry(false);

        // the service runs with ThixSense's PawnIO: one elevated job removes it while the program file is still there
        SensorServiceManager.FactsForTests = () => new SensorServiceFacts(ServiceRunState.Running, ServiceAvailability.NoAnswer, null, null, new Version(2, 2, 0), true);
        var installedExecutable = InstallService.InstalledExecutable;
        var jobs = new List<ElevatedJobKind>();
        ElevationService.ForTests = job =>
        {
            jobs.Add(job.Kind);
            Assert.True(File.Exists(installedExecutable), "the job runs the program: it still exists");
            return new ElevatedResult(true, "Der Sensordienst ist entfernt. PawnIO ist entfernt.");
        };
        InstallService.Install(source, new InstallChoices(DesktopShortcut: false, Autostart: false), _ => { });
        var steps = new List<string>();
        InstallService.Uninstall(deleteUserData: false, steps.Add);
        Assert.Equal([ElevatedJobKind.UninstallSensorService], jobs);
        Assert.Contains("Der Sensordienst ist entfernt. PawnIO ist entfernt.", steps);
        Assert.False(InstallService.IsInstalled);

        // the UAC prompt declined: said so, and ThixSense is uninstalled all the same
        ElevationService.ForTests = null;
        ElevationService.LauncherForTests = (_, _) => throw new System.ComponentModel.Win32Exception(ElevationService.DeclinedCode);
        InstallService.Install(source, new InstallChoices(DesktopShortcut: false, Autostart: false), _ => { });
        steps.Clear();
        Assert.False(InstallService.Uninstall(deleteUserData: false, steps.Add));
        Assert.Contains(steps, step => step.StartsWith("Sensordienst nicht entfernt: Abgebrochen", StringComparison.Ordinal));
        Assert.False(InstallService.IsInstalled);
        Assert.False(Directory.Exists(program));

        // the assistant says that the service goes too, for every account
        Assert.Contains("Sensordienst", ThixSense.Setup.ThixSenseSetup.UninstallText(removesSensorService: true));
        Assert.Contains("alle Benutzer", ThixSense.Setup.ThixSenseSetup.UninstallText(removesSensorService: true));
        Assert.DoesNotContain("Sensordienst", ThixSense.Setup.ThixSenseSetup.UninstallText(removesSensorService: false));
    }

    [Fact]
    public void The_command_line_carries_the_install_options_and_refuses_what_it_does_not_know()
    {
        var request = InstallerOptions.Parse(["--quiet", "--desktop-shortcut=yes", "--autostart=no", "--automatic-updates=Nein", "--start"]);
        Assert.Equal(SetupAction.Install, request.Action);
        Assert.True(request.Start);
        Assert.Equal((true, false, false), (request.Choices.DesktopShortcut, request.Choices.Autostart, request.Choices.AutomaticUpdates));
        Assert.Null(request.Choices.FileTypes);
        Assert.Equal(["--desktop-shortcut=yes", "--autostart=no", "--automatic-updates=no"], InstallerOptions.ToArguments(request.Choices));
        Assert.Equal(SetupAction.Update, InstallerOptions.Parse(["--update", "--autostart=yes"]).Action);
        Assert.False(InstallerOptions.Parse(["--configure", "--minimize-to-tray=no"]).Choices.MinimizeToTray);
        Assert.True(InstallerOptions.Parse(["--quiet", "--minimize-to-tray=yes"]).Choices.MinimizeToTray);
        Assert.Equal(["--minimize-to-tray=yes"], InstallerOptions.ToArguments(new InstallChoices(MinimizeToTray: true)));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--minimize-to-tray=vielleicht"]));
        Assert.Empty(InstallerOptions.Parse(["--configure", "--file-types=none"]).Choices.FileTypes!);
        Assert.Empty(InstallerOptions.Parse(["--quiet", "--file-types=default"]).Choices.FileTypes!);
        Assert.Equal(SetupAction.Uninstall, InstallerOptions.Parse(["--uninstall", "--quiet"]).Action);

        // the start at sign-in ("--autostart" without a value) and the other arguments of the app are no setup
        Assert.Equal(SetupAction.None, InstallerOptions.Parse([AutostartService.StartupArgument]).Action);
        Assert.Equal(SetupAction.None, InstallerOptions.Parse(["--tray"]).Action);

        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--autostart=vielleicht"]));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--file-types=.txt"]));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--color=blue"]));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--tray", "--autostart=yes"]));
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--uninstall", "--desktop-shortcut=no"]));

        InstallerOptions.UseConfigForTests(InstallerOptions.Config with { DesktopShortcut = null });
        Assert.Throws<BusinessException>(() => InstallerOptions.Parse(["--quiet", "--desktop-shortcut=yes"]));
    }

    [Fact]
    public void The_embedded_installer_json_is_what_the_manifest_publishes()
    {
        var config = InstallerOptions.Config;
        Assert.NotNull(config.Autostart);
        Assert.NotNull(config.DesktopShortcut);
        Assert.NotNull(config.AutomaticUpdates);
        Assert.NotNull(config.MinimizeToTray);
        Assert.Empty(config.FileTypes);
        Assert.Equal((true, true, true), (InstallerOptions.Defaults.DesktopShortcut, InstallerOptions.Defaults.Autostart, InstallerOptions.Defaults.AutomaticUpdates));
        Assert.True(InstallerOptions.Defaults.MinimizeToTray); // logs and alerts go on with the window closed: into the tray by default
    }

    [Fact]
    public void The_setup_assistant_asks_what_installer_json_offers_with_its_defaults()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var options = ThixSense.Setup.ThixSenseSetup.Options().ToDictionary(option => option.Key, option => option.IsOn);
        Assert.Equal(new Dictionary<string, bool> { ["autostart"] = true, ["tray"] = true, ["shortcut"] = true, ["updates"] = true }, options);
        Assert.Equal(new InstallChoices(true, true, true, MinimizeToTray: true), ThixSense.Setup.ThixSenseSetup.Choices(options));
    }

    [Fact]
    public void The_launch_agent_starts_thixsense_hidden_at_sign_in()
    {
        var plist = AutostartService.LaunchAgent("/Applications/ThixSense.app/Contents/MacOS/ThixSense");
        Assert.Contains("<string>info.schmoldt.thixsense</string>", plist);
        Assert.Contains("<string>/Applications/ThixSense.app/Contents/MacOS/ThixSense</string>", plist);
        Assert.Contains($"<string>{AutostartService.StartupArgument}</string>", plist);
        Assert.Contains("<key>RunAtLoad</key>", plist);
    }

    [Fact]
    public void Autostart_on_macos_writes_and_removes_the_launch_agent()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        AutostartService.UseLaunchAgentFolderForTests(_data.Folder);
        AutostartService.Enable("/Applications/ThixSense.app/Contents/MacOS/ThixSense");
        Assert.True(AutostartService.IsEnabled());
        AutostartService.Disable();
        Assert.False(AutostartService.IsEnabled());
    }

    [Fact]
    public void After_an_update_asked_for_in_the_window_the_window_comes_back_once()
    {
        Assert.False(UpdateService.TakeShowWindowAfterUpdate()); // an update in the background: the tray

        UpdateService.ShowWindowAfterUpdate();
        Assert.True(UpdateService.TakeShowWindowAfterUpdate());
        Assert.False(UpdateService.TakeShowWindowAfterUpdate()); // once: the next autostart stays in the tray

        // A marker left from long ago (an update that never ran) does not show the window.
        UpdateService.ShowWindowAfterUpdate();
        File.SetLastWriteTimeUtc(Directory.GetFiles(AppPaths.UpdateDirectory, "show-window-after-update").Single(), DateTime.UtcNow.AddHours(-1));
        Assert.False(UpdateService.TakeShowWindowAfterUpdate());
    }

    [Fact]
    public void Updates_only_come_from_the_own_channel_and_a_higher_build()
    {
        var manifest = new UpdateManifest("0.1.50-20261201", "release", 50, "ThixSenseSetup.exe", "AB", DateTimeOffset.UtcNow,
            new Dictionary<string, UpdatePackage> { ["osx-arm64"] = new("ThixSense-macOS-arm64.zip", "CD") });

        Assert.True(UpdateService.IsNewer(manifest, "release", 49));
        Assert.False(UpdateService.IsNewer(manifest, "release", 50));
        Assert.False(UpdateService.IsNewer(manifest, "nightly", 1));
        Assert.Equal("ThixSenseSetup.exe", UpdateService.PackageFor(manifest, "win-x64")!.File);
        Assert.Equal("ThixSense-macOS-arm64.zip", UpdateService.PackageFor(manifest, "osx-arm64")!.File);
        Assert.Null(UpdateService.PackageFor(manifest, "osx-x64"));
        Assert.True(UpdateService.IsSafeFileName("ThixSenseSetup.exe"));
        Assert.True(UpdateService.IsSafeFileName("ThixSense-linux-x64.tar.gz"));
        Assert.False(UpdateService.IsSafeFileName("../evil.exe"));
        Assert.False(UpdateService.IsSafeFileName("setup.ps1"));
    }

    [Fact]
    public async Task A_local_build_or_the_policy_stops_updates()
    {
        // CI builds are release or nightly builds; a local build never updates itself.
        if (AppInfo.IsLocalBuild)
        {
            Assert.False(UpdateService.CanUpdate);
        }

        AccessPolicy.UsePolicyReaderForTests(name => name == "DisableUpdates");
        Assert.False(UpdateService.CanUpdate);
        await Assert.ThrowsAsync<BusinessException>(() => UpdateService.CheckAsync());
    }

    [Fact]
    public void A_full_auto_update_waits_while_a_log_runs()
    {
        AppInfo.Pin("0.1.49-20261201", "release", 49);
        var manifest = new UpdateManifest("0.1.50-20261202", "release", 50, "ThixSenseSetup.exe", "AB", DateTimeOffset.UtcNow);
        Assert.Equal(AutoInstallDecision.Install, UpdateService.DecideAutoInstall(manifest, isWindowInUse: false));
        Assert.Equal(AutoInstallDecision.WaitWhileWindowInUse, UpdateService.DecideAutoInstall(manifest, isWindowInUse: true));

        // an overnight log in the tray: the update waits until it ends, it never cuts the measurement
        _data.UseDemo(ticks: 1);
        LogService.Start(new LogOptions { Name = "Nacht" });
        Assert.Equal(AutoInstallDecision.WaitWhileLogging, UpdateService.DecideAutoInstall(manifest, isWindowInUse: false));
        Assert.True(LogService.IsRunning);

        LogService.Stop();
        Assert.Equal(AutoInstallDecision.Install, UpdateService.DecideAutoInstall(manifest, isWindowInUse: false));
    }

    [Fact]
    public void A_version_that_failed_to_install_is_not_installed_again_on_its_own()
    {
        AppInfo.Pin("0.1.49-20261201", "release", 49);
        var manifest = new UpdateManifest("0.1.50-20261202", "release", 50, "ThixSenseSetup.exe", "AB", DateTimeOffset.UtcNow);
        Assert.False(UpdateService.HasInstallFailed(manifest));

        // handed to the installer – and the old version came back (the bundle could not be swapped, the program file not replaced)
        UpdateService.RememberHandedOver(manifest);
        Assert.True(UpdateService.HasInstallFailed(manifest));
        Assert.Equal(AutoInstallDecision.SkipFailedVersion, UpdateService.DecideAutoInstall(manifest, isWindowInUse: false));
        var next = manifest with { Version = "0.1.51-20261203", BuildNumber = 51 };
        Assert.Equal(AutoInstallDecision.Install, UpdateService.DecideAutoInstall(next, isWindowInUse: false)); // the next version tries once

        // the update took: the new version forgets the marker
        AppInfo.Pin("0.1.50-20261202", "release", 50);
        Assert.False(UpdateService.HasInstallFailed(manifest));
        UpdateService.ForgetFinishedInstalls(50);
        Assert.Empty(Directory.GetFiles(AppPaths.UpdateDirectory, "install-started-*"));
    }

    [Fact]
    public void A_mac_bundle_that_cannot_be_swapped_where_it_is_gets_no_update()
    {
        static bool Writable(string _) => true;
        static bool ReadOnly(string _) => false;

        Assert.Null(MacAppBundle.ReplaceBlocker("/Applications/ThixSense.app", Writable));
        Assert.Null(MacAppBundle.ReplaceBlocker("/Volumes/Extern/Programme/ThixSense.app", Writable)); // a writable external disk is fine

        var diskImage = MacAppBundle.ReplaceBlocker("/Volumes/ThixSense/ThixSense.app", ReadOnly);
        Assert.Contains("Disk-Image", diskImage);
        Assert.Contains("in den Programme-Ordner ziehen", diskImage);

        var translocated = MacAppBundle.ReplaceBlocker("/private/var/folders/x1/abc/T/AppTranslocation/0F1E/d/ThixSense.app", Writable);
        Assert.Contains("App Translocation", translocated);
        Assert.Contains("in den Programme-Ordner ziehen", translocated);

        Assert.Contains("Administrator", MacAppBundle.ReplaceBlocker("/Applications/ThixSense.app", ReadOnly)); // a standard user

        // the real probe: a folder it may write, and one that is not there
        Assert.True(MacAppBundle.CanWriteFolder(_data.Folder));
        Assert.Empty(Directory.GetFiles(_data.Folder, ".thixsense-update-check-*"));
        Assert.False(MacAppBundle.CanWriteFolder(Path.Combine(_data.Folder, "missing")));
    }

    [Fact]
    public void The_mac_update_script_swaps_the_bundle_and_restarts_in_the_menu_bar()
    {
        var script = MacAppBundle.ReplacementScript(42, "/Applications/ThixSense.app", "/tmp/new/ThixSense.app", "/tmp/update.log");
        Assert.Contains("while kill -0 42", script);
        Assert.Contains("BUNDLE='/Applications/ThixSense.app'", script);
        Assert.Contains("--args --tray", script);
        Assert.EndsWith("Applications" + Path.DirectorySeparatorChar + "ThixSense.app",
            MacAppBundle.BundleOf("/Applications/ThixSense.app/Contents/MacOS/ThixSense")!.Replace('/', Path.DirectorySeparatorChar));
        Assert.Null(MacAppBundle.BundleOf("/usr/local/bin/ThixSense"));
    }
}
