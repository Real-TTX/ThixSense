using MatCloud.Contract;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Platform;
using ThixSense.Core.Sensors;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ThixSense.Tests;

/// <summary>
/// Every test gets its own data folder, a token store in memory, no machine policies, a fixed computer id with the summary of the demo desktop and
/// the sensor hub without a source (a test that needs values gives it a <see cref="DemoSensorSource"/> or its own source and ticks it with
/// <see cref="SensorHub.PollOnceForTests"/>). Nothing a test does touches real sensors, settings, the Keychain or the registry, no program runs
/// (<see cref="ProcessRunner.ForTests"/>), no file is opened, shown or moved to the trash by the system (<see cref="FileSystemActions.ForTests"/>),
/// and no address or folder opens (<see cref="Ui.OpenExternalForTests"/>).
/// </summary>
internal sealed class TestData : IDisposable
{
    /// <summary>The id of this computer in every test (the demo desktop of the sample data).</summary>
    public static readonly Guid ComputerId = SampleData.DesktopId;

    public TestData()
    {
        UiTestApp.BeginTest();
        Folder = Path.Combine(Path.GetTempPath(), "thixsense-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Folder);
        SensorHub.Stop();
        LogService.Stop();
        LogService.CreateFileForTests = null;
        SenseStore.Close();
        AppPaths.UseDirectoryForTests(Folder);
        SettingsStore.Reset();
        TokenStore.UseMemoryForTests(true);
        CloudHandoff.Folder = Path.Combine(Folder, "handoff"); // never the sign-in a real MatLauncher left
        AccessPolicy.UsePolicyReaderForTests(_ => false);
        CloudClient.HandlerForTests = null;
        Ui.OpenExternalForTests = _ => { }; // never a real browser or folder
        FileSystemActions.ForTests = (action, path) => Actions.Add((action, path));
        SyncService.ResetForTests();
        // never a real program (ioreg, sysctl …): every program answers "done"
        ProcessRunner.ForTests = (_, _) => new ProcessResult(0, "", "");
        ComputerService.UseComputerIdForTests(ComputerId);
        SystemInfoService.UseSummary(new DemoSensorSource().Summary);
        AlertService.ResetForTests();
        SensorPreferenceService.ResetForTests();
        ElevationService.ForTests = _ => new ElevatedResult(false, "Test");
    }

    public string Folder { get; }

    /// <summary>What the system would have done (open, reveal, trash, delete) with which path.</summary>
    public List<(string Action, string Path)> Actions { get; } = [];

    /// <summary>The demo desktop as the source of the hub (no thread), ticked <paramref name="ticks"/> times one second apart from <paramref name="start"/>.</summary>
    public DemoSensorSource UseDemo(DemoComputer computer = DemoComputer.Desktop, int ticks = 0, DateTimeOffset? start = null)
    {
        var demo = new DemoSensorSource(computer);
        SensorHub.UseSourceForTests(demo);
        var moment = start ?? new DateTimeOffset(2026, 11, 30, 13, 22, 0, TimeSpan.Zero);
        for (var tick = 0; tick < ticks; tick++)
        {
            AppClock.Pin(moment.AddSeconds(tick));
            SensorHub.PollOnceForTests();
        }

        return demo;
    }

    public void Dispose()
    {
        try
        {
            UiTestApp.CloseWindows();
        }
        finally
        {
            Restore();
        }
    }

    private void Restore()
    {
        LogService.Stop();
        LogService.CreateFileForTests = null;
        SensorHub.Stop();
        SyncService.Stop();
        ProcessRunner.ForTests = null;
        SenseStore.Close();
        CloudClient.HandlerForTests = null;
        Ui.OpenExternalForTests = null;
        FileSystemActions.ForTests = null;
        ElevationService.ForTests = null;
        AccessPolicy.UsePolicyReaderForTests(null);
        TokenStore.UseMemoryForTests(false);
        CloudHandoff.Folder = CloudHandoff.DefaultFolder();
        ComputerService.UseComputerIdForTests(null);
        SystemInfoService.UseSummary(null);
        AlertService.ResetForTests();
        SensorPreferenceService.ResetForTests();
        SettingsStore.Reset();
        AppPaths.UseDirectoryForTests(null);
        AppClock.Pin(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
