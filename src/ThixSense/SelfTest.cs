using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using MatCloud.Contract;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Core.Sensors;

namespace ThixSense;

/// <summary>
/// "ThixSense.exe --self-test &lt;report file&gt;": the published program checks itself – everything trimming or single-file packaging could
/// break silently: JSON of settings, sync and update manifest, SQLite and the round trip of every entity of the store, the demo source with one
/// tick of the sensor hub and the formatting of its values, the install options, the protected token store, Windows shortcuts (COM) and the
/// windows of the app. It runs in a fresh temporary data folder (Program sets it), never reads a real sensor, writes a report and ends with exit
/// code 0 (all passed) or 1. CI runs it on every Windows build.
/// </summary>
internal static class SelfTest
{
    public const string Argument = "--self-test";

    public static async Task<int> RunAsync(string reportPath)
    {
        // the self test looks for German texts, whatever the language of the machine
        App.ApplyLanguage(MatDesktop.MatLanguage.German);
        var report = new StringBuilder($"ThixSense {AppInfo.Version} self test, data folder {AppPaths.DataDirectory}{Environment.NewLine}");
        var failures = 0;
        TokenStore.UseMemoryForTests(true);
        ProcessRunner.ForTests = (_, _) => new ProcessResult(0, "", "");
        ComputerService.UseComputerIdForTests(SampleData.DesktopId);
        var demo = new DemoSensorSource(DemoComputer.Desktop);
        SystemInfoService.UseSummary(demo.Summary);

        async Task Check(string name, Func<Task<string>> check)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var note = await check();
                report.AppendLine($"ok    {name} ({watch.ElapsedMilliseconds} ms){(note.Length > 0 ? " – " + note : "")}");
            }
            catch (Exception exception)
            {
                failures++;
                report.AppendLine($"FAIL  {name}: {exception}");
            }
        }

        await Check("settings (JSON)", () =>
        {
            SettingsService.Update(settings => settings with
            {
                Theme = ThemeChoice.Dark, TemperatureUnit = TemperatureUnit.Fahrenheit, Logging = settings.Logging with { IntervalMs = 5000 },
            });
            SettingsStore.Reset();
            var read = SettingsService.Get();
            Ensure(read is { Theme: ThemeChoice.Dark, TemperatureUnit: TemperatureUnit.Fahrenheit, Logging.IntervalMs: 5000 }, "settings did not survive a save");
            SettingsService.Update(settings => settings with { TemperatureUnit = TemperatureUnit.Celsius });
            return Task.FromResult("");
        });

        await Check("update manifest (JSON)", () =>
        {
            const string json = """{"version":"0.1.9-20261115","channel":"release","buildNumber":9,"setup":"ThixSenseSetup.exe","sha256":"AB","packages":{"win-x64":{"file":"ThixSenseSetup.exe","sha256":"AB"}}}""";
            var manifest = new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") }.Content
                .ReadFromJsonAsync<UpdateManifest>().GetAwaiter().GetResult();
            Ensure(manifest is { BuildNumber: 9 } && UpdateService.PackageFor(manifest, "win-x64")?.File == "ThixSenseSetup.exe", "manifest not read");
            return Task.FromResult("");
        });

        await Check("MatCloud contract (JSON)", () =>
        {
            var now = DateTimeOffset.UtcNow;
            var item = new SyncItemDto { Collection = "alerts", Key = Guid.NewGuid().ToString("D"), Data = "{\"name\":\"x\"}", UpdatedAt = now, Revision = 3 };
            var json = JsonSerializer.Serialize(new SyncChangeSet([item], 3, false), CloudContract.Json);
            var back = JsonSerializer.Deserialize<SyncChangeSet>(json, CloudContract.Json);
            Ensure(back is { Latest: 3 } && back.Items[0].Key == item.Key, "change set not read back");
            Ensure(CloudApps.Find(CloudApps.Sense)?.Name == "ThixSense", "app id missing in the contract");
            return Task.FromResult("");
        });

        await Check("store (SQLite: alerts, logs, computers, sensor preferences)", () =>
        {
            SampleData.Create();
            var alert = AlertService.List().First(rule => rule.Role == SensorRole.CpuTemperature);
            Ensure(AlertService.Get(alert.Id) is { Threshold: 90, Comparison: AlertComparison.Above }, "alert not read back");
            var log = LogService.List().First();
            Ensure(log.Sensors.Count > 0 && LogService.ReadSamples(log).Times.Count == log.SampleCount, "log samples not read back");
            var computer = ComputerService.Get(SampleData.MacBookId);
            Ensure(computer is { Summary.Battery.Cycles: 212 } && computer.Values.ContainsKey(SensorRole.BatteryCharge), "computer entry not read back");
            Ensure(SensorPreferenceService.Of("demo/cpu/temperature/package") is { IsFavorite: true, ShowInTray: true, CustomName: "CPU" }, "preferences not read back");
            return Task.FromResult($"{AlertService.List().Count} alerts, {LogService.List().Count} logs, {ComputerService.List().Count} computers");
        });

        await Check("demo source and sensor hub (one tick)", () =>
        {
            SensorHub.UseSourceForTests(demo);
            var snapshot = SensorHub.PollOnceForTests();
            Ensure(snapshot.Catalog.Sensors.Count > 60 && snapshot.Stats.Count == snapshot.Catalog.Sensors.Count, "sensors missing");
            var temperature = snapshot.ValueOf(SensorRole.CpuTemperature);
            Ensure(temperature is > 20 and < 100, $"CPU temperature {temperature}");
            var text = SensorFormat.Value(SensorKind.Power, 65.3, TemperatureUnit.Celsius);
            Ensure(text == "65,3 W", $"German number: {text}");
            SensorHub.Stop();
            return Task.FromResult($"{snapshot.Catalog.Sensors.Count} sensors, CPU {SensorFormat.Value(SensorKind.Temperature, temperature!.Value, TemperatureUnit.Celsius)}");
        });

        await Check("install options (installer.json, arguments)", () =>
        {
            Ensure(InstallerOptions.Config is { Autostart: not null, DesktopShortcut: not null, AutomaticUpdates: not null }, "installer.json not read");
            var request = InstallerOptions.Parse([InstallerOptions.QuietArgument, "--autostart=no", "--desktop-shortcut=yes"]);
            Ensure(request is { Action: SetupAction.Install, Choices: { Autostart: false, DesktopShortcut: true } }, "arguments not read");
            return Task.FromResult("");
        });

        await Check("token store", () =>
        {
            TokenStore.UseMemoryForTests(false);
            try
            {
                var stored = TokenStore.Save("self-test", "geheim");
                Ensure(TokenStore.Read("self-test", stored) == "geheim", "token not read back");
                TokenStore.Delete("self-test");
            }
            finally
            {
                TokenStore.UseMemoryForTests(true);
            }

            return Task.FromResult("");
        });

        if (OperatingSystem.IsWindows())
        {
            await Check("shortcut (COM)", () =>
            {
                var link = Path.Combine(AppPaths.DataDirectory, "ThixSense.lnk");
                Core.Platform.Windows.ShellLink.Write(link, App.ExecutablePath, AppPaths.DataDirectory, "Selbsttest", App.ExecutablePath);
                Ensure(File.Exists(link) && new FileInfo(link).Length > 0, "no .lnk written");
                return Task.FromResult("");
            });
        }

        await Check("windows and bindings", async () =>
        {
            var window = new MainWindow();
            window.ShowFromTray();
            await Settle();
            // every page and the forms behind them, with the demo's values and the sample alerts and logs
            SensorHub.UseSourceForTests(demo);
            for (var tick = 0; tick < 3; tick++)
            {
                SensorHub.PollOnceForTests();
            }

            var log = LogService.List().First();
            var rule = AlertService.List().First();
            foreach (var show in new Action[]
                     {
                         () => window.ShowSensors(), () => window.ShowSensor("demo/cpu/temperature/package"), window.ShowSystem, window.ShowLogs,
                         () => window.ShowLog(log.Id), () => window.LogsPage.ShowStart(), window.ShowAlerts, () => window.ShowAlert(rule.Id), window.ShowDevices,
                         () => window.ShowSettings(), () => window.ShowSettings(Pages.SettingsPage.SensorsTab), window.ShowAbout,
                     })
            {
                show();
                await Settle();
            }

            // the compact view and a value icon of the tray (drawn, not shown in the tray)
            var compact = Compact.CompactWindow.Open();
            await Settle();
            Ensure(compact.Items.Count > 0, "the compact view shows no favourite");
            compact.Close();
            Ensure(Tray.TrayValueIcon.Png("54", 1).Length > 100, "no value icon drawn");
            SensorHub.Stop();

            if (OperatingSystem.IsWindows())
            {
                var setup = Setup.ThixSenseSetup.Create(isUninstall: false, InstallService.IsInstalled, InstallService.InstalledVersion, InstallService.ProgramFolder, _ => Task.CompletedTask);
                setup.Show();
                await Settle();
                setup.Close();
            }

            ProblemReports.WriteHang(TimeSpan.FromSeconds(9), withDump: false);
            Dialogs.ProblemReportDialog.ShowUnseen()?.Close();
            window.IsExiting = true;
            window.Close();
            return "";
        });

        report.AppendLine(failures == 0 ? "PASSED" : $"FAILED ({failures})");
        await File.WriteAllTextAsync(reportPath, report.ToString(), Encoding.UTF8);

        // The temporary data folder goes again (unless the report was written into it).
        SensorHub.Stop();
        SystemInfoService.UseSummary(null);
        ComputerService.UseComputerIdForTests(null);
        SenseStore.Close();
        if (!Path.GetFullPath(reportPath).StartsWith(Path.GetFullPath(AppPaths.DataDirectory), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.Delete(AppPaths.DataDirectory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return failures == 0 ? 0 : 1;
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task Settle()
    {
        for (var round = 0; round < 10; round++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Delay(30);
        }
    }
}
